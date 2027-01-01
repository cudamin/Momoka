using System.Globalization;
using System.Xml.Linq;
using Momoka.Infrastructure;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>真实 XAML 的局部材质接线；运行期颜色、模板和输入仍由 Shell 探针核对。</summary>
internal static class AcrylicControlsTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly string[] GlassKeys = ["EgActionGlassBrush", "EgActionGlassHoverBrush", "EgActionGlassPressedBrush"];
    private static readonly string[] States = ["", "PointerOver", "Pressed"];

    public static void Register()
    {
        Test("商店操作块：三颗图标与下方选择框同底同圆角，播放键在下方且同宽", () =>
        {
            var page = Read("Views/DetailPage.xaml");
            var row = Named(page, "StoreCoverActions");
            Assert.Equal("StoreActionStack", (string?)row.Parent!.Attribute(X + "Name"));
            Assert.Equal("132", (string?)row.Attribute("Width"));
            var block = Named(page, "StoreActionBlock");
            Assert.Equal("HeroStack", (string?)block.Parent!.Attribute(X + "Name"));
            Assert.Equal("Left", (string?)block.Attribute("HorizontalAlignment"));
            Assert.Equal("{x:Bind ViewModel.StoreCoverActionsVisibility, Mode=OneWay}", (string?)block.Attribute("Visibility"));
            var slot = Named(page, "StorePlaySlot");
            Assert.Equal("StoreActionStack", (string?)slot.Parent!.Attribute(X + "Name"));
            Assert.Equal("OnStorePlaySlotSizeChanged", (string?)slot.Attribute("SizeChanged"));
            var style = Resource(page.Root!.Element(Xaml + "Page.Resources")!, "EgStoreCoverActionButtonStyle");
            Assert.Equal("{StaticResource DefaultButtonStyle}", (string?)style.Attribute("BasedOn"));
            Assert.Equal("0", Setter(style, "BorderThickness"));
            foreach (var dimension in new[] { "Width", "Height", "MinWidth", "MinHeight" })
                Assert.Equal("{StaticResource EgActionHeight}", Setter(style, dimension));
            // 2026-11-16 用户令「用下方音频/字幕选择框一样的材质背景还有圆角」：圆角取闭合选择框
            // 那一档，底色仍是 ControlBackgroundBrushes 种进按钮局部资源的 ButtonBackground*。
            Assert.Equal("{StaticResource EgMediaActionCornerRadius}", Setter(style, "CornerRadius"));
            Assert.Null(Setter(style, "Background"));
            var playbackStyle = Resource(page.Root!.Element(Xaml + "Page.Resources")!, "EgPlayButtonStyle");
            Assert.Equal("{StaticResource DefaultButtonStyle}", (string?)playbackStyle.Attribute("BasedOn"));
            Assert.Equal(Setter(style, "CornerRadius"), Setter(playbackStyle, "CornerRadius"));
            foreach (var name in new[] { "ColumnPlayButton", "StickyPlayButton" })
            {
                var button = Named(page, name);
                Assert.Equal("{StaticResource EgPlayButtonStyle}", (string?)button.Attribute("Style"));
                Assert.Equal("{x:Bind ViewModel.PlayCommand}", (string?)button.Attribute("Command"));
            }
            var hover = Source("Views/DetailPage.CoverPlay.cs");
            Assert.DoesNotContain("StoreCoverActions", hover);
            var appearance = Source("Views/DetailPage.Appearance.cs");
            Assert.DoesNotContain("if (IsStoreCoverAction(brushes.Control)) continue;", appearance);
            Assert.Contains("IsStoreCoverAction(button)", appearance);
            var store = Source("Views/DetailPage.Store.cs");
            // 2026-11-17 用户令「这三个按钮的框改为鼠标移到按钮上的时候才显示」：进商店模式常态给透明面，
            // 悬停与按下仍由局部 ButtonBackground* 画刷出框；退出商店时照原样把材质底铺回去。
            Assert.Contains("button.Background = StoreActionRestFrame;", store);
            Assert.Contains("button.Background = (Microsoft.UI.Xaml.Media.Brush)button.Resources[\"ButtonBackground\"];", store);
            Assert.DoesNotContain("button.ClearValue(Control.BackgroundProperty);", store);
        });
        Test("详情材质探针：先验出厂主题色面，再显式构造旧薄白夹具", () =>
        {
            var probe = Source("ShellNavigationProbe.Materials.cs");
            Assert.Contains("factory-accent:", probe);
            Assert.Contains("fixture.Settings.Ui.ControlBackgroundOpacity = 15d / 255 * 100;", probe);
            Assert.Contains("fixture.Settings.Ui.ControlBackgroundColor = \"#FFFFFF\";", probe);
            Assert.Contains("ShellPrefs.ApplyAppearance(fixture.Settings.Ui);", probe);
            Assert.True(probe.IndexOf("factory-accent:", StringComparison.Ordinal)
                < probe.IndexOf("fixture.Settings.Ui.ControlBackgroundOpacity = 15d / 255 * 100;", StringComparison.Ordinal));
            // 2026-11-28 用户令「这些按钮改成其他材质」：详情页面与设置页都不再读亚克力开关。
            Assert.DoesNotContain("UseAcrylicControls", Source("Views/DetailPage.Appearance.cs"));
            Assert.DoesNotContain("UseAcrylicControls", Source("ViewModels/SettingsViewModel.DetailCustomization.cs"));
        });
        Test("卡片材质：共用深色染色和浓度，高对比度保留系统实色", () =>
        {
            foreach (var theme in new[] { "Dark", "Light" })
                foreach (var key in new[] { "CardBackgroundFillColorDefaultBrush", "CardBackgroundFillColorSecondaryBrush" })
                {
                    var brush = Resource(Theme(theme), key);
                    Assert.Equal("AcrylicBrush", brush.Name.LocalName);
                    Assert.Equal("{StaticResource EgSurfaceAltColor}", (string?)brush.Attribute("TintColor"));
                    Assert.Equal("{StaticResource EgSurfaceAltColor}", (string?)brush.Attribute("FallbackColor"));
                    Assert.Equal("0.65", (string?)brush.Attribute("TintOpacity"));
                    Assert.Equal("0.45", (string?)brush.Attribute("TintLuminosityOpacity"));
                    Assert.Equal("SolidColorBrush", Resource(Theme("HighContrast"), key).Name.LocalName);
                }
            Assert.Equal("{ThemeResource CardBackgroundFillColorDefaultBrush}",
                Setter(Resource(Read("Theme/Styles.xaml").Root!, "EgBodyPanelStyle"), "Background"));
            var sharedFnCard = Resource(Read("Theme/Styles.xaml").Root!, "FnNasCard");
            Assert.Equal("{ThemeResource CardBackgroundFillColorDefaultBrush}", Setter(sharedFnCard, "Background"));
            Assert.Equal("{ThemeResource EgCardStrokeBrush}", Setter(sharedFnCard, "BorderBrush"));
            Assert.Equal("{StaticResource EgCardBorderThickness}", Setter(sharedFnCard, "BorderThickness"));
            Assert.Equal("{StaticResource EgCardCornerRadius}", Setter(sharedFnCard, "CornerRadius"));
            foreach (var name in new[] { "FnNasPassword", "FnNasPreferences", "FnNasLibraries", "FnNasSettings", "FnNasTasks", "FnNasUsers" })
            {
                var page = Read("Views/" + name + "Page.xaml");
                Assert.False(page.Descendants(Xaml + "Style").Any(row => (string?)row.Attribute(X + "Key") == "FnNasCard"),
                    name + " 不应重复定义本地 FnNasCard 样式");
                Assert.True(page.Descendants(Xaml + "Border").Any(border =>
                    (string?)border.Attribute("Style") == "{StaticResource FnNasCard}"),
                    name + " 未使用共享 FnNasCard 样式");
            }
        });
        Test("详情音视频行：文字与选择框统一正文字号", () =>
        {
            var page = Read("Views/DetailPage.xaml");
            var audioLabel = Read("Strings/zh-Hans/Resources.resw").Descendants("data")
                .Single(row => (string?)row.Attribute("name") == "DetailPage_TextBlock3.Text");
            Assert.Equal("音频：", audioLabel.Element("value")?.Value);
            foreach (var name in new[] { "ColumnSourcePicker", "ColumnAudioPicker", "ColumnSubtitlePicker", "SourcePicker", "AudioPicker", "SubtitlePicker" })
                Assert.Equal("{StaticResource EgBodyFontSize}", (string?)Named(page, name).Attribute("FontSize"));
            Assert.Equal("{StaticResource EgOnScrimBodyStyle}", (string?)Named(page, "DetailVideoText").Attribute("Style"));
        });
        // 用户 2026-11-08：「调整媒体页面这三个选项的间距、让它们不管有没有选择框间距都一致」。
        // 文件选项 28 高、6 间距起步；2026-11-15 用户令「加高选择框的高度」后行高到 36，间距仍是 6；
        // 2026-11-16 用户令「这个选择框弄扁一点」，行高收到 32，间距与四行一致的口径不变。
        // 文字与选择框仍须使用同一套行高，字在格里居中，行间就只剩外面那个 StackPanel 的 Spacing。
        // 真实像素与空隙由探针「文件选项三行的竖距」量。
        Test("详情文件选项：三行同一个行高，有没有选择框都不改竖距", () =>
        {
            var page = Read("Views/DetailPage.xaml");
            const string RowHeight = "{StaticResource EgPickerRowHeight}";
            // 商店模式那两列并排壳（StoreTrackRow）只是运行期接住音频和字幕两行，不带行高，不算进这四行。
            var rows = Named(page, "ColumnPickers").Elements(Xaml + "Grid")
                .Where(row => (string?)row.Attribute(X + "Name") != "StoreTrackRow").ToList();
            Assert.Equal(4, rows.Count, "片名栏那一份文件选项不是四行（视频、媒体源、音频、字幕）");
            foreach (var row in rows)
                Assert.Equal(RowHeight, (string?)row.Attribute("MinHeight"));
            // 纯文字那一行：字在格子里居中，行高才撑得住。
            var video = rows[0].Elements(Xaml + "TextBlock").Single();
            Assert.Equal("Center", (string?)video.Attribute("VerticalAlignment"));
            Assert.Equal("{StaticResource EgOnScrimBodyStyle}", (string?)video.Attribute("Style"));
            // 电影、剧、季页上「视频：…」是片名栏里独立的那一份（集页宽版式才走上面那条），同一个行高。
            Assert.Equal(RowHeight, (string?)Named(page, "DetailVideoText").Parent!.Attribute("MinHeight"));
            Assert.Equal("Center", (string?)Named(page, "DetailVideoText").Attribute("VerticalAlignment"));
            Assert.Equal("32", Resource(Read("Theme/Styles.xaml").Root!, "EgPickerRowHeight").Value);
            var resources = page.Root!.Element(Xaml + "Page.Resources")!;
            Assert.Equal("32", Resource(resources, "ComboBoxMinHeight").Value);
            var style = resources.Elements(Xaml + "Style").Single(row => (string?)row.Attribute("TargetType") == "local:EgPicker");
            Assert.Equal(RowHeight, Setter(style, "MinHeight"));
            Assert.Equal("10,3,0,3", Setter(style, "Padding"));
            var group = Named(page, "FileOptions");
            Assert.Equal("6", (string?)group.Attribute("Spacing"));
            Assert.Equal("6", (string?)Named(page, "ColumnPickers").Attribute("Spacing"));
            Assert.True(ReferenceEquals(group, Named(page, "DetailVideoText").Parent!.Parent));
            Assert.True(ReferenceEquals(group, Named(page, "ColumnPickers").Parent));
            Assert.Equal("{x:Bind local:DetailPage.FileOptionsVisibility(ViewModel.VideoLineVisibility, ViewModel.ColumnPickersVisibility), Mode=OneWay}",
                (string?)group.Attribute("Visibility"));
            Assert.Equal("10", (string?)Named(page, "HeroStack").Attribute("Spacing"));
        });
        Test("详情头图：分类和固定说明统一视频白色，主题链接与星标不变", () =>
        {
            var page = Read("Views/DetailPage.xaml");
            foreach (var name in new[] { "HeroFacts", "Overview" })
                Assert.Equal("{StaticResource EgOnScrimBrush}", (string?)Named(page, name).Attribute("Foreground"));
            foreach (var name in new[] { "ScoreText", "CriticScoreText" })
                Assert.Equal("{StaticResource EgOnScrimDataStrongStyle}", (string?)Named(page, name).Attribute("Style"));
            Assert.Contains("public Brush SublineBrush => Painted(\"EgOnScrimBrush\")", Source("ViewModels/DetailViewModel.cs"));
            var readMore = Named(page, "DetailReadMoreButton");
            Assert.Null(readMore.Attribute("Foreground"));
            Assert.Equal("{ThemeResource EgAccentBrush}", (string?)Named(page, "CommunityScoreRow")
                .Elements(Xaml + "FontIcon").Single().Attribute("Foreground"));
        });
        Test("详情卡片带：正文四条卡片带保持纸面主题墨色", () =>
        {
            var palette = Read("Theme/Palette.xaml").Root!;
            Assert.Equal("{local:PaletteRole Theme=Dark, Role=EgMediaCaptionSecondaryBrush}",
                (string?)Resource(palette, "EgOnScrimDimBrush").Attribute("Color"));
            Assert.Equal("#FF9FA4A8", Resource(Theme("Dark"), "EgTextDimColor").Value);
            var styles = Read("Theme/Styles.xaml").Root!;
            Assert.Equal("{StaticResource EgOnScrimDimBrush}", Setter(Resource(styles, "EgOnScrimDataStyle"), "Foreground"));
            Assert.Equal("{ThemeResource EgTextDimBrush}", Setter(Resource(styles, "EgDataStyle"), "Foreground"));
            // 卡片自己那一支：OnScrim 换的是样式，不是把画刷抄一份（抄了就不跟主题走）。
            Assert.Contains("card.ApplyCaptionStyles();", Source("Views/PosterCard.xaml.cs"));
            Assert.Contains("EgOnScrimDataStyle", Source("Views/PosterCard.Caption.cs"));
            // 详情页：2026-12-21 沉浸模式退役，正文四条卡片带恒按纸面主题墨色渲染。
            var surfaces = Source("Views/DetailPage.Surfaces.cs");
            var page = Read("Views/DetailPage.xaml");
            foreach (var strip in new[] { "EpisodeStrip", "SeasonRow", "CastRow", "SimilarRow" })
            {
                Assert.Contains(strip, surfaces);
                Assert.Null(Named(page, strip).Attribute("OnScrim"));
            }
            Assert.Contains("new PropertyMetadata(false, OnScrimSwitched)", Source("Views/ShelfStrip.xaml.cs"));
            Assert.DoesNotContain(".OnScrim =", surfaces);
            Assert.DoesNotContain("ViewModel.Showcase", surfaces);
        });
        Test("详情卡片：其他信息共用卡面与主题文字，高对比度由系统接管", () =>
        {
            var code = Source("Views/DetailPage.Appearance.cs");
            var surfaces = Source("Views/DetailPage.Surfaces.cs");
            // 2026-12-21 沉浸模式退役：其他信息卡固定走商店卡片层，正文面板也共用同一支商店卡面来源。
            Assert.Equal("{x:Bind StoreCardMaterialSource.Background, Mode=OneWay}",
                (string?)Named(Read("Views/DetailPage.xaml"), "InfoPanel").Attribute("Background"));
            Assert.DoesNotContain("InfoPanel.Background =", code);
            Assert.DoesNotContain("_infoCardFill", surfaces);
            Assert.DoesNotContain("_panelFill", surfaces);
            // 卡面垫在底下，字照旧是压图那套浅墨；行是回收着建的，ElementPrepared 也要接住。
            Assert.Equal(2, surfaces.Split("PaintInfoInk();").Length);
            Assert.Equal(2, surfaces.Split("PaintReadingColors();").Length);
            Assert.Contains("forced ?? ResourceColor(\"EgTextFaintBrush\")", code);
            Assert.Contains("forced ?? ResourceColor(\"EgTextDimBrush\")", code);
            Assert.Contains("if (forced is not null) MediaInfoTitle.Foreground = _infoValueInk;", code);
            Assert.Contains("InfoTable.ElementPrepared += (_, args) => PaintInfoRowInk(args.Element);", code);
            Assert.Contains("EgOnScrimDimBrush", code);
            Assert.Contains("EgOnScrimBrush", code);
        });
        Test("详情更多打开前按实际主题严格核对可见文字，首帧和每套配色使用同一判据", () =>
        {
            var details = Source("ShellNavigationProbe.DetailCustomization.cs");
            var pages = details.Split("private async Task DetailCustomizationPagesAsync(")[1].Split("private static void RequireDetailPanelMaterials(")[0];
            Assert.Equal(4, pages.Split("CustomizationForeground(node)").Length);
            Assert.Contains("LightReading(ThemeHost.Current, NativePanelContrast, node.Name)", pages);
            Assert.Contains("ThemeHost.ToColor(light) : DefaultDetailForeground()", pages);
            var beforeMenu = pages.Split("foreach (var theme in UiThemes.All)")[1].Split("await CheckDetailMenuAcrylicAsync(")[0];
            Assert.Contains("Require(fields.Any(PanelVisible)", beforeMenu);
            Assert.Contains("ink.Color == expectedInk", beforeMenu);
        });
        Test("详情菜单：透明表面使用轻透系统亚克力", () =>
        {
            var style = Resource(Read("Theme/Styles.xaml").Root!, "EgDetailMenuPresenterStyle");
            Assert.Equal("{StaticResource DefaultMenuFlyoutPresenterStyle}", (string?)style.Attribute("BasedOn"));
            Assert.Equal("{ThemeResource DesktopAcrylicTransparentBrush}",
                (string?)style.Elements().Single(row => (string?)row.Attribute("Property") == "Background").Attribute("Value"));
            Assert.False(style.Elements().Any(row => (string?)row.Attribute("Property") == "Template"));
            Assert.True(style.Descendants().Any(row => row.Name.LocalName == "DetailMenuBackdrop"));
        });
        Test("详情自定义要在原配色循环中从电影打开更多，宽窄两档分别核对布局与实际旧框", () =>
        {
            var source = Source("ShellNavigationProbe.DetailCustomization.cs");
            var pages = source.Split("private async Task DetailCustomizationPagesAsync(")[1].Split("private static void RequireCustomizationLayout(");
            var theme = pages[0].Split("foreach (var theme in UiThemes.All)");
            Assert.DoesNotContain("!page.ViewModel.HeroCardShown", pages[0]);
            Assert.DoesNotContain("Require(page.ViewModel.IsCompact &&", pages[0]);
            Assert.Contains("RequireCustomizationLayout(page, item)", theme[0]);
            var widths = theme[1].Split("await ResizeResponsiveAsync(page, 760, 820)");
            Assert.Contains("RequireCustomizationLayout(page, item)", widths[0]);
            Assert.Contains("if (item.Type == EmbyItemType.Movie)", widths[0]);
            Assert.Contains("await CheckDetailMenuAcrylicAsync(page, fixture, theme.Id)", widths[0]);
            Assert.Contains("RequireCustomizationLayout(page, item)", widths[1]);
            Assert.Contains("RequireCustomizationLayout(seasonPage, seasons[0])", widths[1]);
            var contract = pages[1].Split("private static void RequireDetailPanelMaterials(")[0];
            foreach (var key in new[] { "MatchesStoreLayout(expected.Type, page.ActualWidth, view.IsCompact, view.HeroCardShown)",
                "RequireSharedDetailContentLayer(page)", "RequireDetailBackdropFade(page)", "ColumnMoreButton", "StoreCoverActions", "PanelVisible(more)" })
                Assert.Contains(key, contract);
        });
        Test("详情更多：三主题独立实拍同一张菜单和展开的整理子菜单，透明与回退分别验色", () =>
        {
            var posters = Source("ShellNavigationProbe.PosterDialogs.cs");
            var flow = posters[posters.IndexOf("private Task PosterMenuThemesAsync() => InPosterThemesAsync", StringComparison.Ordinal)..];
            Assert.Contains("await NavigateDetailAsync(frame, fixture.Services, item)", flow);
            Assert.Contains("await CheckDetailMenuAcrylicAsync(page, fixture, tag, poster: true)", flow);
            var details = Source("ShellNavigationProbe.DetailCustomization.cs");
            var menu = details[details.IndexOf("private async Task CheckDetailMenuAcrylicAsync(", StringComparison.Ordinal)..];
            Assert.Contains("Invoke(anchor)", menu);
            Assert.Contains("ItemCommand.MoviePilotReorganizeMenu", menu);
            Assert.Contains("poster-{theme}-detail-menu.png", menu);
            Assert.Contains("poster-{theme}-detail-submenu.png", menu);
            Assert.Contains("RequirePosterMenu(", menu);
            Assert.Contains("ReferenceEquals(active, Get<MenuFlyout?>(page, \"_moreMenu\"))", menu);
            Assert.Contains("material.NeedsSolidSurface", menu);
            Assert.Contains("UIColorType.Background", menu);
            Assert.Contains("SurfaceAlt.WithAlpha(0xFF)", menu);
            Assert.Contains("material.UsesCardColor", menu);
            Assert.Contains("brush.Color == solidColor", menu);
            Assert.Contains("brush.Color.A == 0", menu);
            Assert.Contains("Require(!CorrectSurface(", menu);
            var checks = menu.Split("CheckOpen();");
            Assert.Equal(3, checks.Length);
            Assert.Contains("await SaveProbeScreenAsync(", checks[1]);
        });
        Test("订阅菜单：列表卡片、维护、详情更多、搜索与预告片统一沿用详情更多菜单表面", () =>
        {
            var brand = Source("Views/MoviePilotMenuBrand.cs");
            Assert.Contains("MenuFlyoutPresenterStyle = (Style)Application.Current.Resources[\"EgDetailMenuPresenterStyle\"]", brand);
            var views = Path.Combine(ShellDirectory(), "Views");
            foreach (var file in Directory.GetFiles(views, "*Subscription*.cs"))
            {
                var name = Path.GetFileName(file);
                Assert.False(System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(file), @"\bnew\s+MenuFlyout\s*[\(\{]"),
                    $"{name} 订阅菜单必须经 MoviePilotMenuBrand.CreateDetailMenu 创建以沿用详情「更多」菜单表面");
            }
            foreach (var file in Directory.GetFiles(views, "*Subscription*.xaml"))
            {
                var name = Path.GetFileName(file);
                foreach (var menu in XDocument.Load(file).Descendants(Xaml + "MenuFlyout"))
                    Assert.Equal("{StaticResource EgDetailMenuPresenterStyle}", (string?)menu.Attribute("MenuFlyoutPresenterStyle"),
                        $"{name} 的订阅菜单须设 MenuFlyoutPresenterStyle 为 EgDetailMenuPresenterStyle");
            }
        });
        Test("主页更多菜单：沿用详情更多菜单的轻透系统亚克力表面", () =>
        {
            var home = Source("Views/HomePage.xaml.cs");
            const string Presenter = "presenterStyle: (Style)Application.Current.Resources[\"EgDetailMenuPresenterStyle\"]";
            Assert.Equal(3, home.Split(Presenter).Length - 1);
            Assert.Contains("ItemCommands.Show(_session, _actions, target, card, position: null, changed: CaptureCardReload(), watched: ViewModel.MarkedWatched,", home);
            Assert.Contains("presenterStyle: (Style)Application.Current.Resources[\"EgDetailMenuPresenterStyle\"], resumeRemoved: CaptureResumeRemoval(), playFromHere: c => ItemCommands.PlayFromHere(ViewModel, c));", home);
            Assert.Equal(3, home.Split("playFromHere: c => ItemCommands.PlayFromHere(ViewModel, c)").Length - 1);
            Assert.Contains("OnCardContextRequested", home);
            Assert.Contains("OnCardActionRequested", home);
        });
        Test("媒体库封面：右键和更多按钮都沿用详情菜单的系统亚克力，多选后的批量菜单保留实底", () =>
        {
            var library = Source("Views/LibraryPage.xaml.cs");
            foreach (var handler in new[] { "OnCardContextRequested", "OnCardActionRequested" })
            {
                var body = library.Split("private void " + handler + "(")[1].Split("\n    }")[0];
                Assert.Contains("ItemCommands.Handle(", body);
                Assert.Contains("presenterStyle: (Style)Application.Current.Resources[\"EgDetailMenuPresenterStyle\"]", body);
            }
            var batch = Named(Read("Views/LibraryPage.xaml"), "LibraryBatchMenu");
            Assert.Equal("{StaticResource EgPanelMenuPresenterStyle}", (string?)batch.Attribute("MenuFlyoutPresenterStyle"));
        });
        Test("媒体库菜单取证：正常激活后检查前台和材质输入状态，失焦不能记作激活截图", () =>
        {
            var source = Source("ShellNavigationProbe.EmbyCardMenu.cs");
            var capture = source.Split("async Task CheckLibraryMenuThemesAsync(PosterCard card)")[1]
                .Split("MenuFlyoutItem[] MenuItems()")[0];
            Check(capture);
            foreach (var required in new[] { "await UntilAsync(HasForeground", "_window!.FocusChanged += WatchForeground",
                "_window!.FocusChanged -= WatchForeground", "lostForeground", "active=True", "RequireForeground();" })
                Assert.Throws<AssertionException>(() => Check(capture.Replace(required, "removed", StringComparison.Ordinal)));

            static void Check(string text)
            {
                foreach (var required in new[] { "await UntilAsync(HasForeground", "_window!.FocusChanged += WatchForeground",
                    "_window!.FocusChanged -= WatchForeground", "lostForeground", "active=True", "RequireForeground();" })
                    Assert.Contains(required, text);
                Assert.True(text.Split("RequireForeground();").Length >= 3);
                Assert.DoesNotContain("TopMost = true", text);
            }
        });
        Test("播放菜单：右键/音轨/字幕/剧集/版本与弹幕设置沿用详情更多菜单表面", () =>
        {
            var page = Read("Views/PlayerPage.xaml");
            var resources = page.Root!.Element(Xaml + "UserControl.Resources")!;
            var menu = Resource(resources, "PlayerMenuPresenterStyle");
            Assert.Equal("{StaticResource EgDetailMenuPresenterStyle}", (string?)menu.Attribute("BasedOn"));
            Assert.False(menu.Elements(Xaml + "Setter").Any());
            var danmaku = Resource(resources, "PlayerDanmakuPresenterStyle");
            Assert.Equal("{StaticResource DefaultFlyoutPresenterStyle}", (string?)danmaku.Attribute("BasedOn"));
            Assert.Equal("{ThemeResource DesktopAcrylicTransparentBrush}", Setter(danmaku, "Background"));
            Assert.Equal("True", Setter(danmaku, "local:DetailMenuSurface.Enabled"));
            Assert.Equal("{StaticResource PlayerMenuBackdrop}", Setter(danmaku, "local:DetailMenuSurface.Backdrop"));
            Assert.Equal("{ThemeResource EgBorderBrush}", Setter(danmaku, "BorderBrush"));
            Assert.Equal("{StaticResource OverlayCornerRadius}", Setter(danmaku, "CornerRadius"));
            var backdrop = Resource(resources, "PlayerMenuBackdrop");
            Assert.Equal("DetailMenuBackdrop", backdrop.Name.LocalName);
            Assert.Equal("8", Resource(Read("Theme/Styles.xaml").Root!, "OverlayCornerRadius").Value);
            Assert.Contains("SystemBackdrop = (SystemBackdrop)Resources[\"PlayerMenuBackdrop\"]",
                Source("Views/PlayerPage.Danmaku.cs"));
            Assert.False(ReferenceEquals(menu, danmaku));
        });
        Test("详情实际剧照：右上裁切，窄窗亚克力与画面同高同宽，遮罩覆盖两者且不接输入", () =>
        {
            var page = Read("Views/DetailPage.xaml");
            var backdrop = Named(page, "StoreBackdrop");
            var content = Named(page, "StoreBackdropContent");
            var picture = Named(page, "StoreBackdropPicture");
            var brush = Named(page, "StoreBackdropImageBrush");
            var material = Named(page, "StoreBackdropAcrylic");
            var mask = Named(page, "StoreBackdropMask");
            Assert.Equal("False", (string?)backdrop.Attribute("IsHitTestVisible"));
            Assert.Equal("False", (string?)material.Attribute("IsHitTestVisible"));
            Assert.Equal(backdrop, content.Parent);
            Assert.Equal(backdrop, mask.Parent);
            Assert.Equal(content, picture.Parent);
            Assert.Equal(content, material.Parent);
            Assert.True(content.Elements().ToList().IndexOf(material) > content.Elements().ToList().IndexOf(picture));
            Assert.True(backdrop.Elements().ToList().IndexOf(mask) > backdrop.Elements().ToList().IndexOf(content));
            Assert.Equal(picture, brush.Parent!.Parent);
            Assert.Equal("{x:Bind ViewModel.HeroImage, Mode=OneWay}", (string?)brush.Attribute("ImageSource"));
            Assert.Equal("UniformToFill", (string?)brush.Attribute("Stretch"));
            Assert.Equal("Right", (string?)brush.Attribute("AlignmentX"));
            Assert.Equal("Top", (string?)brush.Attribute("AlignmentY"));
            foreach (var dimension in new[] { "Width", "Height" })
            {
                Assert.Equal($"{{x:Bind ViewModel.StoreBackdrop{dimension}, Mode=OneWay}}", (string?)backdrop.Attribute(dimension));
                Assert.Equal((string?)backdrop.Attribute(dimension), (string?)material.Attribute(dimension));
            }
        });
        Test("详情背景：整页遮罩与标题栏渐变已退役，窄窗亚克力只作用于剧照，保留高对比度回退", () =>
        {
            var page = Read("Views/DetailPage.xaml");
            foreach (var name in new[] { "Backdrop", "BackdropPicture", "BackdropFade", "BackdropShade", "BackdropEdgeFade", "TitleWash" })
                Assert.False(page.Descendants().Any(element => (string?)element.Attribute(X + "Name") == name), name);
            var scrim = Named(page, "HeroScrim");
            Assert.Equal("0", (string?)scrim.Attribute("Opacity"));
            Assert.Equal("Transparent", (string?)scrim.Attribute("Background"));
            Assert.False(scrim.Elements().Any());
            var code = Source("Views/DetailPage.Store.cs");
            Assert.Contains("StoreBackdrop.Visibility = _actionAccessibility.HighContrast", code);
            Assert.Contains("ViewModel.PageWidth is > 0 and < DetailHero.StoreWideFloor", code);
            Assert.Contains("ViewModel.HeroImage is not null && !_actionAccessibility.HighContrast", code);
            Assert.Contains("StoreBackdropStyle.ApplyAcrylic(StoreBackdropAcrylicFill, StoreBackdropAcrylicBottom,", code);
        });
        Test("详情接缝：图片底部渐变不移动纸面和正文布局", () =>
        {
            var page = Read("Views/DetailPage.xaml");
            var body = Named(page, "BodySheet");
            var paper = Named(page, "BodyPaper");
            Assert.Equal(body.Parent, paper.Parent);
            Assert.Null(body.Attribute("Background"));
            Assert.Null(paper.Attribute("Margin"));
            Assert.Null(body.Attribute("MinHeight"));
            Assert.Equal("{x:Bind ViewModel.BodyMinHeight, Mode=OneWay}", (string?)Named(page, "BodyRegion").Attribute("MinHeight"));
            var tail = Named(page, "HeroTail");
            Assert.Null(tail.Attribute("SizeChanged"));
            Assert.Equal("{x:Bind ViewModel.TailMinHeight, Mode=OneWay}", (string?)tail.Attribute("MinHeight"));
            Assert.False(page.Descendants().Any(element =>
                (string?)element.Attribute(X + "Name") is "BodyEdgeFade" or "BackdropSeam"));
            var code = Source("Views/DetailPage.xaml.cs");
            Assert.False(code.Contains("PrepareBackdropEdgeFade", StringComparison.Ordinal));
            Assert.False(code.Contains("UpdateBackdropEdgeFade", StringComparison.Ordinal));
        });
        Test("详情操作：按钮与闭合选择框共用平台薄白，展开保持亚克力", () =>
        {
            var code = Source("Views/DetailPage.Appearance.cs");
            Assert.Contains("ForDetail(control, lightSurface: true)", code);
            Assert.Contains("ForDetail(picker, lightSurface: true)", code);
            foreach (var (key, color) in new[] { ("EgDetailActionBrush", "#0FFFFFFF"),
                ("EgDetailActionHoverBrush", "#15FFFFFF"), ("EgDetailActionPressedBrush", "#08FFFFFF"),
                ("EgDetailActionTextBrush", "#FFFFFFFF") })
                Assert.Equal(color, (string?)Resource(Read("Theme/Palette.xaml").Root!, key).Attribute("Color"));
            Assert.False(Source("Views/DetailPage.Appearance.cs").Contains("TextInk.Attach", StringComparison.Ordinal));
            Assert.False(code.Contains("picker.Resources[\"ComboBoxDropDownBackground\"]", StringComparison.Ordinal));
            Assert.False(code.Contains("picker.Resources[\"ComboBoxItemBackground\"", StringComparison.Ordinal));
        });
        Test("详情正文：卡片左右留白等宽，背景纸面仍铺满", () =>
        {
            var page = Read("Views/DetailPage.xaml");
            // 2026-11-08 用户令「右边空位的太多了，左边加宽一点点，然后两边对齐」：这一层从前挂的是
            // EgScrollBarLane（0,0,20,0）—— 只让右边 20，屏上就是左边贴边、右边空一条，卡片偏左。
            // 现在把那条车道对半分，左右各 10；两个数必须相等，否则整页又歪回去。
            var lane = (string?)Named(page, "BodySheet").Attribute("Margin");
            Assert.Equal("10,0,10,0", lane);
            var sides = lane!.Split(',');
            Assert.Equal(sides[0], sides[2]);
            Assert.Null(Named(page, "BodyPaper").Attribute("Margin"));
            Assert.Null(Named(page, "Body").Attribute("Padding"));
            var styles = Read("Theme/Styles.xaml");
            // 车道本身还是 20（12 的滚动条 + 2 + 6 的空隙），只是详情页不再把它整条压到右边。
            Assert.Equal("0,0,20,0", Resource(styles.Root!, "EgScrollBarLane").Value);
            var code = Source("Views/DetailPage.xaml.cs");
            var seal = code[code.IndexOf("internal (bool Ok, string Detail) BodySeal()", StringComparison.Ordinal)..];
            var paperBounds = seal.IndexOf("BodyPaper.TransformToVisual(root)", StringComparison.Ordinal);
            Assert.True(paperBounds >= 0 && paperBounds < seal.IndexOf("var tail = HeroTail", StringComparison.Ordinal));
        });
        Test("主页轮播：底边没有渐变层，保留标题和侧边阅读遮罩", () =>
        {
            var banner = Read("Views/HomeBanner.xaml");
            var shades = Named(banner, "Band").Elements(Xaml + "Border").ToList();
            Assert.False(shades.Any(row => (string?)row.Attribute("VerticalAlignment") == "Bottom"));
            Assert.Equal(3, shades.Count);
        });
        Test("主页轮播：整块点击进入详情，不再有单独的详情按钮", () =>
        {
            // 2026-11-17 用户令「去掉轮播图上的详情按钮，改为点击轮播图直接进入详情页面」。
            var banner = Read("Views/HomeBanner.xaml");
            Assert.False(banner.Descendants().Any(element => (string?)element.Attribute(X + "Name") == "OpenButton"),
                "详情按钮没有从轮播标记里退役");
            Assert.Equal("OnBannerTapped", (string?)Named(banner, "Band").Attribute("Tapped"));

            var code = Source("Views/HomeBanner.xaml.cs");
            Assert.Contains("private void OnBannerTapped(object sender, TappedRoutedEventArgs e)", code);
            Assert.Contains("if (InsideButton(e.OriginalSource)) return;", code);
            Assert.Contains("internal void OpenCurrent()", code);
            Assert.Contains("case VirtualKey.Enter:", code);
        });
        foreach (var theme in new[] { "Dark", "Light" })
            Test($"按钮亚克力：{theme} 首帧三态有主题 tint 和不透明回退", () =>
            {
                var dictionary = Theme(theme);
                foreach (var (key, role) in GlassKeys.Zip(new[] { "EgSurfaceElevatedColor", "EgSurfaceHoverColor", "EgSurfaceAltColor" }))
                {
                    var brush = Resource(dictionary, key);
                    Assert.Equal("AcrylicBrush", brush.Name.LocalName, theme + "/" + key);
                    Assert.Equal("{StaticResource " + role + "}", (string?)brush.Attribute("TintColor"));
                    Assert.Equal((string?)brush.Attribute("TintColor"), (string?)brush.Attribute("FallbackColor"));
                    Assert.True(Resource(dictionary, role).Value.Trim().StartsWith("#FF", StringComparison.Ordinal),
                        theme + "/" + key + " 回退色仍半透明");
                    foreach (var opacity in new[] { "TintOpacity", "TintLuminosityOpacity" })
                    {
                        var value = double.Parse((string?)brush.Attribute(opacity) ?? "1", CultureInfo.InvariantCulture);
                        Assert.True(value is > 0 and < 1, theme + "/" + key + "/" + opacity + " 不透背后的内容");
                    }
                    Assert.Null(brush.Attribute("Opacity"), "整体透明度会让实色回退也半透明");
                }
            });

        Test("按钮亚克力：高对比度三态只用系统窗口实色", () =>
        {
            foreach (var key in GlassKeys)
            {
                var brush = Resource(Theme("HighContrast"), key);
                Assert.Equal("SolidColorBrush", brush.Name.LocalName);
                Assert.Equal("{ThemeResource SystemColorWindowColor}", (string?)brush.Attribute("Color"));
                Assert.Null(brush.Attribute("Opacity"));
            }
        });

        Test("按钮亚克力：局部平台模板背景按 Dark、Light 和高对比度分别解析", () =>
        {
            var document = Read("Theme/ActionButtons.xaml");
            foreach (var theme in new[] { "Dark", "Light", "HighContrast" })
            {
                var dictionary = document.Descendants(Xaml + "ResourceDictionary")
                    .Single(element => (string?)element.Attribute(X + "Key") == theme);
                foreach (var type in new[] { "Button", "ToggleButton", "ToggleButtonBackgroundChecked" })
                    for (var index = 0; index < States.Length; index++)
                    {
                        var key = type == "ToggleButtonBackgroundChecked" ? type + States[index] : type + "Background" + States[index];
                        var resource = Resource(dictionary, key);
                        if (theme == "HighContrast")
                        {
                            Assert.Equal("SolidColorBrush", resource.Name.LocalName);
                            Assert.Equal("{ThemeResource SystemColorWindowColor}", (string?)resource.Attribute("Color"));
                            Assert.Null(resource.Attribute("Opacity"));
                        }
                        else
                            Assert.Equal(GlassKeys[index], (string?)resource.Attribute("ResourceKey"));
                    }
            }
        });

        Test("详情操作：正文和悬浮栏同用播放名称、续播图标、命令与可见性", () =>
        {
            var page = Read("Views/DetailPage.xaml");
            foreach (var prefix in new[] { "Column", "Sticky" })
            {
                var button = Named(page, prefix + "PlayButton");
                Assert.Equal("{x:Bind ViewModel.PlayText, Mode=OneWay}", (string?)button.Attribute("AutomationProperties.Name"));
                Assert.Equal("{x:Bind ViewModel.PlayText, Mode=OneWay}", (string?)button.Attribute("ToolTipService.ToolTip"));
                Assert.Equal("{x:Bind ViewModel.PlayCommand}", (string?)button.Attribute("Command"));
                Assert.Equal("{x:Bind ViewModel.PlayVisibility, Mode=OneWay}", (string?)button.Attribute("Visibility"));
                Assert.Equal("{x:Bind ViewModel.ResumePlay, Mode=OneWay}", (string?)Named(page, prefix + "ResumeGlyph").Attribute("Visibility"));
                Assert.Equal("{x:Bind ViewModel.NotResumePlay, Mode=OneWay}", (string?)Named(page, prefix + "PlayGlyph").Attribute("Visibility"));
            }
            Assert.Equal("{x:Bind ViewModel.PlayCommand}", (string?)Named(page, "CoverPlayButton").Attribute("Command"));
        });
        Test("详情操作：四颗键共用平台模板，紧凑和常规布局只有这一套动作", () =>
        {
            const string name = "ColumnActions";
            var page = Read("Views/DetailPage.xaml");
            var actions = Named(page, name).Elements().First(element => element.Name.LocalName == "WrapRow");
            Assert.False(actions.Elements().Any(element => element.Name.LocalName == "WrapRow.Resources"),
                name + " 仍带局部材质字典");
            var buttons = actions.Elements().Where(element => element.Name.LocalName is "Button" or "ToggleButton").ToArray();
            // 2026-11-14「把从头开始按钮折叠进更多按钮」之后少一颗，2026-11-19「把沉浸模式中的预告片按钮收进
            // 更多按钮中」再少一颗，2026-12-29 撤下花絮与特典，2026-12-30 连播收进更多后只留播放、已看、收藏、更多。
            Assert.Equal(4, buttons.Length, name + " 的动作范围变了（播放、已看、收藏、更多）");
            Assert.False(buttons.Any(button =>
                ((string?)button.Attribute(X + "Name"))?.EndsWith("ExtrasButton", StringComparison.Ordinal) == true),
                name + " 仍保留花絮与特典按钮");
            foreach (var button in buttons)
            {
                var type = button.Name.LocalName;
                var styleKey = Reference((string?)button.Attribute("Style"));
                var style = Resource(page.Root!.Element(Xaml + "Page.Resources")!, styleKey);
                Assert.Equal("{StaticResource Default" + type + "Style}", (string?)style.Attribute("BasedOn"));
                Assert.False(style.Descendants(Xaml + "ControlTemplate").Any(), "详情按钮不应重写平台模板");
                Assert.Null(Setter(style, "Background"), name + "/" + styleKey + " 仍自设固定背景");
            }
            Assert.False(page.Descendants().Any(element =>
                    (string?)element.Attribute("Source") == "ms-appx:///Theme/ActionButtons.xaml"),
                "详情页仍合入按钮亚克力字典");
        });

        Test("详情操作：仅保留真实按钮和两组文件选择框，每个动作只绑一次", () =>
        {
            var page = Read("Views/DetailPage.xaml");
            Assert.Null(Named(page, "ColumnActions").Attribute("Visibility"));
            Assert.False(page.Descendants().Any(element => (string?)element.Attribute(X + "Name") == "CompactBlock"));
            foreach (var field in new[] { "Watched", "Favorite" })
            {
                var command = "{x:Bind ViewModel.Toggle" + field + "Command}";
                Assert.Equal(Named(page, "Column" + field + "Button"),
                    page.Descendants().Single(element => (string?)element.Attribute("Command") == command));
            }
            Assert.Equal(Named(page, "ColumnMoreButton"),
                page.Descendants().Single(element => (string?)element.Attribute("Click") == "OnMoreClicked"));
            foreach (var field in new[] { "Source", "Audio", "Subtitle" })
                Assert.Equal(Named(page, "Column" + field + "Picker").Attribute("SelectedItem")!.Value,
                    Named(page, field + "Picker").Attribute("SelectedItem")!.Value);
        });

        Test("详情操作：连播入口已移除，已观看仍保留固定绿色", () =>
        {
            var page = Read("Views/DetailPage.xaml");
            var active = page.Descendants(Xaml + "SolidColorBrush")
                .Single(element => (string?)element.Attribute(X + "Key") == "EgActionActiveBrush");
            Assert.Equal("#FF52B54B", (string?)active.Attribute("Color"));
            foreach (var name in new[] { "StoreContinueEntry", "StoreContinueSwitch", "StoreContinueSwitchScale",
                "ColumnContinueButton", "CompactContinueButton", "ColumnContinueGlyph", "CompactContinueGlyph" })
                Assert.False(page.Descendants().Any(element => (string?)element.Attribute(X + "Name") == name),
                    "详情页仍保留独立连播控件：" + name);
            Assert.False(page.Descendants(Xaml + "ToggleButton").Any(), "详情操作区不应再保留连播药丸开关");
            var code = Source("Views/DetailPage.Appearance.cs");
            Assert.DoesNotContain("PaintContinueInk", code);
            Assert.DoesNotContain("OnContinueToggled", code);
            var watched = page.Descendants(Xaml + "Ellipse")
                .Single(shape => (string?)shape.Attribute("Fill") == "{StaticResource EgActionActiveBrush}");
            Assert.True(watched.Ancestors().Contains(Named(page, "ColumnWatchedButton")));
            Assert.Equal("{x:Bind ViewModel.WatchedVisibility, Mode=OneWay}", (string?)watched.Parent!.Attribute("Visibility"));
        });
        Test("按钮亚克力：货架翻页字典的高对比度文字与图标仍跟随系统色", () =>
        {
            var aliases = Read("Theme/ActionButtons.xaml");
            var contrast = aliases.Descendants(Xaml + "ResourceDictionary")
                .Single(element => (string?)element.Attribute(X + "Key") == "HighContrast");
            foreach (var key in new[] { "EgOnScrimBrush", "EgAccentBrush", "EgDangerBrush",
                "ToggleButtonForegroundChecked", "ToggleButtonForegroundCheckedPointerOver", "ToggleButtonForegroundCheckedPressed" })
                Assert.Equal("{ThemeResource SystemColorWindowTextColor}", (string?)Resource(contrast, key).Attribute("Color"));
        });

        Test("按钮亚克力：左右翻页圆的三态填充接玻璃，禁用态保留平台实色", () =>
        {
            var page = Read("Views/ShelfStrip.xaml");
            var style = Resource(page.Root!.Element(Xaml + "UserControl.Resources")!, "EgShelfPageButtonStyle");
            Assert.Equal("{ThemeResource EgActionGlassBrush}", (string?)style.Elements(Xaml + "Setter")
                .Single(element => (string?)element.Attribute("Property") == "Background").Attribute("Value"));
            var circle = style.Descendants(Xaml + "Ellipse").Single();
            Assert.Equal("{TemplateBinding Background}", (string?)circle.Attribute("Fill"));
            foreach (var name in new[] { "Prev", "Next" })
            {
                var button = Named(page, name);
                foreach (var (state, glass) in States.Skip(1).Zip(GlassKeys.Skip(1)))
                {
                    var visualState = style.Descendants(Xaml + "VisualState")
                        .Single(element => (string?)element.Attribute(X + "Name") == state);
                    Assert.Equal("{ThemeResource ButtonBackground" + state + "}", (string?)visualState
                        .Descendants(Xaml + "Setter").Single(element => (string?)element.Attribute("Target") == "Circle.Fill")
                        .Attribute("Value"));
                    Assert.Equal(glass, LocalAlias(button, "ButtonBackground" + state));
                }
                Assert.Null(FindLocalResource(button, "ButtonBackgroundDisabled"));
            }
        });

        Test("按钮亚克力：高对比度普通和勾选三态前景配系统窗口底，圆钮本地别名不挡住系统色", () =>
        {
            var actions = Read("Theme/ActionButtons.xaml").Descendants(Xaml + "ResourceDictionary")
                .Single(element => (string?)element.Attribute(X + "Key") == "HighContrast");
            foreach (var type in new[] { "Button", "ToggleButton" })
                foreach (var state in States)
                    Assert.Equal("{ThemeResource SystemColorWindowTextColor}",
                        (string?)Resource(actions, type + "Foreground" + state).Attribute("Color"));

            var shelf = Read("Views/ShelfStrip.xaml");
            foreach (var name in new[] { "Prev", "Next" })
            {
                var resources = Named(shelf, name).Element(Xaml + "Button.Resources")!.Element(Xaml + "ResourceDictionary")!;
                var contrast = resources.Descendants(Xaml + "ResourceDictionary")
                    .SingleOrDefault(element => (string?)element.Attribute(X + "Key") == "HighContrast");
                Assert.NotNull(contrast, name + " 仍以无主题本地别名挡住系统前景");
                foreach (var key in new[] { "ButtonForegroundPointerOver", "ButtonForegroundPressed", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed" })
                {
                    Assert.Null(resources.Elements().SingleOrDefault(element => (string?)element.Attribute(X + "Key") == key));
                    Assert.Equal("{ThemeResource SystemColorWindowTextColor}", (string?)Resource(contrast!, key).Attribute("Color"));
                }
            }
        });

        Test("设置卡：官方 Fluent 卡片层，深色 5% 白、浅色 70% 白，高对比度系统实色", () =>
        {
            // 2026-11-28 用户令「参考官方用法修改卡片，别自己猜」：取 WinUI 主题字典里
            // CardBackgroundFillColorDefaultBrush 的两档（深色 #0DFFFFFF、浅色 #B3FFFFFF）。
            var dark = Resource(Theme("Dark"), "EgSettingsCardBrush");
            Assert.Equal("SolidColorBrush", dark.Name.LocalName, "深色设置卡应取官方半透明卡片面");
            Assert.Equal("#0DFFFFFF", Resource(Theme("Dark"), "EgCardFillColor").Value);
            Assert.Equal("{StaticResource EgCardFillColor}", (string?)dark.Attribute("Color"));
            var light = Resource(Theme("Light"), "EgSettingsCardBrush");
            Assert.Equal("SolidColorBrush", light.Name.LocalName, "浅色设置卡应取官方半透明卡片面");
            Assert.Equal("#B3FFFFFF", Resource(Theme("Light"), "EgCardFillColor").Value);
            Assert.Equal("{StaticResource EgCardFillColor}", (string?)light.Attribute("Color"));
            Assert.Equal("SolidColorBrush", Resource(Theme("HighContrast"), "EgSettingsCardBrush").Name.LocalName);
            Assert.Equal("{ThemeResource SystemColorWindowColor}",
                (string?)Resource(Theme("HighContrast"), "EgSettingsCardBrush").Attribute("Color"));

            // 运行期只在官方两档之间重涂；卡片不能再回落到深面染色（那正是「一点都不透」的来源）。
            // 「透明效果」关掉时按设置页那颗开关的承诺落回实心面色。
            var host = Source("Theme/ThemeHost.cs");
            Assert.Contains("(\"EgSettingsCardBrush\", theme => TransparencyEnabled", host);
            Assert.Contains("White.WithAlpha(theme.IsDark ? CardVeilDarkAlpha : CardVeilLightAlpha)", host);
            Assert.Contains("CardVeilDarkAlpha = 0x0D", host);
            Assert.Contains("CardVeilLightAlpha = 0xB3", host);
        });
        Test("详情卡片：媒体详情页与订阅详情页的正文卡取和设置页同一支官方白", () =>
        {
            // 2026-11-28 用户令「媒体详情页和订阅详情页的卡片也要改成一样的」：两页的 CardMaterialSource
            // 都接 EgCardFillBrush（深色 5% 白、浅色 70% 白），私有副本改抄这支 SolidColorBrush 的颜色。
            foreach (var theme in new[] { "Dark", "Light" })
            {
                Assert.Equal("SolidColorBrush", Resource(Theme(theme), "EgCardFillBrush").Name.LocalName);
                var fill = Resource(Theme(theme), "EgCardFillColor");
                Assert.Equal("Color", fill.Name.LocalName);
                Assert.Equal(theme == "Dark" ? "#0DFFFFFF" : "#B3FFFFFF", fill.Value, theme);
                Assert.Equal("{StaticResource EgCardFillColor}",
                    (string?)Resource(Theme(theme), "EgCardFillBrush").Attribute("Color"), theme);
            }
            Assert.Equal("{ThemeResource SystemColorWindowColor}",
                (string?)Resource(Theme("HighContrast"), "EgCardFillBrush").Attribute("Color"));
            Assert.Contains("(\"EgCardFillBrush\", theme => TransparencyEnabled", Source("Theme/ThemeHost.cs"));
            foreach (var (view, code) in new[]
            {
                ("Views/DetailPage.xaml", "Views/DetailPage.Surfaces.cs"),
                ("Views/MoviePilotSubscriptionPage.xaml", "Views/MoviePilotSubscriptionPage.Appearance.cs")
            })
            {
                Assert.Equal("{ThemeResource EgCardFillBrush}",
                    (string?)Named(Read(view), "StoreCardMaterialSource").Attribute("Background"), view);
                var bound = Read(view).Descendants().Where(element =>
                    element.Attribute("Background")?.Value == "{x:Bind StoreCardMaterialSource.Background, Mode=OneWay}").ToList();
                Assert.Equal(5, bound.Count, view);
                if (view.Contains("MoviePilot", StringComparison.Ordinal))
                    Assert.True(bound.Any(element => (string?)element.Attribute(X + "Name") == "HeroFacts"));
                Assert.DoesNotContain("StoreCardMaterialSource.RegisterPropertyChangedCallback", Source(code));
            }
            var detail = Source("Views/DetailPage.Surfaces.cs");
            Assert.DoesNotContain("_panelFill", detail);
            Assert.DoesNotContain("_infoCardFill", detail);
        });
        Test("设置内嵌页卡片：诊断、通知与服务器统一到设置卡的官方白", () =>
        {
            // 2026-12-03 用户令「统一」：三张内嵌页不再各拿页面面色或深染亚克力当卡面，
            // 全部走设置卡同一支 EgSettingsCardBrush；内边距取设置卡 6 + 设置行 20,11 的合计。
            var card = Resource(Read("Theme/Styles.xaml").Root!, "EgSettingsSubpageCardStyle");
            Assert.Equal("Border", card.Attribute("TargetType")?.Value);
            Assert.Equal("{ThemeResource EgSettingsCardBrush}", Setter(card, "Background"));
            Assert.Equal("{ThemeResource EgCardStrokeBrush}", Setter(card, "BorderBrush"));
            Assert.Equal("{StaticResource EgCardBorderThickness}", Setter(card, "BorderThickness"));
            Assert.Equal("{StaticResource EgCardCornerRadius}", Setter(card, "CornerRadius"));
            Assert.Equal("26,17,26,17", Setter(card, "Padding"));
            Assert.Equal("{ThemeResource EgControlFillBrush}", Setter(
                Resource(Read("Theme/Styles.xaml").Root!, "EgSettingsSubpageRowStyle"), "Background"));

            var diagnostics = Read("Views/DiagnosticsPage.xaml");
            Assert.Equal("{StaticResource EgSettingsSubpageCardStyle}",
                (string?)Named(diagnostics, "StatusCards").Ancestors(Xaml + "Border").First().Attribute("Style"));
            Assert.Equal("{ThemeResource EgSettingsCardBrush}", (string?)Named(diagnostics, "LogPanel").Attribute("Background"));

            var notifications = Read("Views/NotificationsPage.xaml");
            foreach (var pageCard in new[]
            {
                Resource(notifications.Root!.Element(Xaml + "Page.Resources")!, "EntryTemplate").Element(Xaml + "Border")!,
                Named(notifications, "StopReportToggle").Ancestors(Xaml + "Border").First()
            })
                Assert.Equal("{StaticResource EgSettingsSubpageCardStyle}", (string?)pageCard.Attribute("Style"));
            Assert.Equal("{ThemeResource EgSettingsCardBrush}",
                (string?)notifications.Descendants(Xaml + "CommandBar").Single().Attribute("Background"));

            var servers = Read("Views/ServersPage.xaml");
            Assert.Equal("{StaticResource EgSettingsSubpageCardStyle}",
                (string?)Resource(servers.Root!.Element(Xaml + "Page.Resources")!, "AccountTemplate").Element(Xaml + "Border")!.Attribute("Style"));
            Assert.Equal("{StaticResource EgSettingsSubpageCardStyle}",
                (string?)servers.Descendants(Xaml + "Border").Single(border =>
                    (string?)border.Attribute("AutomationProperties.AutomationId") == "ServersAggregateCard").Attribute("Style"));
            Assert.Equal("{StaticResource EgSettingsSubpageCardStyle}",
                (string?)Named(servers, "ServersEmptyCard").Attribute("Style"));
            Assert.Equal("{StaticResource EgSettingsSubpageCardStyle}",
                (string?)Resource(servers.Root!.Element(Xaml + "Page.Resources")!, "ServerTemplate").Descendants(Xaml + "Border")
                    .Single(border => (string?)border.Attribute("Visibility") == "{x:Bind EmptyVisibility}").Attribute("Style"));
            var accountAction = Resource(servers.Root!.Element(Xaml + "Page.Resources")!, "ServersActionButtonStyle");
            Assert.Equal("{ThemeResource EgControlFillBrush}", Setter(accountAction, "Background"));
            Assert.Equal("{ThemeResource EgControlStrokeBrush}", Setter(accountAction, "BorderBrush"));

            foreach (var document in new[] { diagnostics, notifications, servers })
                Assert.False(document.Descendants(Xaml + "Border").Any(border =>
                    (string?)border.Attribute("Background") is "{ThemeResource EgSurfaceBrush}" or "{ThemeResource CardBackgroundFillColorDefaultBrush}"));
        });

        Test("海报卡悬停操作：播放键改成亚克力，右下三颗仍不画底色", () =>
        {
            // 2026-11-08 用户令「封面上的播放按钮改成亚克力材质」：样式搬进 Styles.xaml 与详情页封面共用。
            var styles = Read("Theme/Styles.xaml");
            var play = Resource(styles.Root!, "EgOverlayPlayButtonStyle");
            Assert.Equal("{ThemeResource EgPlayGlassBrush}", Setter(play, "Background"));
            var card = Read("Views/PosterCard.xaml");
            var button = Named(card, "PlayButton");
            Assert.Equal("{StaticResource EgOverlayPlayButtonStyle}", (string?)button.Attribute("Style"));
            foreach (var (key, glass) in new[]
            {
                ("ButtonBackgroundPointerOver", "EgPlayGlassHoverBrush"),
                ("ButtonBackgroundPressed", "EgPlayGlassPressedBrush")
            })
                Assert.Equal(glass, LocalTarget(button, key), key);
            var resources = card.Root!.Element(Xaml + "UserControl.Resources")!;
            var action = Resource(resources, "EgCardActionButtonStyle");
            Assert.Equal("Transparent", Setter(action, "Background"));
            Assert.Null(Setter(action, "CornerRadius"), "右下操作组不再带玻璃圆角");

            foreach (var name in new[] { "WatchedButton", "FavoriteButton", "MoreButton" })
            {
                var actionButton = Named(card, name);
                Assert.Null(FindLocalResource(actionButton, "ButtonBackground"), "按钮常态仍带局部底色");
                Assert.Equal("Transparent", (string?)FindLocalResource(actionButton, "ButtonBackgroundPointerOver")?.Attribute("Color"));
                Assert.Equal("Transparent", (string?)FindLocalResource(actionButton, "ButtonBackgroundPressed")?.Attribute("Color"));
                Assert.Equal("EgOnScrimBrush", FindLocalResource(actionButton, "ButtonForegroundPointerOver")
                    ?.Attribute("ResourceKey")?.Value);
                Assert.Equal("EgOnScrimDimBrush", FindLocalResource(actionButton, "ButtonForegroundPressed")
                    ?.Attribute("ResourceKey")?.Value);
            }

            var actions = Named(card, "Actions").Element(Xaml + "StackPanel.Resources")!;
            Assert.False(actions.Descendants().Any(element =>
                (string?)element.Attribute("Source") == "ms-appx:///Theme/ActionButtons.xaml"),
                "右下操作组仍合入亚克力字典");
        });

        Test("封面播放键亚克力：两份主题三态是玻璃，高对比度退回系统实色", () =>
        {
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var dictionary = Theme(theme);
                foreach (var (key, tint) in new[]
                {
                    ("EgPlayGlassBrush", "EgWindowColor"),
                    ("EgPlayGlassHoverBrush", "EgAccentColor"),
                    ("EgPlayGlassPressedBrush", "EgAccentPressedColor")
                })
                {
                    var brush = Resource(dictionary, key);
                    Assert.Equal("AcrylicBrush", brush.Name.LocalName, theme + "/" + key);
                    Assert.Equal("{StaticResource " + tint + "}", (string?)brush.Attribute("TintColor"), theme + "/" + key);
                    Assert.Equal((string?)brush.Attribute("TintColor"), (string?)brush.Attribute("FallbackColor"), theme + "/" + key);
                    // 静止态必须兼顾黑、白海报。两个强调态各自保留原来的亮度和着色。
                    var expected = key switch
                    {
                        "EgPlayGlassBrush" => ("0.55", theme == "Light" ? "0.55" : "0.35"),
                        "EgPlayGlassHoverBrush" => ("0.8", "0.25"),
                        _ => ("0.9", "0.2")
                    };
                    Assert.Equal(expected.Item1, (string?)brush.Attribute("TintOpacity"), theme + "/" + key);
                    Assert.Equal(expected.Item2, (string?)brush.Attribute("TintLuminosityOpacity"), theme + "/" + key);
                    foreach (var opacity in new[] { "TintOpacity", "TintLuminosityOpacity" })
                    {
                        var value = double.Parse((string?)brush.Attribute(opacity) ?? "1", CultureInfo.InvariantCulture);
                        Assert.True(value is > 0 and < 1, theme + "/" + key + "/" + opacity + " 不透背后的画面");
                    }
                }
            }

            var contrast = Theme("HighContrast");
            Assert.Equal("SolidColorBrush", Resource(contrast, "EgPlayGlassBrush").Name.LocalName);
            Assert.Equal("SolidColorBrush", Resource(contrast, "EgPlayGlassHoverBrush").Name.LocalName);
            Assert.Equal("SolidColorBrush", Resource(contrast, "EgPlayGlassPressedBrush").Name.LocalName);

            // ThemeHost 不涂这几支的话，换主题时它们会停在第一帧的字面值上 —— 自检「主题角色覆盖」正是在问这个。
            var host = Source("Theme/ThemeHost.cs");
            foreach (var key in new[] { "EgPlayGlassBrush", "EgPlayGlassHoverBrush", "EgPlayGlassPressedBrush" })
                Assert.Contains("(\"" + key + "\",", host);
        });

        Test("详情封面播放键：只在电影与剧页出现，悬停浮现并复用海报卡那一份玻璃", () =>
        {
            var page = Read("Views/DetailPage.xaml");
            var slot = Named(page, "CoverSlot");
            var cover = Named(page, "CoverButton");
            var play = Named(page, "CoverPlayButton");
            Assert.Equal(slot, cover.Parent, "封面按钮要留在同一个槽里");
            Assert.Equal(slot, play.Parent, "播放键必须是封面按钮的兄弟：电影、剧两页的封面按钮命令停用、整颗不可命中");
            Assert.Equal("OnCoverPointerEntered", (string?)slot.Attribute("PointerEntered"));
            Assert.Equal("OnCoverPointerExited", (string?)slot.Attribute("PointerExited"));
            Assert.Equal("Top", (string?)slot.Attribute("VerticalAlignment"));
            foreach (var name in new[] { "StoreCoverColumn", "HeroContent", "HeroStack" })
                Assert.Equal("Top", (string?)Named(page, name).Attribute("VerticalAlignment"), name);
            Assert.Null(Named(page, "HeroStack").Attribute("MinHeight"));
            Assert.Equal("{x:Bind ViewModel.CoverPlayVisibility, Mode=OneWay}", (string?)play.Attribute("Visibility"));
            Assert.Equal("{x:Bind ViewModel.PlayCommand}", (string?)play.Attribute("Command"));
            Assert.Equal("{StaticResource EgOverlayPlayButtonStyle}", (string?)play.Attribute("Style"));
            Assert.Equal("False", (string?)play.Attribute("IsTabStop"), "主播放键已经在操作排里，封面这颗不进 Tab 顺序");
            Assert.Equal("0", (string?)play.Attribute("Opacity"));
            Assert.Equal("False", (string?)play.Attribute("IsHitTestVisible"));
            Assert.Equal("0.5,0.5", (string?)play.Attribute("RenderTransformOrigin"), "缩放要从圆心起，量出来的中心才不会偏");
            Assert.Equal("{StaticResource EgPlayGlyphStyle}",
                (string?)play.Elements(Xaml + "FontIcon").Single().Attribute("Style"));
            foreach (var (key, glass) in new[]
            {
                ("ButtonBackgroundPointerOver", "EgPlayGlassHoverBrush"),
                ("ButtonBackgroundPressed", "EgPlayGlassPressedBrush"),
                ("ButtonForegroundPointerOver", "EgTextOnAccentBrush")
            })
                Assert.Equal(glass, LocalTarget(play, key), key);

            // 「只有这两页」和「跟着播放目标走」是视图模型的判据，页面只照着绑。
            var vm = Source("ViewModels/DetailViewModel.cs");
            Assert.Contains("public Visibility CoverPlayVisibility => Show(CoverPlayShown);", vm);
            Assert.Contains("private bool CoverPlayShown => StillImage is not null && StillVisibility == Visibility.Visible", vm);
            Assert.Contains("&& ItemType is EmbyItemType.Movie or EmbyItemType.Series;", vm);
            Assert.Contains("[NotifyPropertyChangedFor(nameof(CoverPlayVisibility))]", vm);
            var coverLayout = vm.Split("private void AnnounceCoverLayout() => ", StringSplitOptions.None)[1].Split(';')[0];
            Assert.Contains("nameof(CoverPlayVisibility)", coverLayout);
            foreach (var entry in new[] { "internal void Attach(", "internal void RefreshAppearance()", "private void AnnounceShape()" })
                Assert.Contains("AnnounceCoverLayout();", vm.Split(entry, StringSplitOptions.None)[1].Split("\n    }")[0], entry);
        });

        Test("翻页按钮亚克力：轮播箭头三态换玻璃，高对比度留系统实色", () =>
        {
            var banner = Read("Views/HomeBanner.xaml");
            var dictionary = banner.Root!.Element(Xaml + "UserControl.Resources")!.Element(Xaml + "ResourceDictionary")!;
            foreach (var (key, opacity) in new[]
            {
                ("EgBannerPageRestBrush", "0.55"),
                ("EgBannerPageHoverBrush", "0.72"),
                ("EgBannerPagePressBrush", "0.88")
            })
            {
                var brush = Resource(dictionary, key);
                Assert.Equal("AcrylicBrush", brush.Name.LocalName, key);
                Assert.Equal("{StaticResource EgBannerPageColor}", (string?)brush.Attribute("TintColor"), key);
                Assert.Equal(opacity, (string?)brush.Attribute("TintOpacity"), key);
                var luminosity = double.Parse((string?)brush.Attribute("TintLuminosityOpacity") ?? "1", CultureInfo.InvariantCulture);
                Assert.True(luminosity is > 0 and < 0.5, key + " 的明暗浓度还停在不透的那一档");
            }

            var style = Resource(dictionary, "EgBannerPageButtonStyle");
            Assert.Equal("{StaticResource EgBannerPageRestBrush}", Setter(style, "Background"));
            foreach (var name in new[] { "PrevButton", "NextButton" })
            {
                var button = Named(banner, name);
                Assert.Equal("EgBannerPageHoverBrush", LocalTarget(button, "ButtonBackgroundPointerOver"), name);
                Assert.Equal("EgBannerPagePressBrush", LocalTarget(button, "ButtonBackgroundPressed"), name);
            }

            var themes = dictionary.Element(Xaml + "ResourceDictionary.ThemeDictionaries")!;
            var contrast = themes.Elements().Single(element => (string?)element.Attribute(X + "Key") == "HighContrast");
            foreach (var key in new[] { "EgBannerPageRestBrush", "EgBannerPageHoverBrush", "EgBannerPagePressBrush" })
                Assert.Equal("SolidColorBrush", Resource(contrast, key).Name.LocalName, key);
        });

        Test("翻页按钮亚克力：货架圆钮三态透得出背后的封面", () =>
        {
            var roles = new Dictionary<string, string>
            {
                ["EgActionGlassBrush"] = "EgSurfaceElevatedColor",
                ["EgActionGlassHoverBrush"] = "EgSurfaceHoverColor",
                ["EgActionGlassPressedBrush"] = "EgSurfaceAltColor"
            };
            foreach (var (key, role) in roles)
            {
                var dark = Resource(Theme("Dark"), key);
                Assert.Equal("AcrylicBrush", dark.Name.LocalName, key);
                Assert.Equal("{StaticResource " + role + "}", (string?)dark.Attribute("TintColor"), key);
                var light = Resource(Theme("Light"), key);
                Assert.Equal("AcrylicBrush", light.Name.LocalName, "Light/" + key);
                Assert.Equal("0.8", (string?)light.Attribute("TintOpacity"), "Light/" + key);
            }

            // 深色那档的明暗浓度要从 0.5 松下来，否则 48 DIP 的圆钮和一块实心圆在屏上没分别。
            foreach (var (key, opacity) in new[]
            {
                ("EgActionGlassBrush", "0.45"),
                ("EgActionGlassHoverBrush", "0.55"),
                ("EgActionGlassPressedBrush", "0.7")
            })
            {
                var dark = Resource(Theme("Dark"), key);
                Assert.Equal(opacity, (string?)dark.Attribute("TintOpacity"), key);
                var luminosity = double.Parse((string?)dark.Attribute("TintLuminosityOpacity") ?? "1", CultureInfo.InvariantCulture);
                Assert.True(luminosity <= 0.3, key + " 的明暗浓度还停在不透的那一档");
            }
        });

        Test("卡片亚克力：媒体库分类胶囊、搜索来源栏和飞牛筛选复用设置卡片刷子", () =>
        {
            var page = Read("Views/LibraryPage.xaml");
            Assert.Equal("{StaticResource EgPageTabTrackStyle}", (string?)Named(page, "LibrarySectionsSurface").Attribute("Style"));
            Assert.Equal("{ThemeResource CardBackgroundFillColorDefaultBrush}",
                Setter(Resource(Read("Theme/Styles.xaml").Root!, "EgPageTabTrackStyle"), "Background"));
            Assert.Equal("{ThemeResource CardBackgroundFillColorDefaultBrush}",
                (string?)Named(page, "FnNasFilterPanel").Attribute("Background"));
            Assert.Equal("SearchSourceTabs", Named(page, "SourceTabs").Name.LocalName);
            Assert.Equal("{StaticResource EgSegmentedTabsStyle}", (string?)Named(page, "SourceTabs").Attribute("Style"));
            var style = Resource(Read("Theme/SegmentedTabs.xaml").Root!, "EgSegmentedTabsStyle");
            Assert.Equal("{ThemeResource CardBackgroundFillColorDefaultBrush}", Setter(style, "Background"));
            Assert.Equal("{StaticResource EgSegmentedTrackCornerRadius}", Setter(style, "CornerRadius"));
        });

        Test("卡片亚克力：MoviePilot 与 AniBT 资源卡、进度卡复用设置卡片刷子", () =>
        {
            foreach (var (file, name) in new[]
            {
                ("Views/MoviePilotResourceBrowser.xaml", "ResourceCard"),
                ("Views/MoviePilotSearchProgressView.xaml", "ProgressCard"),
                ("Views/AniBtResourceBrowser.xaml", "ProgressCard")
            })
                Assert.Equal("{ThemeResource CardBackgroundFillColorDefaultBrush}",
                    (string?)Named(Read(file), name).Attribute("Background"), file + "/" + name);
            var expander = Named(Read("Views/AniBtResourceBrowser.xaml"), "ReleaseGroup");
            Assert.Equal(Xaml + "Expander", expander.Name);
            Assert.True(expander.Attribute("Background") is null && expander.Attribute("Style") is null);
            var shared = Read("Theme/Styles.xaml").Descendants(Xaml + "Style").Single(e => (string?)e.Attribute(X + "Key") == "EgPanelExpanderStyle");
            Assert.Equal("{ThemeResource CardBackgroundFillColorDefaultBrush}", Setter(shared, "Background"));
            var role = Read("Theme/DialogControls.xaml").Descendants(Xaml + "Style").Single(e => (string?)e.Attribute("TargetType") == "Expander");
            Assert.Equal("{StaticResource EgPanelExpanderStyle}", (string?)role.Attribute("BasedOn"));
        });

        Test("按钮亚克力：局部按钮资源不覆盖全局菜单、正文和输入", () =>
        {
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var dictionary = Theme(theme);
                foreach (var entry in dictionary.Elements().Where(element =>
                    (string?)element.Attribute("ResourceKey") is { } key && GlassKeys.Contains(key)))
                    Assert.False(((string?)entry.Attribute(X + "Key"))?.StartsWith("Button", StringComparison.Ordinal) == true
                        || ((string?)entry.Attribute(X + "Key"))?.StartsWith("ToggleButton", StringComparison.Ordinal) == true,
                        "按钮模板资源被改成了全局亚克力");
                Assert.Equal("EgSurfaceBrush", (string?)Resource(dictionary, "MenuFlyoutPresenterBackground").Attribute("ResourceKey"));
                Assert.Equal("EgSurfaceBrush", (string?)Resource(dictionary, "FlyoutPresenterBackground").Attribute("ResourceKey"));
                Assert.Equal("{StaticResource EgWindowColor}", (string?)Resource(dictionary, "EgFrostBrush").Attribute("TintColor"));
            }
        });

        Test("云母详情探针：登记媒体库分区，局部运行不产生未分区失败", () =>
        {
            Assert.Contains("DetailMicaAsync, 120, section: ShellProbeSections.Library);", Source("ShellNavigationProbe.cs"));
        });

        Test("亚克力探针：materials 是唯一全量分区项且拒绝真实播放组合", () =>
        {
            Assert.True(ShellProbeSections.IsKnown("MATERIALS"), "材料分区尚未接入");
            Assert.Equal(1, ShellProbeSections.All.Count(section => section == "materials"));
            Assert.True(StartupArgs.ShellProbeSectionFilter(["--probe-shell", "--probe-section", "materials"])!
                .SetEquals(["materials"]));
            StartupArgs.ValidateShellProbe(["--probe-shell", "--probe-section", "materials"]);
            Assert.Throws<ArgumentException>(() => StartupArgs.ValidateShellProbe(
                ["--probe-shell", "--probe-section", "materials", "--play"]));
        });

        Test("亚克力探针：运行入口登记材料分区并保留完整五主题宽窄覆盖", () =>
        {
            var runner = Source("ShellNavigationProbe.cs");
            Assert.Equal(1, runner.Split("AcrylicControlsAsync,", StringSplitOptions.None).Length - 1);
            Assert.Contains("AcrylicControlsAsync, 180, section: ShellProbeSections.Materials", runner);
            var source = Source("ShellNavigationProbe.Materials.cs");
            Assert.Contains("new[] { \"detail\", \"shelf\", \"servers\", \"notifications\", \"library\", \"mpcards\", \"anibtcards\", \"fnnas\" }", source);
            Assert.Contains("foreach (var theme in UiThemes.All)", source);
            Assert.Contains("foreach (var width in new[] { 1280, 760 })", source);
            Assert.Contains("CheckRoles(theme);", source);
            Assert.Contains("detail.ViewModel.PlayTarget?.HasResumePosition == true", source);
            Assert.Contains("Control[] actions = [play, .. icons]", source);
            Assert.Contains("actions.All(control => control.Visibility == Visibility.Visible && control.ActualWidth > 0)", source);
            Assert.Contains("Get<Grid>(detail, \"StorePlaySlot\")", source);
            Assert.Contains("Get<Grid>(detail, \"StoreCoverActions\").Children.OfType<Button>().SequenceEqual(icons)", source);
            Assert.Contains("detail.FindName(\"ColumnExtrasButton\") is null && detail.FindName(\"CompactExtrasButton\") is null", source);
            Assert.DoesNotContain("Get<Button>(detail, \"ColumnExtrasButton\")", source);
            Assert.DoesNotContain("Get<ToggleSwitch>(detail, \"StoreContinueSwitch\")", source);
            Assert.Contains("RequireStoreCoverActionAppearance(detail);", source);
            Assert.Contains("RequireAccentSurface([play]);", source);
            Assert.Contains("await CheckDetailMenuAsync(detail, reads);", source);
            Assert.Contains("await CheckRestoredActionAsync(icons[0], restHidden: true);", source);
            Assert.Contains("ControlBackgroundBrushes.FixedHover", source);
            Assert.Contains("await CheckPickerBackgroundAsync(picker, icons[0]);", source);
            Assert.DoesNotContain("\"ColumnActions\" : \"CompactBlock\"", source);
            Assert.DoesNotContain("\"CompactContinueButton\"", source);
            Assert.Contains("series.MediaType = \"Video\";", source);
            Assert.DoesNotContain("/SpecialFeatures", source);
            Assert.DoesNotContain("material-extra", source);
            Assert.DoesNotContain("BehindTheScenes", source);
            Assert.Contains("await ResizeResponsiveAsync(detail, width, 700);", source);
            Assert.Contains("await WaitDetailPageSizeAsync(detail, width, \"详情材料检查\");", source);
            Assert.Contains("详情操作排未在时限内出现", source);
            Assert.Contains("海报悬停按钮仍画底色或播放键未回到中性玻璃", source);
            Assert.Contains("封面播放键没有落在封面正中", source);
            Assert.Contains("ProbeCoverPlay()", source);
            Assert.Contains("poster-actions-restored-screen.png", source);
            Assert.Contains("详情操作按钮仍接共享玻璃", source);
            Assert.Contains("detail-actions-restored-screen.png", source);
            Assert.Contains("CheckLibraryMaterials", source);
            Assert.Contains("CheckMoviePilotCardsAsync", source);
            Assert.Contains("CheckAniBtCardsAsync", source);
            Assert.Contains("acrylic-{stage}-fallback-card-screen.png", source);
            Assert.Contains("acrylic-{stage}-{theme.Id}-{width}-screen.png", source);
            Assert.Contains("acrylic-controls.txt", source);
        });

        Test("亚克力探针：假服务拒绝写入，实际三态、回退和卡片反例保留核验与恢复", () =>
        {
            // 此项只钉住离线探针的源接线；真实控件和回退效果要实际运行该分区才能证明。
            var source = Source("ShellNavigationProbe.Materials.cs");
            Assert.Contains("Require(request.Method == HttpMethod.Get || request.Method == HttpMethod.Head", source);
            Assert.Contains("Require(fixture.Actions.Plays == 0", source);
            Assert.Contains("fixture.Transport.Requests.All", source);
            Assert.Contains("acrylic.TintColor == ThemeHost.ToColor(colors[index])", source);
            Assert.Contains("acrylic.FallbackColor == ThemeHost.ToColor(colors[index])", source);
            Assert.Contains("VisualStateManager.GoToState(control, states[index], false)", source);
            Assert.Contains("ReferenceEquals(Fill(), expected)", source);
            Assert.Contains("\"Checked\", \"CheckedPointerOver\", \"CheckedPressed\"", source);
            Assert.Contains("OfType<ContentPresenter>()", source);
            Assert.Contains("OfType<Ellipse>()", source);
            Assert.Contains("item.Brush.AlwaysUseFallback = true", source);
            Assert.Contains("item.Brush.AlwaysUseFallback = item.Previous", source);
            Assert.Contains("card.Background = (Brush)dark[\"EgSurfaceBrush\"]", source);
            Assert.Contains("Require(!Correct()", source);
            Assert.Contains("finally { card.Background = original; }", source);
            Assert.Contains("savedMotion.Restore(); ThemeHost.Apply(savedTheme); _root.Background = savedBackground", source);
        });
    }

    private static string? Setter(XElement style, string property) => style.Elements(Xaml + "Setter")
        .SingleOrDefault(element => (string?)element.Attribute("Property") == property)?.Attribute("Value")?.Value;

    private static string LocalAlias(XElement element, string key)
    {
        var entry = FindLocalResource(element, key);
        Assert.NotNull(entry, key + " 缺少局部主题资源");
        var target = (string?)entry!.Attribute("ResourceKey");
        Assert.NotNull(target, key + " 应复用共享刷子");
        return GlassKeys.Contains(target) || target == "EgAccentBrush" ? target! : LocalAlias(element, target!);
    }

    private static string? LocalTarget(XElement element, string key) =>
        (string?)FindLocalResource(element, key)?.Attribute("ResourceKey");

    private static XElement? FindLocalResource(XElement element, string key) =>
        element.AncestorsAndSelf().SelectMany(owner => owner.Elements(owner.Name.Namespace + (owner.Name.LocalName + ".Resources")))
            .SelectMany(Resources).FirstOrDefault(resource => (string?)resource.Attribute(X + "Key") == key);

    private static IEnumerable<XElement> Resources(XElement owner)
    {
        var source = (string?)owner.Attribute("Source");
        if (source is not null)
            return Resources(Read(source.Replace("ms-appx:///", "", StringComparison.Ordinal)).Root!);
        var themes = owner.Element(Xaml + "ResourceDictionary.ThemeDictionaries");
        var themed = themes?.Elements(Xaml + "ResourceDictionary")
            .Single(element => (string?)element.Attribute(X + "Key") == "Dark").Elements() ?? [];
        var merged = owner.Element(Xaml + "ResourceDictionary.MergedDictionaries")?.Elements()
            .SelectMany(Resources) ?? [];
        var direct = owner.Elements().Where(element => !element.Name.LocalName.StartsWith("ResourceDictionary.", StringComparison.Ordinal));
        return themed.Concat(direct.Where(element => element.Name.LocalName != "ResourceDictionary"))
            .Concat(direct.Where(element => element.Name.LocalName == "ResourceDictionary").SelectMany(Resources))
            .Concat(merged);
    }

    private static string Reference(string? value) =>
        value?.Split(' ', 2) is [_, var key] ? key.TrimEnd('}') : "";

    private static XElement Resource(XElement owner, string key)
    {
        var element = owner.Elements().SingleOrDefault(element => (string?)element.Attribute(X + "Key") == key);
        Assert.NotNull(element, key + " 资源缺失");
        return element!;
    }

    private static XElement Theme(string name) => Read("Theme/Palette.xaml").Descendants(Xaml + "ResourceDictionary")
        .Single(element => (string?)element.Attribute(X + "Key") == name);

    private static XElement Named(XDocument document, string name) => document.Descendants()
        .Single(element => (string?)element.Attribute(X + "Name") == name);

    private static string ShellDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                return Path.Combine(directory.FullName, "src", "Momoka.Shell");
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }

    private static XDocument Read(string path)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
            {
                var fullPath = Path.Combine(directory.FullName, "src", "Momoka.Shell", path.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(fullPath), path + " 材质资源缺失");
                return XDocument.Load(fullPath);
            }
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }

    private static string Source(string path)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
            {
                if (path.StartsWith("ViewModels/", StringComparison.Ordinal))
                    return TestHarness.ViewModelSource(directory.FullName, Path.GetFileName(path));
                return File.ReadAllText(Path.Combine(directory.FullName, "src", "Momoka.Shell", path));
            }
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }
}
