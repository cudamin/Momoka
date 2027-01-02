using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;
using Windows.Foundation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>返回沿本次导航恢复的可见容器。只读页面自己的恢复状态，不为动画造卡或滚动。</summary>
internal interface IConnectedPosterPage
{
    void ConfigureForward(ConnectedAnimation animation) { }
    object? PosterReturnKey { get; }
    bool PosterLayoutReady { get; }
    PosterCard? ReturningPoster(string identity, PosterCard? original);
}

/// <summary>仅连接已显示的同项海报；弱源、Frame和账号身份限定寿命，缺目标直接沿原导航呈现。</summary>
internal static class CardDetailTransition
{
    private static readonly ConditionalWeakTable<Frame, Ticket> Tickets = new();

    internal static void Navigate(Page page, PosterCard? source, Action navigate)
    {
        var frame = page.Frame;
        var prepared = source is not null && Prepare(frame, source);
        try { navigate(); }
        finally
        {
            if (prepared && ReferenceEquals(frame?.Content, page)) Cancel(frame);
        }
    }

    internal static void Release(DetailPage page)
    {
        if (page.Frame is { } frame && Tickets.TryGetValue(frame, out var ticket)
            && !ticket.IsReturning && !ticket.DepartsFrom(page)) Cancel(frame);
    }

    internal static bool Prepare(Frame? frame, PosterCard? source, TimeProvider? clock = null)
    {
        if (frame is null) return RejectPreparation(ConnectedMotionReason.TargetUnavailable);
        Cancel(frame, ConnectedMotionReason.Superseded);
        // 取消回执可以同步发起另一导航；它创建的新票据不能被外层 Prepare 覆盖或取消。
        if (Tickets.TryGetValue(frame, out _)) return RejectPreparation(ConnectedMotionReason.Superseded);
        if (!HomeMotion.ConnectedAnimationsEnabled) return RejectPreparation(ConnectedMotionReason.Disabled);
        if (source?.Card is not { LoadedPosterArtwork: { } artwork } card || !VideoDetail(card.Item))
            return RejectPreparation(ConnectedMotionReason.SourceUnavailable);
        // 聚合主页可打开任一在线账号；默认账号切换不撤销原身份，退出／重登才失效。
        if (card.Item.Source?.IsAvailable != true) return RejectPreparation(ConnectedMotionReason.IdentityChanged);
        if (PrimaryArtwork(card.Item) != artwork) return RejectPreparation(ConnectedMotionReason.ArtworkChanged);
        if (!VisibleSource(frame, source) || source.ConnectedPoster.Source is not BitmapSource picture)
            return RejectPreparation(ConnectedMotionReason.SourceUnavailable);
        var item = card.Item;
        Action? releaseSource = null;
        ConnectedAnimation? animation = null;
        Ticket? ticket = null;
        try
        {
            releaseSource = source.RetainConnectedPoster();
            // WinUI Gallery, Microsoft (MIT), 6de91feccadfbb0a796b71caedead5a2284f730e:
            // WinUIGallery/SampleSupport/SamplePages/ItemsRepeaterCollectionPage.xaml.cs
            // -> DetailedInfoPage.xaml.cs. Keep the sample's native forward/default and return/Direct.
            // Prepare before Suppress navigation, populate the same image, then TryStart.
            // 飞行画的是平台给端点截的快照：CreateSnapshotBrush 用 VisualSurface 截元素的 primary visual。
            // 有圆角又有孩子的 Border，圆角裁剪层（BOTTOMCLIP_RoundedCorners）挂在这个 visual 底下，跟着进快照；
            // 裸 Image 的圆角来自外层 Art／PosterStill，截不进去，飞行中四角变直。所以前进／返回五处端点都交
            // PosterSurface（microsoft-ui-xaml winui3/release/2.5.1，ba3a8d59e6de4e2b86ca4f61c78bc26ccf129afd：
            // src/dxaml/xcp/components/animation/ConnectedAnimation.cpp、components/comptree/HWCompNodeWinRT.cpp、
            // core/core/elements/framework.cpp 的 UpdateRequiresCompNodeForRoundedCorners）。
            // 2026-11-21 改回 Image 只是排查「无动画」的试验，真因是来源身份判定；圆角按用户令（2026-12-01）恢复。
            animation = ConnectedAnimationService.GetForCurrentView().PrepareToAnimate("Momoka.CardDetail." + Guid.NewGuid().ToString("N"), source.ConnectedPosterSurface);
            (frame.Content as IConnectedPosterPage)?.ConfigureForward(animation);
            var superseded = Tickets.TryGetValue(frame, out _);
            if (superseded || !HomeMotion.ConnectedAnimationsEnabled)
            {
                Ticket.DiscardPreparation(animation, releaseSource);
                return RejectPreparation(superseded ? ConnectedMotionReason.Superseded : ConnectedMotionReason.Disabled);
            }
            var motionClock = clock ?? TimeProvider.System;
            var preparedTimestamp = motionClock.GetTimestamp();
            ticket = new Ticket(frame, item, source, artwork, picture, animation, releaseSource, motionClock, preparedTimestamp);
            Tickets.Add(frame, ticket);
            ticket.Watch();
            frame.Navigating += OnNavigating;
            return true;
        }
        catch (Exception)
        {
            if (ticket is not null)
            {
                if (Tickets.TryGetValue(frame, out var current) && ReferenceEquals(current, ticket))
                    Cancel(frame, ConnectedMotionReason.PrepareFailed);
                ticket.Dispose(ConnectedMotionReason.PrepareFailed);
                return false; // 已有生命周期结算，不再写第二个 PrepareFailed 阶段。
            }
            Ticket.DiscardPreparation(animation, releaseSource);
            return RejectPreparation(ConnectedMotionReason.PrepareFailed);
        }
    }

    private static bool RejectPreparation(ConnectedMotionReason reason)
    {
        ConnectedMotionLifecycle.PrepareRejected("card", "forward", reason);
        return false;
    }

    private static void OnNavigating(object sender, Microsoft.UI.Xaml.Navigation.NavigatingCancelEventArgs args)
    {
        if (sender is Frame frame) NavigationStarted(frame, args.Parameter, args.NavigationMode == Microsoft.UI.Xaml.Navigation.NavigationMode.Back);
    }

    internal static bool IsPrepared(Frame frame, object? parameter) =>
        parameter is DetailRequest request && Tickets.TryGetValue(frame, out var ticket) && !ticket.IsResolved && ticket.Matches(request.Item);

    internal static void Attach(DetailPage page, EmbyItem item)
    {
        if (page.Frame is not { } frame || !Tickets.TryGetValue(frame, out var ticket)) return;
        if (!HomeMotion.ConnectedAnimationsEnabled) { Cancel(frame, ConnectedMotionReason.Disabled); return; }
        if (!ticket.Matches(item)) { Cancel(frame, ConnectedMotionReason.IdentityChanged); return; }
        ticket.Attach(page);
    }

    internal static bool BeginReturn(DetailPage page)
    {
        if (page.Frame is not { } frame || !Tickets.TryGetValue(frame, out var ticket)) return false;
        return ticket.BeginReturn(page);
    }

    internal static void CompleteReturn(Frame frame)
    {
        if (Tickets.TryGetValue(frame, out var ticket)) ticket.CompleteReturn();
    }

    internal static bool Returning(Frame frame) => Tickets.TryGetValue(frame, out var ticket) && ticket.IsReturning;
    internal static bool Started(Frame frame) => Tickets.TryGetValue(frame, out var ticket) && ticket.Started;
    internal static Action? Observe(Frame frame, Action<CardDetailTransitionReceipt> changed)
    {
        if (!Tickets.TryGetValue(frame, out var ticket)) return null;
        ticket.Observed += changed;
        return () => ticket.Observed -= changed;
    }

    internal static void NavigationStarted(Frame frame, object? parameter, bool goingBack)
    {
        if (!Tickets.TryGetValue(frame, out var ticket)) return;
        if (goingBack && ticket.IsReturning || parameter is DetailRequest request && ticket.Matches(request.Item) && !ticket.IsResolved) return;
        Cancel(frame);
    }

    internal static void Cancel(Frame? frame, ConnectedMotionReason reason = ConnectedMotionReason.NavigationCancelled)
    {
        if (frame is null || !Tickets.TryGetValue(frame, out var ticket)) return;
        Tickets.Remove(frame);
        frame.Navigating -= OnNavigating;
        ticket.Dispose(reason);
    }

    private static bool VideoDetail(EmbyItem item) => item.Type is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Season;

    internal static ArtworkRef? PrimaryArtwork(EmbyItem item) => EmbyImageStore.TagFor(item, EmbyImageStore.Primary) is { } tag
        ? new(EmbyImageStore.ImageItemId(item, EmbyImageStore.Primary), EmbyImageStore.Primary, tag) : null;

    internal static bool VisibleImage(Image image) => image.IsLoaded && ArrangedImage(image);

    /// <summary>
    /// Repeater 回收可能把仍在屏上的海报标为未 Loaded（与 PosterCard、ImageArrivalFade 的处理一致）。
    /// 来源以当前页里的真实几何为准；同时核对所属页面与 XamlRoot，不能借离树容器残留的尺寸起跑。
    /// 仅在准备前和返回落点使用，前进导航后来源正常离树不受此约束。
    /// </summary>
    private static bool VisibleSource(Frame frame, PosterCard source)
    {
        var image = source.ConnectedPoster;
        if (frame.Content is not FrameworkElement page || frame.XamlRoot is null
            || !ReferenceEquals(image.XamlRoot, frame.XamlRoot)) return false;

        for (DependencyObject? current = image; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, page)) return ArrangedImage(image);
        return false;
    }

    /// <summary>
    /// 已经排过版、画得出画面的目标图 —— 与 <see cref="VisibleImage"/> 只差「Loaded」那一位。
    /// Gallery 的样例在目标页 OnNavigatedTo 里就 TryStart，那时目标还没 Loaded 但已经在树里；
    /// 详情页在 <see cref="DetailPage.ForceConnectedLayout"/> 里先排过一遍，位置与尺寸是真的，
    /// 于是这里读到的是真实的落点，而不是一个还没量过的 0×0。
    /// </summary>
    internal static bool ArrangedImage(Image image) =>
        image.Source is BitmapSource { PixelWidth: > 0, PixelHeight: > 0 } && ArrangedSurface(image);

    internal static bool ArrangedSurface(FrameworkElement surface)
    {
        if (surface.XamlRoot?.Content is not UIElement root || surface.ActualWidth <= 0 || surface.ActualHeight <= 0) return false;
        for (DependencyObject? current = surface; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is UIElement { Visibility: Visibility.Collapsed }) return false;
        try
        {
            var bounds = surface.TransformToVisual(root).TransformBounds(new Rect(0, 0, surface.ActualWidth, surface.ActualHeight));
            if (root is not FrameworkElement host) return false;
            var left = Math.Max(0, bounds.Left);
            var top = Math.Max(0, bounds.Top);
            var right = Math.Min(host.ActualWidth, bounds.Right);
            var bottom = Math.Min(host.ActualHeight, bounds.Bottom);
            for (var ancestor = VisualTreeHelper.GetParent(surface); ancestor is not null; ancestor = VisualTreeHelper.GetParent(ancestor))
            {
                if (ancestor is not FrameworkElement viewport || ancestor is not (ScrollView or ScrollViewer)) continue;
                var clip = viewport.TransformToVisual(root).TransformBounds(new Rect(0, 0, viewport.ActualWidth, viewport.ActualHeight));
                left = Math.Max(left, clip.Left);
                top = Math.Max(top, clip.Top);
                right = Math.Min(right, clip.Right);
                bottom = Math.Min(bottom, clip.Bottom);
            }
            return right > left && bottom > top;
        }
        catch (Exception) { return false; }
    }

    private sealed class Ticket(Frame frame, EmbyItem item, PosterCard source, ArtworkRef artwork, BitmapSource picture,
        ConnectedAnimation animation, Action releaseSource, TimeProvider clock, long preparedTimestamp)
        : ConnectedMotionTicket<CardDetailTransitionReceipt>("card", frame, item, artwork, picture, animation, releaseSource, clock, preparedTimestamp)
    {
        private readonly WeakReference<PosterCard> _source = new(source);
        private readonly WeakReference<FrameworkElement>? _sourcePage = frame.Content is FrameworkElement page ? new(page) : null;
        private readonly WeakReference<object>? _returnKey = frame.Content is IConnectedPosterPage { PosterReturnKey: { } key } ? new(key) : null;
        private EventHandler<object>? _returnRendering;
        private PosterCard? _landing;
        private Rect _landingBounds;
        private Border? _covered;
        private DetailPage? _target;
        private bool _returnQueued;
        private FrameworkElement? _returnPage;
        private RoutedEventHandler? _returnPageLoaded;
        private EventHandler<object>? _returnPageLayout;
        private bool _returnRetryQueued;

        internal bool IsReturning { get; private set; }
        protected override bool SourceAvailable => Item.Source?.IsAvailable == true;

        internal void Attach(DetailPage page)
        {
            if (IsDisposed || IsResolved || IsStarting) return;
            DetachTargetWait();
            _target = page;
            // 先订阅再抢排：强制布局这一趟若自己抬起 LayoutUpdated，抢跑不会漏掉。
            page.Loaded += OnLayout;
            page.Unloaded += OnTargetUnloaded;
            page.LayoutUpdated += OnLayoutUpdated;

            if (PrimaryArtwork(Item) == Artwork && page.ViewModel.CurrentItem is { } current
                && Matches(current) && PrimaryArtwork(current) == Artwork && Picture is { } picture)
            {
                page.StopConnectedPosterArrival();
                // 封面那一格显不显示、多大，问的是视图模型的 PageWidth；平时它要等第一次布局量到
                // Body 才写。这一句先把这个数交过去，好让下面那次抢排把目标排对。
                page.SeedConnectedLayoutWidth();
                // x:Bind更新可能晚于Loaded；此处同步供平台生成目标快照。
                if ((picture is WriteableBitmap || page.ViewModel.StillImage is not BitmapSource { PixelWidth: > 0, PixelHeight: > 0 })
                    && page.ViewModel.UseConnectedPoster(Item, picture))
                {
                    if (picture is WriteableBitmap frame && _source.TryGetTarget(out var card))
                        card.PosterAnimation.HandOffFrame(frame);
                    page.ConnectedPoster.Source = picture;
                }
                page.ForceConnectedLayout();
            }

            // 抢在 Loaded 之前起跑：平台的补间由合成器画，这一页接下来那点构造/提交不挡它。
            // 排不出来或身份对不上时这一句什么都不做，判定仍留给下面的 TryStart 与 Loaded／LayoutUpdated。
            TryStartEarly();
            TryStart();
        }

        /// <summary>
        /// Loaded 之前抢跑一次。Gallery 的样例就是在目标页的 OnNavigatedTo 里 TryStart 的，本项目的
        /// 详情页却一直等到 Loaded 才启动 —— 点击到动画起跑之间因此空着约两百毫秒，用户读作
        /// 「点击封面后会卡一下才会触发动画」（2026-11-15）。
        /// <para>
        /// 抢跑只在「目标已经排过版、图就在手上、身份与图版本都对得上」时发出去；任何一条不满足都只是
        /// 这一趟不抢 —— 判定与回退仍留给 Loaded／LayoutUpdated，新页还在创建时不能把票据判死
        /// （2026-11-13 的 Frame 创建打断回归）。
        /// </para>
        /// </summary>
        private void TryStartEarly()
        {
            if (IsDisposed || IsResolved || IsStarting || _target is not { } target || target.IsLoaded) return;
            if (!HomeMotion.ConnectedAnimationsEnabled) return;
            if (Item.Source?.IsAvailable != true) return;
            if (target.ViewModel.CurrentItem is not { } current || !Matches(current)) return;
            if (PrimaryArtwork(current) != Artwork) return;
            if (!_source.TryGetTarget(out var source) || source.Card is not { } card) return;
            if (!Matches(card.Item) || PrimaryArtwork(card.Item) != Artwork) return;
            if (!ArrangedImage(target.ConnectedPoster)) return;

            target.StopConnectedPosterArrival();
            if (TryStart(target.ConnectedPosterSurface)) Resolve(true, ConnectedMotionReason.None);
        }

        private void OnLayout(object sender, RoutedEventArgs args) => TryStart();

        private void OnLayoutUpdated(object? sender, object args)
        {
            // 第一次布局落定时页面往往还没 Loaded：这一拍目标已经有真实位置，可以按 Gallery 的顺序
            // 抢跑；等 Loaded 才启动会白等一百多毫秒（见 TryStartEarly）。
            if (_target is { IsLoaded: false }) TryStartEarly();
            else TryStart();
        }
        private void OnTargetUnloaded(object sender, RoutedEventArgs args)
        {
            if (ReferenceEquals(sender, _target)) CancelCurrent(ConnectedMotionReason.TargetUnavailable);
        }

        private void TryStart()
        {
            // OnNavigatedTo尚在Frame事务里；取消/普通淡入同样等Loaded，不能拆正在创建的新页。
            if (IsDisposed || IsResolved || IsStarting || _target is not { IsLoaded: true } target) return;
            if (!HomeMotion.ConnectedAnimationsEnabled) { Resolve(false, ConnectedMotionReason.Disabled); return; }
            if (Item.Source?.IsAvailable != true || target.ViewModel.CurrentItem is { } item && !Matches(item))
            { Resolve(false, ConnectedMotionReason.IdentityChanged); return; }
            if (target.ViewModel.CurrentItem is { } current && PrimaryArtwork(current) != Artwork)
            { Resolve(false, ConnectedMotionReason.ArtworkChanged); return; }
            if (!_source.TryGetTarget(out var source) || source.Card is not { } card)
            { Resolve(false, ConnectedMotionReason.SourceUnavailable); return; }
            if (!Matches(card.Item)) { Resolve(false, ConnectedMotionReason.IdentityChanged); return; }
            if (PrimaryArtwork(card.Item) != Artwork) { Resolve(false, ConnectedMotionReason.ArtworkChanged); return; }
            if (target.ViewModel.CurrentItem is null || !VisibleImage(target.ConnectedPoster)) return;
            target.StopConnectedPosterArrival();
            var started = TryStart(target.ConnectedPosterSurface);
            Resolve(started, started ? ConnectedMotionReason.None : ConnectedMotionReason.StartRejected);
        }

        protected override void OnCompletionTimeout()
        {
            var generation = Generation;
            Report(started: true, completed: false, ConnectedMotionReason.CompletionTimeout, terminal: true);
            if (IsDisposed || generation != Generation) return;
            StopAnimation();
            StopWatchingPreferences();
        }

        internal bool BeginReturn(DetailPage page)
        {
            if (IsDisposed || !IsResolved || IsReturning) return false;
            if (!HomeMotion.ConnectedAnimationsEnabled) return RejectReturn(ConnectedMotionReason.Disabled);
            if (page.ViewModel.CurrentItem is not { } item || !Matches(item))
                return RejectReturn(ConnectedMotionReason.IdentityChanged);
            if (PrimaryArtwork(item) != Artwork) return RejectReturn(ConnectedMotionReason.ArtworkChanged);
            _source.TryGetTarget(out var original);
            if (_returnKey is null)
            {
                if (original?.Card is not { } card || _sourcePage?.TryGetTarget(out _) != true)
                    return RejectReturn(ConnectedMotionReason.SourceUnavailable);
                if (!Matches(card.Item)) return RejectReturn(ConnectedMotionReason.IdentityChanged);
                if (PrimaryArtwork(card.Item) != Artwork || card.LoadedPosterArtwork is { } loaded && loaded != Artwork)
                    return RejectReturn(ConnectedMotionReason.ArtworkChanged);
            }
            else if (!_returnKey.TryGetTarget(out _)) return RejectReturn(ConnectedMotionReason.TargetUnavailable);
            if (!VisibleImage(page.ConnectedPoster)) return RejectReturn(ConnectedMotionReason.TargetUnavailable);
            var returnPrepared = false;
            try
            {
                var previousGeneration = Generation;
                Report(Started, completed: false, ConnectedMotionReason.Superseded, terminal: true);
                if (IsDisposed || previousGeneration != Generation) return false;
                StopAnimation();
                // 落点必须是卡片的静止几何：指针还停在刚点过的卡上时，按下回弹的卡片缩放可能仍在收尾，
                // 平台会按当时的状态算终点；这里先把卡片缩放归 1，避免返回落地时跟着缩一下。
                if (_returnKey is null) original!.SettleForConnectedReturn();
                var returning = ConnectedAnimationService.GetForCurrentView().PrepareToAnimate("Momoka.CardDetail.Return." + Guid.NewGuid().ToString("N"), page.ConnectedPosterSurface);
                if (IsDisposed || previousGeneration != Generation || !HomeMotion.ConnectedAnimationsEnabled)
                {
                    DiscardPreparation(returning);
                    return false;
                }
                Animation = returning;
                Lifecycle = new("card", "return", Clock, Clock.GetTimestamp());
                Lifecycle.Prepared();
                IsReturning = true;
                Started = false;
                returnPrepared = true;
                Animation.Configuration = new DirectConnectedAnimationConfiguration();
                _returnQueued = false;
                Generation++;
                WatchPreferences();
                BeginTimeout(1200, ReturnTimedOut);
                return true;
            }
            catch (Exception)
            {
                CancelCurrent(ConnectedMotionReason.PrepareFailed);
                return returnPrepared ? false : RejectReturn(ConnectedMotionReason.PrepareFailed);
            }
        }

        private void ReturnTimedOut()
        {
            var generation = Generation;
            var reason = Started ? ConnectedMotionReason.CompletionTimeout : ConnectedMotionReason.PrepareTimeout;
            Report(Started, completed: false, reason, terminal: true);
            if (!IsDisposed && generation == Generation) CancelCurrent(reason);
        }

        private static bool RejectReturn(ConnectedMotionReason reason)
        {
            ConnectedMotionLifecycle.PrepareRejected("card", "return", reason);
            return false;
        }

        internal void CompleteReturn()
        {
            if (!IsReturning || _returnQueued) return;
            _returnQueued = true;
            var generation = Generation;
            if (_returnKey is not null)
            {
                // Navigated 早于 OnNavigatedTo。布局、滚动和焦点交还可能分别经过多个合成帧。
                _returnRendering = (_, _) => TryStartReturn(generation);
                CompositionTarget.Rendering += _returnRendering;
                return;
            }
            if (!Frame.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => TryStartReturn(generation)))
                Cancel(Frame, ConnectedMotionReason.TargetUnavailable);
        }

        /// <summary>
        /// 返回的落点在主页从 Frame 缓存恢复之后才成立：第一次布局、滚动位置恢复都晚于 Navigated。
        /// 前进有四道机会（Early、Loaded、LayoutUpdated、TryStart），返回从前只排一次低优先级回调就判死，
        /// 于是最常见的结局是「封面没飞，整页淡一下」。这里让返回也等目标真正排好版再起跑；
        /// 只对「源还在、只是还没上树或还没量出尺寸」这类暂时状态重试，身份、图版本、源图缺失仍是终态。
        /// </summary>
        private void TryStartReturn(int generation)
        {
            if (IsDisposed || generation != Generation || !IsReturning || Started || IsStarting) return;

            _source.TryGetTarget(out var source);
            ConnectedMotionReason? reason;
            try { reason = _returnKey is null ? ReturnFailure() : LocateLanding(ref source); }
            catch (Exception) { reason = ConnectedMotionReason.TargetUnavailable; } // 容器在查询或变换期间已离树，恢复底图并结束等待。
            if (IsDisposed || generation != Generation) return;
            if (reason is null) return;
            if (reason == ConnectedMotionReason.None)
            {
                var started = false;
                Uncover();
                if (source is not null)
                    started = TryStart(source.ConnectedPosterSurface);
                else reason = ConnectedMotionReason.SourceUnavailable;

                if (IsDisposed || generation != Generation) return;
                if (started)
                {
                    Started = true;
                    DetachReturnWait();
                    // 深滚重建可耗尽准备时间；与前进一样，已启动的动画单独等待完成回执。
                    BeginTimeout(1200, ReturnTimedOut);
                    BrowsePresentation.ResolveConnectedMotion(Frame, true);
                    ReportStarted();
                    return;
                }
                if (reason == ConnectedMotionReason.None) reason = ConnectedMotionReason.StartRejected;
            }

            if (_returnKey is null && IsReturnRetryable(reason.Value))
            {
                WatchReturnPage(generation);
                return;
            }

            Report(false, completed: false, reason.Value, terminal: true);
            if (!IsDisposed) Cancel(Frame, reason.Value);
        }

        // null 表示页面还在恢复，等待下一次提交。失效、取消与超时都走同一条退订路径。
        private ConnectedMotionReason? LocateLanding(ref PosterCard? source)
        {
            if (!HomeMotion.ConnectedAnimationsEnabled) return ConnectedMotionReason.Disabled;
            if (!Matches(Item)) return ConnectedMotionReason.IdentityChanged;
            if (Frame.Content is not IConnectedPosterPage page || _returnKey?.TryGetTarget(out var key) != true
                || !ReferenceEquals(key, page.PosterReturnKey)) return ConnectedMotionReason.TargetUnavailable;
            var prior = _landing;
            _landing = null;
            source = page.ReturningPoster(Item.IdentityKey, source);
            if (!ReferenceEquals(_covered, source?.ConnectedPosterSurface)) Uncover();
            if (source?.Card is not { } card) return page.PosterLayoutReady ? ConnectedMotionReason.SourceUnavailable : null;
            if (!Matches(card.Item)) return ConnectedMotionReason.IdentityChanged;
            if (PrimaryArtwork(card.Item) != Artwork || card.LoadedPosterArtwork is { } loaded && loaded != Artwork)
                return ConnectedMotionReason.ArtworkChanged;
            // 原生服务在 TryStart 前仍显示详情快照。恢复布局时只遮住同一张底图，命中与焦点留在原控件。
            if (_covered is null && source.ConnectedPosterSurface is { Opacity: 1 } surface)
            {
                _covered = surface;
                surface.Opacity = 0;
            }
            if (!page.PosterLayoutReady || card.LoadedPosterArtwork is null && card.ImagePending) return null;
            if (card.LoadedPosterArtwork != Artwork || !VisibleSource(Frame, source)) return ConnectedMotionReason.SourceUnavailable;
            if (!ReferenceEquals(prior, source)) source.SettleForConnectedReturn();
            var poster = source.ConnectedPoster;
            var bounds = poster.TransformToVisual(Frame).TransformBounds(new Rect(0, 0, poster.ActualWidth, poster.ActualHeight));
            var stable = ReferenceEquals(prior, source) && Math.Abs(bounds.X - _landingBounds.X) <= 0.5
                && Math.Abs(bounds.Y - _landingBounds.Y) <= 0.5 && Math.Abs(bounds.Width - _landingBounds.Width) <= 0.5
                && Math.Abs(bounds.Height - _landingBounds.Height) <= 0.5;
            _landing = source;
            _landingBounds = bounds;
            return stable ? ConnectedMotionReason.None : null;
        }

        /// <summary>源图还在、只是目标还没上树或还没排版；源图本身没了就不该等到超时。</summary>
        private bool IsReturnRetryable(ConnectedMotionReason reason) =>
            reason == ConnectedMotionReason.SourceUnavailable
            && _source.TryGetTarget(out var source)
            && source.ConnectedPoster.Source is BitmapSource;

        /// <summary>
        /// 订阅目标页的 Loaded 与 LayoutUpdated；两者任一落定都只排一次低优先级重试。
        /// 重试失败不会报回执，也不会在这里取消——1200ms 的准备超时仍是唯一的兜底。
        /// </summary>
        private void WatchReturnPage(int generation)
        {
            if (_returnPage is not null) return;
            if (Frame.Content is not FrameworkElement page) return;

            _returnPage = page;
            _returnPageLoaded = (_, _) => QueueReturnRetry(generation);
            _returnPageLayout = (_, _) => QueueReturnRetry(generation);
            page.Loaded += _returnPageLoaded;
            page.LayoutUpdated += _returnPageLayout;
        }

        private void QueueReturnRetry(int generation)
        {
            if (IsDisposed || generation != Generation || !IsReturning || Started || _returnRetryQueued) return;
            _returnRetryQueued = true;
            if (!Frame.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                _returnRetryQueued = false;
                TryStartReturn(generation);
            })) _returnRetryQueued = false;
        }

        private void Uncover()
        {
            if (_covered is not { } surface) return;
            _covered = null;
            surface.Opacity = 1;
        }

        protected override void DetachReturnWait()
        {
            Uncover();
            if (_returnRendering is not null) CompositionTarget.Rendering -= _returnRendering;
            _returnRendering = null;
            _landing = null;
            if (_returnPage is not { } page) return;
            if (_returnPageLoaded is not null) page.Loaded -= _returnPageLoaded;
            if (_returnPageLayout is not null) page.LayoutUpdated -= _returnPageLayout;
            _returnPage = null;
            _returnPageLoaded = null;
            _returnPageLayout = null;
            _returnRetryQueued = false;
        }

        private ConnectedMotionReason ReturnFailure()
        {
            if (!HomeMotion.ConnectedAnimationsEnabled) return ConnectedMotionReason.Disabled;
            if (!ReturnPageMatches) return ConnectedMotionReason.TargetUnavailable;
            if (Item.Source?.IsAvailable != true) return ConnectedMotionReason.IdentityChanged;
            if (!_source.TryGetTarget(out var source) || source.Card is not { } card) return ConnectedMotionReason.SourceUnavailable;
            if (!Matches(card.Item)) return ConnectedMotionReason.IdentityChanged;
            if (card.LoadedPosterArtwork != Artwork || PrimaryArtwork(card.Item) != Artwork) return ConnectedMotionReason.ArtworkChanged;
            return VisibleSource(Frame, source) ? ConnectedMotionReason.None : ConnectedMotionReason.SourceUnavailable;
        }

        protected override void OnCompleted()
        {
            var generation = Generation;
            StopAnimation();
            StopTimeout();
            Report(started: true, completed: true, ConnectedMotionReason.None, terminal: true);
            if (IsDisposed || generation != Generation) return;
            if (IsReturning) CancelCurrent(ConnectedMotionReason.NavigationCancelled);
            else StopWatchingPreferences();
        }

        protected override CardDetailTransitionReceipt Receipt(ConnectedMotionState state) =>
            new(IsReturning ? "return" : "forward", state.Started, state.Completed, state.TimedOut,
                state.Reason, state.Terminal, state.PrepareToStartMs, state.ElapsedMs);

        protected override void DetachTargetWait()
        {
            if (_target is not { } target) return;
            target.Loaded -= OnLayout;
            target.Unloaded -= OnTargetUnloaded;
            target.LayoutUpdated -= OnLayoutUpdated;
            _target = null;
        }

        protected override void CancelCurrent(ConnectedMotionReason reason)
        {
            if (Tickets.TryGetValue(Frame, out var current) && ReferenceEquals(current, this)) Cancel(Frame, reason);
        }

        internal bool ReturnPageMatches => _sourcePage?.TryGetTarget(out var page) == true && ReferenceEquals(Frame.Content, page);
        internal bool DepartsFrom(DetailPage page) => !IsResolved && _sourcePage?.TryGetTarget(out var source) == true && ReferenceEquals(source, page);
    }
}
