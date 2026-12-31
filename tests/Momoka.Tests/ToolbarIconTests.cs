using System.Xml.Linq;

namespace Momoka.Tests;

/// <summary>标题栏导航的层级与可访问性契约；真实导航和收藏显隐由 Shell 探针验证。</summary>
internal static class ToolbarIconTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Register()
    {
        TestHarness.Test("账号按钮：嵌套文字提供明确可访问名称并随身份刷新", () =>
        {
            var account = Named(Shell(), "AccountButton");
            Assert.Equal("ShellPage_AccountButton", account.Attribute(Xaml + "Uid")?.Value);
            var resources = ShellResources();
            var name = resources.Root!.Elements("data").Single(entry =>
                entry.Attribute("name")?.Value == "ShellPage_AccountButton.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name");
            Assert.Equal("账号与服务器", name.Element("value")?.Value);
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent!;
            var source = File.ReadAllText(Path.Combine(root.FullName, "src", "Momoka.Shell", "Views", "ShellPage.xaml.cs"));
            var method = source[source.IndexOf("public void ShowAccount(", StringComparison.Ordinal)..];
            method = method[..method.IndexOf("\n    }", StringComparison.Ordinal)];
            Assert.Contains("AutomationProperties.SetName(AccountButton,", method);
            Assert.Contains("UiText.Format(\"账号与服务器：{0} · {1}\", AccountUser.Text, AccountServer.Text)", method);
            Assert.Contains("UiText.Translate(\"未登录\") : user", method);
            Assert.Contains("UiText.Translate(\"未连接服务器\") : server", method);
        });

        TestHarness.Test("标题栏那一排：返回、沉浸前进、商店折叠、主页、收藏、设置、搜索", () =>
        {
            var panel = Named(Shell(), "TitleActions");
            var order = panel.Elements().Select(element => element.Attribute(Xaml + "Name")?.Value).ToArray();
            // 2026-11-12 晚用户令「主页不显示返回按钮，进入媒体页面或者媒体库页面的时候显示，放左上角，折叠侧边栏
            // 按钮移到它右边」「标题栏左上角写 Momoka」，并选定「前进键退役」；2026-11-13 又令「移除左上角的
            // momoka」，那一格整块删掉。这一排按模式插入前进/折叠，沉浸前进于2026-11-14补回，
            // Alt+→ 与鼠标侧键仍在（GoForward）。
            Assert.True(order.SequenceEqual(new[]
            {
                "SignInReturnButton", "BackButton", "ForwardButton", "NavToggleButton", "HomeButton", "FavoritesButton", "TitleUtilities"
            }), "标题栏这一排的顺序不对：" + string.Join('、', order));

            var utilities = Named(Shell(), "TitleUtilities");
            Assert.Equal("StackPanel", utilities.Name.LocalName);
            var buttons = utilities.Elements().Select(element => element.Attribute(Xaml + "Name")?.Value).ToArray();
            Assert.True(buttons.SequenceEqual(new[] { "SettingsButton", "SearchButton" }), "工具按钮顺序不对");
        });
        TestHarness.Test("标题栏折叠键：面板图形，主页上它就是这一排的第一格", () =>
        {
            var toggle = Named(Shell(), "NavToggleButton");
            Assert.Equal("Button", toggle.Name.LocalName);
            Assert.Equal("OnNavToggleClicked", toggle.Attribute("Click")?.Value);
            Assert.Equal("Collapsed", toggle.Attribute("Visibility")?.Value);
            // 2026-11-14 新图：外框与内孔相同，展开是贯穿分隔线，收起是左侧短竖线，两档都不填实左栏。
            var expanded = Named(Shell(), "NavPaneExpandedIcon");
            var collapsed = Named(Shell(), "NavPaneCollapsedIcon");
            Assert.Equal(2, toggle.Descendants().Count(element => element.Name.LocalName == "PathIcon"));
            var openData = expanded.Attribute("Data")!.Value;
            var closedData = collapsed.Attribute("Data")!.Value;
            Assert.Equal(openData[..openData.LastIndexOf(" Z M ", StringComparison.Ordinal)],
                closedData[..closedData.LastIndexOf(" Z M ", StringComparison.Ordinal)]);
            Assert.Contains("H 8.45 V 16.7 H 6.75", openData);
            Assert.Contains("V 13.8 A 0.85,0.85", closedData);
            Assert.Equal("Collapsed", expanded.Attribute("Visibility")?.Value);
            Assert.True(collapsed.Attribute("Visibility") is null);
            // 2026-11-13 起字形居中、不再靠左：托盘 40 宽、字形 28，缩进 8，字形中线落在 28 ——
            // 和栏里那些图标同一条竖线（用户令「返回键出现时要和下面那一列对齐」）。靠左摆会落到 22。
            Assert.True(toggle.Attribute("HorizontalContentAlignment") is null, "折叠键又靠左摆了");
            var toggleBox = toggle.Descendants().Single(element => element.Name.LocalName == "Viewbox");
            Assert.Equal("20", toggleBox.Attribute("Width")?.Value);
            Assert.Equal("20", toggleBox.Attribute("Height")?.Value);
            // 内容也用 20 字框，不能再让隐式 24 PathIcon 在 Viewbox 里缩小一档。
            var panel = toggleBox.Elements().Single();
            Assert.Equal("20", panel.Attribute("Width")?.Value);
            Assert.Equal("20", panel.Attribute("Height")?.Value);
            foreach (var icon in new[] { expanded, collapsed })
            {
                Assert.Equal("20", icon.Attribute("Width")?.Value);
                Assert.Equal("20", icon.Attribute("Height")?.Value);
                Assert.Contains("L 19.4,14.8", icon.Attribute("Data")!.Value);
                Assert.Contains("L 0.6,5.2", icon.Attribute("Data")!.Value);
            }
            var backBox = Named(Shell(), "BackButton").Descendants().Single(element => element.Name.LocalName == "Viewbox");
            Assert.Equal("20", backBox.Attribute("Width")?.Value);
            Assert.Equal("20", backBox.Attribute("Height")?.Value);
        });
        TestHarness.Test("标题栏应用名在导航按钮右边，保留拖动区域", () =>
        {
            var label = Named(Shell(), "AppTitleLabel");
            Assert.Equal("Momoka", label.Attribute("Text")?.Value);
            Assert.Equal("False", label.Attribute("IsHitTestVisible")?.Value);
            Assert.Equal("Center", label.Attribute("VerticalAlignment")?.Value);
            Assert.Equal("Collapsed", label.Attribute("Visibility")?.Value);
            var sidebar = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ShellPage.Sidebar.cs"));
            Assert.Contains("TitleBarBackground.Visibility = shown ? Visibility.Visible : Visibility.Collapsed", sidebar);
            Assert.Contains("AppTitleLabel.Visibility = shown ? Visibility.Visible : Visibility.Collapsed", sidebar);
            Assert.True(!Named(Shell(), "TitleActions").Descendants().Any(element =>
                element.Attribute(Xaml + "Name")?.Value == "AppTitleLabel"), "标题文字进了按钮命中区");
        });
        TestHarness.Test("标题栏按当前日历与全局收藏入口显示本地化名称，保留字体和拖动区", () =>
        {
            var label = Named(Shell(), "AppTitleLabel");
            Assert.Equal("{StaticResource EgBodyStyle}", label.Attribute("Style")?.Value);
            Assert.Equal("SemiBold", label.Attribute("FontWeight")?.Value);
            var chrome = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ShellPage.xaml.cs"));
            var sync = chrome[chrome.IndexOf("    private void SyncAppTitle()", StringComparison.Ordinal)..];
            sync = sync[..sync.IndexOf("\n    }", StringComparison.Ordinal)];
            Assert.Contains("MoviePilotCalendarPage => SidebarMoviePilotCalendar.Content", sync);
            Assert.Contains("LibraryPage { NavigationRequest: LibraryRequest { IsFavorites: true } } => SidebarFavorites.Content", sync);
            Assert.DoesNotContain("_trail", sync);
            foreach (var (language, calendar, favorites) in new[] { ("zh-Hans", "日历", "收藏"), ("en-US", "Calendar", "Favorites") })
            {
                var resources = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Strings", language, "Resources.resw"));
                string? Label(string name) => resources.Descendants("data").Single(element =>
                    element.Attribute("name")?.Value == $"ShellPage_{name}.Content").Element("value")?.Value;
                Assert.Equal(calendar, Label("SidebarMoviePilotCalendar"));
                Assert.Equal(favorites, Label("SidebarFavorites"));
            }
        });
        TestHarness.Test("标题栏跟随影视库、音乐库及订阅库导航，离开后恢复应用名", () =>
        {
            var chrome = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ShellPage.xaml.cs"));
            Assert.Contains("private const string DefaultAppTitle = \"Momoka\";", chrome);
            var sync = chrome[chrome.IndexOf("    private void SyncAppTitle()", StringComparison.Ordinal)..];
            sync = sync[..sync.IndexOf("\n    }", StringComparison.Ordinal)];
            Assert.Contains("ContentFrame.Content switch", sync);
            Assert.Contains("LibraryPage { ViewModel.IsLibraryDetailPage: true } page => page.ViewModel.Heading", sync);
            Assert.Contains("MusicLibraryPage music => music.ViewModel.Title", sync);
            Assert.Contains("MoviePilotSubscriptionsPage { NavigationRequest: MoviePilotSubscriptionsRequest request } => request.Title", sync);
            Assert.Contains("heading ?? DefaultAppTitle", sync);
            Assert.Contains("AutomationProperties.SetHeadingLevel(AppTitleLabel,", sync);
            Assert.Contains("heading is null || _musicPageOpen || hasPageHeading ? AutomationHeadingLevel.None : AutomationHeadingLevel.Level1", sync);
            Assert.Contains("AppTitleLabel.Text = title", sync);
            var call = chrome.IndexOf("        SyncAppTitle();", StringComparison.Ordinal);
            Assert.True(call > 0 && chrome.IndexOf("        ApplyChrome(ContentFrame.CanGoBack", call, StringComparison.Ordinal) > call,
                "SyncChrome 没有在切换内容后同步标题栏库名");

            var viewModel = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ViewModels", "LibraryViewModel.Grid.cs"));
            var detail = viewModel[viewModel.IndexOf("internal bool IsLibraryDetailPage", StringComparison.Ordinal)..];
            detail = detail[..detail.IndexOf("};", StringComparison.Ordinal)];
            Assert.Contains("IsSearch: false, ParentId.Length: > 0, ParentType: null", detail);
            Assert.Contains("Row: null, Genre: null, PersonId: null, PlexRelation: null", detail);

            var header = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "LibraryPage.Header.cs"));
            Assert.Contains("var detailLibrary = ViewModel.IsLibraryDetailPage;", header);
            Assert.Contains("LibraryTitle.Visibility = search || folderDrillDown || detailLibrary ? Visibility.Collapsed : Visibility.Visible;", header);

            // 主页「最近添加 · 库名」牌子与库卡片共用同一个进库入口，因此都落到上述库详情页。
            var home = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ViewModels", "HomeViewModel.cs"));
            Assert.Contains("_actions.TryOpenLibrary(id, shelf.Source);", home);
        });
        TestHarness.Test("标题框保留原生查询键，历史项单独提供可访问的移除操作", () =>
        {
            var document = Shell();
            var box = Named(document, "TitleSearchBox");
            Assert.Equal("AutoSuggestBox", box.Name.LocalName);
            Assert.Equal("OnTitleSearchGotFocus", box.Attribute("GotFocus")?.Value);
            Assert.Null(box.Attribute("TextChanged"));
            Assert.Null(box.Attribute("QuerySubmitted"));
            Assert.Equal("Find", box.Attribute("QueryIcon")?.Value);
            Assert.Equal("Center", box.Attribute("HorizontalAlignment")?.Value);
            Assert.Equal("Collapsed", box.Attribute("Visibility")?.Value);
            Assert.Equal("搜索媒体库、订阅等", box.Attribute("PlaceholderText")?.Value);
            Assert.Equal("Term", box.Attribute("TextMemberPath")?.Value);
            Assert.Equal("False", box.Attribute("UpdateTextOnSelect")?.Value);
            var remove = Named(document, "RemoveTitleHistory");
            Assert.True(remove.Ancestors().Contains(box));
            Assert.Equal("{x:Bind RemoveCommand}", remove.Attribute("Command")?.Value);
            Assert.Equal("{x:Bind RemoveVisibility}", remove.Attribute("Visibility")?.Value);
            Assert.Equal("{x:Bind RemoveLabel}", remove.Attribute("AutomationProperties.Name")?.Value);
        });
        TestHarness.Test("标题栏搜索：宽窗固定居中，窄窗仅在搜索页收起放大镜", () =>
        {
            var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ShellPage.xaml.cs"));
            var method = source[source.IndexOf("    internal void SyncTitleSearch()", StringComparison.Ordinal)..];
            method = method[..method.IndexOf("\n    }", StringComparison.Ordinal)];
            Assert.Contains("SidebarShown && Chrome.Visibility == Visibility.Visible;", method);
            Assert.Contains("ActualWidth >= 700", method);
            Assert.Contains("ActualWidth < 700", method);
            Assert.Contains("TitleSearchBox.Visibility =", method);
            Assert.Contains("SearchButton.Visibility =", method);
            Assert.Contains("TitleUtilities.Visibility =", method);
            Assert.DoesNotContain("1000", method);
            Assert.Contains("ActualWidth < 700 && TitleSearchPage is null", method);
            Assert.Contains("Math.Clamp(ActualWidth - 2 * (CaptionRoom() + 72), 200, 600)", method);
            Assert.Contains("Sync(shown, _settings?.Settings.MoviePilot.Enabled == true)", method);
            Assert.Contains("_searchHistory?.Reset()", method);
            Assert.Contains("TitleSearchBox.Visibility = Visibility.Collapsed", method);
        });
        TestHarness.Test("标题栏收藏：爱心字形默认收着，没有收藏时不出现在那一排", () =>
        {
            var heart = Named(Shell(), "FavoritesButton");
            Assert.Equal("Button", heart.Name.LocalName);
            Assert.Equal("Collapsed", heart.Attribute("Visibility")?.Value);
            Assert.Equal("OnFavoritesClicked", heart.Attribute("Click")?.Value);
            Assert.Equal("ShellPage_FavoritesButton", heart.Attribute(Xaml + "Uid")?.Value);
            // v0.2.5固定2ff1224的双闭合轮廓空心爱心，和其他入口共用26放大框。
            var icon = heart.Descendants().Single(element => element.Name.LocalName == "PathIcon");
            Assert.True(icon.Attribute("Data")?.Value.StartsWith("F0 M 12,21.4", StringComparison.Ordinal) == true);
            Assert.True(!heart.Descendants().Any(element => element.Name.LocalName == "FontIcon"));
            Assert.Equal("26", heart.Descendants().Single(element => element.Name.LocalName == "Viewbox").Attribute("Width")?.Value);
        });
        TestHarness.Test("标题栏收藏：可访问名称与悬停提示走本地化资源", () =>
        {
            var resources = ShellResources();
            foreach (var property in new[]
            {
                "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                "[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip"
            })
            {
                var value = resources.Descendants("data")
                    .FirstOrDefault(element => element.Attribute("name")?.Value == "ShellPage_FavoritesButton." + property)
                    ?.Element("value")?.Value;
                Assert.Equal("收藏", value);
            }
        });
        TestHarness.Test("沉浸标题栏前进：原生按钮、自动化名称与原历史入口恢复", () =>
        {
            var document = Shell();
            var button = Named(document, "ForwardButton");
            Assert.Equal("Button", button.Name.LocalName);
            Assert.Equal("ShellPage_ForwardButton", button.Attribute(Xaml + "Uid")?.Value);
            Assert.Equal("OnForwardClicked", button.Attribute("Click")?.Value);
            Assert.Equal("Collapsed", button.Attribute("Visibility")?.Value);
            Assert.Equal("False", button.Attribute("IsEnabled")?.Value);
            foreach (var property in new[]
            {
                "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                "[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip"
            })
                Assert.Equal("前进", ShellResources().Descendants("data").Single(element =>
                    element.Attribute("name")?.Value == "ShellPage_ForwardButton." + property).Element("value")?.Value);
        });
        TestHarness.Test("标题栏导航：首页/收藏胶囊已退役，两支快捷键挂在外壳上", () =>
        {
            var document = Shell();
            Assert.True(!document.Descendants().Any(element => element.Attribute(Xaml + "Name")?.Value == "HomeNavigation"));
            // 胶囊退了役，但两支箭头都不自带加速器 —— Alt+← / Alt+→ 挂在外壳上，按钮停用也照样能走。
            var accelerators = document.Descendants().Where(element => element.Name.LocalName == "KeyboardAccelerator").ToArray();
            Assert.Equal(2, accelerators.Length);
            foreach (var accelerator in accelerators)
            {
                Assert.Equal("UserControl.KeyboardAccelerators", accelerator.Parent?.Name.LocalName);
                Assert.Equal("Menu", accelerator.Attribute("Modifiers")?.Value);
                Assert.True(!string.IsNullOrWhiteSpace(accelerator.Attribute("Invoked")?.Value));
            }
            Assert.Equal("Left", accelerators[0].Attribute("Key")?.Value);
            Assert.Equal("Right", accelerators[1].Attribute("Key")?.Value);
        });
        TestHarness.Test("浏览快捷键：独立输入适配器保留搜索焦点、编辑与弹层所有权", () =>
        {
            var shell = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ShellPage.xaml.cs"));
            var input = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "BrowseShortcutInput.cs"));
            var search = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "LibraryPage.SearchInput.cs"));
            Assert.Contains("new BrowseShortcutInput(this", shell);
            Assert.Contains("TitleSearchPage?.FocusSearchInput()", shell);
            Assert.Contains("owner.PreviewKeyDown += OnKeyDown;", input);
            Assert.Contains("owner.PreviewKeyUp += OnKeyUp;", input);
            Assert.Contains("owner.Unloaded += OnLostFocus;", input);
            Assert.Contains("ShortcutCatalog.LookupBrowsing(bindings, stroke)", input);
            Assert.Contains("PanelDismissal.HasChildPopup(_owner.XamlRoot)", input);
            Assert.Contains("ControlOwnsKey(stroke)", input);
            Assert.Contains("ShortcutCaptureBox or WebView2", input);
            Assert.Contains("node is ButtonBase or NavigationViewItem or SelectorItem or ItemContainer", input);
            Assert.Contains("or ListViewBase or ItemsView or NavigationView or ComboBox", input);
            Assert.Contains("node is Slider or ComboBox or ListViewBase or ItemsView or NavigationView", input);
            Assert.Contains("internal bool FocusSearchInput()", search);
            Assert.Contains("&& SearchEditor.Focus(FocusState.Programmatic)", search);
            Assert.Contains("FilterOverlay.Visibility == Visibility.Visible", search);
            Assert.Contains("SettingsOverlay.Visibility == Visibility.Visible", search);
        });
        TestHarness.Test("外壳快捷键：不向整页生成Alt提示，返回按钮仍保留正常提示", () =>
        {
            Assert.Equal("Hidden", Shell().Root?.Attribute("KeyboardAcceleratorPlacementMode")?.Value);
            Assert.Equal("Auto", Named(Shell(), "Root").Attribute("KeyboardAcceleratorPlacementMode")?.Value);
            var tip = ShellResources().Descendants("data").Single(element =>
                element.Attribute("name")?.Value == "ShellPage_BackButton.[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip");
            Assert.True(tip.Element("value")?.Value.Contains("返回", StringComparison.Ordinal) == true);
        });
        TestHarness.Test("登录卡左上角：浏览入口收起，已登录添加账号只留大号返回", () =>
        {
            var button = Named(Shell(), "SignInReturnButton");
            Assert.Equal("Button", button.Name.LocalName);
            Assert.Equal("ShellPage_SignInReturnButton", button.Attribute(Xaml + "Uid")?.Value);
            Assert.Equal("OnSignInReturnClicked", button.Attribute("Click")?.Value);
            Assert.Equal("Collapsed", button.Attribute("Visibility")?.Value);
            Assert.Equal("56", button.Attribute("Width")?.Value);
            Assert.Equal("40", button.Attribute("Height")?.Value);
            Assert.Equal("ShellSignInReturnButton", button.Attribute("AutomationProperties.AutomationId")?.Value);
            var box = button.Descendants().Single(element => element.Name.LocalName == "Viewbox");
            Assert.Equal("32", box.Attribute("Width")?.Value);
            Assert.Equal("32", box.Attribute("Height")?.Value);

            var titleActions = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ShellPage.TitleActions.cs"));
            Assert.Contains("var signIn = SignInVisible;", titleActions);
            Assert.Contains("var signedIn = _session?.IsSignedIn == true;", titleActions);
            Assert.Contains("var returnVisibility = signIn && signedIn ? Visibility.Visible : Visibility.Collapsed;", titleActions);
            Assert.Contains("var favorites = !signIn && signedIn && Favorites.HasItems && !SidebarShown;", titleActions);
            Assert.Contains("SignInReturnButton.Width = 56;", titleActions);
            Assert.Contains("signInGlyph.Width = 32;", titleActions);

            var sidebar = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ShellPage.Sidebar.cs"));
            Assert.Contains("HomeButton.Visibility = (shown && !_musicPageOpen) || signIn ? Visibility.Collapsed : Visibility.Visible;", sidebar);
            Assert.Contains("SettingsButton.Visibility = shown || signIn ? Visibility.Collapsed : Visibility.Visible;", sidebar);

            var multiSource = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.MultiSourceSession.cs"));
            Assert.Contains("fixture.Transport.Reply = HomeSettingsReplies(", multiSource);
            Assert.Contains("HomePage { IsReady: true, LoadedCount: > 0 } returned", multiSource);
            Assert.Contains("!returned.ViewModel.NoticeOpen", multiSource);
            Assert.Contains("InvokeButton(returnButton);", multiSource);
            Assert.DoesNotContain("Call(shell, \"OnSignInReturnClicked\"", multiSource);
            Assert.Contains("!shell.SignInVisible && shell.CurrentTag == \"home\" && shell.ActiveContentReady", multiSource);
            Assert.Contains("returnButton.Visibility == Visibility.Collapsed && home.Visibility == Visibility.Collapsed", multiSource);
            Assert.Contains("Get<NavigationViewItem>(shell, \"SidebarHome\")", multiSource);
            Assert.Contains("ReferenceEquals(sidebar.SelectedItem, sidebarHome)", multiSource);
            Assert.Contains("VisibleArea(sidebarHome, shell) > 0", multiSource);
            Assert.Contains("original.IsAvailable && fixture.Session.Sources.Count == 1", multiSource);
            Assert.Contains("signin-account-back-home.png", multiSource);
            Assert.Contains("returnButton.Visibility == Visibility.Visible && returnButton.IsEnabled", multiSource);
            var sidebarProbe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.Sidebar.cs"));
            Assert.DoesNotContain("CheckSignInActions", sidebarProbe);

            var chrome = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ShellPage.xaml.cs"));
            Assert.Contains("var buttonShown = !signIn && (!SidebarShown || (searchBoxArea && ActualWidth < 700 && TitleSearchPage is null));", chrome);
            Assert.Contains("private void OnSignInReturnClicked", chrome);
            Assert.Contains("if (!SignInVisible || _session?.IsSignedIn != true) return;", chrome);

            foreach (var locale in new[] { "zh-Hans", "en-US" })
            {
                var resources = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Strings", locale, "Resources.resw"));
                foreach (var property in new[]
                {
                    "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                    "[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip"
                })
                    Assert.True(!string.IsNullOrWhiteSpace(resources.Descendants("data").Single(element =>
                        element.Attribute("name")?.Value == "ShellPage_SignInReturnButton." + property).Element("value")?.Value),
                        $"{locale} 缺登录卡返回按钮的本地化资源");
            }
        });
        TestHarness.Test("音乐播放页：暗罩文字使用高对比度适配的媒体前景，格式标签保留独立底色", () =>
        {
            var page = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "MusicPlayerPage.xaml"));
            const string title = "{ThemeResource EgMediaCaptionForegroundBrush}";
            const string caption = "{ThemeResource EgMediaCaptionSecondaryBrush}";
            Assert.Equal(title, Named(page, "TrackTitle").Attribute("Foreground")?.Value);
            foreach (var name in new[] { "TrackSubtitle", "LyricsNote" })
                Assert.Equal(caption, Named(page, name).Attribute("Foreground")?.Value);
            XElement Bound(string name) => page.Descendants().Single(node =>
                (string?)node.Attribute("Text") == "{x:Bind ViewModel." + name + ", Mode=OneWay}");
            Assert.Equal(title, Bound("LyricsEmptyText").Attribute("Foreground")?.Value);
            var empty = page.Descendants().Single(node => node.Attribute(Xaml + "Uid")?.Value == "MusicPlayerPage_Localization2");
            Assert.Equal(caption, empty.Attribute("Foreground")?.Value);
            foreach (var name in new[] { "PositionClock", "DurationClock" })
                Assert.Equal(caption, Bound(name).Attribute("Foreground")?.Value);
            var lyric = page.Descendants().Single(node => node.Attribute(Xaml + "Key")?.Value == "MusicLyricStyle");
            Assert.Equal(title, lyric.Elements().Single(node => (string?)node.Attribute("Property") == "Foreground")
                .Attribute("Value")?.Value);
            Assert.True(Bound("FormatLabel").Attribute("Foreground") is null);
            Assert.Equal("{ThemeResource EgSurfaceAltBrush}", Bound("FormatLabel").Parent?.Attribute("Background")?.Value);
        });
        TestHarness.Test("音乐播放页全窗口：浏览与系统标题栏收起，页顶只留收起/最小化/最大化/关闭", () =>
        {
            var music = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ShellPage.Music.cs"));
            var open = music[music.IndexOf("    private void OpenMusicPage()", StringComparison.Ordinal)..music.IndexOf("    private void CloseMusicPage()", StringComparison.Ordinal)];
            Assert.Contains("Chrome.Visibility = Visibility.Collapsed;", open);
            Assert.Contains("_window?.PlaybackTitleBar = true;", open);
            var close = music[music.IndexOf("    private void CloseMusicPageCore(bool focusBar)", StringComparison.Ordinal)..music.IndexOf("    /// <summary>\n    /// 播放页已经盖满", StringComparison.Ordinal)];
            Assert.Contains("Chrome.Visibility = Visibility.Visible;", close);
            Assert.Contains("_window?.PlaybackTitleBar = false;", close);
            Assert.Contains("Player.Visibility != Visibility.Visible", close);

            var shell = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ShellPage.xaml"));
            Assert.Contains("<local:MusicPlayerPage x:Name=\"MusicPlayer\" Canvas.ZIndex=\"19\"", shell);

            var page = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "MusicPlayerPage.xaml"));
            var names = page.Descendants().Select(element => (string?)element.Attribute(Xaml + "Name")).Where(name => name is not null).ToHashSet();
            foreach (var name in new[] { "WindowBar", "CollapseButton", "MinimizeButton", "MaximizeButton", "CloseButton" })
                Assert.True(names.Contains(name), "页顶缺少 " + name);
            Assert.False(names.Contains("FullscreenButton"), "全屏显示按钮已退役");
            Assert.False(names.Contains("FullscreenIcon"), "全屏图标已退役");
            var windowButtons = page.Descendants().Single(element => (string?)element.Attribute(Xaml + "Name") == "WindowButtons");
            Assert.Equal("MinimizeButton,MaximizeButton,CloseButton",
                string.Join(',', windowButtons.Elements().Select(element => (string?)element.Attribute(Xaml + "Name"))));
            var buttons = new[] { "MinimizeButton", "MaximizeButton", "CloseButton" }
                .Select(name => page.Descendants().Single(element => (string?)element.Attribute(Xaml + "Name") == name)).ToArray();
            foreach (var button in buttons)
                Assert.Equal("{StaticResource MusicWindowButtonStyle}", (string?)button.Attribute("Style"));
            Assert.Equal("\uE921", buttons[0].Descendants().Single(element => element.Name.LocalName == "FontIcon").Attribute("Glyph")?.Value);
            Assert.Equal("\uE922", page.Descendants().Single(element => (string?)element.Attribute(Xaml + "Name") == "MaximizeGlyph").Attribute("Glyph")?.Value);
            Assert.Equal("\uE8BB", page.Descendants().Single(element => (string?)element.Attribute(Xaml + "Name") == "CloseGlyph").Attribute("Glyph")?.Value);
            foreach (var (button, key) in buttons.Zip(new[] { "最小化", "最大化", "关闭窗口" }))
            {
                var expected = "{x:Bind local:MusicPlayerPage.WindowButtonLabel('" + key + "'), Mode=OneTime}";
                Assert.Equal(expected, (string?)button.Attribute("AutomationProperties.Name"));
                Assert.Equal(expected, (string?)button.Attribute("ToolTipService.ToolTip"));
            }
            Assert.False(File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "MusicPlayerPage.xaml"))
                .Contains("WindowButtonLabel('关闭')", StringComparison.Ordinal),
                "关闭窗口键误用了开关语义的「关闭」（英文会显示成 Off）");
            var pageLabels = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "MusicPlayerPage.xaml.cs"));
            Assert.Contains("public static string WindowButtonLabel(string label) => UiText.Translate(label);", pageLabels);

            var icons = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "MusicControlIcons.cs"));
            Assert.DoesNotContain("Fullscreen", icons);
            var pageCode = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "MusicPlayerPage.xaml.cs"));
            Assert.DoesNotContain("UpdateFullscreenChrome", pageCode);
            Assert.DoesNotContain("OnFullscreen", pageCode);
            Assert.Contains("_window.ToggleMaximize();", pageCode);
            Assert.Contains("_window?.Minimize();", pageCode);
            Assert.Contains("_window?.Close();", pageCode);
            Assert.Contains("_window.GeometryChanged += OnWindowGeometryChanged;", pageCode);
            Assert.Contains("UpdateWindowChrome();", pageCode);

            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.Music.cs"));
            Assert.Contains("MusicPlayerTitleBarAsync", probe);
            Assert.Contains("music-player-fullwindow", probe);
            Assert.DoesNotContain("new ButtonAutomationPeer(homeButton)", probe);
        });
        TestHarness.Test("音乐播放页全窗口：关闭键红色复用播放器关闭角色，XAML 不留硬编码颜色", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var path = Path.Combine(views, "MusicPlayerPage.xaml");
            var text = File.ReadAllText(path);
            Assert.False(System.Text.RegularExpressions.Regex.IsMatch(text, "#[0-9A-Fa-f]{6,8}"),
                "音乐播放页 XAML 不应再写死颜色值，应走主题角色或代码刷色");
            var page = XDocument.Load(path);
            XElement Keyed(string key) => page.Descendants().Single(element =>
                (string?)element.Attribute(Xaml + "Key") == key);
            Assert.Equal("SolidColorBrush", Keyed("MusicWindowCloseHoverBrush").Name.LocalName);
            Assert.Null(Keyed("MusicWindowCloseHoverBrush").Attribute("Color"));
            Assert.Equal("SolidColorBrush", Keyed("MusicWindowClosePressedBrush").Name.LocalName);
            Assert.Null(Keyed("MusicWindowClosePressedBrush").Attribute("Color"));
            Assert.Equal("EgOnScrimBrush", (string?)Keyed("MusicWindowCloseInkBrush").Attribute("ResourceKey"));

            var resources = Named(page, "CloseButton").Elements().Single(element => element.Name.LocalName == "Button.Resources")
                .Elements().Single(element => element.Name.LocalName == "ResourceDictionary");
            string ResourceKey(XElement parent, string key) => (string?)parent.Elements()
                .Single(element => (string?)element.Attribute(Xaml + "Key") == key).Attribute("ResourceKey") ?? "";
            Assert.Equal("MusicWindowCloseHoverBrush", ResourceKey(resources, "ButtonBackgroundPointerOver"));
            Assert.Equal("MusicWindowClosePressedBrush", ResourceKey(resources, "ButtonBackgroundPressed"));
            var themes = resources.Elements().Single(element => element.Name.LocalName == "ResourceDictionary.ThemeDictionaries");
            foreach (var theme in new[] { "Dark", "Light" })
            {
                var dictionary = themes.Elements().Single(element => (string?)element.Attribute(Xaml + "Key") == theme);
                Assert.Equal("MusicWindowCloseInkBrush", ResourceKey(dictionary, "ButtonForegroundPointerOver"), theme);
                Assert.Equal("MusicWindowCloseInkBrush", ResourceKey(dictionary, "ButtonForegroundPressed"), theme);
            }
            var contrast = themes.Elements().Single(element => (string?)element.Attribute(Xaml + "Key") == "HighContrast");
            foreach (var key in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ButtonForegroundPointerOver", "ButtonForegroundPressed" })
                Assert.True(contrast.Elements().Any(element => (string?)element.Attribute(Xaml + "Key") == key), "高对比度保留系统色 " + key);

            var code = File.ReadAllText(Path.Combine(views, "MusicPlayerPage.xaml.cs"));
            Assert.Contains("using Momoka.Playback;", code);
            Assert.Contains("((SolidColorBrush)Resources[\"MusicWindowCloseHoverBrush\"]).Color = ThemeHost.ToColor(PlayerPalette.CloseRed);", code);
            Assert.Contains("((SolidColorBrush)Resources[\"MusicWindowClosePressedBrush\"]).Color = ThemeHost.ToColor(PlayerPalette.CloseRedPressed);", code);
        });
    }

    private static XElement Named(XDocument document, string name) => document.Descendants().Single(element =>
        element.Attribute(Xaml + "Name")?.Value == name);

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("找不到源码树");
    }

    private static XDocument Shell()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                return XDocument.Load(Path.Combine(directory.FullName, "src", "Momoka.Shell", "Views", "ShellPage.xaml"));
        throw new InvalidOperationException("找不到源码树");
    }

    private static XDocument ShellResources()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                return XDocument.Load(Path.Combine(directory.FullName,
                    "src", "Momoka.Shell", "Strings", "zh-Hans", "Resources.resw"));
        throw new InvalidOperationException("找不到源码树");
    }
}
