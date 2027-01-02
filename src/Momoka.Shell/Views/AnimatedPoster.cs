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
    internal string ActualPath => _layer?.Running == true ? "Composition" : _surface is not null ? "WriteableBitmap" : "Static";
    internal string? FallbackReason { get; private set; }
    internal int DecodedFrames { get; private set; }
    internal int ReusedFrames { get; private set; }
    internal int PaintedFrames { get; private set; }
    internal long FirstPaintedAt { get; private set; }
    internal long ReservedBytes { get; private set; }

    private PosterComposition? _layer;
    private AnimatedPngFrame[]? _layerFrames;
    private IDisposable? _layerReservation;
    private long _layerBytes;
    private int _holds;
    internal int CompositionFrames { get; private set; }
    internal int CompositionStarts { get; private set; }
    internal int CompositionStops { get; private set; }
    internal long CompositionStartedAt { get; private set; }
    internal string? CompositionFallback { get; private set; }
    internal string? CompositionEnd { get; private set; }

    internal Action RetainFrame()
    {
        _holds++;
        EndLayer("Navigation", resume: true);
        var active = true;
        return () =>
        {
            if (!active) return;
            active = false;
            _holds--;
            // 首帧可能在准备后才解出。快照完成后归还已停写的位图，外部换图会由 UpdateSource 重置原图。
            if (_holds == 0 && _surface is null && _source is not null && _image.Source is WriteableBitmap)
            {
                SetSource(_source);
                Refresh();
            }
        };
    }

    // 仅准备或取消时沿用原时钟。详情接收后立即停止写入，不等原卡的 Unloaded。
    internal void HandOffFrame(WriteableBitmap frame)
    {
        if (_holds != 0 && ReferenceEquals(_surface, frame)) Stop(keepFrame: true);
    }

    private void OnAccelerationChanged()
    {
        if (!HomeMotion.HardwareAccelerationRequested) EndLayer("Preference", resume: true);
    }

    private PosterComposition? TryCompose(AnimatedPngFrames decoded, AnimatedPngFrame[]? cycle, int index, long due)
    {
        if (_holds != 0 || !HomeMotion.HardwareAccelerationRequested || CompositionFallback is not null) return null;
        if (cycle is null || decoded.Plays != 0 || _image.Stretch != Stretch.UniformToFill
            || decoded.Width > 4096 || (decoded.Height + 2L) * decoded.FrameCount > 4096)
        {
            CompositionFallback = "Unsupported";
            return null;
        }
        try
        {
            if (_layer is null)
            {
                var delay = cycle[0].Delay;
                if (delay < MinimumFrameDelay || !cycle.All(frame => frame.Delay == delay && Opaque(frame.Pixels)))
                {
                    CompositionFallback = "TimingOrAlpha";
                    return null;
                }
                // 保守计入编码中间副本、输入流、解码表面及显存。不给可选层排队。
                var cost = 4 * (54 + 4L * decoded.Width * (decoded.Height + 2) * cycle.Length);
                _layerReservation = CardSurfaces.TryReserve(cost);
                if (_layerReservation is null)
                {
                    CompositionFallback = "Budget";
                    return null;
                }
                _layerBytes = cost;
                ReservedBytes += cost;
                _layerFrames = cycle;
                _layer = new PosterComposition(_image, decoded.Width, decoded.Height, cycle);
                HomeMotion.AccelerationChanged += OnAccelerationChanged;
            }
            if (!_layer.Ready) return null;
            if (_layer.Running) _layer.Show(index, due);
            else
            {
                _layer.Start(index, due);
                CompositionStarts++;
                CompositionStartedAt = Stopwatch.GetTimestamp();
            }
            CompositionFrames++;
            return _layer;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CompositionFallback = (_layer is null ? "Prepare" : "Start") + $"-0x{error.HResult:X8}";
            EndLayer("Rejected", resume: false);
            return null;
        }

        static bool Opaque(byte[] pixels)
        {
            for (var i = 3; i < pixels.Length; i += 4)
                if (pixels[i] != 255) return false;
            return true;
        }
    }

    private void EndLayer(string reason, bool resume)
    {
        var layer = _layer;
        if (layer is null && _layerReservation is null) return;
        _layer = null;
        HomeMotion.AccelerationChanged -= OnAccelerationChanged;
        CompositionEnd = reason;
        try
        {
            if (layer?.Running == true)
            {
                CompositionStops++;
                if (resume && _surface is { } bitmap && ReferenceEquals(_image.Source, bitmap) && _layerFrames is { } frames)
                {
                    var current = layer.Position();
                    Paint(bitmap, frames[current.Index]);
                    PaintedFrames++;
                    ReusedFrames++;
                }
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CompositionFallback = $"Resume-0x{error.HResult:X8}";
        }
        finally
        {
            _layerFrames = null;
            ReservedBytes -= _layerBytes;
            _layerBytes = 0;
            _layerReservation?.Dispose();
            _layerReservation = null;
            layer?.Dispose();
        }
    }

    private void OnSourceChanged(DependencyObject sender, DependencyProperty property)
    {
        if (!_writing) UpdateSource();
    }

    private void UpdateSource()
    {
        Stop();
        FallbackReason = CompositionEnd = CompositionFallback = null;
        CompositionStarts = CompositionStops = CompositionFrames = 0;
        CompositionStartedAt = 0;
        DecodedFrames = ReusedFrames = PaintedFrames = 0;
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
    private void OnSizeChanged(object sender, SizeChangedEventArgs args)
    {
        Refresh();
        try { _layer?.Resize(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CompositionFallback = $"Resize-0x{error.HResult:X8}";
            EndLayer("Resize", resume: true);
        }
    }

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
        // 缓存页离树后仍可能保留 XamlRoot 和上一次的视口。只在状态变化时查父链，
        // 避免把仍挂在窗口内容下的回收容器当作离屏，也不向逐帧路径增加查询。
        var root = intersects ? _image.XamlRoot : null;
        if (root is not null && _card is not null && !InWindow(root.Content)) root = null;
        ObserveRoot(root);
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
        if (FallbackReason is not null || _playback is not null || _surface is not null || _source is not { } original
            || _holds != 0 && _image.Source is WriteableBitmap) return;
        _card?.CancelPlayBackdrop("Resume");
        CompositionFallback = null;
        DecodedFrames = ReusedFrames = PaintedFrames = 0;
        FirstPaintedAt = 0;
        _playback = new();
        _ = PlayAsync(original, _playback);
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Refresh();

    private bool InWindow(UIElement content)
    {
        for (DependencyObject? node = _image; node is not null; node = VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, content)) return true;
        return false;
    }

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
            // 原预算有三份像素加一张位图。只保留一轮独立的全幅替换帧，额外字节必须立即拿到。
            var cycleBytes = 4L * decoded.Width * decoded.Height * decoded.FrameCount;
            var extra = Math.Max(0, cycleBytes - 3 * bytesToHold / 4);
            var repeat = !_preview && decoded.Plays != 1 && decoded.IndependentFrames && cycleBytes <= 1024 * 1024;
            using var extraReservation = repeat && extra > 0 ? CardSurfaces.TryReserve(extra) : null;
            var cycle = repeat && (extra == 0 || extraReservation is not null) ? new AnimatedPngFrame[decoded.FrameCount] : null;
            if (extraReservation is not null) ReservedBytes += extra;
            var bitmap = new WriteableBitmap(decoded.Width, decoded.Height);
            long due = 0;

            for (uint loop = 0; decoded.Plays == 0 || loop < decoded.Plays; loop++)
            {
                for (int index = 0; index < decoded.FrameCount; index++)
                {
                    AnimatedPngFrame? frame;
                    var countedReuse = false;
                    if (loop > 0 && cycle is not null)
                    {
                        token.ThrowIfCancellationRequested();
                        frame = cycle[index];
                        if (_layer?.Running != true)
                        {
                            ReusedFrames++;
                            countedReuse = true;
                        }
                    }
                    else
                    {
                        await DecodeSlots.WaitAsync(token).ConfigureAwait(true);
                        try { frame = await decoded.ReadFrameAsync(index, token).ConfigureAwait(true); }
                        finally { DecodeSlots.Release(); }
                        if (frame is not null && ReferenceEquals(_playback, playback))
                        {
                            DecodedFrames++;
                            if (cycle is not null) cycle[index] = frame;
                        }
                    }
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
                    var paintedAt = Stopwatch.GetTimestamp();
                    var frameDelay = frame.Delay < MinimumFrameDelay ? MinimumFrameDelay : frame.Delay;
                    var delayTicks = (long)(frameDelay.TotalSeconds * Stopwatch.Frequency);
                    due = due == 0
                        ? paintedAt + delayTicks
                        : Math.Max(due + delayTicks, paintedAt + delayTicks);
                    // 仍使用同一帧预约、时长和画质。合成仅替换像素复制与位图更新，交接与位图共用当前索引。
                    var composed = _layer?.Running == true && TryCompose(decoded, cycle, index, due) is not null;
                    if (!composed)
                    {
                        if (loop > 0 && cycle is not null && !countedReuse) ReusedFrames++;
                        Paint(bitmap, frame);
                        if (_surface is null)
                        {
                            _surface = bitmap;
                            SetSource(bitmap);
                        }
                        if (++PaintedFrames == 1) FirstPaintedAt = paintedAt;
                        if (loop > 0 || index == decoded.FrameCount - 1) TryCompose(decoded, cycle, index, due);
                    }
                    if (decoded.Plays != 0 && loop == decoded.Plays - 1 && index == decoded.FrameCount - 1)
                    {
                        ReservedBytes = bytesToHold;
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

    private void Stop(bool refreshBackdrop = false, bool keepFrame = false)
    {
        if (refreshBackdrop) _card?.BackdropTrace?.Invoke("Stop", _surface is null ? 0 : 1);
        else _card?.CancelPlayBackdrop("Stop");
        var playback = _playback;
        _playback = null;
        playback?.Cancel();
        EndLayer("Stop", resume: false);
        var surface = _surface;
        _surface = null;
        var reservation = _heldSurface;
        _heldSurface = null;
        ReservedBytes = 0;
        try
        {
            if (!keepFrame && surface is not null && ReferenceEquals(_image.Source, surface) && (_holds == 0 || _inViewport))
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
