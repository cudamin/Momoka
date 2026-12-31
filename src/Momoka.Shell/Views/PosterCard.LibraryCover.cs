using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Shapes;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Theming;
using System.Numerics;
using Windows.Foundation;
using Windows.UI.ViewManagement;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

public sealed partial class PosterCard
{
    private void OnLibraryCoverThemeChanged(FrameworkElement sender, object args)
    {
        if (Card is { } card)
            LibraryCoverHost.Content = LibraryCover(card.HomeLibraryCoverPreset, card.HomeLibraryCoverImages,
                card.NeedsLibraryIllustration, card.Title, card.Item.IdentityKey);
    }

    // 构图参考呀哈哈封面工坊 preset_templates.py 的静态模板，4943fb3a5bd00cc0e8b1b6f79f84bf2f1922ce41。
    // 原生绘图参考 Gallery 6de91feccadfbb0a796b71caedead5a2284f730e 的 Samples/Image (UniformToFill)、
    // Viewbox (整组缩放)、ImplicitTransition (旋转/渐变)。没有对应库封面组合；这里独立组合原生元素。
    // WinUI Clip 仅支持 RectangleGeometry，海报墙出框部分靠矩形 Clip 裁切。
    private UIElement? LibraryCover(string? preset, IReadOnlyList<BitmapImage>? pictures,
        bool needsIllustration, string title, string identity)
    {
        // 预设覆盖封面不保留外框浅色描边，避免顶角露出白色短线；关闭时恢复样式。
        if (preset is null) Art.ClearValue(Border.BorderThicknessProperty);
        else Art.BorderThickness = new Thickness(0);
        if (needsIllustration && Card is { IsHomeLibrary: false, Item.Type: EmbyItemType.Playlist })
        {
            if (new AccessibilitySettings().HighContrast) return null;
            var index = HomeLibraryCoverArtwork.PaletteIndex(identity);
            var palette = UiThemes.All[index].Colors;
            return CategoryPoster("\uE8FD", index, palette.Accent, palette.Window, palette.Text, standalone: true);
        }
        return CreateLibraryCover(preset, pictures, needsIllustration, title, identity, Card);
    }

    // 入口卡片和展开面板分别创建元素，共用图片、顺序、配色与文字构图。
    internal static UIElement? CreateLibraryCover(CardItem card) =>
        CreateLibraryCover(card.HomeLibraryCoverPreset, card.HomeLibraryCoverImages,
            card.NeedsLibraryIllustration, card.Title, card.Item.IdentityKey, card);

    private static UIElement? CreateLibraryCover(string? preset, IReadOnlyList<BitmapImage>? pictures,
        bool needsIllustration, string title, string identity, CardItem? card)
    {
        // 原图模式也不空着。此处只画静态叠卡，不改变卡片的取图路径，原图到达就撤下。
        if (needsIllustration) preset = HomeLibraryCoverPresets.Stack;
        if (preset is null) return null;
        var canvas = new Canvas { Width = 208, Height = 117, Clip = new RectangleGeometry { Rect = new Rect(0, 0, 208, 117) } };
        var palette = UiThemes.All[HomeLibraryCoverArtwork.PaletteIndex(identity)].Colors;
        var start = palette.Window;
        var end = palette.SurfaceAlt.Mix(palette.Accent, 0.28);
        var ink = palette.Text;
        var highContrast = new AccessibilitySettings().HighContrast;
        Storyboard? motion = null;
        if (highContrast)
        {
            var colors = new UISettings();
            var background = colors.GetColorValue(UIColorType.Background);
            var foreground = colors.GetColorValue(UIColorType.Foreground);
            start = end = new(background.A, background.R, background.G, background.B);
            ink = new(foreground.A, foreground.R, foreground.G, foreground.B);
        }
        canvas.Background = preset == HomeLibraryCoverPresets.Stack && !highContrast
            ? StackGradient(start, end, palette.Accent) : Gradient(start, end);
        IReadOnlyList<BitmapImage> images = pictures is { Count: > 0 } ? pictures
            : card?.Poster is { } poster ? [poster] : card?.LibraryCoverTile is { } tile ? [tile] : [];
        var aurora = preset == HomeLibraryCoverPresets.Aurora;
        // 分类插画只用于绘制，不放进图片缓存，也不借用其它库或上一次连接的海报。
        var glyph = images.Count == 0 ? CategoryGlyph(card) : null;
        var tileCount = glyph is null ? images.Count : 6;
        var textOnly = highContrast || preset == HomeLibraryCoverPresets.Gradient || tileCount == 0 && !aurora;
        if (!textOnly)
        {
            switch (preset)
            {
                case HomeLibraryCoverPresets.FilmDrift:
                    motion = new Storyboard();
                    AddFilmDrift(motion);
                    AddCaptionWash();
                    break;
                case HomeLibraryCoverPresets.Aurora:
                    motion = new Storyboard();
                    AddAurora(motion);
                    break;
                case HomeLibraryCoverPresets.Stack:
                    // 悬浮扇形：最新海报在前卡，较早两张分列后侧；不足三张时复用已有封面。
                    AddStackCard(StackPicture(1), 108, 22, 56, 82, -14, 0.52);
                    AddStackCard(StackPicture(2), 145, 21, 56, 82, 14, 0.68);
                    AddStackCard(StackPicture(0), 126, 13, 62, 92);
                    break;
                case HomeLibraryCoverPresets.Wall:
                    // 原模板九张海报右侧出框，少图稳定循环补足；同一张 BitmapImage 可由多个 Image 共用。
                    int[] order = [2, 0, 4, 3, 1, 5, 8, 7, 6];
                    for (var row = 0; row < 3; row++)
                        for (var column = 0; column < 3; column++)
                            AddImage(Picture(order[row * 3 + column] % tileCount),
                                106 + column * 50.5 - row * 18.9, -36 + row * 67.2,
                                44.5, 66.2, 15.8);
                    // 左侧文字区保持足够对比，右端渐隐到海报墙，底色与整张封面同源。
                    var shade = new Rectangle
                    {
                        Width = 108,
                        Height = 117,
                        Fill = new LinearGradientBrush
                        {
                            StartPoint = new(0, 0),
                            EndPoint = new(1, 0),
                            GradientStops = [new GradientStop { Offset = 0, Color = Color(start) },
                            new GradientStop { Offset = 0.76, Color = Color(start) },
                            new GradientStop { Offset = 1, Color = Color(start.WithAlpha(0)) }]
                        }
                    };
                    canvas.Children.Add(shade);
                    break;
            }
        }
        if (preset == HomeLibraryCoverPresets.Stack && !textOnly)
        {
            var accent = new Border
            {
                Width = 20,
                Height = 3,
                CornerRadius = (CornerRadius)Application.Current.Resources["EgThinAccentCornerRadius"],
                Background = new SolidColorBrush(Color(palette.Accent))
            };
            Canvas.SetLeft(accent, 12);
            Canvas.SetTop(accent, 18);
            canvas.Children.Add(accent);
        }
        var heading = new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources[motion is null ? "EgDataStrongStyle" : "EgSubheadStyle"],
            Foreground = new SolidColorBrush(Color(ink)),
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Width = textOnly ? 172 : aurora ? 122 : 84,
            MaxLines = 2,
            TextAlignment = textOnly ? TextAlignment.Center : TextAlignment.Left
        };
        var text = new Grid { Width = heading.Width, Height = 75 };
        heading.VerticalAlignment = VerticalAlignment.Center;
        text.Children.Add(heading);
        Canvas.SetLeft(text, textOnly ? 18 : motion is not null ? 14 : 10);
        Canvas.SetTop(text, preset == HomeLibraryCoverPresets.Stack && !textOnly ? 26 : aurora && !textOnly ? 14 : 21);
        canvas.Children.Add(text);
        var cover = new Viewbox { Stretch = Stretch.Fill, Child = canvas };
        if (motion is not null) _ = new LibraryCoverMotion(cover, motion);
        return cover;

        UIElement StackPicture(int position) => Picture(Math.Min(position, tileCount - 1));

        UIElement Picture(int index) => glyph is null
            ? new Image { Source = images[index], Stretch = Stretch.UniformToFill }
            : CategoryPoster(glyph, index, palette.Accent, start, ink);

        void AddFilmDrift(Storyboard board)
        {
            // 两卷分别放奇偶序号的海报，末尾重复足以遮满可见区域的四格，回环时图像与齿孔同时对齐。
            var reels = new Canvas
            {
                Width = 160,
                Height = 144,
                RenderTransformOrigin = new(.5, .5),
                RenderTransform = new RotateTransform { Angle = -10 }
            };
            Canvas.SetLeft(reels, 68);
            Canvas.SetTop(reels, -14);
            FilmStrip(reels, board, 0, 16);
            FilmStrip(reels, board, 1, 19);
            canvas.Children.Add(reels);
        }

        void FilmStrip(Canvas reels, Storyboard board, int row, int seconds)
        {
            const int pitch = 44;
            var count = Math.Max(3, (Math.Min(tileCount, 9) + 1 - row) / 2);
            var distance = count * pitch;
            var from = row == 0 ? 0 : -distance;
            var transform = new TranslateTransform { X = from };
            var strip = new Canvas
            {
                Width = distance + 4 * pitch,
                Height = 70,
                Background = new SolidColorBrush(Color(start)),
                RenderTransform = transform
            };
            // 覆盖整格，在海报左右各 2 DIP 内过渡。渐变的外沿落在缝里，避免与海报边界重复抗锯齿而漏出亮点。
            const int inset = 1;
            const int right = inset + HomeLibraryCoverPresets.FilmFrameWidth;
            var edges = new LinearGradientBrush
            {
                StartPoint = new(0, 0),
                EndPoint = new(1, 0),
                GradientStops = [new GradientStop { Offset = (double)inset / pitch, Color = Color(start) },
                    new GradientStop { Offset = (inset + 2d) / pitch, Color = Color(start.WithAlpha(0)) },
                    new GradientStop { Offset = (right - 2d) / pitch, Color = Color(start.WithAlpha(0)) },
                    new GradientStop { Offset = (double)right / pitch, Color = Color(start) }]
            };
            for (var index = 0; index < count + 4; index++)
            {
                var pictureIndex = (2 * (index % count) + row) % tileCount;
                var frame = new Border
                {
                    Width = HomeLibraryCoverPresets.FilmFrameWidth,
                    Height = 58,
                    CornerRadius = (CornerRadius)Application.Current.Resources["EgLibraryCoverTileCornerRadius"],
                    Child = Picture(pictureIndex)
                };
                Canvas.SetLeft(frame, index * pitch + inset);
                Canvas.SetTop(frame, 6);
                strip.Children.Add(frame);
                var shade = new Rectangle { Width = pitch, Height = frame.Height, Fill = edges };
                Canvas.SetLeft(shade, index * pitch);
                Canvas.SetTop(shade, 6);
                strip.Children.Add(shade);
            }
            foreach (var y in new[] { 3, 67 })
                strip.Children.Add(new Line
                {
                    X1 = 0,
                    X2 = strip.Width,
                    Y1 = y,
                    Y2 = y,
                    Stroke = new SolidColorBrush(Color(ink.WithAlpha(72))),
                    StrokeThickness = 2,
                    StrokeDashArray = [2.5, 3]
                });
            Canvas.SetLeft(strip, row == 0 ? 0 : -12);
            Canvas.SetTop(strip, 72 * row);
            reels.Children.Add(strip);
            LibraryCoverMotion.Animate(board, transform, nameof(TranslateTransform.X), from,
                row == 0 ? -distance : 0, seconds, reverse: false);
        }

        void AddAurora(Storyboard board)
        {
            var glow = palette.Accent;
            var cool = UiThemes.Resolve("midnight").Colors.Accent;
            var horizon = end.Mix(glow, .55);
            canvas.Background = Gradient(start, horizon);
            Curtain(cool, 38, 7.4, 5.8, new(30, 84), new(112, 13), new(126, 87), new(226, 24));
            Curtain(glow.Mix(ink, .18), -34, 9.1, 7.3, new(62, 72), new(146, 71), new(130, 9), new(268, 29));
            foreach (var (x, y) in new[] { (22, 19), (53, 27), (82, 12), (114, 31), (126, 16), (154, 10), (194, 24), (104, 52) })
                Disc(x, y, x % 2 == 0 ? 1 : 2, ink.WithAlpha(170));
            Disc(164, 32, 24, ink.WithAlpha(38));
            Disc(164, 32, 17, ink.Mix(glow, .12));
            canvas.Children.Add(new Polygon
            {
                Points = [new(0, 91), new(55, 71), new(88, 82), new(125, 58), new(134, 62),
                    new(143, 56), new(166, 72), new(191, 52), new(208, 63), new(208, 94), new(0, 94)],
                Fill = Gradient(end, start.Mix(cool, .17))
            });
            canvas.Children.Add(new Polygon
            {
                Points = [new(0, 72), new(38, 80), new(58, 78), new(118, 92), new(151, 86),
                    new(176, 74), new(186, 77), new(208, 68), new(208, 117), new(0, 117)],
                Fill = Gradient(start, end.Mix(start, .48))
            });
            canvas.Children.Add(new Polygon
            {
                Points = [new(0, 99), new(208, 91), new(208, 117), new(0, 117)],
                Fill = Gradient(horizon, start)
            });
            foreach (var (x, y, width) in new[] { (158, 96, 13), (153, 99, 19), (161, 102, 14), (156, 106, 8) })
                canvas.Children.Add(new Line
                {
                    X1 = x,
                    X2 = x + width,
                    Y1 = y,
                    Y2 = y,
                    StrokeThickness = 1,
                    Stroke = new SolidColorBrush(Color(ink.WithAlpha(104)))
                });
            AddCaptionWash();

            void Disc(int x, int y, int size, ThemeColor color)
            {
                var disc = new Ellipse { Width = size, Height = size, Fill = new SolidColorBrush(Color(color)) };
                Canvas.SetLeft(disc, x - size / 2d);
                Canvas.SetTop(disc, y - size / 2d);
                canvas.Children.Add(disc);
            }

            void Curtain(ThemeColor tint, double shift, double seconds, double fade, Point origin, Point a, Point b, Point c)
            {
                var transform = new TranslateTransform();
                var figure = new PathFigure { StartPoint = origin, IsClosed = true };
                figure.Segments.Add(new BezierSegment { Point1 = a, Point2 = b, Point3 = c });
                figure.Segments.Add(new LineSegment { Point = new(c.X, -20) });
                figure.Segments.Add(new LineSegment { Point = new(origin.X, -20) });
                var brush = Gradient(tint.WithAlpha(0), tint);
                brush.StartPoint = new(0, .22);
                brush.EndPoint = new(.2, .92);
                var ribbon = new Microsoft.UI.Xaml.Shapes.Path
                {
                    Data = new PathGeometry { Figures = [figure] },
                    Fill = brush,
                    Opacity = .65,
                    RenderTransform = transform
                };
                canvas.Children.Add(ribbon);
                LibraryCoverMotion.Animate(board, transform, nameof(TranslateTransform.X), 0, shift, seconds);
                LibraryCoverMotion.Animate(board, ribbon, nameof(Opacity), .48, .88, fade);
            }
        }

        void AddCaptionWash()
        {
            var shade = new Rectangle
            {
                Width = aurora ? 156 : 112,
                Height = 117,
                Fill = new LinearGradientBrush
                {
                    StartPoint = new(0, 0),
                    EndPoint = new(1, 0),
                    GradientStops = [new GradientStop { Offset = 0, Color = Color(start) },
                        new GradientStop { Offset = aurora ? 0.38 : 0.72, Color = Color(start.WithAlpha(246)) },
                        new GradientStop { Offset = 1, Color = Color(start.WithAlpha(0)) }]
                }
            };
            canvas.Children.Add(shade);
        }

        void AddStackCard(UIElement picture, double x, double y, double width, double height,
            double rotation = 0, double opacity = 1)
        {
            var corners = (CornerRadius)Application.Current.Resources["EgSmallArtworkCornerRadius"];
            var card = new Grid
            {
                Width = width,
                Height = height,
                Opacity = opacity,
                RenderTransformOrigin = new(0.5, 0.5),
                RenderTransform = new RotateTransform { Angle = rotation }
            };
            // 小尺寸下用两层低透明圆角偏移形成柔影，不为静态封面引入 Composition 生命周期。
            card.Children.Add(new Border
            {
                Margin = new Thickness(-3, 5, -3, -1),
                CornerRadius = ShadowCorners(2),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(22, 0, 0, 0))
            });
            card.Children.Add(new Border
            {
                Margin = new Thickness(-1, 3, -1, 1),
                CornerRadius = ShadowCorners(1),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(42, 0, 0, 0))
            });
            card.Children.Add(new Border
            {
                CornerRadius = corners,
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(36, 255, 255, 255)),
                Child = picture
            });
            Canvas.SetLeft(card, x);
            Canvas.SetTop(card, y);
            canvas.Children.Add(card);

            CornerRadius ShadowCorners(double spread) => new(corners.TopLeft + spread, corners.TopRight + spread,
                corners.BottomRight + spread, corners.BottomLeft + spread);
        }

        void AddImage(UIElement picture, double x, double y, double width, double height, double rotation)
        {
            var frame = new Border
            {
                Width = width,
                Height = height,
                CornerRadius = (CornerRadius)Application.Current.Resources["EgLibraryCoverTileCornerRadius"],
                RenderTransformOrigin = new(0.5, 0.5),
                RenderTransform = new RotateTransform { Angle = rotation },
                Child = picture
            };
            Canvas.SetLeft(frame, x);
            Canvas.SetTop(frame, y);
            canvas.Children.Add(frame);
        }
    }

    private static string? CategoryGlyph(CardItem? card) => card switch
    {
        { IsSubscriptionLibrary: true, Item.Id: HomeLayout.MoviePilotMovies } => "\uE8B2",
        { IsSubscriptionLibrary: true, Item.Id: HomeLayout.MoviePilotSeries } => "\uE7F4",
        { Item: var item } when IsPlaylist(item) => "\uE8FD",
        { IsHomeLibrary: true } => "\uE8B7",
        _ => null
    };

    private static bool IsPlaylist(EmbyItem item) => item.Type == EmbyItemType.Playlist
        || item.CollectionType?.Trim().ToLowerInvariant() is "playlists" or "playlist"
        || (string.IsNullOrWhiteSpace(item.CollectionType) && item.Name?.Trim().ToLowerInvariant() is "播放列表" or "playlists");

    // 胶片两轨按奇偶交错，每三格一张分类标记，其余两格为不同配色的山景。
    private static Viewbox CategoryPoster(string glyph, int index, ThemeColor accent, ThemeColor night, ThemeColor ink, bool standalone = false)
    {
        var sky = UiThemes.All[index % 5].Colors.Accent.Mix(accent, .35);
        var paper = new Canvas { Width = 41, Height = 58, Background = Gradient(night.Mix(sky, .28), sky) };
        var showGlyph = standalone || index % 3 == 0;
        if (showGlyph)
        {
            var icon = new FontIcon
            {
                Glyph = glyph,
                Width = 41,
                Height = 52,
                Style = (Style)Application.Current.Resources["EgArtworkEmptyGlyphStyle"],
                Foreground = new SolidColorBrush(Color(ink))
            };
            paper.Children.Add(icon);
        }
        else
        {
            var sun = new Ellipse { Width = 17, Height = 17, Fill = new SolidColorBrush(Color(ink.WithAlpha(210))) };
            Canvas.SetLeft(sun, index % 2 == 0 ? 6 : 18);
            Canvas.SetTop(sun, 9 + index * 2);
            paper.Children.Add(sun);
        }
        var peak = showGlyph ? 39 : 22 + index;
        paper.Children.Add(new Polygon
        {
            Points = [new(0, 42), new(11, peak + 5), new(19, peak + 9), new(32, peak), new(41, 37), new(41, 58), new(0, 58)],
            Fill = Gradient(accent.Mix(night, .4), night)
        });
        paper.Children.Add(new Polygon
        {
            Points = [new(0, 46), new(13, 40 + index), new(26, 48), new(41, 42 - index), new(41, 58), new(0, 58)],
            Fill = new SolidColorBrush(Color(night.WithAlpha(210)))
        });
        return new Viewbox { Stretch = Stretch.Fill, Child = paper };
    }

    // 封面画布自己按矩形裁海报墙，外框的圆角不会穿过 ContentPresenter 裁到它；
    // 在 ArtContent 这一层统一按封面档裁圆角，媒体库入口和悬停预览才不会在角上露出直角海报。
    private void ClipArtToPosterCorners()
    {
        if (ArtContent.ActualWidth <= 0 || ArtContent.ActualHeight <= 0) return;
        var corner = (CornerRadius)Application.Current.Resources["EgPosterCornerRadius"];
        var visual = ElementCompositionPreview.GetElementVisual(ArtContent);
        var compositor = visual.Compositor;
        var geometry = compositor.CreateRoundedRectangleGeometry();
        geometry.Size = new Vector2((float)ArtContent.ActualWidth, (float)ArtContent.ActualHeight);
        geometry.CornerRadius = new Vector2((float)corner.TopLeft);
        visual.Clip = compositor.CreateGeometricClip(geometry);
    }

    private static Windows.UI.Color Color(ThemeColor color) => Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B);

    private static LinearGradientBrush StackGradient(ThemeColor start, ThemeColor end, ThemeColor accent) => new()
    {
        StartPoint = new(0, 0),
        EndPoint = new(1, 1),
        GradientStops = [new GradientStop { Offset = 0, Color = Color(start) },
            new GradientStop { Offset = 0.58, Color = Color(end) },
            new GradientStop { Offset = 1, Color = Color(end.Mix(accent, 0.38)) }]
    };

    private static LinearGradientBrush Gradient(ThemeColor start, ThemeColor end) => new()
    {
        StartPoint = new(0, 0),
        EndPoint = new(1, 1),
        GradientStops = [new GradientStop { Offset = 0, Color = Color(start) },
            new GradientStop { Offset = 1, Color = Color(end) }]
    };
}
