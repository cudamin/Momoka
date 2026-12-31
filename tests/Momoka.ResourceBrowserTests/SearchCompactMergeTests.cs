using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>Checks the search-branch integration against the current tree, not rendered WinUI.</summary>
internal static class SearchCompactMergeTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Register(string sourceRoot)
    {
        Test("标题搜索：宽窗保留原生输入，标题栏跨页共用同一组编辑与提交事件", () =>
        {
            var shell = Load(sourceRoot, "ShellPage.xaml");
            var input = Named(shell, "TitleSearchBox");
            Assert.Equal("Find", input.Attribute("QueryIcon")?.Value);
            Assert.Equal("OnTitleSearchGotFocus", input.Attribute("GotFocus")?.Value);
            CheckSearchTextAlignment(shell, LoadStyles(sourceRoot), "TitleSearchBox");
            var title = ReadView(sourceRoot, "ShellPage.Search.cs");
            var owner = ReadView(sourceRoot, "ShellPage.xaml.cs");
            Assert.Contains("new TitleSearchBar(TitleSearchBox, TitleSearchSource, OpenSearch", owner);
            Assert.Contains("new TitleSearchHistory(TitleSearchBox, _searchBar, _session, _settings", owner);
            Assert.Contains("searchBoxArea && ActualWidth >= 700", owner);
            Assert.Contains("TitleSearchBox.Width = Math.Clamp(ActualWidth - 2 * (CaptionRoom() + 72), 200, 600)", owner);
            Assert.Contains("Sync(shown, _settings?.Settings.MoviePilot.Enabled == true)", owner);
            var search = ReadView(sourceRoot, "TitleSearchBar.cs");
            Assert.Contains("previous?.SetTitleInput(null, null)", search);
            Assert.Contains("page.SetTitleInput(_box, Refresh)", search);
            Assert.Contains("_box.Text = string.Empty", search);
            var page = LibraryPageSource(sourceRoot);
            Assert.Contains("SearchEditor => _titleInput ?? SearchInput", page);
            Assert.Contains("SearchEntry.Visibility = input is null ? Visibility.Visible : Visibility.Collapsed", page);
            Assert.Contains("input.Text = ViewModel.SearchText", page);
            var history = ReadView(sourceRoot, "TitleSearchHistory.cs");
            foreach (var action in new[] { "GotFocus", "QuerySubmitted", "TextChanged" })
            {
                Assert.Equal(1, history.Split($"box.{action} +=").Length - 1, action);
                Assert.DoesNotContain($"input.{action} +=", page);
            }
            Assert.Contains("_guard.TakeQuerySubmitted()", history);
            Assert.Contains("_bar.Page?.ApplySearchEdit(text)", history);
            Assert.Contains("_bar.Submit(text)", history);
            Assert.DoesNotContain("TitleSearchTransition", title + page);
        });
        Test("标题搜索从侧栏主页回退时验证隐藏的箭头与可用的返回命令", () =>
        {
            var source = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.Sidebar.cs"));
            var start = source.IndexOf("private async Task TitleSearchNavigationAsync()", StringComparison.Ordinal);
            var end = source.IndexOf("async Task CheckAsync(", start, StringComparison.Ordinal);
            var check = source[start..end];
            Assert.DoesNotContain("ButtonAutomationPeer", check);
            Assert.DoesNotContain("InvokeButton(back)", check);
            Assert.Equal(2, check.Split("await ReturnAsync(shell);").Length - 1);
            Assert.Contains("shell.Pages.CanGoBack", check);
            Assert.Contains("back.Visibility == Visibility.Collapsed", check);
            Assert.Contains("shell.KeyboardAccelerators.Any", check);
            Assert.Contains("Call(shell, \"GoBack\");", check);
            Assert.Contains("ReferenceEquals(frame.Content, cached)", check);
            Assert.Contains("SearchInputFocused", check);
            Assert.Contains("UiAnimationLevel.Full, UiAnimationLevel.Reduced, UiAnimationLevel.Off", check);
            Assert.Contains("HomeMotion.ApplyPreference(original, gpu);", check);
            Assert.Contains("CheckAsync(shell, level, reuse: true)", check);
            Assert.Contains("CheckAsync(shell, level, reuse: false)", check);
            Assert.DoesNotContain("HomeMotion.PreferenceEnabled", source);
            var run = source[end..source.IndexOf("private async Task TitleSearchActivationAsync()", end, StringComparison.Ordinal)];
            Assert.Contains("HomeMotion.PreferenceLevel == level", run);
            Assert.Contains("PanelVisible(title) && !PanelVisible(input) && focused", run);
            Assert.Contains("Math.Abs(box.Width - 600) < 1", run);
            Assert.Contains("Math.Abs(box.Left - before.Left) < 1", run);
            Assert.Contains("Math.Abs(box.Top - before.Top) < 1", run);
            Assert.Contains("frame.BackStackDepth == depth", run);
            Assert.Contains("editor.Text = \"星旅\"", run);
            Assert.Contains("InvokeButton(query)", run);
            Assert.Contains("search.ViewModel.Cards.Count == 2", run);
            Assert.Contains("!PanelVisible(source) && !PanelVisible(tabs) && tabs.SelectedIndex == 0", run);
            Assert.Contains("title-search-results-screen.png", run);
            Assert.Contains("title-search-narrow-screen.png", run);
            Assert.Contains("input.Text == \"星旅\"", run);
            Assert.DoesNotContain("TitleSearchTransition", run);
        });
        Test("聚合搜索验收在两来源都出现后检查实际卡片与说明文字", () =>
        {
            var probe = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.Aggregate.cs"));
            var start = probe.IndexOf("await LayoutAtClientSizeAsync(search, width, 900)", StringComparison.Ordinal);
            var end = probe.IndexOf("aggregate-search-{width}-screen.png", start, StringComparison.Ordinal);
            var check = probe[start..end];
            Assert.Contains("await UntilAsync(", check);
            Assert.Contains("VisibleAggregateCards(search)", check);
            Assert.Contains("keys.Contains(first.Key) && keys.Contains(second.Key)", check);
            Assert.Contains("AssertAggregateLabels(search, first, second)", check);
            Assert.Contains("VisibleArea(card, page) > 0", probe);
            Assert.Contains("Require(matches.Length > 0", probe);
        });
        Test("搜索返回：工具栏由页面来源统一显隐，绑定不再覆盖", () =>
        {
            var xml = Load(sourceRoot, "LibraryPage.xaml");
            Assert.Equal("Collapsed", Named(xml, "ToolbarSurface").Attribute("Visibility")?.Value);
            var source = LibraryPageSource(sourceRoot);
            Assert.Contains("if (e.PropertyName == nameof(LibraryViewModel.ToolbarVisibility))", source);
            Assert.Contains("ToolbarSurface.Visibility = _request?.IsSearch == true ? Visibility.Collapsed : ViewModel.ToolbarVisibility", source);
        });
        Test("搜索合并：提交时才出现站点选择，保留中性焦点与原生查询事件", () =>
            CheckSearchEntry(Load(sourceRoot, "LibraryPage.xaml")));

        Test("搜索合并：订阅结果保留点击入口与滚动条车道，不恢复来源筛选", () =>
            CheckSubscriptionPanel(Load(sourceRoot, "MoviePilotSearchPanel.xaml")));

        Test("MoviePilot 搜索进度卡单独加载也能解析标题和年份的主题前景", () =>
        {
            var xml = Load(sourceRoot, "MoviePilotSearchProgressView.xaml");
            Assert.True(xml.Descendants().Any(node => node.Attribute("Source")?.Value == "ms-appx:///Theme/OptionSelection.xaml"));
            foreach (var field in new[] { "TitleText", "YearText" })
            {
                var text = xml.Descendants().Single(node => node.Attribute("Text")?.Value == "{x:Bind ViewModel." + field + ", Mode=OneWay}");
                Assert.Equal("{ThemeResource EgAccentSoftBrush}", text.Parent?.Attribute("Background")?.Value);
                Assert.Equal("{ThemeResource EgPanelAccentTextBrush}", text.Attribute("Foreground")?.Value, field);
            }
        });

        Test("MoviePilot 海报三项操作共用 30 DIP 热区和遮罩前景，拒绝局部尺寸覆盖", () =>
        {
            var xml = Load(sourceRoot, "MoviePilotSearchPanel.xaml");
            var styles = LoadStyles(sourceRoot);
            CheckPosterActions(xml, styles);
            Named(xml, "ReviewMovieSubscription").SetAttributeValue("Width", "30");
            Assert.Throws<AssertionException>(() => CheckPosterActions(xml, styles));
        });

        Test("搜索来源：开启 MoviePilot 才显示下拉，断线保留选择，关闭后恢复媒体库", () =>
        {
            var page = LibraryPageSource(sourceRoot);
            Assert.Contains("SourceTabs.Visibility = _titleInput is null ? ViewModel.MoviePilotTabsVisibility : Visibility.Collapsed", page);
            Assert.Equal("False", (string?)Named(Load(sourceRoot, "LibraryPage.xaml"), "SourceTabs").Attribute(Xaml + "Load"));
            Assert.Contains("var sourceTabs = request.IsSearch ? EnsureSourceTabs() : SourceTabs;", page);
            Assert.Contains("request.IsSearch && _settings.Settings.MoviePilot.Enabled ? request.SearchSource : 0", page);
            Assert.Contains("get => SourceTabs is null ? 0 : Math.Clamp(SourceTabs.SelectedIndex, 0, 4)", page);
            Assert.Contains("RestoreLibraryIfDisabled();", page);
            Assert.Contains("if (_moviePilot?.Enabled == false && SearchSource != 0) ChooseSearchSource(0);",
                ReadView(sourceRoot, "LibraryPage.SearchInput.cs"));
            Assert.Contains("if (!SearchSourceAvailable)", page);
            Assert.Contains("SearchUnavailableSurface.Visibility = available ? Visibility.Collapsed : Visibility.Visible", page);
            Assert.DoesNotContain("SearchSource => SourceTabs.Visibility", page);
            var vm = TestHarness.ViewModelSource(sourceRoot, "LibraryViewModel.cs");
            Assert.Contains("Show(_request?.IsSearch == true && _settings?.Settings.MoviePilot.Enabled == true)", vm);
            var bar = ReadView(sourceRoot, "TitleSearchBar.cs");
            Assert.Contains("_source.Visibility = shown && enabled ? Visibility.Visible : Visibility.Collapsed", bar);
            Assert.Contains("_page.ChooseSearchSource(source.SelectedIndex)", bar);
            Assert.Contains("_page?.SelectedSearchSource ?? _draftSource", bar);
            var performanceProbe = File.ReadAllText(Path.Combine(sourceRoot,
                "src/Momoka.Shell/ShellNavigationProbe.Performance.cs"));
            Assert.Contains("Get<object?>(normal, \"SourceTabs\") is null", performanceProbe);
            Assert.Contains("!ReferenceEquals(cachedSearch, cachedLibrary)", performanceProbe);
            Assert.Contains("!cachedLibrary.MoviePilotPanelCreated", performanceProbe);
        });

        Test("提交搜索：原生查询键保留键盘与辅助功能，只有资源和字幕需要确认站点", () =>
        {
            var page = LibraryPageSource(sourceRoot);
            Assert.Contains("remember && SearchSource is 2 or 3 && !string.IsNullOrWhiteSpace(text)", page);
            Assert.Contains("!await SearchSitePicker.ConfirmSearchAsync()", page);
            Assert.Contains("source != SearchSource || !SearchSourceAvailable || ViewModel.SearchText != text", page);
            Assert.DoesNotContain("SearchSiteSlot.Place(", page);
            var field = ReadView(sourceRoot, "TitleSearchBar.cs");
            Assert.Contains("SearchSiteSlot.ConfigureSubmit(box)", field);
            var slot = ReadView(sourceRoot, "SearchSiteSlot.cs");
            Assert.DoesNotContain("ColumnDefinitions.Insert", slot);
            Assert.Contains("query.Width = 64", slot);
            Assert.Contains("query.MinWidth = 64", slot);
            Assert.Contains("query.IsTabStop = true", slot);
            Assert.Contains("AutomationProperties.SetAccessibilityView(query, AccessibilityView.Content)", slot);
            Assert.Contains("UiText.Translate(\"搜索\")", slot);
            Assert.Contains("AutomationProperties.SetName(query, label)", slot);
            Assert.Contains("ToolTipService.SetToolTip(query, label)", slot);
        });

        Test("搜索来源：进入 MP 资源时自动铺 MoviePilot 网页端上次搜索缓存", () =>
        {
            var page = LibraryPageSource(sourceRoot);
            Assert.Contains(
                "if (available && source == 2 && _moviePilotResources is { } cached && ViewModel.SearchText.Trim().Length == 0)",
                page);
            Assert.Contains("_ = cached.LoadCachedResultsAsync();", page);
            var view = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/MoviePilotVersionsView.xaml.cs"));
            Assert.Contains("internal Task LoadCachedResultsAsync() => ViewModel.LoadCachedResultsAsync();", view);
            var vm = File.ReadAllText(Path.Combine(sourceRoot,
                "src/Momoka.Shell/ViewModels/MoviePilotVersionsViewModel.cs"));
            Assert.Contains("internal async Task LoadCachedResultsAsync()", vm);
            Assert.Contains("if (service is not { Available: true } || Busy || Browser.HasResults", vm);
            Assert.Contains("|| _lastKeyword.Length != 0) return;", vm);
            Assert.Contains("BeginBackgroundLoad()", vm);
        });

        Test("搜索来源：标题栏与窄窗各把下拉放在输入框左端，没有单独的来源行", () =>
        {
            CheckSearchField(Load(sourceRoot, "LibraryPage.xaml"), "SearchEntry", "SearchInput", "SourceTabs");
            CheckSearchField(Load(sourceRoot, "ShellPage.xaml"), "TitleSearchHost", "TitleSearchBox", "TitleSearchSource");
        });

        Test("搜索来源：拒绝把下拉移回独立行或让旧的选站按钮占位", () =>
        {
            var xml = Load(sourceRoot, "LibraryPage.xaml");
            Named(xml, "SourceTabs").SetAttributeValue("Grid.Row", "1");
            Assert.Throws<AssertionException>(() => CheckSearchField(xml, "SearchEntry", "SearchInput", "SourceTabs"));
            Named(xml, "SearchSitePicker").SetAttributeValue("Visibility", "Visible");
            Assert.Throws<AssertionException>(() => CheckSearchEntry(xml));
        });

        Test("搜索合并：紧凑探针与来源退役检查共存", () =>
        {
            var source = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SearchLayout.cs"));
            Assert.Contains("await PersistentSearchHeaderAsync(page)", source);
            Assert.Contains("picker.Name == \"SourceFilter\"", source);
            Assert.Contains("NewMediaSearches(mp.Paths, beforeReturnSearch)", source);
            Assert.Contains("NewMediaSearches(mp.Paths, beforeRepeatSearch)", source);
            Assert.DoesNotContain("subscriptionPanel.ViewModel.SourceChoices", source);
            // The merged selector adds 4/8 DIP at the top; probes must read that live margin
            // while keeping the caption-button clearance and tight content gap strict.
            Assert.Contains("Math.Abs(box.Top - search.Margin.Top) <= 1", source);
            Assert.Contains("search.Margin.Top is 4 or 8", source);
            Assert.Contains("Get<Grid>(page, \"PageRoot\").Margin.Top == 40", source);
            Assert.Contains("Bounds(search, page).Top >= 32", source);
            var aniBt = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.AniBt.cs"));
            Assert.Contains("Math.Abs(top - surface.Margin.Top) <= 1", aniBt);
            Assert.Contains("surface.Margin.Top is 4 or 8", aniBt);
            Assert.Contains("pageRoot.Margin.Top == 40", aniBt);
            Assert.Contains("TransformToVisual(page).TransformPoint(default).Y >= 32", aniBt);
            Assert.Contains("gap is >= 7 and <= 9", aniBt);
            Assert.Contains("focusResults.Focus(FocusState.Programmatic)", aniBt);
            var inputGuard = aniBt.IndexOf("selectionInput == \"离线动画\"", StringComparison.Ordinal);
            var identityGuard = aniBt.IndexOf("panel.ViewModel.Results.Contains(firstAnime)", StringComparison.Ordinal);
            var open = aniBt.IndexOf("await firstAnime.OpenCommand.ExecuteAsync(null)", StringComparison.Ordinal);
            Assert.True(inputGuard >= 0 && identityGuard > inputGuard && open > identityGuard,
                "番剧资源验证必须先核当前输入与原行身份，不得绕过结果守卫");
        });

        Test("搜索输入：占位与实际输入垂直居中，保留原生文本框模板", () =>
            CheckSearchTextAlignment(Load(sourceRoot, "LibraryPage.xaml"), LoadStyles(sourceRoot)));

        Test("搜索输入：居中契约拒绝退回顶部对齐", () =>
        {
            var xml = Load(sourceRoot, "LibraryPage.xaml");
            Named(xml, "SearchInput").SetAttributeValue("VerticalContentAlignment", "Top");
            Assert.Throws<AssertionException>(() => CheckSearchTextAlignment(xml, LoadStyles(sourceRoot)));
        });

        Test("搜索合并：版本窗口保留原生输入，站点选择在提交时出现", () =>
        {
            var xml = Load(sourceRoot, "MoviePilotVersionsView.xaml");
            var input = Named(xml, "SearchInput");
            CheckSearchTextAlignment(xml, LoadStyles(sourceRoot));
            Assert.Equal("Find", input.Attribute("QueryIcon")?.Value);
            Assert.True(input.Attribute("Header") is null, "窗口里仍挂着搜索框上方的标题");
            Assert.Equal("Collapsed", Named(xml, "SearchSitePicker").Attribute("Visibility")?.Value);
            Assert.False(xml.Descendants().Any(node => node.Name.LocalName == "TextBlock"
                && (string?)node.Attribute("Text") == "搜索 MoviePilot 资源"), "窗口里仍有「搜索 MoviePilot 资源」这行字");
            var source = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/MoviePilotVersionsView.xaml.cs"));
            Assert.Contains("SearchSiteSlot.ConfigureSubmit(SearchInput)", source);
            Assert.Contains("await SearchSitePicker.ConfirmSearchAsync()", source);
            Assert.DoesNotContain("SearchSitePicker.Visibility =", source);
        });

        Test("搜索输入：隐藏搜索标题但保留普通媒体库标题绑定", () =>
        {
            var xml = Load(sourceRoot, "LibraryPage.xaml");
            var title = Named(xml, "LibraryTitle");
            Assert.Equal("{x:Bind ViewModel.Heading, Mode=OneWay}", title.Attribute("Text")?.Value);
            Assert.Equal("{x:Bind local:LibraryPage.BrowseHintVisibility(ViewModel.SearchVisibility), Mode=OneWay}",
                title.Attribute("Visibility")?.Value);
            var source = LibraryPageSource(sourceRoot);
            Assert.Contains("LibraryTitle.Visibility = search || folderDrillDown || detailLibrary ? Visibility.Collapsed : Visibility.Visible", source);
            Assert.Contains("Grid.SetRow(SearchSurface, search ? 0 : 1)", source);
            Assert.DoesNotContain("HeaderTitle(", source);
        });

        Test("搜索输入：外卡不绘制，不占内边距", () =>
            CheckSearchSurface(Load(sourceRoot, "LibraryPage.xaml")));

        Test("搜索来源：闭合时使用次级常规文字，展开沿用原生下拉和高对比度回退", () =>
        {
            CheckSourceStyle(LoadStyles(sourceRoot));
            CheckSourcePalette(XDocument.Load(Path.Combine(sourceRoot, "src/Momoka.Shell/Theme/Palette.xaml")));
        });

        Test("搜索说明：当前窗口宽度、来源和站点确认流程与布局一致", () =>
        {
            var readme = File.ReadAllText(Path.Combine(sourceRoot, "tests/Momoka.ResourceBrowserTests/README.md"));
            foreach (var phrase in new[] { "窗口宽度达到 700 DIP", "宽度上限 600 DIP", "窄窗改用页内搜索框",
                "五个来源的原生下拉", "关闭 MoviePilot 后隐藏下拉", "提交时确认站点", "写入就绪回执前恢复原设置" })
                Assert.Contains(phrase, readme);
        });

        Test("搜索来源：拒绝常驻不透明底色和自定义弹出模板", () =>
        {
            var styles = LoadStyles(sourceRoot);
            var style = styles.Descendants().Single(node => (string?)node.Attribute(Xaml + "Key") == "EgSearchSourceStyle");
            var background = style.Elements().Single(node => (string?)node.Attribute("Property") == "Background");
            background.SetAttributeValue("Value", "Black");
            Assert.Throws<AssertionException>(() => CheckSourceStyle(styles));
            background.SetAttributeValue("Value", "Transparent");
            style.Add(new XElement(style.Name.Namespace + "Setter", new XAttribute("Property", "Template")));
            Assert.Throws<AssertionException>(() => CheckSourceStyle(styles));
        });

        Test("搜索来源：拒绝漏项、来源顺序变化或缺少辅助名称", () =>
        {
            var xml = Load(sourceRoot, "ShellPage.xaml");
            var items = Named(xml, "TitleSearchSource").Elements().ToArray();
            var name = items[2].Attribute("AutomationProperties.Name")!;
            name.Remove();
            Assert.Throws<AssertionException>(() => CheckSearchField(xml, "TitleSearchHost", "TitleSearchBox", "TitleSearchSource"));
            items[2].Add(name);
            items[2].Remove();
            Assert.Throws<AssertionException>(() => CheckSearchField(xml, "TitleSearchHost", "TitleSearchBox", "TitleSearchSource"));
            items[1].AddBeforeSelf(items[2]);
            Assert.Throws<AssertionException>(() => CheckSearchField(xml, "TitleSearchHost", "TitleSearchBox", "TitleSearchSource"));
        });

        Test("搜索来源：宽窄窗使用同一套标签和编辑留白，关闭 MoviePilot 后不再留空", () =>
        {
            var page = LibraryPageSource(sourceRoot);
            Assert.Contains("var formWidth = Math.Min(600, width)", page);
            Assert.Contains("SearchEntry.Width = formWidth", page);
            Assert.Contains("editor.PlaceholderText = SearchHeaderText.Placeholder(SearchSource", page);
            Assert.Contains("SearchField.Layout(SearchInput, SourceTabs, formWidth)", page);
            var field = ReadView(sourceRoot, "TitleSearchBar.cs");
            Assert.Contains("SearchField.Layout(_box, _source, _box.Width)", field);
            Assert.Contains("SearchHeaderText.Label(i, width)", field);
            Assert.Contains("if (source.Visibility == Visibility.Visible)", field);
            Assert.Contains("left = source.Width + 12", field);
            Assert.Contains("editor.Padding = new Thickness(left, 0, 6, 0)", field);
            var probe = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SearchLayout.cs"));
            Assert.Contains("RequireSearchSourceLayout(page, 0, enabled: false)", probe);
            Assert.Contains("sources.Visibility == Visibility.Collapsed && editor.Left <= 16", probe);
            Assert.Contains("viewport.Left + field.Padding.Left", probe);
            Assert.Contains("viewport.Width - field.Padding.Left - field.Padding.Right", probe);
            Assert.Contains("box.Right <= editor.Left + 1", probe);
        });

        Test("搜索来源：原生辅助功能展开、选择与实屏取证覆盖两处下拉", () =>
        {
            var title = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.Sidebar.cs"));
            var page = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SearchLayout.cs"));
            Assert.Contains("new ComboBoxAutomationPeer(sources)", page);
            Assert.Contains("new ComboBoxItemDataAutomationPeer(item, owner)", page);
            Assert.Contains("PatternInterface.ExpandCollapse", page);
            Assert.Contains("PatternInterface.SelectionItem", page);
            Assert.Contains("search-sources-open-screen.png", page);
            Assert.Contains("title-search-sources-open-screen.png", title);
            Assert.Contains("title-search-source-unavailable-screen.png", title);
            Assert.Contains("fixture.Settings.MoviePilot.Enabled = false", title);
            Assert.Contains("!PanelVisible(source) && Math.Abs(editor.Padding.Left - padding) < 1", title);
        });

        Test("搜索输入：契约拒绝重新套外卡", () =>
        {
            var xml = Load(sourceRoot, "LibraryPage.xaml");
            Named(xml, "SearchSurface").SetAttributeValue("Background", "{ThemeResource EgSurfaceBrush}");
            Assert.Throws<AssertionException>(() => CheckSearchSurface(xml));
        });

        Test("搜索来源：契约拒绝用纯色替换主题下拉的亚克力", () =>
        {
            var colors = XDocument.Load(Path.Combine(sourceRoot, "src/Momoka.Shell/Theme/Palette.xaml"));
            var brush = colors.Descendants().First(node => (string?)node.Attribute(Xaml + "Key") == "ComboBoxDropDownBackground");
            brush.Name = brush.Name.Namespace + "SolidColorBrush";
            Assert.Throws<AssertionException>(() => CheckSourcePalette(colors));
        });

        Test("搜索合并：焦点契约拒绝误恢复强调色", () =>
        {
            var xml = Load(sourceRoot, "LibraryPage.xaml");
            var input = Named(xml, "SearchInput");
            var ns = input.Name.Namespace;
            input.Element(ns + "AutoSuggestBox.Resources")!.Element(ns + "ResourceDictionary")!.Add(
                new XElement(ns + "StaticResource", new XAttribute(Xaml + "Key", "TextControlBorderBrushFocused"),
                    new XAttribute("ResourceKey", "EgAccentBrush")));
            Assert.Throws<AssertionException>(() => CheckSearchEntry(xml));
        });

        Test("精确资源：操作说明与订阅卡入口、返回及实屏取证一致", () =>
        {
            string Read(string path) => File.ReadAllText(Path.Combine(sourceRoot, path));
            var guide = Read("docs/MoviePilot订阅.md");
            Assert.DoesNotContain("并支持按来源筛选", guide);
            Assert.DoesNotContain("返回订阅搜索保留已选来源", guide);
            foreach (var phrase in new[] { "来源仅在卡片上显示", "不会立即搜索", "保留原关键词和滚动位置", "用户已将焦点移到别处" })
                Assert.Contains(phrase, guide);
            var styles = Read("docs/前端一致性.md");
            Assert.Contains("| 订阅搜索的精确资源面板 | `MoviePilotResourcePanel` |", styles);
            Assert.Contains("搜索按钮换行", styles);
            Assert.Contains("搜索页和资源面板在同一帧切换", styles);
            var steps = Read("docs/开发与验证.md");
            var cards = Read("src/Momoka.Shell/ShellNavigationProbe.SearchCards.cs");
            foreach (var direction in new[] { "enter", "back" })
            {
                Assert.Contains($"search-exact-{direction}-*.png", steps);
                Assert.Contains($"CaptureExactTransitionAsync(\"{direction}\"", cards);
            }
            const string log = "search-exact-adaptive.txt";
            Assert.Contains(log, steps);
            var adaptive = Read("src/Momoka.Shell/ShellNavigationProbe.SearchExact.cs");
            Assert.Contains(log, adaptive);
            Assert.DoesNotContain("TryMoveFocus(FocusNavigationDirection.Previous", adaptive);
            Assert.Contains("FocusManager.FindFirstFocusableElement(panel)", adaptive);
            Assert.Contains("FocusManager.FindLastFocusableElement(panel)", adaptive);
            Assert.Contains("FocusManager.FindFirstFocusableElement(page)", adaptive);
            Assert.Contains("FocusManager.FindLastFocusableElement(page)", adaptive);
            Assert.Contains("ShellNavigationProbe.SearchExact.cs", Read("src/Momoka.Shell/Probes.Exclude.props"));
        });

        Test("精确资源：换回目标宽度后在同次布局内核对警告与结果，拍屏后复量", () =>
        {
            var source = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SearchExact.cs"));
            var begin = source.IndexOf("async Task ResizeForInspectionAsync", StringComparison.Ordinal);
            Assert.True(begin >= 0, "精确搜索应先按目标尺寸等待排版");
            var check = source[begin..source.IndexOf("async Task CheckWrapAsync", begin, StringComparison.Ordinal)];
            var width = check.IndexOf("Math.Abs(page.ActualWidth - width)", StringComparison.Ordinal);
            var render = check.IndexOf("await Task.WhenAll(frameWait, LayoutAsync(page))", StringComparison.Ordinal);
            var inspect = check.IndexOf("await ResizeForInspectionAsync(width)", StringComparison.Ordinal);
            var sample = check.IndexOf("var text = Bounds(warning, page)", StringComparison.Ordinal);
            var capture = check.IndexOf("await SaveProbeScreenAsync", StringComparison.Ordinal);
            Assert.True(width >= 0 && render > width && inspect > render && sample > inspect && capture > sample);
            Assert.Contains("ResizeProbeClient(width, 560)", check[..width]);
            Assert.Contains("RequireIslandMatchesClient()", check[render..inspect]);
            Assert.Contains("var frameWait = WaitForDiagnosticsFrameAsync();", check[width..render]);
            Assert.DoesNotContain("UntilAsync", check[render..]);
            Assert.Contains("text.Bottom <= results.Top + 1", check[sample..capture]);
            Assert.Contains("!warning.IsTextTrimmed", check[sample..capture]);
            Assert.Contains("!b.IsEnabled || Hits(b)", check[sample..capture]);
            Assert.Contains("text.Equals(afterText)", check[capture..]);
            Assert.Contains("results.Equals(afterResults)", check[capture..]);
            Assert.Contains("viewport == afterViewport", check[capture..]);
            Assert.Contains("if (!fits || !stable) failures.Add(id)", check[capture..]);
            var wrap = source[source.IndexOf("async Task CheckWrapAsync", begin, StringComparison.Ordinal)..];
            var move = wrap.IndexOf("await ResizeForInspectionAsync(width)", StringComparison.Ordinal);
            Assert.True(move >= 0 && move < wrap.IndexOf("var row = Grid.GetRow(actions)", StringComparison.Ordinal));
            Assert.Contains("!group.Equals(Bounds(actions, page))", wrap);
        });

        Test("精确资源：片名与集号可见，换行临界点从两侧验证", () =>
        {
            var cards = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SearchCards.cs"));
            var adaptive = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SearchExact.cs"));
            Assert.Contains("CheckFirstResourceHeading(list, browser.ViewModel.Rows[0])", cards);
            Assert.Contains("CheckFirstResourceHeading(list, browser.ViewModel.Rows[0])", adaptive);
            Assert.DoesNotContain("CompactCardHeight : 1)", cards);
            Assert.DoesNotContain("184 : 1)", adaptive);
            Assert.Contains("threshold + 1, threshold, threshold - 1, threshold, threshold + 1", adaptive);
            Assert.Contains("Grid.GetRow(actions)", adaptive);
            Assert.Contains("Get<Grid>(panel, \"ResourceActions\")", adaptive);
            Assert.Contains("search-exact-wrap-", adaptive);
            Assert.Contains("search-exact-wrap-", File.ReadAllText(Path.Combine(sourceRoot, "docs/开发与验证.md")));
        });
        Test("资源卡：重复跨列后，按实际渲染和原文核对省略提示", () =>
        {
            var source = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SearchCards.cs"));
            var begin = source.IndexOf("async Task<TextBlock[]> CheckCardAsync", StringComparison.Ordinal);
            Assert.True(begin >= 0);
            var check = source[begin..source.IndexOf("private static Grid FirstResourceCard", begin, StringComparison.Ordinal)];
            Assert.Contains("800, 1040, 800, 1040", source);
            var start = source.IndexOf("var descriptions = new Dictionary", StringComparison.Ordinal);
            Assert.True(start >= 0 && start < begin);
            var sizes = source[start..begin];
            Assert.DoesNotContain("await LayoutAtClientSizeAsync", sizes);
            Assert.DoesNotContain("await LayoutAsync(page)", sizes);
            // 首轮说明、大字换列和长描述三轮都在 CheckCardAsync 内等到排版帧，缩放只调窗口。
            Assert.Equal(3, sizes.Split("ResizeProbeClient(width, 880)", StringSplitOptions.None).Length - 1);
            var width = check.IndexOf("Math.Abs(page.ActualWidth - width)", StringComparison.Ordinal);
            var render = check.IndexOf("var frameWait = WaitForDiagnosticsFrameAsync();", StringComparison.Ordinal);
            var completed = check.IndexOf("await Task.WhenAll(frameWait, LayoutAsync(page))", StringComparison.Ordinal);
            var card = check.IndexOf("FirstResourceCard(list)", StringComparison.Ordinal);
            Assert.True(width >= 0 && render > width && completed > render && card > completed);
            Assert.DoesNotContain("UntilAsync", check[render..]);
            Assert.Contains("ProbeHostState(page)", check);
            Assert.Contains("label.IsTextTrimmed ? Equals(tip, text) : tip is null", check);
            Assert.Contains("descriptionTrimmed/hasTip=", check);
        });

        Test("搜索合并：订阅契约拒绝旧分支重新带回来源筛选", () =>
        {
            var xml = Load(sourceRoot, "MoviePilotSearchPanel.xaml");
            Named(xml, "SearchContent").Add(new XElement(xml.Root!.Name.Namespace + "ComboBox",
                new XAttribute(Xaml + "Name", "SourceFilter")));
            Assert.Throws<AssertionException>(() => CheckSubscriptionPanel(xml));
        });
    }

    /// <summary>库页已拆分为多个 partial，源码契约按 Header → SearchLifecycle → 主文件的顺序读整体。</summary>
    private static string LibraryPageSource(string root) => string.Join("\n",
        File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/Views/LibraryPage.Header.cs")),
        File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/Views/LibraryPage.SearchLifecycle.cs")),
        File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/Views/LibraryPage.xaml.cs")));

    private static XDocument Load(string root, string file) =>
        XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Views", file));

    /// <summary>共享样式表：搜索框那一条和「在 MoviePilot 搜索版本」窗口共用同一份。</summary>
    private static XDocument LoadStyles(string root) =>
        XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Theme/Styles.xaml"));

    private static string ReadView(string root, string file) =>
        File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/Views", file));

    private static XElement Named(XDocument xml, string name) =>
        xml.Descendants().Single(node => node.Attribute(Xaml + "Name")?.Value == name);

    private static void CheckSearchEntry(XDocument xml)
    {
        var entry = Named(xml, "SearchEntry");
        var input = Named(xml, "SearchInput");
        Assert.Equal("SearchEntry", input.Parent?.Attribute(Xaml + "Name")?.Value);
        Assert.Equal("Collapsed", Named(xml, "SearchSitePicker").Attribute("Visibility")?.Value);
        Assert.Equal("Grid", entry.Name.LocalName);
        Assert.Equal("OnSearchSubmitted", input.Attribute("QuerySubmitted")?.Value);
        Assert.Equal("OnSearchTextChanged", input.Attribute("TextChanged")?.Value);
        Assert.Equal("{x:Bind ViewModel.SearchText, Mode=OneWay}", input.Attribute("Text")?.Value);
        Assert.Equal("Find", input.Attribute("QueryIcon")?.Value);
        var ns = xml.Root!.Name.Namespace;
        var dictionary = input.Element(ns + "AutoSuggestBox.Resources")!.Elements().Single();
        Assert.Equal("ms-appx:///Theme/TextInputs.xaml", dictionary.Attribute("Source")?.Value);
        Assert.False(dictionary.Elements().Any(), "搜索不能私设焦点线或底色");
    }

    private static void CheckSearchTextAlignment(XDocument xml, XDocument styles, string name = "SearchInput")
    {
        var input = Named(xml, name);
        Assert.Equal("Center", input.Attribute("VerticalContentAlignment")?.Value);
        Assert.Equal("{StaticResource EgSearchBoxStyle}", input.Attribute("Style")?.Value);
        var outer = styles.Descendants().Single(node => node.Attribute(Xaml + "Key")?.Value == "EgSearchBoxStyle");
        Assert.Equal("{StaticResource DefaultAutoSuggestBoxStyle}", outer.Attribute("BasedOn")?.Value);
        Assert.Equal("36", styles.Descendants().Single(node => node.Attribute(Xaml + "Key")?.Value == "EgSearchMinHeight").Value);
        Assert.Equal("{StaticResource EgSearchMinHeight}", outer.Elements().Single(node => node.Attribute("Property")?.Value == "MinHeight").Attribute("Value")?.Value);
        Assert.Equal("{StaticResource EgSearchCornerRadius}", outer.Elements().Single(node => node.Attribute("Property")?.Value == "CornerRadius").Attribute("Value")?.Value);
        Assert.Null(input.Attribute("MinHeight"));
        Assert.Null(input.Attribute("CornerRadius"));
        Assert.Equal("{StaticResource EgSearchTextBoxStyle}", input.Attribute("TextBoxStyle")?.Value);
        var style = styles.Descendants().Single(node => node.Attribute(Xaml + "Key")?.Value == "EgSearchTextBoxStyle");
        Assert.Equal("TextBox", style.Attribute("TargetType")?.Value);
        Assert.Equal("{StaticResource AutoSuggestBoxTextBoxStyle}", style.Attribute("BasedOn")?.Value);
        Assert.Equal("10,0,6,0", style.Elements().Single(node =>
            node.Attribute("Property")?.Value == "Padding").Attribute("Value")?.Value);
        Assert.False(style.Descendants().Any(node => node.Name.LocalName == "ControlTemplate"));
    }

    private static void CheckSearchSurface(XDocument xml)
    {
        var surface = Named(xml, "SearchSurface");
        Assert.Equal("0", surface.Attribute("Padding")?.Value);
        Assert.Equal("0", surface.Attribute("BorderThickness")?.Value);
        Assert.True(surface.Attribute("Background") is null && surface.Attribute("BorderBrush") is null);
        var input = Named(xml, "SearchInput");
        Assert.Equal("{StaticResource EgSearchBoxStyle}", input.Attribute("Style")?.Value);
        Assert.Null(input.Attribute("CornerRadius"));
    }

    private static void CheckSearchField(XDocument xml, string hostName, string inputName, string sourceName)
    {
        var host = Named(xml, hostName);
        var input = Named(xml, inputName);
        var selector = Named(xml, sourceName);
        Assert.Equal("Grid", host.Name.LocalName);
        Assert.Equal("AutoSuggestBox", input.Name.LocalName);
        Assert.Equal("ComboBox", selector.Name.LocalName);
        Assert.True(input.Parent == host && selector.Parent == host && input.ElementsAfterSelf().Contains(selector));
        foreach (var child in new[] { input, selector })
        {
            Assert.Null(child.Attribute("Grid.Row"));
            Assert.Null(child.Attribute("Grid.Column"));
        }
        Assert.Equal("0", selector.Attribute("SelectedIndex")?.Value);
        Assert.Equal("Collapsed", selector.Attribute("Visibility")?.Value);
        Assert.Equal("{StaticResource EgSearchSourceStyle}", selector.Attribute("Style")?.Value);
        Assert.False(selector.Descendants().Any(node => node.Name.LocalName == "ControlTemplate" ||
            (string?)node.Attribute(Xaml + "Key") == "ComboBoxDropDownBackground"));
        var items = selector.Elements().Where(node => node.Name.LocalName == "ComboBoxItem").ToArray();
        Assert.Equal(5, items.Length);
        Assert.Equal("媒体库|MoviePilot 订阅|MoviePilot 资源|MoviePilot 字幕|AniBT",
            string.Join('|', items.Select(item => item.Elements().Single().Attribute("Text")?.Value)));
        Assert.True(items.All(item => !string.IsNullOrWhiteSpace(item.Attribute("AutomationProperties.Name")?.Value)));
        Assert.True(items.All(item => item.Elements().Single().Attribute("TextWrapping")?.Value == "NoWrap"));
    }

    private static void CheckSourceStyle(XDocument styles)
    {
        XElement Style(string key) => styles.Descendants().Single(node => (string?)node.Attribute(Xaml + "Key") == key);
        var selector = Style("EgSearchSourceStyle");
        var common = Style("EgComboBoxStyle");
        string? Setter(string property) => selector.Elements().Single(node => (string?)node.Attribute("Property") == property)
            .Attribute("Value")?.Value;
        Assert.Equal("ComboBox", selector.Attribute("TargetType")?.Value);
        Assert.Equal("{StaticResource EgComboBoxStyle}", selector.Attribute("BasedOn")?.Value);
        Assert.Equal("{StaticResource DefaultComboBoxStyle}", common.Attribute("BasedOn")?.Value);
        Assert.Equal("Left", Setter("HorizontalAlignment"));
        Assert.Equal("Center", Setter("VerticalAlignment"));
        Assert.Equal("Transparent", Setter("Background"));
        Assert.Equal("{ThemeResource EgTextDimBrush}", Setter("Foreground"));
        Assert.Equal("Normal", Setter("FontWeight"));
        Assert.Equal("Left", Setter("HorizontalContentAlignment"));
        Assert.Equal("{ThemeResource EgBorderStrongBrush}", Setter("BorderBrush"));
        Assert.Equal("0,0,1,0", Setter("BorderThickness"));
        Assert.Equal("{StaticResource EgCaptionFontSize}", Setter("FontSize"));
        Assert.False(selector.Descendants().Concat(common.Descendants()).Any(node =>
            node.Name.LocalName == "ControlTemplate" || (string?)node.Attribute("Property") == "Template"));
    }

    private static void CheckSourcePalette(XDocument palette)
    {
        XElement Theme(string key) => palette.Descendants().Single(node => node.Name.LocalName == "ResourceDictionary"
            && (string?)node.Attribute(Xaml + "Key") == key);
        foreach (var theme in new[] { "Dark", "Light" })
        {
            var brush = Theme(theme).Elements().Single(node => (string?)node.Attribute(Xaml + "Key") == "ComboBoxDropDownBackground");
            Assert.Equal("AcrylicBrush", brush.Name.LocalName);
            Assert.Equal("{StaticResource EgSurfaceElevatedColor}", (string?)brush.Attribute("FallbackColor"));
        }
        Assert.False(Theme("HighContrast").Elements().Any(node => node.Name.LocalName == "AcrylicBrush"
            && (string?)node.Attribute(Xaml + "Key") == "ComboBoxDropDownBackground"));
    }

    private static void CheckPosterActions(XDocument xml, XDocument styles)
    {
        XElement Resource(string key) => styles.Descendants().Single(node => node.Attribute(Xaml + "Key")?.Value == key);
        var style = Resource("EgPanelPosterActionStyle");
        string? Setter(string property) => style.Elements().Single(node => node.Attribute("Property")?.Value == property).Attribute("Value")?.Value;
        Assert.Equal("{StaticResource EgIconButtonStyle}", style.Attribute("BasedOn")?.Value);
        Assert.Equal("30", Resource("EgPanelPosterActionSize").Value);
        Assert.Equal("{StaticResource EgPanelPosterActionSize}", Setter("Width"));
        Assert.Equal(Setter("Width"), Setter("Height"));
        Assert.Equal("0", Setter("MinWidth"));
        Assert.Equal("0", Setter("MinHeight"));
        Assert.Equal("{ThemeResource EgOnScrimBrush}", Setter("Foreground"));
        foreach (var (name, command, visibility) in new[]
        {
            ("SearchResources", "SearchResourcesCommand", "ActionsVisibility"),
            ("Subscribe", "SubscribeCommand", "SubscribeActionVisibility, Mode=OneWay"),
            ("ReviewMovieSubscription", "ReviewCommand", "ReviewVisibility, Mode=OneWay")
        })
        {
            var button = Named(xml, name);
            Assert.Equal("{StaticResource EgPanelPosterActionStyle}", button.Attribute("Style")?.Value, name);
            Assert.Equal("{x:Bind " + command + "}", button.Attribute("Command")?.Value, name);
            Assert.Equal("{x:Bind " + visibility + "}", button.Attribute("Visibility")?.Value, name);
            foreach (var key in new[] { "Width", "Height", "MinWidth", "MinHeight", "Padding", "CornerRadius", "BorderThickness", "Background", "Foreground" })
                Assert.Null(button.Attribute(key), name + "/" + key);
        }
    }

    private static void CheckSubscriptionPanel(XDocument xml)
    {
        Assert.False(xml.Descendants().Any(node => node.Attribute(Xaml + "Name")?.Value == "SourceFilter"));
        var results = Named(xml, "Results");
        Assert.Equal("False", results.Attribute("IsItemInvokedEnabled")?.Value);
        Assert.Null(results.Attribute("ItemInvoked"));
        Assert.Equal("{StaticResource EgScrollBarLane}", results.Attribute("Padding")?.Value);
        var content = Named(xml, "SearchContent");
        Assert.True(content.Attribute("RowSpacing") is null or { Value: "0" });
        var heading = content.Elements().Single(node => node.Name.LocalName == "StackPanel"
            && node.Attribute("Grid.Row")?.Value == "2");
        Assert.Equal("0,0,0,12", heading.Attribute("Margin")?.Value);
    }
}
