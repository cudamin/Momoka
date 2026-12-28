using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Windows.UI;

namespace Momoka.Shell.Views;

/// <summary>加载时仅在完整动效、宿主可见、占位与视口相交时画流光。静态底板由调用者保留。</summary>
public sealed partial class Shimmer : UserControl
{
    private const int SweepMs = 1300;

    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(Shimmer), new PropertyMetadata(false, OnIsActiveChanged));

    private readonly MotionPreferenceWatch _motion;
    private readonly MotionViewport _viewport;
    private SpriteVisual? _visual;
    private CompositionLinearGradientBrush? _brush;
    private RectangleClip? _clip;
    private Visual? _host;
    private Vector2 _size;
    private bool _failed;

    public Shimmer()
    {
        _motion = new MotionPreferenceWatch(this, Refresh);
        _viewport = new MotionViewport(this, Refresh);
        InitializeComponent();
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty)!;
        set => SetValue(IsActiveProperty, value);
    }

    private static void OnIsActiveChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((Shimmer)sender)._viewport.SetActive((bool)args.NewValue!);

    private void Refresh()
    {
        if (!_viewport.IsVisible)
        {
            _failed = false;
            _motion.Stop();
            Stop();
            return;
        }

        if (_failed) return;
        _motion.Start();
        if (!_motion.AnimationsEnabled || !HomeMotion.DecorativeAnimationsEnabled)
        {
            Stop();
            return;
        }

        var size = new Vector2((float)ActualWidth, (float)ActualHeight);
        if (_visual is not null && size == _size) return;
        try
        {
            Start(size);
            _size = size;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            Fail(error);
        }
    }

    private void Start(Vector2 size)
    {
        _host ??= ElementCompositionPreview.GetElementVisual(this);
        var compositor = _host.Compositor;
        if (_visual is null)
        {
            _brush = compositor.CreateLinearGradientBrush();
            _brush.StartPoint = new Vector2(0f, 0.5f);
            _brush.EndPoint = new Vector2(1f, 0.5f);
            _brush.ColorStops.Add(compositor.CreateColorGradientStop(0f, Microsoft.UI.Colors.Transparent));
            _brush.ColorStops.Add(compositor.CreateColorGradientStop(0.5f, Sheen));
            _brush.ColorStops.Add(compositor.CreateColorGradientStop(1f, Microsoft.UI.Colors.Transparent));
            _visual = compositor.CreateSpriteVisual();
            _visual.Brush = _brush;
            _clip = compositor.CreateRectangleClip();
            _host.Clip = _clip;
            ElementCompositionPreview.SetElementChildVisual(this, _visual);
            ActualThemeChanged += OnThemeChanged;
        }

        var radius = (float)Math.Min(CornerRadius.TopLeft, Math.Min(size.X, size.Y) / 2);
        var clip = _clip!;
        clip.Right = size.X;
        clip.Bottom = size.Y;
        clip.TopLeftRadius = clip.TopRightRadius = clip.BottomLeftRadius = clip.BottomRightRadius = new Vector2(radius);
        _visual.Size = size;
        if (_size.X == size.X) return;

        using var easing = compositor.CreateLinearEasingFunction();
        using var sweep = compositor.CreateScalarKeyFrameAnimation();
        // 光带中心只走左右两端各半宽。高度、主题或 GPU 偏好变化不重启位移。
        sweep.InsertKeyFrame(0f, -size.X / 2, easing);
        sweep.InsertKeyFrame(1f, size.X / 2, easing);
        sweep.Duration = TimeSpan.FromMilliseconds(SweepMs);
        sweep.IterationBehavior = AnimationIterationBehavior.Forever;
        _visual.Offset = new Vector3(-size.X / 2, 0, 0);
        _visual.StartAnimation("Offset.X", sweep);
    }

    private Color Sheen => ActualTheme == ElementTheme.Light
        ? Color.FromArgb(0x16, 0, 0, 0)
        : Color.FromArgb(0x24, 255, 255, 255);

    private void OnThemeChanged(FrameworkElement sender, object args)
    {
        if (_brush is null) return;
        try { _brush.ColorStops[1].Color = Sheen; }
        catch (Exception error) when (error is COMException or ObjectDisposedException) { Fail(error); }
    }

    private void Fail(Exception error)
    {
        // 合成器不可用时保留静态底板，本轮可见期间不随每次尺寸或主题变化重试。
        _failed = true;
        _motion.Stop();
        Stop();
        Momoka.Diagnostics.Log.Warn("动效", $"流光退回静态占位（{error.GetType().Name}）");
    }

    private void Stop()
    {
        if (_host is not { } host) return;
        var visual = _visual;
        var brush = _brush;
        var clip = _clip;
        _visual = null;
        _brush = null;
        _clip = null;
        _host = null;
        _size = default;

        // 先交还本地状态。某次原生回收报错仍要执行其余步骤，同一批只记录第一次失败。
        Exception? first = null;
        try { ActualThemeChanged -= OnThemeChanged; }
        catch (Exception error) when (error is COMException or ObjectDisposedException) { first = error; }
        try { ElementCompositionPreview.SetElementChildVisual(this, null); }
        catch (Exception error) when (error is COMException or InvalidOperationException) { first ??= error; }
        try { host.Clip = null; }
        catch (Exception error) when (error is COMException or InvalidOperationException) { first ??= error; }
        try { visual?.StopAnimation("Offset.X"); }
        catch (Exception error) when (error is COMException or InvalidOperationException) { first ??= error; }
        Release(visual);
        Release(brush);
        Release(clip);
        if (first is not null) Momoka.Diagnostics.Log.Warn("动效", $"流光收尾遇到宿主异常（{first.GetType().Name}）");

        void Release(IDisposable? target)
        {
            try { target?.Dispose(); }
            catch (Exception error) when (error is COMException or ObjectDisposedException) { first ??= error; }
        }
    }
}
