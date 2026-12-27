using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;

namespace Momoka.Shell.Views;

/// <summary>控件反馈只持有一条时钟。可预先写好本地终值，或将收起控件等收尾交给 landed。</summary>
internal sealed class FeedbackMotion
{
    private readonly FrameworkElement _owner;
    private readonly MotionPreferenceWatch _preferences;
    private bool _reduced;
    private Action? _landed;
    internal bool DisabledAtLanding { get; private set; }
    internal Storyboard? Current { get; private set; }

    internal FeedbackMotion(FrameworkElement owner)
    {
        _owner = owner;
        _preferences = new MotionPreferenceWatch(owner, ApplyPreference);
    }

    /// <summary>在停止旧时钟前取可见值。只写最终透明度，离树与关闭动画时直接露出该值。</summary>
    internal void FadeTo(double opacity, int duration)
    {
        var from = _owner.Opacity;
        Stop();
        _owner.Opacity = opacity;
        if (duration <= 0 || (float)from == (float)opacity || !_owner.IsLoaded || !HomeMotion.AnimationsEnabled) return;
        var board = new Storyboard();
        board.AddDouble(_owner, "Opacity", from, opacity, HomeMotion.IsReduced ? Math.Min(duration, HomeMotion.ShortFadeMilliseconds) : duration);
        Play(board);
    }

    /// <summary>正常完成、离树、关闭动画或启动失败都收尾一次。替换与主动取消使旧收尾作废。</summary>
    internal void Play(Storyboard board, Action? landed = null)
    {
        Stop();
        if (!_owner.IsLoaded || !HomeMotion.AnimationsEnabled)
        {
            Land(landed, !HomeMotion.AnimationsEnabled);
            return;
        }
        _reduced = HomeMotion.IsReduced;
        _preferences.Start();
        if (!_preferences.AnimationsEnabled)
        {
            _preferences.Stop();
            Land(landed, disabled: true);
            return;
        }
        Current = board;
        _landed = landed;
        _owner.Unloaded += OnUnloaded;
        board.Completed += OnCompleted;
        try { board.Begin(); }
        catch (Exception) { Finish(); } // 窗口正在关闭时仍须释放等待离场的调用者。
    }

    internal void Stop()
    {
        if (Current is not { } board) return;
        Current = null;
        _landed = null;
        _owner.Unloaded -= OnUnloaded;
        _preferences.Stop();
        board.Completed -= OnCompleted;
        board.StopForCleanup(nameof(FeedbackMotion));
    }

    private void Finish(bool disabled = false)
    {
        var landed = _landed;
        Stop();
        Land(landed, disabled);
    }

    // 关闭可能已经排队，此刻的全局偏好又已开启。只在本次回调内保留原因，允许回调同步启动下一次动作。
    private void Land(Action? landed, bool disabled)
    {
        if (landed is null) return;
        var previous = DisabledAtLanding;
        DisabledAtLanding = disabled;
        try { landed(); }
        finally { DisabledAtLanding = previous; }
    }

    private void OnUnloaded(object sender, RoutedEventArgs args) => Finish();

    private void ApplyPreference()
    {
        var disabled = !_preferences.AnimationsEnabled;
        if (disabled || _reduced != HomeMotion.IsReduced) Finish(disabled);
    }

    private void OnCompleted(object? sender, object args)
    {
        if (ReferenceEquals(Current, sender)) Finish();
    }
}
