using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.MoviePilot;

namespace Momoka.Shell.Views;

/// <summary>订阅封面复用媒体库的原生票据寿命；只补 MoviePilot 身份与详情端点。</summary>
internal static class MoviePilotPosterTransition
{
    private static readonly ConditionalWeakTable<Frame, Ticket> Tickets = new();

    internal static void Navigate(Page page, FrameworkElement? source, ImageBrush? brush,
        MoviePilotMedia media, Action navigate)
    {
        var frame = page.Frame;
        var prepared = Prepare(frame, source, brush, media);
        try { navigate(); }
        finally { if (prepared && ReferenceEquals(frame?.Content, page)) Cancel(frame); }
    }

    internal static bool Prepare(Frame? frame, FrameworkElement? source, ImageBrush? brush, MoviePilotMedia media)
    {
        if (frame is null) return false;
        Cancel(frame, ConnectedMotionReason.Superseded);
        if (Tickets.TryGetValue(frame, out _) || !HomeMotion.ConnectedAnimationsEnabled
            || source is null || brush?.ImageSource is not BitmapSource { PixelWidth: > 0, PixelHeight: > 0 } picture
            || media.ConnectionStamp.Length == 0 || !VisibleSource(frame, source)) return false;
        Action? release = null;
        ConnectedAnimation? animation = null;
        Ticket? ticket = null;
        try
        {
            ArtworkArrival.Stop(source);
            // 平台下一帧才冻结来源。页面释放 VM 时只补回清空的同一幅图，完成/取消后还给绑定。
            var retained = true;
            var cleared = false;
            var token = brush.RegisterPropertyChangedCallback(ImageBrush.ImageSourceProperty, (_, _) =>
            {
                if (!retained || brush.ImageSource is not null) return;
                cleared = true;
                brush.ImageSource = picture;
                ArtworkArrival.Stop(source);
            });
            release = () =>
            {
                retained = false;
                brush.UnregisterPropertyChangedCallback(ImageBrush.ImageSourceProperty, token);
                if (cleared && ReferenceEquals(brush.ImageSource, picture)) brush.ImageSource = null;
                ArtworkArrival.Stop(source);
            };
            animation = ConnectedAnimationService.GetForCurrentView()
                .PrepareToAnimate("Momoka.MoviePilotPoster." + Guid.NewGuid().ToString("N"), source);
            if (Tickets.TryGetValue(frame, out _) || !HomeMotion.ConnectedAnimationsEnabled)
            {
                ConnectedSurfaceTicket<CardDetailTransitionReceipt>.DiscardPreparation(animation, release);
                return false;
            }
            var clock = TimeProvider.System;
            ticket = new(frame, media, picture, animation, release, clock, clock.GetTimestamp());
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
            }
            else ConnectedSurfaceTicket<CardDetailTransitionReceipt>.DiscardPreparation(animation, release);
            return false;
        }
    }

    private static bool VisibleSource(Frame frame, FrameworkElement source)
    {
        if (frame.Content is not FrameworkElement page || frame.XamlRoot is null
            || !ReferenceEquals(source.XamlRoot, frame.XamlRoot)) return false;
        for (DependencyObject? current = source; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, page)) return CardDetailTransition.ArrangedSurface(source);
        return false;
    }

    internal static bool IsPrepared(Frame frame, object? parameter) =>
        parameter is MoviePilotSubscriptionRequest request && (request.Subscription?.Media ?? request.Media) is { } media
        && Tickets.TryGetValue(frame, out var ticket) && !ticket.IsResolved && ticket.Matches(media)
        && request.Service.IsCurrentConnection(media.ConnectionStamp);

    private static void OnNavigating(object sender, Microsoft.UI.Xaml.Navigation.NavigatingCancelEventArgs args)
    {
        if (sender is Frame frame && !IsPrepared(frame, args.Parameter)) Cancel(frame);
    }

    internal static Action? Observe(Frame frame, Action<CardDetailTransitionReceipt> changed)
    {
        if (!Tickets.TryGetValue(frame, out var ticket)) return null;
        ticket.Observed += changed;
        return () => ticket.Observed -= changed;
    }

    internal static void Attach(MoviePilotSubscriptionPage page, MoviePilotSubscriptionRequest request, MoviePilotMedia media)
    {
        if (page.Frame is not { } frame || !Tickets.TryGetValue(frame, out var ticket)) return;
        if (!ticket.Matches(media) || !request.Service.IsCurrentConnection(media.ConnectionStamp))
        { Cancel(frame, ConnectedMotionReason.IdentityChanged); return; }
        ticket.Attach(page, request, media);
    }

    internal static void Release(MoviePilotSubscriptionPage page)
    {
        if (page.Frame is { } frame && Tickets.TryGetValue(frame, out var ticket) && ticket.Targets(page)) Cancel(frame);
    }

    internal static void Cancel(Frame? frame, ConnectedMotionReason reason = ConnectedMotionReason.NavigationCancelled)
    {
        if (frame is null || !Tickets.TryGetValue(frame, out var ticket)) return;
        Tickets.Remove(frame);
        frame.Navigating -= OnNavigating;
        ticket.Dispose(reason);
    }

    private sealed class Ticket(Frame frame, MoviePilotMedia media, BitmapSource picture, ConnectedAnimation animation,
        Action release, TimeProvider clock, long preparedTimestamp)
        : ConnectedSurfaceTicket<CardDetailTransitionReceipt>("moviepilot-poster", frame, picture, animation, release, clock, preparedTimestamp)
    {
        private MoviePilotSubscriptionPage? _target;
        private MoviePilotSubscriptionRequest? _request;
        private MoviePilotMedia? _current;

        internal bool Matches(MoviePilotMedia current) => !IsDisposed && media.ConnectionStamp == current.ConnectionStamp
            && media.MediaSource == current.MediaSource && media.MediaId == current.MediaId
            && media.Type == current.Type && media.Season == current.Season && media.PosterUrl == current.PosterUrl;
        internal bool Targets(MoviePilotSubscriptionPage page) => ReferenceEquals(_target, page);

        internal void Attach(MoviePilotSubscriptionPage page, MoviePilotSubscriptionRequest request, MoviePilotMedia current)
        {
            if (IsDisposed || IsResolved || IsStarting) return;
            DetachTargetWait();
            _target = page;
            _request = request;
            _current = current;
            page.Loaded += OnLayout;
            page.LayoutUpdated += OnLayoutUpdated;
            page.Unloaded += OnUnloaded;
            if (Picture is BitmapImage poster) page.SeedConnectedPoster(request, poster);
            page.ForceConnectedPosterLayout();
            TryStart();
        }

        private void OnLayout(object sender, RoutedEventArgs args) => TryStart();
        private void OnLayoutUpdated(object? sender, object args) => TryStart();
        private void OnUnloaded(object sender, RoutedEventArgs args) => CancelCurrent(ConnectedMotionReason.TargetUnavailable);

        private void TryStart()
        {
            if (IsDisposed || IsResolved || IsStarting || _target is not { } page || _request is not { } request || _current is not { } current) return;
            // 未 Loaded 的导航事务只允许成功抢跑；失败仍等目标第一次布局，避免拆掉 Frame 正在创建的页。
            if (!HomeMotion.ConnectedAnimationsEnabled || !Matches(current) || !page.IsConnectedPosterCurrent(request, current))
            { if (page.IsLoaded) Resolve(false, ConnectedMotionReason.IdentityChanged); return; }
            if (!CardDetailTransition.ArrangedSurface(page.ConnectedPosterSurface)) return;
            var started = TryStart(page.ConnectedPosterSurface);
            if (started || page.IsLoaded) Resolve(started, started ? ConnectedMotionReason.None : ConnectedMotionReason.StartRejected);
        }

        protected override void CancelCurrent(ConnectedMotionReason reason)
        {
            if (Tickets.TryGetValue(Frame, out var current) && ReferenceEquals(current, this)) Cancel(Frame, reason);
        }
        protected override void OnCompletionTimeout() => CancelCurrent(ConnectedMotionReason.CompletionTimeout);
        protected override void OnCompleted()
        {
            Report(started: true, completed: true, ConnectedMotionReason.None, terminal: true);
            CancelCurrent(ConnectedMotionReason.NavigationCancelled);
        }
        protected override CardDetailTransitionReceipt Receipt(ConnectedMotionState state) =>
            new("forward", state.Started, state.Completed, state.TimedOut, state.Reason, state.Terminal, state.PrepareToStartMs, state.ElapsedMs);
        protected override void DetachTargetWait()
        {
            if (_target is not { } page) return;
            page.Loaded -= OnLayout;
            page.LayoutUpdated -= OnLayoutUpdated;
            page.Unloaded -= OnUnloaded;
        }
    }
}
