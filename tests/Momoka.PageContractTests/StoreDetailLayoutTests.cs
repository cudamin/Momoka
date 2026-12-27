using System.Text.RegularExpressions;
using System.Xml.Linq;
using StoreBackdropBlend = Momoka.Shell.Views.StoreBackdropBlend;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 商店详情版式与「从头开始」入口的源码契约（2026-11-14 用户令：参考微软商店条目页重排详情页，并把
/// 从头开始折进「更多」）。实际父子关系、尺寸和命中区由 Shell 原生探针核对；这里钉的是 XAML 结构和
/// 两条接线，免得改版时入口悄悄消失。
/// </summary>
internal static class StoreDetailLayoutTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Register()
    {
        Test("详情两种版式的媒体源、音频和字幕选择框复用各自的本地化标签", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "DetailPage.xaml"));
            foreach (var prefix in new[] { "Column", "" })
                foreach (var (name, uid) in new[] { ("Source", 2), ("Audio", 3), ("Subtitle", 4) })
                {
                    var id = prefix + name;
                    var picker = page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == id + "Picker");
                    var label = (prefix.Length == 0 ? picker : picker.Parent!).Descendants().Single(element =>
                        (string?)element.Attribute(X + "Uid") == "DetailPage_TextBlock" + uid);
                    Assert.Equal(id + "Label", (string?)label.Attribute(X + "Name"));
                    Assert.Equal("{x:Bind " + id + "Label.Text, Mode=OneWay}", (string?)picker.Attribute("AutomationProperties.Name"));
                }
        });
        Test("详情背景：剧照和环境底的左右渐隐逐像素镜像", () =>
        {
            foreach (var ambient in new[] { false, true })
            {
                var mask = StoreBackdropBlend.Mask(ambient, symmetric: true);
                var side = StoreBackdropBlend.Side;
                for (var y = 0; y < side; y++)
                    for (var x = 0; x < side; x++)
                    {
                        var alpha = mask[(y * side + x) * 4 + 3];
                        var mirror = mask[(y * side + side - 1 - x) * 4 + 3];
                        Assert.Equal(alpha, mirror, $"左右渐隐不同：ambient={ambient}, ({x},{y})");
                    }
            }
            for (var x = 0; x <= 100; x++)
                Assert.True(Math.Abs(StoreBackdropBlend.Alpha(x / 100d, 0.2, false)
                    - StoreBackdropBlend.Alpha(1 - x / 100d, 0.2, false)) < 1e-9, "预告与剧照没有共用镜像曲线");
        });
        Test("商店预览圆角：从应用资源读取全局键，页面样式仍取局部字典", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "DetailPage.xaml"));
            var styles = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Theme", "Styles.xaml"));
            Assert.False(page.Descendants().Any(element => (string?)element.Attribute(X + "Key") == "EgCardCornerRadius"),
                "全局圆角被复制进页面，掩盖了资源归属错误");
            Assert.Equal("16", styles.Descendants().Single(element =>
                (string?)element.Attribute(X + "Key") == "EgCardCornerRadius").Value);
            var store = Source("Views/DetailPage.Store.cs");
            Assert.Contains("? (CornerRadius)Application.Current.Resources[\"EgCardCornerRadius\"] : default;", store);
            foreach (var key in new[] { "EgRoundButtonStyle", "EgPillButtonStyle", "EgStoreCoverActionButtonStyle" })
            {
                Assert.True(page.Descendants().Any(element => (string?)element.Attribute(X + "Key") == key),
                    key + " 不在页面局部资源中");
                Assert.Contains("\"" + key + "\"", store);
            }
        });
        Test("商店渐变：窄窗材料与图片共用最终遮罩，离页清缓存，浅色前景同步", () =>
        {
            foreach (var name in new[] { "DetailPage", "MoviePilotSubscriptionPage" })
            {
                var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", name + ".xaml"));
                var acrylic = page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "StoreBackdropAcrylic");
                Assert.Equal("StoreBackdropContent", (string?)acrylic.Parent!.Attribute(X + "Name"));
                Assert.Null(acrylic.Attribute("Margin"));
                var source = Source("Views/" + name + ".xaml.cs");
                Assert.Contains("_storeAmbientBrush.Clear();", source);
                Assert.Contains("_storeTint.Clear();", source);
            }
            var reading = Source("Views/DetailPage.Appearance.cs");
            Assert.Contains("ViewModel.StoreMode && !ThemeHost.Current.IsDark", reading);
            Assert.Contains("? accent : storeInk", reading);
            var mp = Source("Views/MoviePilotSubscriptionPage.Appearance.cs");
            Assert.Contains(": !ThemeHost.Current.IsDark", mp);
            Assert.Contains("? ThemeHost.ToColor(ThemeHost.Current.Colors.Text)", mp);
            Assert.Contains("MediaMeta.Foreground = new SolidColorBrush(heroInk);", mp);
            var detailTrailer = Source("Views/DetailPage.StoreTrailer.cs");
            Assert.Contains("_storeAmbientBrush.Frame", detailTrailer);
            Assert.Contains("StoreTrailer.Brush.Resolve(", detailTrailer);
            Assert.Contains("StoreTrailer.ScrollStoreTrailer();", detailTrailer);
            var trailer = Source("Views/StoreTrailerController.cs");
            Assert.Contains("Brush.Clear();", trailer);
            Assert.Contains("foundation.Background = null;", trailer);
            Assert.Contains("foundation.Visibility = Visibility.Collapsed;", trailer);
            Assert.Contains("_storeTrailerUserPaused || _storeTrailerScrollPaused", trailer);
            // 滚过阈值的那一帧只暂停一次：每来一个 ViewChanged 就往播放器/WebView2 塞一条暂停消息，
            // 在商店页连续滚动时会变成每帧一条。
            Assert.Contains("if (_storeTrailerScrollPaused) return;", trailer);
            Assert.Contains("nameof(DetailViewModel.StoreAmbientHeight)", Source("Views/DetailPage.Trailers.cs"));
            var detail = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "DetailPage.xaml"));
            Assert.Equal("1", (string?)detail.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "StoreTrailerFade").Attribute("Canvas.ZIndex"));
            var content = detail.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "StoreScrollContent");
            var layers = content.Elements().Select(element => (string?)element.Attribute(X + "Name")).ToArray();
            Assert.True(Array.IndexOf(layers, "StoreTrailerFoundation") < Array.IndexOf(layers, "StoreAmbient")
                && Array.IndexOf(layers, "StoreAmbient") < Array.IndexOf(layers, "StoreTrailerHost"), "视频局部底层遮住了环境图或视频");
        });
        Test("商店详情：四颗键全在日期行下方，三颗图标在上、播放键在下且同宽，连播保留集卡右上", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "DetailPage.xaml"));
            XElement Named(string name) => page.Descendants()
                .Single(element => (string?)element.Attribute(X + "Name") == name);

            // 整块操作键跟在日期行（StoreRatingRow）后面，排在片名那一栏里。
            var block = Named("StoreActionBlock");
            Assert.Equal("HeroStack", (string?)block.Parent!.Attribute(X + "Name"));
            Assert.Equal("StoreRatingRow", (string?)block.ElementsBeforeSelf().Last().Attribute(X + "Name"));
            Assert.Equal("{x:Bind ViewModel.StoreCoverActionsVisibility, Mode=OneWay}",
                (string?)block.Attribute("Visibility"));
            Assert.Equal("Left", (string?)block.Attribute("HorizontalAlignment"));
            var stack = Named("StoreActionStack");
            Assert.Equal("StoreActionBlock", (string?)stack.Parent!.Attribute(X + "Name"));
            Assert.Equal("Vertical", (string?)stack.Attribute("Orientation"));
            Assert.Equal("8", (string?)stack.Attribute("Spacing"));
            // 三颗图标一行在上，三列等分；宽度由播放键实测宽回写（初值 3×44）。
            var coverActions = Named("StoreCoverActions");
            Assert.Equal("StoreActionStack", (string?)coverActions.Parent!.Attribute(X + "Name"));
            Assert.Equal("132", (string?)coverActions.Attribute("Width"));
            var columns = coverActions.Elements()
                .Single(element => element.Name.LocalName == "Grid.ColumnDefinitions").Elements().ToArray();
            Assert.Equal(3, columns.Length);
            foreach (var column in columns)
                Assert.Equal("*", (string?)column.Attribute("Width"));
            // 主播放键在它们下面，占满整行宽度。
            var playSlot = Named("StorePlaySlot");
            Assert.Equal("StoreActionStack", (string?)playSlot.Parent!.Attribute(X + "Name"));
            Assert.Equal("OnStorePlaySlotSizeChanged", (string?)playSlot.Attribute("SizeChanged"));
            Assert.False(page.Descendants().Any(element => element.Name.LocalName == "TranslateTransform"
                && (string?)element.Parent!.Parent!.Attribute(X + "Name") == "StorePlaySlot"));
            Assert.False(page.Descendants().Any(element => (string?)element.Attribute(X + "Name") == "StoreCoverBadges"));
            var storeButton = page.Descendants().Single(element => (string?)element.Attribute(X + "Key") == "EgStoreCoverActionButtonStyle");
            Assert.Equal("{StaticResource DefaultButtonStyle}", (string?)storeButton.Attribute("BasedOn"));
            Assert.Equal("0", (string?)storeButton.Elements().Single(element => (string?)element.Attribute("Property") == "BorderThickness").Attribute("Value"));
            Assert.False(storeButton.Descendants().Any(element => element.Name.LocalName == "ControlTemplate"));
            Assert.Equal("ColumnActions", (string?)Named("ColumnActionRow").Parent!.Attribute(X + "Name"));
            // 主播放键回到带字的药丸样式：标签不再跟商店模式收起来。
            var play = Named("ColumnPlayButton");
            Assert.Equal("{StaticResource EgPlayButtonStyle}", (string?)play.Attribute("Style"));
            Assert.False(play.Descendants().Any(element => (string?)element.Attribute("Visibility")
                == "{x:Bind ViewModel.ColumnPlayLabelsVisibility, Mode=OneWay}"));
            // 已看那颗键的文字组在商店模式整组收起（用户确认「收成图标」）。
            Assert.Equal("{x:Bind ViewModel.ColumnWatchedLabelsVisibility, Mode=OneWay}",
                (string?)Named("ColumnWatchedLabels").Attribute("Visibility"));
            var store = Source("Views/DetailPage.Store.cs");
            Assert.Contains("MoveToPanel(ColumnPlayButton, StorePlaySlot);", store);
            Assert.Contains("MoveToPanel(ColumnMoreButton, StoreCoverActions);", store);
            Assert.Contains("MoveToPanel(ColumnFavoriteButton, StoreCoverActions);", store);
            Assert.Contains("MoveToPanel(ColumnWatchedButton, StoreCoverActions);", store);
            Assert.Contains("Grid.SetColumn(icons[index], index);", store);
            Assert.Contains("StoreCoverActions.Width = StorePlaySlot.ActualWidth;", store);
            Assert.Contains("PlaceStoreActionButtons(store);", store);
            Assert.Contains("button.Background = (Microsoft.UI.Xaml.Media.Brush)button.Resources[\"ButtonBackground\"];", store);
            Assert.Contains("\"EgPlayButtonStyle\"", store);
            foreach (var name in new[] { "ColumnPlayButton", "ColumnWatchedButton", "ColumnFavoriteButton", "ColumnMoreButton" })
                Assert.NotNull(Named(name).Attribute("AutomationProperties.Name"));
            Assert.Contains("EpisodeHead.Trailing = StoreContinueEntry;", store);
            Assert.Contains("RestoreToActions(ColumnPlayButton, 0);", store);
            Assert.Contains("RestoreToActions(StoreContinueEntry, ColumnActionRow.Children.Count);", store);
            // 连播在商店档是开关（2026-11-16 用户参考图）：左边带「连播」标签，
            // 轨道直接用主题强调色三态，不写死颜色值。
            var continueEntry = Named("StoreContinueEntry");
            Assert.Equal("StackPanel", continueEntry.Name.LocalName);
            Assert.Equal("Horizontal", (string?)continueEntry.Attribute("Orientation"));
            Assert.Equal("8", (string?)continueEntry.Attribute("Spacing"));
            Assert.Equal("{x:Bind ViewModel.StoreContinueVisibility, Mode=OneWay}",
                (string?)continueEntry.Attribute("Visibility"));
            var continueLabel = continueEntry.Elements().Single(element => element.Name.LocalName == "TextBlock");
            Assert.Equal("连播", (string?)continueLabel.Attribute("Text"));
            var continueSwitch = Named("StoreContinueSwitch");
            Assert.Equal("ToggleSwitch", continueSwitch.Name.LocalName);
            var continueSwitchScale = continueSwitch.Parent!;
            Assert.Equal("Viewbox", continueSwitchScale.Name.LocalName);
            Assert.Equal("StoreContinueSwitchScale", (string?)continueSwitchScale.Attribute(X + "Name"));
            Assert.Equal("32", (string?)continueSwitchScale.Attribute("Height"));
            Assert.Equal("Uniform", (string?)continueSwitchScale.Attribute("Stretch"));
            Assert.Equal("StoreContinueEntry", (string?)continueSwitchScale.Parent!.Attribute(X + "Name"));
            Assert.Equal("{x:Bind ViewModel.ContinuePlay, Mode=TwoWay}", (string?)continueSwitch.Attribute("IsOn"));
            Assert.Equal("开", (string?)continueSwitch.Attribute("OnContent"));
            Assert.Equal("关", (string?)continueSwitch.Attribute("OffContent"));
            var switchThemeDicts = continueSwitch.Elements().Single(element => element.Name.LocalName == "ToggleSwitch.Resources")
                .Elements().Single(element => element.Name.LocalName == "ResourceDictionary")
                .Elements().Single(element => element.Name.LocalName == "ResourceDictionary.ThemeDictionaries")
                .Elements().ToDictionary(dict => (string?)dict.Attribute(X + "Key") ?? string.Empty);
            Assert.True(switchThemeDicts.ContainsKey("HighContrast"), "连播开关缺少高对比度主题分支");
            var neutralSwitchResources = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ToggleSwitchFillOn"] = "EgTextDimBrush",
                ["ToggleSwitchFillOnPointerOver"] = "EgTextBrush",
                ["ToggleSwitchFillOnPressed"] = "EgTextFaintBrush",
                ["ToggleSwitchFillOnDisabled"] = "EgTextFaintBrush",
                ["ToggleSwitchStrokeOn"] = "EgTextDimBrush",
                ["ToggleSwitchStrokeOnPointerOver"] = "EgTextBrush",
                ["ToggleSwitchStrokeOnPressed"] = "EgTextFaintBrush",
                ["ToggleSwitchStrokeOnDisabled"] = "EgTextFaintBrush",
                ["ToggleSwitchKnobFillOn"] = "EgWindowBrush",
                ["ToggleSwitchKnobFillOnPointerOver"] = "EgWindowBrush",
                ["ToggleSwitchKnobFillOnPressed"] = "EgWindowBrush",
                ["ToggleSwitchKnobFillOnDisabled"] = "EgWindowBrush",
            };
            foreach (var theme in new[] { "Dark", "Light" })
            {
                Assert.True(switchThemeDicts.TryGetValue(theme, out var dict), "连播开关缺少主题分支：" + theme);
                var switchResources = dict!.Elements().ToArray();
                Assert.Equal(neutralSwitchResources.Count, switchResources.Length);
                foreach (var resource in switchResources)
                {
                    var key = (string?)resource.Attribute(X + "Key");
                    var resourceKey = (string?)resource.Attribute("ResourceKey");
                    Assert.Equal("StaticResource", resource.Name.LocalName);
                    Assert.NotNull(key);
                    Assert.NotNull(resourceKey);
                    Assert.True(neutralSwitchResources.TryGetValue(key!, out var expectedResourceKey),
                        "连播开关含有未审核的开启状态资源：" + key);
                    Assert.Equal(expectedResourceKey, resourceKey);
                }
            }
            Assert.False(continueSwitch.Descendants().Any(element =>
                element.Name.LocalName == "SolidColorBrush" || element.Attribute("Color") is not null),
                "连播开关应使用主题中性色，不应写死颜色");
            // 沉浸档那颗药丸在商店模式让位给开关。
            Assert.Equal("{x:Bind ViewModel.ColumnContinueVisibility, Mode=OneWay}",
                (string?)Named("ColumnContinueButton").Attribute("Visibility"));
            Assert.Contains("StoreBackdropContent.CornerRadius = previewCorner;", store);
            Assert.Contains("StoreTrailerContent.CornerRadius = previewCorner;", store);
            // 加高下方渐变：同一列在 0.36 处已经离开满不透明。
            Assert.True(Momoka.Shell.Views.StoreBackdropBlend.Alpha(0.5, 0.36, ambient: false) < 0.999
                && Momoka.Shell.Views.StoreBackdropBlend.Alpha(0.5, 0.36, ambient: false) > 0.7,
                "右侧剧照的下方渐隐没有提前");
            Assert.True(Momoka.Shell.Views.StoreBackdropBlend.Alpha(0.5, 0.46, ambient: true) < 0.999,
                "环境底的下方渐隐没有提前");
            Assert.True(Momoka.Shell.Views.StoreBackdropBlend.Alpha(0.5, 0.95, ambient: false) > 0,
                "下方渐隐末端提前收成了全透明");
        });
        Test("商店渐变：左边与左上角的淡墨层夹在装饰背景与正文之间，随窗口拉伸", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "DetailPage.xaml"));
            XElement Named(string name) => page.Descendants()
                .Single(element => (string?)element.Attribute(X + "Name") == name);

            var shade = Named("StoreShade");
            Assert.Equal("StoreScrollContent", (string?)shade.Parent!.Attribute(X + "Name"));
            Assert.Equal("{x:Bind ViewModel.StoreAmbientHeight, Mode=OneWay}", (string?)shade.Attribute("Height"));
            Assert.Equal("{x:Bind ViewModel.Viewport, Mode=OneWay}", (string?)shade.Attribute("MinHeight"));
            Assert.Equal("Collapsed", (string?)shade.Attribute("Visibility"));
            Assert.Equal("False", (string?)shade.Attribute("IsHitTestVisible"));
            // 顺序：静图与环境底之后、预告片与正文之前 —— 压图不压视频、控制键和文字。
            var before = shade.ElementsBeforeSelf().Select(element => (string?)element.Attribute(X + "Name")).ToArray();
            Assert.True(before.Contains("StoreBackdrop") && before.Contains("StoreAmbient"),
                "淡墨层没有压在装饰背景之上");
            var after = shade.ElementsAfterSelf().ToArray();
            Assert.Equal("StackPanel", after[^1].Name.LocalName);
            Assert.True(after.Any(element => (string?)element.Attribute(X + "Name") == "StoreTrailerHost")
                && after.Any(element => (string?)element.Attribute(X + "Name") == "StoreTrailerControls"),
                "淡墨层盖到了预告片或控制键上");
            // 横向画刷按有效主题在代码里设置，XAML 只保留竖向初值，末端收成透明。
            Assert.False(Named("StoreShadeAcross").HasElements, "横向色标重新在 XAML 维护了一份");
            Assert.Null(Named("StoreShadeAcross").Attribute("Background"));
            var brushes = shade.Descendants().Where(element => element.Name.LocalName == "LinearGradientBrush").ToArray();
            Assert.Equal(1, brushes.Length);
            Assert.Equal("0.5,0", (string?)brushes[0].Attribute("StartPoint"));
            Assert.Equal("0.5,1", (string?)brushes[0].Attribute("EndPoint"));
            foreach (var brush in brushes)
            {
                var stops = brush.Elements().Where(element => element.Name.LocalName == "GradientStop").ToArray();
                Assert.True(stops.Length >= 3 && stops[^1].Attribute("Color")?.Value == "#000C0E11",
                    "渐变末端没有收成透明");
                Assert.True(stops.All(stop => stop.Attribute("Color")!.Value.EndsWith("0C0E11", StringComparison.Ordinal)),
                    "渐变没有用 #0C0E11 那一族墨色");
            }
            // 竖向 XAML 初值仍逐档核对共享色标；横向与视频都从生产色标生成，不再重复声明。
            var pages = new[]
            {
                page,
                XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPage.xaml"))
            };
            foreach (var sheet in pages)
            {
                var grid = sheet.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "StoreShade");
                var across = grid.Elements().Single(element => (string?)element.Attribute(X + "Name") == "StoreShadeAcross");
                Assert.False(across.HasElements, "横向色标重新在 XAML 维护了一份");
                Assert.Null(across.Attribute("Background"));
                var gradients = grid.Descendants().Where(element => element.Name.LocalName == "LinearGradientBrush").ToArray();
                Assert.Equal(1, gradients.Length, "XAML 没有只保留竖向初值");
                foreach (var (gradient, stops) in new[]
                {
                    (gradients[0], Momoka.Shell.Views.StoreBackdropBlend.ShadeDown)
                })
                {
                    var declared = gradient.Elements().Where(element => element.Name.LocalName == "GradientStop").ToArray();
                    Assert.Equal(stops.Length, declared.Length, "淡墨色标档数与代码不同");
                    for (var index = 0; index < stops.Length; index++)
                    {
                        var offset = double.Parse((string)declared[index].Attribute("Offset")!,
                            System.Globalization.CultureInfo.InvariantCulture);
                        Assert.True(Math.Abs(stops[index].Position - offset) < 1e-6,
                            $"淡墨第 {index + 1} 档的位置与代码不同：{offset} 对 {stops[index].Position}");
                        var color = (string)declared[index].Attribute("Color")!;
                        var alpha = Convert.ToInt32(color[1..3], 16) / 255d;
                        Assert.True(Math.Abs(stops[index].Alpha - alpha) < 1e-6,
                            $"淡墨第 {index + 1} 档的浓度与代码不同：{alpha} 对 {stops[index].Alpha}");
                        Assert.True(color.EndsWith("0C0E11", StringComparison.Ordinal), "淡墨没有用 #0C0E11 那一族墨色");
                    }
                }
                // 订阅页的横向阅读底伸到全文末尾，竖向渐变仍按预告片同一个视口高度计算。
                var verticalShade = grid;
                if (sheet != page)
                {
                    Assert.Null(grid.Attribute("Height"));
                    Assert.Equal("Stretch", (string?)grid.Attribute("VerticalAlignment"));
                    verticalShade = grid.Elements().Single(element => (string?)element.Attribute(X + "Name") == "StoreShadeDown");
                    Assert.Equal("Top", (string?)verticalShade.Attribute("VerticalAlignment"));
                    Assert.True(((string?)verticalShade.Attribute("MinHeight"))?.EndsWith("Viewport, Mode=OneWay}", StringComparison.Ordinal) == true);
                }
                Assert.True(((string?)verticalShade.Attribute("Height"))?.EndsWith("StoreAmbientHeight, Mode=OneWay}", StringComparison.Ordinal) == true,
                    "淡墨的高度不再跟环境底走");
                Assert.True(((string?)grid.Attribute("MinHeight"))?.EndsWith("Viewport, Mode=OneWay}", StringComparison.Ordinal) == true,
                    "淡墨不再最低铺满一屏");
            }
            Assert.Contains("Math.Max(ViewModel.StoreAmbientHeight, ViewModel.Viewport)", Source("Views/DetailPage.StoreTrailer.cs"));
            Assert.Contains("Math.Max(MediaViewModel.StoreAmbientHeight, MediaViewModel.Viewport)", Source("Views/MoviePilotSubscriptionPage.Trailer.cs"));
            Assert.Contains("StoreShade.Visibility = StoreBackdrop.Visibility;", Source("Views/DetailPage.Store.cs"));
            // 2026-11-16 用户令「在左上角加一层跟右侧一样的渐变」；2026-11-17 用户令订阅详情页也照媒体
            // 详情页：两页的环境底遮罩左端都起坡，左上角不再有一块从内容区左沿就满色的环境色。
            Assert.Contains("StoreBackdropFadeShape.AmbientSymmetric", Source("Views/DetailPage.Surfaces.cs"));
            Assert.Contains("StoreBackdropFadeShape.AmbientSymmetric", Source("Views/MoviePilotSubscriptionPage.Appearance.cs"));
            // 2026-11-18 用户令「改回主树的渐变样式」：左上方那块退回主树媒体详情页的左右对称直线坡
            // （左右各 28%）—— 左上角从透明起坡、平滑升到满色，不再是径向暗角。
            var mask = Momoka.Shell.Views.StoreBackdropBlend.Mask(ambient: true, symmetric: true);
            byte AmbientAlpha(double x) => mask[((int)Math.Round(0.35 * 127) * 128 + (int)Math.Round(x * 127)) * 4 + 3];
            Assert.Equal(0, AmbientAlpha(0));
            Assert.True(AmbientAlpha(0.1) is > 0 and < 255, "环境底左端没有渐隐");
            Assert.Equal(255, AmbientAlpha(0.5));
            // 2026-11-16 用户令「渐变要填满左右两边」：装饰带越过 1840 内容列，用负边距铺到窗口两边。
            var store = Source("Views/DetailPage.Store.cs");
            Assert.Contains("var bleed = store && Body.ActualWidth > columnWidth", store);
            Assert.Contains("? (Body.ActualWidth - columnWidth) / 2 : 0;", store);
            Assert.Contains("StoreAmbient.Margin = bleedMargin;", store);
            Assert.Contains("StoreShade.Margin = bleedMargin;", store);
        });
        Test("商店渐变：深浅模式跟随主题，两侧遮罩按剧照几何镜像", () =>
        {
            // 2026-11-27 用户令「把详情页背景图左侧改成深色的，浅色主题时候保持浅色」：横向那道按主题取两份。
            var pages = new[]
            {
                ("DetailPage.xaml", "ViewModel", "DetailPage.Store.cs"),
                ("MoviePilotSubscriptionPage.xaml", "MediaViewModel", "MoviePilotSubscriptionPage.Store.cs")
            };
            foreach (var (xaml, vm, code) in pages)
            {
                var sheet = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", xaml));
                var shade = sheet.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "StoreShade");
                var borders = shade.Elements().Where(element => element.Name.LocalName == "Border").ToArray();
                Assert.Equal(2, borders.Length);
                Assert.Equal("StoreShadeAcross", (string?)borders[0].Attribute(X + "Name"));
                Assert.Equal("StoreShadeDown", (string?)borders[1].Attribute(X + "Name"));
                // 两页的 code-behind 都按主题在浅色静态那支与深色几何那支之间换，几何与预告片同一套坐标。
                var source = Source("Views/" + code);
                Assert.Contains("StoreShadeAcross.Background = StoreBackdropStyle.Shade.Across;", source);
                Assert.Contains("if (ThemeHost.Current.IsDark)", source);
                Assert.Contains("_storeShadeDark.Resolve(", source);
                Assert.Contains(vm + ".StoreBackdropWidth);", source);
                Assert.Contains(vm + ".StorePreviewMargin.Right - " + vm + ".StoreBackdropWidth", source);
                Assert.Contains("StoreShadeDown.Background = StoreBackdropStyle.Shade.Down;", source);
            }
            var style = Source("Views/StoreBackdropStyle.cs");
            Assert.Contains("internal static class Shade", style);
            Assert.Contains("internal sealed class ShadeDark", style);
            Assert.Contains("StoreBackdropBlend.ShadeDarkStops(pageWidth, leftColumn, pictureWidth)", style);
            // 画刷方向跟色标那一道一致：横向左 → 右，竖向上 → 下（两档同一支）。搭反了在屏上是另一道渐变。
            Assert.Contains("internal static Brush Across => _across ??= ShadeBrush(StoreBackdropBlend.ShadeAcross, vertical: false);", style);
            Assert.Contains("internal static Brush Down => _down ??= ShadeBrush(StoreBackdropBlend.ShadeDown, vertical: true);", style);
            Assert.Contains("StartPoint = vertical ? new Point(0.5, 0) : new Point(0, 0.5),", style);
            Assert.Contains("EndPoint = vertical ? new Point(0.5, 1) : new Point(1, 0.5)", style);
            Assert.Contains("return _brush = ShadeBrush(stops, vertical: false);", style);
            // 预告片叠图按同一份浓墨补端点色：缓存键带上深浅，两页都把当前主题传进去。
            var brush = Source("Views/StoreVideoBrush.cs");
            Assert.Contains("double ShadeWidth, double ShadeHeight, bool Dark) _layout;", brush);
            Assert.Contains("shadeWidth, shadeHeight, dark);", brush);
            Assert.Contains("Math.Max(ViewModel.StoreAmbientHeight, ViewModel.Viewport), ThemeHost.Current.IsDark)", Source("Views/DetailPage.StoreTrailer.cs"));
            Assert.Contains("Math.Max(MediaViewModel.StoreAmbientHeight, MediaViewModel.Viewport), ThemeHost.Current.IsDark)", Source("Views/MoviePilotSubscriptionPage.Trailer.cs"));

            // 保留阅读底，图内两端同宽同浓；XAML 色标与视频取色的逐点计算一致。
            foreach (var (page, left, width, height) in new[]
            {
                (1240d, 480d, 744d, 640d), (2560d, 509d, 1536d, 900d), (760d, 0d, 760d, 640d)
            })
            {
                var stops = StoreBackdropBlend.ShadeDarkStops(page, left, width);
                Assert.True(stops.Length >= 8);
                for (var index = 1; index < stops.Length; index++)
                    Assert.True(stops[index].Position > stops[index - 1].Position, "深色遮罩色标没有按位置递增");
                for (var step = 0; step <= 100; step++)
                {
                    var x = left + step / 100d * width;
                    var mirror = left + width - step / 100d * width;
                    Assert.True(Math.Abs(StoreBackdropBlend.ShadeDark(x, 100, page, left, width, height)
                        - StoreBackdropBlend.ShadeDark(mirror, 100, page, left, width, height)) < 1e-9, "深色遮罩两侧不同浓");
                }
                foreach (var (position, alpha) in stops)
                    Assert.True(Math.Abs(StoreBackdropBlend.ShadeDark(position * page, height, page, left, width, height)
                        - alpha) < 1e-9, "深色画刷与视频取色没有共用同一曲线");
                Assert.Equal(0xA6 / 255d, StoreBackdropBlend.ShadeDark(left, height, page, left, width, height));
                Assert.Equal(0xA6 / 255d, StoreBackdropBlend.ShadeDark(left + width, height, page, left, width, height));
                Assert.Equal(0d, StoreBackdropBlend.ShadeDark(left + width / 2, height, page, left, width, height));
            }
            Assert.Equal(0, StoreBackdropBlend.ShadeDarkStops(0, 0, 744).Length);
            Assert.Equal(0, StoreBackdropBlend.ShadeDarkStops(double.NaN, 0, 744).Length);
            Assert.Equal(0, StoreBackdropBlend.ShadeDarkStops(1240, double.NaN, 744).Length);
            Assert.Equal(0, StoreBackdropBlend.ShadeDarkStops(1240, 480, 0).Length);
            Assert.Equal(0d, StoreBackdropBlend.ShadeDark(double.NaN, 0, 1240, 480, 744, 640));
            Assert.Equal(0d, StoreBackdropBlend.ShadeDark(0, 0, 1240, 480, 744, 0));
            for (var step = 0; step <= 100; step++)
                Assert.True(Math.Abs(StoreBackdropBlend.Shade(step, 100, 100, 640)
                    - StoreBackdropBlend.Shade(100 - step, 100, 100, 640)) < 1e-9);
            Assert.True(Math.Abs(StoreBackdropBlend.Shade(30, 640, 100, 640) - 0x24 / 255d) < 1e-9);
            Assert.Equal(0d, StoreBackdropBlend.Shade(50, 640, 100, 640));
            Assert.True(StoreBackdropBlend.Alpha(StoreBackdropBlend.PictureFade, 0.15, ambient: false) >= 0.95);
            Assert.True(StoreBackdropBlend.Alpha(StoreBackdropBlend.PictureFade - 0.05, 0.15, ambient: false) < 0.95);
        });
        Test("商店艺术图：顶部换成封面取色的纯色底，铺满左右上角", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "DetailPage.xaml"));
            var wash = page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "StoreArtWash");
            Assert.Equal("{x:Bind ViewModel.StoreArtWashHeight, Mode=OneWay}", (string?)wash.Attribute("Height"));
            Assert.Equal("Stretch", (string?)wash.Attribute("HorizontalAlignment"));
            Assert.Equal("Collapsed", (string?)wash.Attribute("Visibility"));
            var store = Source("Views/DetailPage.Store.cs");
            Assert.Contains("ViewModel.StoreMode && ViewModel.StoreArtSelected", store);
            Assert.Contains("StoreArtWash.Margin = bleedMargin;", store);
            Assert.Contains("StoreArtWash.Visibility = artShown ? Visibility.Visible : Visibility.Collapsed;", store);
            Assert.Contains("_storeArtWash.Resolve(ViewModel.StillColorPixels, ThemeHost.Current)", store);
            var style = Source("Views/StoreBackdropStyle.cs");
            Assert.Contains("internal sealed class Wash", style);
            Assert.Contains("ArtworkShade.Sample(pixels.Pixels, pixels.Width, pixels.Height, theme.Colors.Window)", style);
            Assert.Contains("new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) }", style);
            Assert.Contains("theme.Colors.Window.Mix(color, 0.35)", style);
            // 2026-11-17 用户令「过度要平滑啊，上面从浓到淡」：多档递减 alpha，不再是一段实色后突然收掉。
            Assert.Contains("Offset = 0.25, Color = ThemeHost.ToColor(color.WithAlpha(215))", style);
            Assert.Contains("Offset = 0.5, Color = ThemeHost.ToColor(color.WithAlpha(155))", style);
            Assert.Contains("Offset = 0.75, Color = ThemeHost.ToColor(color.WithAlpha(75))", style);
            var vm = Source("ViewModels/DetailViewModel.cs");
            Assert.Contains("private const int StillColorDecodeWidth = 64;", vm);
            Assert.Contains("private HeroPictureLoader.HeroPixels? _stillColorPixels;", vm);
            Assert.Contains("DecodeFirstPixelsAsync(owner, [EmbyImageStore.Primary, EmbyImageStore.Thumb], token)", vm);
            Assert.Contains("RememberStillColor(pixels)", vm);
            Assert.Contains("nameof(ViewModels.DetailViewModel.StillColorPixels)", Source("Views/DetailPage.Appearance.cs"));
        });
        Test("详情头部：片名单行不折、徽标不随商店档缩小、片名栏保底宽度压在剧照上", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "DetailPage.xaml"));
            XElement Named(string name) => page.Descendants()
                .Single(element => (string?)element.Attribute(X + "Name") == name);

            // 2026-11-16 用户令「片名不要自动换行」：一行到底，放不下时省略号收尾。
            var title = Named("TitleText");
            Assert.Equal("1", (string?)title.Attribute("MaxLines"));
            Assert.Equal("CharacterEllipsis", (string?)title.Attribute("TextTrimming"));
            // 2026-11-16 用户令「徽标不要自动缩小」：与其余页面同一个 280×56 上限，商店档不再单独压到 40。
            var plate = Named("TitlePlate");
            Assert.Equal("56", (string?)plate.Attribute("MaxHeight"));
            Assert.Equal("280", (string?)plate.Attribute("MaxWidth"));
            var store = Source("Views/DetailPage.Store.cs");
            Assert.False(store.Contains("TitlePlate.MaxHeight = store ? 40 : 56", StringComparison.Ordinal),
                "商店档仍把徽标单独压到 40");
            // 2026-11-16「位置不够时不要裁切，直接压在背景图上」：头图那一行按保底宽度的片名栏重算。
            Assert.Contains("HeroContent.Width = store ? ViewModel.StoreHeroWidth : double.NaN;", store);
            Assert.Contains("Math.Min(ViewModel.StoreHeroWidth, StoreBackdropStyle.OverviewWidth(Overview, StoreAmbient))", store);
            Assert.Contains("{x:Bind ViewModel.StoreTextWidth, Mode=OneWay}", (string?)Named("HeroStack").Attribute("MaxWidth"));
            // 2026-12-07 用户令「鼠标移到媒体详情页片名上时要支持查看片名全文」：提示框读 TitleTip，
            // 非链接页由视图模型交片名本身（行为见 DetailActionReadinessTests 的片名提示用例）。
            // 提示挂在片名外面那一层 TitleTipHost 上：电影、剧、季三页的片名按钮停用，停用的控件收不到指针。
            Assert.Equal("{x:Bind ViewModel.TitleTip, Mode=OneWay}",
                (string?)Named("TitleTipHost").Attribute("ToolTipService.ToolTip"));
            Assert.Equal("Transparent", (string?)Named("TitleTipHost").Attribute("Background"));
        });
        Test("商店详情：剧情、文件选项和操作键排在封面下方", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "DetailPage.xaml"));
            var details = page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "StoreHeroDetails");
            Assert.Equal("1", (string?)details.Attribute("Grid.Row"));
            Assert.Equal("2", (string?)details.Attribute("Grid.ColumnSpan"));
            // 正文与导演用内容高度；不得按封面剩余空间撑高。沉浸模式退役后商店模式是唯一版式，
            // 导演只在演职人员第一位出面，简介底部导演行恒收起，这里保留元素并核显隐判据。
            var overview = page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "OverviewPanel");
            Assert.True(overview.Descendants().Any(element => (string?)element.Attribute(X + "Name") == "OverviewBody"),
                "简介没有拆出可撑满的正文容器 OverviewBody");
            Assert.True(overview.Descendants().Any(element => (string?)element.Attribute(X + "Name") == "OverviewFooter"),
                "简介没有拆出底部导演行 OverviewFooter");
            var directors = overview.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "DetailDirectorsText");
            Assert.Equal("{x:Bind ViewModel.DirectorsVisibility, Mode=OneWay}", (string?)directors.Attribute("Visibility"));
            Assert.Contains("public Visibility DirectorsVisibility => Visibility.Collapsed;",
                Source("ViewModels/DetailViewModel.cs"));
            // 商店简介的左内边距是 0，而 EgBodyPanelStyle 带 16 的圆角；圆角留着会把第一个字的左上角剪掉
            // （2026-11-15 用户报「剧情说明第一个字的左上角少了一点」）。这块本来就不画底和框，圆角归零。
            Assert.Equal("{StaticResource EgBleedCornerRadius}", (string?)overview.Attribute("CornerRadius"));
            var store = Source("Views/DetailPage.Store.cs");
            Assert.Contains("StoreHeroDetails.Children.Insert(0, OverviewPanel);", store);
            Assert.Contains("StoreHeroDetails.Children.Add(FileOptions);", store);
            Assert.Contains("StoreHeroDetails.Children.Add(ColumnActions);", store);
            Assert.False(store.Contains("SyncStoreOverviewFill", StringComparison.Ordinal), "仍然按封面右栏撑高简介");
            Assert.False(store.Contains("UpdateStoreOverviewLines", StringComparison.Ordinal), "仍然按剩余高度更改摘要行数");
            var body = overview.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "OverviewBody");
            Assert.True(body.Descendants().Where(element => element.Name.LocalName == "RowDefinition")
                .All(element => (string?)element.Attribute("Height") == "Auto"), "剧情内部仍用固定剩余高度");
            var more = overview.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "DetailReadMoreButton");
            Assert.Equal("{x:Bind ViewModel.ToggleOverviewCommand}", (string?)more.Attribute("Command"));
            var text = overview.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "Overview");
            Assert.True(text.Descendants().Any(element => element.Name.LocalName == "ToolTip"), "原生全文提示没有恢复");
            Assert.Contains("public Visibility ReadMoreVisibility => Visibility.Collapsed;",
                Source("ViewModels/DetailViewModel.cs"));
            var score = page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "ScoreStack");
            var genre = page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "GenreLine");
            var facts = page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "HeroFacts");
            var order = page.Descendants().ToList();
            Assert.True(order.IndexOf(score) < order.IndexOf(genre) && order.IndexOf(genre) < order.IndexOf(facts),
                "头部顺序不是评分、类型、日期时长分级");
            var rows = score.Elements().Select(element => (string?)element.Attribute(X + "Name")).ToArray();
            Assert.True(rows.SequenceEqual(new[] { "CommunityScoreRow", "CriticScoreRow", "BangumiScoreRow" }));
            var bangumi = score.Elements().Last();
            Assert.Equal("{x:Bind ViewModel.BangumiRatingVisibility, Mode=OneWay}", (string?)bangumi.Attribute("Visibility"));
            Assert.Equal("ms-appx:///Assets/bangumi.png", (string?)bangumi.Elements().First().Attribute("Source"));
            Assert.False(page.Descendants().Any(element => (string?)element.Attribute(X + "Name") == "AniBtRatingText"));
        });

        Test("详情头部：去掉工作室且日期时长分级没有丢失，轮播事实保持原格式", () =>
        {
            var item = new Momoka.Emby.EmbyItem
            {
                Type = Momoka.Emby.EmbyItemType.Movie,
                ProductionYear = 2025,
                RunTimeTicks = TimeSpan.FromMinutes(155).Ticks,
                OfficialRating = "PG-13",
                Studios = [new() { Name = "Plan B Entertainment" }]
            };
            Assert.Equal("2025  ·  2 小时 35 分  ·  PG-13", Momoka.Emby.ItemDetail.Facts(item, includeStudio: false));
            Assert.Contains("Plan B Entertainment", Momoka.Emby.ItemDetail.Facts(item));
            var vm = Source("ViewModels/DetailViewModel.cs");
            Assert.Contains("Facts = ItemDetail.Facts(item, includeStudio: false);", vm);
            Assert.Contains("Facts = ItemDetail.Facts(series, includeStudio: false);", vm);
        });

        Test("订阅详情操作：搜索AniBT 使用一致的默认和简体中文文案", () =>
        {
            var shell = Path.Combine(FindRoot(), "src", "Momoka.Shell");
            var page = XDocument.Load(Path.Combine(shell, "Views", "MoviePilotSubscriptionPage.xaml"));
            var button = page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "SearchAniBt");
            const string uid = "MoviePilotSubscriptionPage_SearchAniBt";
            Assert.Equal(uid, (string?)button.Attribute(X + "Uid"));
            Assert.Equal("搜索AniBT", (string?)button.Attribute("Content"));
            Assert.Equal("OnSearchAniBt", (string?)button.Attribute("Click"));
            var resources = XDocument.Load(Path.Combine(shell, "Strings", "zh-Hans", "Resources.resw"));
            var label = resources.Descendants("data").Single(entry => (string?)entry.Attribute("name") == uid + ".Content");
            Assert.Equal("搜索AniBT", label.Element("value")?.Value);
        });
        Test("详情操作：从头开始只在更多菜单里，紧跟继续播放一行", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "DetailPage.xaml"));
            foreach (var gone in new[] { "ColumnRestartButton", "CompactRestartButton" })
                Assert.False(page.Descendants().Any(element =>
                        (string?)element.Attribute(X + "Name") == gone
                        || (string?)element.Attribute("AutomationProperties.AutomationId") == gone),
                    "详情操作里仍有 " + gone);
            Assert.False(page.Descendants().Any(element => (string?)element.Attribute("Command") == "{x:Bind ViewModel.RestartCommand}"),
                "从头开始仍是操作键上的一颗按钮");
            var code = Source("Views/DetailPage.xaml.cs");
            Assert.Contains("restart: ViewModel.RestartVisibility == Visibility.Visible", code);
            var commands = Source("Views/ItemCommands.cs");
            Assert.Contains("Text = \"从头开始\"", commands);
            Assert.Contains("var play = rows.FindIndex(row => row is MenuFlyoutItem { Tag: ItemCommand.Play });", commands);
            // 2026-11-19 起这一行和「预告片」共用同一个插入点：从头开始先占 play+1，预告片接在它后面。
            Assert.Contains("var insert = play < 0 ? 0 : play + 1;", commands);
            Assert.Contains("rows.Insert(insert++, entry);", commands);
            Assert.Contains("DetailRestartMenuItem", commands);
            Assert.False(Source("Strings/zh-Hans/Resources.resw").Contains("DetailPage_TextBlock1.Text", StringComparison.Ordinal),
                "旧按钮的本地化字串没有退役");
        });

        Test("商店视口右沿：空隙随窗口变宽而加大，画面本身仍按内容列、不放大", () =>
        {
            // 2026-11-17 用户令「加大背景图和右边窗口边缘之间的间距，跟随窗口不断变宽」：
            // 画面尺寸仍读内容列那两支，窗口真实宽只用来算右边缘那道缝与居中内容列的换算。
            var vm = Source("ViewModels/DetailViewModel.Store.cs");
            Assert.Contains("DetailHero.StoreBackdropWidth(PageWidth)", vm);
            Assert.Contains("DetailHero.StoreBackdropHeight(PageWidth, HeroHeight)", vm);
            Assert.Contains("DetailHero.StorePreviewRightMargin(StoreWindowWidth, PageWidth)", vm);
            // 2026-12-03 用户令「收窄窗口时，背景图下方的渐变太亮了」：环境底只铺到剧照盒下沿，
            // 不再按这一格内容撑高；画面下沿以下交给页面底色。
            Assert.Contains("public double StoreAmbientHeight => StoreBackdropHeight;", vm);
            // 进入页面那一刻 PageWidth 与内容列同宽；右边距必须跟着宽度变化重算，
            // 否则绑定停在初值 16，要拖动一次窗口才刷新（2026-11-17 用户报的 bug）。
            var detailVm = Source("ViewModels/DetailViewModel.cs");
            Assert.True(Regex.Matches(detailVm,
                    @"\[NotifyPropertyChangedFor\(nameof\(StorePreviewMargin\)\)\]").Count >= 2,
                "PageWidth 或 WindowWidth 变化没有通知商店右边距");

            var store = Source("Views/DetailPage.Store.cs");
            Assert.Contains("ViewModel.WindowWidth = Body.ActualWidth;", store);
            // 视频底下那块局部色跟着装饰带一起铺满窗口，视口右移后右边不留一截短底。
            Assert.Contains("StoreTrailerFoundation.Margin = bleedMargin;", store);

            var page = Source("Views/DetailPage.xaml.cs");
            Assert.Contains("ViewModel.WindowWidth = Body.ActualWidth;", page);

            var trailer = Source("Views/DetailPage.StoreTrailer.cs");
            Assert.Contains("TrailerPreview.BackgroundWidth(ViewModel.PageWidth)", trailer);
            Assert.Contains("TrailerPreview.BackgroundHeight(ViewModel.PageWidth)", trailer);
            Assert.Contains("DetailHero.StorePreviewEdgeGap(window)", trailer);
            // 2026-11-18 起控制排挂在画框里，紧挨右下角，不再贴着窗口右沿。
            Assert.Contains("DetailHero.StoreTrailerControlsInset", trailer);
        });

        Test("商店尾部：预告控制排进画框，卡片不再替它让位", () =>
        {
            // 2026-11-18 用户令「放预告片的时候下面会出现大片空位，请修复」：那排键从画面下沿外侧挪进画框，
            // 尾部只剩「画面 + 空隙 − 带高」，卡片的位置跟这支预告开没开播无关。
            var viewModel = Source("ViewModels/DetailViewModel.cs");
            Assert.Contains("DetailHero.StoreTailHeight(StoreBackdropHeight, HeroHeight, DetailHero.StorePreviewGap)", viewModel);
            Assert.DoesNotContain("StoreTrailerControlsShown", viewModel);
            var media = Source("ViewModels/MoviePilotMediaViewModel.cs");
            Assert.Contains("DetailHero.StoreTailHeight(StoreBackdropHeight, HeroBandHeight, DetailHero.StorePreviewGap)", media);
            Assert.DoesNotContain("TrailerControlsRoom", media);
            // 2026-11-18 用户令「移到右下」：两页都把控制排摆在画框右下角 —— 顶边 = 画面高 − 键高 − 内缩，
            // 右边距 = 视口右沿空隙 + 内缩（视口自己右对齐，不必算绝对左边）。键高量不到时用同一个兜底常量，
            // 量到后由 SizeChanged 重摆；顶边不能用 VerticalAlignment=Bottom（那一格比画面高）。
            foreach (var (page, margin) in new[]
            {
                ("Views/DetailPage.StoreTrailer.cs", "ViewModel.StorePreviewMargin.Right + DetailHero.StoreTrailerControlsInset"),
                ("Views/MoviePilotSubscriptionPage.Trailer.cs", "MediaViewModel.StorePreviewMargin.Right + DetailHero.StoreTrailerControlsInset")
            })
            {
                var trailer = Source(page);
                Assert.Contains("Math.Max(0, StoreTrailerHost.Height - controlsHeight - DetailHero.StoreTrailerControlsInset)", trailer);
                Assert.Contains(margin, trailer);
                Assert.Contains("DetailHero.StoreTrailerControlsRowHeight", trailer);
                Assert.Contains("StoreTrailerControls.SizeChanged +=", trailer);
                Assert.DoesNotContain("StoreTrailerHost.Height + 32", trailer);
                Assert.DoesNotContain("new Thickness(0, DetailHero.StoreTrailerControlsInset,", trailer);
            }
            foreach (var name in new[] { "Views/DetailPage.xaml", "Views/MoviePilotSubscriptionPage.xaml" })
            {
                var xaml = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", name));
                var controls = xaml.Descendants().Single(element =>
                    (string?)element.Attribute(X + "Name") == "StoreTrailerControls");
                Assert.Equal("Right", (string?)controls.Attribute("HorizontalAlignment"));
                Assert.Equal("Top", (string?)controls.Attribute("VerticalAlignment"));
            }
            var detail = Source("Views/DetailPage.StoreTrailer.cs");
            Assert.Contains("new(this, ViewModel, StoreTrailerHost, StoreTrailerContent,", detail);
            Assert.Contains("_request?.Services.GetService<YouTubeSession>()", detail);
            var trailerCode = Source("Views/StoreTrailerController.cs");
            Assert.Contains("x:Name=\"StoreTrailerClose\"", Source("Views/DetailPage.xaml"));
            Assert.Contains("Click=\"OnStoreTrailerClose\"", Source("Views/DetailPage.xaml"));
            Assert.Contains("viewModel.NotifyTrailerLoadFailed(CloseStoreTrailer);", trailerCode);
            Assert.Contains("viewModel.NotifyTrailerSignInRequired(", trailerCode);
            Assert.Contains("YouTubeLoginDialog.ShowAsync(page, session)", trailerCode);
            Assert.Contains("new StoreYouTubePreview(environment)", trailerCode);
        });
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new AssertionException("找不到本次编译所属的工作树");
    }

    private static string Source(string path)
    {
        if (path.StartsWith("ViewModels/", StringComparison.Ordinal))
            return TestHarness.ViewModelSource(FindRoot(), Path.GetFileName(path));
        return File.ReadAllText(Path.Combine(FindRoot(), "src", "Momoka.Shell", path.Replace('/', Path.DirectorySeparatorChar)));
    }
}
