using Microsoft.UI.Dispatching;

namespace Momoka.Shell.Views;

/// <summary>只在连续输入期间保留一个单次计时器。离页、完成或启动失败都解除原生订阅。</summary>
internal sealed class ViewDebounce(DispatcherQueue queue, TimeSpan interval, Action apply, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private DispatcherQueueTimer? _timer;
    private long _started;

    internal void Restart()
    {
        if (_timer is null)
        {
            var timer = queue.CreateTimer();
            timer.IsRepeating = false;
            timer.Tick += OnTick;
            _timer = timer;
        }
        else _timer.Stop();

        _started = _clock.GetTimestamp();
        Arm(_timer, interval);
    }

    private void Arm(DispatcherQueueTimer timer, TimeSpan delay)
    {
        try
        {
            if (timer.Interval != delay) timer.Interval = delay;
            timer.Start();
        }
        catch
        {
            Stop();
            throw;
        }
    }

    internal void Stop()
    {
        if (_timer is not { } timer) return;
        _timer = null;
        timer.Stop();
        timer.Tick -= OnTick;
    }

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (!ReferenceEquals(sender, _timer)) return;
        // 同一颗表可能在 Restart 前已经投递了上一次 Tick。按最后一次输入的单调时间补足余量。
        var remaining = interval - _clock.GetElapsedTime(_started);
        if (remaining > TimeSpan.Zero)
        {
            sender.Stop();
            Arm(sender, remaining < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : remaining);
            return;
        }
        Stop();
        apply();
    }
}
