namespace Momoka.Shell;

internal readonly record struct MotionCaptureTiming(int Index, double StartMs, double EndMs,
    double CaptureMs, double? IntervalMs, int ThreadId);

internal sealed record MotionCaptureRegion(MotionMarkerRegion Area, double MeasuredAtMs);

/// <summary>保留原位捕获的像素，整段采样结束后再编码；失败仍保存余下证据。</summary>
internal sealed class MotionImageWrites
{
    private readonly List<Func<Task>> _writes = [];
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _flushing;

    // 由拥有本轮页面的UI流程串行入队与封口；只保存工厂，不提前启动编码任务。
    internal void Add(Func<Task> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (_flushing) throw new InvalidOperationException("动效截图已开始保存，不能继续追加");
        _writes.Add(write);
    }

    internal Task FlushAsync()
    {
        if (!_flushing)
        {
            _flushing = true;
            _ = FlushCoreAsync();
        }
        return _completion.Task;
    }

    private async Task FlushCoreAsync()
    {
        var failures = new List<Exception>();
        try
        {
            foreach (var write in _writes)
                try { await write(); }
                catch (Exception error) { failures.Add(error); }
        }
        finally { _writes.Clear(); }
        if (failures.Count == 0) _completion.SetResult();
        else _completion.SetException(new AggregateException("动效截图保存失败", failures));
    }
}

/// <summary>采样前预备独立像素帧；128MiB仅限制预分配，耗尽后继续分配并保留每一帧，不能截断证据。</summary>
internal sealed class MotionFrameBuffers
{
    private const long MaximumPreparedBytes = 128L * 1024 * 1024;
    // 覆盖x64数组头、对齐、引用与本对象的保守余量；预算在分配引用表和像素前统一检查。
    private const int ArrayOverheadBytes = 64;
    private readonly int _width;
    private readonly int _height;
    private readonly int _byteLength;
    private readonly byte[][] _frames;
    private int _next;

    internal MotionFrameBuffers(int width, int height, int capacity)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _byteLength = checked(width * height * 4);
        var preparedBytes = checked(ArrayOverheadBytes * 2L
            + capacity * (_byteLength + (long)ArrayOverheadBytes + IntPtr.Size));
        if (_byteLength > MaximumPreparedBytes || preparedBytes > MaximumPreparedBytes)
            throw new ArgumentOutOfRangeException(nameof(capacity), "动效采屏单帧或预备帧总内存超过128MiB预算");
        _width = width;
        _height = height;
        _frames = new byte[capacity][];
        for (var index = 0; index < _frames.Length; index++) _frames[index] = new byte[_byteLength];
    }

    // 仅由本会话的专用采屏线程领取；每个缓冲只交出一次，不回收复用已保留的像素。
    internal byte[] Take(int width, int height)
    {
        if (width != _width || height != _height)
            throw new ArgumentException("动效采屏尺寸与预备帧不一致");
        return _next < _frames.Length ? _frames[_next++] : new byte[_byteLength];
    }
}

internal sealed record MotionCaptureBounds(int ClientLeft, int ClientTop, int ClientWidth, int ClientHeight,
    MotionMarkerRegion Area)
{
    internal int Width => Area.Right - Area.Left + 1;
    internal int Height => Area.Bottom - Area.Top + 1;
    internal int ScreenLeft => checked(ClientLeft + Area.Left);
    internal int ScreenTop => checked(ClientTop + Area.Top);

    internal static MotionCaptureBounds Create(int clientLeft, int clientTop, int clientWidth, int clientHeight,
        MotionMarkerRegion? region)
    {
        var area = region ?? new MotionMarkerRegion(0, 0, clientWidth - 1, clientHeight - 1);
        if (clientWidth <= 0 || clientHeight <= 0 || area.Left < 0 || area.Top < 0
            || area.Right >= clientWidth || area.Bottom >= clientHeight
            || area.Right < area.Left || area.Bottom < area.Top)
            throw new ArgumentException("动效实际采屏区域不在客户区内");
        var bounds = new MotionCaptureBounds(clientLeft, clientTop, clientWidth, clientHeight, area);
        _ = checked(bounds.Width * bounds.Height * 4);
        _ = checked(clientLeft + area.Right);
        _ = checked(clientTop + area.Bottom);
        return bounds;
    }
}

/// <summary>专用后台线程连续取实际屏幕；捕获与读数回调不得访问XAML，停止后先等本次捕获退出再清页面。</summary>
internal static class MotionScreenSampler
{
    internal static Task RunAsync<T>(Func<T> capture, Action<T, MotionCaptureTiming> observe,
        Func<double> elapsed, int durationMs, int intervalMs, CancellationToken stopping,
        Func<double?>? regionReadyAt = null) =>
        Task.Factory.StartNew(() =>
        {
            if (durationMs <= 0 || intervalMs <= 0) throw new ArgumentOutOfRangeException(nameof(durationMs));
            var index = 0;
            double? previousStart = null;
            while (!stopping.IsCancellationRequested)
            {
                var start = elapsed();
                var pixels = capture();
                var end = elapsed();
                if (stopping.IsCancellationRequested) break;
                if (!double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end < start)
                    throw new InvalidOperationException("动效实际捕获时钟无效");
                observe(pixels, new(index++, start, end, end - start,
                    previousStart is { } previous ? start - previous : null, Environment.CurrentManagedThreadId));
                previousStart = start;
                // 初次创建页面可能耗尽整段采样。保留导航前后的真实时间和帧，另给布局后的区域完整观察期。
                // 调用方仍有总超时，布局一直没有出现时不能无限采屏，缺失的标记也不能算通过。
                if (end >= durationMs && (regionReadyAt is null
                    || end >= durationMs + Math.Min(6000, regionReadyAt() ?? 6000))) break;
                // 只在后台等到下一次采样；慢捕获不再额外补满16ms，捕获与开始间隔分别留证。
                var delay = Math.Max(0, intervalMs - (elapsed() - start));
                if (stopping.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(delay))) break;
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}

internal sealed record MotionDisableDispatchRead(double? RequestedAtMs, double? AppliedAtMs,
    bool Accepted, bool Stopped, string? FailureType, string? FailureMessage);

/// <summary>后台只请求关闭；真实UI回调执行成功后才发布Applied，停止后的迟到回调不能动下一页。</summary>
internal sealed class MotionDisableDispatch(Func<Action, bool> enqueue, Action apply, Func<double> elapsed)
{
    private readonly object _gate = new();
    private bool _active = true;
    private double? _requested;
    private double? _applied;
    private bool _accepted;
    private bool _applying;
    private Exception? _failure;

    internal MotionDisableDispatchRead Snapshot
    {
        get
        {
            lock (_gate) return new(_requested, _applied, _accepted, !_active,
                _failure?.GetType().Name, _failure?.Message);
        }
    }

    internal void Request()
    {
        lock (_gate)
        {
            if (!_active || _requested is not null) return;
            _requested = elapsed();
        }
        try
        {
            var accepted = enqueue(Apply);
            lock (_gate)
            {
                _accepted = accepted;
                if (!accepted) _failure = new InvalidOperationException("动效中途关闭请求未进入UI队列");
            }
        }
        catch (Exception error) { lock (_gate) _failure = error; }
        ThrowIfFailed();
    }

    private void Apply()
    {
        lock (_gate)
        {
            if (!_active || _applying || _applied is not null) return;
            _applying = true;
        }
        // UI动作不能持有读数锁；否则慢属性回调会把后台捕获再次卡在Snapshot上。
        try
        {
            apply();
            lock (_gate) _applied = elapsed();
        }
        catch (Exception error) { lock (_gate) _failure = error; }
    }

    internal void Stop() { lock (_gate) _active = false; }

    internal void ThrowIfFailed()
    {
        lock (_gate)
            if (_failure is { } failure)
                throw new InvalidOperationException("动效中途关闭实际调度失败", failure);
    }
}
