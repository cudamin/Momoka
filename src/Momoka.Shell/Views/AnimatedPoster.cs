using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Shell.Media;

namespace Momoka.Shell.Views;

/// <summary>Supplies APNG frames to an existing Image without changing its card binding.</summary>
internal sealed class AnimatedPoster
{
    private static readonly SemaphoreSlim ActiveSlots = new(24);
    private static readonly SemaphoreSlim PreviewSlots = new(2);
    private static readonly AnimationSurfaceBudget CardSurfaces = new(192L * 1024 * 1024);
    private static readonly AnimationSurfaceBudget PreviewSurfaces = new(128L * 1024 * 1024);
    private static readonly SemaphoreSlim DecodeSlots = new(2);
    private static readonly TimeSpan MinimumFrameDelay = TimeSpan.FromMilliseconds(33);
    private readonly Image _image;
    private readonly bool _preview;
    private readonly PosterCard? _card;
    private IDisposable? _heldSurface;
    private BitmapImage? _source;
    private WriteableBitmap? _surface;
    private XamlRoot? _root;
    private Windows.Foundation.Rect _viewport;
    private List<(UIElement Owner, long Token)>? _visibility;
    private CancellationTokenSource? _playback;
    private bool _inViewport;
    private bool _writing;
    private MotionPreferenceWatch? _preferences;

    internal AnimatedPoster(Image image, ImageArrivalFade? arrival = null, bool preview = false, PosterCard? card = null)
    {
        _image = image;
        _preview = preview;
        _card = card;
        if (arrival is not null) arrival.IsUpdatingAnimatedFrame = () => _writing;
        image.RegisterPropertyChangedCallback(Image.SourceProperty, OnSourceChanged);
        image.EffectiveViewportChanged += OnViewportChanged;
        image.Loaded += OnLoaded;
        image.Unloaded += OnUnloaded;
        UpdateSource();
    }

    internal ImageSource? OriginalSource => _source ?? _image.Source;
    internal string ActualPath => _surface is not null ? "WriteableBitmap" : "Static";
    internal string? FallbackReason { get; private set; }
    internal int DecodedFrames { get; private set; }
    internal int PaintedFrames { get; private set; }
    internal long FirstPaintedAt { get; private set; }
    internal long ReservedBytes { get; private set; }

    private void OnSourceChanged(DependencyObject sender, DependencyProperty property)
    {
        if (!_writing) UpdateSource();
    }

    private void UpdateSource()
    {
        Stop();
        FallbackReason = null;
        DecodedFrames = PaintedFrames = 0;
        FirstPaintedAt = 0;
        _source = _image.Source is BitmapImage source && PosterCache.TryGetAnimation(source, out _) ? source : null;
        Refresh();
    }

    private void OnViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
    {
        _viewport = args.EffectiveViewport;
        Refresh();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        // 同一 XamlRoot 内被重新挂到另一个父级，旧父级的可见性不能再控制这张图。
        ObserveRoot(null);
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        // 同窗重挂后可能只收到上一代的卸载。重绑祖先，仍在屏上的位图和帧时钟继续用原来的一份。
        if (_image.XamlRoot is null) _viewport = default;
        else ObserveRoot(null);
        Refresh();
    }

    private void ObserveRoot(XamlRoot? root)
    {
        if (ReferenceEquals(_root, root)) return;
        if (_root is not null)
        {
            _root.Changed -= OnRootChanged;
            _image.SizeChanged -= OnSizeChanged;
            foreach (var (owner, token) in _visibility!)
                owner.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token);
            _visibility.Clear();
        }
        _root = root;
        if (_root is null) return;
        _root.Changed += OnRootChanged;
        _image.SizeChanged += OnSizeChanged;
        _visibility ??= [];
        for (DependencyObject? node = _image; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement owner)
                _visibility.Add((owner, owner.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, OnVisibilityChanged)));
    }

    private void OnVisibilityChanged(DependencyObject sender, DependencyProperty property) => Refresh();
    private void OnSizeChanged(object sender, SizeChangedEventArgs args) => Refresh();

    private void OnPreferenceChanged()
    {
        _card?.BackdropTrace?.Invoke("Preference", 0);
        Refresh();
    }

    private void Refresh()
    {
        // 尺寸刚归零时仍观察恢复，但不解码。离屏或解绑后也不再观察父级。
        var intersects = _source is not null && _viewport.Width > 0 && _viewport.Height > 0
            && (_image.ActualWidth <= 0 || _viewport.X < _image.ActualWidth)
            && (_image.ActualHeight <= 0 || _viewport.Y < _image.ActualHeight)
            && _viewport.X + _viewport.Width > 0 && _viewport.Y + _viewport.Height > 0;
        ObserveRoot(intersects ? _image.XamlRoot : null);
        _inViewport = _root is not null && _image.ActualWidth > 0 && _image.ActualHeight > 0;

        if (!_inViewport || !IsVisible())
        {
            _preferences?.Stop();
            Stop();
            return;
        }

        // 只有视口内的动态图需要观察开关，普通静图不分配监听器。
        var preferences = _preferences ??= new MotionPreferenceWatch(_image, OnPreferenceChanged);
        preferences.Start();
        if (!preferences.AnimationsEnabled || !HomeMotion.DecorativeAnimationsEnabled)
        {
            Stop(refreshBackdrop: true);
            FallbackReason = null;
            return;
        }
        if (FallbackReason is not null || _playback is not null || _surface is not null || _source is not { } original) return;
        _card?.CancelPlayBackdrop("Resume");
        DecodedFrames = PaintedFrames = 0;
        FirstPaintedAt = 0;
        _playback = new();
        _ = PlayAsync(original, _playback);
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Refresh();

    private bool IsVisible()
    {
        if (_image.XamlRoot is not { IsHostVisible: true }) return false;
        for (DependencyObject? element = _image; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is UIElement { Visibility: Visibility.Collapsed }) return false;
        }
        return true;
    }

    private async Task PlayAsync(BitmapImage original, CancellationTokenSource playback)
    {
        var token = playback.Token;
        var slots = _preview ? PreviewSlots : ActiveSlots;
        IDisposable? surfaceReservation = null;
        bool reserved = false;
        try
        {
            await slots.WaitAsync(token).ConfigureAwait(true);
            reserved = true;
            await DecodeSlots.WaitAsync(token).ConfigureAwait(true);
            AnimatedPngFrames? decoded;
            try
            {
                if (!IsCurrent(playback, original)) return;
                decoded = PosterCache.TryGetAnimation(original, out var bytes)
                    ? await AnimatedPngFrames.OpenAsync(bytes, token).ConfigureAwait(true) : null;
            }
            finally { DecodeSlots.Release(); }

            if (!IsCurrent(playback, original)) return;
            if (decoded is null)
            {
                FailFrame(playback);
                return;
            }
            // Canvas, optional restore canvas, current WriteableBitmap and temporary WIC frame.
            // Preview has its own reserve, so a full grid cannot starve the hover image or logo.
            var bytesToHold = 16L * decoded.Width * decoded.Height;
            surfaceReservation = await (_preview ? PreviewSurfaces : CardSurfaces)
                .ReserveAsync(bytesToHold, token).ConfigureAwait(true);
            if (!IsCurrent(playback, original)) return;
            ReservedBytes = bytesToHold;
            var bitmap = new WriteableBitmap(decoded.Width, decoded.Height);
            long due = 0;

            for (uint loop = 0; decoded.Plays == 0 || loop < decoded.Plays; loop++)
            {
                for (int index = 0; index < decoded.FrameCount; index++)
                {
                    await DecodeSlots.WaitAsync(token).ConfigureAwait(true);
                    AnimatedPngFrame? frame;
                    try { frame = await decoded.ReadFrameAsync(index, token).ConfigureAwait(true); }
                    finally { DecodeSlots.Release(); }
                    // 下一帧可能已解码并在等显示时刻。只记录本代的实际工作量。
                    if (frame is not null && ReferenceEquals(_playback, playback)) DecodedFrames++;
                    // Decode the next frame during the preceding frame's display interval; the deadline
                    // is carried across frames so 24/25fps still average out on a 60Hz compositor clock.
                    if (due != 0) await FrameClock.WaitAsync(due, token).ConfigureAwait(true);
                    if (!IsCurrent(playback, _surface is null ? original : bitmap))
                    {
                        if (ReferenceEquals(_playback, playback)) Stop();
                        return;
                    }
                    if (frame is null)
                    {
                        FailFrame(playback);
                        return;
                    }
                    Paint(bitmap, frame);
                    if (_surface is null)
                    {
                        _surface = bitmap;
                        SetSource(bitmap);
                    }
                    var paintedAt = Stopwatch.GetTimestamp();
                    if (++PaintedFrames == 1) FirstPaintedAt = paintedAt;
                    var frameDelay = frame.Delay < MinimumFrameDelay ? MinimumFrameDelay : frame.Delay;
                    var delayTicks = (long)(frameDelay.TotalSeconds * Stopwatch.Frequency);
                    due = due == 0
                        ? paintedAt + delayTicks
                        : Math.Max(due + delayTicks, paintedAt + delayTicks);
                    if (decoded.Plays != 0 && loop == decoded.Plays - 1 && index == decoded.FrameCount - 1)
                    {
                        _heldSurface = surfaceReservation;
                        surfaceReservation = null; // The final visible frame owns its reservation until Stop.
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            FailFrame(playback);
        }
        finally
        {
            surfaceReservation?.Dispose();
            if (reserved) slots.Release();
            if (ReferenceEquals(_playback, playback)) _playback = null;
            playback.Dispose();
        }
    }

    private void FailFrame(CancellationTokenSource playback)
    {
        if (!ReferenceEquals(_playback, playback)) return;
        // 同一张图片的解码失败只处理一次。视口和尺寸通知不能重复打开已损坏的帧。
        FallbackReason = "FrameFailed";
        Stop();
    }

    private bool IsCurrent(CancellationTokenSource playback, ImageSource expected) =>
        ReferenceEquals(_playback, playback) && ReferenceEquals(_image.Source, expected)
        && _inViewport && _preferences?.AnimationsEnabled == true && HomeMotion.DecorativeAnimationsEnabled && IsVisible();

    private static void Paint(WriteableBitmap bitmap, AnimatedPngFrame frame)
    {
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(frame.Pixels);
        bitmap.Invalidate();
    }

    private void Stop(bool refreshBackdrop = false)
    {
        if (refreshBackdrop) _card?.BackdropTrace?.Invoke("Stop", _surface is null ? 0 : 1);
        else _card?.CancelPlayBackdrop("Stop");
        var playback = _playback;
        _playback = null;
        playback?.Cancel();
        var surface = _surface;
        _surface = null;
        var reservation = _heldSurface;
        _heldSurface = null;
        ReservedBytes = 0;
        try
        {
            if (surface is not null && ReferenceEquals(_image.Source, surface))
            {
                SetSource(_source);
                if (refreshBackdrop && ReferenceEquals(_image.Source, _source))
                {
                    _card?.BackdropTrace?.Invoke("SourceReturned", _image.Opacity);
                    _card?.RefreshPlayBackdrop();
                }
            }
        }
        catch (Exception error) when (error is ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            // 已关闭的控件无法再写回，仍须归还这张图的预算，并让同一次换档通知到其他卡片。
            Momoka.Diagnostics.Log.Warn("海报", $"原图恢复时控件已不可用（0x{error.HResult:X8}）");
        }
        finally { reservation?.Dispose(); }
    }

    private void SetSource(ImageSource? source)
    {
        _writing = true;
        try { _image.Source = source; }
        finally { _writing = false; }
    }

    /// <summary>
    /// Waits for the first compositor frame at or after a deadline. A thread-pool timer rounds a 50ms
    /// frame up to the system tick (about 62ms measured in the running window), so a 20fps APNG played
    /// at 16fps with jitter. Rendering callbacks arrive once per displayed frame; appointments are carried
    /// across frames instead of restarting from the last paint, which keeps 24/25fps averaging out.
    /// The subscription exists only while at least one frame is waiting.
    /// </summary>
    private sealed class FrameClock
    {
        private static readonly object Gate = new();
        private static readonly List<Waiter> Waiting = [];
        // A deadline a few milliseconds before a callback still belongs to that callback; without a
        // tolerance a 50ms deadline lands microseconds before the third 60Hz tick and becomes 67ms.
        private static readonly long EarlyTolerance = Stopwatch.Frequency / 200;
        // 每次挂载有独立身份。即使退订失败，旧回调也不持有卡片，不能派发新一轮的帧。
        private static FrameClock? _subscription;
        private bool _active;

        internal static async Task WaitAsync(long deadline, CancellationToken token)
        {
            if (Stopwatch.GetTimestamp() + EarlyTolerance >= deadline) return;
            token.ThrowIfCancellationRequested();
            // Deliberately not RunContinuationsAsynchronously: the paint should land in this same frame.
            // Cancellation only completes the task; the awaiting UI continuation removes the appointment.
            var completion = new TaskCompletionSource();
            var waiter = new Waiter(deadline, completion);
            lock (Gate)
            {
                EnsureSubscribed();
                Waiting.Add(waiter);
            }
            using var registration = token.Register(() => completion.TrySetCanceled(token));
            try { await completion.Task.ConfigureAwait(true); }
            finally
            {
                registration.Dispose();
                Remove(waiter);
            }
        }

        private static void EnsureSubscribed()
        {
            if (_subscription is { _active: true }) return;
            _subscription?.Detach();
            if (_subscription is not null) throw new InvalidOperationException("上一轮海报帧回调未能退订");
            var clock = _subscription = new FrameClock();
            try
            {
                CompositionTarget.Rendering += clock.OnRendering;
                clock._active = true;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Momoka.Diagnostics.Log.Warn("海报", $"帧回调注册失败（0x{error.HResult:X8}）");
                clock.Detach(); // 注册可能已经部分生效。调用者按原有失败路径归还静态图。
                throw;
            }
        }

        private void Detach()
        {
            _active = false;
            try
            {
                CompositionTarget.Rendering -= OnRendering;
                _subscription = null;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // 保留失效实例供下次等待时重试退订，不阻断已到期的帧或取消清理。
                Momoka.Diagnostics.Log.Warn("海报", $"帧回调退订失败（0x{error.HResult:X8}）");
            }
        }

        private static void Remove(Waiter waiter)
        {
            lock (Gate)
            {
                if (Waiting.Remove(waiter) && Waiting.Count == 0) _subscription?.Detach();
            }
        }

        private void OnRendering(object? sender, object args)
        {
            List<Waiter>? due = null;
            lock (Gate)
            {
                if (!_active) return;
                var now = Stopwatch.GetTimestamp();
                for (var index = Waiting.Count - 1; index >= 0; index--)
                {
                    var waiter = Waiting[index];
                    if (now + EarlyTolerance < waiter.Deadline) continue;
                    Waiting.RemoveAt(index);
                    (due ??= []).Add(waiter);
                }
                if (Waiting.Count == 0) Detach();
            }
            if (due is null) return;
            foreach (var waiter in due) waiter.Completion.TrySetResult();
        }

        private sealed record Waiter(long Deadline, TaskCompletionSource Completion);
    }
}
