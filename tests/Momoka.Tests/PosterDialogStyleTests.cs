using System.Xml.Linq;
using Momoka.Shell.Presentation;
using Momoka.Theming;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>主动枚举弹窗，防止新加的表单、列表或新 Popup 逃出媒体库的作用域。实际模板由 Shell 探针核对。</summary>
internal static class PosterDialogStyleTests
{
    private const string Scope = "ms-appx:///Theme/DialogControls.xaml";
    private const string Options = "ms-appx:///Theme/OptionSelection.xaml";
    private const string Lane = "{StaticResource EgScrollBarLane}";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static void Register()
    {
        Test("菜单探针夹具按声明后端返回身份并明确授权测试条目", () =>
        {
            var person = Probe("FnNasMenu").Split("private async Task CheckPersonMenuAvailabilityAsync()")[1]
                .Split("private async Task CheckEpisodeRetryAsync()")[0];
            RequireIdentity(person);
            Assert.Throws<AssertionException>(() => RequireIdentity(person.Replace("ProductName = \"Jellyfin\"", "removed", StringComparison.Ordinal)));
            var jellyfin = Probe("JellyfinCardMenu");
            foreach (var grant in new[] { "item.CanDownload = true;", "item.CanDelete = true;" })
            {
                Assert.Contains(grant, jellyfin);
                Assert.Throws<AssertionException>(() => Assert.Contains(grant, jellyfin.Replace(grant, "removed", StringComparison.Ordinal)));
            }

            static void RequireIdentity(string source) => Assert.Contains("ProductName = \"Jellyfin\"", source);
        });

        Test("媒体库主题取证同步页面底色并在收尾恢复", () =>
        {
            var capture = Probe("EmbyCardMenu").Split("async Task CheckLibraryMenuThemesAsync(PosterCard card)")[1]
                .Split("MenuFlyoutItem[] MenuItems()")[0];
            foreach (var required in new[] { "var background = _root.Background;", "_root.Background = background;",
                "_root.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));" })
            {
                Assert.Contains(required, capture);
                Assert.Throws<AssertionException>(() => Assert.Contains(required, capture.Replace(required, "removed", StringComparison.Ordinal)));
            }
        });

        Test("菜单定向验收同时覆盖本来源的续播容器及同条目普通货架", () =>
        {
            var runner = File.ReadAllText(Shell("ShellNavigationProbe.cs"));
            foreach (var required in new[] { "var embyResumeSection =", "var fnNasResumeSection =",
                "ResumeRemovalAsync, 60, section: embyResumeSection",
                "FnNasContinueRemovalAsync, 60, section: fnNasResumeSection" })
                Assert.Contains(required, runner);
            Assert.Contains("? ShellProbeSections.EmbyCardMenu : resumeSection", runner);
            Assert.Contains("? TabSection(ShellProbeSections.FnNasMenu) : resumeSection", runner);
            Assert.Contains("普通货架出现续播移除", Probe("FnNasContinueRemoval"));
            Assert.Contains("latest.Cards.Contains(copy)", Probe("ResumeRemoval"));
        });

        Test("搜索浮层选择站点将实际主题传到独立弹窗，选中文字与面板一致", () =>
        {
            var picker = File.ReadAllText(Shell("Views", "MoviePilotSitePicker.xaml.cs"));
            Assert.Contains("RequestedTheme = ActualTheme", picker);
            Assert.DoesNotContain("RequestedTheme = RequestedTheme", picker);
            var flow = Probe("PosterMoviePilot").Split("private async Task CheckSubtitleSitesAsync")[1];
            Assert.Contains("sites.RequestedTheme == picker.ActualTheme && sites.ActualTheme == picker.ActualTheme", flow);
            Assert.Contains("RequirePanelChoice(site, tag);", flow);
        });

        Test("无候选与不允许创建时，沿用面板提示文字并核对可用按钮和媒体分块", () =>
        {
            var collection = XElement.Load(Shell("Views", "CollectionDialog.xaml"));
            Assert.Equal("{StaticResource EgPanelHintStyle}", (string?)Named(collection, "Empty").Attribute("Style"));
            var hint = Resource(Theme("Styles"), "EgPanelHintStyle");
            Assert.Equal("{StaticResource EgCaptionStyle}", (string?)hint.Attribute("BasedOn"));
            Assert.True(hint.Elements().Any(e => (string?)e.Attribute("Property") == "TextWrapping" && (string?)e.Attribute("Value") == "Wrap"));
            foreach (var (name, count) in new[] { ("JellyfinMediaInfoDialog", 2), ("PlexMenuDialogs", 3), ("LibraryBatchDialogs", 2) })
            {
                var code = File.ReadAllText(Shell("Views", name + ".cs"));
                Assert.Equal(count, code.Split("EgPanelHintStyle").Length - 1, name);
                Assert.Contains("DialogControls.ScrollBarLane", code);
            }
            var probe = Probe("PosterDialogs");
            Assert.Contains("await CheckEmptyChoicesAsync(tag, item, fixture.Actions)", probe);
            foreach (var sample in new[] { "CollectionNoCreate", "BatchEmpty", "PlexEmpty", "PlexNoVersion", "PlexNoPart", "JellyfinNoSource", "JellyfinNoField" })
                Assert.Contains(sample, probe);
            foreach (var part in new[] { "allowCreate: false", "!collection.IsPrimaryButtonEnabled", "!PanelVisible(Get<TextBox>(collection,", "!dialog.IsPrimaryButtonEnabled",
                "!Descendants(dialog).OfType<ComboBox>().Any(PanelVisible)", "duplicates?.IsChecked == true", "hint.TextWrapping == TextWrapping.Wrap",
                "!hint.IsTextTrimmed", "EgTextDimBrush", "!copies.Any()", "GetAutomationId", "!PanelVisible(duplicates)" })
                Assert.Contains(part, probe);
        });

        Test("其他来源按详情能力显示图标键，校验实际命令和读屏名且不打开外链", () =>
        {
            var view = XElement.Load(Shell("Views", "MoviePilotMoreSourcesDialog.xaml"));
            var link = Named(view, "OpenSourcePage");
            Assert.Equal("{x:Bind DetailsVisibility}", (string?)link.Attribute("Visibility"));
            Assert.Equal("{x:Bind DetailsAutomationName}", (string?)link.Attribute("AutomationProperties.Name"));
            Assert.Equal("{x:Bind OpenDetailsCommand}", (string?)link.Attribute("Command"));
            var probe = Probe("PosterMoviePilot");
            Assert.Contains("openDetails: _ => throw NoPosterWrite()", probe);
            Assert.Contains("ReferenceEquals(link.Command, rows[0].OpenDetailsCommand)", probe);
            Assert.Contains("new ButtonAutomationPeer(link).GetName() == rows[0].DetailsAutomationName", probe);
            Assert.Contains("RequirePanelIcon(link)", probe);
            Assert.Contains("!PanelVisible(unavailable)", probe);
        });

        Test("字幕提交后选站，原生搜索键确认，关闭只丢弃草稿", () =>
        {
            var host = XElement.Load(Shell("Views", "MoviePilotSearchDialog.xaml"));
            Assert.Equal("Collapsed", (string?)Named(host, "SubtitleSitePicker").Attribute("Visibility"));
            Assert.Equal("True", (string?)Named(host, "SubtitleSitePicker").Attribute("SearchOnConfirm"));
            var submission = File.ReadAllText(Shell("Views", "MoviePilotSearchDialog.xaml.cs"));
            Assert.Contains("await SubtitleSitePicker.ConfirmSearchAsync()", submission);
            Assert.Contains("SearchSiteSlot.ConfigureSubmit(SubtitleSearchInput)", submission);
            var view = XElement.Load(Shell("Views", "MoviePilotSiteDialog.xaml"));
            var actions = Named(view, "SearchNowFooter").Elements().Where(e => e.Name.LocalName == "Button").ToArray();
            Assert.Equal(2, actions.Length);
            Assert.Equal("SearchNowButton", (string?)actions[0].Attribute(X + "Name"));
            Assert.Equal("CompleteButton", (string?)actions[1].Attribute(X + "Name"));
            Assert.Equal("{StaticResource EgDialogSecondaryButtonStyle}", (string?)actions[0].Attribute("Style"));
            Assert.Equal("{StaticResource EgDialogPrimaryButtonStyle}", (string?)actions[1].Attribute("Style"));
            var probe = Probe("PosterMoviePilot");
            Assert.Contains("await CheckSubtitleSitesAsync(tag, dialog, subs);", probe);
            var steps = probe.Split("private async Task CheckSubtitleSitesAsync(")[1].Split("private async Task CheckPosterSubtitleResultsAsync")[0];
            foreach (var key in new[] { "MetadataInvoke(opener)", "ApplyPosterContrast(sites, tag)", "TogglePosterOption(site)",
                "RequirePanelChoice(site, tag)", "PanelVisible(search)", "PrimaryButtonText", "action.Right <= surface.Right",
                "RequirePosterControls(sites, sample", "SaveProbeScreenAsync", "CloseSiteDialog", "ContentDialogResult.None",
                "picker.ViewModel.Summary == original", "server.SubtitleReads == 0", "server.MutationAttempts == 0" }) Assert.Contains(key, steps);
        });

        Test("Jellyfin 上传撤权和恢复两档窗口分别检查控件可用性及实际模板", () =>
        {
            var flow = Probe("JellyfinUpload").Split("private async Task JellyfinUploadAsync()")[1]
                .Split("private async Task JellyfinUploadRecoveryAsync()")[0];
            Check(flow);
            foreach (var missing in new[] { "RequireUploadControls(false", "RequireUploadControls(true", "control.IsEnabled == allowed",
                "PanelVisible(control) == allowed", "RequirePosterControls(" })
                Assert.Throws<AssertionException>(() => Check(flow.Replace(missing, "", StringComparison.Ordinal)), missing);

            static void Check(string source)
            {
                Assert.Contains("new[] { 1160, 680 }", source);
                var change = source.Split("Grant(false);")[1].Split("version.IsDropDownOpen = true;")[0];
                var stages = change.Split("Grant(true);");
                Assert.Equal(2, stages.Length);
                foreach (var (index, phase, allowed) in new[] { (0, "denied", "false"), (1, "restored", "true") })
                {
                    var capture = stages[index].Split($"jellyfin-upload-{phase}-{{width}}-screen.png");
                    Assert.Equal(2, capture.Length);
                    Assert.Contains("await LayoutAsync(dialog);", capture[0]);
                    Assert.Contains($"RequireUploadControls({allowed}, \"{phase}\");", capture[1]);
                }
                var controls = source.Split("void RequireUploadControls(")[1].Split("void Grant(")[0];
                foreach (var token in new[] { "!shown.IsCompleted", "server.Writes == 0", "VersionBox", "PickSubtitleButton", "UploadSubtitleButton",
                    "UploadLanguageBox", "UploadForced", "UploadHearingImpaired", "PanelVisible(control) == allowed", "control.IsEnabled == allowed",
                    "RequirePosterControls(dialog, $\"jellyfin-upload-{phase}-{width}\")" }) Assert.Contains(token, controls);
            }
        });

        Test("Jellyfin 上传草稿随海报三主题实拍，两个带标题开关与语言框须真实布局，取消不得写入", () =>
        {
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            var flow = probe.Split("private Task PosterMetadataAsync() => InPosterThemesAsync")[1].Split("private async Task CheckCoverPanelAsync")[0];
            Assert.Contains("await CheckSubtitleUploadAsync(tag)", flow);
            var draft = probe.Split("private async Task CheckSubtitleUploadAsync(string tag)")[1].Split("private async Task CheckSubtitleConfirmationAsync")[0];
            foreach (var part in new[] { "new JellyfinUploadProbeServer()", "request.Method == HttpMethod.Get", "Interlocked.Increment(ref writes)",
                "CreateJellyfinUploadDialog(item, services, scope)", "ApplyPosterContrast(dialog, tag)", "MetadataInvoke(pick)", "PanelVisible(draft)",
                "await RequireSelectionCornersAsync(language)", "new ToggleSwitchAutomationPeer(toggle)", "forced.IsOn && hearing.IsOn",
                "EgPanelCompactLabeledSwitchStyle", "EgPanelFieldHeaderTemplate", "EgPanelFieldLabelStyle", "CheckField(language, language.Header",
                "CheckField(toggle, toggle.Header", "RequireInView(input)", "RequireBodyLane(scroll)", "poster-{tag}-subtitle-upload.png",
                "RequirePosterControls(dialog, $\"{tag}-subtitle-upload\"", "MetadataInvoke(Get<Button>(dialog, \"HeaderCloseButton\"))",
                "await shown == ContentDialogResult.None", "!dialog.Touched && !dialog.NeedsRefresh", "writes == 0 && server.Writes == 0" })
                Assert.Contains(part, draft);
            Assert.False(draft.Contains("UploadSelectedAsync", StringComparison.Ordinal) || draft.Contains("MetadataInvoke(submit)", StringComparison.Ordinal));
            var fixture = File.ReadAllText(Shell("ShellNavigationProbe.JellyfinUpload.cs"));
            Assert.Contains("new ServerSubtitleFile(", fixture);
            var view = XElement.Load(Shell("Views", "SubtitleDialog.xaml"));
            var fields = view.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "UploadDraft");
            foreach (var name in new[] { "UploadLanguageBox", "UploadForced", "UploadHearingImpaired" })
            {
                var field = fields.Elements().Single(e => (string?)e.Attribute(X + "Name") == name);
                Assert.Equal(name == "UploadLanguageBox" ? "ComboBox" : "ToggleSwitch", field.Name.LocalName);
                Assert.False(string.IsNullOrWhiteSpace((string?)field.Attribute("Header")));
                Assert.False(string.IsNullOrWhiteSpace((string?)field.Attribute("AutomationProperties.Name")));
                if (name != "UploadLanguageBox") Assert.Equal("{StaticResource EgPanelCompactLabeledSwitchStyle}", (string?)field.Attribute("Style"));
            }
        });

        Test("订阅取消确认共用卡片表面，窄窗换行、保留键获焦并返回原入口", () =>
        {
            var panel = Named(XElement.Load(Shell("Views", "MoviePilotSubscriptionEditor.xaml")), "RemoveConfirmation");
            Assert.Equal("Border", panel.Name.LocalName);
            Assert.Equal("{StaticResource EgPanelCompactConfirmationStyle}", (string?)panel.Attribute("Style"));
            var style = Resource(Theme("Styles"), "EgPanelCompactConfirmationStyle");
            Assert.Equal("{StaticResource EgPanelConfirmationStyle}", (string?)style.Attribute("BasedOn"));
            var padding = style.Elements().Single();
            Assert.Equal("Padding", (string?)padding.Attribute("Property"));
            Assert.Equal("{StaticResource EgDialogButtonPadding}", (string?)padding.Attribute("Value"));
            var row = panel.Elements().Single();
            var actions = row.Elements().Last();
            foreach (var line in new[] { row, actions })
            {
                Assert.Equal("WrapRow", line.Name.LocalName);
                Assert.Equal("{StaticResource EgSpaceS}", (string?)line.Attribute("RowSpacing"));
            }
            Assert.Equal("{StaticResource EgSpaceL}", (string?)row.Attribute("Spacing"));
            Assert.Equal("{StaticResource EgSpaceS}", (string?)actions.Attribute("Spacing"));
            Assert.Equal("Wrap", (string?)row.Elements().First().Attribute("TextWrapping"));
            Assert.Equal(2, actions.Elements().Count());
            var source = File.ReadAllText(Shell("Views", "MoviePilotSubscriptionEditor.xaml.cs"));
            foreach (var part in new[] { "KeepSubscription.Focus(FocusState.Programmatic)", "\"CommandSpace\"", "\"SecondaryButton\"", "remove.Focus(FocusState.Programmatic)" })
                Assert.Contains(part, source);
            foreach (var part in new[] { "\"RemoveConfirmation\"", "EgPanelCompactConfirmationStyle", "EgDialogButtonPadding" })
                Assert.Contains(part, Probe("DialogControls"));
            var editor = Probe("PosterMoviePilot");
            foreach (var part in new[] { "CheckKeepSubscriptionAsync", "new[] { width, 420, 580 }", "await ScrollProbeAsync(scroll, scroll.ScrollableHeight)",
                "RequireBodyLane(scroll)", "!message.IsTextTrimmed", "viewport.Bottom <= panel.Top", "FocusManager.GetFocusedElement(dialog.XamlRoot), keep",
                "FocusManager.GetFocusedElement(dialog.XamlRoot), remove", "confirmation-{clientWidth}-{tag}.png" })
                Assert.Contains(part, editor);
        });

        Test("订阅保留和电影结果核对均可从实际菜单进入，确认区与底栏分别实测", () =>
        {
            var view = XElement.Load(Shell("Views", "MoviePilotSubscriptionEditor.xaml"));
            var confirmation = Named(view, "RemoveConfirmation");
            Assert.Equal("Collapsed", (string?)confirmation.Attribute("Visibility"));
            Assert.Equal("{StaticResource EgDialogDangerButtonStyle}", (string?)Named(confirmation, "ConfirmRemoveSubscription").Attribute("Style"));
            Assert.Equal("{StaticResource EgDialogSecondaryButtonStyle}", (string?)Named(confirmation, "KeepSubscription").Attribute("Style"));
            var editor = Probe("PosterMoviePilot");
            foreach (var part in new[] { "removalAttempts++", "var remove = FooterButton(dialog, \"SecondaryButton\")", "InvokeSubscriptionButton(remove)",
                "await UntilAsync(() => PanelVisible(confirmation))", "left.Right <= right.Left", "left.Bottom <= foot.Top",
                "poster-{tag}-subscription-keep.png", "InvokeSubscriptionButton(keep)", "removalAttempts == 0 && server.Subscriptions.Writes.Count == 0",
                "RequirePosterControls(dialog, sample, highContrast)" })
                Assert.Contains(part, editor);
            var chrome = Probe("DialogControls");
            Assert.Contains("Border/BackgroundElement={surface.ActualWidth", chrome);
            Assert.Contains("Button/{button.Name}={button.ActualWidth", chrome);
            foreach (var page in new[] { "SubscriptionMenu", "SearchSites", "SubscriptionScenes" })
                Assert.Contains("RequirePosterMenu(NativePanelContrast, inFrame: true, expectDetail: true)", Probe(page));
            Assert.Contains("RequireSubscriptionConfirmation(dialog, editor,", Probe("SubscriptionRecovery"));
            Assert.Contains("-subscription-movie-review", Probe("SubscriptionRecovery"));
            foreach (var state in new[] { "expanded", "collapsed" })
                Assert.Contains("RequirePosterControls(seasonsView, $\"{PanelThemeTag}-seasons-" + state, Probe("Subscriptions"));
        });

        Test("订阅季剧集组横移按卡首对齐，正反经过每一组，末端不足一格仍能返回", () =>
        {
            var picker = XElement.Load(Shell("Views", "MoviePilotSeasonPicker.xaml"));
            var cardWidth = (double)Resource(picker, "EpisodeGroupCardWidth");
            var spacing = (double)Resource(Theme("Styles"), "EgSpaceS");
            var pitch = cardWidth + spacing;
            Assert.True(cardWidth > 0 && spacing > 0);
            foreach (var count in new[] { 3, 5, 17 })
                foreach (var width in new double[] { 232, 272, 344, 451, 520, 540 })
                {
                    var maximum = Math.Max(0, count * pitch - spacing - width);
                    var offset = 0d;
                    var stops = new List<double> { offset };
                    var visible = new HashSet<int>();
                    for (var i = 0; i < count; i++)
                    {
                        for (var card = 0; card < count; card++)
                            if (card * pitch >= offset && card * pitch + cardWidth <= offset + width) visible.Add(card);
                        var target = EpisodeGroupPaging.Target(offset, maximum, pitch, forward: true);
                        if (offset == maximum) { Assert.Equal(offset, target); break; }
                        Assert.True(target > offset && target <= maximum && target - offset <= pitch);
                        stops.Add(target);
                        offset = target;
                    }
                    Assert.Equal(count, visible.Count, $"视口 {width} 漏过中间组");
                    Assert.Equal(maximum, offset);
                    for (var i = stops.Count - 2; i >= 0; i--)
                    {
                        offset = EpisodeGroupPaging.Target(offset, maximum, pitch, forward: false);
                        Assert.Equal(stops[i], offset, $"视口 {width} 回退错位");
                    }
                    Assert.Equal(0d, EpisodeGroupPaging.Target(offset, maximum, pitch, forward: false));
                }
            Assert.Equal(pitch, EpisodeGroupPaging.Target(pitch * 1.6, pitch * 3, pitch, forward: false));
            Assert.Equal(pitch * 2, EpisodeGroupPaging.Target(pitch * 1.6, pitch * 3, pitch, forward: true));
            Assert.Equal(0d, EpisodeGroupPaging.Target(pitch + 0.25, pitch * 3, pitch, forward: false));
            Assert.Equal(pitch * 2, EpisodeGroupPaging.Target(pitch - 0.25, pitch * 3, pitch, forward: true));
        });

        Test("订阅季翻页键放在组标题右侧的独立列，翻页不盖字且焦点停在可用方向", () =>
        {
            var picker = XElement.Load(Shell("Views", "MoviePilotSeasonPicker.xaml"));
            var rail = Named(picker, "EpisodeGroupRail");
            var back = Named(picker, "PreviousEpisodeGroups");
            var next = Named(picker, "NextEpisodeGroups");
            var header = back.Parent!;
            Assert.True(header == next.Parent && header.Parent == rail.Parent && header.Name.LocalName == "Grid");
            Assert.Equal("StackPanel", rail.Parent!.Name.LocalName);
            Assert.Equal("*,Auto,Auto", (string?)header.Attribute("ColumnDefinitions"));
            Assert.Equal("{StaticResource EgSpaceXS}", (string?)header.Attribute("ColumnSpacing"));
            Assert.Equal("1", (string?)back.Attribute("Grid.Column"));
            Assert.Equal("2", (string?)next.Attribute("Grid.Column"));
            foreach (var button in new[] { back, next })
                Assert.Equal("{StaticResource EgPanelIconButtonStyle}", (string?)button.Attribute("Style"));
            Assert.Equal("{StaticResource EpisodeGroupCardWidth}", (string?)Named(picker, "PickEpisodeGroup").Attribute("Width"));
            Assert.Equal("{StaticResource EgSpaceS}", (string?)rail.Descendants().Single(e => e.Name.LocalName == "StackLayout").Attribute("Spacing"));
            var layout = File.ReadAllText(Shell("Views", "MoviePilotSeasonPicker.Layout.cs"));
            Assert.Contains("EpisodeGroupPaging.Target(", layout);
            Assert.Contains("Resources[\"EpisodeGroupCardWidth\"]", layout);
            Assert.Contains("((StackLayout)PickerEpisodeGroups.Layout).Spacing", layout);
            var probe = Probe("MediaDetail");
            Assert.Contains("RequirePickerGroupsFit(dialog)", probe);
            Assert.Contains("CheckPickerGroupPagingAsync(cancelled, \"760\", narrow: false)", probe);
            Assert.Contains("CheckPickerGroupPagingAsync(cancelled, \"360\", narrow: true)", probe);
            Assert.Contains("CheckPickerGroupPagingAsync(seasons, tag, narrow: true)", Probe("PosterMoviePilot"));
            foreach (var part in new[] { "MoveAsync(next,", "MoveAsync(previous,", "InvokeSubscriptionButton(button)",
                "focused.FocusState != FocusState.Unfocused", "Math.Max(left.Bottom, right.Bottom) <= area.Top",
                "!label.IsTextTrimmed", "seen.Count == vm.Groups.Count", "SequenceEqual(draft)", "mp-season-groups-{sample}-" })
                Assert.Contains(part, probe);
        });

        Test("订阅选季的缺失与已订阅小字沿用为标签底色调过对比度的危险文字色", () =>
        {
            var picker = XElement.Load(Shell("Views", "MoviePilotSeasonPicker.xaml"));
            var subscribed = picker.Descendants().Single(e => (string?)e.Attribute("Text") == "已订阅");
            var status = picker.Descendants().Single(e => (string?)e.Attribute("Text") == "{x:Bind Status, Mode=OneWay}");
            foreach (var label in new[] { subscribed, status })
                Assert.Equal("{ThemeResource EgSurfaceAltBrush}", (string?)label.Parent!.Attribute("Background"));
            Assert.Equal("{ThemeResource EgPanelDangerTextBrush}", (string?)subscribed.Attribute("Foreground"));
            Assert.Equal("{x:Bind StatusBrush, Mode=OneWay}", (string?)status.Attribute("Foreground"));
            Assert.Contains("\"缺失\" => Paint(\"EgPanelDangerTextBrush\")", File.ReadAllText(Shell("ViewModels", "MoviePilotMediaViewModel.cs")));
            var probe = Probe("PosterMoviePilot");
            Assert.Contains("new[] { \"缺失\", \"已订阅\" }", probe);
        });

        Test("综合筛选同时呈现两种清除链接，分组清除保留做种条件，清除全部恢复来源", () =>
        {
            var view = XElement.Load(Shell("Views", "MoviePilotResourceFilterDialog.xaml"));
            foreach (var (name, command, visible) in new[] { ("ClearGroup", "ClearCommand", "SelectionVisibility"),
                ("ResetAdvancedFilters", "ViewModel.ResetCommand", "ViewModel.ResetVisibility") })
            {
                var button = Named(view, name);
                Assert.Equal("{StaticResource EgPanelDangerLinkStyle}", (string?)button.Attribute("Style"));
                Assert.Equal("{x:Bind " + command + "}", (string?)button.Attribute("Command"));
                Assert.Equal("{x:Bind " + visible + ", Mode=OneWay}", (string?)button.Attribute("Visibility"));
            }
            var probe = Probe("PosterMoviePilot");
            var flow = probe.Split("private Task PosterResourcesAsync() => InPosterThemesAsync")[1].Split("var more = new MoviePilotMoreSourcesDialog")[0];
            Assert.Contains("await CheckFilterActionsAsync(tag, filter)", flow);
            var actions = probe.Split("private async Task CheckFilterActionsAsync(")[1].Split("private async Task CheckPosterFacetsAsync(")[0];
            foreach (var part in new[] { "TogglePosterOption(choice)", "PanelVisible(clear)", "RequirePanelChoice(choice, tag)",
                "clear.Style == style && reset.Style == style", "RequirePosterControls(filter, $\"filter-actions-{tag}\"",
                "filter-{tag}-site-clear.png", "InvokeButton(clear)", "browser.SeededOnly && PanelVisible(reset)", "InvokeButton(reset)",
                "reset.Visibility == Visibility.Collapsed && clear.Visibility == Visibility.Collapsed",
                "browser.ActiveChoices.Count == 0 && browser.VisibleRows.Count == 3" }) Assert.Contains(part, actions);
        });

        Test("运行验收读取已布局的筛选分组、预览、剧资源、管理记录和范围标签", () =>
        {
            var probe = Probe("PosterMoviePilot");
            foreach (var name in new[] { "DialogFacetGroups", "PreviewList", "RecordList", "SeriesResources", "SeriesQuery",
                "HistoryScope", "SourceScope", "DestinationScope", "EgPanelRecordSurfaceStyle", "EgPanelGroupCardStyle", "EgPanelGroupPadding" })
                Assert.Contains("\"" + name + "\"", probe);
            Assert.Contains("BrushColor(card.Background) == BrushColor(PanelToken<Brush>(\"CardBackgroundFillColorDefaultBrush\"))", Probe("DialogControls"));
        });

        Test("订阅菜单拒绝退回普通菜单，活动和文件统计等到对应行呈现才取证", () =>
        {
            var menus = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            var poster = File.ReadAllText(Shell("ShellNavigationProbe.PosterMoviePilot.cs"));
            var detail = File.ReadAllText(Shell("ShellNavigationProbe.DetailCustomization.cs"));
            Assert.Contains("Require(!expectDetail || detail,", menus);
            Assert.Contains("else RequireDetailMenuMaterial(menu);", menus);
            Assert.Contains("private static void RequireDetailMenuMaterial(MenuFlyoutPresenter presenter)", detail);
            Assert.Contains("inFrame: poster, expectDetail: true", detail);
            Assert.Equal(2, menus.Split("inFrame: true, expectDetail: expectDetail").Length - 1);
            Assert.Contains("CheckPosterFlyoutAsync(tag, \"subscription-menu\", anchor, menu, expectDetail: true)", poster);
            foreach (var id in new[] { "SubscriptionActivityRow", "SubscriptionFileRow" })
                Assert.Contains($"dialog => WaitForSubscriptionRowsAsync(dialog, \"{id}\")", poster);
            Assert.Contains("AutomationProperties.GetAutomationId(row) == automationId && PanelVisible(row)", poster);
            Assert.Contains("OfType<InfoBar>().Any(bar => bar.IsOpen)", poster);
            Assert.Contains("OfType<ProgressBar>().Any(PanelVisible)", poster);
        });

        Test("资源与番剧标签共用语义色和样式，卡片的原生容器跟随内容圆角", () =>
        {
            var scope = Theme("DialogControls");
            foreach (var (view, field, role, key) in new[]
            {
                ("MoviePilotResourceBrowser", "{x:Bind Resolution}", "EgPanelResolutionTextStyle", "EgPanelInfoTextBrush"),
                ("AniBtResourceBrowser", "{x:Bind ResolutionText}", "EgPanelResolutionTextStyle", "EgPanelInfoTextBrush"),
                ("MoviePilotResourceBrowser", "{x:Bind ResourceType}", "EgPanelRiskTagTextStyle", "EgPanelDangerTextBrush"),
                ("MoviePilotResourceBrowser", "HR", "EgPanelRiskTagTextStyle", "EgPanelDangerTextBrush")
            })
            {
                var label = XElement.Load(Shell("Views", view + ".xaml")).Descendants().Single(e => (string?)e.Attribute("Text") == field);
                Assert.Equal("{StaticResource EgPanelResourceTagStyle}", (string?)label.Parent!.Attribute("Style"));
                Assert.Equal("{StaticResource " + role + "}", (string?)label.Attribute("Style"));
                Assert.Null(label.Attribute("Foreground"));
                Assert.Equal("{StaticResource EgPanelResourceTagTextStyle}", (string?)Resource(scope, role).Attribute("BasedOn"));
                Assert.Equal("{ThemeResource " + key + "}", Setter(Resource(scope, role), "Foreground"));
            }
            foreach (var view in new[] { "MoviePilotSearchPanel", "MoviePilotResourceBrowser", "AniBtSearchPanel" })
            {
                var item = XElement.Load(Shell("Views", view + ".xaml")).Descendants().Single(e => e.Name.LocalName == "ItemContainer");
                var expected = view == "MoviePilotResourceBrowser" ? "EgSmallSurfaceCornerRadius" : "EgPosterCornerRadius";
                var radius = "{StaticResource " + expected + "}";
                Check(item);
                var broken = new XElement(item);
                broken.SetAttributeValue("CornerRadius", "{StaticResource ControlCornerRadius}");
                Assert.Throws<AssertionException>(() => Check(broken));
                void Check(XElement container)
                {
                    Assert.Equal(radius, (string?)container.Attribute("CornerRadius"));
                    Assert.Equal(radius, (string?)container.Elements().Single().Attribute("CornerRadius"));
                }
            }
            var controls = File.ReadAllText(Shell("ShellNavigationProbe.DialogControls.cs"));
            foreach (var token in new[] { "PART_ItemsRepeater", "repeater.Margin == view.Padding", "PART_ContainerRoot",
                "item.Child", "OpenAnimeResources", "ResourceCard", "MediaPoster", "EgCardStrokeBrush" }) Assert.Contains(token, controls);
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterMoviePilot.cs"));
            Assert.Contains("RequireResourceTag(view, free.Resolution,", probe);
            Assert.Contains("RequireResourceTag(view, free.ResourceType,", probe);
            Assert.Contains("BrushColor(choice.Foreground) == BrushColor(PanelAccentText", probe);
            Assert.Contains("PanelItemsReady(dialog.Anime", probe);
            Assert.Contains("PanelItemsReady(view", probe);
            var chrome = File.ReadAllText(Shell("ShellNavigationProbe.LibraryDialogChrome.cs"));
            Assert.Contains("StoragePickerReady(transfer)", chrome);
            Assert.Contains("StoragePickerReady(transfer)", probe);
            Assert.Contains("!picker.IsEnabled || picker.Items.Count == 0", chrome);
            Assert.Contains("group.CurrentState?.Name is \"Normal\" or \"PointerOver\" or \"Pressed\"", chrome);
        });

        Test("实屏探针按状态图标层读取确认状态，承认番剧筛选玻璃并等清除键模板落定", () =>
        {
            var state = Probe("ConfirmedState");
            Assert.DoesNotContain("Children[1]", state);
            Assert.Contains("glyphs.Children[^1].Visibility == Visibility.Visible", state);
            Assert.Contains("glyphs.Children.OfType<FontIcon>().First().Visibility != glyphs.Children[^1].Visibility", state);
            Assert.Contains("icon.Children[^1].Visibility == Visibility.Visible", state);
            var controls = File.ReadAllText(Shell("ShellNavigationProbe.DialogControls.cs"));
            Assert.Contains("ReferenceEquals(filterStyle, PanelToken<Style>(\"EgResourceFilterStyle\"))", controls);
            Assert.Contains("glassFace.TintColor == BrushColor(glass)", controls);
            Assert.Contains("frame.Background is AcrylicBrush glassFace", controls);
            var clear = controls.IndexOf("clear.ApplyTemplate();", StringComparison.Ordinal);
            var glyph = controls.IndexOf("PanelPart<TextBlock>(clear, \"GlyphElement\")", StringComparison.Ordinal);
            Assert.True(clear >= 0 && glyph > clear, "飞牛字段探针未等待清除键模板落定");
            Assert.Contains("await WaitForDiagnosticsFrameAsync();", controls[..clear]);
        });

        Test("四家菜单与详情取证沿用正常激活，不能置顶或伪造材质激活", () =>
        {
            foreach (var name in new[] { "EmbyCardMenu", "JellyfinCardMenu", "PlexMenu", "FnNasMenu", "DetailCards", "DetailCustomization", "Materials" })
            {
                var source = Probe(name);
                Check(source);
                Assert.Throws<AssertionException>(() => Check(source + "\n_window.TopMost = true;"));
                Assert.Throws<AssertionException>(() => Check(source + "\nconfiguration.IsInputActive = true;"));
            }
            var poster = Probe("PosterDialogs").Split("private Task PosterMenuThemesAsync()")[1]
                .Split("private async Task CheckPosterCardMenusAsync")[0];
            Check(poster);
            Assert.Contains("Activate()", poster);
            var capture = File.ReadAllText(Shell("ShellNavigationProbe.cs"))
                .Split("private async Task SaveProbeScreenAsync(")[1].Split("private ShellProbePointer? _parkedPointer;")[0];
            Check(capture);
            foreach (var required in new[] { "Activate()", "await UntilAsync(HasForeground", "FocusChanged += WatchForeground",
                "FocusChanged -= WatchForeground", "lostForeground", "RequireForeground();",
                "allowedPopups.All(popup => popup.IsOpen && popup.XamlRoot == _root.XamlRoot)",
                "process == (uint)Environment.ProcessId", "GetAncestor(foreground, 3) == _window.Handle",
                "Microsoft.UI.Content.PopupWindowSiteBridge" })
            {
                Assert.Contains(required, capture);
                Assert.Throws<AssertionException>(() => RequireCapture(capture.Replace(required, "removed", StringComparison.Ordinal), required));
            }
            Assert.Equal(3, capture.Split("RequireForeground();").Length - 1);

            static void Check(string source)
            {
                foreach (var forbidden in new[] { "TopMost", "IsAlwaysOnTop", "SetForegroundWindow", "AttachThreadInput", "IsInputActive = true" })
                    Assert.DoesNotContain(forbidden, source);
            }
            static void RequireCapture(string source, string required) => Assert.Contains(required, source);
        });

        Test("番剧筛选探针在恢复全部格式后核对年份回到全部年份", () =>
        {
            var anibt = Probe("AniBt");
            Assert.Contains("Equals(year.SelectedItem, \"全部年份\") && panel.ViewModel.SelectedYear == \"全部年份\"", anibt);
            Assert.Contains("Equals(format.SelectedItem, \"全部格式\") && panel.ViewModel.SelectedFormat == \"全部格式\"", anibt);
            Assert.DoesNotContain("Equals(year.SelectedItem, \"2026\")", anibt);
        });

        Test("快捷键搜索宽窄两档探针限时覆盖实测总时长", () =>
        {
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.cs"));
            Assert.Contains("() => SettingsShortcutSearchAsync(1100), 180, section: ShellProbeSections.Shortcuts", probe);
            Assert.Contains("() => SettingsShortcutSearchAsync(760), 180, section: ShellProbeSections.Shortcuts", probe);
        });

        Test("快捷键搜索探针：焦点回到有字的输入框，清空按钮可见且已布局后才调用", () =>
        {
            var probe = Probe("Shortcuts");
            var ready = probe.IndexOf("await UntilAsync(ClearTextReady)", StringComparison.Ordinal);
            var invoke = probe.IndexOf("new ButtonAutomationPeer(clearText)", StringComparison.Ordinal);
            Assert.True(ready > 0 && invoke > ready, "不能把聚焦后的首帧当成清空按钮已就绪");
            var body = probe[probe.IndexOf("bool ClearTextReady()", StringComparison.Ordinal)..invoke];
            Assert.Contains("FocusManager.GetFocusedElement(page.XamlRoot)", body);
            Assert.Contains("editor.Text", body);
            Assert.Contains("clearText.Visibility == Visibility.Visible", body);
            Assert.Contains("clearText.ActualWidth > 0", body);
            Assert.Contains("clearText.ActualHeight > 0", body);
        });

        Test("悬停预览、历史过渡与设置重按的探针在合成器提交后再取样", () =>
        {
            var hover = Probe("HoverPreview");
            var handoff = hover.IndexOf("完整档收起时换精简未立即交接", StringComparison.Ordinal);
            var settle = hover.IndexOf("await LayoutAsync(preview);", handoff, StringComparison.Ordinal);
            var reenter = hover.IndexOf("preview.PlayEnter();", handoff, StringComparison.Ordinal);
            Assert.True(handoff >= 0 && settle > handoff && reenter > settle, "精简重开前没有让上一拍停止弹簧落定");
            var steps = Probe("MotionSteps");
            var click = steps.IndexOf("await ChangeAsync(\"library\", () => SelectSidebarItem(item), true);", StringComparison.Ordinal);
            var wait = steps.IndexOf("await UntilAsync(() => Board() is null && frame.Opacity == 1 && frame.IsHitTestVisible);", StringComparison.Ordinal);
            Assert.True(click >= 0 && wait >= 0 && wait < click, "切库前没有等首页入场过渡落定");
            var opening = Probe("SettingsOpening");
            Assert.Contains("await UntilAsync(() => SettingsWindowIsInFront(window), 120)", opening);
        });

        Test("探针的帧等待、千片滚动与视图往返时限留出整机卡顿余量", () =>
        {
            Assert.Contains("await ready.Task.WaitAsync(TimeSpan.FromSeconds(8));", File.ReadAllText(Shell("ShellNavigationProbe.Diagnostics.cs")));
            Assert.Contains("await done.Task.WaitAsync(TimeSpan.FromSeconds(30));", File.ReadAllText(Shell("ShellNavigationProbe.MotionBrowse.cs")));
            var registration = File.ReadAllText(Shell("ShellNavigationProbe.cs"));
            Assert.Contains("PerformanceMotionBrowseAsync, 120,", registration);
            Assert.Contains("LibraryViewSwitchAsync, 180, section: paging", registration);
        });

        Test("危险按钮读取模板四态前景，媒体管理范围与透明链接按各自底色取色", () =>
        {
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.DialogControls.cs"));
            foreach (var key in new[] { "RequireDangerAppearance(", "EgPanelDangerActionTextBrush", "EgPanelDangerTextBrush",
                "ButtonForeground", "ButtonBackground", "face.Foreground", "face.Background", "CommonStates", "Pressed", "Disabled" })
                Assert.Contains(key, probe);
            var confirmations = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            Assert.Contains("await CheckDangerStatesAsync(", confirmations);
            var statuses = File.ReadAllText(Shell("Views", "MoviePilotMediaManagementDialog.xaml.cs"));
            Assert.Contains("\"将删除\" or \"删除失败\" => \"EgPanelDangerTextBrush\"", statuses);
        });

        Test("媒体管理提交结束时统一撤下提示和进度条，服务器拒绝也不能残留提交状态", () =>
        {
            var dialog = File.ReadAllText(Shell("Views", "MoviePilotMediaManagementDialog.xaml.cs"));
            var confirm = dialog.Split("private async void OnConfirm(")[1].Split("private void ShowRecords(")[0];
            var cleanup = confirm.Split("finally")[1];
            Assert.Contains("Activity.Visibility = Visibility.Collapsed", cleanup);
            Assert.Contains("WarningText.Visibility = Visibility.Collapsed", cleanup);
        });

        Test("可编辑下拉框的真实内框需要聚焦，选中文字必须使用独立选区底色", () =>
        {
            var chrome = File.ReadAllText(Shell("ShellNavigationProbe.DialogControls.cs"));
            var sample = File.ReadAllText(Shell("ShellNavigationProbe.PosterMoviePilot.cs"));
            foreach (var part in new[] { "PanelPart<TextBox>(combo, \"EditableText\")", "RequirePanelInput(combo, outer, outer.Background, outline",
                "CheckEdges(outer.BorderBrush, frame.BorderBrush)", "RejectEdges(editor.BorderBrush, frame.BorderBrush,",
                "RejectEdges(outer.BorderBrush, editor.BorderBrush,", "try { CheckEdges(outline, inset); }",
                "PanelVisible(outer) && PanelVisible(frame) && PanelTextFocused(frame)", "frame.CornerRadius == outer.CornerRadius",
                "BrushColor(inset) == focusStroke", "TextControlSelectionHighlightColor", "editor.BorderBrush is SolidColorBrush { Color.A: 0 }", "BrushColor(frame.Background) == focusFill",
                "SelectionHighlightColor", "EgPanelSelectionBrush", "editor.SelectionLength == editor.Text.Length" })
                Assert.Contains(part, chrome);
            Assert.Contains("await RequireEditablePathAsync(choice, tag)", sample);
            Assert.Contains("editable-{tag}-failure.png", sample);
            Assert.Contains("editor.Focus(FocusState.Keyboard)", chrome);
            Assert.Contains("frame.TransformToVisual(outer)", chrome);
            Assert.Contains("var systemFocus = NativePanelContrast;", chrome);
            Assert.Contains("frame.BorderThickness == expectedStroke", chrome);
            Assert.DoesNotContain("NativePanelContrast && frame.BorderThickness", chrome);
            Assert.Contains("ReferenceEquals(focus, editor) || ReferenceEquals(focus, combo)", chrome);
            Assert.Equal("11,5,38,7", Resource(Theme("DialogControls"), "ComboBoxEditableTextPadding").Value.Trim());
            Assert.Contains("await LayoutAsync(item);", File.ReadAllText(Shell("ShellNavigationProbe.SubscriptionScenes.cs")));
            Assert.Contains("result is null && server.Subscriptions.Writes.Count == 0", sample);
        });

        Test("设置、字幕、刷新与 MoviePilot 的开关复用尺寸，带说明的行保留正文层级", () =>
        {
            var styles = Theme("Styles");
            var inline = Resource(styles, "EgPanelSwitchStyle");
            var labeled = Resource(styles, "EgPanelLabeledSwitchStyle");
            Assert.Equal("{StaticResource EgPickerRowHeight}", Setter(Resource(styles, "EgPanelSwitchBaseStyle"), "MinHeight"));
            foreach (var style in new[] { inline, labeled })
                Assert.Equal("{StaticResource EgPanelSwitchBaseStyle}", (string?)style.Attribute("BasedOn"));
            Assert.Equal("0", Setter(inline, "MinWidth"));
            foreach (var key in new[] { "OnContent", "OffContent" })
            {
                Assert.Equal("", Setter(inline, key));
                Assert.False(labeled.Elements().Any(e => (string?)e.Attribute("Property") == key));
            }
            var compact = Resource(styles, "EgPanelCompactLabeledSwitchStyle");
            Assert.Equal("{StaticResource EgPanelSwitchStyle}", (string?)compact.Attribute("BasedOn"));
            Assert.Equal(Setter(labeled, "HeaderTemplate"), Setter(compact, "HeaderTemplate"));
            var label = Resource(styles, "EgPanelSwitchLabelStyle");
            Assert.Equal("{StaticResource EgBodyStyle}", (string?)label.Attribute("BasedOn"));
            Assert.Equal("Center", Setter(label, "VerticalAlignment"));
            Assert.Equal("Wrap", Setter(label, "TextWrapping"));
            foreach (var (view, count) in new[] { ("LibrarySettingsPanel", 1), ("RefreshMetadataDialog", 2), ("SubtitleDialog", 1),
                ("MoviePilotReorganizeDialog", 4), ("MoviePilotSubscriptionEditor", 3) })
            {
                var root = XElement.Load(Shell("Views", view + ".xaml"));
                var switches = root.Descendants().Where(e => e.Name.LocalName == "ToggleSwitch" && e.Attribute("Header") is null).ToArray();
                Assert.Equal(count, switches.Length, view);
                foreach (var toggle in switches)
                {
                    var row = toggle.Parent!;
                    Assert.Equal(1, row.Descendants().Count(e => e.Name.LocalName == "TextBlock"
                        && (string?)e.Attribute("Style") == "{StaticResource EgPanelSwitchLabelStyle}"), view);
                    Assert.True(toggle.Attribute("AutomationProperties.Name") is not null, view);
                    foreach (var attribute in new[] { "MinWidth", "Width", "OnContent", "OffContent" })
                        Assert.True(toggle.Attribute(attribute) is null, view + " 行内开关重复定义 " + attribute);
                }
            }
            var fields = File.ReadAllText(Shell("Views", "LibrarySettingsPanel.xaml.cs"));
            Assert.Contains("Resources[\"EgPanelSwitchLabelStyle\"]", fields);
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.DialogControls.cs"));
            Assert.Contains("EgPanelSwitchLabelStyle", probe);
            Assert.Contains("toggle.OnContent", probe);
            Assert.Contains("toggle.OffContent", probe);
            foreach (var part in new[] { "OnContentPresenter", "OffContentPresenter", "AutomationProperties.GetName(toggle)", "缺少读屏名或可见字段标签", "toggle.MinWidth == 0" })
                Assert.Contains(part, probe);
        });

        Test("运行探针遍历四端和 MoviePilot 三主题、真实模板部件与错误反例，发布排除探针", () =>
        {
            var registration = File.ReadAllText(Shell("ShellNavigationProbe.cs"));
            var exclusions = XElement.Load(Shell("Probes.Exclude.props")).Descendants()
                .Select(e => (string?)e.Attribute("Remove")).ToArray();
            var probe = string.Join("\n", new[] { "DialogControls", "PosterDialogs", "PosterMoviePilot" }.Select(part =>
            {
                var source = "ShellNavigationProbe." + part + ".cs";
                Assert.Equal(1, exclusions.Count(file => file == source), source);
                return File.ReadAllText(Shell(source));
            }));
            foreach (var group in new[] { "PosterMenuThemes", "PosterMetadata", "PosterServiceDialogs", "PosterResources",
                "PosterSearch", "PosterSubscriptions", "PosterTransfer" })
            {
                Assert.Contains(group + "Async,", registration);
                Assert.Contains(group + "Async() => InPosterThemesAsync", probe);
            }
            foreach (var role in new[] { "BorderElement", "FlyoutButton", "HeaderContentPresenter", "SwitchAreaGrid", "SwitchThumb",
                "ExpanderHeader", "ExpanderContent", "ContentRoot", "ListViewItemPresenter", "BackgroundElement", "ContentScrollViewer",
                "CommandSpace", "LayoutRoot", "OriginalTitleBox", "clear.Visibility == Visibility.Collapsed", "AdvancedTab", "EgScrollBarLane", "RequirePanelInput", "RequirePanelChoice", "RequirePosterMenu",
                "ThemeDictionaries[\"HighContrast\"]", "hc-system", "hc-resources", "dictionaries.Remove(overlay)",
                "CheckPosterFacetsAsync", "CheckPosterFlyoutAsync", "CheckOptionsAsync(\"SubscriptionSites\")", "CheckOptionsAsync(\"FilterGroups\")",
                "new CheckBoxAutomationPeer(check)", "RequirePanelChoice(site, tag)", "labels.All(t => BrushColor(t.Foreground) == ink)", "BrushColor(t.Foreground) == seasonInk", "RequirePanelLabels", "NormalRectangle", "CheckGlyph", "RequirePanelCheck",
                "RequireSeasonSelection(", "SwitchKnobBounds", "SwitchKnobOn", "EpisodeGroupSelection", "SeasonSelection",
                "DownloadClient", "DownloadPath", "ToggleDownloadAdvanced", "DownloadSearchText", "download-options",
                "RequireCandidateCaptions(", "(double)0.72f", "MoviePilotSubscribeState.Working", "CheckMediaBadgesAsync(",
                "result.RatingText", "result.SourceLabel", "result.SubscribeLabel", "search-media.png",
                "site-selected", "FnNasDelete", "CheckCancelAsync", "RequireSelectionCornersAsync(list)", "browser.VisibleRows.Count == 1",
                "Call(cover, \"ShowPanelAsync\", panel)", "c.Picture is not null", "RequirePosterControls(cover,", "LogText.Contains(",
                "scroll.Padding = new Thickness(0)", "title.CornerRadius = new CornerRadius(0)", "Require(rejected,", "await WaitForTitleFrameAsync(true)", "await WaitForTitleFrameAsync(false)",
                "ProbeCaptureGuard.TitleFillMatches", "WaitForDiagnosticsFrameAsync()" })
                Assert.Contains(role, probe);
            foreach (var name in new[] { "EmbyCardMenu", "JellyfinCardMenu", "FnNasMenu", "PlexMenu", "MediaManagement" })
            {
                var flow = File.ReadAllText(Shell("ShellNavigationProbe." + name + ".cs"));
                Assert.Contains("RequirePosterMenu(", flow);
                Assert.Contains("RequirePosterControls(", flow);
                if (name == "EmbyCardMenu")
                {
                    Assert.Contains("visible.Length == 2", flow);
                    Assert.Contains("value.IsLoaded && PanelVisible(value)", flow);
                }
                if (name == "PlexMenu")
                {
                    var click = flow.Split("async Task ClickMenuItemAsync")[1].Split("async Task<ContentDialog>")[0];
                    Assert.Contains("await UntilAsync(() => OpenMenuPopups().Length == 0)", click);
                    var reenter = flow.Split("async Task<MenuFlyoutItem[]> OpenMenuAsync")[1].Split("async Task ClickMenuItemAsync")[0];
                    Assert.Contains("neighbor.Focus(FocusState.Keyboard)", reenter);
                    Assert.Contains("ReferenceEquals(FocusManager.GetFocusedElement(poster.XamlRoot), neighbor)", reenter);
                    Assert.Contains("await FocusPosterActionsAsync(poster)", reenter);
                }
            }
            foreach (var name in new[] { "LibraryDialogChrome", "MoviePilotSearchDialog", "FnNasSubtitles", "SubscriptionEditor" })
                Assert.Contains("RequirePosterControls(", File.ReadAllText(Shell("ShellNavigationProbe." + name + ".cs")));
        });

        Test("海报弹窗逐窗检查输入、选择、滚动与操作键，包含资源模板和页内宿主", () =>
        {
            var views = Directory.GetFiles(Shell("Views"), "*.xaml").Where(path =>
                Path.GetFileNameWithoutExtension(path) is not "NotificationEditDialog" &&
                (path.EndsWith("Dialog.xaml", StringComparison.Ordinal) || Path.GetFileNameWithoutExtension(path) is
                    "ArtworkViewer" or "MetadataListEditor" or "MoviePilotSeasonPicker" or "MoviePilotSubscriptionEditor"
                    or "MoviePilotResourceBrowser" or "MoviePilotResourceFacetPicker" or "MoviePilotResourcePanel"
                    or "MoviePilotSearchPanel" or "MoviePilotSubtitlePanel" or "MoviePilotVersionsView"
                    or "MoviePilotSitePicker" or "MoviePilotMediaSeasonsView"
                    or "AniBtResourceBrowser" or "AniBtSearchPanel")).ToArray();
            Assert.True(views.Length >= 43);
            foreach (var path in views) CheckView(Path.GetFileName(path), XElement.Load(path));
        });

        Test("海报弹窗拒绝局部回退到透明下划线、丢失滚动安全带、菜单或控件作用域", () =>
        {
            var root = XElement.Parse($"""
                <ContentDialog><ContentDialog.Resources><ResourceDictionary><ResourceDictionary.MergedDictionaries>
                    <ResourceDictionary Source="{Scope}" />
                </ResourceDictionary.MergedDictionaries></ResourceDictionary></ContentDialog.Resources>
                    <ScrollViewer Padding="{Lane}"><ComboBox /></ScrollViewer>
                </ContentDialog>
                """);
            CheckView("fixture", root);
            foreach (var (tag, key, broken) in new[] { ("ScrollViewer", "Padding", "0,0,4,0"),
                ("ComboBox", "Background", "Transparent"), ("ComboBox", "BorderThickness", "0,0,0,1"),
                ("ComboBox", "Style", "{StaticResource EgComboBoxStyle}") })
            {
                var invalid = new XElement(root);
                invalid.Descendants(tag).Single().SetAttributeValue(key, broken);
                Assert.Throws<AssertionException>(() => CheckView("fixture", invalid));
            }
            var menu = new XElement(root);
            menu.Add(new XElement("MenuFlyout"));
            Assert.Throws<AssertionException>(() => CheckView("fixture", menu));
            root.Element("ContentDialog.Resources")!.Remove();
            Assert.Throws<AssertionException>(() => CheckView("fixture", root));
        });

        foreach (var (view, name) in new[] { ("EmbyMetadataDialog", "CreatedDateFlyout"), ("MetadataListEditor", "DraftFlyout") })
            Test($"{name} 的表单字典与宿主独立，移除任一处都应失败", () =>
            {
                var root = XElement.Load(Shell("Views", view + ".xaml"));
                CheckView(view, root);
                var flyout = root.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);
                Assert.Equal("Flyout", flyout.Name.LocalName);
                var content = flyout.Elements().Single();
                foreach (var owner in new[] { content, root })
                {
                    var resources = owner.Elements().Single(e => e.Name.LocalName == owner.Name.LocalName + ".Resources");
                    var dictionary = resources.Descendants().Single(e => (string?)e.Attribute("Source") == Scope);
                    var parent = dictionary.Parent!;
                    dictionary.Remove();
                    Assert.Throws<AssertionException>(() => CheckView(view, root), name + "/" + owner.Name.LocalName);
                    // 字典放在子模板中不会给当前作用域提供资源。
                    var misplaced = new XElement(resources.Name.Namespace + "DataTemplate", new XElement(dictionary));
                    resources.Add(misplaced);
                    Assert.Throws<AssertionException>(() => CheckView(view, root), name + "/" + owner.Name.LocalName);
                    misplaced.Remove();
                    parent.Add(dictionary);
                }
            });

        Test("仅隐藏滚动条或给普通表单关闭纵向滚动不能免去安全带", () =>
        {
            var view = XElement.Load(Shell("Views", "MoviePilotSeasonPicker.xaml"));
            CheckView("MoviePilotSeasonPicker.xaml", view);
            var body = view.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "PickerScroll");
            body.Attribute("Padding")!.Remove();
            body.SetAttributeValue("VerticalScrollBarVisibility", "Disabled");
            Assert.Throws<AssertionException>(() => CheckView("MoviePilotSeasonPicker.xaml", view));
            body.SetAttributeValue("VerticalScrollMode", "Disabled");
            Assert.Throws<AssertionException>(() => CheckView("MoviePilotSeasonPicker.xaml", view));
        });

        Test("剧集组横轨和元数据多值列表只有实际关闭纵向滚动才免去安全带", () =>
        {
            foreach (var (view, name, property) in new[] { ("MoviePilotSeasonPicker", "EpisodeGroupRail", "VerticalScrollMode"),
                ("MetadataListEditor", "Entries", "ScrollViewer.VerticalScrollMode") })
            {
                var root = XElement.Load(Shell("Views", view + ".xaml"));
                CheckView(view, root);
                var scroll = root.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);
                Assert.Equal("Disabled", (string?)scroll.Attribute(property));
                scroll.Attribute(property)!.Remove();
                Assert.Throws<AssertionException>(() => CheckView(view, root), name);
            }
        });

        Test("海报弹窗拒绝列表项、菜单行、开关与按钮绕过对应的共享样式", () =>
        {
            foreach (var (view, type, property) in new[]
            {
                ("CollectionDialog", "ListView", "ItemContainerStyle"), ("CoverPickerDialog", "GridView", "ItemContainerStyle"),
                ("EmbyMetadataDialog", "ToggleButton", "Style"), ("MoviePilotSiteDialog", "ToggleButton", "Style"),
                ("MissingEpisodesDialog", "DropDownButton", "Style"), ("MissingEpisodesDialog", "MenuFlyoutItem", "Style"),
                ("MoviePilotResourceBrowser", "RadioMenuFlyoutItem", "Style"), ("MoviePilotSitePicker", "Button", "Style"),
                ("MoviePilotMediaSeasonsView", "Expander", "Style"), ("MetadataDialog", "InfoBar", "Style"),
                ("CoverPickerDialog", "ToggleSwitch", "Style"), ("FnNasPersonEditDialog", "CheckBox", "Style")
            })
            {
                var root = XElement.Load(Shell("Views", view + ".xaml"));
                CheckView(view, root);
                var control = root.Descendants().First(e => e.Name.LocalName == type);
                control.SetAttributeValue(property, "{StaticResource Default" + (property == "ItemContainerStyle" ? type + "Item" : type) + "Style}");
                Assert.Throws<AssertionException>(() => CheckView(view, root), view + "/" + type);
            }
            // 换图和查看大图只替换外层窗口的正文，资源必须来自仍在树中的宿主。
            var cover = XElement.Load(Shell("Views", "CoverDialog.xaml"));
            CheckView("CoverDialog.xaml", cover);
            cover.Descendants().Single(e => (string?)e.Attribute("Source") == Scope).Remove();
            Assert.Throws<AssertionException>(() => CheckView("CoverDialog.xaml", cover));
        });

        Test("MoviePilot 站点、下载和其他来源的文字与图标继承按钮交互态前景", () =>
        {
            foreach (var (view, name) in new[] { ("MoviePilotSitePicker", "ChooseSites"), ("MoviePilotDownloadDialog", "ToggleDownloadAdvanced"),
                ("MoviePilotResourceBrowser", "MoreSources"), ("MoviePilotResourceBrowser", "OpenTorrentPage"),
                ("MoviePilotMoreSourcesDialog", "OpenSourcePage") })
            {
                var button = XElement.Load(Shell("Views", view + ".xaml")).Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);
                CheckButtonContent(button);
                var icon = button.Descendants().Single(e => e.Name.LocalName == "FontIcon");
                icon.SetAttributeValue("Foreground", "{ThemeResource EgAccentBrush}");
                Assert.Throws<AssertionException>(() => CheckButtonContent(button), name);
                if (name is "OpenTorrentPage" or "OpenSourcePage") continue;
                icon.Attribute("Foreground")!.Remove();
                var text = button.Descendants().Single(e => e.Name.LocalName == "TextBlock");
                Assert.Equal("{StaticResource EgCaptionFontSize}", (string?)text.Attribute("FontSize"), name);
                text.SetAttributeValue("Style", "{StaticResource EgCaptionStyle}");
                Assert.Throws<AssertionException>(() => CheckButtonContent(button), name);
            }

            static void CheckButtonContent(XElement button)
            {
                foreach (var child in button.Descendants().Where(e => e.Name.LocalName is "TextBlock" or "FontIcon"))
                    Assert.True(child.Attribute("Foreground") is null && child.Attribute("Style") is null,
                        (string?)button.Attribute(X + "Name") + "/" + child.Name.LocalName + " 覆盖了原生悬停、按下或禁用前景");
            }
        });

        Test("媒体库输入与原生模板键同源，局部主题不污染设置与播放器", () =>
        {
            var styles = Theme("Styles");
            var controls = Theme("DialogControls");
            // SDK generic.xaml 的 DefaultExpanderStyle 并未导出到应用的资源查找范围。
            foreach (var key in new[] { "EgPanelExpanderStyle", "EgPanelDropDownButtonStyle" })
            {
                var native = Resource(styles, key);
                Assert.True(native.Attribute("BasedOn") is null, key);
                Assert.False(native.Elements().Any(e => (string?)e.Attribute("Property") == "Template"), key);
            }
            Assert.Equal("True", Setter(Resource(styles, "EgPanelTimePickerStyle"), "local:DialogControls.AlignTimeButton"));
            var projection = File.ReadAllText(Shell("Views", "DialogControls.cs"));
            Assert.Contains("face.SetBinding(ContentPresenter.BackgroundProperty, FromPicker(nameof(picker.Background)))", projection);
            Assert.Contains("face.SetBinding(ContentPresenter.BorderBrushProperty, FromPicker(nameof(picker.BorderBrush)))", projection);
            Assert.Equal("{StaticResource DefaultRadioMenuFlyoutItemStyle}", (string?)Resource(styles, "EgPanelRadioMenuItemStyle").Attribute("BasedOn"));
            foreach (var key in new[] { "EgPanelMenuItemStyle", "EgPanelSubMenuItemStyle", "EgPanelRadioMenuItemStyle" })
                Assert.Equal("{StaticResource EgPanelMenuRowPadding}", Setter(Resource(styles, key), "Padding"));
            Assert.False(styles.Descendants().Any(e => (string?)e.Attribute(X + "Key") == "EgContinueMenuItemStyle"));
            Assert.False(Resource(styles, "EgPanelSwitchStyle").Elements().Any(e => (string?)e.Attribute("Property") == "HeaderTemplate"));
            Assert.Equal("{StaticResource EgPanelInlineLabelStyle}", (string?)Resource(styles, "EgPanelDateHeaderTemplate").Elements().Single().Attribute("Style"));
            Assert.False(XElement.Load(Shell("App.xaml")).Descendants().Any(e => (string?)e.Attribute("Source") == Scope));
            Assert.True(controls.Descendants().Any(e => (string?)e.Attribute("Source") == Options));
            foreach (var (type, parent) in new[] { ("TextBox", "EgTextBoxStyle"), ("ComboBox", "EgComboBoxStyle"),
                ("CalendarDatePicker", "DefaultCalendarDatePicker"), ("TimePicker", "") })
            {
                var key = "EgPanel" + type + "Style";
                var style = Resource(styles, key);
                Assert.Equal(type, (string?)style.Attribute("TargetType"));
                Assert.Equal(parent.Length == 0 ? null : "{StaticResource " + parent + "}", (string?)style.Attribute("BasedOn"));
                Assert.Equal(type == "TextBox" ? "{ThemeResource TextControlBackground}" : "{ThemeResource ComboBoxBackground}", Setter(style, "Background"));
                Assert.Equal("{ThemeResource TextControlBorderBrush}", Setter(style, "BorderBrush"));
                Assert.Equal("{StaticResource EgCardBorderThickness}", Setter(style, "BorderThickness"));
                Assert.Equal("{StaticResource EgPickerRowHeight}", Setter(style, "MinHeight"));
                Assert.False(style.Descendants().Any(e => e.Name.LocalName == "ControlTemplate"));
                var implicitStyle = controls.Elements().Single(e => (string?)e.Attribute("TargetType") == type);
                Assert.Equal("{StaticResource " + key + "}", (string?)implicitStyle.Attribute("BasedOn"));
                Assert.Equal(type == "CalendarDatePicker" ? "{StaticResource EgPanelDateHeaderTemplate}" : "{StaticResource EgPanelFieldHeaderTemplate}",
                    Setter(implicitStyle, "HeaderTemplate"));
            }
            Assert.Equal("{StaticResource EgSelectionItemStyle}", Setter(Resource(styles, "EgPanelComboBoxStyle"), "ItemContainerStyle"));
            Assert.Equal("{StaticResource EgPanelFieldLabelStyle}", (string?)Resource(styles, "EgPanelFieldHeaderTemplate").Elements().Single().Attribute("Style"));
            foreach (var key in new[] { "TextBoxTopHeaderMargin", "ComboBoxTopHeaderMargin", "TimePickerTopHeaderMargin", "ToggleSwitchTopHeaderMargin" })
                Assert.Equal("0", Resource(controls, key).Value, key);
            foreach (var theme in new[] { "Light", "Dark" })
            {
                var dict = Resource(controls, theme);
                foreach (var kind in new[] { "CalendarDatePicker", "TimePickerButton" })
                {
                    Assert.Equal("EgControlFillSecondaryBrush", (string?)Resource(dict, kind + "BackgroundPointerOver").Attribute("ResourceKey"));
                    Assert.Equal("EgControlFillTertiaryBrush", (string?)Resource(dict, kind + "BackgroundPressed").Attribute("ResourceKey"));
                }
                var choices = Resource(Theme("FormInputs"), theme);
                foreach (var state in new[] { "PointerOver", "Pressed" })
                {
                    var key = "ComboBoxBorderBrush" + state;
                    Assert.False(dict.Elements().Any(e => (string?)e.Attribute(X + "Key") == key), $"{theme}/{key} 遮蔽了共享单选边线");
                    Assert.Equal("EgControlStrokeSecondaryBrush", (string?)Resource(choices, key).Attribute("ResourceKey"));
                    foreach (var kind in new[] { "CalendarDatePicker", "TimePickerButton" })
                        Assert.Equal("EgControlStrokeSecondaryBrush", (string?)Resource(dict, kind + "BorderBrush" + state).Attribute("ResourceKey"));
                }
                foreach (var key in new[] { "ExpanderHeaderBorderPointerOverBrush", "ExpanderHeaderBorderPressedBrush" })
                    Assert.Equal("EgBorderStrongBrush", (string?)Resource(dict, key).Attribute("ResourceKey"), theme + "/" + key);
                Assert.False(dict.Elements().Any(e => (string?)e.Attribute(X + "Key") == "TextControlBackgroundFocused"));
            }
            Assert.True(Resource(controls, "HighContrast").Elements().All(entry => (string?)entry.Attribute(X + "Key") is
                "EgPanelAccentSurfaceBrush" or "EgPanelSelectedCardStrokeBrush" or "EgPanelRowCaptionOpacity"
                or "EgPanelSuccessIconStyle" or "EgPanelDangerIconStyle" or "EgPanelListMetricStyle"
                or "EgPanelPromotionBackgroundBrush"), "原生交互色由系统高对比度模板接管");
            Assert.Equal("EgListRowCornerRadius", (string?)Resource(controls, "ListViewItemCornerRadius").Attribute("ResourceKey"));
            Assert.Equal("EgListRowCornerRadius", (string?)Resource(controls, "GridViewItemCornerRadius").Attribute("ResourceKey"));
        });

        Test("MoviePilot 季卡与筛选标签的高对比度底色避开标题、开关和选中边线", () =>
        {
            var controls = Theme("DialogControls");
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var dictionary = Resource(controls, theme);
                Assert.Equal("EgAccentMutedBrush", (string?)Resource(dictionary, "EgPanelAccentSurfaceBrush").Attribute("ResourceKey"));
                Assert.Equal("Transparent", (string?)Resource(dictionary, "EgPanelSelectedCardStrokeBrush").Attribute("Color"));
            }
            var contrast = Resource(controls, "HighContrast");
            Assert.Equal("{ThemeResource SystemColorWindowColor}", (string?)Resource(contrast, "EgPanelAccentSurfaceBrush").Attribute("Color"));
            Assert.Equal("{ThemeResource SystemColorHighlightColor}", (string?)Resource(contrast, "EgPanelSelectedCardStrokeBrush").Attribute("Color"));
            var picker = XElement.Load(Shell("Views", "MoviePilotSeasonPicker.xaml"));
            var selection = Named(picker, "SeasonSelection");
            Assert.Equal("{ThemeResource EgPanelSelectedCardStrokeBrush}", (string?)selection.Attribute("BorderBrush"));
            Assert.Equal("{StaticResource EgOutlineThickness}", (string?)selection.Attribute("BorderThickness"));
            Assert.Equal("{x:Bind SelectedVisibility, Mode=OneWay}", (string?)selection.Attribute("Visibility"));
            var group = Named(picker, "EpisodeGroupSelection");
            Assert.Null(group.Attribute("BorderBrush"));
            Assert.Equal("{x:Bind CurrentVisibility}", (string?)group.Attribute("Visibility"));
            var frame = Named(picker, "PickEpisodeGroup").Descendants().Single(e => (string?)e.Attribute("Style") == "{StaticResource EgFrameActiveStyle}");
            Assert.Equal("Transparent", (string?)frame.Attribute("Background"));
            Assert.Equal("{x:Bind CurrentVisibility}", (string?)frame.Attribute("Visibility"));
            var seasons = XElement.Load(Shell("Views", "MoviePilotMediaSeasonsView.xaml"));
            var current = Named(seasons, "SwitchEpisodeGroup").Descendants().Single(e => (string?)e.Attribute("Visibility") == "{x:Bind CurrentVisibility}");
            Assert.Equal("Border", current.Name.LocalName);
            Assert.Equal("24", (string?)current.Attribute("Width"));
            Assert.Equal("3", (string?)current.Attribute("Height"));
            Assert.Equal("Bottom", (string?)current.Attribute("VerticalAlignment"));
            Assert.Equal("{ThemeResource EgAccentBrush}", (string?)current.Attribute("Background"));
            Assert.Equal("{StaticResource EgDialogSecondaryButtonStyle}", (string?)Named(seasons, "RefreshSeasonFiles").Attribute("Style"));
            Assert.Equal("{ThemeResource EgPanelAccentTextBrush}", (string?)Named(seasons, "SeasonHeaderStatus").Attribute("Foreground"));
            var rating = picker.Descendants().Single(e => (string?)e.Attribute("Visibility") == "{x:Bind RatingVisibility}");
            var query = Named(XElement.Load(Shell("Views", "MoviePilotSeriesReorganizeDialog.xaml")), "SeriesQuery").Parent!;
            foreach (var text in picker.Descendants().Concat(query.Descendants()).Where(e => e.Name.LocalName == "TextBlock"))
            {
                switch ((string?)text.Attribute("Text"))
                {
                    case "{x:Bind Label}": case "{x:Bind PickerTitle}": CheckText(text, "EgBodyStyle"); break;
                    case "{x:Bind PickerSummary}":
                    case "{x:Bind RatingText}":
                    case "{x:Bind ViewModel.Query, Mode=OneWay}":
                        CheckText(text, "EgPanelCardCaptionStyle"); break;
                }
            }
            var lowContrast = new XElement(rating.Elements().Single());
            lowContrast.SetAttributeValue("Foreground", "{ThemeResource EgAccentBrush}");
            Assert.Throws<AssertionException>(() => CheckText(lowContrast, "EgPanelCardCaptionStyle"));
            Assert.Equal("{StaticResource EgBodyStyle}", (string?)Resource(Theme("Styles"), "EgPanelCardCaptionStyle").Attribute("BasedOn"));
            static void CheckText(XElement text, string style)
            {
                Assert.Equal("{StaticResource " + style + "}", (string?)text.Attribute("Style"));
                Assert.Null(text.Attribute("Foreground"));
            }
            var queryStyle = Resource(controls, "EgPanelQueryBadgeStyle");
            Assert.Equal("{StaticResource EgPanelScopeBadgeStyle}", (string?)queryStyle.Attribute("BasedOn"));
            Assert.Equal("{ThemeResource EgPanelAccentSurfaceBrush}", Setter(queryStyle, "Background"));
            CheckQuery(query);
            var wrong = new XElement(query);
            wrong.SetAttributeValue("Background", "{ThemeResource EgAccentMutedBrush}");
            Assert.Throws<AssertionException>(() => CheckQuery(wrong));
            static void CheckQuery(XElement badge)
            {
                Assert.Equal("{StaticResource EgPanelQueryBadgeStyle}", (string?)badge.Attribute("Style"));
                Assert.Null(badge.Attribute("Background"));
            }
            foreach (var surface in new[] { group, selection, rating })
            {
                CheckSurface(surface);
                var broken = new XElement(surface);
                broken.SetAttributeValue("Background", "{ThemeResource EgAccentMutedBrush}");
                Assert.Throws<AssertionException>(() => CheckSurface(broken));
            }

            static void CheckSurface(XElement surface) => Assert.Equal("{ThemeResource EgPanelAccentSurfaceBrush}", (string?)surface.Attribute("Background"));
        });

        Test("MoviePilot 记录、预览、筛选分组共用圆角与内距，范围标签的大小只定义一次", () =>
        {
            var styles = Theme("Styles");
            var record = Resource(styles, "EgPanelRecordSurfaceStyle");
            Assert.Equal("{ThemeResource EgSurfaceAltBrush}", Setter(record, "Background"));
            Assert.Equal("{StaticResource EgCardCornerRadius}", Setter(record, "CornerRadius"));
            var group = Resource(styles, "EgPanelGroupCardStyle");
            Assert.Equal("{StaticResource EgPanelRecordSurfaceStyle}", (string?)group.Attribute("BasedOn"));
            Assert.Equal("{ThemeResource EgBorderBrush}", Setter(group, "BorderBrush"));
            Assert.Equal("{StaticResource EgCardBorderThickness}", Setter(group, "BorderThickness"));
            Assert.Equal("16", Resource(styles, "EgPanelGroupPadding").Value);
            Assert.Equal("{StaticResource EgPanelGroupPadding}", Setter(group, "Padding"));
            var controls = Theme("DialogControls");
            var badge = Resource(controls, "EgPanelScopeBadgeStyle");
            Assert.Equal("10,5", Setter(badge, "Padding"));
            Assert.Equal("{StaticResource EgCornerBadgeCornerRadius}", Setter(badge, "CornerRadius"));
            Assert.Equal("{ThemeResource EgSurfaceAltBrush}", Setter(badge, "Background"));
            foreach (var (file, role, count) in new[]
            {
                ("ResourceFilter", "GroupCard", 1), ("MediaManagement", "ScopeBadge", 3), ("SeriesReorganize", "QueryBadge", 1),
                ("Reorganize", "Confirmation", 1), ("Reorganize", "RecordSurface", 1), ("MediaManagement", "RecordSurface", 1),
                ("SeriesReorganize", "RecordSurface", 1)
            })
            {
                var view = XElement.Load(Shell("Views", "MoviePilot" + file + "Dialog.xaml"));
                var cards = view.Descendants().Where(e => (string?)e.Attribute("Style") == "{StaticResource EgPanel" + role + "Style}").ToArray();
                Assert.Equal(count, cards.Length, file + role);
                foreach (var card in cards)
                {
                    var padded = role == "RecordSurface" && file != "SeriesReorganize";
                    CheckCard(card, padded);
                    foreach (var key in new[] { "Padding", "Background", "BorderBrush", "BorderThickness", "CornerRadius" })
                    {
                        var broken = new XElement(card);
                        broken.SetAttributeValue(key, "0");
                        Assert.Throws<AssertionException>(() => CheckCard(broken, padded));
                    }
                }
            }
            static void CheckCard(XElement element, bool padded)
            {
                Assert.Equal("Border", element.Name.LocalName);
                Assert.Equal(padded ? "{StaticResource EgPanelGroupPadding}" : null, (string?)element.Attribute("Padding"));
                foreach (var key in new[] { "Background", "BorderBrush", "BorderThickness", "CornerRadius" })
                    Assert.Null(element.Attribute(key));
            }
        });

        Test("海报、文件和资源菜单共用标准外壳，显式传入的详情菜单继续生效", () =>
        {
            var styles = Theme("Styles");
            var menu = Resource(styles, "EgPanelMenuPresenterStyle");
            Assert.Equal("{StaticResource DefaultMenuFlyoutPresenterStyle}", (string?)menu.Attribute("BasedOn"));
            Assert.Equal("{ThemeResource EgSurfaceBrush}", Setter(menu, "Background"));
            Assert.Equal("{ThemeResource EgBorderBrush}", Setter(menu, "BorderBrush"));
            Assert.Equal(Setter(Resource(styles, "EgMenuFlyoutPresenterStyle"), "Padding"), Setter(menu, "Padding"));
            var source = File.ReadAllText(Shell("Views", "ItemCommands.cs"));
            Assert.Contains("EgPanelMenuPresenterStyle", source);
            Assert.Contains("menu.MenuFlyoutPresenterStyle = presenterStyle", source);
            Assert.Contains("if (row.IsMultiSelect)", source);
            Assert.Contains("Entry(row.Label, \"LibrarySelectItem\", \"\\uE762\", () => select?.Invoke(card)?.Invoke(), canContinue)", source);
            Assert.Contains("if (canContinue?.Invoke() != false) invoke();", source);
            Assert.Equal(source.Split("new MenuFlyoutItem").Length, source.Split("EgPanelMenuItemStyle").Length);
            Assert.Contains("EgPanelSubMenuItemStyle", source);
            Assert.Contains("submenu.Items.Add(BuildEntry(child, invoke))", source);
            var check = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            Assert.Contains("PanelVisible(selection)", check);
            Assert.Contains("LibrarySelectItem", check);
            Assert.Contains("EgPanelMenuPresenterStyle", File.ReadAllText(Shell("Views", "FnNasLibraryFilesDialog.xaml.cs")));
            Assert.DoesNotContain("EgMoviePilotMenuItemStyle", source);
            Assert.Equal("{StaticResource EgPanelMenuItemStyle}", (string?)Resource(Theme("MoviePilotMenus"), "EgMoviePilotMenuItemStyle").Attribute("BasedOn"));
            foreach (var part in new[] { "LibraryPage.Selection", "DetailPage.Trailers", "MoviePilotSubscriptionPage.Trailer",
                "MoviePilotSubscriptionMenu", "FnNasLibraryFilesDialog.xaml" })
            {
                var code = File.ReadAllText(Shell("Views", part + ".cs"));
                Assert.Contains("DialogControls.MenuItem(", code);
                Assert.DoesNotContain("new MenuFlyoutItem ", code);
            }
            var selection = File.ReadAllText(Shell("Views", "LibraryPage.Selection.cs"));
            Assert.Contains("DialogControls.SubMenu(", selection);
            Assert.Contains("glyph: LibraryBatchMenuText.Glyph(command)", selection);
            Assert.Contains("EgPanelSubMenuItemStyle", File.ReadAllText(Shell("Views", "DialogControls.cs")));
            var batch = XElement.Load(Shell("Views", "LibraryPage.xaml")).Descendants().Single(e => (string?)e.Attribute(X + "Name") == "LibraryBatchMenu");
            Assert.Equal("{StaticResource EgPanelMenuPresenterStyle}", (string?)batch.Attribute("MenuFlyoutPresenterStyle"));
            Assert.Equal("BottomEdgeAlignedRight", (string?)batch.Attribute("Placement"), "右侧批量操作须为播放子菜单留出整列空间");
            Assert.Equal("AppBarButton.Flyout", batch.Parent?.Name.LocalName);
            foreach (var page in new[] { "MoviePilotSubscriptionPage", "MoviePilotSubscriptionWallView" })
                foreach (var row in XElement.Load(Shell("Views", page + ".xaml")).Descendants().Where(e => e.Name.LocalName == "MenuFlyoutItem"))
                    Assert.Equal("{StaticResource EgPanelMenuItemStyle}", (string?)row.Attribute("Style"), page);
        });

        Test("MoviePilot 搜索结果和独立字幕入口共用可编辑路径弹窗，取消不提交", () =>
        {
            foreach (var view in new[] { "MoviePilotSubtitlePanel", "MoviePilotResourcePanel" })
            {
                var list = Named(XElement.Load(Shell("Views", view + ".xaml")), "SubtitleResults");
                Assert.Equal("ListView", list.Name.LocalName);
                Assert.Equal("{x:Bind ViewModel.Subtitles, Mode=OneWay}", (string?)list.Attribute("ItemsSource"));
                Assert.Equal("{StaticResource EgScrollBarLane}", (string?)list.Attribute("Padding"));
                Assert.Equal("{StaticResource EgPanelListItemStyle}", (string?)list.Attribute("ItemContainerStyle"));
                var download = Named(list, "DownloadMediaSubtitle");
                Assert.Equal("Button", download.Name.LocalName);
                Assert.Equal("{x:Bind DownloadCommand}", (string?)download.Attribute("Command"));
                Assert.Equal("{x:Bind DownloadLabel, Mode=OneWay}", (string?)download.Attribute("Content"));
                Assert.Equal("{StaticResource EgDialogSecondaryButtonStyle}", (string?)download.Attribute("Style"));
                var caller = File.ReadAllText(Shell("Views", view + ".xaml.cs"));
                Assert.Contains("MoviePilotSubtitlePathDialog.ShowAsync(this, service, paths, token)", caller);
                Assert.DoesNotContain("new ComboBox", caller);
            }
            var path = File.ReadAllText(Shell("Views", "MoviePilotSubtitlePathDialog.cs"));
            Assert.Contains("IsEditable = true", path);
            Assert.Contains("DefaultButton = ContentDialogButton.Close", path);
            Assert.Contains("MoviePilotDialog.ShowAsync(dialog, service)", path);
            Assert.Contains("ContentDialogResult.Primary && !token.IsCancellationRequested ? path.Text : null", path);
        });

        Test("MoviePilot 两个字幕列表的三主题探针均滚到末条，调用真实下载键并取消路径", () =>
        {
            var search = Probe("PosterMoviePilot").Split("private Task PosterSearchAsync() => InPosterThemesAsync")[1]
                .Split("private Task PosterSubscriptionsAsync()")[0];
            Assert.Contains("await CheckPosterSubtitleResultsAsync(tag, dialog, subtitleFixture, subtitleService, subs)", search);
            var rows = search.Split("private async Task CheckPosterSubtitleResultsAsync")[1];
            foreach (var key in new[] { "candidate.OpenCommand", "InvokeButton(open!)", "InvokeButton(retry)", "Subtitles: true",
                "CheckResultsAsync(dialog, panel, \"search-subtitle\", 1)", "CheckResultsAsync(resources, resources, \"resource-subtitle\", 2)",
                "RequireBodyLane(list)", "presenter.Padding == list.Padding", "list.ScrollIntoView(row)", "scroll.VerticalOffset > 0 && InView()",
                "DownloadMediaSubtitle", "ReferenceEquals(action.Command, row.DownloadCommand)", "InvokeButton(action)",
                "SubtitleSavePath", "MoviePilotOperationState.Working", "FooterButton(path, \"CloseButton\")", "InvokeButton(cancel)",
                "await row.DownloadCommand.ExecutionTask!", "MoviePilotOperationState.Idle", "server.MutationAttempts == 0",
                "poster-{tag}-{name}-results.png", "poster-{tag}-{name}-path.png", "RequirePosterControls(host,", "RequirePosterControls(path," })
                Assert.Contains(key, rows);
            Assert.DoesNotContain("ChooseSubtitlePath =", rows);
            Assert.DoesNotContain("DownloadCommand.Execute", rows);
            var fixture = Probe("MoviePilotClientFeatures");
            Assert.Contains("SubtitleResultCount { get; init; } = 1", fixture);
            Assert.Contains("MutationAttempts++", fixture);
            Assert.Contains("PathReads++", fixture);
        });

        Test("识别结果、下载匹配和整理确认沿真实控件进入，返回或取消均无提交", () =>
        {
            var identify = Probe("PosterDialogs");
            Assert.Contains("inspect: () => CheckIdentifyStagesAsync(tag, identify, item.Name)", identify);
            var stages = identify.Split("private async Task CheckIdentifyStagesAsync")[1].Split("private async Task ")[0];
            foreach (var step in new[] { "ClickDialogPrimary(dialog)", "dialog.Candidates.Count == 1", "b.Tag is IdentifyCandidate",
                "MetadataInvoke(choice)", "ReplaceImages", "replace.IsChecked == true", "query.Text == title && !dialog.Touched",
                "poster-{tag}-identify-results.png", "poster-{tag}-identify-confirm.png" })
                Assert.Contains(step, stages);
            Assert.Equal(2, stages.Split("MetadataInvoke(FooterButton(dialog, \"SecondaryButton\"))").Length - 1);
            Assert.Equal(2, stages.Split("RequirePosterControls(dialog,").Length - 1);
            var pilot = Probe("PosterMoviePilot");
            foreach (var step in new[] { "dialog => CheckDownloadMatchesAsync(tag,", "InvokeButton(submit)", "DownloadMediaMatches",
                "list.ItemContainerStyle == PanelToken<Style>(\"EgPanelListItemStyle\")", "model.Matches[0].Confirmation",
                "GET /api/v1/media/search?", "POST /api/v1/download", "poster-{tag}-download-matches.png",
                "inspect: () => CheckOrganizeConfirmationAsync(tag, transfer, api)", "InvokeStorageProbeButton(dialog, \"PreviewButton\")",
                "PanelVisible(card)", "check.IsChecked == true && submit.IsEnabled && queue.IsEnabled", "poster-{tag}-organize-confirm.png",
                "check.IsChecked == false && !submit.IsEnabled && !queue.IsEnabled", "api.Previews.Count == 1 && api.Writes.Count == 0" })
                Assert.Contains(step, pilot);
            var controls = Probe("DialogControls");
            Assert.Contains("or \"ConfirmationPanel\"", controls);
            Assert.Contains("var compact = card.Name == \"RemoveConfirmation\"", controls);
            Assert.Contains("card.Padding == PanelToken<Thickness>(compact ? \"EgDialogButtonPadding\" : \"EgPanelGroupPadding\")", controls);
        });

        Test("动态季集字段只有一行标题，文件行、复制和删除标记有可读名称，探针实际打开行菜单", () =>
        {
            var episodes = File.ReadAllText(Shell("Views", "FnNasManageEpisodesDialog.xaml.cs"));
            Assert.Contains("TextBox NumberInput(", episodes);
            Assert.Contains("var caption = UiText.Translate(label);", episodes);
            Assert.Contains("Header = caption", episodes);
            Assert.Contains("AutomationProperties.SetName(box, caption)", episodes);
            Assert.Contains("Tag = label", episodes);
            Assert.DoesNotContain("StackPanel NumberInput(", episodes);
            foreach (var (source, button) in new[] { ("FnNasManageEpisodesDialog.xaml", "toggle"),
                ("JellyfinMediaInfoDialog", "copy"), ("FnNasLibraryFilesDialog.xaml", "more") })
                Assert.Contains("DialogControls.LabelIcon(" + button, File.ReadAllText(Shell("Views", source + ".cs")));
            var controls = File.ReadAllText(Shell("Views", "DialogControls.cs"));
            Assert.Contains("AutomationProperties.SetName(", controls);
            Assert.Contains("ToolTipService.SetToolTip(", controls);
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            Assert.Contains("CheckFileMenuAsync(", probe);
            Assert.Contains("FnNasFileMore", probe);
            Assert.Contains("TextBoxAutomationPeer(", probe);
        });

        Test("海报弹窗在实际浏览窗口缩小再还原，检查滚动末行、焦点、底栏与独立遮罩", () =>
        {
            var probe = Probe("PosterDialogs");
            foreach (var part in new[] { "CheckPosterViewportAsync(tag, \"editor\", editor, 540, 680", "CheckPosterViewportAsync(tag, \"trailer\", preview, 600, 560",
                "DialogDismiss.Overlay(", "DialogDismiss.Surface(", "HostWindow.BrowseTitleBarHeight(", "DialogBounds.GetTitleBarGap(",
                "ProbeCaptureGuard.RequireDialogHeight(", "LockItemSwitch", "RequireBodyLane(scroll)", "last.Focus(FocusState.Keyboard)",
                "ScrollProbeAsync(scroll, scroll.ScrollableHeight)", "viewport-{tag}-editor-end.png", "poster-viewport.txt", "restored" })
                Assert.Contains(part, probe);
            var progress = Probe("MoviePilotSearchDialog");
            Assert.Contains("CheckPosterViewportAsync(tag, \"search\", dialog, 640, 560", progress);
            Assert.Contains("viewport-{tag}-search-short.png", progress);
            Assert.Contains("SearchDialogCommands", probe);
            Assert.Contains("SearchDialogSurface", probe);
        });

        Test("详情更多中的预告网页外框使用弹窗角色，可在未初始化网页会话时加载", () =>
        {
            var view = File.ReadAllText(Shell("Views", "YouTubePlayerDialog.cs"));
            Assert.Contains("Create(root, title, web, out var browser)", view);
            Assert.Contains("DefaultButton = ContentDialogButton.Close", view);
            Assert.Contains("EgDialogSecondaryButtonStyle", view);
            Assert.Contains("EgPanelHintStyle", view);
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            Assert.Contains("YouTubePlayerDialog.Create(", probe);
            Assert.DoesNotContain("root.Size.Height -", view);
            Assert.DoesNotContain("ContentDialogMinWidth", view);
            Assert.DoesNotContain("MaxWidth =", view);
            Assert.Contains("dialog.Resources[\"ContentDialogMaxWidth\"] = 1080d", view);
            Assert.Contains("ProbeCaptureGuard.RequireDialogWidth(", probe);
            Assert.Contains("TrailerFrame-narrow", probe);
            Assert.Contains("RequireTrailerFrame(", probe);
            Assert.DoesNotContain("YouTubePlayerDialog.ShowAsync", probe);
            Assert.DoesNotContain("new WebView2", probe);
        });

        Test("海报三主题须从 AniBT 实际番剧卡看到两组发布、三行图标并取消同窗下载", () =>
        {
            var search = XElement.Load(Shell("Views", "AniBtSearchPanel.xaml"));
            var results = search.Descendants().Single(n => (string?)n.Attribute(X + "Name") == "AnimeResults");
            Assert.Equal("OnAnimeItemInvoked", (string?)results.Attribute("ItemInvoked"));
            var scroll = search.Descendants().Single(n => (string?)n.Attribute(X + "Name") == "AnimeDetailScroll");
            Assert.Equal(Lane, (string?)scroll.Attribute("Padding"));
            Assert.True(scroll.Descendants().Any(n => (string?)n.Attribute(X + "Name") == "ResourceBrowser"));
            var browser = XElement.Load(Shell("Views", "AniBtResourceBrowser.xaml"));
            var group = browser.Descendants().Single(n => (string?)n.Attribute(X + "Name") == "ReleaseGroup");
            Assert.Equal("Expander", group.Name.LocalName);
            Assert.True(group.Descendants().Any(n => (string?)n.Attribute("ItemTemplate") == "{StaticResource ReleaseTemplate}"));
            var actions = browser.Descendants().Single(n => (string?)n.Attribute(X + "Name") == "ReleaseActions").Elements().ToArray();
            Assert.Equal(2, actions.Length);
            Assert.Equal("{x:Bind OpenDetailsCommand}", (string?)actions[0].Attribute("Command"));
            Assert.Equal("{x:Bind DownloadCommand}", (string?)actions[1].Attribute("Command"));
            foreach (var action in actions) Assert.Equal("{StaticResource EgPanelIconButtonStyle}", (string?)action.Attribute("Style"));
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterMoviePilot.cs"))
                .Split("private Task PosterSearchAsync()")[1].Split("private Task PosterSubscriptionsAsync()")[0];
            foreach (var token in new[] { "await CheckPosterAnimeAsync(", "new ItemContainerAutomationPeer(card).Invoke()",
                "RequireBodyLane(scroll)", "await capture(\"anibt-detail\")", "tabs.SelectedIndex = 1", "group.IsExpanded",
                "RequirePanelIcon(action)", "await capture(\"anibt-releases\")", "MetadataInvoke(download)",
                "search-anibt-download", "RequirePosterControls(child, sample,", "DialogDismiss.TemplatePart(child, \"CloseButton\")",
                "!resource.DownloadCommand.IsRunning", "resource.State == MoviePilotDownloadState.Idle", "server.MutationAttempts == 0" })
                Assert.Contains(token, probe);
        });

        Test("海报 AniBT 用独立的番剧详情回执生成三行资源，下载框读到选项后才允许截图", () =>
        {
            var fixture = Probe("AniBt").Split("private sealed class AniBtMoviePilotProbeServer")[1].Split("private sealed class AniBtProbeServer")[0];
            var read = fixture.IndexOf("EnableBangumi && path.EndsWith(\"/media/123\"", StringComparison.Ordinal);
            var reject = fixture.IndexOf("throw new InvalidOperationException(\"AniBT 搜索和取消确认不得发送写请求\")", StringComparison.Ordinal);
            Assert.True(reject >= 0 && reject < read);
            Assert.Contains("Query(request, \"media_source\") == \"bangumi\"", fixture);
            Assert.Contains("Query(request, \"type_name\") == \"电视剧\"", fixture);
            var probe = Probe("PosterMoviePilot");
            Assert.Contains("new AniBtMoviePilotProbeServer { EnableBangumi = true }", probe);
            Assert.Contains("vm.Browser.Rows.Count == 3 && vm.Browser.ProgressGroups.Count == 2", probe);
            Assert.Contains("row.Resource is { MediaSource: \"bangumi\", MediaId: \"123\", MediaType: \"电视剧\" }", probe);
            Assert.Contains("!child.ViewModel.NoticeOpen && child.ViewModel.Downloaders.Count == 3", probe);
            Assert.Contains("child.ViewModel.Paths.SequenceEqual([\"/downloads/anime\"])", probe);
        });

        Test("多主题实屏包含匹配候选、两种整面确认、识别下拉和搜索海报上的真实标签", () =>
        {
            var probes = string.Join("\n", new[] { "PosterDialogs", "PosterMoviePilot", "DialogControls" }
                .Select(part => File.ReadAllText(Shell("ShellNavigationProbe." + part + ".cs"))));
            foreach (var input in new[] { "match.IsPrimaryButtonEnabled", "results.SelectedIndex = 0", "RequireCandidateCaptions(",
                "episode-confirm", "CheckFileMenuAsync(tag, files, confirmDelete: true)", "CheckStatusIcons(",
                "RequireSelectionCornersAsync(choice,", "anime-choice", "search-media", "EgMediaCaptionForegroundBrush",
                "CombinedStates", "RequirePanelText(text, highContrast)" }) Assert.Contains(input, probes);
            var actions = File.ReadAllText(Shell("ShellNavigationProbe.AniBt.cs")).Split("void CheckReleaseRow(")[1].Split("async Task SizeAsync(")[0];
            Assert.Contains("RequirePanelIcon(button)", actions);
            Assert.Contains("GetAutomationId", actions);
            Assert.Contains("RequirePanelIcon(stateButton)", File.ReadAllText(Shell("ShellNavigationProbe.AniBt.cs")));
            var covers = File.ReadAllText(Shell("ShellNavigationProbe.Covers.cs"));
            Assert.Contains("RequirePanelIcon(upload)", covers);
            Assert.Contains("RequirePanelIcon(search)", covers);
            Assert.Contains("AutomationProperties.GetName(search)", covers);
            var manual = File.ReadAllText(Shell("ShellNavigationProbe.ManualOrganize.cs"));
            Assert.Contains("RequirePanelClose(button)", manual);
            Assert.Contains("button.ActualWidth >= 40 && button.ActualHeight >= PanelRowHeight", manual);
            Assert.Equal("36", Resource(Theme("Styles"), "EgSpace2XL").Value.Trim());
        });

        Test("飞牛整面确认层先盖住正文，再显示圆角细描边", () =>
        {
            foreach (var page in new[] { "FnNasLibraryFilesDialog", "FnNasManageEpisodesDialog" })
            {
                var view = XElement.Load(Shell("Views", page + ".xaml"));
                var cover = view.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "ConfirmPanel");
                Assert.Equal("{ThemeResource EgSurfaceBrush}", (string?)cover.Attribute("Background"), page);
                Assert.True(cover.Attribute("CornerRadius") is null && cover.Attribute("Style") is null, page);
                var card = cover.Elements().Single();
                Assert.Equal("{StaticResource EgPanelSurfaceStyle}", (string?)card.Attribute("Style"), page);
                Assert.Equal("{StaticResource EgPanelPadding}", (string?)card.Attribute("Padding"), page);
                Assert.True(card.Descendants().Any(e => (string?)e.Attribute(X + "Name") == "ConfirmTitle"), page);
            }
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.DialogControls.cs"));
            Assert.Contains("RequireConfirmationCover(", probe);
            Assert.Contains("cover.CornerRadius == default", probe);
        });

        Test("发行日期收起清除键时一并收回列间距，重新选日期后还原", () =>
        {
            var view = XElement.Load(Shell("Views", "EmbyMetadataDialog.xaml"));
            var picker = Named(view, "PremiereDatePicker");
            Assert.True(picker.Parent == Named(view, "ClearPremiereDate").Parent);
            Assert.Equal("{StaticResource EgSpaceS}", (string?)picker.Parent!.Attribute("ColumnSpacing"));
            var code = File.ReadAllText(Shell("Views", "EmbyMetadataDialog.xaml.cs"));
            Assert.Contains("Grid.SetColumnSpan(PremiereDatePicker, hasDate ? 1 : 2)", code);
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            foreach (var part in new[] { "var dateWidth = dateFrame.ActualWidth", "clear.ActualWidth + dateRow.ColumnSpacing",
                "dateFrame.ActualWidth - dateRow.ActualWidth", "date.Date = initialDate", "dateFrame.ActualWidth - dateWidth" })
                Assert.Contains(part, probe);
        });

        Test("影视菜单探针按来源核对网页入口并实际点击保留的媒体信息和列表播放", () =>
        {
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            var guard = probe.Split("private static void RequireStreamlinedItemMenu(")[1]
                .Split("private async Task CheckPosterQueueAsync")[0];
            CheckGuard(guard);
            foreach (var command in new[] { "Details", "MediaInfo", "MoreMediaInfo", "OpenSeason", "OpenSeries" })
                Assert.Throws<AssertionException>(() => CheckGuard(guard.Replace("ItemCommand." + command, "ItemCommand.Delete", StringComparison.Ordinal)));
            Assert.Contains("RequireStreamlinedItemMenu(menu.Items, item);", probe);
            var fill = probe.Split("private async Task CheckPosterMenuFillAsync")[1];
            Assert.Contains("RequireStreamlinedItemMenu(menu.Items, card.Item);", fill);
            var plex = fill.Split("ItemCommand[] plexRows = [")[1].Split("];")[0];
            Assert.Contains("ItemCommand.MediaInfo", plex);
            Assert.Contains("ItemCommand.RefreshMetadata", plex);
            var emby = File.ReadAllText(Shell("ShellNavigationProbe.EmbyCardMenu.cs"));
            Assert.Contains("RequireStreamlinedItemMenu(MenuItems(), card.Card!.Item);", emby);
            Assert.Contains("RequireStreamlinedItemMenu(MenuItems(), boxItem);", emby);
            Assert.Contains("ItemCommands.Run(ItemCommand.MediaInfo, fixture.Session, fixture.Actions, page, card.Card!);", emby);
            Assert.DoesNotContain("MenuItems().Single(row => row.Tag is ItemCommand.MediaInfo)", emby);
            foreach (var check in new[] { "CheckEmbyWebNavigationAsync", "没有实际列表仍显示从这里播放",
                "Single(row => row.Tag is ItemCommand.PlayAllFromHere)", "Single(row => row.Tag is ItemCommand.OpenSeason)",
                "无 SeasonId 的单集显示打开所属季", "文件夹仍显示从这里播放" }) Assert.Contains(check, emby);
            var plexProbe = File.ReadAllText(Shell("ShellNavigationProbe.PlexMenu.cs"));
            Assert.Contains("RequireStreamlinedItemMenu(items, poster.Card!.Item);", plexProbe);
            Assert.Contains("new object[] { ItemCommand.PlayFromBeginning, ItemCommand.MediaInfo }", plexProbe);
            Assert.Contains("ClickMenuItemAsync(moviePoster, \"媒体信息\")", plexProbe);
            Assert.DoesNotContain("ItemCommands.Run(ItemCommand.MediaInfo", plexProbe);
            var jellyfin = File.ReadAllText(Shell("ShellNavigationProbe.JellyfinCardMenu.cs"));
            Assert.Contains("InvokeMenu(ItemCommand.PlayAllFromHere);", jellyfin);
            Assert.Equal(2, jellyfin.Split("InvokeMenu(ItemCommand.MoreMediaInfo);").Length - 1);
            Assert.DoesNotContain("ItemCommands.Run(ItemCommand.MoreMediaInfo", jellyfin);

            static void CheckGuard(string source)
            {
                foreach (var command in new[] { "Details", "MediaInfo", "MoreMediaInfo", "OpenSeason", "OpenSeries" })
                    Assert.Contains("ItemCommand." + command, source);
                Assert.Contains("item.Source?.Connection.ServerKind == MediaServerKind.Emby", source);
                Assert.Contains("!emby || entry.Tag is not (ItemCommand.MediaInfo", source);
                Assert.Contains("!item.IsPlayable || entry.Tag is not (ItemCommand.Play or ItemCommand.RestartPlay)", source);
                Assert.Contains("|| item.IsFnNasResumeRecord && !entries.Any(row => row.Tag is ItemCommand.PlayFromBeginning)", source);
                Assert.Contains("!entries.Any(row => row.Tag is ItemCommand.PlayFromBeginning)", source);
                Assert.Contains("RequireStreamlinedItemMenu(submenu.Items, item)", source);
            }
        });

        Test("菜单行核对正在显示的模板和窄档帧，防止只读 Setter 漏掉设备内距", () =>
        {
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            foreach (var part in new[] { "PaddingSizeStates", "DefaultPadding", "NarrowPadding", "EgPanelMenuRowPadding",
                "item.Padding", "ObjectAnimationUsingKeyFrames", "row.Padding == expectedPadding" })
                Assert.Contains(part, probe);
            var menu = Theme("MoviePilotMenus");
            var narrow = Named(menu, "NarrowPadding").Descendants().Single(e => e.Name.LocalName == "ObjectAnimationUsingKeyFrames");
            Assert.Equal("LayoutRoot", (string?)narrow.Attribute("Storyboard.TargetName"));
            Assert.Equal("Padding", (string?)narrow.Attribute("Storyboard.TargetProperty"));
            var frame = narrow.Elements().Single(e => e.Name.LocalName == "DiscreteObjectKeyFrame");
            Assert.Equal("0", (string?)frame.Attribute("KeyTime"));
            Assert.Equal("{StaticResource MenuFlyoutItemThemePaddingNarrow}", (string?)frame.Attribute("Value"));
        });

        Test("系统高对比度的文字焦点框和勾选状态读取模板对应的原生资源", () =>
        {
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.DialogControls.cs"));
            foreach (var key in new[] { "TextControlBorderThemeThicknessFocused", "CheckBoxCheckBackgroundFillChecked",
                "CheckBoxCheckGlyphForegroundChecked", "CheckedPointerOver", "CheckedPressed" })
                Assert.Contains(key, probe);
            var contrast = Resource(Theme("Palette"), "HighContrast");
            Assert.False(contrast.Elements().Any(e => (string?)e.Attribute(X + "Key") == "TextControlBorderThemeThicknessFocused"));
        });

        Test("飞牛文件和剧集确认隔离下层操作，失败时回到有提示的编辑区", () =>
        {
            foreach (var (name, list) in new[] { ("FnNasLibraryFilesDialog", "Files"), ("FnNasManageEpisodesDialog", "FileList") })
            {
                var page = XElement.Load(Shell("Views", name + ".xaml"));
                var editor = page.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "EditorArea");
                Assert.Equal("ContentControl", editor.Name.LocalName);
                Assert.True(editor.Descendants().Any(e => (string?)e.Attribute(X + "Name") == list));
                var cover = editor.ElementsAfterSelf().Single(e => (string?)e.Attribute(X + "Name") == "ConfirmPanel");
                Assert.True(cover.Descendants().Any(e => (string?)e.Attribute(X + "Name") == "ConfirmCancel"));
                var code = File.ReadAllText(Shell("Views", name + ".xaml.cs"));
                Assert.Contains("new DialogControls.Confirmation(this, EditorArea, ConfirmPanel, ConfirmCancel)", code);
                Assert.Contains("_confirmation.Show()", code);
                Assert.Contains("_confirmation.Hide()", code);
            }
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            Assert.Contains("episode-failure", probe);
            Assert.Contains("RequireConfirmationFocus(", probe);
            Assert.Contains("!PanelVisible(PanelPart<Grid>(dialog, \"CommandSpace\"))", probe);
        });

        Test("飞牛库封面保留互斥选择，窄窗可换行，切换后重新校验无图保存", () =>
        {
            var page = XElement.Load(Shell("Views", "FnNasLibraryPosterDialog.xaml"));
            var options = page.Descendants().Where(e => e.Name.LocalName == "RadioButton").ToArray();
            Assert.Equal(2, options.Length);
            Assert.Equal("MultipleOption", (string?)options[0].Attribute(X + "Name"));
            Assert.Equal("SingleOption", (string?)options[1].Attribute(X + "Name"));
            Assert.Equal("WrapRow", options[0].Parent!.Name.LocalName);
            Assert.Equal("{StaticResource EgSpaceS}", (string?)options[0].Parent!.Attribute("Spacing"));
            Assert.True(options[0].Parent == options[1].Parent);
            foreach (var option in options) CheckMode(option);
            var broken = new XElement(options[0]);
            broken.SetAttributeValue("Style", null);
            Assert.Throws<AssertionException>(() => CheckMode(broken));
            broken = new XElement(options[1]);
            broken.SetAttributeValue("GroupName", "Other");
            Assert.Throws<AssertionException>(() => CheckMode(broken));
            var probe = Probe("PosterDialogs");
            Assert.Contains("CheckLibraryPosterModeAsync(tag, poster)", probe);
            Assert.DoesNotContain("new RadioButtonAutomationPeer", probe);
            var mode = probe.Split("private static async Task CheckLibraryPosterModeAsync")[1].Split("private static void RequireCandidateCaptions")[0];
            Assert.Contains("SelectPanelRadio(single);", mode);
            Assert.Contains("SelectPanelRadio(multiple);", mode);
            Assert.Contains("FrameworkElementAutomationPeer.CreatePeerForElement(radio)", mode);
            Assert.Contains("GetPattern(PatternInterface.SelectionItem) is not ISelectionItemProvider selection", mode);
            Assert.Contains("selection.Select();", mode);
            Assert.Contains("!dialog.IsPrimaryButtonEnabled", probe);
            Assert.Contains("case RadioButton", Probe("DialogControls"));

            static void CheckMode(XElement option)
            {
                Assert.Equal("{StaticResource EgFilterChoiceStyle}", (string?)option.Attribute("Style"));
                Assert.Equal("PosterType", (string?)option.Attribute("GroupName"));
                Assert.Equal("OnModeChanged", (string?)option.Attribute("Checked"));
            }
        });

        Test("四端主菜单样本按服务能力提供多选，卡片的会话队列子菜单需打开两层且不执行命令", () =>
        {
            var flow = Probe("PosterDialogs").Split("private Task PosterMenuThemesAsync()")[1];
            Assert.Contains("var canSelect = scope.Connection.Capabilities.SupportsBatchSelection;", flow);
            Assert.Contains("select: canSelect ?", flow);
            Assert.Contains("canSelect == (kind != MediaServerKind.FnNas)", flow);
            Assert.Contains("(selection is not null) == canSelect", flow);
            Assert.Contains("await CheckPosterQueueAsync(tag, fixture, owner, card);", flow);
            Assert.Contains("playFromHere: row => ItemCommands.PlayFromHere([card], row), visible: [card]", flow);
            Assert.Contains("fixture.Actions.PlexMenu = plex.Caps;", flow);
            Assert.Contains("fixture.Actions.FnNasRemove =", flow);
            Assert.Contains("menu.Items.Any(row => row.Tag is ItemCommand.RemoveFromLibrary)", flow);
            Assert.Contains("menu.Items.Any(row => row.Tag is ItemCommand.AddToCollection)", flow);
            var queue = flow.Split("private async Task CheckPosterQueueAsync")[1].Split("private async Task CheckPosterMovieMenusAsync")[0];
            foreach (var token in new[] { "ItemCommands.Show(", "SessionVideoQueue", "ResumeVideoQueue", "ClearVideoQueue",
                "foreach (var resume in new[] { true, false })", "fixture.Actions.CanResumeVideoQueue = resume;",
                "fixture.Actions.QueueCommands == 0", "fixture.Actions.Plays == 0", "CapturePosterSubmenuAsync(", "queue-clear" })
                Assert.Contains(token, queue);
        });

        Test("三主题菜单等待 Plex 与 MoviePilot 能力到达，补齐前后复核同一张原生菜单", () =>
        {
            var flow = Probe("PosterDialogs").Split("private Task PosterMenuThemesAsync()")[1];
            var sections = flow.Split("private async Task CheckPosterMenuFillAsync(");
            Assert.Equal(2, sections.Length);
            Assert.Contains("await CheckPosterMenuFillAsync(tag, fixture, owner, card, plex);", sections[0]);
            Assert.Contains("await CheckPosterMenuFillAsync(tag, fixture, owner, card);", sections[0]);
            Assert.Contains("emby.WriteRequests == 0", sections[0]);
            var fill = sections[1].Split("private async Task CheckPosterBatchMenuAsync(")[0];
            Check(fill);
            foreach (var removed in new[] { "ItemCommand.AddToPlaylist", "NotifyPermissionsChanged(", "RaiseMoviePilotAvailabilityChanged()",
                "RequirePosterMenu(",
                "menu.Items.SequenceEqual(before)", "visible.Contains(row)", "!menu.IsOpen", "EgPanelSubMenuItemStyle" })
                Assert.Throws<AssertionException>(() => Check(fill.Replace(removed, "", StringComparison.Ordinal)), removed);

            static void Check(string text)
            {
                Assert.Equal(1, text.Split("ItemCommands.Show(").Length - 1);
                var offset = 0;
                foreach (var step in new[] { "ItemCommand.AddToPlaylist, ItemCommand.AddToCollection, ItemCommand.RefreshMetadata, ItemCommand.MediaInfo",
                    "shell.PlexMenu = null", "ItemCommands.Show(", "CheckRows();", "shell.PlexMenu = plex.Caps",
                    "NotifyPermissionsChanged(", "permission-plex-{tag}.png", "plex.Writes.Count == 0", "shell.MoviePilotEnabled = true",
                    "RaiseMoviePilotAvailabilityChanged()", "CheckRows(ItemCommand.MoviePilotSubtitles", "ItemCommand.AniBtScrape",
                    "shell.MoviePilotMediaManagementEnabled = shell.MoviePilotSmartReorganizeEnabled = true", "RaiseMoviePilotAvailabilityChanged()",
                    "permission-moviepilot-{tag}.png", "ItemCommand.MoviePilotSmartReorganize", "ItemCommand.MoviePilotDeleteAll",
                    "shell.MoviePilotSmartReorganizeEnabled = false", "RaiseMoviePilotAvailabilityChanged()", "!menu.IsOpen && OpenMenuPopups().Length == 0",
                    "fixture.Transport.Requests.Count == requests", "shell.Plays == 0 && shell.QueueCommands == 0", "menu-fill.txt",
                    "CheckRows(expected);", "SaveProbeScreenAsync(name, OpenMenuPopup())", "menu.Items.SequenceEqual(before)", "CheckRows(expected);",
                    "Descendants(OpenMenuPopup().Child).Contains(presenter)", "EgPanelMenuPresenterStyle", "visible.All(menu.Items.Contains)",
                    "SequenceEqual(expected)", "visible.Contains(row)", "EgPanelSubMenuItemStyle", "EgPanelMenuItemStyle", "RequirePosterMenu(",
                    "inFrame: true", "group.Items.All(" })
                {
                    var index = text.IndexOf(step, offset, StringComparison.Ordinal);
                    Assert.True(index >= 0, step);
                    offset = index + step.Length;
                }
            }
        });

        Test("三主题原生子菜单核实两层实际归属、模板和操作顺序，不能把无关弹层当作子菜单", () =>
        {
            var flow = Probe("PosterDialogs").Split("private Task PosterMenuThemesAsync()")[1];
            Assert.Contains("await CheckPosterMovieMenusAsync(tag, fixture, owner);", flow);
            Assert.Contains("await CheckPosterBatchMenuAsync(tag);", flow);
            var media = flow.Split("private async Task CheckPosterMovieMenusAsync")[1].Split("private async Task CapturePosterSubmenuAsync")[0];
            foreach (var token in new[] { "SearchVersionSources", "ItemAniBtVersions", "MoviePilotReorganizeMenu", "ItemMoviePilotSmartReorganize",
                "MoviePilotMediaManagement", "ItemMoviePilotDeleteAll", "LibrarySelectItem", "LibraryBatchPlayback", "LibraryBatchPlayFromBeginning",
                "LibrarySelectLoaded", "LibraryBatchActions", "server.Writes.Count == 0", "server.ExtendedWrites.Count == 0", "fixture.Actions.Plays == 0" })
                Assert.Contains(token, media);
            var sub = flow.Split("private async Task CapturePosterSubmenuAsync")[1].Split("private void RequirePosterMenu")[0];
            foreach (var token in new[] { "PatternInterface.ExpandCollapse", ".Expand()", "PanelVisible(item)", "OpenMenuPopups().Length == 2",
                "MenuFlyoutPresenter", "EgPanelMenuPresenterStyle", "EgPanelSubMenuItemStyle", "EgPanelMenuItemStyle", "current.Length == 2",
                "opened.All(current.Contains)", "Contains(submenu)", "submenu.Items.All(", "SequenceEqual(expected)", "RequirePosterMenu(", "inFrame: true" })
                Assert.Contains(token, sub);
            var capture = sub.Split("await SaveProbeScreenAsync($\"menu-{name}-{tag}.png\", OpenMenuPopups());");
            Assert.Equal(2, capture.Length);
            foreach (var side in capture) Assert.Contains("CheckLayers();", side);
        });

        Test("刷新模式分别覆盖双开关、仅图像和飞牛无替换开关的真实窗体", () =>
        {
            var code = Probe("PosterDialogs");
            Assert.Contains("await CheckPosterRefreshAsync(tag);", code);
            var flow = code.Split("private async Task CheckPosterRefreshAsync")[1].Split("private async Task ")[0];
            foreach (var token in new[] { "RefreshMetadataDialog()", "RefreshMetadataDialog(false)", "supportsImageReplacement: false",
                "ImagesRow", "ThumbnailsRow", "ModeBox", "ReplaceImages", "ReplaceThumbnails", "refresh-fnnas-{tag}",
                "RequirePosterControls(", "SaveProbeScreenAsync(", "!PanelVisible(" }) Assert.Contains(token, flow);
        });

        Test("飞牛剧集取消与提交结束后把焦点交回当前选中的可见页签", () =>
        {
            var view = File.ReadAllText(Shell("Views", "FnNasManageEpisodesDialog.xaml.cs"));
            Assert.Contains("tab.IsChecked == true && tab.Visibility == Visibility.Visible", view);
            Assert.Equal(2, view.Split("FocusCurrentTab();").Length - 1);
            Assert.DoesNotContain("MarkedTab.Focus(", view);
            var probe = Probe("PosterDialogs");
            Assert.Contains("await CheckEpisodeTabsAsync(tag);", probe);
            var tabs = probe.Split("private async Task CheckEpisodeTabsAsync")[1].Split("private async Task CheckEpisodeGroupsAsync")[0];
            foreach (var name in new[] { "UnknownTab", "VersionsTab", "MarkedTab" })
            {
                Assert.Contains(name, view);
                Assert.Contains(name, tabs);
            }
            Assert.Contains("Toggle(tab);", tabs);
            Assert.Contains("await RequireConfirmationFocus(dialog, list)", tabs);
            Assert.Contains("writes == 0 && !problem.IsOpen", tabs);
            Assert.Contains("_ => RejectWrite(), (_, _) => RejectWrite()", tabs);
            Assert.Contains("await UntilAsync(() => MarkButton() is not null);", tabs);
            Assert.Contains("ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), tab) && tab.IsChecked == true", tabs);
            Assert.Contains("state.PendingDeletion().Single().MediaGuid == \"m1\" && !dialog.Changed", tabs);
            Assert.Contains("ReferenceEquals(FocusManager.GetFocusedElement(episodes.XamlRoot), all)", probe);
            Assert.Contains("ReferenceEquals(FocusManager.GetFocusedElement(episodes.XamlRoot), marked)", probe);
        });

        Test("飞牛单选八态由启用、按下、悬停和选中共同确定，禁用优先", () =>
        {
            foreach (var selected in new[] { false, true })
            {
                var prefix = selected ? "Checked" : "";
                foreach (var hovered in new[] { false, true })
                {
                    foreach (var pressed in new[] { false, true })
                        Assert.Equal(prefix + "Disabled", RadioChoiceState.Resolve(selected, false, pressed, hovered));
                    Assert.Equal(prefix + "Pressed", RadioChoiceState.Resolve(selected, true, true, hovered));
                }
                Assert.Equal(prefix + "PointerOver", RadioChoiceState.Resolve(selected, true, false, true));
                Assert.Equal(selected ? "Checked" : "Normal", RadioChoiceState.Resolve(selected, true, false, false));
            }
        });

        Test("飞牛单选的选中状态与按下、悬停和禁用共用原生八态", () =>
        {
            var styles = XElement.Load(Shell("Theme", "Styles.xaml"));
            var choice = Resource(styles, "EgFilterChoiceStyle");
            Assert.Equal("{StaticResource DefaultToggleButtonStyle}", (string?)choice.Attribute("BasedOn"));
            Assert.Equal("True", Setter(choice, "local:DialogControls.RadioChoice"));
            var code = File.ReadAllText(Shell("Views", "DialogControls.cs"));
            Assert.Contains("target is not RadioButton radio", code);
            Assert.Contains("VisualStateManager.SetCustomVisualStateManager(face", code);
            Assert.Contains("RadioChoiceState.Resolve(radio.IsChecked == true, radio.IsEnabled, radio.IsPressed, radio.IsPointerOver)", code);
            var flow = Probe("PosterDialogs");
            foreach (var part in new[] { "RequireRadioGroup(poster, tag, 2, enabled: false, selected: null)",
                "RequireRadioGroup(dialog, tag, 2, enabled: true, selected: single)",
                "RequireRadioGroup(dialog, tag, 2, enabled: true, selected: multiple)",
                "RequireEpisodeTabs(dialog, tag, enabled: false, selected: tab)",
                "RequireEpisodeTabs(dialog, tag, enabled: true, selected: tab)",
                "radio.IsEnabled == enabled && radio.IsChecked == (radio == selected)", "RequirePanelRadio(radio, tag.StartsWith(",
                "fn-poster-loading-", "fn-tab-confirm-", "fn-tab-restored-", "fn-tab-states.txt" }) Assert.Contains(part, flow);
            var template = Probe("DialogControls");
            Assert.Contains("AutomationControlType.RadioButton", template);
            Assert.Contains("peer.IsEnabled() == radio.IsEnabled", template);
            Assert.Contains("selection.IsSelected == radio.IsChecked", template);
        });

        Test("飞牛确认层禁用下方剧集页签并逐一核对平台的两种禁用态", () =>
        {
            var probe = Probe("DialogControls");
            var radio = probe.Split("void RequirePanelRadio(")[1].Split("void RequirePanelCheck(")[0];
            Assert.Contains("radio.IsChecked == true ? \"CheckedDisabled\" : \"Disabled\"", radio);
            Assert.Contains("state == disabled", radio);
            foreach (var key in new[] { "Background", "BorderBrush", "Foreground" })
                Assert.Contains($"BrushColor(face.{key}) == BrushColor(PanelSdkBrush(radio, \"ToggleButton{key}\" + disabled))", radio);
            Assert.Contains("Windows.UI.Color color => new SolidColorBrush(color)", probe);
            Assert.Contains("RadioState/{radio.Name}", probe);
            var flow = Probe("PosterDialogs");
            Assert.Contains("!all.IsEnabled && !marked.IsEnabled && all.IsChecked == true && marked.IsChecked == false", flow);
            Assert.Contains("marked.IsChecked == true && all.IsChecked == false", flow);
        });

        Test("飞牛确认层：首帧完全挡住下层操作，截屏时未选与已选页签均需禁用文字", () =>
        {
            var style = Resource(Theme("Styles"), "EgPageTabStyle");
            foreach (var state in new[] { "Disabled", "CheckedDisabled" })
            {
                var body = Named(style, state);
                var label = body.Descendants().Single(node => (string?)node.Attribute("Target") == "TabLabel.Foreground");
                Assert.Equal("{ThemeResource EgTextFaintBrush}", (string?)label.Attribute("Value"));
            }
            var probe = Probe("PosterDialogs");
            var flow = probe.Split("private async Task CheckEpisodeTabsAsync(")[1].Split("private async Task CheckEpisodeGroupsAsync(")[0];
            var focus = flow.IndexOf("await RequireConfirmationFocus(dialog, list)", StringComparison.Ordinal);
            var commit = flow.IndexOf("await rendered.Task.WaitAsync(", StringComparison.Ordinal);
            var check = flow.IndexOf("before = RequireEpisodeTabs(dialog, tag, enabled: false, selected: tab)", StringComparison.Ordinal);
            var shot = flow.IndexOf("await SaveProbeScreenAsync($\"fn-tab-confirm-", StringComparison.Ordinal);
            Assert.True(focus >= 0 && focus < commit && commit < shot && shot < check);
            var subscribe = flow.IndexOf("CompositionTarget.Rendered += OnRendered", StringComparison.Ordinal);
            Assert.True(subscribe >= 0 && subscribe < flow.IndexOf("ClickDialogPrimary(dialog)", StringComparison.Ordinal));
            Assert.Contains("RequireEpisodeTabs(dialog, tag, enabled: false, selected: tab)", flow);
            Assert.Contains("CompositionTarget.Rendered -= OnRendered", flow);
            Assert.Contains("fn-tab-frames.txt", flow);
            Assert.Contains("!item.IsEnabled && item.IsChecked == (item == tab)", flow);
            Assert.Contains("Read(\"focus\")", flow);
            Assert.Contains("Read(\"rendered\")", flow);
            Assert.Contains("Read(\"captured\")", flow);
            Assert.DoesNotContain("VisualStateManager.GoToState", flow);
            RequireFullFrame(flow);
            foreach (var missing in new[] { "!panelFrameStarted", "PanelVisible(cover)", "Read(\"partial\")", "CompositionTarget.Rendering -= OnRendering",
                "RequireEpisodeCover(\"rendered\")", "RequireEpisodeCover(\"captured\")", "fn-tab-cover.txt", "cover.Background is SolidColorBrush",
                "box.Right <= cover.ActualWidth", "FindElementsInHostCoordinates", "Inside(hit, cover)", "peer.IsEnabled()", "toggle.ToggleState" })
                Assert.Throws<AssertionException>(() => RequireFullFrame(flow.Replace(missing, "", StringComparison.Ordinal)));

            static void RequireFullFrame(string body)
            {
                var click = body.IndexOf("ClickDialogPrimary(dialog)", StringComparison.Ordinal);
                var subscribe = body.IndexOf("CompositionTarget.Rendering += OnRendering", StringComparison.Ordinal);
                Assert.True(subscribe >= 0 && subscribe < click);
                Assert.Contains("CompositionTarget.Rendering -= OnRendering", body);
                var rendering = body.Split("void OnRendering(")[1].Split("void OnRendered(")[0];
                Assert.Contains("!PanelVisible(cover)", rendering);
                Assert.Contains("Read(\"rendering\")", rendering);
                Assert.Contains("panelFrameStarted = true", rendering);
                var rendered = body.Split("void OnRendered(")[1].Split("CompositionTarget.Rendering +=")[0];
                var early = rendered.IndexOf("if (!panelFrameStarted)", StringComparison.Ordinal);
                var partial = rendered.IndexOf("Read(\"partial\")", StringComparison.Ordinal);
                var complete = rendered.IndexOf("Read(\"rendered\")", StringComparison.Ordinal);
                Assert.True(early >= 0 && early < partial && partial < complete);
                Assert.Contains("return;", rendered[partial..complete]);
                Assert.Contains("RequireEpisodeCover(\"rendered\")", rendered[complete..]);
                Assert.Contains("RequireEpisodeCover(\"captured\")", body);
                Assert.Contains("fn-tab-cover.txt", body);
                Assert.Contains("cover.Background is SolidColorBrush", body);
                Assert.Contains("fill.Color.A == 255 && fill.Opacity == 1", body);
                Assert.Contains("box.Left >= 0 && box.Top >= 0 && box.Right <= cover.ActualWidth && box.Bottom <= cover.ActualHeight", body);
                Assert.Contains("VisualTreeHelper.FindElementsInHostCoordinates", body);
                Assert.Contains("Inside(hit, cover)", body);
                Assert.Contains("!peer.IsEnabled()", body);
                Assert.Contains("toggle.ToggleState == (item == tab ? ToggleState.On : ToggleState.Off)", body);
                Assert.DoesNotContain("Task.Delay", body);
                Assert.DoesNotContain("UntilAsync(() => EpisodeTabFace", body);
            }

            var validation = probe.Split("private static string RequireEpisodeTabs(")[1].Split("private async Task CheckEpisodeTabsAsync(")[0];
            Assert.Contains("tab.IsEnabled == enabled && tab.IsChecked == (tab == selected)", validation);
            Assert.Contains("state == expectedState && actual == expected", validation);
            Assert.Contains("tab == selected ? \"CheckedDisabled\" : \"Disabled\"", validation);
            Assert.Contains("PanelToken<Brush>(\"EgTextFaintBrush\")", validation);
        });

        Test("飞牛剧集页签沿用统一页签外观，移出失败直接显示待删除项和撤销入口", () =>
        {
            var page = XElement.Load(Shell("Views", "FnNasManageEpisodesDialog.xaml"));
            var tabs = page.Descendants().Where(e => ((string?)e.Attribute(X + "Name"))?.EndsWith("Tab", StringComparison.Ordinal) == true).ToArray();
            Assert.Equal(4, tabs.Length);
            foreach (var tab in tabs) CheckTab(tab);
            CheckView("FnNasManageEpisodesDialog.xaml", page);
            var wrongStyle = new XElement(page);
            wrongStyle.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "AllTab")
                .SetAttributeValue("Style", "{StaticResource EgPanelLockStyle}");
            Assert.Throws<AssertionException>(() => CheckView("FnNasManageEpisodesDialog.xaml", wrongStyle));
            var track = page.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "EpisodeTabs");
            Assert.Throws<AssertionException>(() => CheckView("OtherDialog.xaml", new XElement("Grid", new XElement(track))));
            Assert.Throws<AssertionException>(() => CheckView("FnNasManageEpisodesDialog.xaml", new XElement("Grid", new XElement(tabs[0]))));
            var broken = new XElement(tabs[0]) { Name = "Button" };
            Assert.Throws<AssertionException>(() => CheckTab(broken));
            Assert.False(page.Descendants().Any(e => (string?)e.Attribute(X + "Name") == "SeasonTitle"), "标题已经包含季名");
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            Assert.Contains("marked.IsChecked == true", probe);
            Assert.Contains("撤销删除标记", probe);
            Assert.Contains("RequireEpisodeTab(marked, tag)", probe);

            static void CheckTab(XElement tab)
            {
                Assert.Equal("ToggleButton", tab.Name.LocalName);
                Assert.Equal("{StaticResource EgPageTabStyle}", (string?)tab.Attribute("Style"));
                Assert.Equal("OnTabChanged", (string?)tab.Attribute("Click"));
            }
        });

        Test("飞牛改号重试探针按实际页签类型进入待删除，在移出成功后核对返回全部文件且不重复移出", () =>
        {
            var page = XElement.Load(Shell("Views", "FnNasManageEpisodesDialog.xaml"));
            var menu = Probe("FnNasMenu");
            Assert.Contains("await CheckEpisodeRetryAsync()", menu);
            var retry = menu.Split("private async Task CheckEpisodeRetryAsync()")[1];
            foreach (var name in new[] { "MarkedTab", "AllTab" })
                Assert.Contains($"Get<{Named(page, name).Name.LocalName}>(dialog, \"{name}\")", retry);
            Assert.Contains("Toggle(marked);", retry);
            Assert.Contains("all.IsChecked == true && marked.IsChecked == false", retry);
            Assert.Contains("removals.SequenceEqual([\"False/m2\"])", retry);
            Assert.Contains("fnnas-menu-episode-retry-screen.png", retry);
            var type = Named(page, "MarkedTab").Name.LocalName;
            Check(menu);
            Assert.Throws<AssertionException>(() => Check(menu.Replace($"Get<{type}>(dialog, \"MarkedTab\")", "Get<RadioButton>(dialog, \"MarkedTab\")", StringComparison.Ordinal)));
            Assert.Throws<AssertionException>(() => Check(menu.Replace("False/m2", "True/m2", StringComparison.Ordinal)));
            Assert.Throws<AssertionException>(() => Check(menu.Replace("bodies[0] == bodies[1]", "true", StringComparison.Ordinal)));

            void Check(string source)
            {
                Assert.Contains($"Get<{type}>(manageDialog, \"MarkedTab\")", source);
                Assert.Contains("移出并删除文件", source);
                Assert.Contains("\\\"delete_file\\\":1,\\\"media_guids\\\":[\\\"m2\\\"]", source);
                var retryBody = source.Split("private async Task CheckEpisodeRetryAsync()")[1];
                Assert.Contains($"Get<{type}>(dialog, \"MarkedTab\")", retryBody);
                Assert.Contains("Get<Button>(dialog, \"ConfirmRemoveOnly\")", retryBody);
                Assert.Contains("!marked.IsEnabled && !list.IsEnabled && !dialog.IsPrimaryButtonEnabled", retryBody);
                Assert.Contains("state.Find(\"m2\") is null && state.PendingDeletion().Count == 0", retryBody);
                Assert.Contains("removals.SequenceEqual([\"False/m2\"]) && bodies.Count == 2 && bodies[0] == bodies[1]", retryBody);
            }

        });

        Test("飞牛长剧集分组会换行且末组文件完整可见，替换成无限横排时拒绝", () =>
        {
            var page = XElement.Load(Shell("Views", "FnNasManageEpisodesDialog.xaml"));
            var group = page.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "GroupBar");
            Validate(group);
            var broken = new XElement(group) { Name = "StackPanel" };
            var scroll = new XElement(group.Parent!.Name, group.Parent.Attributes(), broken);
            Assert.Throws<AssertionException>(() => Validate(broken));
            broken.Name = group.Name;
            scroll.Attribute("Padding")!.Remove();
            Assert.Throws<AssertionException>(() => Validate(broken));
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            var view = File.ReadAllText(Shell("Views", "FnNasManageEpisodesDialog.xaml.cs"));
            Assert.Contains("GroupScroll.MaxHeight = 3 *", view);
            Assert.Contains("2 * GroupBar.RowSpacing", view);
            Assert.Contains("CheckEpisodeGroupsAsync(tag)", probe);
            Assert.Contains("row.TransformToVisual(list)", probe);
            Assert.Contains("scroll.ScrollableWidth == 0", probe);
            Assert.Contains("episode-groups", probe);

            static void Validate(XElement group)
            {
                Assert.Equal("WrapRow", group.Name.LocalName);
                var scroll = group.Parent!;
                Assert.Equal("ScrollViewer", scroll.Name.LocalName);
                Assert.Equal(Lane, (string?)scroll.Attribute("Padding"));
                Assert.NotNull(group.Attribute("RowSpacing"));
            }
        });

        Test("飞牛和 Jellyfin 的选项与海报共验选中文字，AniBT 图标随模板使用中性按钮画刷", () =>
        {
            var toolbar = File.ReadAllText(Shell("ShellNavigationProbe.FnNasToolbar.cs"));
            Assert.Contains("RequirePanelChoice(choice,", toolbar);
            Assert.DoesNotContain("resolutionPeer", toolbar);
            Assert.Contains("FrameworkElementAutomationPeer.CreatePeerForElement(choice)", toolbar);
            Assert.Contains("choice is { IsLoaded: true, IsEnabled: true }", toolbar);
            Assert.Contains("!page.ViewModel.Busy", toolbar);
            Assert.Equal(2, toolbar.Split("ToggleResolution(await ResolutionAsync(false));").Length - 1);
            Assert.Contains("RequireSoftChoice(await ResolutionAsync(true), \"深色\")", toolbar);
            Assert.Contains("RequireSoftChoice(await ResolutionAsync(true), \"浅色\")", toolbar);
            Assert.Contains("PanelThemeTag", toolbar);
            Assert.DoesNotContain("ThemeHost.ToColor(colors.AccentMuted)", toolbar);
            var check = File.ReadAllText(Shell("ShellNavigationProbe.FilterValues.cs"));
            Assert.Contains("RequirePanelCheck(options[0],", check);
            Assert.DoesNotContain("theme.Colors.AccentMuted", check);
            var source = File.ReadAllText(Shell("ShellNavigationProbe.AniBt.cs"));
            Assert.Contains("PanelAccentText(PanelThemeTag, selected: false)", source);
            Assert.Contains("RequirePanelIcon(action)", source);
            Assert.Contains("PanelSdkBrush(action, \"ButtonBackground\")", source);
            Assert.Contains("PanelSdkBrush(action, \"ButtonForeground\")", source);
            Assert.DoesNotContain("ThemeHost.ToColor(theme.Colors.AccentSoft)", source);
        });

        Test("搜索进度即使在退出时遇到搜索异常也会还原宿主和外观", () =>
        {
            var cleanup = Probe("SearchProgress").Split("if (search is not null) await search;")[1].Split("private sealed class")[0];
            var afterSearch = cleanup.Split("finally")[1];
            Assert.Contains("restoreTheme();", afterSearch);
            Assert.Contains("_root.Children.Remove(view);", afterSearch);
            Assert.Contains("app.MoveAndResize(originalBounds);", afterSearch);
        });

        Test("打开的刷新和整理弹窗按系统、独立字体和自定义颜色切换，实屏与另一档模拟分开取证", () =>
        {
            var chrome = Probe("LibraryDialogChrome");
            Assert.Contains("await CheckPosterAppearanceAsync();", chrome);
            var body = chrome.Split("private async Task CheckPosterAppearanceAsync()")[1].Split("private static bool StoragePickerReady")[0];
            foreach (var check in new[] { "new RefreshMetadataDialog", "new MoviePilotReorganizeDialog", "ToggleSwitchAutomationPeer",
                "UiThemes.ModeSystem", "new SystemThemeWatcher", "system-live", "system-simulated", "ThemeHost.UpdateSystemTheme(",
                "FontSize = 20", "FontSize = 12", "UiAppearanceProfile.SemiBold", "AppearancePalette.Resolve(", "ThemeHost.CurrentProfile",
                "RequirePosterControls(dialog,", "poster-appearance.txt", "selected=", "effective=", "surface=", "appearance-poster-",
                "GC.Collect()", "UiAppearanceProfile.DefaultFamily", "field.FontWeight.Weight == 400", "field.FontWeight.Weight >= 600",
                "BackgroundElement", "ThemeColor.Contrast(", "RequirePanelSwitch(", "PointerOver", "Pressed", "restoreTheme();" })
                Assert.Contains(check, body);
            Assert.DoesNotContain("InvokeDialog(", body);
        });

        Test("面板开关的三种交互状态与应用共用同一套轨道、描边和圆点画刷", () =>
        {
            foreach (var file in new[] { "DialogControls", "OptionSelection" })
            {
                var keys = Theme(file).Descendants().Select(node => (string?)node.Attribute(X + "Key"));
                foreach (var role in new[] { "ToggleSwitchFillOn", "ToggleSwitchStrokeOn", "ToggleSwitchKnobFillOn" })
                    Assert.False(keys.Any(key => key?.StartsWith(role, StringComparison.Ordinal) == true), $"{file}/{role}");
            }
            var palette = Theme("Palette");
            foreach (var mode in new[] { "Dark", "Light" })
            {
                var colors = Resource(palette, mode);
                foreach (var (suffix, role) in new[] { ("", "Default"), ("PointerOver", "Secondary"), ("Pressed", "Tertiary") })
                {
                    foreach (var track in new[] { "Fill", "Stroke" })
                        Assert.Equal($"AccentFillColor{role}Brush", (string?)Resource(colors, $"ToggleSwitch{track}On{suffix}").Attribute("ResourceKey"));
                    Assert.Equal("TextOnAccentFillColorPrimaryBrush", (string?)Resource(colors, "ToggleSwitchKnobFillOn" + suffix).Attribute("ResourceKey"));
                }
            }
        });

        Test("SDK 默认交互色随实际控件深浅状态，严重性底色及开关、展开组直接核对模板", () =>
        {
            var source = File.ReadAllText(Shell("ShellNavigationProbe.DialogControls.cs"));
            foreach (var key in new[] { "PanelSdkBrush(FrameworkElement", "control.ActualTheme", "RequirePanelSwitch(toggle, highContrast)",
                "SwitchKnobBounds", "SwitchKnobOn", "ToggleSwitchFillOn", "ToggleSwitchStrokeOn", "ToggleSwitchKnobFillOn",
                "BrushColor(on.Stroke)", "BrushColor(knob.Background)", "InterfaceTypography.GetEnabled(text)", "profile.Scale(size)",
                "RequirePanelMessage(bar, small)", "SeverityLevels", "SeverityBackgroundBrush", "message.BorderThickness == bar.BorderThickness",
                "BrushColor(content.Background) == BrushColor(expander.Background)", "BrushColor(content.BorderBrush) == BrushColor(expander.BorderBrush)" })
                Assert.Contains(key, source);
            Assert.DoesNotContain("PanelToken<Brush>(\"ButtonForeground\"", source);
        });

        Test("视图往返保留完整选择、焦点、离页后读回和只读断言，整项时限覆盖全部往返", () =>
        {
            var registration = File.ReadAllText(Shell("ShellNavigationProbe.cs"));
            Assert.Contains("LibraryViewSwitchAsync, 180, section: paging", registration);
            var source = File.ReadAllText(Shell("ShellNavigationProbe.LibraryViewSwitch.cs"));
            foreach (var key in new[] { "CheckReading(phase + \"拍屏后\", next)", "if (!selectionOk)", "if (!onItem)",
                "restored.ViewModel.View == LibraryView.List", "fixture.Actions.Plays == 0", "Require(failures.Count == 0", "library-view-switch.json" })
                Assert.Contains(key, source);
        });

        Test("焦点移交以文字框真实模板状态判定，聚焦和移出各自等待焦点归属", () =>
        {
            var chrome = File.ReadAllText(Shell("ShellNavigationProbe.DialogControls.cs"));
            Assert.Contains("PanelTextFocused(frame)", chrome);
            Assert.Contains("VisualTreeHelper.GetParent(frame)", chrome);
            Assert.Contains("state == \"Focused\"", chrome);
            Assert.DoesNotContain("input.FocusState != FocusState.Unfocused", chrome);
            var sample = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            Assert.Contains("ReferenceEquals(FocusManager.GetFocusedElement(text.XamlRoot), text) && PanelTextFocused(title)", sample);
            Assert.Contains("ReferenceEquals(FocusManager.GetFocusedElement(text.XamlRoot), locked) && !PanelTextFocused(title)", sample);
        });

        Test("单项整理在每种主题沿历史查询恢复剧集识别，八个隐藏字段进入视口且不提交", () =>
        {
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterMoviePilot.cs"));
            var flow = probe.Split("private Task PosterTransferAsync() => InPosterThemesAsync")[1];
            Assert.Contains("await CheckOrganizeFieldsAsync(tag)", flow);
            var fields = probe.Split("private async Task CheckOrganizeFieldsAsync(string tag)")[1].Split("private Task PosterTransferAsync")[0];
            foreach (var part in new[] { "new ManualOrganizeServer { EmptyHistory = true }", "PosterSampleAsync(tag, dialog, \"organize-history\"",
                "RequireFields(query, history)", "server.EmptyHistory = false", "MetadataInvoke(PanelPart<Button>(query, \"QueryButton\"))",
                "preview.IsEnabled && !PanelVisible(history)", "!PanelVisible(groups)", "groups.Items.Count == 2", "RequireFields(media, groups,",
                "bounds.Bottom <= scroll.ViewportHeight", "scroll.ActualWidth - scroll.Padding.Right", "RequireBodyLane(scroll)",
                "RequirePanelText(PanelPart<TextBox>(field, \"TextBox\"), highContrast)", "RequirePosterControls(dialog, $\"{tag}-organize-episode\"",
                "poster-{tag}-organize-episode.png", "server.Writes == 0 && server.Previews == 0 && fixture.Actions.Plays == 0" })
                Assert.Contains(part, fields);
            var view = XElement.Load(Shell("Views", "MoviePilotReorganizeDialog.xaml"));
            foreach (var name in new[] { "HistoryQuery", "HistoryBox", "MediaIdBox", "EpisodeGroupBox", "SeasonBox", "EpisodeBox", "EpisodeFormatBox", "EpisodeOffsetBox" })
            {
                var field = view.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);
                Assert.Contains($"Get<{field.Name.LocalName}>(dialog, \"{name}\")", fields);
                Assert.False(string.IsNullOrWhiteSpace((string?)field.Attribute("Header")));
            }
            Assert.DoesNotContain("Visibility =", fields);
            Assert.DoesNotContain("MetadataInvoke(preview)", fields);
        });

        Test("工具栏按 SDK 交互态比对透明度，文字图标与实际模板着色一致", () =>
        {
            var source = File.ReadAllText(Shell("ShellNavigationProbe.PosterMoviePilot.cs"));
            var ink = source.Split("private static void RequireToolbarInk(")[1].Split("private static void RequirePanelChoice")[0];
            Assert.Contains("state == \"Normal\" ? button.Foreground : PanelSdkBrush(button, \"ButtonForeground\" + state)", ink);
            Assert.DoesNotContain("PanelToken<Brush>(\"ButtonForeground\"", ink);
            Assert.Contains("ink.A > 0 && ink == expected", ink);
            Assert.DoesNotContain("&& ink.A == 255", ink);
            Assert.Contains("labels.All(t => BrushColor(t.Foreground) == ink)", ink);
            Assert.Contains("icons.All(i => BrushColor(i.Foreground) == ink)", ink);
        });

        Test("选项三态和工具栏继承在已呈现的原生模板上验证，详情字幕等待可见入口", () =>
        {
            var options = File.ReadAllText(Shell("ShellNavigationProbe.PosterMoviePilot.cs"));
            foreach (var value in new[] { "VisualStateManager.GoToState(option, state", "CheckedPointerOver", "CheckedPressed",
                "BrushColor(presenter.BorderBrush)", "RequireToolbarInk(", "SortOrder", "FilterExpander", "OpenFacet" })
                Assert.Contains(value, options);
            var menu = File.ReadAllText(Shell("ShellNavigationProbe.MoviePilotClientFeatures.cs"))
                .Split("async Task<DetailPage> InvokeDetailSubtitleMenuAsync")[1].Split("return detail;")[0];
            Assert.DoesNotContain("CompactMoreButton", menu);
            Assert.Contains("PanelVisible(more)", menu);
            Assert.Contains("!peer.IsOffscreen()", menu);
        });

        Test("弹窗描边对照表面资源，底栏逐槽检查实际可见性，断言拒绝隐藏确认键", () =>
        {
            var chrome = File.ReadAllText(Shell("ShellNavigationProbe.DialogControls.cs"));
            foreach (var role in new[] { "surface.BorderBrush is SolidColorBrush { Color.A: 255 }", "EgCardStrokeBrush",
                "dialog.PrimaryButtonText", "dialog.SecondaryButtonText", "dialog.CloseButtonText", "RequirePanelSlots(" })
                Assert.Contains(role, chrome);
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            Assert.Contains("RequirePanelSlots(editor,", probe);
            Assert.Contains("BrushColor(row.Foreground)", probe);
        });

        Test("订阅、详情和预告菜单按按钮所在象限选方向，正文和取证都用原生锚点", () =>
        {
            var menu = File.ReadAllText(Shell("Views", "DialogControls.cs"));
            foreach (var part in new[] { "ShowAtMenuAnchor(this MenuFlyout menu, FrameworkElement anchor)",
                "anchor.TransformToVisual(root.Content)", "anchor.ActualWidth / 2", "anchor.ActualHeight / 2",
                "center.X < root.Size.Width / 2", "center.Y < root.Size.Height / 2", "menu.ShowAt(anchor);" })
                Assert.Contains(part, menu);
            foreach (var vertical in new[] { "Top", "Bottom" })
                foreach (var horizontal in new[] { "Left", "Right" })
                    Assert.Contains("FlyoutPlacementMode." + vertical + "EdgeAligned" + horizontal, menu);
            foreach (var view in new[] { "LibraryPage", "MoviePilotSubscriptionWallView", "MoviePilotSubscriptionPosterWallView", "MoviePilotSubscriptionsView" })
            {
                var code = File.ReadAllText(Shell("Views", view + ".xaml.cs"));
                Assert.Contains(".ShowAtMenuAnchor(" + (view == "MoviePilotSubscriptionWallView" ? "control" : "poster") + ".MenuAnchor)", code);
            }
            foreach (var file in new[] { "DetailPage.Trailers.cs", "MoviePilotSubscriptionPage.Trailer.cs", "MoviePilotSubscriptionPage.xaml.cs" })
            {
                var body = File.ReadAllText(Shell("Views", file));
                RequireAnchor(body);
                Assert.Throws<AssertionException>(() => RequireAnchor(body.Replace(".ShowAtMenuAnchor(", ".ShowAt(", StringComparison.Ordinal)));
            }
            static void RequireAnchor(string source)
            {
                Assert.Contains("menu.ShowAtMenuAnchor(anchor);", source);
                Assert.DoesNotContain("menu.ShowAt(anchor);", source);
            }
            Assert.Contains("menu.ShowAtMenuAnchor(anchor)", Probe("PosterDialogs"));
            var usage = Probe("PosterMoviePilot");
            Assert.Contains("menu.ShowAtMenuAnchor(anchor)", usage);
            Assert.Contains("bounds.Top >= button.Bottom", usage);
            Assert.Contains("bounds.Bottom <= button.Top", usage);
            Assert.Contains("InvokeSubscriptionButton(anchor)", Probe("SubscriptionScenes"));
        });

        Test("海报菜单检查须覆盖取景四边和失焦输入", () =>
        {
            var probe = File.ReadAllText(Shell("ShellNavigationProbe.PosterDialogs.cs"));
            Assert.Contains("ProbeCaptureGuard.RequireMenuBounds(", probe);
            var availability = File.ReadAllText(Shell("ShellNavigationProbe.MoviePilotAvailability.cs"))
                .Split("Task MoviePilotMenusAsync()")[1].Split("Task MoviePilotMenuFillAsync()")[0];
            Assert.True(availability.IndexOf("_window.TopMost = true", StringComparison.Ordinal) >= 0
                && availability.IndexOf("_window.TopMost = true", StringComparison.Ordinal) < availability.IndexOf("ItemCommands.Show(", StringComparison.Ordinal));
            Assert.Contains("_window.TopMost = topMost", availability);
            Assert.Equal(2, availability.Split("RequirePosterMenu(inFrame: true, expectDetail: true)").Length - 1);
            var boundsChecks = availability.Split("RequirePosterMenu(inFrame: true");
            Assert.Equal(5, boundsChecks.Length);
            Assert.Contains("moviepilot-menu-connected.png", boundsChecks[1]);
            Assert.Contains("connected.IsOpen", boundsChecks[1]);
            Assert.Contains("mp-home-subscription-menu.png", boundsChecks[3]);
            Assert.Contains("subscriptionMenu.IsOpen", boundsChecks[3]);
            Assert.Contains("poster-{tag}-unfocused.png", probe);
            var subscriptions = File.ReadAllText(Shell("ShellNavigationProbe.PosterMoviePilot.cs"));
            var anchor = subscriptions.Split("订阅 · 更多")[1].Split(';')[0];
            Assert.Contains("VerticalAlignment = VerticalAlignment.Center", anchor);
        });

        Test("海报盘点的命令、批量入口、分部和弹窗与源码同步", () =>
        {
            var docs = Shell("..", "..", "docs");
            const string page = "海报更多弹窗盘点.md";
            var inventory = File.ReadAllText(Path.Combine(docs, page));
            foreach (var basis in new[] { "21b3e394", "2,778", "2,647", "1450 | 1464 | 1475", "543 | 550 | 556",
                "EgPosterDialogStyle", "DialogBounds.cs", "EgSpaceM", "191 处分派或桥接", "ConfirmDialog.ForLibrary", "760 DIP",
                "1343 | 1348 | 1351", "1228 | 1233 | 1236", "82 | 84 | 84", "49 | 50 | 51", "20 | 20 | 47",
                "正式改前 3bcb4820", "9deadcca", "879210c0", "268 份增量和 100 个受检入口", "2,662 份受检文件",
                "ContentDialogMaxWidth", "poster-viewport.txt", "mp-series-selection.txt", "ContainerFromItem",
                "efe7d85e", "5282e0eb", "1,348", "SelectedFilters", "ActiveFilters", "RemoveFilter", "SubscriptionFactsLayout",
                "RadioChoiceState", "fn-tab-states.txt", "InterfaceTypography.ForMeasurement", "EgPanelResourceTagTextStyle",
                "poster-appearance.txt", "system-live", "system-simulated", "ToggleSwitchStrokeOn", "ToggleSwitchKnobFillOn", "SeasonHeaderRemainder", "RefreshSeasonFiles", "核对后继续", "单项筛选控件与浮层内容根", "图标和文字继承按钮前景" })
                Assert.Contains(basis, inventory);
            foreach (var contract in new[] { "EgPanelMenuRowPadding", "MenuFlyoutItemThemePaddingNarrow", "EgPanelDangerActionTextBrush",
                "SystemColorButtonTextColor", "ShowAtMenuAnchor", "聚焦时内层 BorderElement", "收回按钮和列间距" })
                Assert.Contains(contract, inventory);
            foreach (var state in new[] { "emby-people-{tag}", "fn-folder-{tag}", "filter-actions-{tag}", "subtitle-sites-{tag}",
                "poster-{tag}-MoviePilotMoreSourcesDialog", "按原顺序复原", "清除分组仍保留做种条件", "不发起搜索" })
                Assert.Contains(state, inventory);
            foreach (var paging in new[] { "EpisodeGroupPaging.cs", "168 DIP", "按卡片起点翻页", "键盘焦点转到可用方向",
                "mp-season-groups-{sample}-{direction}-{index}.png", "不改动已选季和订阅方式" })
                Assert.Contains(paging, inventory);
            var map = File.ReadAllText(Path.Combine(docs, "源码结构.md"));
            Assert.Contains("EpisodeGroupPaging.cs", map);
            Assert.Contains("(" + page + ")", map);
            foreach (var target in new[] { "Theme/Styles.xaml", "Theme/DialogControls.xaml", "Theme/OptionSelection.xaml",
                "Views/DialogControls.cs", "Views/DialogBounds.cs", "ShellNavigationProbe.PosterDialogs.cs" })
            {
                Assert.Contains("(../src/Momoka.Shell/" + target + ")", map);
                Assert.True(File.Exists(Shell(target)), target);
            }
            Assert.DoesNotContain("内框边线仍透明", inventory);
            foreach (var index in new[] { "前端一致性.md", "架构总览.md" })
                Assert.Contains("(" + page + ")", File.ReadAllText(Path.Combine(docs, index)));
            foreach (var path in Directory.EnumerateFiles(Shell("Views"), "ItemCommands*.cs"))
                Assert.Contains("Views/" + Path.GetFileName(path) + ")", inventory);
            foreach (var path in Directory.EnumerateFiles(Shell("Views"), "*.xaml"))
                if (Path.GetFileName(path) != "NotificationEditDialog.xaml" && XElement.Load(path).Name.LocalName == "ContentDialog")
                    Assert.Contains("Views/" + Path.GetFileName(path) + ")", inventory);
            foreach (var link in inventory.Split("](../src/").Skip(1))
            {
                var path = link.Split(')')[0];
                Assert.True(File.Exists(Shell("..", path)), path);
            }
            var commands = inventory.Split("## 命令分派")[1].Split("## ")[0];
            var batch = inventory.Split("## 多选栏")[1].Split("## ")[0];
            foreach (var command in Enum.GetNames<Momoka.Emby.ItemCommand>()) Assert.Contains("`" + command + "`", commands);
            foreach (var command in Momoka.Emby.ItemBatch.Commands) Assert.Contains("`" + command + "`", batch);
            foreach (var key in new[] { "EgScrollBarLane", "EgPanelGroupHeadingStyle", "EgPanelFieldLabelStyle",
                "EgPanelCardCaptionStyle", "EgSelectionItemStyle" })
            {
                Assert.Contains(key, inventory);
                _ = Resource(Theme("Styles"), key);
            }
        });

        Test("前端一致性手册中的弹窗角色可在对应字典或视图中找到", () =>
        {
            var guide = File.ReadAllText(Shell("..", "..", "docs", "前端一致性.md"));
            Assert.Contains("飞牛库封面使用 `RadioButton`", guide);
            Assert.Contains("飞牛剧集页签使用统一的 `EgPageTabStyle`", guide);
            Assert.False(guide.Contains("飞牛库封面和剧集页签保留 RadioButton", StringComparison.Ordinal));
            foreach (var role in new[] { "ToggleSwitchFillOn", "ToggleSwitchStrokeOn", "ToggleSwitchKnobFillOn", "RadioChoiceState",
                "EgCaptionStyle", "EgSubheadStyle", "跟随外观设置缩放", "EgPosterDialogStyle", "DialogBounds.TitleBarGap",
                "ContentDialogMaxWidth", "宽度上限只交给模板内的表面" })
                Assert.Contains(role, guide);
            foreach (var link in new[] { "Theme/DialogControls.xaml", "Theme/OptionSelection.xaml", "Views/DialogControls.cs" })
            {
                Assert.Contains("(../src/Momoka.Shell/" + link + ")", guide);
                Assert.True(File.Exists(Shell(link)), link);
            }
            var styles = Theme("Styles");
            foreach (var key in new[] { "EgPanelMenuPresenterStyle", "EgPanelTextBoxStyle", "EgPanelComboBoxStyle",
                "EgPanelCalendarDatePickerStyle", "EgPanelTimePickerStyle", "EgPanelLockStyle", "EgPanelIconButtonStyle",
                "EgPanelGroupHeadingStyle", "EgPanelFieldLabelStyle", "EgScrollBarLane", "EgPickerRowHeight",
                "EgDialogDangerButtonStyle", "EgPanelDangerLinkStyle", "EgPanelMenuRowPadding",
                "EgPanelGroupPadding", "EgPanelRecordSurfaceStyle", "EgPanelGroupCardStyle", "EgPanelConfirmationStyle" })
            {
                Assert.Contains(key, guide);
                _ = Resource(styles, key);
            }
            foreach (var role in new[] { "EgPanelScopeBadgeStyle", "EgPanelQueryBadgeStyle", "EgPanelListMetricStyle" })
            {
                Assert.Contains(role, guide);
                Assert.True(Theme("DialogControls").Descendants().Any(e => (string?)e.Attribute(X + "Key") == role));
            }
            var resource = guide.Split('\n').Single(line => line.StartsWith("| 资源筛选按钮／选择器 |", StringComparison.Ordinal));
            Assert.Contains("EgPickerRowHeight", resource);
            Assert.DoesNotContain("AccentSoft", resource);
            var choice = guide.Split('\n').Single(line => line.StartsWith("| 媒体库筛选选项", StringComparison.Ordinal));
            foreach (var key in new[] { "EgPanelAccentTextBrush", "EgAccentBrush", "EgAccentHoverBrush", "EgTextBrush" })
                Assert.Contains(key, choice);
        });

        Test("代码构造的播放列表、媒体信息、字幕目录和订阅表单共享作用域和安全带", () =>
        {
            foreach (var name in new[] { "PlexMenuDialogs", "LibraryBatchDialogs", "JellyfinMediaInfoDialog", "MediaInfoDialog",
                "MoviePilotSubscriptionActions", "MoviePilotSearchDiagnosticsDialog", "MoviePilotSubtitlePathDialog" })
            {
                var source = File.ReadAllText(Shell("Views", name + ".cs"));
                if (source.Contains("new ScrollViewer", StringComparison.Ordinal))
                    Assert.Equal(source.Split("new ScrollViewer").Length - 1, source.Split("DialogControls.ScrollBarLane").Length - 1, name);
                if (source.Contains("new ComboBox", StringComparison.Ordinal) || source.Contains("new TextBox", StringComparison.Ordinal))
                    Assert.Contains("DialogControls.Apply(", source, name);
            }
        });

        Test("MoviePilot 其他来源与下载匹配的可点击行继承悬停色，优惠标签使用配对的高亮底和文字", () =>
        {
            var controls = Theme("DialogControls");
            foreach (var theme in UiThemes.All.Append(UiThemes.System(false)))
                Assert.True(ThemeColor.Contrast(theme.Colors.TextOnAccent, theme.Colors.Warning) >= 4.5, theme.Id);
            const string promotion = "EgPanelPromotionBackgroundBrush";
            const string metric = "EgPanelListMetricStyle";
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var dict = Resource(controls, theme);
                Assert.Equal("EgWarningBrush", (string?)Resource(dict, promotion).Attribute("ResourceKey"));
                Assert.Equal("{StaticResource EgCaptionStyle}", (string?)Resource(dict, metric).Attribute("BasedOn"));
                Assert.Equal("{ThemeResource EgAccentBrush}", Setter(Resource(dict, metric), "Foreground"));
            }
            var contrast = Resource(controls, "HighContrast");
            var numbers = Resource(contrast, metric);
            Assert.Null(numbers.Attribute("BasedOn"));
            Assert.False(numbers.Elements().Any(e => (string?)e.Attribute("Property") == "Foreground"));
            Assert.Equal("{StaticResource EgCaptionFontSize}", Setter(numbers, "FontSize"));
            Assert.Equal("{ThemeResource SystemColorHighlightColor}", (string?)Resource(contrast, promotion).Attribute("Color"));
            var palette = Resource(Theme("Palette"), "HighContrast");
            Assert.Equal("{ThemeResource SystemColorHighlightTextColor}", (string?)Resource(palette, "EgTextOnAccentBrush").Attribute("Color"));

            var sources = XElement.Load(Shell("Views", "MoviePilotMoreSourcesDialog.xaml"));
            foreach (var view in new[] { sources, XElement.Load(Shell("Views", "MoviePilotResourceBrowser.xaml")) })
            {
                Assert.True(view.Descendants().Any(e => (string?)e.Attribute("Source") == Scope));
                var icon = view.Descendants().Single(e => e.Name.LocalName == "MoviePilotSiteIcon");
                Assert.Equal("{ThemeResource EgPanelListMetricStyle}", (string?)icon.Attribute("InitialStyle"));
                Assert.Null(icon.Attribute("Foreground"));
                var badge = view.Descendants().Single(e => (string?)e.Attribute("Text") == "{x:Bind PromotionBadge}");
                Assert.Equal("{ThemeResource EgTextOnAccentBrush}", (string?)badge.Attribute("Foreground"));
                Assert.Equal("{ThemeResource EgPanelPromotionBackgroundBrush}", (string?)badge.Parent!.Attribute("Background"));
            }
            var download = XElement.Load(Shell("Views", "MoviePilotDownloadDialog.xaml"));
            var initial = Named(XElement.Load(Shell("Views", "MoviePilotSiteIcon.xaml")), "Initial");
            Assert.Equal("{x:Bind InitialStyle, Mode=OneWay}", (string?)initial.Attribute("Style"));
            Assert.Null(initial.Attribute("Foreground"));
            Assert.Null(initial.Parent!.Attribute("Background"));
            Assert.Contains("initial.Text == rows[0].SiteInitial && BrushColor(initial.Foreground) == expected", Probe("PosterMoviePilot"));
            CheckRow(sources, "SourceList", "SiteName", "SourceStatusText, Mode=OneWay", "SizeText", "Seeders");
            CheckRow(download, "DownloadMediaMatches", "Display", "Confirmation");

            static void CheckRow(XElement view, string name, params string[] fields)
            {
                var row = view.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);
                Assert.Equal("True", (string?)row.Attribute("IsItemClickEnabled"));
                for (var index = 0; index < fields.Length; index++)
                {
                    var label = row.Descendants().Single(e => (string?)e.Attribute("Text") == "{x:Bind " + fields[index] + "}");
                    Assert.Equal(index switch
                    {
                        0 => "{StaticResource EgPanelListTitleStyle}",
                        1 => "{StaticResource EgPanelListCaptionStyle}",
                        _ => "{ThemeResource EgPanelListMetricStyle}"
                    }, (string?)label.Attribute("Style"));
                    Assert.Null(label.Attribute("Foreground"));
                }
            }

            var broken = new XElement(sources);
            broken.Descendants().Single(e => (string?)e.Attribute("Text") == "{x:Bind SizeText}")
                .SetAttributeValue("Foreground", "{ThemeResource EgAccentBrush}");
            Assert.Throws<AssertionException>(() => CheckRow(broken, "SourceList", "SiteName", "SourceStatusText, Mode=OneWay", "SizeText", "Seeders"));
        });

        Test("订阅三主题分区实测四个海报模板的遮罩、文字及操作按钮最终图标", () =>
        {
            var source = Probe("PosterMoviePilot");
            var section = source.Split("private Task PosterSubscriptionsAsync()")[1].Split("private async Task CheckCardMenuCornersAsync")[0];
            Assert.Contains("InPosterThemesAsync", section);
            Assert.Contains("await CheckPosterScrimsAsync(tag, fixture)", section);
            var probe = section.Split("private async Task CheckPosterScrimsAsync(")[1];
            Check(probe);
            foreach (var missing in new[] { "FocusPosterActionsAsync(actions)", "icon.Foreground", "EgTextBrush", "actual == expected",
                "WallUpgradeProgressText", "PopularCardTemplate", "PanelVisible(part)", "poster-scrims.txt", "EgMediaScrimBrush", "modal.A" })
                Assert.Throws<AssertionException>(() => Check(probe.Replace(missing, "", StringComparison.Ordinal)));
            Assert.Throws<AssertionException>(() => Check(probe + "part.Foreground = expected;"));
            Assert.Throws<AssertionException>(() => Check(probe + "_ = PanelToken<Brush>(\"EgMediaCaptionSecondaryBrush\");"));
            Assert.Throws<AssertionException>(() => Check(probe + "_ = PanelToken<Brush>(\"EgMediaCaptionForegroundBrush\");"));

            static void Check(string body)
            {
                foreach (var marker in new[] { "new PosterCard", "DurationText", "ResolutionText", "FocusPosterActionsAsync(actions)",
                    "WatchedButton", "FavoriteButton", "MoreButton", "new MoviePilotSubscriptionPoster", "SetHovered(true)",
                    "SubscriptionMetadata", "SubscriptionMore", "SubscriptionProgressText", "SubscriptionUpdatedText",
                    "new MoviePilotSubscriptionWallCard", "CardYear", "CardTitle", "CardProgress", "CardUpdated", "CardMore",
                    "WallDownloadProgressText", "WallUpgradeProgressText", "new MoviePilotSubscriptionPopularView", "PopularCardTemplate",
                    "RatingText", "EgTextBrush", "EgWindowBrush", "EgOnScrimBrush", "EgOnScrimDimBrush", "EgScrimBrush",
                    "EgMediaScrimBrush", "modal.A", "scrim.A", "!ReferenceEquals(",
                    "PanelVisible(part)", "actual == expected", "actual != background", "icon.Foreground", "presenter.Foreground",
                    "poster-scrims.txt", "poster-{tag}-scrims.png", "finally", "_root.Children.Remove(", "AbandonPoster()", "popular.Release()" })
                    Assert.Contains(marker, body);
                foreach (var mutation in new[] { ".Foreground =", ".Background =", "GoToState(" })
                    Assert.DoesNotContain(mutation, body);
                // 四模板量色用独立的主次前景作对照，墙卡执行态另按语义角色读色。
                var templates = body.Split("private async Task MeasurePosterScrimsAsync(")[1];
                foreach (var role in new[] { "EgMediaCaptionForegroundBrush", "EgMediaCaptionSecondaryBrush" })
                    Assert.DoesNotContain(role, templates);
            }
        });

        Test("海报读图探针保留宽窄、黑白和缺图对照，分别实测静止与操作层", () =>
        {
            var source = Probe("PosterMoviePilot");
            var flow = source.Split("private async Task CheckPosterScrimsAsync(")[1].Split("private async Task CheckCardMenuCornersAsync")[0];
            Check(flow);
            foreach (var missing in new[] { "1120, 700", "255, 0", "pixels[i] = 255", "sample.Poster is null", "idle.png", "active.png",
                "poster-extremes.txt", "play={Box(Bounds(play, scene))}", "glyph={Box(Bounds(glyph, scene))}", "BrushColor(glyph.Foreground)" })
                Assert.Throws<AssertionException>(() => Check(flow.Replace(missing, "", StringComparison.Ordinal)));

            static void Check(string body)
            {
                foreach (var marker in new[] { "1120, 700", "255, 0", "pixels[i] = 255", "EncodeFixturePngAsync(", "sample.Poster is null",
                    "await LayoutAtClientSizeAsync(_root, width, 900)", "finally", "await LayoutAtClientSizeAsync(_root, 1120, 900)",
                    "actionShade.Opacity == 0", "posterShade.Opacity == 0", "!PanelVisible(more)", "idle.png", "active.png",
                    "poster-extremes.txt", "poster-extremes-bounds.txt", "Bounds(actionShade, scene)", "Bounds(posterShade, scene)",
                    "Get<Button>(actions, \"PlayButton\")", "play={Box(Bounds(play, scene))}", "glyph={Box(Bounds(glyph, scene))}",
                    "BrushColor(glyph.Foreground)", "ink=#{ink.A:X2}{ink.R:X2}{ink.G:X2}{ink.B:X2}" })
                    Assert.Contains(marker, body);
                var idle = body.IndexOf("idle.png", StringComparison.Ordinal);
                var focus = body.IndexOf("await FocusPosterActionsAsync(actions)", StringComparison.Ordinal);
                var active = body.IndexOf("active.png", StringComparison.Ordinal);
                Assert.True(idle >= 0 && idle < focus && focus < active);
            }
        });

        Test("海报选中色只从两个真实按钮依次确认后的可见字形和实屏读取", () =>
        {
            var body = Probe("PosterMoviePilot").Split("private async Task MeasurePosterScrimsAsync(")[1]
                .Split("private async Task CheckCardMenuCornersAsync(")[0];
            var required = new[] { "if (variant is not null) await CaptureSelectedActionsAsync(actionShade)",
                "ItemCommands.Handle(fixture.Session, fixture.Actions, sender, args)", "actions.ActionRequested += Handle",
                "request.Method == HttpMethod.Post", "EndsWith(paths[index]", "/PlayedItems/", "/FavoriteItems/",
                "writes == 1 && !card.IsFavorite", "card.Watched && card.IsFavorite", "PendingPlexState(card) == 0",
                "GlyphPulse.CurrentBoard((Grid)watched.Content) is null", "GlyphPulse.CurrentBoard((Grid)favorite.Content) is null",
                "writes == 2 && fixture.Actions.Plays == 0", "ReferenceEquals(actions.Card, card)", "icon.Glyph == glyph",
                "SelectionSurface(watched).Visibility == Visibility.Collapsed", "SelectionSurface(favorite).Visibility == Visibility.Collapsed",
                "!surface.IsHitTestVisible", "surface.Opacity == (contrast ? 1 : 0)", "BrushColor(surface.Background) == scrim",
                "button.Focus(FocusState.Keyboard)", "poster-{key}-focus-{button.Name}.png", "plate.Right <= hit.Right - 2",
                "button).GetName() == label", @"\uEC61", @"\uEB52", "BrushColor(icon.Foreground)", "Bounds(icon, scene)",
                "poster-selected.txt", "actions.ActionRequested -= Handle", "fixture.Transport.Reply = reply" };
            Check(body);
            foreach (var token in required)
                Assert.Throws<AssertionException>(() => Check(body.Replace(token, "", StringComparison.Ordinal)));
            Assert.Throws<AssertionException>(() => Check(body.Replace("InvokeButton(watched)", "InvokeButton(favorite)", StringComparison.Ordinal)));

            void Check(string source)
            {
                foreach (var token in required) Assert.Contains(token, source);
                var active = source.IndexOf("poster-{key}-active.png", StringComparison.Ordinal);
                var watched = source.IndexOf("InvokeButton(watched)", StringComparison.Ordinal);
                var favorite = source.IndexOf("InvokeButton(favorite)", StringComparison.Ordinal);
                var selected = source.IndexOf("poster-{key}-selected.png", StringComparison.Ordinal);
                Assert.True(active >= 0 && active < watched && watched < favorite && favorite < selected);
                Assert.DoesNotContain(".ApplyUserState(", source);
                Assert.DoesNotContain(".UserData =", source);
            }
        });

        Test("订阅墙六种执行态随卡片复用切换，黑白底图逐项保留文字、提交勾和洗版标识的原始读数", () =>
        {
            var source = Probe("PosterMoviePilot");
            var flow = source.Split("private async Task CheckPosterScrimsAsync(")[1].Split("private async Task MeasurePosterScrimsAsync(")[0];
            Check(flow);
            Assert.Throws<AssertionException>(() => Check(flow + "label.Foreground = mark.Foreground;"));
            Assert.Throws<AssertionException>(() => Check(flow + "badge.Background = icon.Foreground;"));
            foreach (var missing in new[] { "await CheckWallExecutionAsync(", "RefreshExecution(", "SubmittedMark", "BestVersionBadge", "label.Foreground", "wall-states.txt",
                "ReferenceEquals(label.Style, PanelToken<Style>(styleKey))", "Matches(label.Foreground,", "Matches(surface.Background,",
                "Matches(mark.Foreground,", "Matches(badge.Background,", "Matches(icon.Foreground,", "view.ActualTheme == _root.ActualTheme",
                "label.ActualTheme == _root.ActualTheme", "SolidColorBrush { Opacity: 1 }", "ink.Color == token.Color" })
                Assert.Throws<AssertionException>(() => Check(flow.Replace(missing, "", StringComparison.Ordinal)));

            static void Check(string body)
            {
                foreach (var marker in new[] { "1120, 700", "255, 0", "await CheckWallExecutionAsync(", "new MoviePilotSubscriptionWallCard", "execution_status",
                    "RefreshExecution(", "CardState", "SubmittedMark", "BestVersionBadge", "label.Foreground", "badge.Background", "icon.Foreground",
                    "MoviePilotExecutionTone.Info", "MoviePilotExecutionTone.Primary", "MoviePilotExecutionTone.Success", "MoviePilotExecutionTone.Error",
                    "MoviePilotExecutionTone.Secondary", "MoviePilotExecutionTone.Warning", "label.IsTextTrimmed", "PanelVisible(mark)",
                    "ReferenceEquals(label.Style, PanelToken<Style>(styleKey))", "view.ActualTheme == _root.ActualTheme",
                    "label.ActualTheme == _root.ActualTheme", "SolidColorBrush { Opacity: 1 }", "ink.Color == token.Color",
                    "label.Opacity == 1 && Matches(label.Foreground, contrast ? \"EgTextBrush\" : inkKey)",
                    "surface.Opacity == 1 && Matches(surface.Background, contrast ? \"EgWindowBrush\" : \"EgMediaScrimBrush\")",
                    "mark.Opacity == 1 && Matches(mark.Foreground, contrast ? \"EgTextBrush\" : \"EgMediaAccentBrush\")",
                    "badge.Opacity == 1 && Matches(badge.Background, contrast ? \"EgTextBrush\" : \"EgWarningBrush\")",
                    "icon.Opacity == 1 && Matches(icon.Foreground, contrast ? \"EgWindowBrush\" : \"EgTextOnWarningBrush\")",
                    "wall-states.txt", "-wall-states.png", "_root.Children.Remove(" }) Assert.Contains(marker, body);
                foreach (var mutation in new[] { ".Foreground =", ".Background =", "GoToState(" }) Assert.DoesNotContain(mutation, body);
            }
        });

        Test("订阅墙执行态绑定对应的样式和前景，同色或互换仍须识别", () =>
        {
            var wall = File.ReadAllText(Shell("Views", "MoviePilotSubscriptionWallCard.xaml.cs"));
            var flow = Probe("PosterMoviePilot").Split("private async Task CheckWallExecutionAsync(")[1]
                .Split("private async Task CheckPosterRatingsAsync(")[0];
            var styles = Theme("Styles");
            Check(wall, flow);
            Assert.Throws<AssertionException>(() => Check(Swap(wall), flow));
            Assert.Throws<AssertionException>(() => Check(wall, Swap(flow)));

            static string Swap(string body) => body.Replace("EgMediaInfoStyle", "__swap__", StringComparison.Ordinal)
                .Replace("EgMediaWarningStyle", "EgMediaInfoStyle", StringComparison.Ordinal)
                .Replace("__swap__", "EgMediaWarningStyle", StringComparison.Ordinal);

            void Check(string view, string probe)
            {
                foreach (var (tone, role) in new[]
                {
                    ("MoviePilotExecutionTone.Info", "Info"),
                    ("MoviePilotExecutionTone.Primary or MoviePilotExecutionTone.Success", "Accent"),
                    ("MoviePilotExecutionTone.Secondary", "CaptionSecondary"),
                    ("MoviePilotExecutionTone.Error", "Danger"),
                    ("MoviePilotExecutionTone.Warning", "Warning")
                })
                {
                    var style = $"EgMedia{role}Style";
                    var ink = $"EgMedia{role}Brush";
                    var arm = role == "CaptionSecondary" ? "_" : tone;
                    Assert.Contains($"{arm} => \"{style}\"", view);
                    Assert.Contains($"{tone} => (\"{style}\", \"{ink}\")", probe);
                    Assert.Equal("{ThemeResource " + ink + "}", Setter(Resource(styles, style), "Foreground"));
                }
            }
        });

        Test("订阅墙同卡深浅和浅色自定义往返，复用后拒绝旧卡通知并接受新卡更新", () =>
        {
            var source = Probe("PosterMoviePilot");
            var shared = source.Split("private async Task CheckPosterScrimsAsync(")[1].Split("private async Task CheckWallExecutionAsync(")[0];
            var flow = shared + source.Split("private Task PosterContrastCardsAsync()")[1].Split("private Task FnNasEpisodeTabsAsync()")[0];
            Assert.Equal(2, source.Split("await CheckLiveWallThemesAsync();").Length);
            Assert.Equal(3, source.Split("await CheckPosterScrimsAsync(tag, fixture);").Length);
            Check(flow);
            foreach (var missing in new[] { "await CheckLiveWallThemesAsync()", "Apply(false, \"#0000FF\")", "#FFCBCBFF",
                "ReferenceEquals(view.Card, card)", "retiredEvents == 2", "staleWrites == 0", "view.Card = current;",
                "Update(original, \"completed\")", "Update(current, \"completed\")", "await SaveProbeScreenAsync(file)",
                "wall-live.jsonl", "restore();", "_root.Children.Remove(view)" })
                Assert.Throws<AssertionException>(() => Check(flow.Replace(missing, "", StringComparison.Ordinal)));
            Assert.Throws<AssertionException>(() => Check(flow.Replace("light-reset", "dark-reset", StringComparison.Ordinal)));
            Assert.Throws<AssertionException>(() => Check(flow + "label.Foreground = mark.Foreground;"));

            static void Check(string section)
            {
                Assert.Contains("if (tag == \"dark\") await CheckLiveWallThemesAsync()", section);
                var body = section.Split("private async Task CheckLiveWallThemesAsync()")[1];
                Assert.Equal(2, body.Split("new MoviePilotSubscriptionWallCard").Length);
                var position = 0;
                foreach (var step in new[] { "dark", "light", "blue", "light-reset", "dark-reset", "rebound", "retired-search", "retired-success", "current-success" })
                {
                    var next = body.IndexOf($"await ReadAsync(\"{step}\"", position, StringComparison.Ordinal);
                    Assert.True(next >= position, step);
                    position = next + 1;
                }
                foreach (var marker in new[] { "Apply(false, \"#0000FF\")", "#FFCBCBFF", "#FFBCD6BE", "#FF6EE7C5", "#FFF6C3C0",
                    "ThemeHost.Apply(", "ThemeHost.Capture()", "restore();", "_root.RequestedTheme = requested", "_root.Children.Remove(view)",
                    "ReferenceEquals(view.Card, card)", "view.Card = current;", "card.RefreshExecution(", "retiredEvents == 2", "staleWrites == 0",
                    "Update(original, \"completed\")", "Update(current, \"completed\")", "PropertyChanged -= OnRetired", "UnregisterPropertyChangedCallback(",
                    "Hex(label.Foreground)", "Hex(mark.Foreground)", "Hex(badge.Background)", "Hex(bolt.Foreground)", "shown == !failed",
                    "await SaveProbeScreenAsync(file)", "wall-live-{step}-screen.png", "wall-live.jsonl", "display.IsPrimary", "Box(label)" })
                    Assert.Contains(marker, body);
                foreach (var mutation in new[] { ".Foreground =", ".Background =", "GoToState(", "AppearancePalette.", "ThemeHost.ColorOf(" })
                    Assert.DoesNotContain(mutation, body);
            }
        });

        Test("飞牛评分探针使用横卡与黑白图，分别记录真实评分和底色", () =>
        {
            var source = Probe("PosterMoviePilot").Split("private async Task CheckPosterScrimsAsync(")[1].Split("private async Task MeasurePosterScrimsAsync(")[0];
            Check(source);
            foreach (var missing in new[] { "fnNasWide: true", "CommunityRating = 8.6f", "EgMediaRatingForegroundBrush", "text.Foreground", "surface.Background" })
                Assert.Throws<AssertionException>(() => Check(source.Replace(missing, "", StringComparison.Ordinal)));

            static void Check(string body)
            {
                foreach (var marker in new[] { "1120, 700", "255, 0", "CheckPosterRatingsAsync(", "fnNasWide: true", "CommunityRating = 8.6f",
                    "EgMediaRatingForegroundBrush", "EgMediaScrimBrush", "text.Foreground", "surface.Background", "PosterHeight = 180",
                    "poster-ratings.txt", "-ratings.png", "AbandonPoster()" }) Assert.Contains(marker, body);
                Assert.DoesNotContain(".Foreground =", body);
                Assert.DoesNotContain(".Background =", body);
            }
        });

        Test("MoviePilot 搜索在有图与缺图时分别核对三块实际底板、四处前景和待核对电影的动作", () =>
        {
            var probe = Probe("PosterMoviePilot").Split("private async Task CheckMediaBadgesAsync(")[1].Split("private static void CheckStatusIcons")[0];
            Check(probe);
            foreach (var missing in new[] { "poster_path = i >= 3", "row.Poster is null", "withPoster, missingPoster",
                "ImageSource", "fallback", "surfaces.Count == 3", "statusGlyph.Foreground", "RequireMoviePilotPosterActions(" })
                Assert.Throws<AssertionException>(() => Check(probe.Replace(missing, "", StringComparison.Ordinal)));

            static void Check(string body)
            {
                foreach (var marker in new[] { "poster_path = i >= 3", "row.Poster is null", "row.Poster?.PixelWidth > 0", "withPoster, missingPoster",
                    "MoviePilotSubscribeState.Working", "MoviePilotSubscribeState.Uncertain", "ImageSource", "fallback", "ReferenceEquals(b.Tag, result)",
                    "result.RatingText", "result.SourceLabel", "result.SubscribeLabel", "surfaces.Count == 3", "statusGlyph.Foreground", "result.SubscribeGlyph",
                    "RequireMoviePilotPosterActions(", "poster-search-badges.txt", "poster-{tag}-search-media.png", "panel.Release()" })
                    Assert.Contains(marker, body);
                foreach (var mutation in new[] { ".Foreground =", ".Background =", "GoToState(" }) Assert.DoesNotContain(mutation, body);
            }
        });

        Test("MoviePilot 海报标签跟随遮罩底色，直接叠在深色渐变上的片名仍用浅色字", () =>
        {
            var search = XElement.Load(Shell("Views", "MoviePilotSearchPanel.xaml"));
            var surfaces = search.Descendants().Where(e => (string?)e.Attribute("Background") == "{ThemeResource EgMediaScrimBrush}").ToArray();
            Assert.Equal(3, surfaces.Length);
            var badges = surfaces.SelectMany(e => e.Descendants()).Where(e => e.Name.LocalName is "TextBlock" or "FontIcon").ToArray();
            Assert.Equal(4, badges.Length);
            var palette = Theme("Palette");
            var contrast = Resource(palette, "HighContrast");
            Assert.Equal("{ThemeResource SystemColorWindowColor}", (string?)Resource(contrast, "EgMediaScrimBrush").Attribute("Color"));
            foreach (var badge in badges)
            {
                var source = (string?)badge.Attribute("Text") == "{x:Bind SourceLabel}";
                var brush = source ? "EgMediaCaptionSecondaryBrush" : "EgMediaCaptionForegroundBrush";
                Assert.Equal("{ThemeResource " + brush + "}", (string?)badge.Attribute("Foreground"));
                Assert.Equal("{ThemeResource SystemColorWindowTextColor}", (string?)Resource(contrast, brush).Attribute("Color"));
                foreach (var theme in new[] { "Dark", "Light" })
                    Assert.Equal(source ? "EgOnScrimDimBrush" : "EgOnScrimBrush",
                        (string?)Resource(Resource(palette, theme), brush).Attribute("ResourceKey"));
            }
            var title = search.Descendants().Single(e => (string?)e.Attribute("Text") == "{x:Bind PosterTitle}");
            Assert.Equal("{ThemeResource EgOnScrimBrush}", (string?)title.Attribute("Foreground"));
        });

        Test("飞牛已移除目录和 Emby 人物列表在三主题验收中显示按需出现的次级操作，返回或取消不写入", () =>
        {
            var files = XElement.Load(Shell("Views", "FnNasRemovedFilesDialog.xaml"));
            var people = XElement.Load(Shell("Views", "MetadataListEditor.xaml"));
            var back = Named(files, "FnNasRemovedBack");
            Assert.Equal("{x:Bind ViewModel.BackVisibility, Mode=OneWay}", (string?)back.Attribute("Visibility"));
            Assert.Equal("OnItemClick", (string?)Named(files, "FnNasRemovedList").Attribute("ItemClick"));
            Assert.Equal("OnSelectionChanged", (string?)Named(people, "Entries").Attribute("SelectionChanged"));
            foreach (var (button, click) in new[] { (back, "OnBack"), (Named(people, "MoveUpButton"), "OnMoveUp"),
                (Named(people, "MoveDownButton"), "OnMoveDown") })
            {
                Assert.Equal("{StaticResource EgDialogSecondaryButtonStyle}", (string?)button.Attribute("Style"));
                Assert.Equal(click, (string?)button.Attribute("Click"));
            }
            var probe = Probe("PosterDialogs");
            foreach (var part in new[] { "CheckRemovedFolderAsync(tag, removed)", "Interlocked.Increment(ref restores)", "Require(restores == 0",
                "await CheckPersonOrderAsync(tag, editor, people, scroll)", "Require(saves == 0 && !editor.Changed" }) Assert.Contains(part, probe);
            var folder = probe.Split("private async Task CheckRemovedFolderAsync(")[1].Split("private static async Task CheckLibraryPosterModeAsync")[0];
            foreach (var part in new[] { "list.SelectedItem = folder", "await model.OpenAsync(folder)", "PanelVisible(back)", "t.Text == model.EmptyText",
                "RequireBodyLane(list)", "RequirePosterControls(dialog, $\"fn-folder-{tag}\"", "fn-folder-{tag}.png", "MetadataInvoke(back)",
                "model.CurrentPath == root && model.Selected is null" }) Assert.Contains(part, folder);
            var order = probe.Split("private async Task CheckPersonOrderAsync(")[1].Split("private static void RequireTrailerFrame")[0];
            foreach (var part in new[] { "entries.SelectedItem = original[1]", "PanelVisible(up) && PanelVisible(down)", "face.SelectedForeground",
                "Aligned(up, down)", "RequirePosterControls(people, $\"emby-people-{tag}\"", "emby-people-{tag}.png", "MetadataInvoke(up)",
                "MetadataInvoke(down)", "entries.SelectedIndex = -1", "people.Rows.SequenceEqual(original)" }) Assert.Contains(part, order);
        });

        Test("飞牛与元数据列表继承行的选中和悬停色，高对比度下说明和拖动手柄保持不透明", () =>
        {
            var scope = Theme("DialogControls");
            var title = Resource(scope, "EgPanelListTitleStyle");
            var caption = Resource(scope, "EgPanelListCaptionStyle");
            Assert.Null(title.Attribute("BasedOn"));
            Assert.Equal("{StaticResource EgPanelListTitleStyle}", (string?)caption.Attribute("BasedOn"));
            Assert.Equal("{StaticResource EgBodyFontSize}", Setter(title, "FontSize"));
            Assert.Equal("{StaticResource EgCaptionFontSize}", Setter(caption, "FontSize"));
            Assert.False(title.Elements().Concat(caption.Elements()).Any(e => (string?)e.Attribute("Property") == "Foreground"));
            const string opacity = "{ThemeResource EgPanelRowCaptionOpacity}";
            Assert.Equal(opacity, Setter(caption, "Opacity"));
            foreach (var theme in new[] { "Dark", "Light", "HighContrast" })
                Assert.Equal(theme == "HighContrast" ? "1" : "0.72", Resource(Resource(scope, theme), "EgPanelRowCaptionOpacity").Value);

            foreach (var (view, name, count) in new[] { ("FnNasMatchDialog", "Results", 2), ("FnNasVersionsDialog", "Files", 2),
                ("FnNasRemovedFilesDialog", "FnNasRemovedList", 3), ("MetadataListEditor", "Entries", 2) })
            {
                var list = XElement.Load(Shell("Views", view + ".xaml")).Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);
                Assert.Equal("Single", (string?)list.Attribute("SelectionMode"), view);
                var labels = list.Descendants().Where(e => e.Name.LocalName == "TextBlock").ToArray();
                Assert.Equal(count, labels.Length, view);
                for (var i = 0; i < labels.Length; i++)
                {
                    var style = i == 0 ? "{StaticResource EgPanelListTitleStyle}" : "{StaticResource EgPanelListCaptionStyle}";
                    CheckLabel(labels[i], style);
                    var broken = new XElement(labels[i]);
                    broken.SetAttributeValue("Foreground", "{ThemeResource EgTextDimBrush}");
                    Assert.Throws<AssertionException>(() => CheckLabel(broken, style));
                    broken.Attribute("Foreground")!.Remove();
                    broken.SetAttributeValue("Style", "{StaticResource EgBodyStyle}");
                    Assert.Throws<AssertionException>(() => CheckLabel(broken, style));
                }
                if (view != "MetadataListEditor") continue;
                var drag = list.Descendants().Single(e => (string?)e.Attribute("Glyph") == "\uE700");
                Assert.Null(drag.Attribute("Foreground"));
                Assert.Equal(opacity, (string?)drag.Attribute("Opacity"));
            }
            foreach (var view in new[] { "FnNasLibraryFilesDialog", "FnNasManageEpisodesDialog" })
            {
                var files = File.ReadAllText(Shell("Views", view + ".xaml.cs"));
                foreach (var role in new[] { "EgPanelListTitleStyle", "EgPanelListCaptionStyle" })
                    Assert.Contains("Style = (Style)Resources[\"" + role + "\"]", files);
            }

            static void CheckLabel(XElement label, string style)
            {
                Assert.Null(label.Attribute("Foreground"));
                Assert.Null(label.Attribute("Opacity"));
                Assert.Equal(style, (string?)label.Attribute("Style"));
            }
        });

        Test("MoviePilot 整理状态菜单保留成功和失败图标，高对比度下继承原生悬停色", () =>
        {
            var scope = Theme("DialogControls");
            var view = XElement.Load(Shell("Views", "MoviePilotSeriesReorganizeDialog.xaml"));
            foreach (var (name, glyph, role, brush) in new[] { ("StatusSuccess", "\uE73E", "EgPanelSuccessIconStyle", "EgAccentBrush"),
                ("StatusFailed", "\uE783", "EgPanelDangerIconStyle", "EgDangerBrush") })
            {
                var item = view.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);
                var icon = item.Descendants().Single(e => e.Name.LocalName == "FontIcon");
                Assert.Equal(glyph, (string?)icon.Attribute("Glyph"));
                Assert.Null(icon.Attribute("Foreground"));
                Assert.Equal("{ThemeResource " + role + "}", (string?)icon.Attribute("Style"));
                foreach (var theme in new[] { "Dark", "Light" })
                    Assert.Equal("{ThemeResource " + brush + "}", Setter(Resource(Resource(scope, theme), role), "Foreground"));
                var highContrast = Resource(Resource(scope, "HighContrast"), role);
                Assert.Equal("FontIcon", (string?)highContrast.Attribute("TargetType"));
                Assert.Null(highContrast.Attribute("BasedOn"));
                Assert.False(highContrast.HasElements);
            }
        });

        Test("AniBT 识别与 MoviePilot 订阅下拉选项继承原生选中和悬停文字色", () =>
        {
            var scrape = XElement.Load(Shell("Views", "AniBtScrapeDialog.xaml"));
            var picker = scrape.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "AnimeChoice");
            Assert.Equal("{ThemeResource EgPanelAccentTextBrush}", (string?)picker.Attribute("Foreground"));
            var choice = picker.Elements().Single(e => e.Name.LocalName == "ComboBox.ItemTemplate");
            var editor = XElement.Load(Shell("Views", "MoviePilotSubscriptionEditor.xaml"));
            foreach (var template in new[] { choice, Resource(editor, "EditorChoiceTemplate") })
            {
                CheckChoice(template);
                var broken = new XElement(template);
                var label = broken.Descendants().First(e => e.Name.LocalName == "TextBlock");
                label.SetAttributeValue("Foreground", "{ThemeResource EgAccentBrush}");
                Assert.Throws<AssertionException>(() => CheckChoice(broken));
                label.Attribute("Foreground")!.Remove();
                label.SetAttributeValue("Style", "{StaticResource EgCaptionStyle}");
                Assert.Throws<AssertionException>(() => CheckChoice(broken));
            }

            // WinUI 的 ComboBoxItem 对 LayoutRoot.Background 与 ContentPresenter.Foreground 成对设值。
            static void CheckChoice(XElement template)
            {
                foreach (var label in template.Descendants().Where(e => e.Name.LocalName == "TextBlock"))
                {
                    Assert.Null(label.Attribute("Foreground"));
                    Assert.Null(label.Attribute("Style"));
                }
            }
        });
    }

    private static void CheckView(string name, XElement root)
    {
        var controls = root.Descendants().ToArray();
        var view = Path.GetFileNameWithoutExtension(name);
        if (view == "CoverDialog" || controls.Any(NeedsForm))
            CheckScope(root, name);
        foreach (var flyout in controls.Where(e => e.Name.LocalName == "Flyout" && e.Descendants().Any(NeedsForm)))
            CheckScope(flyout.Elements().Single(), name + "/" + (string?)flyout.Attribute(X + "Name"));

        static bool NeedsForm(XElement e) => e.Name.LocalName is "TextBox" or "ComboBox" or "NumberBox" or "CalendarDatePicker" or "TimePicker"
            or "ListView" or "GridView" or "ToggleSwitch" or "CheckBox" or "Expander" or "InfoBar" or "AutoSuggestBox";

        static void CheckScope(XElement owner, string id)
        {
            var ns = owner.Name.Namespace;
            var dictionaries = owner.Elements(ns + (owner.Name.LocalName + ".Resources")).Elements(ns + "ResourceDictionary");
            var merged = dictionaries.Elements(ns + "ResourceDictionary.MergedDictionaries").Elements(ns + "ResourceDictionary");
            Assert.Equal(1, dictionaries.Concat(merged).Count(e => (string?)e.Attribute("Source") == Scope), id + " 缺少独立表单资源或重复合入");
        }

        foreach (var e in controls)
        {
            var controlName = (string?)e.Attribute(X + "Name");
            var id = name + "/" + (controlName ?? e.Name.LocalName);
            var style = (string?)e.Attribute("Style");
            switch (e.Name.LocalName)
            {
                case "ComboBox" or "TextBox" or "TimePicker" or "CalendarDatePicker" or "NumberBox":
                    Assert.True(style is null || style == "{StaticResource EgPanel" + e.Name.LocalName + "Style}", id + " " + style);
                    foreach (var key in new[] { "Background", "BorderBrush", "BorderThickness", "CornerRadius", "Template" })
                        Assert.True(e.Attribute(key) is null, id + " 内联覆盖 " + key);
                    foreach (var header in e.Elements().Where(h => h.Name.LocalName.EndsWith(".Header", StringComparison.Ordinal)))
                    {
                        Assert.NotNull(style, id + " 富标题不能再套用字符串模板");
                        Assert.True(header.Elements().Any(label => (string?)label.Attribute("Style") == "{StaticResource EgPanelFieldLabelStyle}"), id);
                    }
                    break;
                case "ScrollViewer" or "GridView" or "ListView" or "ItemsView":
                    var container = (string?)e.Attribute("ItemContainerStyle");
                    if (e.Name.LocalName == "GridView") Assert.Equal("{StaticResource EgPanelGridItemStyle}", container, id);
                    if (e.Name.LocalName == "ListView")
                        Assert.True(container is "{StaticResource EgPanelListItemStyle}" or "{StaticResource EgPanelCardItemStyle}"
                            or "{StaticResource EgPanelSpacedCardItemStyle}", id + " 列表容器 " + container);
                    if (view == "MoviePilotSeasonPicker" && controlName == "EpisodeGroupRail" && e.Name.LocalName == "ScrollViewer"
                        && (string?)e.Attribute("HorizontalScrollMode") == "Enabled" && (string?)e.Attribute("VerticalScrollMode") == "Disabled") break;
                    if (view == "MetadataListEditor" && controlName == "Entries" && e.Name.LocalName == "ListView"
                        && (string?)e.Attribute("ScrollViewer.VerticalScrollMode") == "Disabled") break;
                    Assert.Equal(Lane, (string?)e.Attribute("Padding"), id);
                    break;
                case "MenuFlyout":
                    Assert.Equal("{StaticResource EgPanelMenuPresenterStyle}", (string?)e.Attribute("MenuFlyoutPresenterStyle"), id);
                    break;
                case "MenuFlyoutItem":
                    Assert.Equal("{StaticResource EgPanelMenuItemStyle}", style, id);
                    break;
                case "RadioMenuFlyoutItem":
                    Assert.Equal("{StaticResource EgPanelRadioMenuItemStyle}", style, id);
                    break;
                case "MenuFlyoutSubItem":
                    Assert.Equal("{StaticResource EgPanelSubMenuItemStyle}", style, id);
                    break;
                case "ToggleButton":
                    var toggle = controlName switch
                    {
                        "SelectChoice" or "SeededFilter" or "HitAndRunFilter" => "ResourceFilterOptionStyle",
                        "SelectSite" => "SiteCardToggleStyle",
                        "SubscriptionSitesInput" or "FilterGroupsInput" => "EgPanelTogglePickerStyle",
                        "AllTab" or "UnknownTab" or "VersionsTab" or "MarkedTab" when view == "FnNasManageEpisodesDialog"
                            && e.Ancestors().Any(a => (string?)a.Attribute(X + "Name") == "EpisodeTabs") => "EgPageTabStyle",
                        _ => "EgPanelLockStyle"
                    };
                    Assert.Equal("{StaticResource " + toggle + "}", style, id);
                    break;
                case "DropDownButton":
                    Assert.Equal(controlName is "SortOrder" or "OpenFacet" ? "{StaticResource EgPanelFacetButtonStyle}"
                        : "{StaticResource EgPanelDropDownButtonStyle}", style, id);
                    break;
                case "ToggleSwitch":
                    if (e.Attribute("Header") is not null)
                    {
                        var compact = (string?)e.Attribute(X + "Name") is "UploadForced" or "UploadHearingImpaired" or "SpecialsSwitch" or "UnairedSwitch";
                        Assert.Equal(compact ? "{StaticResource EgPanelCompactLabeledSwitchStyle}" : "{StaticResource EgPanelLabeledSwitchStyle}", style, id);
                    }
                    else Assert.True(style is null, id);
                    Assert.True(e.Attribute("OffContent") is null && e.Attribute("OnContent") is null, id);
                    break;
                case "CheckBox":
                    Assert.True(style is null or "{StaticResource EgPanelOptionStyle}", id);
                    break;
                case "Expander" or "InfoBar":
                    Assert.True(style is null || style == "{StaticResource EgPanel" + e.Name.LocalName + "Style}", id);
                    foreach (var key in new[] { "Background", "BorderBrush", "CornerRadius", "Template" })
                        Assert.True(e.Attribute(key) is null, id + " 内联覆盖 " + key);
                    break;
                case "Button":
                    Assert.True(style is "{StaticResource EgDialogSecondaryButtonStyle}" or "{StaticResource EgDialogPrimaryButtonStyle}"
                        or "{StaticResource EgDialogDangerButtonStyle}" or "{StaticResource EgPanelIconButtonStyle}"
                        or "{StaticResource EgPanelCloseButtonStyle}" or "{StaticResource EgPanelCardButtonStyle}"
                        or "{StaticResource EgPanelLinkButtonStyle}" or "{StaticResource EgPanelDangerLinkStyle}"
                        or "{StaticResource EgPanelToolbarIconStyle}" or "{StaticResource EgPanelToolbarButtonStyle}"
                        or "{StaticResource EgPanelPickerButtonStyle}" or "{StaticResource EgPanelRemoveFilterStyle}"
                        or "{StaticResource EgArtworkTileStyle}" or "{StaticResource EgResourceButtonStyle}"
                        || style == "{StaticResource EgEpisodeGroupButtonStyle}" && (view, controlName) is
                            ("MoviePilotSeasonPicker", "PickEpisodeGroup") or ("MoviePilotMediaSeasonsView", "SwitchEpisodeGroup")
                        || style == "{StaticResource EgPanelPosterActionStyle}" && Path.GetFileNameWithoutExtension(name) == "MoviePilotSearchPanel"
                        || style == "{StaticResource EgIconButtonStyle}" && Path.GetFileNameWithoutExtension(name) == "MoviePilotMediaSeasonsView", id + " " + style);
                    break;
            }
        }
    }

    private static string? Setter(XElement style, string key) => (string?)style.Elements()
        .Single(e => (string?)e.Attribute("Property") == key).Attribute("Value");
    private static XElement Named(XElement root, string name) => root.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);
    private static XElement Resource(XElement root, string key) => root.Descendants().Single(e => (string?)e.Attribute(X + "Key") == key);
    private static XElement Theme(string file) => XElement.Load(Shell("Theme", file + ".xaml"));

    private static string Shell(params string[] parts)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                return Path.Combine([directory.FullName, "src", "Momoka.Shell", .. parts]);
        throw new InvalidOperationException("本树源码缺失");
    }

    private static string Probe(string name) => File.ReadAllText(Shell($"ShellNavigationProbe.{name}.cs"));
}
