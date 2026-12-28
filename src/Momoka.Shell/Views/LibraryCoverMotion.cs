using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;

namespace Momoka.Shell.Views;

/// <summary>动画只作用在内部图层，停播时 Storyboard 自动还原静态构图。</summary>
internal sealed class LibraryCoverMotion
{
    private readonly Storyboard _storyboard;
    private readonly MotionPreferenceWatch _preferences;
    private readonly MotionViewport _viewport;
    private bool _running;
    private bool _failed;

    internal LibraryCoverMotion(FrameworkElement owner, Storyboard storyboard)
    {
        _storyboard = storyboard;
        _preferences = new MotionPreferenceWatch(owner, Refresh);
        _viewport = new MotionViewport(owner, Refresh);
        _viewport.SetActive(true);
    }

    private void Refresh()
    {
        if (!_viewport.IsVisible)
        {
            _preferences.Stop();
            _failed = false;
        }
        else if (!_failed) _preferences.Start();
        var enabled = _preferences.AnimationsEnabled && HomeMotion.DecorativeAnimationsEnabled;
        if (_running == enabled) return;
        try
        {
            if (enabled) _storyboard.Begin();
            else _storyboard.Stop();
            _running = enabled;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // 这一轮可见期间保持静态。避免合成器断开后每次窗口变化都重试，离屏后再次进入可以恢复。
            _running = false;
            _failed = enabled;
            _preferences.Stop();
            // Begin 可能已经应用了第一帧，撤回已启动的无限轨道。
            if (enabled) _storyboard.StopForCleanup(nameof(LibraryCoverMotion));
            Momoka.Diagnostics.Log.Warn("动效", $"动态封面{(enabled ? "启动" : "停用")}失败（{error.GetType().Name}）");
        }
    }

    internal static void Animate(Storyboard board, DependencyObject target, string property,
        double from, double to, double seconds, bool reverse = true)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromSeconds(seconds),
            AutoReverse = reverse,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = reverse ? new SineEase { EasingMode = EasingMode.EaseInOut } : null
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        board.Children.Add(animation);
    }
}
