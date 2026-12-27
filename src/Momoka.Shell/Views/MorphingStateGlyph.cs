using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Diagnostics;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Momoka.Shell.Views;

/// <summary>
/// 静态两端仍是按钮原有的图标。播放键用共享坐标系中的两条实心路径变形，静音键交接两个音量图标。
/// 完整档按渲染帧更新，精简档仅淡入淡出，命令和无障碍名称不等动画。
/// </summary>
public sealed partial class MorphingStateGlyph : Grid
{
    public static readonly DependencyProperty IsAlternateProperty = DependencyProperty.Register(
        nameof(IsAlternate), typeof(bool), typeof(MorphingStateGlyph),
        new PropertyMetadata(false, (sender, _) => ((MorphingStateGlyph)sender).ChangeState()));

    private readonly MotionPreferenceWatch _preferences;
    private readonly List<IconElement> _glyphs = [];
    private readonly MotionViewport _viewport;
    private readonly TimeProvider _clock;
    private Storyboard? _fade;
    private GlyphFrames? _frames;
    private double _progress;
    private long _started;
    private GlyphTransition _transition;
    private PathGeometry? _geometry;

    public MorphingStateGlyph() : this(TimeProvider.System) { }

    internal MorphingStateGlyph(TimeProvider clock)
    {
        _clock = clock;
        IsHitTestVisible = false;
        _preferences = new MotionPreferenceWatch(this, OnPreferenceChanged);
        _viewport = new MotionViewport(this, OnViewportChanged);
        _viewport.SetActive(true);
        Loaded += OnLoaded;
    }

    public bool IsAlternate
    {
        get => (bool)GetValue(IsAlternateProperty)!;
        set => SetValue(IsAlternateProperty, value);
    }

    // 只在构造 XAML 时指定图标种类，后续只改变 IsAlternate。
    public bool IsTransport { get; set; }
    internal bool IsAnimating { get; private set; }
    internal string LastPath { get; private set; } = "Static";
    internal string? LastFallbackReason { get; private set; }
    internal int LastRenderingCount { get; private set; }
    internal long LastSettledAt { get; private set; }
    internal double Progress => _fade is not null ? _glyphs[1].Opacity : _progress;
    private double Elapsed => _clock.GetElapsedTime(_started).TotalMilliseconds;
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
                    Center(icon);
                    icon.SizeChanged += static (sender, _) => Center((IconElement)sender);
                }
            }
        }
        Settle();
    }

    private static void Center(IconElement icon) =>
        icon.CenterPoint = new Vector3((float)(icon.ActualWidth / 2), (float)(icon.ActualHeight / 2), 0);

    private void OnViewportChanged()
    {
        if (IsAnimating && !_viewport.IsVisible) Settle();
    }

    private void OnPreferenceChanged()
    {
        if (!_preferences.AnimationsEnabled || HomeMotion.IsReduced != (_fade is not null)) Settle();
    }

    private void ChangeState()
    {
        LastRenderingCount = 0;
        LastSettledAt = 0;
        LastFallbackReason = null;
        if (!_viewport.IsVisible || _glyphs.Count != 2 || !HomeMotion.AnimationsEnabled)
        {
            Settle();
            return;
        }

        // 宽窗会收起集成播放按钮，音乐页和底栏也会交替淡出。
        for (UIElement? owner = this; owner is not null; owner = VisualTreeHelper.GetParent(owner) as UIElement)
            if (owner.Opacity <= 0)
            {
                Settle();
                return;
            }

        _preferences.Start();
        if (!_preferences.AnimationsEnabled) { Settle(); return; }
        if (HomeMotion.IsReduced)
        {
            if (!StopFull()) { Land(); return; }
            CrossFade();
            return;
        }

        StartFull();
    }

    private void StartFull()
    {
        var transition = GlyphTransition.Start(Progress, Target, IsTransport, true);
        if (transition.Milliseconds == 0) { Settle(); return; }
        if (_frames is { Owner: not null })
        {
            // 反向从上一帧实际画出的进度继续，复用当前渲染订阅。
            _transition = transition;
            _started = _clock.GetTimestamp();
            return;
        }
        if (!StopFull()) { Land(); return; }
        _transition = transition;
        _progress = transition.From;
        IsAnimating = true;
        LastPath = "Rendering";
        if (MorphPath is not null) MorphPath.Visibility = Visibility.Visible;
        Draw();
        _started = _clock.GetTimestamp();
        _frames = new GlyphFrames { Owner = this };
        try { CompositionTarget.Rendering += _frames.Tick; }
        catch (Exception)
        {
            LastFallbackReason = "RenderingStart";
            Settle();
        }
    }

    private void CrossFade()
    {
        var from = Progress;
        StopFade();
        var duration = (int)Math.Round(90 * Math.Abs(Target - from));
        if (duration == 0) { Settle(); return; }
        // Stop 会交还基值，下一段 Begin 可能到下一帧才生效。等待期间保留反向前的图标。
        _glyphs[0].Opacity = 1 - from;
        _glyphs[1].Opacity = from;
        var board = new Storyboard();
        board.AddDouble(_glyphs[0], nameof(Opacity), 1 - from, 1 - Target, duration);
        board.AddDouble(_glyphs[1], nameof(Opacity), from, Target, duration);
        _fade = board;
        LastPath = "Storyboard";
        IsAnimating = true;
        board.Completed += OnFadeCompleted;
        try { board.Begin(); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            LastFallbackReason = "StoryboardStart";
            Settle();
        }
    }

    private void OnFadeCompleted(object? sender, object args)
    {
        if (ReferenceEquals(sender, _fade)) Settle(completed: true);
    }

    private void StopFade()
    {
        if (_fade is not { } board) return;
        _fade = null;
        board.Completed -= OnFadeCompleted;
        board.StopForCleanup(nameof(MorphingStateGlyph));
    }

    // 已排队或未成功退订的静态回调不得持有旧控件或推进后续动画。
    private sealed class GlyphFrames
    {
        internal MorphingStateGlyph? Owner;
        internal void Tick(object? sender, object args) => Owner?.OnRendering();
    }

    private void OnRendering()
    {
        LastRenderingCount++;
        var elapsed = Elapsed;
        if (elapsed >= _transition.Milliseconds) { Settle(completed: true); return; }
        _progress = _transition.At(elapsed);
        Draw();
    }

    private bool StopFull()
    {
        if (_frames is { } frames)
        {
            frames.Owner = null;
            try { CompositionTarget.Rendering -= frames.Tick; }
            catch (Exception error)
            {
                LastFallbackReason = "RenderingStop";
                Log.Warn("动效", $"图标旧回调已失效 (RenderingStop, 0x{error.HResult:X8})");
                return false;
            }
            _frames = null;
        }
        return true;
    }

    private void Settle(bool completed = false)
    {
        StopFade();
        var stopped = StopFull();
        Land(completed && stopped);
    }

    private void Land(bool completed = false)
    {
        if (!completed) LastPath = "Static";
        IsAnimating = false;
        _preferences.Stop();
        _progress = Target;
        if (_glyphs.Count == 2)
        {
            _glyphs[0].Opacity = 1 - _progress;
            _glyphs[1].Opacity = _progress;
            if (MorphPath is not null) MorphPath.Visibility = Visibility.Collapsed;
            else foreach (var icon in _glyphs) icon.Scale = Vector3.One;
        }
        LastSettledAt = _clock.GetTimestamp();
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
        var (audible, silent) = GlyphTransition.VolumeOpacities(_progress);
        _glyphs[0].Opacity = audible;
        _glyphs[1].Opacity = silent;
        _glyphs[0].Scale = VolumeScale(audible);
        _glyphs[1].Scale = VolumeScale(silent);
    }

    private static Vector3 VolumeScale(double opacity)
    {
        var scale = (float)(0.96 + 0.04 * opacity);
        return new Vector3(scale, scale, 1);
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
