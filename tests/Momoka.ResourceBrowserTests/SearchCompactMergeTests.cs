using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>Checks the search-branch integration against the current tree, not rendered WinUI.</summary>
internal static class SearchCompactMergeTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Register(string sourceRoot)
    {
        Test("标题框只负责把输入送进内容区，关联动画接在页内输入框上", () =>
        {
            var title = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/ShellPage.Search.cs"));
            Assert.Contains("if (TitleSearchPage is not null) return", title);
            Assert.Contains("TitleSearchTransition.Prepare(ContentFrame, TitleSearchBox)", title);
            Assert.Contains("OpenSearch()", title);
            Assert.DoesNotContain("OnTitleSearchTextChanged", title);
            var motion = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/TitleSearchTransition.cs"));
            Assert.Contains("ConnectedAnimationService.GetForCurrentView()", motion);
            Assert.Contains("DirectConnectedAnimationConfiguration", motion);
            var page = LibraryPageSource(sourceRoot);
            Assert.Contains("TitleSearchTransition.Attach(Frame, SearchInput", page);
            Assert.Contains("SearchEntry.Width = formWidth", page);
            Assert.DoesNotContain("_titleSearchInput", page);
            Assert.DoesNotContain("SetTitleSearchInput", page);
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
        Test("搜索合并：同行站点入口保留中性焦点与原生查询事件", () =>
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

        Test("搜索来源：固定五入口，不因完成、焦点或连接改变导航", () =>
        {
            var source = LibraryPageSource(sourceRoot);
            Assert.Contains("SourceTabs.Visibility = ViewModel.MoviePilotTabsVisibility", source);
            Assert.DoesNotContain("_searchOptionsCollapsed", source);
            Assert.DoesNotContain("_searchPresentationVersion", source);
            Assert.Contains("SearchForm.RowSpacing = 0", source);
            Assert.Contains("SourceTabs.Margin = SourceTabs.Visibility == Visibility.Visible", source);
            Assert.Equal("False", (string?)Named(Load(sourceRoot, "LibraryPage.xaml"), "SourceTabs").Attribute(Xaml + "Load"));
            Assert.Contains("var sourceTabs = request.IsSearch ? EnsureSourceTabs() : SourceTabs;", source);
            Assert.Contains("get => SourceTabs is null ? 0 : Math.Clamp(SourceTabs.SelectedIndex, 0, 4)", source);
            Assert.Contains("AniBtSourceTab.Visibility = Visibility.Visible", source);
            Assert.Contains("if (!SearchSourceAvailable)", source);
            Assert.Contains("SearchUnavailableSurface.Visibility = available ? Visibility.Collapsed : Visibility.Visible", source);
            Assert.DoesNotContain("SearchSource => SourceTabs.Visibility", source);
            var performanceProbe = File.ReadAllText(Path.Combine(sourceRoot,
                "src/Momoka.Shell/ShellNavigationProbe.Performance.cs"));
            Assert.Contains("Get<object?>(normal, \"SourceTabs\") is null", performanceProbe);
            Assert.Contains("!ReferenceEquals(cachedSearch, cachedLibrary)", performanceProbe);
            Assert.Contains("!cachedLibrary.MoviePilotPanelCreated", performanceProbe);
            // 模板里插那一列的做法只有一份（SearchSiteSlot），搜索页与应用内搜索弹窗都用它。
            Assert.Contains("SearchSiteSlot.Place(SearchInput, SearchSitePicker)", source);
            var slot = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/SearchSiteSlot.cs"));
            Assert.Contains("host.ColumnDefinitions.Insert(column, slot)", slot);
            Assert.Contains("Grid.SetColumn(picker, column)", slot);
            Assert.Contains("Slots.TryGetValue(host, out var slot)", slot);
            Assert.Contains("Grid.SetColumnSpan(picker, 1)", slot);
            Assert.Contains("query.Width = 64", slot);
            Assert.Contains("query.MinWidth = 64", slot);
            Assert.Contains("query.IsTabStop = true", slot);
            Assert.Contains("AutomationProperties.SetAccessibilityView(query, AccessibilityView.Content)", slot);
            Assert.Contains("UiText.Translate(\"搜索\")", slot);
            Assert.Contains("AutomationProperties.SetName(query, label)", slot);
            Assert.Contains("ToolTipService.SetToolTip(query, label)", slot);
            var vm = TestHarness.ViewModelSource(sourceRoot, "LibraryViewModel.cs");
            Assert.Contains("public Visibility MoviePilotTabsVisibility =>\n        Show(_request?.IsSearch == true)", vm);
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

        Test("搜索来源：页内输入收起后来源栏仍居中在搜索区", () =>
            CheckSearchFormColumns(Load(sourceRoot, "LibraryPage.xaml")));

        Test("搜索来源：契约拒绝恢复双 Auto 列把来源栏钉在左沿", () =>
        {
            var xml = Load(sourceRoot, "LibraryPage.xaml");
            var columns = Named(xml, "SearchForm").Elements()
                .Single(node => node.Name.LocalName == "Grid.ColumnDefinitions");
            columns.ReplaceNodes(
                new XElement(columns.Name.Namespace + "ColumnDefinition", new XAttribute("Width", "Auto")),
                new XElement(columns.Name.Namespace + "ColumnDefinition", new XAttribute("Width", "Auto")));
            Assert.Throws<AssertionException>(() => CheckSearchFormColumns(xml));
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

        Test("搜索合并：版本窗口的搜索区与搜索页同一套圆角与框内站点", () =>
        {
            var xml = Load(sourceRoot, "MoviePilotVersionsView.xaml");
            var input = Named(xml, "SearchInput");
            CheckSearchTextAlignment(xml, LoadStyles(sourceRoot));
            Assert.Equal("Find", input.Attribute("QueryIcon")?.Value);
            Assert.True(input.Attribute("Header") is null, "窗口里仍挂着搜索框上方的标题");
            Assert.Equal("SearchEntry", Named(xml, "SearchSitePicker").Parent?.Attribute(Xaml + "Name")?.Value);
            Assert.False(xml.Descendants().Any(node => node.Name.LocalName == "TextBlock"
                && (string?)node.Attribute("Text") == "搜索 MoviePilot 资源"), "窗口里仍有「搜索 MoviePilot 资源」这行字");
            var source = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/MoviePilotVersionsView.xaml.cs"));
            Assert.Contains("SearchSiteSlot.Place(SearchInput, SearchSitePicker)", source);
        });

        Test("搜索胶囊：隐藏搜索标题但保留普通媒体库标题绑定", () =>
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
            var items = tabs.Elements().Where(node => node.Name.LocalName == "SegmentedItem").ToArray();
            Assert.Equal(5, items.Length);
            Assert.Equal("媒体库|MoviePilot 订阅|MoviePilot 资源|MoviePilot 字幕|AniBT",
                string.Join('|', items.Select(item => item.Elements().Single().Attribute("Text")?.Value)));
            Assert.True(items.All(item => item.Attribute("AutomationProperties.Name") is not null));
            Assert.True(items.All(item => item.Elements().Single().Attribute("TextWrapping")?.Value == "NoWrap"));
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
            var resources = tabs.Elements().Single(node => node.Name.LocalName == "SearchSourceTabs.Resources");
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

        Test("搜索胶囊：窄窗宽度扣除内边距和间隔且不会回退查询来源", () =>
        {
            var source = LibraryPageSource(sourceRoot);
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
            Assert.Equal("SearchSourceTabs", Named(xml, "SourceTabs").Name.LocalName);
            var source = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/SearchSourceTabs.cs"));
            Assert.Contains("OnCreateAutomationPeer() => new SourceTabsAutomationPeer(this)", source);
            Assert.Contains("ListViewBaseAutomationPeer(owner)", source);
            Assert.Contains("OnCreateItemAutomationPeer(object item)", source);
            Assert.Contains("new ListViewItemDataAutomationPeer(item, this)", source);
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
            Assert.Contains("站点与搜索按钮一起换行", styles);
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

    private static XElement Named(XDocument xml, string name) =>
        xml.Descendants().Single(node => node.Attribute(Xaml + "Name")?.Value == name);

    private static void CheckSearchEntry(XDocument xml)
    {
        var entry = Named(xml, "SearchEntry");
        var input = Named(xml, "SearchInput");
        Assert.Equal("SearchEntry", input.Parent?.Attribute(Xaml + "Name")?.Value);
        Assert.Equal("SearchEntry", Named(xml, "SearchSitePicker").Parent?.Attribute(Xaml + "Name")?.Value);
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

    private static void CheckSearchTextAlignment(XDocument xml, XDocument styles)
    {
        var input = Named(xml, "SearchInput");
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

    /// <summary>
    /// 页内输入框收起以后（标题栏接管输入），来源栏的格子仍是搜索区整宽，栏才居得中。
    /// 两列 Auto 会让跨列的孩子只剩自身宽度、被钉在搜索区左沿 —— 2026-11-14 截图的歪。
    /// </summary>
    private static void CheckSearchFormColumns(XDocument xml)
    {
        var form = Named(xml, "SearchForm");
        var columns = form.Elements().Single(node => node.Name.LocalName == "Grid.ColumnDefinitions")
            .Elements().Where(node => node.Name.LocalName == "ColumnDefinition").ToArray();
        Assert.Equal(1, columns.Length);
        Assert.Equal("*", columns[0].Attribute("Width")?.Value);
        Assert.Null(Named(xml, "SearchEntry").Attribute("Grid.ColumnSpan"));
        Assert.Null(Named(xml, "SourceTabs").Attribute("Grid.ColumnSpan"));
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
