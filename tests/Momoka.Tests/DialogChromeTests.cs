using System.Text.RegularExpressions;
using System.Xml.Linq;
using Momoka.Configuration;
using Momoka.Shell.Localization;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>Source contracts for the common dialog surface and controls; native probes verify the rendered result.</summary>
internal static class DialogChromeTests
{
    private const string SurfaceStyle = "EgDialogSurfaceStyle";
    private const string LibraryStyle = "EgLibraryDialogSurfaceStyle";
    private const string PosterStyle = "EgPosterDialogStyle";
    private const string OutsideClickProperty = "local:DialogDismiss.ClosesOnOutsideClick";
    private const string FooterGeometryProperty = "local:DialogFooter.KeepsSharedGeometry";
    private static readonly Dictionary<string, string> SurfaceSetters = new(StringComparer.Ordinal)
    {
        ["Background"] = "{ThemeResource EgSurfaceBrush}",
        ["Foreground"] = "{ThemeResource EgTextBrush}",
        ["BorderBrush"] = "{ThemeResource EgCardStrokeBrush}",
        ["BorderThickness"] = "{StaticResource EgCardBorderThickness}",
        ["CornerRadius"] = "{StaticResource EgCardCornerRadius}",
        ["PrimaryButtonStyle"] = "{StaticResource EgDialogPrimaryButtonStyle}",
        ["SecondaryButtonStyle"] = "{StaticResource EgDialogSecondaryButtonStyle}",
        ["CloseButtonStyle"] = "{StaticResource EgDialogSecondaryButtonStyle}",
        [OutsideClickProperty] = "True",
        [FooterGeometryProperty] = "True",
        ["theme:ThemeHost.FollowChanges"] = "True"
    };
    private static readonly string[] ChromeResources =
    [
        "ContentDialogTopOverlay", "ContentDialogBackground", "ContentDialogForeground", "ContentDialogBorderBrush",
        "ContentDialogSeparatorBorderBrush", "ContentDialogPadding", "ContentDialogTitleMargin", "ContentDialogCommandSpaceMargin"
    ];
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly Regex Subclass = new(@"class\s+(\w+)(?:\s*<[^>]+>)?(?:\s*\([^)]*\))?\s*:\s*([\w.]+)", RegexOptions.CultureInvariant);

    public static void Register()
    {
        Test("编辑资料和识别的错误提示关闭时收起，保存状态不占正文空行", () =>
        {
            foreach (var view in new[] { "EmbyMetadataDialog", "MetadataDialog", "FnNasMetadataDialog",
                "FnNasPersonEditDialog", "IdentifyDialog" })
                Assert.Equal("{x:Bind Problem.IsOpen, Mode=OneWay}", (string?)Control(view, "Problem").Attribute("Visibility"), view);

            var scroll = Control("EmbyMetadataDialog", "EditorScroll");
            Assert.True(scroll.Parent!.Attribute("RowSpacing") is null, "状态收起后仍在标题和正文之间保留整行空隙");
            Assert.Equal("{StaticResource EgScrollBarLane}", (string?)scroll.Attribute("Padding"));
            foreach (var status in new[] { "Problem", "SavingProgress" })
            {
                var control = Control("EmbyMetadataDialog", status);
                Row(control, 0, "Auto,*");
                Assert.Equal("0,0,0,12", (string?)control.Attribute("Margin"));
            }
        });

        Test("飞牛人物和元数据短草稿与失败提示共用同一正文宽度计算", () =>
        {
            foreach (var view in new[] { "FnNasPersonEditDialog", "FnNasMetadataDialog" })
            {
                var body = Control(view, "FormBody");
                Assert.Equal("OnDialogSizeChanged", (string?)body.Parent!.Attribute("SizeChanged"));
                Assert.True(body.Elements().Any(e => (string?)e.Attribute(Xaml + "Name") == "NameBox"));
                Assert.True(body.Elements().Any(e => (string?)e.Attribute(Xaml + "Name") == "Problem"));
                var code = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", view + ".xaml.cs"));
                Assert.Contains("FormBody.Width = DialogFormLayout.BodyWidth(args.NewSize.Width,", code);
            }
        });

        Test("Jellyfin 元数据卷到末尾保存时，错误和进度固定在滚动区上方", () =>
        {
            var scroll = Control("MetadataDialog", "EditorScroll");
            Row(scroll, 1, "Auto,*");
            Assert.Equal("{StaticResource EgScrollBarLane}", (string?)scroll.Attribute("Padding"));
            foreach (var name in new[] { "Problem", "SavingProgress" })
            {
                var status = Control("MetadataDialog", name);
                Row(status, 0, "Auto,*");
                Assert.Equal("0,0,0,12", (string?)status.Attribute("Margin"));
                Assert.False(status.Ancestors().Any(node => node.Name.LocalName == "ScrollViewer"));
            }
            Assert.Equal("OnDialogSizeChanged", (string?)scroll.Ancestors().Last().Attribute("SizeChanged"));
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.ReviewEditors.cs"));
            Assert.Contains("CheckStatus(prompt)", probe);
            Assert.Contains("CheckStatus(progress)", probe);
            Assert.Contains("!message.IsTextTrimmed", probe);
            Assert.Contains("Math.Abs(title.ActualWidth - originalWidth)", probe);
        });

        Test("元数据说明随字段成组换行，路径和刷新说明沿用表单提示", () =>
        {
            const string hint = "{StaticResource EgPanelHintStyle}";
            foreach (var name in new[] { "DateCreatedBox", "CustomRatingBox", "LanguageBox", "CountryBox" })
            {
                var field = Control("EmbyMetadataDialog", name);
                var group = name == "DateCreatedBox" ? field.Parent!.Parent! : field.Parent!;
                Assert.Equal("{StaticResource EgSpaceXS}", (string?)group.Attribute("Spacing"), name);
                var note = group.Elements().Last();
                Assert.Equal(hint, (string?)note.Attribute("Style"), name);
                Assert.True(note.Attribute("Margin") is null, name + " 的负边距会使说明依赖外层间距");
            }
            Assert.Equal(hint, (string?)Control("EmbyMetadataDialog", "ItemPathText").Attribute("Style"));
            Assert.Equal(hint, (string?)Control("IdentifyDialog", "PathText").Attribute("Style"));
            Assert.Equal(3, Control("RefreshMetadataDialog", "ModeBox").Ancestors().Last().Descendants()
                .Count(e => (string?)e.Attribute("Style") == hint));
        });

        Test("媒体资料窗保留等分输入框、操作列和列表的伸缩空间", () =>
        {
            Row(Control("CoverDialog", "ArtworkScroll"), 2, "Auto,Auto,*");
            Row(Control("EmbyMetadataDialog", "EditorScroll"), 1, "Auto,*");
            foreach (var field in new[] { "SortNameBox", "PremiereDateBox", "IndexBox" })
                Column(Control("MetadataDialog", field), 1, "*,*");
            Column(Control("MetadataDialog", "CriticRatingBox"), 2, "*,*,*");
            Column(Control("MetadataListEditor", "LockToggle"), 2, "*,Auto,Auto");
            Column(Control("MetadataListEditor", "RemoveEntry"), 2, "*,Auto,Auto,Auto");
            Column(Control("RefreshMetadataDialog", "ImagesSwitch"), 1, "*,Auto");
            Column(Control("RefreshMetadataDialog", "ThumbnailsSwitch"), 1, "*,Auto");
            Row(Control("MissingEpisodesDialog", "List"), 1, "Auto,*");
            Column(Control("MissingEpisodesDialog", "Summary"), 0, "*,Auto");
            Column(Control("MissingEpisodesDialog", "SearchMissingSources").Parent!, 1, "Auto,*");
        });

        Test("单集编号行由实际可用宽度决定列数，跨过断点和切换类型后复测两格", () =>
        {
            var row = Control("EmbyMetadataDialog", "IndexRow");
            Assert.Equal("Grid", row.Name.LocalName);
            Assert.Equal("{StaticResource EgSpaceM}", (string?)row.Attribute("ColumnSpacing"));
            Assert.Equal("OnIndexSizeChanged", (string?)row.Attribute("SizeChanged"));
            Column(Control("EmbyMetadataDialog", "ParentIndexBox"), 0, "*,*");
            Column(Control("EmbyMetadataDialog", "IndexBox"), 1, "*,*");
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.Metadata.cs"));
            Assert.Contains("(491, false), (492, true), (493, true), (491, false)", probe);
            Assert.Contains("episodeNumber.ActualWidth - indices.ActualWidth", probe);
            Assert.Contains("season.TransformToVisual(row)", probe);
            Assert.Contains("episode.TransformToVisual(row)", probe);
        });

        Test("动态外部标识符没有链接时收回整列和列间距", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var editor = File.ReadAllText(Path.Combine(shell, "Views", "EmbyMetadataDialog.xaml.cs"));
            Assert.Contains("ColumnSpacing = (double)Application.Current.Resources[\"EgSpaceS\"]", editor);
            Assert.Contains("Grid.SetColumnSpan(box, hasLink ? 1 : 2)", editor);
            var probe = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.Metadata.cs"));
            Assert.Contains("await CheckMetadataLinkWidthAsync(dialog)", probe);
            Assert.DoesNotContain("new TextBoxAutomationPeer(box).GetPattern(PatternInterface.Value)", probe);
            Assert.Contains("box.SelectedText = original", probe);
            Assert.Contains("Math.Abs(box.ActualWidth - row.ActualWidth)", probe);
            Assert.Contains("Math.Abs(box.ActualWidth - width)", probe);
        });

        Test("元数据编辑保留本地化字段标题和原始提供方名称，锁名及校验提示跟随语言", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var editor = File.ReadAllText(Path.Combine(views, "EmbyMetadataDialog.xaml.cs"));
            Assert.Contains("{Title} — {name}", editor);
            Assert.Contains("ParentIndexBox.Header : _episodeHeader", editor);
            Assert.Contains("UiText.Format(\"{0} 标识符\", provider)", editor);
            Assert.Contains("AutomationProperties.SetName(box, header)", editor);
            Assert.Contains("Content = selected, Tag = selected", editor);
            const string provider = "标题 {0} · Original";
            var language = UiText.Language;
            try
            {
                foreach (var locale in new[] { UiLanguages.English, UiLanguages.Chinese })
                {
                    UiText.Language = locale;
                    var english = locale == UiLanguages.English;
                    Assert.Equal(provider + (english ? " ID" : " 标识符"), UiText.Format("{0} 标识符", provider));
                    Assert.Equal(english ? "Lock Title to prevent automatic updates" : "锁定标题，阻止自动刷新覆盖",
                        UiText.Format("锁定{0}，阻止自动刷新覆盖", UiText.Translate("标题")));
                    Assert.Equal(english ? "Type" : "类型", UiText.Translate("类型"));
                    Assert.Equal(english ? "Genres" : "流派", UiText.Translate("流派"));
                    Assert.Equal(english ? "Edit person" : "编辑人物", UiText.Translate("编辑人物"));
                    Assert.Equal(english ? "Enter a name." : "名称不能为空", UiText.Translate("名称不能为空"));
                    Assert.Equal(english ? "This entry already exists." : "此项已经存在", UiText.Translate("此项已经存在"));
                }
            }
            finally { UiText.Language = language; }
        });

        Test("元数据探针分别加载中英文真实字段、核对右侧按钮和大字并恢复语言", () =>
        {
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.Metadata.cs"));
            Assert.Contains("ForMetadataLanguagesAsync(MetadataLayoutInLanguageAsync)", probe);
            Assert.Contains("ForMetadataLanguagesAsync(MetadataSaveInLanguageAsync)", probe);
            Assert.Contains("Localization.UiLanguage.Initialize(locale)", probe);
            Assert.Contains("finally { Localization.UiLanguage.Initialize(saved); }", probe);
            Assert.Contains("await LayoutMetadataWidthsAsync(large: true)", probe);
            Assert.Contains("await CheckMetadataLabelsAsync(dialog, scroll", probe);
            Assert.Contains("!label.IsTextTrimmed", probe);
            Assert.Contains("Near(gap, 8) && Near(offset, 0)", probe);
            Assert.Contains("Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) <= 1", probe);
            Assert.Contains("{MetadataPrefix}-empty-title-screen.png", probe);
        });

        Test("字幕、弹幕和输入面板保留按钮、滑杆和颜色数值格", () =>
        {
            foreach (var button in new[] { "HeaderCloseButton", "RefreshTracksButton", "DeleteSubtitleButton",
                "ForcedOnly", "DownloadSubtitleButton" })
                Column(Control("SubtitleDialog", button), 1, "*,Auto");
            Column(Control("SubtitleDialog", "Status"), 1, "Auto,*");
            Row(Control("DanmakuPanel", "PanelScroll"), 1, "Auto,*,Auto");
            Column(Control("DanmakuPanel", "SettingsButton"), 2, "*,Auto,Auto");
            Column(Control("DanmakuPanel", "SourceModeBox"), 1, "Auto,*");
            Row(Control("DanmakuPanel", "TmdbIdBox"), 0, "Auto,Auto");
            var density = Control("DanmakuPanel", "DensitySlider");
            Column(density, 1, "Auto,*,Auto");
            Row(density, 4, "Auto,Auto,Auto,Auto,Auto");
            Column(Control("ShortcutCaptureBox", "ClearButton"), 1, "*,Auto");
            Column(Control("HtmlColorPicker", "HueBar"), 1, "Auto,Auto,Auto");
            var value = Control("HtmlColorPicker", "ValueBox");
            Column(value, 3, "Auto,84,Auto,84");
            Row(value, 2, "Auto,Auto,Auto");
        });

        Test("MoviePilot 日历与搜索面板保留工具栏、海报角标和结果区位置", () =>
        {
            Row(Control("MoviePilotCalendarEventCard", "PosterFrame"), 1, "Auto,Auto,Auto,Auto");
            Row(Control("MoviePilotCalendarEventCard", "EpisodeRow"), 2, "Auto,Auto,Auto,Auto");
            Row(Control("MoviePilotCalendarEventCard", "LibraryRow"), 3, "Auto,Auto,Auto,Auto");
            Row(Control("MoviePilotCalendarPage", "CalendarScroll"), 3, "Auto,Auto,Auto,*");
            var actions = Control("MoviePilotCalendarPage", "MonthActions");
            Row(actions, 0, "Auto,Auto");
            Column(actions, 1, "*,Auto");
            Row(Control("MoviePilotMediaManagementDialog", "RecordList"), 2, "Auto,Auto,*");
            Row(Control("MoviePilotSeriesReorganizeDialog", "SeriesResources").Parent!, 2, "Auto,Auto,*,Auto");
            Row(Control("MoviePilotResourceBrowser", "ResourceList").Parent!, 2, "Auto,Auto,*");
            Row(Control("MoviePilotVersionsView", "Browser").Parent!, 2, "Auto,Auto,*");
            Row(Control("MoviePilotResourcePanel", "ResourceList").Parent!, 2, "Auto,Auto,*");
            Column(Control("MoviePilotResourcePanel", "MediaHeading"), 1, "Auto,*,Auto");
            var resourceActions = Control("MoviePilotResourcePanel", "SearchSitePicker").Parent!;
            Column(resourceActions, 2, "Auto,*,Auto");
            Row(resourceActions, 0, "Auto,Auto");
            Column(Control("MoviePilotResourcePanel", "RetrySearch"), 1, "Auto,Auto");
            var recommendations = Control("MoviePilotResourcePanel", "RequestRecommendation").Parent!;
            Assert.Equal("WrapRow", recommendations.Name.LocalName);
            Assert.True(recommendations.Elements().Any(element => element.Attribute("Text")?.Value.Contains(".RecommendationScopeWarning", StringComparison.Ordinal) == true));
            Row(Control("MoviePilotSubtitlePanel", "SubtitleMediaResults").Parent!, 3, "Auto,Auto,Auto,*");
            Column(Control("MoviePilotMoreSourcesDialog", "OpenSourcePage").Parent!, 2, "Auto,*,Auto");
            Column(Control("MoviePilotResourceFilterDialog", "ClearGroup"), 3, "Auto,*,Auto,Auto");
            Row(Control("MoviePilotSearchDialog", "SearchDialogContent"), 1, "Auto,*,Auto");
            Row(Control("MoviePilotSearchPanel", "Results"), 3, "Auto,Auto,Auto,*");
            Column(Control("MoviePilotSearchPanel", "ReviewMovieSubscription"), 2, "Auto,Auto,Auto,*");
            var rating = Control("MoviePilotSearchPanel", "MediaPoster").Descendants()
                .Single(e => e.Attribute("Text")?.Value == "{x:Bind RatingText}");
            Column(rating.Parent!, 1, "*,Auto");
        });

        Test("弹窗表面：共享原生模板、底栏面色、EgCard 圆角与紧凑行动键", () =>
        {
            var style = Styles().Single(element => element.Attribute(Xaml + "Key")?.Value == SurfaceStyle);
            Assert.Equal("ContentDialog", style.Attribute("TargetType")?.Value);
            Assert.Equal("{StaticResource DefaultContentDialogStyle}", style.Attribute("BasedOn")?.Value,
                "基础样式不接框架那一条就没有 ControlTemplate");

            var setters = Setters(style);
            foreach (var (property, expected) in SurfaceSetters)
                Assert.Equal(expected, setters.GetValueOrDefault(property), property);
            Assert.False(style.Descendants().Any(element => element.Name.LocalName == "ControlTemplate"),
                "共享表面应继承原生模板");
            Assert.False(setters.ContainsKey("TitleTemplate"), "标题应使用原生的 20 DIP 半粗样式和换行行为");

            foreach (var (key, expected) in new[]
            {
                ("EgPanelPadding", "24"), ("ContentDialogTitleMargin", "0,0,0,12"),
                ("ContentDialogCommandSpaceMargin", "0,24,0,0")
            })
            {
                var resource = style.Document!.Root!.Elements().Single(element => element.Attribute(Xaml + "Key")?.Value == key);
                Assert.Equal("Thickness", resource.Name.LocalName);
                Assert.Equal(expected, resource.Value, key);
            }
            var order = style.Document!.Root!.Elements().ToArray();
            var padding = order.Single(element => element.Attribute(Xaml + "Key")?.Value == "ContentDialogPadding");
            Assert.Equal("StaticResource", padding.Name.LocalName);
            Assert.Equal("EgPanelPadding", (string?)padding.Attribute("ResourceKey"));
            foreach (var key in new[] { "EgDialogPrimaryButtonStyle", "EgDialogSecondaryButtonStyle", "EgCardBorderThickness", "EgCardCornerRadius" })
                Assert.True(Array.IndexOf(order, order.Single(element => element.Attribute(Xaml + "Key")?.Value == key))
                    < Array.IndexOf(order, style), key + " 必须在引用它的共享表面之前声明");
            var title = Styles().Single(element => element.Attribute(Xaml + "Key")?.Value == "EgDialogTitleStyle");
            Assert.Equal("{StaticResource EgSectionTitleStyle}", title.Attribute("BasedOn")?.Value);
            Assert.Equal("{StaticResource EgUiFontFamily}", Setters(title).GetValueOrDefault("FontFamily"));
            Assert.False(Setters(title).ContainsKey("FontSize"), "弹窗标题应沿用现有 20 DIP 字号刻度");
        });

        Test("详情更多弹窗：操作按钮用紧凑圆角，媒体缩略图和日期输入各保留自己的形状", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var styles = XDocument.Load(Path.Combine(views, "..", "Theme", "Styles.xaml"));
            Assert.NotNull(styles.Descendants().SingleOrDefault(element => element.Name.LocalName == "CornerRadius"
                && element.Attribute(Xaml + "Key")?.Value == "ControlCornerRadius"));

            // 识别弹窗那一颗不再在这里写本地圆角：2026-11-28 起它和整排行动键一起接 EgDialog*ButtonStyle，
            // 圆角由那两条样式给，见下一条「识别弹窗：行动键与底部取消同形」。
            foreach (var (file, buttonName) in new[]
            {
                ("CoverDialog.xaml", "RefreshArtworkButton"), ("CoverPickerDialog.xaml", "UploadArtworkButton"),
                ("FnNasSubtitleDialog.xaml", "SearchButton"),
                ("MetadataListEditor.xaml", "ApplyEntryButton"), ("MoviePilotReorganizeDialog.xaml", "DismissReorganize"),
                ("SubtitleDialog.xaml", "HeaderCloseButton")
            })
            {
                var view = XDocument.Load(Path.Combine(views, file));
                var button = view.Descendants().Single(element => element.Name.LocalName == "Button"
                    && element.Attribute(Xaml + "Name")?.Value == buttonName);
                var role = buttonName switch
                {
                    "DismissReorganize" or "HeaderCloseButton" => "EgPanelCloseButtonStyle",
                    "SearchButton" or "ApplyEntryButton" => "EgDialogPrimaryButtonStyle",
                    _ => "EgDialogSecondaryButtonStyle"
                };
                Assert.Equal("{StaticResource " + role + "}", (string?)button.Attribute("Style"), file + "/" + buttonName);
                Assert.True(button.Attribute("CornerRadius") is null);
                var setters = Setters(styles.Descendants().Single(e => (string?)e.Attribute(Xaml + "Key") == role));
                if (role == "EgPanelCloseButtonStyle")
                {
                    Assert.Equal("{StaticResource EgSpace2XL}", setters["Height"]);
                    Assert.Equal(setters["Height"], setters["Width"]);
                }
                else Assert.Equal("{ThemeResource ControlCornerRadius}", setters["CornerRadius"]);
            }

            var cover = XDocument.Load(Path.Combine(views, "CoverDialog.xaml"));
            var tiles = cover.Descendants().Where(element => element.Name.LocalName == "Button")
                .Where(button => button.Attribute("Style")?.Value == "{StaticResource EgArtworkTileStyle}").ToArray();
            Assert.Equal(2, tiles.Length);
            Assert.True(tiles.All(tile => tile.Attribute("CornerRadius") is null), "封面卡沿用封面圆角");

            var editor = XDocument.Load(Path.Combine(views, "EmbyMetadataDialog.xaml"));
            var dateInputs = editor.Descendants().Where(element => element.Name.LocalName is "CalendarDatePicker" or "TimePicker").ToArray();
            Assert.Equal(3, dateInputs.Length);
            foreach (var input in dateInputs)
            {
                Assert.True(input.Attribute("CornerRadius") is null);
                var key = "EgPanel" + input.Name.LocalName + "Style";
                var shared = styles.Descendants().Single(e => (string?)e.Attribute(Xaml + "Key") == key);
                Assert.Equal("{StaticResource EgSearchCornerRadius}", Setters(shared)["CornerRadius"]);
            }
        });

        Test("菜单与浮出层：深浅字典都是实心面色和主题边线，弹窗不再上亚克力", () =>
        {
            var palette = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "Palette.xaml"));
            foreach (var key in new[] { "Dark", "Light" })
            {
                var entries = palette.Descendants().Single(element => element.Name.LocalName == "ResourceDictionary"
                    && element.Attribute(Xaml + "Key")?.Value == key);
                Assert.False(entries.Elements().Any(element => element.Attribute(Xaml + "Key")?.Value == "EgDialogGlassBrush"),
                    "弹窗表面又用上了亚克力");
                foreach (var menuKey in new[] { "MenuFlyoutPresenterBackground", "FlyoutPresenterBackground" })
                    Assert.Equal("EgSurfaceBrush", entries.Elements().Single(element =>
                        element.Attribute(Xaml + "Key")?.Value == menuKey).Attribute("ResourceKey")?.Value);
                foreach (var borderKey in new[] { "MenuFlyoutPresenterBorderBrush", "FlyoutPresenterBorderBrush" })
                    Assert.Equal("EgBorderBrush", entries.Elements().Single(element =>
                        element.Attribute(Xaml + "Key")?.Value == borderKey).Attribute("ResourceKey")?.Value);
            }
            var contrast = palette.Descendants().Single(element => element.Name.LocalName == "ResourceDictionary"
                && element.Attribute(Xaml + "Key")?.Value == "HighContrast");
            Assert.False(contrast.Elements().Any(element => element.Attribute(Xaml + "Key")?.Value == "EgDialogGlassBrush"),
                "高对比度里还留着一张弹窗玻璃");
        });

        Test("弹窗表面：海报菜单子窗避让标题栏，所有派生类型沿完整继承链接入共同表面", () =>
        {
            var styles = Styles();
            var byKey = styles.Where(element => element.Attribute(Xaml + "Key") is not null)
                .ToDictionary(element => element.Attribute(Xaml + "Key")!.Value, element => element);
            var library = byKey[LibraryStyle];
            Assert.Equal("{StaticResource " + SurfaceStyle + "}", library.Attribute("BasedOn")?.Value);
            Assert.Equal(0, Setters(library).Count, "兼容键不得留下独立表面覆盖");
            var poster = byKey[PosterStyle];
            Assert.Equal("{StaticResource " + SurfaceStyle + "}", poster.Attribute("BasedOn")?.Value);
            Assert.Equal(1, Setters(poster).Count, "海报弹窗只增加标题栏避让，禁止独立表面覆盖");
            Assert.Equal("{StaticResource EgSpaceM}", Setters(poster)["local:DialogBounds.TitleBarGap"]);
            Assert.False(Setters(byKey[SurfaceStyle]).ContainsKey("local:DialogBounds.TitleBarGap"));
            var rooted = styles.Where(element => element.Attribute(Xaml + "Key") is null)
                .ToDictionary(element => element.Attribute("TargetType")?.Value ?? "", element => element);
            Assert.True(CarriesSurface(rooted["ContentDialog"], byKey), "普通动态弹窗没有完整继承共同表面");
            var subclasses = DialogTypes(Path.Combine(Root(), "src", "Momoka.Shell"));
            Assert.True(subclasses.Length >= 15);
            foreach (var type in subclasses)
            {
                Assert.True(rooted.TryGetValue("local:" + type, out var style), type + " 缺少精确类型的隐式样式");
                Assert.True(CarriesSurface(style!, byKey), type + " 的表面或按钮样式偏离共享继承链");
                var target = type is "NotificationEditDialog" or "NotificationServicePicker" ? SurfaceStyle : PosterStyle;
                Assert.Equal("{StaticResource " + target + "}", style!.Attribute("BasedOn")?.Value, type);
            }
        });

        Test("海报弹窗：动态入口按范围避让标题栏，播放与账户确认不随同改动", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            string Read(string file) => File.ReadAllText(Path.Combine(views, file + ".cs"));
            foreach (var file in new[] { "FnNasAdminDialogs", "ItemCommands.FnNas", "JellyfinMediaInfoDialog", "LibraryBatchDialogs",
                "MoviePilotSearchDiagnosticsDialog", "MoviePilotSubscriptionActions", "MoviePilotSubscriptionEditor.xaml",
                "MoviePilotSubtitlePathDialog", "PlexMenuDialogs", "YouTubePlayerDialog" })
            {
                var source = Read(file);
                Assert.Equal(file == "PlexMenuDialogs" ? 2 : 1, Regex.Matches(source, PosterStyle).Count, file);
            }
            foreach (var file in new[] { "MediaInfoDialog", "PlayerPage.Queue", "PlayerPage.QueueManagement", "ShellPage.PlayerDialogs", "YouTubeLoginDialog" })
                Assert.DoesNotContain(PosterStyle, Read(file));
            foreach (var file in new[] { "LibraryPage", "MoviePilotSubscriptionPage", "MoviePilotSubscriptionPosterWallView",
                "MoviePilotSubscriptionsPage", "MoviePilotSubscriptionsView", "MoviePilotSubscriptionWallView" })
                Assert.Contains("ConfirmDialog.ForLibrary(this, dialog => MoviePilotDialog.ShowAsync(", Read(file + ".xaml"));
            Assert.Contains(PosterStyle, Read("ConfirmDialog"));
            var host = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Windowing", "HostWindow.DialogFront.cs"));
            foreach (var selector in new[] { "host.UsesCustomTitleBar", "!host.PlaybackTitleBar",
                "!host.PlayerLayer", "!host.Fullscreen", "ReferenceEquals(host.Content?.XamlRoot, root)", "return TitleBarHeight;" })
                Assert.Contains(selector, host);
            Assert.DoesNotContain("BrowseTitleBarHidden", host);
            Assert.Contains("DialogBounds.Insets(", Read("MoviePilotSearchDialog.xaml"));
            Assert.Contains("margin.Top - margin.Bottom", Read("CoverDialog.xaml"));
            foreach (var token in new[] { "EgSpaceL", "EgSpaceS" }) Assert.Contains(token, Read("YouTubePlayerDialog"));
        });

        Test("弹窗表面：深浅和高对比正文、底栏、文字与边线采用共同主题角色", () =>
        {
            var palette = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "Palette.xaml"));
            foreach (var theme in new[] { "Dark", "Light", "HighContrast" })
            {
                var dictionary = palette.Descendants().Single(element => element.Name.LocalName == "ResourceDictionary"
                    && element.Attribute(Xaml + "Key")?.Value == theme);
                foreach (var (key, expected) in new[]
                {
                    ("ContentDialogTopOverlay", "EgSurfaceBrush"), ("ContentDialogBackground", "EgSurfaceBrush"),
                    ("ContentDialogForeground", "EgTextBrush"), ("ContentDialogBorderBrush", "EgCardStrokeBrush"),
                    ("ContentDialogSeparatorBorderBrush", "EgCardStrokeBrush")
                })
                {
                    var alias = dictionary.Elements().Single(element => element.Attribute(Xaml + "Key")?.Value == key);
                    Assert.Equal("StaticResource", alias.Name.LocalName, theme + "/" + key);
                    Assert.Equal(expected, alias.Attribute("ResourceKey")?.Value, theme + "/" + key);
                    var brush = dictionary.Elements().Single(element => element.Attribute(Xaml + "Key")?.Value == expected);
                    Assert.Equal("SolidColorBrush", brush.Name.LocalName, theme + "/" + expected);
                    Assert.True(dictionary.Elements().TakeWhile(element => !ReferenceEquals(element, alias)).Contains(brush),
                        theme + "/" + key + " 的别名目标必须先声明");
                }
            }
        });

        Test("弹窗表面：本地资源不覆盖公共顶盖、留白与标题间距", () =>
        {
            var folder = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            foreach (var file in Directory.GetFiles(folder, "*.xaml", SearchOption.AllDirectories))
            {
                var doc = XDocument.Load(file);
                foreach (var element in doc.Descendants())
                    Assert.False(ChromeResources.Contains(element.Attribute(Xaml + "Key")?.Value, StringComparer.Ordinal),
                        Path.GetFileName(file) + " 覆盖了共享弹窗资源 " + element.Attribute(Xaml + "Key")?.Value);
            }
            foreach (var file in Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                var source = File.ReadAllText(file);
                foreach (var key in ChromeResources)
                    Assert.False(source.Contains("[\"" + key + "\"]", StringComparison.Ordinal),
                        Path.GetFileName(file) + " 在代码中覆盖共享弹窗资源 " + key);
            }
        });

        Test("媒体库弹窗：筛选和库设置使用共同正文与圆角刻度", () =>
        {
            var panel = Styles().Single(style => style.Attribute(Xaml + "Key")?.Value == "EgLibraryPanelSurfaceStyle");
            Assert.Equal("{StaticResource EgPanelSurfaceStyle}", panel.Attribute("BasedOn")?.Value);
            Assert.Equal("{ThemeResource EgBorderBrush}", Setters(panel)["BorderBrush"]);
            var frame = Setters(Styles().Single(style => style.Attribute(Xaml + "Key")?.Value == "EgPanelSurfaceStyle"));
            Assert.Equal("{ThemeResource EgSurfaceBrush}", frame["Background"]);
            Assert.Equal("{StaticResource EgCardBorderThickness}", frame["BorderThickness"]);
            Assert.Equal("{StaticResource EgCardCornerRadius}", frame["CornerRadius"]);
            foreach (var file in new[] { "FilterPanel.xaml", "LibrarySettingsPanel.xaml" })
            {
                var surface = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", file)).Descendants()
                    .Single(element => element.Attribute(Xaml + "Name")?.Value == "LibraryDialogSurface");
                Assert.Equal("{StaticResource EgLibraryPanelSurfaceStyle}", surface.Attribute("Style")?.Value);
                Assert.False(surface.Attributes().Any(a => a.Name.LocalName is "Background" or "CornerRadius" or "BorderThickness" or "BorderBrush"));
            }
        });

        Test("元数据链接与图标同高同宽，飞牛和 Emby 字幕删除面复用确认卡片，时间选择器只画一层底", () =>
        {
            var styles = Styles().Where(style => style.Attribute(Xaml + "Key") is not null)
                .ToDictionary(style => style.Attribute(Xaml + "Key")!.Value, Setters);
            var folder = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            foreach (var key in new[] { "Width", "Height", "Padding", "CornerRadius", "HorizontalContentAlignment", "VerticalContentAlignment" })
                Assert.Equal(styles["EgPanelIconButtonStyle"][key], styles["EgPanelIconLinkStyle"][key]);
            Assert.Contains("EgPanelIconLinkStyle", File.ReadAllText(Path.Combine(folder, "EmbyMetadataDialog.xaml.cs")));
            foreach (var (name, part) in new[] { ("FnNasSubtitleDialog.xaml", "DeleteConfirmation"),
                ("SubtitleDialog.xaml", "DeleteConfirmation"), ("MoviePilotReorganizeDialog.xaml", "ConfirmationPanel") })
            {
                var card = XDocument.Load(Path.Combine(folder, name)).Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == part);
                Assert.Equal("{StaticResource EgPanelConfirmationStyle}", (string?)card.Attribute("Style"));
                foreach (var key in new[] { "BorderBrush", "BorderThickness", "Background", "CornerRadius", "Padding" })
                    Assert.True(styles["EgPanelConfirmationStyle"].ContainsKey(key) && card.Attribute(key) is null, name + key);
            }
            var controls = File.ReadAllText(Path.Combine(folder, "DialogControls.cs"));
            Assert.Contains("VisualTreeHelper.GetParent(face)", controls);
            Assert.Contains(".Background = null", controls);
            var probe = File.ReadAllText(Path.Combine(folder, "..", "ShellNavigationProbe.DialogControls.cs"));
            Assert.Contains("VisualTreeHelper.GetParent(presenter)", probe);
            Assert.Contains("EgPanelConfirmationStyle", probe);
        });

        Test("Emby元数据图标按钮：锁定和日期小格不继承文字按钮内边距", () =>
        {
            var folder = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var roles = new List<string>();
            foreach (var file in new[] { "EmbyMetadataDialog.xaml", "MetadataListEditor.xaml" })
            {
                var buttons = XDocument.Load(Path.Combine(folder, file)).Descendants()
                    .Where(element => element.Name.LocalName is "ToggleButton" or "Button"
                        && element.Attribute("Style")?.Value is "{StaticResource EgPanelLockStyle}" or "{StaticResource EgPanelIconButtonStyle}").ToArray();
                foreach (var button in buttons)
                {
                    var role = button.Name.LocalName == "Button" ? "EgPanelIconButtonStyle" : "EgPanelLockStyle";
                    Assert.Equal("{StaticResource " + role + "}", (string?)button.Attribute("Style"));
                    foreach (var key in new[] { "Padding", "Width", "Height", "CornerRadius" })
                        Assert.True(button.Attribute(key) is null, file + "/" + key);
                    var props = Setters(Styles().Single(style => (string?)style.Attribute(Xaml + "Key") == role));
                    Assert.Equal("0", props["Padding"]);
                    Assert.Equal("{StaticResource EgSpace2XL}", props["Width"]);
                    Assert.Equal("{StaticResource EgPickerRowHeight}", props["Height"]);
                    Assert.Equal("{StaticResource EgSmallSurfaceCornerRadius}", props["CornerRadius"]);
                    Assert.Equal("Center", props["HorizontalContentAlignment"]);
                    Assert.Equal("Center", props["VerticalContentAlignment"]);
                    Assert.True(button.Elements().Any(element => element.Name.LocalName == "FontIcon"));
                    roles.Add(button.Attribute(Xaml + "Name")!.Value);
                }
            }
            var expected = new[] { "NameLock", "SortNameLock", "CommunityRatingLock", "OverviewLock", "OfficialRatingLock",
                "OriginalTitleLock", "CriticRatingLock", "LockToggle", "PickCreatedDateButton", "EditEntry", "RemoveEntry" };
            Assert.True(expected.Order().SequenceEqual(roles.Order()), "七个字段锁、列表锁、加入日期、编辑和移除按钮均须覆盖");
        });

        Test("元数据仅在用户操作字段或列表锁时回弹，最后一条移除后显示空态", () =>
        {
            var folder = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var editor = XDocument.Load(Path.Combine(folder, "EmbyMetadataDialog.xaml"));
            var locks = editor.Descendants().Where(e => e.Name.LocalName == "ToggleButton").ToArray();
            Assert.Equal(7, locks.Length);
            Assert.Equal(4, editor.Descendants().Count(e => e.Name.LocalName == "MetadataListEditor"));
            var lists = XDocument.Load(Path.Combine(folder, "MetadataListEditor.xaml"));
            var empty = lists.Descendants().Single(e => e.Attribute(Xaml + "Name")?.Value == "EmptyText");
            Assert.Equal("True", empty.Attribute(XName.Get("VisibilityReveal.IsEnabled", "using:Momoka.Shell.Views"))?.Value);
            foreach (var (file, button) in new[] { ("EmbyMetadataDialog", "toggle"), ("MetadataListEditor", "LockToggle") })
            {
                var code = File.ReadAllText(Path.Combine(folder, file + ".xaml.cs"));
                Assert.Contains(button + ".Click += GlyphPulse.OnIconClick;", code);
                Assert.False(code.Contains("GlyphPulse.Play(", StringComparison.Ordinal));
            }
        });

        Test("媒体库弹窗：编辑子浮层使用共同正文面色与圆角", () =>
        {
            var style = Styles().Single(element => element.Attribute(Xaml + "Key")?.Value == "EgLibraryFlyoutSurfaceStyle");
            Assert.Equal("FlyoutPresenter", style.Attribute("TargetType")?.Value);
            Assert.Equal("{ThemeResource EgSurfaceBrush}", Setters(style).GetValueOrDefault("Background"));
            Assert.Equal("{StaticResource EgCardCornerRadius}", Setters(style).GetValueOrDefault("CornerRadius"));
            foreach (var file in new[] { "EmbyMetadataDialog.xaml", "MetadataListEditor.xaml" })
                foreach (var flyout in XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", file)).Descendants()
                    .Where(element => element.Name.LocalName == "Flyout"))
                    Assert.Equal("{StaticResource EgLibraryFlyoutSurfaceStyle}", flyout.Attribute("FlyoutPresenterStyle")?.Value);
        });

        Test("弹窗表面：库确认入口沿用统一表面，所有 XAML 根不得覆盖公共表面或按钮", () =>
        {
            var folder = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            foreach (var file in new[] { "ItemCommands.Server.cs", "ItemCommands.FnNas.cs" })
                Assert.Contains("ConfirmDialog.ForLibrary(owner)", File.ReadAllText(Path.Combine(folder, file)));
            var confirm = File.ReadAllText(Path.Combine(folder, "ConfirmDialog.cs"));
            Assert.Contains("EgDialogSurfaceStyle", confirm);
            Assert.False(confirm.Contains("LayerFillColorDefaultBrush", StringComparison.Ordinal));

            var dialogs = Directory.GetFiles(folder, "*.xaml")
                .Select(file => (File: file, Root: XDocument.Load(file).Root))
                .Where(entry => entry.Root?.Name.LocalName == "ContentDialog").ToArray();
            Assert.True(dialogs.Length >= 15, $"只找到 {dialogs.Length} 张 ContentDialog，弹窗清单不完整");
            foreach (var (file, root) in dialogs)
                foreach (var property in SurfaceSetters.Keys.Where(property => !property.Contains(':')))
                    Assert.True(root!.Attribute(property) is null,
                        Path.GetFileName(file) + " 在根上覆盖了共享 " + property);
        });

        Test("编辑订阅弹窗：底部三颗键同形，4 DIP 圆角与系统弹窗同高", () =>
        {
            var styles = Styles();
            var primary = styles.Single(style => style.Attribute(Xaml + "Key")?.Value == "EgDialogPrimaryButtonStyle");
            Assert.Equal("Button", primary.Attribute("TargetType")?.Value);
            Assert.Equal("{StaticResource EgPrimaryButtonStyle}", primary.Attribute("BasedOn")?.Value);
            var primarySetters = Setters(primary);
            Assert.Equal("{ThemeResource ControlCornerRadius}", primarySetters.GetValueOrDefault("CornerRadius"));

            var secondary = styles.Single(style => style.Attribute(Xaml + "Key")?.Value == "EgDialogSecondaryButtonStyle");
            Assert.Equal("Button", secondary.Attribute("TargetType")?.Value);
            Assert.Equal("{StaticResource DefaultButtonStyle}", secondary.Attribute("BasedOn")?.Value);
            var setters = Setters(secondary);
            Assert.Equal("{ThemeResource ControlCornerRadius}", setters.GetValueOrDefault("CornerRadius"));

            var resources = primary.Document!.Root!.Elements();
            Assert.Equal("32", resources.Single(e => (string?)e.Attribute(Xaml + "Key") == "EgPickerRowHeight").Value);
            Assert.Equal("11,5,11,6", resources.Single(e => (string?)e.Attribute(Xaml + "Key") == "EgDialogButtonPadding").Value);
            Assert.Equal("{StaticResource EgPickerRowHeight}", setters["MinHeight"]);
            Assert.Equal(setters["MinHeight"], primarySetters["MinHeight"]);
            Assert.Equal("{StaticResource EgDialogButtonPadding}", setters["Padding"]);
            Assert.Equal(primarySetters.GetValueOrDefault("Padding"), setters.GetValueOrDefault("Padding"), "主次键内边距不一致");

            var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionEditor.xaml.cs"));
            Assert.Contains("""dialog.SecondaryButtonStyle = (Style)Application.Current.Resources["EgDialogDangerButtonStyle"]""", source);
            Assert.False(source.Contains("\"EgPrimaryButtonStyle\"", StringComparison.Ordinal), "编辑订阅的主键又接回胶囊");
        });

        foreach (var (key, parent, brush) in new[] { ("EgDialogDangerButtonStyle", "EgDialogSecondaryButtonStyle", "EgPanelDangerActionTextBrush"),
            ("EgPanelDangerLinkStyle", "EgPanelLinkButtonStyle", "EgPanelDangerTextBrush") })
            Test($"{key} 只改前景，危险色写入背景或描边时拒绝", () =>
            {
                var style = Styles().Single(e => (string?)e.Attribute(Xaml + "Key") == key);
                CheckDanger(style);
                foreach (var property in new[] { "Background", "BorderBrush" })
                {
                    var broken = new XElement(style);
                    broken.Elements().Single().SetAttributeValue("Property", property);
                    Assert.Throws<AssertionException>(() => CheckDanger(broken), property);
                }

                var old = new XElement(style);
                old.Elements().Single().SetAttributeValue("Value", "{ThemeResource EgDangerBrush}");
                Assert.Throws<AssertionException>(() => CheckDanger(old), key);

                void CheckDanger(XElement danger)
                {
                    Assert.Equal("Button", (string?)danger.Attribute("TargetType"));
                    Assert.Equal("{StaticResource " + parent + "}", (string?)danger.Attribute("BasedOn"));
                    var setters = Setters(danger);
                    Assert.Equal(1, setters.Count, key);
                    Assert.Equal("{ThemeResource " + brush + "}", setters.GetValueOrDefault("Foreground"), key);
                }
            });

        Test("移除确认、字幕删除与清除筛选使用对应的危险操作样式，不覆盖前景", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            foreach (var (view, handler) in new[] { ("FnNasLibraryFilesDialog", "OnConfirmDelete"),
                ("FnNasManageEpisodesDialog", "OnConfirmDelete"), ("FnNasSubtitleDialog", "OnConfirmDelete"),
                ("SubtitleDialog", "OnConfirmDelete"), ("MoviePilotSubscriptionEditor", "OnConfirmRemove") })
            {
                var dialog = XElement.Load(Path.Combine(views, view + ".xaml"));
                CheckButton(dialog.Descendants().Single(e => (string?)e.Attribute("Click") == handler), "EgDialogDangerButtonStyle");
            }
            var filter = XElement.Load(Path.Combine(views, "MoviePilotResourceFilterDialog.xaml"));
            foreach (var name in new[] { "ClearGroup", "ResetAdvancedFilters" })
                CheckButton(filter.Descendants().Single(e => (string?)e.Attribute(Xaml + "Name") == name), "EgPanelDangerLinkStyle");
            Assert.Contains("""PrimaryButtonStyle = (Style)Application.Current.Resources["EgDialogDangerButtonStyle"]""",
                File.ReadAllText(Path.Combine(views, "ItemCommands.FnNas.cs")));

            static void CheckButton(XElement button, string key)
            {
                Assert.Equal("Button", button.Name.LocalName);
                Assert.Equal("{StaticResource " + key + "}", (string?)button.Attribute("Style"));
                Assert.Null(button.Attribute("Foreground"));
            }
        });

        Test("识别弹窗：底栏只有系统那几颗、填条件那一段只有「搜索」和「关闭」，表里不再有移除识别", () =>
        {
            var folder = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var dialog = XDocument.Load(Path.Combine(folder, "IdentifyDialog.xaml"));

            // 2026-12-05 用户令：底栏去掉「移除识别」，只留「搜索」和「关闭」（那件事在详情「更多」菜单上有自己的一条）。
            // 行动键交给系统弹窗自己的底栏，位置、尺寸和「关闭」天生同排同高；
            // 谁在这张表里又摆一行自己的按钮，或者给底栏另设样式，就又长出第二套形状。
            Assert.Equal("OnPrimaryButtonClick", dialog.Root!.Attribute("PrimaryButtonClick")?.Value);
            Assert.Equal("OnSecondaryButtonClick", dialog.Root!.Attribute("SecondaryButtonClick")?.Value);
            foreach (var property in new[] { "PrimaryButtonStyle", "SecondaryButtonStyle", "CloseButtonStyle" })
                Assert.True(dialog.Root!.Attribute(property) is null, $"识别弹窗给底栏另设了 {property}，形状就不再跟「关闭」一致");

            foreach (var name in new[]
            {
                "SearchButton", "RemoveButton", "ConfirmRemoveButton", "CancelRemoveButton",
                "ApplyButton", "BackToFormButton", "BackToResultsButton", "ConfirmArea", "ConfirmText"
            })
                Assert.True(dialog.Descendants().All(element => element.Attribute(Xaml + "Name")?.Value != name),
                    $"IdentifyDialog 又摆了一颗自己的 {name}");

            var source = File.ReadAllText(Path.Combine(folder, "IdentifyDialog.xaml.cs"));
            foreach (var removed in new[] { "AskRemove", "ConfirmRemoveAsync", "Stage.Confirm", "RemovePrompt", "_remove" })
                Assert.DoesNotContain(removed, source, $"识别表里又出现了移除识别那条路径的 {removed}");
            // 标识符那几格照网页端摆三家，服务器答空也照样有（ItemIdentify.Fields 在 Core 里有自己的用例）。
            Assert.Contains("ItemIdentify.Fields(", source);
            Assert.Contains("ProviderFields", source);

            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.JellyfinDialogs.cs"));
            Assert.Contains("await RequireIdentifyFooterAsync(identify)", probe);
            Assert.DoesNotContain("Get<Button>(identify, \"SecondaryButton\")", probe);
            Assert.Contains("new ButtonAutomationPeer(supported ? poster : textChoice).Invoke()", probe);
            Assert.Contains("await UntilAsync(() => applied == 1)", probe);

            // 底栏的字按段换（见 IdentifyDialog.ShowStage），所以它们在代码里翻译，英语界面靠这份字典；
            // 关闭键那一句走 resw。少一条，英文界面那一段就会冒出中文。
            var english = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Localization", "ShellEnglish.json"));
            foreach (var label in new[] { "搜索", "识别", "返回搜索条件", "返回搜索结果" })
                Assert.Contains("\"" + label + "\":", english, "ShellEnglish.json 缺底栏那一句「" + label + "」");
            Assert.DoesNotContain("\"取消移除\":", english, "识别表里已经不再有「取消移除」那一段");
            foreach (var (language, expected) in new[] { ("zh-Hans", "关闭"), ("en-US", "Close") })
            {
                var resw = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Strings", language, "Resources.resw"));
                var close = resw.Descendants("data").Single(element => (string?)element.Attribute("name")
                    == "IdentifyDialog_ContentDialog1.CloseButtonText");
                Assert.Equal(expected, (string?)close.Element("value"), language + " 的识别弹窗关闭键");
            }
        });

        Test("弹窗表面：每张表都接上「点外面关闭」，新增的也不例外", () =>
        {
            var styles = Styles();
            var byKey = styles.Where(style => style.Attribute(Xaml + "Key") is not null)
                .ToDictionary(style => style.Attribute(Xaml + "Key")!.Value, style => style);
            var rooted = styles.Where(style => style.Attribute(Xaml + "Key") is null)
                .ToDictionary(style => style.Attribute("TargetType")?.Value ?? "", style => style);

            Assert.Equal("True", Setters(byKey[SurfaceStyle]).GetValueOrDefault("local:DialogDismiss.ClosesOnOutsideClick"),
                "共享基础样式没有打开点外面关闭，派生出来的表一个都不会有");

            // 隐式样式按类型精确匹配，所以「所有弹窗」这句话只能靠每张表各接一行来落实；
            // 这里按源码里的派生类清单逐个数，新增一张表却忘了接样式就在这儿红。
            var folder = Path.Combine(Root(), "src", "Momoka.Shell");
            var subclasses = DialogTypes(folder);
            Assert.True(subclasses.Length >= 15, $"只找到 {subclasses.Length} 张 ContentDialog，弹窗清单不完整");
            Assert.True(CarriesOutsideClick(rooted["ContentDialog"], byKey), "代码创建的普通弹窗不能漏掉");
            foreach (var type in subclasses)
            {
                Assert.True(rooted.TryGetValue("local:" + type, out var style), $"{type} 没有自己的弹窗样式行");
                Assert.True(CarriesOutsideClick(style!, byKey), $"{type} 的弹窗样式没有接上「点外面关闭」");
            }
            foreach (var file in Directory.GetFiles(folder, "*.xaml", SearchOption.AllDirectories))
            {
                if (Generated(file)) continue;
                var doc = XDocument.Load(file);
                foreach (var attribute in doc.Descendants().Attributes().Where(a => a.Name.LocalName == "DialogDismiss.ClosesOnOutsideClick"))
                    Assert.True(attribute.Value.Equals("True", StringComparison.OrdinalIgnoreCase), $"{file} 用本地值绕过点外关闭");
                if (doc.Root?.Name.LocalName != "ContentDialog") continue;
                var localStyle = doc.Root.Attribute("Style")?.Value;
                if (localStyle is not null)
                {
                    var key = ResourceKey(localStyle);
                    Assert.True(key is not null && byKey.TryGetValue(key, out var style) && CarriesOutsideClick(style, byKey),
                        $"{file} 的本地 Style 没有继承点外关闭");
                }
                Assert.False(doc.Root.Elements().Any(e => e.Name.LocalName == "ContentDialog.Style"), $"{file} 不应内联替换弹窗样式");
            }

            // 探针能走几何判定与 Hide，按下的接线只有源码看得见。框架把遮罩搬进了另一个 Popup，
            // 只挂在弹窗本体上会漏掉那一层（2026-10-30 实测点遮罩不关），所以这里连遮罩一起钉住；
            // 用 Unloaded 退订会在 Opened 后两毫秒把刚接上的处理器摘掉（同一天实测），一并钉住。
            var dismiss = File.ReadAllText(Path.Combine(folder, "Views", "DialogDismiss.cs"));
            Assert.Contains("GetOpenPopupsForXamlRoot", dismiss);
            Assert.Contains("SmokeLayerBackground", dismiss);
            Assert.Contains("AddHandler(UIElement.PointerPressedEvent, _pressed, handledEventsToo: true)", dismiss);
            Assert.Contains("ReferenceEquals(sender, _overlay)", dismiss);
            Assert.Contains("dialog.Loaded += OnLoaded", dismiss);
            Assert.Contains("dialog.Closed += OnClosed", dismiss);
            Assert.False(dismiss.Contains("dialog.Unloaded +=", StringComparison.Ordinal), "用 Unloaded 退订会把刚接上的遮罩订阅摘掉");
            Assert.False(dismiss.Contains("dialog.PointerPressed +=", StringComparison.Ordinal), "又退回只挂弹窗本体那条路了");
            Assert.Contains("dialog.Hide()", dismiss);
        });

        Test("取消或返回作为默认键时，非默认主键不能再重复强调，危险样式与切回主键不受影响", () =>
        {
            var footer = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "DialogFooter.cs"));
            Assert.Contains("ContentDialogButton.Close or ContentDialogButton.Secondary", footer);
            Assert.Contains("ContentDialog.DefaultButtonProperty", footer);
            Assert.Contains("ContentDialog.PrimaryButtonStyleProperty", footer);
            Assert.Contains("dialog.PrimaryButtonStyle ==", footer);
            Assert.Contains("EgDialogSecondaryButtonStyle", footer);
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.DialogControls.cs"));
            Assert.Contains("RequireSingleDefaultAction(", probe);
            Assert.Contains("EgDialogDangerButtonStyle", probe);
        });

        Test("弹窗底栏：默认键被框架换掉样式后仍与另两颗同高、同内边距、主键仍半粗", () =>
        {
            var styles = Styles();
            var byKey = styles.Where(element => element.Attribute(Xaml + "Key") is not null)
                .ToDictionary(element => element.Attribute(Xaml + "Key")!.Value, element => element);
            Assert.Equal("True", Setters(byKey[SurfaceStyle]).GetValueOrDefault(FooterGeometryProperty),
                "共享基础样式没有打开底栏几何钉住，默认键会矮 1 DIP 并整体下移");

            // 框架那条 PrimaryAsDefaultButton / SecondaryAsDefaultButton / CloseAsDefaultButton 走动画值，
            // 本地 Style 压不住；只能把共享样式声明过的几何按本地值写回模板部件。渲染结果由 metadata 探针量。
            var footer = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "DialogFooter.cs"));
            Assert.Contains("button.MinHeight = height;", footer);
            Assert.Contains("button.Padding = padding;", footer);
            Assert.Contains("if (primary) button.FontWeight = FontWeights.SemiBold;", footer);
            Assert.Contains("\"CommandSpace\"", footer, "只许动模板底栏里的那三颗，表自己正文里的同名按钮不碰");
            Assert.Contains("dialog.Opened += OnOpened;", footer);
            Assert.Contains("dialog.Loaded += OnLoaded;", footer);
            Assert.DoesNotContain("dialog.Unloaded +=", footer, "用 Unloaded 退订会把刚接上的处理器摘掉");
            Assert.DoesNotContain("button.Style", footer, "默认键的 Style 由 VisualState 动画值压着，改它无效");

            // 钉住的数必须与那两条样式一致，只改一处会在这里红。
            var primary = Setters(byKey["EgDialogPrimaryButtonStyle"]);
            var secondary = Setters(byKey["EgDialogSecondaryButtonStyle"]);
            Assert.Contains("""var height = (double)Application.Current.Resources["EgPickerRowHeight"];""", footer);
            Assert.Contains("""var padding = (Thickness)Application.Current.Resources["EgDialogButtonPadding"];""", footer);
            Assert.Equal("{StaticResource EgPickerRowHeight}", secondary["MinHeight"]);
            Assert.Equal("{StaticResource EgDialogButtonPadding}", secondary["Padding"]);
            Assert.Equal(primary["MinHeight"], secondary["MinHeight"]);
            Assert.Equal(primary["Padding"], secondary["Padding"]);

            var folder = Path.Combine(Root(), "src", "Momoka.Shell");
            foreach (var file in Directory.GetFiles(folder, "*.xaml", SearchOption.AllDirectories).Where(file => !Generated(file)))
                foreach (var attribute in XDocument.Load(file).Descendants().Attributes()
                    .Where(a => a.Name.LocalName == "DialogFooter.KeepsSharedGeometry"))
                    Assert.True(attribute.Value.Equals("True", StringComparison.OrdinalIgnoreCase), $"{file} 用本地值绕过底栏几何");
            foreach (var file in Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Where(file => !Generated(file)))
            {
                var source = File.ReadAllText(file);
                if (Path.GetFileName(file) != "DialogFooter.cs")
                    Assert.DoesNotContain("SetKeepsSharedGeometry(", source, $"{file} 不应逐窗覆盖共享底栏几何");
            }
        });

        Test("弹窗约定：交互 Popup 必须开启点外关闭，只有动画残影例外", () =>
        {
            var folder = Path.Combine(Root(), "src", "Momoka.Shell");
            foreach (var file in Directory.GetFiles(folder, "*.xaml", SearchOption.AllDirectories).Where(file => !Generated(file)))
            {
                var doc = XDocument.Load(file);
                foreach (var popup in doc.Descendants().Where(e => e.Name.LocalName == "Popup"))
                    Assert.True(PopupAllowsOutsideClick(popup), $"{file} 的交互 Popup 未开启点外关闭");
            }
            foreach (var file in Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Where(file => !Generated(file)))
            {
                var source = File.ReadAllText(file);
                if (Path.GetFileName(file) != "DialogDismiss.cs")
                {
                    Assert.False(source.Contains("SetClosesOnOutsideClick(", StringComparison.Ordinal), $"{file} 不应逐窗覆盖共享关闭行为");
                    Assert.False(source.Contains("ClosesOnOutsideClickProperty,", StringComparison.Ordinal), $"{file} 不应绕过共享附加属性");
                }
                foreach (Match popup in Regex.Matches(source, @"new\s+(?:[\w.]+\.)?Popup\s*\{(?<body>[^}]+)\}", RegexOptions.CultureInvariant))
                    Assert.True(PopupAllowsOutsideClick(popup.Groups["body"].Value), $"{file} 的交互 Popup 未在创建时开启点外关闭");
            }
            Assert.True(PopupAllowsOutsideClick(XElement.Parse("<Popup IsLightDismissEnabled='True'/>")));
            Assert.True(PopupAllowsOutsideClick(XElement.Parse("<Popup IsHitTestVisible='False'/>")));
            Assert.False(PopupAllowsOutsideClick(XElement.Parse("<Popup/>")));
            Assert.False(PopupAllowsOutsideClick(XElement.Parse("<Popup IsLightDismissEnabled='False'/>")));
            Assert.True(PopupAllowsOutsideClick("IsLightDismissEnabled = true,"));
            Assert.True(PopupAllowsOutsideClick("IsHitTestVisible = false,"));
            Assert.False(PopupAllowsOutsideClick("Child = panel,"));
            Assert.False(PopupAllowsOutsideClick("IsLightDismissEnabled = false,"));
        });

        Test("弹窗约定：表面继承链拒绝不同本地值、缺失父级、替换模板与继承环", () =>
        {
            var shared = new XElement("Style", new XAttribute("BasedOn", "{StaticResource DefaultContentDialogStyle}"),
                SurfaceSetters.Select(pair => new XElement("Setter", new XAttribute("Property", pair.Key), new XAttribute("Value", pair.Value))));
            var inherited = XElement.Parse("<Style BasedOn='{StaticResource EgDialogSurfaceStyle}'/>");
            var styles = new Dictionary<string, XElement> { [SurfaceStyle] = shared };
            Assert.True(CarriesSurface(inherited, styles));
            foreach (var property in SurfaceSetters.Keys)
            {
                var overridden = new XElement(inherited);
                overridden.Add(new XElement("Setter", new XAttribute("Property", property), new XAttribute("Value", "different")));
                Assert.False(CarriesSurface(overridden, styles), property);
            }
            var templated = new XElement(inherited);
            templated.Add(new XElement("Setter", new XAttribute("Property", "Template"), new XAttribute("Value", "replacement")));
            Assert.False(CarriesSurface(templated, styles));
            Assert.False(CarriesSurface(XElement.Parse("<Style BasedOn='{StaticResource missing}'/>"), styles));
            styles["a"] = XElement.Parse("<Style BasedOn='{StaticResource b}'/>");
            styles["b"] = XElement.Parse("<Style BasedOn='{StaticResource a}'/>");
            Assert.False(CarriesSurface(styles["a"], styles));
        });

        Test("弹窗约定：继承链本地 False、缺失和环不能被祖先 True 放过", () =>
        {
            var enabled = XElement.Parse("<Style><Setter Property='local:DialogDismiss.ClosesOnOutsideClick' Value='True'/></Style>");
            var disabled = XElement.Parse("<Style BasedOn='{StaticResource enabled}'><Setter Property='local:DialogDismiss.ClosesOnOutsideClick' Value='False'/></Style>");
            var inherit = XElement.Parse("<Style BasedOn='{StaticResource enabled}'/>");
            var missing = XElement.Parse("<Style BasedOn='{StaticResource missing}'/>");
            var a = XElement.Parse("<Style BasedOn='{StaticResource b}'/>");
            var b = XElement.Parse("<Style BasedOn='{StaticResource a}'/>");
            var styles = new Dictionary<string, XElement> { ["enabled"] = enabled, ["a"] = a, ["b"] = b };
            Assert.True(CarriesOutsideClick(enabled, styles));
            Assert.True(CarriesOutsideClick(inherit, styles));
            Assert.False(CarriesOutsideClick(disabled, styles));
            Assert.False(CarriesOutsideClick(missing, styles));
            Assert.False(CarriesOutsideClick(a, styles));
            Assert.False(CarriesOutsideClick(XElement.Parse("<Style/>"), styles));
        });

        Test("弹窗约定：间接派生和全名类型也必须登记，普通控件与继承环排除", () =>
        {
            var source = "class BaseDialog : Microsoft.UI.Xaml.Controls.ContentDialog {} class FutureDialog(string title) : BaseDialog {} class Ordinary : Border {}";
            var bases = Subclass.Matches(source).ToDictionary(m => m.Groups[1].Value, m => new[] { m.Groups[2].Value.Split('.').Last() });
            Assert.True(InheritsDialog("BaseDialog", bases));
            Assert.True(InheritsDialog("FutureDialog", bases));
            Assert.False(InheritsDialog("Ordinary", bases));
            bases["A"] = ["B"];
            bases["B"] = ["A"];
            Assert.False(InheritsDialog("A", bases));
        });
    }

    private static XElement Control(string view, string name) =>
        XElement.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", view + ".xaml"))
            .Descendants().Single(e => e.Attribute(Xaml + "Name")?.Value == name);

    private static void Row(XElement child, int index, string heights) => Cell(child, "Row", "Height", index, heights);

    private static void Column(XElement child, int index, string widths) => Cell(child, "Column", "Width", index, widths);

    private static void Cell(XElement child, string axis, string size, int index, string expected)
    {
        var grid = child.Parent!;
        var property = axis + "Definitions";
        Assert.Equal("Grid", grid.Name.LocalName);
        Assert.Equal(index, (int?)child.Attribute("Grid." + axis) ?? 0);
        var actual = grid.Attribute(property)?.Value
            ?? string.Join(",", grid.Element(grid.Name.Namespace + ("Grid." + property))!.Elements()
                .Select(item => item.Attribute(size)!.Value));
        Assert.Equal(expected, actual, child.Attribute(Xaml + "Name")?.Value ?? child.Name.LocalName);
    }

    private static bool CarriesSurface(XElement style, Dictionary<string, XElement> byKey)
    {
        var seen = new HashSet<XElement>();
        var properties = new Dictionary<string, string?>(StringComparer.Ordinal);
        var shared = false;
        for (var current = style; seen.Add(current);)
        {
            shared |= ReferenceEquals(current, byKey.GetValueOrDefault(SurfaceStyle));
            var setters = Setters(current);
            if (setters.ContainsKey("Template")) return false;
            foreach (var (property, value) in setters) properties.TryAdd(property, value);
            var key = ResourceKey(current.Attribute("BasedOn")?.Value);
            if (key == "DefaultContentDialogStyle")
                return shared && SurfaceSetters.All(pair => properties.GetValueOrDefault(pair.Key) == pair.Value);
            if (key is null || !byKey.TryGetValue(key, out var parent)) return false;
            current = parent;
        }
        return false;
    }

    /// <summary>本地 Setter 优先，false 不能被祖先的 true 洗掉；循环继承也必须判失败。</summary>
    private static bool CarriesOutsideClick(XElement style, Dictionary<string, XElement> byKey)
    {
        var seen = new HashSet<XElement>();
        for (var current = style; current is not null && seen.Add(current);)
        {
            var local = current.Elements().LastOrDefault(setter => setter.Name.LocalName == "Setter"
                && setter.Attribute("Property")?.Value == OutsideClickProperty);
            if (local is not null) return local.Attribute("Value")?.Value.Equals("True", StringComparison.OrdinalIgnoreCase) == true;
            var key = ResourceKey(current.Attribute("BasedOn")?.Value);
            current = key is not null && byKey.TryGetValue(key, out var parent) ? parent : null;
        }
        return false;
    }

    private static bool PopupAllowsOutsideClick(XElement popup) =>
        popup.Attribute("IsLightDismissEnabled")?.Value.Equals("True", StringComparison.OrdinalIgnoreCase) == true
        || popup.Attribute("IsHitTestVisible")?.Value.Equals("False", StringComparison.OrdinalIgnoreCase) == true;

    private static bool PopupAllowsOutsideClick(string initializer) =>
        Regex.IsMatch(initializer, @"\bIsLightDismissEnabled\s*=\s*true\b", RegexOptions.CultureInvariant)
        || Regex.IsMatch(initializer, @"\bIsHitTestVisible\s*=\s*false\b", RegexOptions.CultureInvariant);

    private static string? ResourceKey(string? value) => value is not null
        && value.StartsWith("{StaticResource ", StringComparison.Ordinal) && value.EndsWith('}')
            ? value["{StaticResource ".Length..^1].Trim() : null;

    private static string[] DialogTypes(string folder)
    {
        var bases = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Where(file => !Generated(file))
            .SelectMany(file => Subclass.Matches(File.ReadAllText(file)).Select(match =>
                (Type: match.Groups[1].Value, Base: match.Groups[2].Value.Split('.').Last())))
            .GroupBy(pair => pair.Type, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.Base).Distinct().ToArray(), StringComparer.Ordinal);
        return bases.Keys.Where(type => InheritsDialog(type, bases)).ToArray();
    }

    private static bool InheritsDialog(string type, Dictionary<string, string[]> bases)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>();
        pending.Enqueue(type);
        while (pending.TryDequeue(out var current))
        {
            if (!seen.Add(current) || !bases.TryGetValue(current, out var parents)) continue;
            foreach (var parent in parents)
            {
                if (parent == "ContentDialog") return true;
                pending.Enqueue(parent);
            }
        }
        return false;
    }

    private static bool Generated(string file) => Path.GetRelativePath(Root(), file).Split(Path.DirectorySeparatorChar)
        .Any(part => part is "bin" or "obj");

    private static XElement[] Styles() =>
        XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Theme", "Styles.xaml"))
            .Descendants().Where(element => element.Name.LocalName == "Style").ToArray();

    private static Dictionary<string, string?> Setters(XElement style) =>
        style.Elements().Where(element => element.Name.LocalName == "Setter")
            .ToDictionary(element => element.Attribute("Property")?.Value ?? "", element => element.Attribute("Value")?.Value);

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("本树源码缺失");
    }
}
