using Microsoft.UI.Dispatching;
using Momoka.Diagnostics;
using Momoka.Playback;

namespace Momoka.Shell.Views;

/// <summary>窗口模式播放页的姿势与最后一帧共用一颗时钟。Stop 保留屏上值，Finish 交还完整的页面。</summary>
internal sealed class PlayerPoseDriver(DispatcherQueue queue, Func<long> now, Func<bool> enabled, Action<PlayerMotion.Pose> apply)
{
    internal const int TickMilliseconds = 16;
    private DispatcherQueueTimer? _timer;
    private PlayerMotion.Transition _transition;
    private Action? _landed;
    private Action<double>? _progress;
    private int _generation;
    internal bool Running => _landed is not null;
    internal bool Entering { get; private set; }

    internal void Start(bool entering, PlayerMotion.Pose from, Action landed, Action<double>? progress = null)
    {
        Stop();
        _landed = landed;
        _progress = progress;
        if (!enabled()) { Finish(); return; }
        Entering = entering;
        _transition = PlayerMotion.Page(entering, from, now());
        var generation = _generation;
        apply(from);
        if (_generation != generation) return;
        try
        {
            var timer = queue.CreateTimer();
            _timer = timer;
            timer.IsRepeating = true;
            timer.Interval = TimeSpan.FromMilliseconds(TickMilliseconds);
            timer.Tick += OnTick;
            timer.Start();
        }
        catch (Exception error)
        {
            Log.Warn("播放页", "转场计时器无法启动，直接完成页面交接", error);
            if (_generation == generation) Finish();
        }
    }

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (!ReferenceEquals(sender, _timer)) return;
        var tick = now();
        var elapsed = tick - _transition.StartedAt;
        if (elapsed >= _transition.Duration || !enabled()) { Finish(); return; }
        _progress?.Invoke(Math.Clamp(elapsed / (double)_transition.Duration, 0, 1));
        if (ReferenceEquals(sender, _timer)) apply(_transition.At(tick));
    }

    internal void Finish()
    {
        if (_landed is not { } landed) return;
        var progress = _progress;
        Stop();
        var generation = _generation;
        apply(PlayerMotion.Pose.Visible);
        if (generation != _generation) return;
        progress?.Invoke(1);
        if (generation == _generation) landed();
    }

    internal void Stop()
    {
        _generation++;
        _landed = null;
        _progress = null;
        Entering = false;
        if (_timer is not { } timer) return;
        _timer = null;
        timer.Tick -= OnTick;
        timer.Stop();
    }
}
