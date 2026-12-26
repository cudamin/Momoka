using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;

namespace Momoka.Shell.Views;

/// <summary>控件反馈只持有一条时钟。可预先写好本地终值，或将收起控件等收尾交给 landed。</summary>
internal sealed class FeedbackMotion
{
    private readonly FrameworkElement _owner;
    private readonly MotionPreferenceWatch _preferences;
    private Action? _landed;
    internal Storyboard? Current { get; private set; }

    internal FeedbackMotion(FrameworkElement owner)
    {
        _owner = owner;
        _preferences = new MotionPreferenceWatch(owner, Finish);
    }

    /// <summary>在停止旧时钟前取可见值。只写最终透明度，离树与关闭动画时直接露出该值。</summary>
    internal void FadeTo(double opacity, int duration)
    {
        var from = _owner.Opacity;
        Stop();
        _owner.Opacity = opacity;
        if (duration <= 0 || (float)from == (float)opacity || !_owner.IsLoaded || !HomeMotion.AnimationsEnabled) return;
        var board = new Storyboard();
        board.AddDouble(_owner, "Opacity", from, opacity, duration);
        Play(board);
    }

    /// <summary>正常完成、离树、关闭动画或启动失败都收尾一次。替换与主动取消使旧收尾作废。</summary>
    internal void Play(Storyboard board, Action? landed = null)
    {
        Stop();
        if (!_owner.IsLoaded || !HomeMotion.AnimationsEnabled)
        {
            landed?.Invoke();
            return;
        }
        _preferences.Start();
        if (!_preferences.AnimationsEnabled)
        {
            _preferences.Stop();
            landed?.Invoke();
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
        board.Stop();
    }

    private void Finish()
    {
        var landed = _landed;
        Stop();
        landed?.Invoke();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args) => Finish();
    private void OnCompleted(object? sender, object args)
    {
        if (ReferenceEquals(Current, sender)) Finish();
    }
}
