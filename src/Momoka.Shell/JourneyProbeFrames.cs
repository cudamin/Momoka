using System.Diagnostics;

namespace Momoka.Shell;

/// <summary>进程创建时间来自系统时钟。仅在起点换算一次，此后与操作、帧和宿主都用同一性能计数器。</summary>
internal readonly struct JourneyProbeClock
{
    private readonly double _initialAgeMs;
    internal long Origin { get; }

    internal JourneyProbeClock(long origin, double initialAgeMs)
    {
        if (initialAgeMs < 0 || !double.IsFinite(initialAgeMs))
            throw new ArgumentOutOfRangeException(nameof(initialAgeMs));
        Origin = origin;
        _initialAgeMs = initialAgeMs;
    }

    internal double OffsetMs(long timestamp)
    {
        if (timestamp < Origin) throw new ArgumentOutOfRangeException(nameof(timestamp));
        return Stopwatch.GetElapsedTime(Origin, timestamp).TotalMilliseconds;
    }

    internal double ProcessAgeMs(long timestamp) => _initialAgeMs + OffsetMs(timestamp);
}

/// <summary>
/// Rendering 发生在绘制前。先等本步确实出现一次提交，再接受同一目标的下一帧复核，
/// 这样静止页不会一直等到光标闪烁或轮播切图。只在一个操作内使用，两个终点分别计时。
/// </summary>
internal sealed class JourneyProbeFrames
{
    private object? _target;
    private object? _committed;
    private bool _interactive;
    private bool _settled;

    internal double First { get; private set; }
    internal double Full { get; private set; }
    internal double Candidate { get; private set; }
    internal string? FirstSignal { get; private set; }
    internal string? FullSignal { get; private set; }
    internal int Commits { get; private set; }

    internal (double? First, double? Full) SinceLaunch(double ageAtStartMs)
    {
        if (ageAtStartMs < 0 || !double.IsFinite(ageAtStartMs))
            throw new ArgumentOutOfRangeException(nameof(ageAtStartMs));
        return (FirstSignal is null ? null : ageAtStartMs + First,
            FullSignal is null ? null : ageAtStartMs + Full);
    }

    internal void Rendering(double time, object? target, bool interactive, bool settled)
    {
        if (FullSignal is not null) return;
        var same = ReferenceEquals(target, _target) && target is not null;
        _target = target;
        interactive &= target is not null;
        settled &= interactive;
        if (!ReferenceEquals(_committed, target)) _committed = null;
        if (same && _committed is not null && interactive && _interactive)
            Confirm(time, settled && _settled, "next-rendering");
        if (settled && (!same || !_settled)) Candidate = time;
        _interactive = interactive;
        _settled = settled;
    }

    internal void Rendered(double time, object? target)
    {
        if (FullSignal is not null) return;
        Commits++;
        _committed = ReferenceEquals(_target, target) ? target : null;
        if (_interactive && _committed is not null) Confirm(time, _settled, "rendered");
    }

    private void Confirm(double time, bool settled, string signal)
    {
        if (FirstSignal is null)
        {
            First = time;
            FirstSignal = signal;
        }
        if (!settled) return;
        Full = time;
        FullSignal = signal;
    }
}
