using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>Checks the search-branch integration against the current tree, not rendered WinUI.</summary>
internal static class SearchCompactMergeTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Register(string sourceRoot)
    {
        Test("标题搜索：点击后通过关联动画交给页内输入框，浏览时保持标题栏宽度", () =>
        {
            var shell = Load(sourceRoot, "ShellPage.xaml");
            var input = Named(shell, "TitleSearchBox");
            Assert.Equal("Find", input.Attribute("QueryIcon")?.Value);
            Assert.Equal("OnTitleSearchGotFocus", input.Attribute("GotFocus")?.Value);
            CheckSearchTextAlignment(shell, LoadStyles(sourceRoot), "TitleSearchBox");
            Assert.False(shell.Descendants().Any(node => (string?)node.Attribute(Xaml + "Name") == "TitleSearchSource"));
            Assert.Null(input.Attribute("ItemsSource"));
            Assert.Null(input.Attribute("TextChanged"));
            Assert.Null(input.Attribute("QuerySubmitted"));
            var title = ReadView(sourceRoot, "ShellPage.Search.cs");
            Assert.Contains("if (TitleSearchPage is not null) return", title);
            Assert.Contains("TitleSearchTransition.Prepare(ContentFrame, TitleSearchBox)", title);
            Assert.Contains("OpenSearch()", title);
            Assert.DoesNotContain("OnTitleSearchTextChanged", title);
            var owner = ReadView(sourceRoot, "ShellPage.xaml.cs");
            Assert.Contains("TitleSearchBox.AddHandler(PointerPressedEvent", owner);
            Assert.DoesNotContain("TitleSearchHistory", owner + title);
            Assert.DoesNotContain("TitleSearchSource", owner);
            Assert.Contains("Chrome.Visibility == Visibility.Visible && TitleSearchPage is null", owner);
            Assert.Contains("searchBoxArea && ActualWidth >= 700", owner);
            Assert.Contains("TitleSearchBox.Width = Math.Clamp(ActualWidth * 0.30, 220, 420)", owner);
            var motion = ReadView(sourceRoot, "TitleSearchTransition.cs");
            Assert.Contains("ConnectedAnimationService.GetForCurrentView()", motion);
            Assert.Contains("DirectConnectedAnimationConfiguration", motion);
            var page = LibraryPageSource(sourceRoot);
            Assert.Contains("TitleSearchTransition.Attach(Frame, SearchInput", page);
            Assert.DoesNotContain("SetTitleInput(", page);
            Assert.DoesNotContain("_titleInput", page);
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
            Assert.Contains("HomeMotion.ConnectedAnimationsEnabled", run);
            Assert.Contains("HomeMotion.PreferenceLevel == level", run);
            Assert.Contains("outcome == \"idle\" && animation is null", run);
            Assert.Contains("(720, 220), (1440, 420), (1280, 384)", check);
            Assert.Contains("Math.Abs(box.Width - expectedWidth) < 1", run);
            Assert.Contains("frame.BackStackDepth == depth", run);
            Assert.Contains("editor.Text = \"星旅\"", run);
            Assert.Contains("input.QuerySubmitted += Submitted", run);
            Assert.Contains("Press(query)", run);
            Assert.Contains("submissions is [\"星旅\"]", run);
            Assert.Contains("search.ViewModel.QueryToken != typingQuery", run);
            Assert.Contains("input.QuerySubmitted -= Submitted", run);
            Assert.Contains("RecentSearch.Read(fixture.Settings.Ui, connection).FirstOrDefault()?.Term == \"星旅\"", check);
            Assert.Contains("search.ViewModel.Cards.Count == 2", run);
            Assert.Contains("title-search-results-screen.png", run);
            Assert.Contains("title-search-narrow-screen.png", run);
            Assert.Contains("input.Text == \"星旅\"", run);
            Assert.Contains("title-search-home-screen.png", run);
            Assert.Contains("title-search-restored-screen.png", run);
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

        Test("搜索来源：开启 MoviePilot 才显示整行，断线保留选择，关闭后恢复媒体库", () =>
        {
            var page = LibraryPageSource(sourceRoot);
            Assert.Contains("SourceTabs.Visibility = ViewModel.MoviePilotTabsVisibility", page);
            Assert.Contains("SourceTabs.Margin = SourceTabs.Visibility == Visibility.Visible", page);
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
            Assert.DoesNotContain("SearchInput.Loaded +=", page);
            var presentation = page[page.IndexOf("private void PresentSearch()", StringComparison.Ordinal)..];
            Assert.Contains("SearchSiteSlot.ConfigureSubmit(SearchInput)", presentation);
            Assert.Contains("SearchInput.LayoutUpdated += OnSearchInputLayoutUpdated", presentation);
            Assert.Contains("if (!SearchInput.IsLoaded || SearchInput.ActualWidth <= 0)", presentation);
            var subscribe = presentation.IndexOf("SearchInput.LayoutUpdated +=", StringComparison.Ordinal);
            var attach = presentation.IndexOf("TitleSearchTransition.Attach(", StringComparison.Ordinal);
            var updated = presentation.IndexOf("private void OnSearchInputLayoutUpdated(", StringComparison.Ordinal);
            var unload = presentation.IndexOf("private void OnUnloaded(", StringComparison.Ordinal);
            Assert.Contains("return;", presentation[subscribe..attach]);
            Assert.Contains("PresentSearch();", presentation[updated..unload]);
            Assert.Contains("SearchInput.LayoutUpdated -= OnSearchInputLayoutUpdated", presentation[unload..]);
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

        Test("搜索来源：页内输入框和来源栏分两行，各自居中", () =>
            CheckSearchRows(Load(sourceRoot, "LibraryPage.xaml")));

        Test("搜索来源：拒绝来源栏与输入框重叠、顶到左沿或让旧的选站按钮占位", () =>
        {
            var xml = Load(sourceRoot, "LibraryPage.xaml");
            var tabs = Named(xml, "SourceTabs");
            tabs.SetAttributeValue("Grid.Row", "0");
            Assert.Throws<AssertionException>(() => CheckSearchRows(xml));
            tabs.SetAttributeValue("Grid.Row", "1");
            tabs.SetAttributeValue("HorizontalAlignment", "Left");
            Assert.Throws<AssertionException>(() => CheckSearchRows(xml));
            tabs.SetAttributeValue("HorizontalAlignment", "Center");
            Named(xml, "SearchForm").SetAttributeValue("RowSpacing", "8");
            Assert.Throws<AssertionException>(() => CheckSearchRows(xml));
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
            // 使用搜索区的实际顶边距，检查标题栏按钮与内容之间的留白。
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
            Assert.Contains("LibraryTitle.Visibility = search || folderDrillDown || detailLibrary || globalFavorites ? Visibility.Collapsed : Visibility.Visible", source);
            Assert.Contains("Grid.SetRow(SearchSurface, search ? 0 : 1)", source);
            Assert.DoesNotContain("HeaderTitle(", source);
        });

        Test("搜索胶囊：外卡不绘制也不占内边距", () =>
            CheckSearchCapsules(Load(sourceRoot, "LibraryPage.xaml"), LoadSegmentedTabs(sourceRoot)));

        Test("搜索胶囊：更紧凑的卡片保留标准字号与原搜索框尺寸", () =>
            CheckSourceTabSize(LoadSegmentedTabs(sourceRoot), LoadStyles(sourceRoot)));

        Test("搜索胶囊：尺寸契约拒绝恢复旧高度", () =>
        {
            var styles = LoadStyles(sourceRoot);
            styles.Descendants().Single(node => node.Attribute(Xaml + "Key")?.Value == "EgPageTabHeight").Value = "28";
            Assert.Throws<AssertionException>(() => CheckSourceTabSize(LoadSegmentedTabs(sourceRoot), styles));
        });

        Test("搜索胶囊：保留原生模板与五个稳定来源入口", () =>
        {
            var xml = Load(sourceRoot, "LibraryPage.xaml");
            var tabs = Named(xml, "SourceTabs");
            CheckSourceItems(tabs);
            Assert.Equal("{StaticResource EgSegmentedTabsStyle}", tabs.Attribute("Style")?.Value);
            Assert.Equal("{StaticResource EgSegmentedTabItemStyle}", tabs.Attribute("ItemContainerStyle")?.Value);
            var styles = LoadSegmentedTabs(sourceRoot);
            Assert.True(styles.Descendants().Any(node => node.Attribute("BasedOn")?.Value == "{StaticResource ButtonSegmentedStyle}"));
            Assert.True(styles.Descendants().Any(node => node.Attribute("BasedOn")?.Value == "{StaticResource ButtonSegmentedItemStyle}"));
            Assert.False(tabs.Descendants().Concat(styles.Descendants()).Any(node => node.Name.LocalName == "ControlTemplate"),
                "来源胶囊不应替换框架的单选、键盘和辅助功能模板");
            // Toolkit 的默认主题字典若与覆盖项同级，运行时会取回实心强调色。
            var dictionaries = Named(xml, "SearchForm").Elements().Single(node => node.Name.LocalName == "Grid.Resources");
            Assert.Equal("ms-appx:///Theme/SegmentedTabs.xaml", dictionaries.Elements().Single().Attribute("Source")?.Value);
            Assert.Equal(2, styles.Descendants().Count(node =>
                node.Attribute("Source")?.Value.Contains("CommunityToolkit.WinUI.Controls.Segmented/", StringComparison.Ordinal) == true));
            var resources = tabs.Elements().Single(node => node.Name.LocalName == "Segmented.Resources");
            Assert.Equal("ms-appx:///Theme/SegmentedTabColors.xaml", resources.Elements().Single().Attribute("Source")?.Value);
            var colors = XDocument.Load(Path.Combine(sourceRoot, "src/Momoka.Shell/Theme/SegmentedTabColors.xaml"));
            Assert.False(colors.Descendants().Any(node => node.Name.LocalName == "ResourceDictionary.MergedDictionaries"));
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var dict = colors.Descendants().Single(node => (string?)node.Attribute(Xaml + "Key") == theme);
                string? Role(string key) => dict.Elements().Single(node => node.Attribute(Xaml + "Key")?.Value == key).Attribute("ResourceKey")?.Value;
                Assert.Equal("EgTextDimBrush", Role("ButtonItemForeground"));
                foreach (var state in new[] { "Selected", "SelectedPointerOver", "SelectedPressed" })
                {
                    Assert.Equal("EgPageTabSelectedBackground", Role("ButtonItemBackground" + state));
                    Assert.Equal("EgPageTabSelectedForeground", Role("ButtonItemForeground" + state));
                }
            }
            Assert.NotNull(colors.Descendants(xml.Root!.Name.Namespace + "ResourceDictionary")
                .SingleOrDefault(node => (string?)node.Attribute(Xaml + "Key") == "HighContrast"));
        });

        Test("搜索说明：当前窗口宽度、来源和站点确认流程与布局一致", () =>
        {
            var readme = File.ReadAllText(Path.Combine(sourceRoot, "tests/Momoka.ResourceBrowserTests/README.md"));
            foreach (var phrase in new[] { "窗口宽度达到 700 DIP", "窗口宽度的 30%", "220 至 420 DIP", "点击后进入搜索页",
                "页内搜索框最大宽度为 900 DIP", "五个来源单独一行", "关闭 MoviePilot 后隐藏整行", "提交时确认站点", "写入就绪回执前恢复原设置" })
                Assert.Contains(phrase, readme);
        });

        Test("搜索来源：拒绝漏项、来源顺序变化或缺少辅助名称", () =>
        {
            var tabs = Named(Load(sourceRoot, "LibraryPage.xaml"), "SourceTabs");
            var items = tabs.Elements().Where(node => node.Name.LocalName == "SegmentedItem").ToArray();
            var name = items[2].Attribute("AutomationProperties.Name")!;
            name.Remove();
            Assert.Throws<AssertionException>(() => CheckSourceItems(tabs));
            items[2].Add(name);
            items[2].Remove();
            Assert.Throws<AssertionException>(() => CheckSourceItems(tabs));
            items[1].AddBeforeSelf(items[2]);
            Assert.Throws<AssertionException>(() => CheckSourceItems(tabs));
        });

        Test("搜索胶囊：窄窗宽度扣除内边距和间隔且不会回退查询来源", () =>
        {
            var source = LibraryPageSource(sourceRoot);
            Assert.Contains("var formWidth = Math.Min(900, width)", source);
            Assert.Contains("SearchEntry.Width = formWidth", source);
            Assert.Contains("SourceTabs.Width = Math.Min(600, formWidth)", source);
            Assert.Contains("(SourceTabs.Width - 14) / Math.Max(1, visibleTabs.Length)", source);
            // 中英文、临界宽度、内边距和来源保持由 LibraryHeaderTests 执行真实页头逻辑。
            Assert.Contains("label.Text = SearchHeaderText.Label(index, formWidth)", source);
            Assert.Contains("SearchInput.PlaceholderText = SearchHeaderText.Placeholder(SearchSource", source);
        });

        Test("搜索胶囊：真实父级和数据项辅助功能接到原生单选", () =>
        {
            var xml = Load(sourceRoot, "LibraryPage.xaml");
            Assert.Equal(XName.Get("Segmented", "using:CommunityToolkit.WinUI.Controls"), Named(xml, "SourceTabs").Name);
            Assert.False(File.Exists(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/SearchSourceTabs.cs")));
            var probe = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SearchLayout.cs"));
            Assert.Contains("parent is CommunityToolkit.WinUI.Automation.Peers.SegmentedAutomationPeer", probe);
            Assert.Contains("parent.GetPattern(PatternInterface.Selection) is ISelectionProvider { CanSelectMultiple: false }", probe);
            Assert.Contains("peer is ListViewItemDataAutomationPeer", probe);
            Assert.Contains("selection.IsSelected", probe);
            Assert.Contains("StackPanel { Orientation: Orientation.Horizontal }", probe);
            var page = LibraryPageSource(sourceRoot);
            Assert.Contains("tabs.PreviewKeyDown += OnSourceTabsKeyDown", page);
            Assert.Contains("tabs.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnSourceTabsPointerReleased)", page);
            var keyDown = page.IndexOf("private void OnSourceTabsKeyDown(", StringComparison.Ordinal);
            var submit = page.IndexOf("SubmitSearchAsync(SearchInput.Text", StringComparison.Ordinal);
            var consumed = page.IndexOf("MarkEnterConsumed()", StringComparison.Ordinal);
            Assert.True(keyDown >= 0 && submit > keyDown && consumed > submit);
        });

        Test("搜索来源：探针检查来源栏位置、原生单选和关闭后立即提交", () =>
        {
            var title = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.Sidebar.cs"));
            var page = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SearchLayout.cs"));
            Assert.Contains("RequireSearchSourceLayout(page, 0, enabled: false)", page);
            Assert.Contains("sources.Visibility == Visibility.Collapsed && editor.Left <= 16", page);
            Assert.Contains("Math.Abs(surface.ActualHeight - input.ActualHeight) <= 1", page);
            Assert.Contains("Math.Abs(box.Width - Math.Min(600, input.ActualWidth)) <= 1", page);
            Assert.Contains("Math.Abs(box.Left + box.Width / 2 - input.ActualWidth / 2) <= 1", page);
            Assert.Contains("Math.Abs(box.Top - input.ActualHeight - 8) <= 1", page);
            Assert.Contains("RequireSegmentedTabs(sources, selected)", page);
            Assert.Contains("FrameworkElementAutomationPeer.CreatePeerForElement(sources)", page);
            Assert.Contains("PatternInterface.SelectionItem", page);
            Assert.Contains("search-sources-screen.png", page);
            Assert.Contains("title-search-sources-screen.png", title);
            Assert.Contains("title-search-source-unavailable-screen.png", title);
            Assert.Contains("fixture.Settings.MoviePilot.Enabled = false", title);
            Assert.Contains("title-search-disabled-submit-screen.png", title);
        });

        Test("搜索胶囊：契约拒绝重新套外卡", () =>
        {
            var xml = Load(sourceRoot, "LibraryPage.xaml");
            Named(xml, "SearchSurface").SetAttributeValue("Background", "{ThemeResource EgSurfaceBrush}");
            Assert.Throws<AssertionException>(() => CheckSearchCapsules(xml, LoadSegmentedTabs(sourceRoot)));
        });

        Test("搜索胶囊：契约拒绝方形来源栏", () =>
        {
            var styles = LoadSegmentedTabs(sourceRoot);
            styles.Descendants().Single(node => node.Name.LocalName == "Setter"
                && node.Attribute("Property")?.Value == "CornerRadius" && node.Attribute("Value")?.Value == "{StaticResource EgSegmentedTrackCornerRadius}")
                .SetAttributeValue("Value", "0");
            Assert.Throws<AssertionException>(() => CheckSearchCapsules(Load(sourceRoot, "LibraryPage.xaml"), styles));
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

    private static XDocument LoadSegmentedTabs(string root) =>
        XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Theme/SegmentedTabs.xaml"));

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

    private static void CheckSearchCapsules(XDocument xml, XDocument tabs)
    {
        var surface = Named(xml, "SearchSurface");
        Assert.Equal("0", surface.Attribute("Padding")?.Value);
        Assert.Equal("0", surface.Attribute("BorderThickness")?.Value);
        Assert.True(surface.Attribute("Background") is null && surface.Attribute("BorderBrush") is null);
        var input = Named(xml, "SearchInput");
        Assert.Equal("{StaticResource EgSearchBoxStyle}", input.Attribute("Style")?.Value);
        Assert.Null(input.Attribute("CornerRadius"));
        Assert.True(tabs.Descendants().Any(node => node.Name.LocalName == "Setter"
            && node.Attribute("Property")?.Value == "CornerRadius" && node.Attribute("Value")?.Value == "{StaticResource EgSegmentedTrackCornerRadius}"));
        Assert.True(tabs.Descendants().Any(node => node.Name.LocalName == "Setter"
            && node.Attribute("Property")?.Value == "CornerRadius" && node.Attribute("Value")?.Value == "{StaticResource EgSegmentedItemCornerRadius}"));
    }

    private static void CheckSearchRows(XDocument xml)
    {
        var form = Named(xml, "SearchForm");
        var input = Named(xml, "SearchEntry");
        var tabs = Named(xml, "SourceTabs");
        Assert.Equal(form, input.Parent);
        Assert.Equal(form, tabs.Parent);
        Assert.Equal("Auto,Auto", (string?)form.Attribute("RowDefinitions"));
        Assert.Equal("0", (string?)form.Attribute("RowSpacing") ?? "0");
        Assert.Equal("0", (string?)input.Attribute("Grid.Row") ?? "0");
        Assert.Equal("1", (string?)tabs.Attribute("Grid.Row"));
        Assert.Equal("Center", (string?)tabs.Attribute("HorizontalAlignment"));
        Assert.Equal("Collapsed", (string?)tabs.Attribute("Visibility"));
        Assert.False(form.Descendants().Any(node => node.Name.LocalName == "ComboBox"));
        Assert.Equal("*", (string?)form.Attribute("ColumnDefinitions") ?? "*");
        Assert.False(form.Elements().Any(node => node.Name.LocalName == "Grid.ColumnDefinitions"));
    }

    private static void CheckSourceItems(XElement tabs)
    {
        var items = tabs.Elements().Where(node => node.Name.LocalName == "SegmentedItem").ToArray();
        Assert.Equal(5, items.Length);
        Assert.Equal("媒体库|MoviePilot 订阅|MoviePilot 资源|MoviePilot 字幕|AniBT",
            string.Join('|', items.Select(item => item.Elements().Single().Attribute("Text")?.Value)));
        Assert.True(items.All(item => !string.IsNullOrWhiteSpace(item.Attribute("AutomationProperties.Name")?.Value)));
        Assert.True(items.All(item => item.Elements().Single().Attribute("TextWrapping")?.Value == "NoWrap"));
    }

    private static void CheckSourceTabSize(XDocument tabs, XDocument styles)
    {
        var style = tabs.Descendants().Single(node => node.Attribute(Xaml + "Key")?.Value == "EgSegmentedTabItemStyle");
        string? Setter(string property) => style.Descendants().Single(node => node.Name.LocalName == "Setter"
            && node.Attribute("Property")?.Value == property).Attribute("Value")?.Value;
        Assert.Equal("{StaticResource EgPageTabHeight}", Setter("MinHeight"));
        Assert.Equal("{StaticResource EgPageTabHeight}", Setter("Height"));
        Assert.Equal("{StaticResource EgPageTabPadding}", Setter("Padding"));
        Assert.Equal("{StaticResource EgCaptionFontSize}", Setter("FontSize"));
        Assert.Equal("SemiBold", Setter("FontWeight"));
        Assert.Equal("24", styles.Descendants().Single(node => node.Attribute(Xaml + "Key")?.Value == "EgPageTabHeight").Value);
        Assert.Equal("8,2", styles.Descendants().Single(node => node.Attribute(Xaml + "Key")?.Value == "EgPageTabPadding").Value);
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
