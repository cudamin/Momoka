using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Momoka.Shell.Views;

/// <summary>媒体库的短回弹。业务状态已经生效，只在独立的视觉元素上从变化前的姿态归位。</summary>
internal sealed class LibraryMotion
{
    private static readonly ConditionalWeakTable<FrameworkElement, LibraryMotion> Active = new();
    private static readonly Windows.UI.ViewManagement.AccessibilitySettings Accessibility = new();
    private readonly FrameworkElement _target;
    private readonly CompositeTransform _transform = new();
    private readonly Storyboard _board = new();
    private readonly MotionPreferenceWatch _preferences;
    private readonly Action? _reset;
    private readonly object? _previous;

    internal static Storyboard? CurrentBoard(FrameworkElement target) =>
        Active.TryGetValue(target, out var motion) ? motion._board : null;

    private LibraryMotion(FrameworkElement target, object? previous, Action? reset)
    {
        _target = target;
        _previous = previous;
        _reset = reset;
        _preferences = new MotionPreferenceWatch(target, Finish);
    }

    internal static void SlidePill(FrameworkElement pill, double offset, double widthRatio, Action reset) =>
        Play(pill, 290, x: offset, scaleX: widthRatio, reset: reset, reposition: true);

    internal static void TurnArrow(FrameworkElement arrow, bool descending) =>
        Play(arrow, 240, rotation: descending ? -180 : 180);

    internal static void OpenPanel(FrameworkElement surface)
    {
        surface.Loaded -= OnPanelLoaded;
        if (surface.IsLoaded) Play(surface, 240, scaleX: .96, scaleY: .96);
        else if (HomeMotion.DecorativeAnimationsEnabled) surface.Loaded += OnPanelLoaded;
    }

    private static void OnPanelLoaded(object sender, RoutedEventArgs args)
    {
        var surface = (FrameworkElement)sender;
        surface.Loaded -= OnPanelLoaded;
        Play(surface, 240, scaleX: .96, scaleY: .96);
    }

    internal static void Badge(FrameworkElement badge) => Play(badge, 260, scaleX: .68, scaleY: .68);

    internal static void Resize(FrameworkElement size, bool larger) =>
        Play(size, 220, scaleX: larger ? .96 : 1.04, scaleY: larger ? .96 : 1.04);

    internal static void Field(FrameworkElement label, bool enabled) => Play(label, 225, x: enabled ? 5 : -5);

    internal static void Reflow(FrameworkElement section, double offset) => Play(section, 240, y: offset, reposition: true);

    // 由实际选择入口传入操作前后的数量，避免初载、同数互换和全选时的逐行通知重复启动。
    internal static void Count(FrameworkElement text, int previous, int current)
    {
        if (previous == current) return;
        if (!text.IsLoaded || text.Visibility != Visibility.Visible || text.ActualHeight <= 0 || Accessibility.HighContrast)
        {
            Stop(text);
            return;
        }
        Play(text, 190, y: current > previous ? 7 : -7);
    }

    private static void Play(FrameworkElement target, int milliseconds, double x = 0, double y = 0,
        double scaleX = 1, double scaleY = 1, double rotation = 0, Action? reset = null, bool reposition = false)
    {
        Stop(target);
        // WinUI 的默认值可能是单位矩阵。保留绑定及非单位变换，收尾时还原原有局部值。
        var previous = target.ReadLocalValue(UIElement.RenderTransformProperty);
        // 精简只提示位置变化。面板外层已有淡入，图标、数字和字段立即显示新状态。
        var enabled = reposition ? HomeMotion.AnimationsEnabled : HomeMotion.DecorativeAnimationsEnabled;
        if (!enabled || target.XamlRoot is null
            || previous is not (null or MatrixTransform) && previous != DependencyProperty.UnsetValue
            || target.RenderTransform is not (null or MatrixTransform { Matrix.IsIdentity: true }))
        {
            reset?.Invoke();
            return;
        }

        var motion = new LibraryMotion(target, previous, reset);
        Active.Add(target, motion);
        try
        {
            motion._preferences.Start();
            if (!motion._preferences.AnimationsEnabled)
            {
                motion.Finish();
                return;
            }
            motion._transform.TranslateX = x;
            motion._transform.TranslateY = y;
            motion._transform.ScaleX = scaleX;
            motion._transform.ScaleY = scaleY;
            motion._transform.Rotation = rotation;
            motion.Add(nameof(CompositeTransform.TranslateX), x, 0, milliseconds, 3);
            motion.Add(nameof(CompositeTransform.TranslateY), y, 0, milliseconds, 1.5);
            motion.Add(nameof(CompositeTransform.ScaleX), scaleX, 1, milliseconds, .055);
            motion.Add(nameof(CompositeTransform.ScaleY), scaleY, 1, milliseconds, .055);
            motion.Add(nameof(CompositeTransform.Rotation), rotation, 0, milliseconds, 6);
            target.RenderTransform = motion._transform;
            target.Unloaded += motion.OnUnloaded;
            motion._board.Completed += motion.OnCompleted;
            motion._board.Begin();
        }
        catch (Exception)
        {
            // 关闭窗口时平台可能拒绝启动。撤下本次变换，保留已经提交的选择与排版。
            motion.Finish();
        }
    }

    private void Add(string property, double start, double end, int milliseconds, double limit)
    {
        if (start == end) return;
        if (HomeMotion.IsReduced)
        {
            _board.AddDouble(_transform, property, start, end, HomeMotion.ShortFadeMilliseconds);
            return;
        }
        var track = new DoubleAnimationUsingKeyFrames();
        var overshoot = Math.Clamp((end - start) * .12, -limit, limit);
        Frame(0, start);
        Frame(milliseconds * 0.62, end + overshoot);
        Frame(milliseconds, end);
        Storyboard.SetTarget(track, _transform);
        Storyboard.SetTargetProperty(track, property);
        _board.Children.Add(track);

        void Frame(double time, double value) => track.KeyFrames.Add(new SplineDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(time)),
            Value = value,
            KeySpline = new KeySpline { ControlPoint1 = new(.22, .68), ControlPoint2 = new(.32, 1) }
        });
    }

    internal static void Stop(FrameworkElement target)
    {
        target.Loaded -= OnPanelLoaded;
        if (Active.TryGetValue(target, out var motion)) motion.Finish();
    }

    private void OnCompleted(object? sender, object e) => Finish();
    private void OnUnloaded(object sender, RoutedEventArgs e) => Finish();

    private void Finish()
    {
        if (!Active.TryGetValue(_target, out var current) || current != this) return;
        Active.Remove(_target);
        _target.Unloaded -= OnUnloaded;
        _board.Completed -= OnCompleted;
        _preferences.Stop();
        try { _board.StopForCleanup("媒体库与文字页签"); }
        finally
        {
            if (ReferenceEquals(_target.RenderTransform, _transform))
            {
                if (_previous == DependencyProperty.UnsetValue) _target.ClearValue(UIElement.RenderTransformProperty);
                else _target.SetValue(UIElement.RenderTransformProperty, _previous);
            }
            _reset?.Invoke();
        }
    }
}
