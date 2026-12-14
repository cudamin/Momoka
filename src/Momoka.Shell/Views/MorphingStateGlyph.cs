using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Momoka.Shell.Views;

/// <summary>
/// 静态两端仍是按钮原有的图标。播放键用共享坐标系中的两条实心路径变形，静音键交接两个音量图标。
/// 只有状态已改变、控件已上树且允许动画时才订阅渲染帧，命令和无障碍名称不等动画。
/// </summary>
public sealed partial class MorphingStateGlyph : Grid
{
    public static readonly DependencyProperty IsAlternateProperty = DependencyProperty.Register(
        nameof(IsAlternate), typeof(bool), typeof(MorphingStateGlyph),
        new PropertyMetadata(false, (sender, _) => ((MorphingStateGlyph)sender).ChangeState()));

    private readonly MotionPreferenceWatch _preferences;
    private readonly List<IconElement> _glyphs = [];
    private long _started;
    private GlyphTransition _transition;
    private PathGeometry? _geometry;

    public MorphingStateGlyph()
    {
        IsHitTestVisible = false;
        _preferences = new MotionPreferenceWatch(this, Settle);
        Loaded += OnLoaded;
        Unloaded += (_, _) => Settle();
    }

    public bool IsAlternate
    {
        get => (bool)GetValue(IsAlternateProperty);
        set => SetValue(IsAlternateProperty, value);
    }

    // 只在构造 XAML 时指定图标种类，后续只改变 IsAlternate。
    public bool IsTransport { get; set; }
    internal bool IsAnimating { get; private set; }
    internal double Progress { get; private set; }
    internal Path? MorphPath { get; private set; }
    internal IReadOnlyList<IconElement> Glyphs => _glyphs;
    internal IconElement? CurrentGlyph => _glyphs.Count == 2 ? _glyphs[IsAlternate ? 1 : 0] : null;
    private double Target => IsAlternate ? 1 : 0;

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_glyphs.Count == 0)
        {
            _glyphs.AddRange(Children.OfType<IconElement>());
            if (_glyphs.Count != 2) return;
            if (IsTransport) CreateMorph();
            else
            {
                foreach (var icon in _glyphs)
                {
                    icon.RenderTransformOrigin = new Point(0.5, 0.5);
                    icon.RenderTransform = new ScaleTransform();
                }
            }
        }
        Settle();
    }

    private void ChangeState()
    {
        if (!IsLoaded || XamlRoot is null || ActualWidth <= 0 || ActualHeight <= 0
            || _glyphs.Count != 2)
        {
            Settle();
            return;
        }

        _transition = GlyphTransition.Start(Progress, Target, IsTransport, HomeMotion.AnimationsEnabled);
        if (_transition.Milliseconds == 0)
        {
            Settle();
            return;
        }

        // 宽窗会收起集成播放按钮；音乐页和底栏也是交替显示。隐藏时只更新端点。
        for (UIElement? owner = this; owner is not null; owner = VisualTreeHelper.GetParent(owner) as UIElement)
            if (owner.Visibility != Visibility.Visible || owner.Opacity <= 0)
            {
                Settle();
                return;
            }

        _preferences.Start();
        if (!_preferences.AnimationsEnabled) { Settle(); return; }
        _started = Stopwatch.GetTimestamp();
        if (IsAnimating) return; // 反向沿当前帧接续，不重复订阅。
        IsAnimating = true;
        if (MorphPath is not null) MorphPath.Visibility = Visibility.Visible;
        Draw();
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, object args)
    {
        if (!IsAnimating) return;
        var elapsed = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
        if (elapsed >= _transition.Milliseconds) { Settle(); return; }
        Progress = _transition.At(elapsed);
        Draw();
    }

    private void Settle()
    {
        if (IsAnimating) CompositionTarget.Rendering -= OnRendering;
        IsAnimating = false;
        _preferences.Stop();
        Progress = Target;
        if (_glyphs.Count != 2) return;
        _glyphs[0].Opacity = 1 - Progress;
        _glyphs[1].Opacity = Progress;
        if (MorphPath is not null) MorphPath.Visibility = Visibility.Collapsed;
        else foreach (var icon in _glyphs) SetIconScale(icon, 1);
    }

    private void Draw()
    {
        if (_geometry is not null && MorphPath is not null)
        {
            var frame = TransportGlyphShape.At(Progress);
            UpdateFigure(_geometry.Figures[0], frame.Left);
            UpdateFigure(_geometry.Figures[1], frame.Right);
            // 留一小段与静态端点的圆角、字体轮廓交接，避免第一帧和最后一帧换形突跳。
            const double band = 0.12;
            _glyphs[0].Opacity = Math.Max(0, 1 - Progress / band);
            _glyphs[1].Opacity = Math.Max(0, 1 - (1 - Progress) / band);
            MorphPath.Opacity = 1 - _glyphs[0].Opacity - _glyphs[1].Opacity;
            return;
        }
        (_glyphs[0].Opacity, _glyphs[1].Opacity) = GlyphTransition.VolumeOpacities(Progress);
        SetIconScale(_glyphs[0], 1 - 0.04 * Progress);
        SetIconScale(_glyphs[1], 0.96 + 0.04 * Progress);
    }

    private static void SetIconScale(IconElement icon, double scale)
    {
        if (icon.RenderTransform is ScaleTransform transform) transform.ScaleX = transform.ScaleY = scale;
    }

    private void CreateMorph()
    {
        _geometry = new PathGeometry();
        for (var half = 0; half < 2; half++)
        {
            var figure = new PathFigure { IsClosed = true, IsFilled = true };
            for (var edge = 0; edge < 3; edge++) figure.Segments.Add(new LineSegment());
            _geometry.Figures.Add(figure);
        }
        // Canvas 的期望尺寸为零，形变不会改变原有图标、按钮或 Viewbox 的布局。
        MorphPath = new Path { Data = _geometry, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        MorphPath.SetBinding(Path.FillProperty, new Binding
        {
            Source = _glyphs[0],
            Path = new PropertyPath(nameof(IconElement.Foreground)),
            Mode = BindingMode.OneWay
        });
        var canvas = new Canvas { IsHitTestVisible = false };
        canvas.Children.Add(MorphPath);
        Children.Add(canvas);
        var scale = new ScaleTransform();
        MorphPath.RenderTransform = scale;
        void Fit()
        {
            scale.ScaleX = ActualWidth / TransportGlyphShape.Extent;
            scale.ScaleY = ActualHeight / TransportGlyphShape.Extent;
        }
        Fit();
        SizeChanged += (_, _) => Fit();
    }

    private static void UpdateFigure(PathFigure figure, GlyphQuad quad)
    {
        figure.StartPoint = new Point(quad.A.X, quad.A.Y);
        ((LineSegment)figure.Segments[0]).Point = new Point(quad.B.X, quad.B.Y);
        ((LineSegment)figure.Segments[1]).Point = new Point(quad.C.X, quad.C.Y);
        ((LineSegment)figure.Segments[2]).Point = new Point(quad.D.X, quad.D.Y);
    }
}
