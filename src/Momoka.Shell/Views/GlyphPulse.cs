using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Momoka.Shell.Views;

/// <summary>
/// 图标换了状态时轻轻弹一下（1 → 1.14 → 1）。只动 RenderTransform 的缩放，不碰布局、可见性与画刷。
/// <para>
/// 目标元素自己摆过别的 Transform 时不抢：那一档安静地换字形，不弹。
/// 界面动画关着、元素不在树上或还没量到尺寸时什么都不做，点击照常落到命令上。
/// </para>
/// </summary>
internal static class GlyphPulse
{
    /// <summary>单程时长；往返共 180ms，短到不挡下一次点击。</summary>
    internal const int HalfMilliseconds = 90;
    internal const double Peak = 1.14;
    private static readonly ConditionalWeakTable<FrameworkElement, PulseOwner> Owners = new();

    internal static Storyboard? CurrentBoard(FrameworkElement target) =>
        Owners.TryGetValue(target, out var owner) ? owner.Current?.Board : null;

    // Click 包含指针、键盘与辅助技术操作。初次装载或外部回填 IsChecked 只更新字形。
    internal static void OnIconClick(object sender, RoutedEventArgs args)
    {
        if (sender is ContentControl { Content: FontIcon icon }) Play(icon);
    }

    internal static bool Play(FrameworkElement? target)
    {
        if (target is null) return false;
        if (target.XamlRoot is null || !HomeMotion.DecorativeAnimationsEnabled || target.ActualWidth <= 0 || target.ActualHeight <= 0)
        {
            Stop(target);
            return false;
        }

        if (Owners.TryGetValue(target, out var owner) && owner.Current is { } current)
        {
            if (current.OwnsScale) return current.Rebound();
            Stop(target);
        }

        var scale = ScaleFor(target);
        if (scale is null) return false;

        scale.CenterX = target.ActualWidth / 2;
        scale.CenterY = target.ActualHeight / 2;

        var duration = new Duration(TimeSpan.FromMilliseconds(HalfMilliseconds));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var board = new Storyboard();
        board.Children.Add(Pulse(scale, "ScaleX", duration, ease));
        board.Children.Add(Pulse(scale, "ScaleY", duration, ease));
        owner ??= Owners.GetValue(target, static element => new PulseOwner(element));
        var motion = new PulseMotion(owner, scale, board);
        owner.Current = motion;
        return motion.Start();
    }

    /// <summary>离树、再次点击与动画偏好改变共用；仅清理本次脉冲拥有的缩放。</summary>
    internal static void Stop(FrameworkElement target)
    {
        if (!Owners.TryGetValue(target, out var owner)) return;
        if (owner.Current is { } motion) motion.Finish();
        else owner.Preferences.Stop();
    }

    private static DoubleAnimation Pulse(ScaleTransform scale, string property, Duration duration, CubicEase ease)
    {
        var grow = new DoubleAnimation
        {
            From = 1,
            To = Peak,
            Duration = duration,
            AutoReverse = true,
            EasingFunction = ease,
        };
        Storyboard.SetTarget(grow, scale);
        Storyboard.SetTargetProperty(grow, property);
        return grow;
    }

    private static ScaleTransform? ScaleFor(FrameworkElement target)
    {
        if (target.RenderTransform is ScaleTransform existing)
            return existing.ScaleX == 1 && existing.ScaleY == 1 ? existing : null;
        if (target.RenderTransform is not (null or MatrixTransform { Matrix.IsIdentity: true })) return null;
        var local = target.ReadLocalValue(UIElement.RenderTransformProperty);
        if (local is not null && local != DependencyProperty.UnsetValue) return null;

        var scale = new ScaleTransform();
        target.RenderTransform = scale;
        return scale;
    }

    // 复用观察者，保留退订未确认的失效代次。时钟与缩放只在脉冲期间持有。
    private sealed class PulseOwner
    {
        internal readonly FrameworkElement Target;
        internal readonly MotionPreferenceWatch Preferences;
        internal PulseMotion? Current;

        internal PulseOwner(FrameworkElement target)
        {
            Target = target;
            Preferences = new MotionPreferenceWatch(target, ApplyPreference);
        }

        private void ApplyPreference()
        {
            if (!Preferences.AnimationsEnabled || HomeMotion.IsReduced) Current?.Finish();
        }
    }

    private sealed class PulseMotion
    {
        private readonly ScaleTransform _scale;
        private readonly Storyboard _board;
        internal Storyboard Board => _board;
        internal bool OwnsScale => ReferenceEquals(_owner.Target.RenderTransform, _scale);
        private readonly PulseOwner _owner;
        private readonly EventHandler<object> _completed;
        private readonly RoutedEventHandler _unloaded;

        internal PulseMotion(PulseOwner owner, ScaleTransform scale, Storyboard board)
        {
            _scale = scale;
            _board = board;
            _owner = owner;
            _completed = (_, _) => Finish();
            _unloaded = (_, _) => Finish();
        }

        internal bool Start()
        {
            _board.Completed += _completed;
            _owner.Target.Unloaded += _unloaded;
            _owner.Preferences.Start();
            if (!_owner.Preferences.AnimationsEnabled)
            {
                Finish();
                return false;
            }
            try
            {
                _board.Begin();
                return true;
            }
            catch (Exception)
            {
                Finish();
                return false;
            }
        }

        // AutoReverse 的下落与上升互为镜像。连点时沿用上升段，回落时在同一尺寸折返，
        // 省去两条新轨道和一轮系统订阅，也不会在两个确认之间闪回原尺寸。
        internal bool Rebound()
        {
            try
            {
                // 新确认沿用原时钟，旧通知却只能结束原来的确认。仅在分派尚未完成时更换订阅。
                if (_owner.Preferences.HasQueuedChanges)
                {
                    _owner.Preferences.Stop();
                    _owner.Preferences.Start();
                    if (!_owner.Preferences.AnimationsEnabled)
                    {
                        Finish();
                        return false;
                    }
                }
                var elapsed = _board.GetCurrentTime();
                var half = TimeSpan.FromMilliseconds(HalfMilliseconds);
                // 最后一帧已经提交、Completed 仍排在输入之后时，旧时钟无法再带出一次确认。
                if (elapsed >= half + half || _board.GetCurrentState() != ClockState.Active)
                {
                    Finish();
                    return Play(_owner.Target);
                }
                if (elapsed > half)
                    _board.SeekAlignedToLastTick(half + half - elapsed);
                return true;
            }
            catch (Exception)
            {
                // 已经换好的字形仍然可用，平台拒绝调时就立即停在单位尺寸。
                Finish();
                return false;
            }
        }

        internal void Finish()
        {
            // 旧时钟完成或离树事件仍在投递时，不能停止同一元素新一轮的脉冲。
            if (!ReferenceEquals(_owner.Current, this)) return;
            _owner.Current = null;
            _board.Completed -= _completed;
            _owner.Target.Unloaded -= _unloaded;
            _owner.Preferences.Stop();
            _board.StopForCleanup(nameof(GlyphPulse));
            _scale.ScaleX = 1;
            _scale.ScaleY = 1;
        }
    }
}
