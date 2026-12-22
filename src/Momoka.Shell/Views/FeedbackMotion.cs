using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;

namespace Momoka.Shell.Views;

/// <summary>控件先写好终值，再从当前姿态过渡。停表即还原终值，离树与系统开关不保留动画层。</summary>
internal sealed class FeedbackMotion
{
    private readonly FrameworkElement _owner;
    private readonly MotionPreferenceWatch _preferences;
    internal Storyboard? Current { get; private set; }

    internal FeedbackMotion(FrameworkElement owner)
    {
        _owner = owner;
        _preferences = new MotionPreferenceWatch(owner, Stop);
    }

    internal void Play(Storyboard board)
    {
        Stop();
        if (!_owner.IsLoaded || !HomeMotion.AnimationsEnabled) return;
        _preferences.Start();
        if (!_preferences.AnimationsEnabled)
        {
            _preferences.Stop();
            return;
        }
        Current = board;
        _owner.Unloaded += OnUnloaded;
        board.Completed += OnCompleted;
        try { board.Begin(); }
        catch (Exception) { Stop(); } // 窗口正在关闭时，保留同步写好的终值。
    }

    internal void Stop()
    {
        if (Current is not { } board) return;
        Current = null;
        _owner.Unloaded -= OnUnloaded;
        _preferences.Stop();
        board.Completed -= OnCompleted;
        board.Stop();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args) => Stop();
    private void OnCompleted(object? sender, object args)
    {
        if (ReferenceEquals(Current, sender)) Stop();
    }
}
