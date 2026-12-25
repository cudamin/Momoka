using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.Platform;

namespace Momoka.Shell.ViewModels;

/// <summary>独立窗口的关键词资源搜索；过滤和结果行与精确搜索共用。</summary>
public sealed partial class MoviePilotVersionsViewModel : MoviePilotResourceListViewModel
{
    private const string IdlePrompt = "输入关键词，按回车或点击搜索图标，在 MoviePilot 各站点查找资源";
    private static string InterruptedPrompt => UiText.Translate("上次搜索没有完成，按回车或点击搜索图标重新搜索");
    private string _lastKeyword = "";
    private int? _lastAutoEpisode;
    private MoviePilotDetailSearch? _detailSearch;
    private IReadOnlyList<MoviePilotResource> _resources = [];
    private string _resourceConnectionStamp = "";
    private IReadOnlyList<MoviePilotSearchPage> _nextPages = [];
    private MoviePilotSiteSelection? _resultSites;
    private MoviePilotSearchSitePreference? _resultPreference;
    private bool _blockedBySites;

    /// <summary>本次运行内的上一次结果；只有搜索页那一份接它（见 <see cref="UseCache"/>）。</summary>
    private MoviePilotResourceSearchCache? _cache;
    private readonly object _cacheOwner = new();

    public MoviePilotVersionsViewModel()
    {
        EmptyNotice = IdlePrompt;
        ShowEmptyNotice = true;
        SearchSites.SelectionChanged += OnSearchSitesChanged;
        SearchSites.CatalogueReconfirmed += OnCatalogueReconfirmed;
        Browser.FilterChanged += OnFilterChanged;
    }

    public ObservableCollection<MoviePilotResourceRow> Versions => Browser.Rows;
    public Visibility MoreVisibility => Show(_nextPages.Count > 0);
    private bool CanLoadMore => !Busy && _nextPages.Count > 0 && Service is { } service
        && service.IsCurrentConnection(_resourceConnectionStamp);

    internal void Attach(MoviePilotService service, ISystemLauncher launcher)
    {
        AttachResources(service, launcher);
        SearchDiagnostics.Resume();
        SearchSites.Attach(service);
    }

    /// <summary>
    /// 搜索页那一份接上「本次运行内保留上一次结果」的缓存（用户令 2026-11-22）。独立窗口那一份不接：
    /// 它每次都是按关键词现开的一趟，不该拿另一处的结果顶上。
    /// </summary>
    internal void UseCache(MoviePilotResourceSearchCache cache) => _cache = cache;

    internal void ResumeDiagnostics() => SearchDiagnostics.Resume();

    /// <summary>
    /// 把缓存里同一个词的上一批结果直接摆出来（不发请求）。连接换过或词不同都返回 false，由调用方去真搜。
    /// </summary>
    internal bool RestoreCached(string keyword)
    {
        if (Service is not { Available: true } service || _cache is null
            || _cache.Match(service.ConnectionStamp, keyword) is not { } snapshot) return false;
        base.Cancel();
        _lastKeyword = snapshot.Keyword;
        _lastAutoEpisode = snapshot.AutoEpisode;
        _detailSearch = snapshot.DetailSearch;
        _resultSites = snapshot.Sites ?? _detailSearch?.Sites;
        _resultPreference = snapshot.SearchPreference;
        _blockedBySites = snapshot.BlockedBySites;
        SearchDiagnostics.Set(snapshot.Diagnostics, service, snapshot.ConnectionStamp);
        var preference = service.SearchSitePreference();
        var sameSites = _resultSites is { } sites
            ? !preference.UseDefault && preference.SiteIds.ToHashSet().SetEquals(sites.Ids)
            : preference.UseDefault;
        SetNextPages(sameSites ? snapshot.NextPages ?? [] : []);
        ShowResources(service, snapshot.Resources, snapshot.AutoEpisode);
        Browser.RestoreFilter(snapshot.Filter);
        _cache.Claim(_cacheOwner, snapshot);
        EmptyNotice = snapshot.EmptyNotice;
        ShowEmptyNotice = snapshot.ShowEmptyNotice;
        // 续页核对实际请求范围。换站提示只比较搜索时和现在的本机偏好，站点临时停用或网页缓存不算改选。
        ClearNotice();
        if (_resultPreference is { } original && (original.UseDefault != preference.UseDefault
            || (!preference.UseDefault && !original.SiteIds.SequenceEqual(preference.SiteIds))))
        {
            if (Browser.HasResults) NotifySitesChanged();
            else OnSearchSitesChanged();
        }
        IsReady = true;
        return true;
    }

    /// <summary>键入新词：收起上一批结果，不发请求（同搜索页其它非媒体库来源的规矩）。</summary>
    internal void Clear()
    {
        base.Cancel();
        _lastKeyword = "";
        _lastAutoEpisode = null;
        _detailSearch = null;
        _resultSites = null;
        _resultPreference = null;
        _blockedBySites = false;
        SearchDiagnostics.Clear();
        Browser.SetResults([]);
        SetNextPages([]);
        _resources = [];
        _resourceConnectionStamp = "";
        EmptyNotice = IdlePrompt;
        ShowEmptyNotice = true;
    }

    public override Task ReloadAsync() => SearchCoreAsync(_lastKeyword, _lastAutoEpisode);

    internal Task SearchDetailAsync(MoviePilotDetailSearch search)
    {
        _detailSearch = search;
        // 网页详情资源搜索保留完整结果，单集参数只用于字幕搜索。
        return SearchCoreAsync(search.Media.Title, null);
    }

    /// <summary>
    /// 搜一次关键词。<paramref name="autoEpisode"/> 是集页面开窗时带进来的目标集（词里已经不发集号了，见
    /// <see cref="MoviePilotVersionQuery.Keyword"/>）：结果出来后浏览器自动按这一集筛，用户改词自己搜时不传，
    /// 自动筛选随之解除；刷新（<see cref="ReloadAsync"/>）带着上次的目标集重搜。
    /// </summary>
    internal Task SearchAsync(string keyword, int? autoEpisode = null)
    {
        if (_detailSearch is not null && string.Equals(keyword.Trim(), _lastKeyword, StringComparison.Ordinal))
            return ReloadAsync();
        _detailSearch = null;
        return SearchCoreAsync(keyword, autoEpisode);
    }

    private async Task SearchCoreAsync(string keyword, int? autoEpisode)
    {
        if (Service is not { } service) return;
        var text = keyword.Trim();
        _lastKeyword = text;
        _lastAutoEpisode = autoEpisode;
        var token = BeginLoad();
        if (!IsCurrent(token)) return;
        SearchDiagnostics.Clear();
        Browser.SetResults([]);
        SetNextPages([]);
        _resources = [];
        // 键入时页面会传空词收起旧卡片。此时尚未提交查询，换站或改筛选都不能写回上一批缓存。
        _resourceConnectionStamp = text.Length == 0 ? "" : service.ConnectionStamp;
        _resultSites = null;
        _resultPreference = null;
        _blockedBySites = false;
        var stamp = _resourceConnectionStamp;
        ShowEmptyNotice = false;
        if (text.Length == 0)
        {
            EmptyNotice = IdlePrompt;
            ShowEmptyNotice = true;
            EndLoad(token);
            return;
        }
        // 搜别的词从这一刻起就换掉缓存里的上一批：在飞期间离开再回来也不会把旧片的结果挂在新词下面。
        var detail = _detailSearch;
        _resultPreference = _cache is null ? null : service.SearchSitePreference();
        _cache?.Save(_cacheOwner, new(service.ConnectionStamp, text, [], autoEpisode,
            InterruptedPrompt, true, detail, SearchPreference: _resultPreference));
        var progress = SearchProgress.Start(detail?.Media.Title ?? "关键词：" + text, detail?.Media.Year, () => IsCurrent(token));
        try
        {
            await SearchSites.PrepareSelectionAsync().ConfigureAwait(true);
            if (!IsCurrent(token)) return;
            if (!SearchSites.HasSelection)
            {
                var failed = SearchSites.HasPendingSelection && SearchSites.NoticeOpen;
                EmptyNotice = failed ? UiText.Translate("读取搜索站点失败，按回车或点击搜索图标重试")
                    : SearchSites.MissingSelectionPrompt;
                ShowEmptyNotice = true;
                _blockedBySites = true;
                SaveResults(service);
                return;
            }
            var sites = SearchSites.Selection;
            _resultSites = sites;
            if (detail is not null) _detailSearch = detail = detail with { Sites = sites };
            var page = detail is null
                ? await service.SearchKeywordPageAsync(text, token, sites, progress).ConfigureAwait(true)
                : await service.SearchDetailResourcesAsync(detail, token, progress).ConfigureAwait(true);
            if (!IsCurrent(token) || !service.IsCurrentConnection(stamp)) return;
            var found = page.Resources;
            SearchDiagnostics.Set(page.Diagnostics, service, stamp);
            ShowResources(service, found, autoEpisode);
            SetNextPages(page.NextPages);
            EmptyNotice = $"MoviePilot 上没搜到「{text}」的可下载版本，换个关键字或稍后再试";
            ShowEmptyNotice = found.Count == 0;
            SaveResults(service);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!IsCurrent(token)) return;
            Report("搜索版本失败", error);
        }
        finally { EndLoad(token); }
    }

    private void ShowResources(MoviePilotService service, IReadOnlyList<MoviePilotResource> resources, int? autoEpisode)
    {
        _resources = resources;
        _resourceConnectionStamp = service.ConnectionStamp;
        SetResources(service, resources, autoEpisode);
    }

    private void SetNextPages(IReadOnlyList<MoviePilotSearchPage> pages)
    {
        _nextPages = pages;
        OnPropertyChanged(nameof(MoreVisibility));
        LoadMoreCommand.NotifyCanExecuteChanged();
    }

    private void SaveResults(MoviePilotService service)
    {
        if (_resourceConnectionStamp != service.ConnectionStamp) return;
        _cache?.Update(_cacheOwner, new(_resourceConnectionStamp, _lastKeyword, _resources, _lastAutoEpisode,
            EmptyNotice, ShowEmptyNotice, _detailSearch, _nextPages, Browser.CaptureFilter(), SearchDiagnostics.Snapshot,
            _resultSites, _resultPreference, _blockedBySites));
    }

    private void OnFilterChanged()
    {
        if (Service is { Available: true } service && _resourceConnectionStamp == service.ConnectionStamp
            && _cache?.Match(_resourceConnectionStamp, _lastKeyword) is not null)
            _cache.UpdateFilter(_cacheOwner, Browser.CaptureFilter());
    }

    [RelayCommand(CanExecute = nameof(CanLoadMore))]
    private Task LoadMore()
    {
        if (Service is not { } service || !CanLoadMore) return Task.CompletedTask;
        return LoadResourcePagesAsync(service, _resourceConnectionStamp, _nextPages.ToArray(), _detailSearch, _lastKeyword, _resultSites);
    }

    protected override void ApplyResourcePage(MoviePilotService service, MoviePilotSearchPage page, MoviePilotResourcePage result)
    {
        if (result.Resources.Count > 0)
        {
            _resources = [.. _resources, .. result.Resources];
            AppendResources(service, result.Resources);
        }
        SetNextPages(_nextPages.Where(item => item != page).Concat(result.NextPages).ToArray());
        SaveResults(service);
    }

    protected override void BusyChanged()
    {
        if (!Busy) SearchProgress.Stop();
        LoadMoreCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 进入搜索页的「MP 资源」来源时先铺 MoviePilot 网页端上次搜索留下的结果（网页的资源搜索页打开时
    /// 看到的就是它，见 <see cref="MoviePilotService.LastSearchResultsAsync"/>）。只在这一页还没有结果时读：
    /// 自己搜出来的和已经铺过的缓存都不覆盖。后台预读不转忙态，失败只记日志、保留「输入关键词」空态，
    /// 用户照常可以直接搜。
    /// </summary>
    internal async Task LoadCachedResultsAsync()
    {
        var service = Service;
        if (service is not { Available: true } || Busy || Browser.HasResults || SearchDiagnostics.Snapshot is not null || _lastKeyword.Length != 0) return;
        var token = BeginBackgroundLoad();
        var cacheRevision = _cache?.Revision ?? 0;
        var stamp = service.ConnectionStamp;
        try
        {
            var page = await service.LastSearchPageAsync(token).ConfigureAwait(true);
            if (!IsCurrent(token) || !ReferenceEquals(service, Service) || !service.IsCurrentConnection(stamp) || Browser.HasResults) return;
            var found = page.Resources;
            SearchDiagnostics.Set(page.Diagnostics, service, stamp);
            ShowResources(service, found, null);
            ShowEmptyNotice = found.Count == 0;
            if (found.Count == 0) EmptyNotice = IdlePrompt;
            _cache?.SaveIfUnchanged(_cacheOwner, cacheRevision, new(_resourceConnectionStamp, "", _resources, null,
                EmptyNotice, ShowEmptyNotice, Filter: Browser.CaptureFilter(), Diagnostics: SearchDiagnostics.Snapshot));
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (IsCurrent(token)) Log.Warn(Category, "读取 MoviePilot 上次搜索结果失败", error);
        }
        finally { EndLoad(token); }
    }

    // 新建页面恢复了未能搜索的提示，选择器还没有目录。同一份选择重新读出后也要更新提示。
    private void OnCatalogueReconfirmed()
    {
        if (_blockedBySites) OnSearchSitesChanged();
    }

    /// <summary>
    /// 站点范围只影响下一次搜索（2026-10-29 用户令：取消勾选默认站点时不许把眼前的结果清空）。
    /// 在飞的旧搜索仍然作废 —— 它的站点范围已经变了；已经铺出来的卡片留在原地，下一次搜索才换掉它们。
    /// </summary>
    private void OnSearchSitesChanged()
    {
        base.Cancel();
        SetNextPages([]);
        IsReady = true;
        if (!Browser.HasResults)
        {
            ClearNotice();
            _resultPreference = _cache is null ? null : Service?.SearchSitePreference();
            _blockedBySites = !SearchSites.HasSelection && !SearchSites.HasPendingSelection;
            EmptyNotice = _blockedBySites ? SearchSites.MissingSelectionPrompt
                : UiText.Translate("搜索站点已更改，按回车或点击搜索图标重新搜索");
            ShowEmptyNotice = true;
        }
        // 同一关键词返回时，缓存应恢复本次换站后的提示。
        if (Service is { } service) SaveResults(service);
        if (Browser.HasResults) NotifySitesChanged();
    }

    private void NotifySitesChanged() => Notify(UiText.Translate("搜索站点已更改"),
        UiText.Translate("当前结果仍是刚才那次搜索的；按回车或点搜索图标后才会按新站点重搜。"), InfoBarSeverity.Informational);

    public override void Cancel()
    {
        var interrupted = _cache is not null && Busy && _lastKeyword.Length > 0;
        CancelActions();
        SearchDiagnostics.Suspend();
        base.Cancel();
        // 共享缓存可能已被另一页的同词搜索替换。中断只补本页的提示，保留已有卡片和错误。
        if (interrupted && !Busy && !Browser.HasResults && !NoticeOpen && !ShowEmptyNotice)
        {
            EmptyNotice = InterruptedPrompt;
            ShowEmptyNotice = true;
            IsReady = true;
        }
    }

    public override void Dispose()
    {
        SearchSites.SelectionChanged -= OnSearchSitesChanged;
        SearchSites.CatalogueReconfirmed -= OnCatalogueReconfirmed;
        Browser.FilterChanged -= OnFilterChanged;
        base.Dispose();
    }
}
