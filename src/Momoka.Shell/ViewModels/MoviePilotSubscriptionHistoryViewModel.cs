using System.Collections.ObjectModel;
using Momoka.Diagnostics;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

/// <summary>完成／归档订阅历史的分页读取与删除确认；页面离开或连接变化会使旧结果失效。</summary>
public sealed class MoviePilotSubscriptionHistoryViewModel : IDisposable
{
    internal const int PageSize = 30;
    private MoviePilotService? _service;
    private Func<string, string, string, Task<bool>>? _confirm;
    private CancellationTokenSource? _lifetime;
    private CancellationTokenSource? _request;
    private string _connectionStamp = "";
    private int _page;
    private bool _hasMore;
    private int? _total;

    public ObservableCollection<MoviePilotSubscription> Items { get; } = [];
    public string MediaType { get; private set; } = "电影";
    public bool CanChooseType { get; private set; }
    public bool Busy { get; private set; }
    public bool IsReady { get; private set; }
    public bool NoticeOpen { get; private set; }
    public string Notice { get; private set; } = "";
    public bool HasMore => _hasMore;
    public string CountText => _total is { } total ? UiText.Format("共 {0} 条历史", total) : Items.Count > 0 ? UiText.Format("已载入 {0} 条历史", Items.Count) : "";
    public bool Empty => IsReady && !Busy && !NoticeOpen && Items.Count == 0;
    public bool Owns(MoviePilotSubscription item) => Live && Items.Contains(item);
    public event EventHandler? Changed;
    internal MoviePilotService? Service => _service;

    internal void Attach(MoviePilotService service, string mediaType, bool canChooseType,
        Func<string, string, string, Task<bool>> confirm)
    {
        Detach();
        _service = service;
        _connectionStamp = service.ConnectionStamp;
        _confirm = confirm;
        CanChooseType = canChooseType;
        MediaType = mediaType is "电影" or "电视剧" ? mediaType : "电影";
        _lifetime = new CancellationTokenSource();
        service.AvailabilityChanged += OnAvailabilityChanged;
        RaiseChanged();
    }

    internal Task ActivateAsync() => LoadAsync(false);
    internal void Deactivate() => CancelRequest();

    internal async Task SetMediaTypeAsync(string mediaType)
    {
        if (!CanChooseType || mediaType is not ("电影" or "电视剧") || MediaType == mediaType || Busy) return;
        MediaType = mediaType;
        Items.Clear();
        _page = 0; _total = null; _hasMore = false; IsReady = false; NoticeOpen = false;
        RaiseChanged();
        await LoadAsync(false);
    }

    internal Task ReloadAsync() => LoadAsync(false);
    internal Task LoadMoreAsync() => LoadAsync(true);

    private async Task LoadAsync(bool more)
    {
        if (!Live || Busy || more && (!_hasMore || _page == 0)) return;
        var service = _service!;
        var lifetime = _lifetime!.Token;
        CancelRequest();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _request = request;
        var token = request.Token;
        var generation = ++_pageGeneration;
        var requestedPage = more ? _page + 1 : 1;
        Busy = true; NoticeOpen = false; Notice = "";
        if (!more) { _page = 0; _total = null; _hasMore = false; Items.Clear(); }
        RaiseChanged();
        try
        {
            var result = await service.SubscriptionHistoryAsync(MediaType, requestedPage, PageSize, token);
            if (!Current(service, token, generation)) return;
            foreach (var item in result.Items)
                if (!Items.Any(existing => existing.Id == item.Id)) Items.Add(item);
            _page = result.Page; _total = result.Total; _hasMore = result.HasMore;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (Current(service, token, generation)) { Notice = Failure.Describe(error); NoticeOpen = true; }
        }
        finally
        {
            if (Current(service, token, generation)) { Busy = false; IsReady = true; RaiseChanged(); }
            if (ReferenceEquals(_request, request)) _request = null;
        }
    }

    internal async Task<bool> DeleteAsync(MoviePilotSubscription item)
    {
        if (!Owns(item) || Busy) return false;
        var service = _service!;
        var lifetime = _lifetime!.Token;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _request = request;
        var token = request.Token;
        var generation = ++_pageGeneration;
        var deleted = false;
        var pagesToReload = 1;
        Busy = true; NoticeOpen = false; Notice = ""; RaiseChanged();
        try
        {
            var accepted = await (_confirm?.Invoke("删除历史记录", UiText.Format("确定删除“{0}”的完成／归档历史记录吗？此操作不会取消当前订阅。", item.Title), "删除")
                ?? Task.FromResult(false));
            if (!accepted || !Current(service, token, generation)) return false;
            await service.DeleteSubscriptionHistoryAsync(item, token);
            if (!Current(service, token, generation)) return false;
            var oldPage = _page;
            var count = Items.Count;
            Items.Remove(item);
            if (_total is { } total) _total = Math.Max(0, total - 1);
            pagesToReload = count == 1 && oldPage > 1 ? oldPage - 1 : Math.Max(1, oldPage);
            IsReady = false;
            RaiseChanged();
            deleted = true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error)
        {
            if (Current(service, token, generation)) { Notice = Failure.Describe(error); NoticeOpen = true; }
            return false;
        }
        finally
        {
            if (Current(service, token, generation)) { Busy = false; IsReady = true; RaiseChanged(); }
            if (ReferenceEquals(_request, request)) _request = null;
        }
        if (deleted && Live) await ReloadLoadedPagesAsync(pagesToReload);
        return deleted;
    }

    private async Task ReloadLoadedPagesAsync(int pageCount)
    {
        if (!Live || Busy) return;
        var service = _service!;
        var lifetime = _lifetime!.Token;
        CancelRequest();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _request = request;
        var token = request.Token;
        var generation = ++_pageGeneration;
        Busy = true; NoticeOpen = false; Notice = "";
        Items.Clear(); _page = 0; _total = null; _hasMore = false; IsReady = false;
        RaiseChanged();
        try
        {
            for (var page = 1; page <= Math.Max(1, pageCount); page++)
            {
                var result = await service.SubscriptionHistoryAsync(MediaType, page, PageSize, token);
                if (!Current(service, token, generation)) return;
                foreach (var item in result.Items)
                    if (!Items.Any(existing => existing.Id == item.Id)) Items.Add(item);
                _page = result.Page; _total = result.Total; _hasMore = result.HasMore;
                if (!result.HasMore) break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (Current(service, token, generation)) { Notice = Failure.Describe(error); NoticeOpen = true; }
        }
        finally
        {
            if (Current(service, token, generation)) { Busy = false; IsReady = true; RaiseChanged(); }
            if (ReferenceEquals(_request, request)) _request = null;
        }
    }

    private int _pageGeneration;
    private bool Live => _lifetime is { IsCancellationRequested: false } && _service is { Available: true } service
        && service.IsCurrentConnection(_connectionStamp);

    private bool Current(MoviePilotService service, CancellationToken token, int generation) =>
        generation == _pageGeneration && !token.IsCancellationRequested && ReferenceEquals(_service, service) && Live;

    private void OnAvailabilityChanged(object? sender, EventArgs args)
    {
        if (Live) return;
        CancelRequest();
        Items.Clear(); _page = 0; _total = null; _hasMore = false; Busy = false; IsReady = true;
        Notice = UiText.Translate("MoviePilot 连接已改变，请重新连接后刷新。"); NoticeOpen = true;
        RaiseChanged();
    }

    private void CancelRequest()
    {
        _pageGeneration++;
        _request?.Cancel();
        _request = null;
        Busy = false;
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    internal void Detach()
    {
        var service = _service;
        if (service is not null) service.AvailabilityChanged -= OnAvailabilityChanged;
        _lifetime?.Cancel(); _lifetime?.Dispose(); _lifetime = null;
        CancelRequest();
        _service = null; _confirm = null; _connectionStamp = "";
        Items.Clear(); _page = 0; _total = null; _hasMore = false; IsReady = false; NoticeOpen = false; Notice = "";
        RaiseChanged();
    }

    public void Dispose() => Detach();
}
