using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

public sealed partial class MoviePilotSearchSiteRow(MoviePilotSearchSite site, Action<MoviePilotSearchSiteRow> changed) : ObservableObject
{
    public int Id => site.Id;
    public string Name => site.Name;
    [ObservableProperty] public partial bool Selected { get; set; }
    public Visibility SelectedVisibility => Selected ? Visibility.Visible : Visibility.Collapsed;
    public Visibility UnselectedVisibility => Selected ? Visibility.Collapsed : Visibility.Visible;
    partial void OnSelectedChanged(bool value)
    {
        OnPropertyChanged(nameof(SelectedVisibility));
        OnPropertyChanged(nameof(UnselectedVisibility));
        changed(this);
    }
}

public sealed partial class MoviePilotSitePickerViewModel : PageViewModel
{
    private MoviePilotService? _service;
    private MoviePilotService? _observed;
    private string? _mediaType;
    private string _connectionStamp = "";
    private bool _loaded;
    private bool _updating;
    private HashSet<int> _preferredIds = [];
    private Task? _catalogueLoad;
    private MoviePilotSitePickerViewModel? _draftOwner;
    private int _editVersion;
    private int _ownerEditVersion;
    private int _preferenceVersion;
    private int _ownerPreferenceVersion;
    private SelectionCommit? _committing;
    private bool _editing = true;

    // 保存会同步通知其他窗口。它们可以在本站点入口收到通知前，重读目录或再次改选。
    private sealed class SelectionCommit(MoviePilotSitePickerViewModel draft)
    {
        internal MoviePilotSitePickerViewModel Draft { get; } = draft;
        internal bool UseDefault { get; } = draft.UseDefault;
        internal HashSet<int> SiteIds { get; } = [.. draft._preferredIds];
        internal MoviePilotSearchSite[]? Catalogue { get; } = draft._loaded
            ? [.. draft.Sites.Select(site => new MoviePilotSearchSite(site.Id, site.Name))] : null;
        internal bool Observed { get; set; }
    }

    public ObservableCollection<MoviePilotSearchSiteRow> Sites { get; } = [];
    internal event Action? SelectionChanged;
    internal event Action? CatalogueReconfirmed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(CanPick))]
    public partial bool UseDefault { get; set; } = true;

    // 目录读出前只知道本机保存的编号。数量可用于提示，不能据此放行搜索。
    internal bool HasPendingSelection => !UseDefault && !_loaded && _preferredIds.Count > 0;
    internal string MissingSelectionPrompt => UiText.Translate(_loaded && _preferredIds.Count > 0 && SelectedCount == 0
        ? "所选站点暂不可用，请重新选择或使用 MoviePilot 默认站点"
        : "请先选择搜索站点，或使用 MoviePilot 默认站点");
    public string Summary => UseDefault ? UiText.Translate("默认站点") : SelectedCount switch
    {
        0 when HasPendingSelection => _preferredIds.Count == 1
            ? UiText.Translate("已选 1 个站点") : UiText.Format("已选 {0} 个站点", _preferredIds.Count),
        0 => UiText.Translate("未选择站点"),
        1 => Sites.First(site => site.Selected).Name,
        var count => UiText.Format("已选 {0} 个站点", count)
    };
    /// <summary>目录没读出来时不显示「0 个站点」冒充成功。</summary>
    public string CatalogueText => _loaded ? $"{Sites.Count} 个站点" : "";
    public int SelectedCount => Sites.Count(site => site.Selected);
    public string SelectionText => _loaded
        ? UiText.Format("已选择 {0}/{1}", SelectedCount, Sites.Count)
        : UiText.Translate(Busy ? "正在读取站点" : "尚未读取站点目录");
    // 默认模式不锁住卡片：按任意卡片即明确退出默认模式。
    public bool CanPick => CanComplete && _loaded;
    public bool CanComplete => _editing && !Busy && IsCurrentConnection && DraftIsCurrent;
    public bool CanSearch => CanComplete && HasSelection;
    private bool CanSelect => CanPick && Sites.Count > 0;
    private bool DraftIsCurrent => _draftOwner is null || (_draftOwner._editing && _draftOwner._editVersion == _ownerEditVersion
        && _draftOwner._preferenceVersion == _ownerPreferenceVersion
        && ReferenceEquals(_draftOwner._service, _service) && _draftOwner._mediaType == _mediaType
        && _draftOwner._connectionStamp == _connectionStamp);
    public Visibility EmptyVisibility => Show(_loaded && Sites.Count == 0 && !Busy);
    internal bool HasSelection => UseDefault || (_loaded && IsCurrentConnection && Sites.Any(site => site.Selected));
    internal MoviePilotSiteSelection? Selection => UseDefault ? null : new(_connectionStamp, [.. Sites.Where(site => site.Selected).Select(site => site.Id)]);
    internal bool IsDraftOwnerCurrent => DraftIsCurrent && IsCurrentConnection;

    /// <summary>弹窗有自己的选择草稿；X、Esc、遮罩取消不写盘，也不通知搜索宿主。</summary>
    internal MoviePilotSitePickerViewModel CreateDraft()
    {
        var draft = new MoviePilotSitePickerViewModel
        {
            _draftOwner = this,
            _ownerEditVersion = _editVersion,
            _ownerPreferenceVersion = _preferenceVersion,
            _service = _service,
            _mediaType = _mediaType,
            _connectionStamp = _connectionStamp,
            _loaded = _loaded
        };
        draft.Apply(new() { UseDefault = UseDefault, SiteIds = [.. _preferredIds] });
        draft.CopySites(Sites.Select(site => new MoviePilotSearchSite(site.Id, site.Name)));
        draft.AnnounceSelection();
        return draft;
    }

    /// <summary>只有确认才保存；失败留在弹窗里，不把未保存的选择当成搜索确认。</summary>
    internal bool CommitSelection()
    {
        if (_draftOwner is not { } owner || !CanComplete || owner._committing is not null) return false;
        var commit = new SelectionCommit(this);
        owner._committing = commit;
        try
        {
            _service!.SaveSearchSitePreference(_connectionStamp, _mediaType, commit.UseDefault, commit.SiteIds, restoreOnFailure: true);
            if (!commit.Observed && IsDraftOwnerCurrent) owner.RefreshSelection();
            return commit.Observed && IsDraftOwnerCurrent;
        }
        catch (Exception error)
        {
            Report(UiText.Translate("搜索站点未能保存，请重试或取消"), error);
            return false;
        }
        finally { owner._committing = null; }
    }

    internal void Attach(MoviePilotService service, string? mediaType = null)
    {
        Cancel();
        if (!ReferenceEquals(_service, service) || _mediaType != mediaType || !service.IsCurrentConnection(_connectionStamp))
        {
            _updating = true;
            try { Sites.Clear(); }
            finally { _updating = false; }
            _loaded = false;
            _connectionStamp = service.Available ? service.ConnectionStamp : "";
            _catalogueLoad = null;
        }
        _service = service;
        _mediaType = mediaType;
        _editing = true;
        Observe(service);
        Apply(service.SearchSitePreference(mediaType));
    }

    /// <summary>
    /// 重读一遍存下来的选择（设置页、搜索页或另一个窗口刚改过）。只读本机设置，不读目录、不写盘；
    /// 目录能覆盖新的选择时直接更新勾选，缺少新站点则留到提交搜索时再读取。
    /// </summary>
    internal void RefreshSelection()
    {
        if (_service is null || !_service.IsCurrentConnection(_connectionStamp)) return;
        Apply(_service.SearchSitePreference(_mediaType), notify: true);
    }

    /// <summary>
    /// 宿主切回这一格时恢复监听并重读本机选择，仍适用的目录读取可以继续。
    /// 连接换过才整份重接（旧目录与旧勾都不属于新连接）。
    /// </summary>
    internal void ReloadPreference()
    {
        if (_service is not { } service) return;
        if (!service.IsCurrentConnection(_connectionStamp)) { Attach(service, _mediaType); return; }
        _editing = true;
        Observe(service);
        Apply(service.SearchSitePreference(_mediaType), notify: true);
    }

    /// <summary>
    /// 把一份选择装上。<paramref name="notify"/> 只给「别处改的」那两条路用 —— 真的换了选择才喊
    /// <see cref="SelectionChanged"/>，让正开着的那一页按「下一次搜索才生效」处理；接上来的头一次不算更改。
    /// </summary>
    private void Apply(MoviePilotSearchSitePreference preference, bool notify = false)
    {
        var changed = UseDefault != preference.UseDefault || !_preferredIds.SetEquals(preference.SiteIds);
        var previousVersion = _preferenceVersion;
        if (changed) _preferenceVersion++;
        // SaveSearchSitePreference 同步广播：只认本次写入的第一份同值回执。
        // 别处先改、通知中再改或 A→B→A 都不借这个豁免更新草稿的归属。
        MoviePilotSearchSite[]? confirmed = null;
        if (_committing is { Observed: false } commit)
        {
            commit.Observed = true;
            var draft = commit.Draft;
            if (preference.UseDefault != commit.UseDefault || !commit.SiteIds.SetEquals(preference.SiteIds))
            {
                // 另一个窗口已抢先写回原值，界面无需刷新提示，旧草稿仍须失效。
                if (!changed) _preferenceVersion++;
            }
            else if (previousVersion == draft._ownerPreferenceVersion)
            {
                draft._ownerPreferenceVersion = _preferenceVersion;
                if (draft.IsDraftOwnerCurrent) confirmed = commit.Catalogue;
            }
        }
        _updating = true;
        try
        {
            _preferredIds = preference.SiteIds.ToHashSet();
            // 首次确认时宿主可能还没有目录。先装好勾选和站点名，再让页面据此更新空态。
            if (confirmed is not null)
            {
                // 已存编号不变，目录刷新仍可能让站点停用或恢复。首次正常读出同一选择不算换站。
                if (!changed && !preference.UseDefault)
                {
                    var selected = Sites.Where(site => site.Selected).Select(site => site.Id).ToHashSet();
                    changed = _loaded ? !selected.SetEquals(confirmed.Select(site => site.Id).Where(_preferredIds.Contains))
                        : NoticeOpen;
                }
                // 只作废宿主先前的目录读取，保留服务订阅和正在确认的草稿归属。
                _catalogueLoad = null;
                base.Cancel();
                ClearNotice();
                CopySites(confirmed);
                _loaded = true;
                IsReady = true;
            }
            else if (changed && _draftOwner is null && _loaded && !preference.UseDefault
                && !_preferredIds.IsSubsetOf(Sites.Select(site => site.Id)))
            {
                // 另一页确认的站点可能比本页的目录新。让下次搜索按自己的媒体类型读取一次，
                // 偏好未变时保留读回的可用子集，避免为已停用的站点反复读取。
                _catalogueLoad = null;
                base.Cancel();
                _loaded = false;
                Sites.Clear();
            }
            else
            {
                foreach (var site in Sites) site.Selected = _preferredIds.Contains(site.Id);
            }
            UseDefault = preference.UseDefault;
        }
        finally { _updating = false; }
        AnnounceSelection();
        if (notify && changed) SelectionChanged?.Invoke();
        else if (confirmed is not null) CatalogueReconfirmed?.Invoke();
    }

    /// <summary>跟着一个服务听「站点选择变了」；换服务或离页时把这根线拆掉。</summary>
    private void Observe(MoviePilotService? service)
    {
        if (ReferenceEquals(_observed, service)) return;
        if (_observed is not null) _observed.SearchSitesChanged -= OnSearchSitesChanged;
        _observed = service;
        if (service is not null) service.SearchSitesChanged += OnSearchSitesChanged;
    }

    /// <summary>
    /// 别处改了选择：本选择器还在台上就当场跟过去。自己存的那一下也会走到这里，代价是一次重读 ——
    /// 值本来就一样，属性通知不会白喊（<see cref="Apply"/> 里有 <see cref="_updating"/> 挡着写盘）。
    /// </summary>
    private void OnSearchSitesChanged()
    {
        if (_service is null || !_service.IsCurrentConnection(_connectionStamp)) return;
        Apply(_service.SearchSitePreference(_mediaType), notify: true);
    }

    internal Task EnsureLoadedAsync() => _loaded && _service?.IsCurrentConnection(_connectionStamp) == true
        ? Task.CompletedTask : _catalogueLoad is { IsCompleted: false } ? _catalogueLoad : ReloadAsync();

    internal bool DirectSearchWithDefaultSites => _service?.DirectSearchWithDefaultSites == true;

    /// <summary>手里这份目录与勾选属于此刻这条连接。设置页据此判断「连接刚恢复、要重新接一次」。</summary>
    internal bool IsCurrentConnection => _service?.IsCurrentConnection(_connectionStamp) == true;

    /// <summary>
    /// 控件在页面初始化时可能先接在一个尚未连接的服务上；连接恢复后空戳不能挡住用户打开选择表。
    /// 只有服务此刻可用且戳确实变了才重新接一次，目录与草稿照常按新连接重读。
    /// </summary>
    internal void RefreshConnection()
    {
        if (_service is not { Available: true } service || service.IsCurrentConnection(_connectionStamp)) return;
        Attach(service, _mediaType);
    }

    internal Task PrepareSelectionAsync() => UseDefault ? Task.CompletedTask : EnsureLoadedAsync();

    public override void Cancel()
    {
        _editing = false;
        _editVersion++;
        _catalogueLoad = null;
        Observe(null);
        base.Cancel();
    }

    public override void Dispose()
    {
        _editing = false;
        _editVersion++;
        Observe(null);
        base.Dispose();
    }

    public override Task ReloadAsync() => _catalogueLoad = LoadCatalogueAsync();

    private async Task LoadCatalogueAsync()
    {
        if (_service is null || (_draftOwner is not null && (!DraftIsCurrent || !IsCurrentConnection))) return;
        var token = BeginLoad();
        try
        {
            var stamp = _service.ConnectionStamp;
            var sites = await _service.SearchSitesAsync(_mediaType, token).ConfigureAwait(true);
            if (!IsCurrent(token) || !_service.IsCurrentConnection(stamp) || !DraftIsCurrent) return;
            var sameIdentity = stamp == _connectionStamp;
            var hadCatalogue = _loaded;
            var selected = Sites.Where(site => site.Selected).Select(site => site.Id).ToHashSet();
            _updating = true;
            try
            {
                if (!sameIdentity)
                {
                    var preference = _service.SearchSitePreference(_mediaType);
                    UseDefault = preference.UseDefault;
                    _preferredIds = preference.SiteIds.ToHashSet();
                }
                CopySites(sites);
                _connectionStamp = stamp;
                _loaded = true;
            }
            finally { _updating = false; }
            AnnounceSelection();
            if (hadCatalogue && (!sameIdentity || (!UseDefault && !selected.SetEquals(Sites.Where(site => site.Selected).Select(site => site.Id)))))
                SelectionChanged?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (IsCurrent(token))
            {
                if (_draftOwner is not null)
                {
                    _loaded = false;
                    CopySites([]);
                }
                Report(_draftOwner is null ? "读取搜索站点失败" : UiText.Translate("读取搜索站点失败，请关闭弹窗后重新打开"), error);
            }
        }
        finally { EndLoad(token); }
    }

    private void CopySites(IEnumerable<MoviePilotSearchSite> sites)
    {
        var wasUpdating = _updating;
        _updating = true;
        try
        {
            Sites.Clear();
            foreach (var site in sites)
                Sites.Add(new MoviePilotSearchSiteRow(site, SiteChanged) { Selected = _preferredIds.Contains(site.Id) });
        }
        finally { _updating = wasUpdating; }
    }

    private void SiteChanged(MoviePilotSearchSiteRow row)
    {
        if (_updating || !Sites.Contains(row) || !CanPick) return;
        _updating = true;
        try { UseDefault = false; }
        finally { _updating = false; }
        Changed();
    }

    [RelayCommand(CanExecute = nameof(CanSelect))] private void SelectAll() => Select(true);
    [RelayCommand(CanExecute = nameof(CanSelect))] private void ClearSelection() => Select(false);

    private void Select(bool selected)
    {
        if (!CanSelect) return;
        _updating = true;
        try
        {
            UseDefault = false;
            _preferredIds.Clear();
            foreach (var site in Sites) site.Selected = selected;
        }
        finally { _updating = false; }
        Changed();
    }

    partial void OnUseDefaultChanged(bool value) => Changed();
    /// <summary>
    /// 勾选变了。保存失败的那句提示要最后说 —— 消费者收到 <see cref="SelectionChanged"/> 后会写一句
    /// 「站点已更改」的信息条，先报错就会被它盖掉，用户只看到一句「已更改」而不知道没存进去。
    /// </summary>
    private void Changed()
    {
        if (_updating) return;
        _preferenceVersion++;
        _preferredIds.ExceptWith(Sites.Select(site => site.Id));
        _preferredIds.UnionWith(Sites.Where(site => site.Selected).Select(site => site.Id));
        Exception? saveError = null;
        if (_draftOwner is null && _service?.IsCurrentConnection(_connectionStamp) == true)
        {
            try { _service.SaveSearchSitePreference(_connectionStamp, _mediaType, UseDefault, _preferredIds); }
            catch (Exception error) { saveError = error; }
        }
        AnnounceSelection();
        SelectionChanged?.Invoke();
        if (saveError is not null) Report("搜索站点已更改，但未能保存，下次启动可能恢复原选择", saveError);
    }
    private void AnnounceSelection()
    {
        AnnounceLayout(nameof(Summary), nameof(CatalogueText), nameof(CanPick), nameof(CanComplete),
            nameof(CanSearch), nameof(SelectedCount), nameof(SelectionText), nameof(EmptyVisibility));
        SelectAllCommand.NotifyCanExecuteChanged();
        ClearSelectionCommand.NotifyCanExecuteChanged();
    }
    protected override void BusyChanged() => AnnounceSelection();
}
