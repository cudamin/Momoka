using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell.Presentation;

/// <summary>主页两排订阅共用一次读取和一套连接生命周期；只在进入、手动刷新或连接恢复时读取。</summary>
internal sealed class MoviePilotHomeSubscriptions
{
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private Action<MoviePilotSubscription>? _open;
    private Action<string>? _openLibrary;
    private int _visit;
    private bool _active;
    internal MoviePilotService? Service { get; private set; }
    internal MoviePilotSubscriptionsViewModel ViewModel { get; } = new();
    internal MoviePilotHomeRow Movies { get; }
    internal MoviePilotHomeRow Series { get; }
    internal event Action? Changed;

    internal MoviePilotHomeSubscriptions()
    {
        Movies = new(this, HomeLayout.MoviePilotMovies);
        Series = new(this, HomeLayout.MoviePilotSeries);
        // Visible 同时覆盖换连接、两排内容和提示开关。最终读取完成后，才能区分成功的空列表与暂时清空。
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ViewModel.Visible)
                || (args.PropertyName == nameof(ViewModel.IsReady) && ViewModel.IsReady))
                Changed?.Invoke();
        };
    }

    internal void Attach(MoviePilotService service, Action<MoviePilotSubscription>? open)
    {
        Release();
        Service = service;
        _open = open;
        _active = true;
        service.AvailabilityChanged += OnAvailabilityChanged;
        ViewModel.Attach(service);
        _ = ViewModel.ReloadAsync();
    }

    internal void Release()
    {
        StopWork();
        Service = null;
        ViewModel.Cancel();
    }

    internal void CancelForNavigation()
    {
        StopWork();
        ViewModel.CancelForNavigation();
    }

    private void StopWork()
    {
        _visit++;
        _active = false;
        if (Service is { } service) service.AvailabilityChanged -= OnAvailabilityChanged;
        _open = null;
        _openLibrary = null;
    }

    private void OnAvailabilityChanged(object? sender, EventArgs args)
    {
        var visit = _visit;
        _dispatcher.TryEnqueue(() =>
        {
            if (!_active || visit != _visit || !ReferenceEquals(sender, Service)) return;
            ViewModel.RefreshAvailability();
            if (Service?.Available == true && !ViewModel.Busy && !ViewModel.Working) _ = ViewModel.ReloadAsync();
        });
    }

    internal void Open(MoviePilotSubscriptionCard card)
    {
        if (ViewModel.Owns(card)) _open?.Invoke(card.Subscription);
    }

    /// <summary>
    /// 主页两排的标题也是入口（2026-11-29：点「订阅·电影／订阅·电视剧」进订阅库）。
    /// 去处由外壳给，这一层只记住那份回调；订阅列表页自己建的属主不设，标题就不开门。
    /// </summary>
    internal void UseLibrary(Action<string>? openLibrary) => _openLibrary = openLibrary;

    internal void OpenLibrary(string key)
    {
        if (key.Length > 0) _openLibrary?.Invoke(key);
    }

    /// <summary>主页那两排跟随「拖动封面翻页」开关；订阅列表页自己建的属主不设，保持默认关。</summary>
    internal void ApplyDragPaging(bool enabled)
    {
        Movies.DragPaging = enabled;
        Series.DragPaging = enabled;
    }
}

/// <summary>共享订阅数据中的一排；排序不重建数据，也不增加网络请求。</summary>
public sealed partial class MoviePilotHomeRow : ObservableObject
{
    internal MoviePilotHomeRow(MoviePilotHomeSubscriptions owner, string key) { Owner = owner; Key = key; }
    internal MoviePilotHomeSubscriptions Owner { get; }
    public string Key { get; }
    public string Title => HomeLayout.FixedTitle(Key)!;
    public double RowHeight => Owner.ViewModel.RowHeight;
    internal bool IsMovie => Key == HomeLayout.MoviePilotMovies;
    internal IReadOnlyList<MoviePilotSubscriptionCard> Cards => IsMovie ? Owner.ViewModel.Movies : Owner.ViewModel.Series;

    /// <summary>主页上这一排能不能用鼠标拖动翻页，绑到两排订阅各自 <see cref="ShelfStrip.DragPaging"/>。</summary>
    [ObservableProperty]
    public partial bool DragPaging { get; set; }

    internal bool HasContent => Owner.Service?.Available == true && Owner.ViewModel.Visible == Visibility.Visible
        && (Owner.ViewModel.NoticeOpen || Cards.Count > 0);

    /// <summary>点标题：进这一排的订阅库。首页那两排接上了外壳的回调，订阅列表页自建的属主没有门。</summary>
    internal void OpenLibrary() => Owner.OpenLibrary(Key);
}
