using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;

namespace Momoka.Shell.Views;

/// <summary>
/// 演职人员卡 → 人物页的关联动画。只做前进：详情页没有缓存，返回时人物页和演职人员排都已重建，
/// 没有可靠来源；返回仍走普通导航与页面淡入。源图在准备时保留，目标照片未到时先交接这张图；
/// 失败、超时、关动画或身份变化都回普通呈现。
/// </summary>
internal static class PersonTransition
{
    private static readonly ConditionalWeakTable<Frame, Ticket> Tickets = new();

    internal static void Navigate(Page page, PosterCard? source, Action navigate)
    {
        if (source?.Card?.Item.Type != EmbyItemType.Person)
        {
            navigate();
            return;
        }

        var frame = page.Frame;
        var prepared = Prepare(frame, source);
        try { navigate(); }
        finally
        {
            if (prepared && ReferenceEquals(frame?.Content, page)) Cancel(frame);
        }
    }

    internal static bool Prepare(Frame? frame, PosterCard? source, TimeProvider? clock = null)
    {
        if (frame is null) return RejectPreparation(ConnectedMotionReason.TargetUnavailable);
        Cancel(frame, ConnectedMotionReason.Superseded);
        // 取消回执可以同步发起另一导航；外层不覆盖该回调建立的新票据。
        if (Tickets.TryGetValue(frame, out _)) return RejectPreparation(ConnectedMotionReason.Superseded);
        if (!HomeMotion.ConnectedAnimationsEnabled) return RejectPreparation(ConnectedMotionReason.Disabled);
        if (source?.Card is not { LoadedPosterArtwork: { } artwork } card || card.Item.Type != EmbyItemType.Person)
            return RejectPreparation(ConnectedMotionReason.SourceUnavailable);
        if (card.Item.Source?.IsCurrent != true) return RejectPreparation(ConnectedMotionReason.IdentityChanged);
        if (CardDetailTransition.PrimaryArtwork(card.Item) != artwork) return RejectPreparation(ConnectedMotionReason.ArtworkChanged);
        if (!CardDetailTransition.VisibleImage(source.ConnectedPoster) || source.ConnectedPoster.Source is not BitmapSource picture)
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
            // -> DetailedInfoPage.xaml.cs. Prepare before Suppress navigation, populate the same image,
            // then TryStart; forward uses the sample's default Gravity configuration.
            animation = ConnectedAnimationService.GetForCurrentView()
                .PrepareToAnimate("Momoka.Person." + Guid.NewGuid().ToString("N"), source.ConnectedPoster);
            var superseded = Tickets.TryGetValue(frame, out _);
            if (superseded || !HomeMotion.ConnectedAnimationsEnabled)
            {
                Ticket.DiscardPreparation(animation, releaseSource);
                return RejectPreparation(superseded ? ConnectedMotionReason.Superseded : ConnectedMotionReason.Disabled);
            }
            var motionClock = clock ?? TimeProvider.System;
            var preparedTimestamp = motionClock.GetTimestamp();
            ticket = new Ticket(frame, item, artwork, picture, animation, releaseSource, motionClock, preparedTimestamp);
            Tickets.Add(frame, ticket);
            ticket.Watch();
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
        ConnectedMotionLifecycle.PrepareRejected("person", "forward", reason);
        return false;
    }

    internal static bool IsPrepared(Frame frame, EmbyItem? person) =>
        person is not null && Tickets.TryGetValue(frame, out var ticket)
        && !ticket.IsResolved && ticket.Matches(person);

    internal static void Attach(Page page, EmbyItem person, Image target, Func<BitmapSource, bool>? adopt = null)
    {
        if (page.Frame is not { } frame || !Tickets.TryGetValue(frame, out var ticket)) return;
        if (!HomeMotion.ConnectedAnimationsEnabled) { Cancel(frame, ConnectedMotionReason.Disabled); return; }
        if (!ticket.Matches(person)) { Cancel(frame, ConnectedMotionReason.IdentityChanged); return; }
        if (CardDetailTransition.PrimaryArtwork(person) != ticket.Artwork) { Cancel(frame, ConnectedMotionReason.ArtworkChanged); return; }
        ticket.Attach(page, target, adopt);
    }

    internal static void Release(Page page)
    {
        if (page.Frame is { } frame) Cancel(frame);
    }

    internal static bool Started(Frame frame) => Tickets.TryGetValue(frame, out var ticket) && ticket.Started;

    internal static Action? Observe(Frame frame, Action<PersonTransitionReceipt> changed)
    {
        if (!Tickets.TryGetValue(frame, out var ticket)) return null;
        ticket.Observed += changed;
        return () => ticket.Observed -= changed;
    }

    internal static void Cancel(Frame? frame, ConnectedMotionReason reason = ConnectedMotionReason.NavigationCancelled)
    {
        if (frame is null || !Tickets.TryGetValue(frame, out var ticket)) return;
        Tickets.Remove(frame);
        ticket.Dispose(reason);
    }

    private sealed class Ticket(Frame frame, EmbyItem item, ArtworkRef artwork, BitmapSource picture,
        ConnectedAnimation animation, Action releaseSource, TimeProvider clock, long preparedTimestamp)
        : ConnectedMotionTicket<PersonTransitionReceipt>("person", frame, item, artwork, picture, animation, releaseSource, clock, preparedTimestamp)
    {
        private Page? _targetPage;
        private Image? _targetImage;

        protected override bool SourceAvailable => Item.Source?.IsCurrent == true;

        internal void Attach(Page page, Image target, Func<BitmapSource, bool>? adopt)
        {
            if (IsDisposed || IsResolved || IsStarting) return;
            DetachTargetWait();
            _targetPage = page;
            _targetImage = target;
            // x:Bind 更新可能晚于 Attach；先把来源图交出去，目标快照才有东西可抓。
            if (Picture is { } picture && target.Source is null)
            {
                adopt?.Invoke(picture);
                if (!ReferenceEquals(_targetPage, page) || !ReferenceEquals(_targetImage, target)) return;
                if (target.Source is null) target.Source = picture;
            }
            if (!ReferenceEquals(_targetPage, page) || !ReferenceEquals(_targetImage, target)) return;
            page.Loaded += OnLayout;
            if (!target.IsLoaded) target.Loaded += OnLayout;
            page.Unloaded += OnTargetUnloaded;
            page.LayoutUpdated += OnLayoutUpdated;
            TryStart();
        }

        private void OnLayout(object sender, RoutedEventArgs args) => TryStart();
        private void OnLayoutUpdated(object? sender, object args) => TryStart();
        private void OnTargetUnloaded(object sender, RoutedEventArgs args)
        {
            if (ReferenceEquals(sender, _targetPage)) CancelCurrent(ConnectedMotionReason.TargetUnavailable);
        }

        private void TryStart()
        {
            if (IsDisposed || IsResolved || IsStarting || _targetPage is not { IsLoaded: true } page || _targetImage is not { } target) return;
            if (!HomeMotion.ConnectedAnimationsEnabled) { Resolve(false, ConnectedMotionReason.Disabled); return; }
            if (!ReferenceEquals(page.Frame, Frame) || target.Visibility == Visibility.Collapsed)
            {
                Resolve(false, ConnectedMotionReason.TargetUnavailable);
                return;
            }
            if (!Matches(Item)) { Resolve(false, ConnectedMotionReason.IdentityChanged); return; }
            if (CardDetailTransition.PrimaryArtwork(Item) != Artwork) { Resolve(false, ConnectedMotionReason.ArtworkChanged); return; }
            // 页面的 Loaded 可能先于照片。只等实际挂载和第一次排版，沿用原准备期限，不强制布局。
            if (!target.IsLoaded || target.ActualWidth <= 0 || target.ActualHeight <= 0) return;
            if (!CardDetailTransition.ArrangedImage(target)) { Resolve(false, ConnectedMotionReason.TargetUnavailable); return; }
            var started = TryStart(target);
            Resolve(started, started ? ConnectedMotionReason.None : ConnectedMotionReason.StartRejected);
        }

        protected override void OnCompletionTimeout() => CancelCurrent(ConnectedMotionReason.CompletionTimeout);

        protected override void OnCompleted()
        {
            StopTimeout();
            StopWatchingPreferences();
            Report(started: true, completed: true, ConnectedMotionReason.None, terminal: true);
            CancelCurrent(ConnectedMotionReason.NavigationCancelled);
        }

        protected override PersonTransitionReceipt Receipt(ConnectedMotionState state) =>
            new(state.Started, state.Completed, state.TimedOut, state.Reason, state.Terminal, state.PrepareToStartMs, state.ElapsedMs);

        protected override void DetachTargetWait()
        {
            if (_targetPage is not { } target) return;
            target.Loaded -= OnLayout;
            if (_targetImage is { } image) image.Loaded -= OnLayout;
            target.Unloaded -= OnTargetUnloaded;
            target.LayoutUpdated -= OnLayoutUpdated;
            _targetPage = null;
            _targetImage = null;
        }

        protected override void CancelCurrent(ConnectedMotionReason reason)
        {
            if (Tickets.TryGetValue(Frame, out var current) && ReferenceEquals(current, this)) Cancel(Frame, reason);
        }
    }
}
