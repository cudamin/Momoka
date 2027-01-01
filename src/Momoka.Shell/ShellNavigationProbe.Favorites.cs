using System.Collections.Concurrent;
using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static void RequireFavoritesHeader(LibraryPage page, bool wrapped = false)
    {
        var title = Get<TextBlock>(page, "LibraryTitle");
        var toolbar = Get<WrapRow>(page, "Toolbar");
        var content = Get<Grid>(page, "EmbyContent");
        var top = Top(toolbar, page);
        var gap = Top(content, page) - top - toolbar.ActualHeight;
        Require(title.Visibility == Visibility.Collapsed && Math.Abs(top - 32) <= 1 && Math.Abs(gap - 20) <= 1,
            $"收藏页标题或留白异常，标题 {title.Visibility}，工具栏距顶 {top:0.0}，距内容 {gap:0.0} DIP");
        RequireCenteredToolbar(page, wrapped);
    }

    private static void RequireCenteredToolbar(LibraryPage page, bool wrapped = false)
    {
        var toolbar = Get<WrapRow>(page, "Toolbar");
        // 直接量每行首尾控件的边界，避免仅容器居中、换行后按钮仍贴在左边。
        var rows = toolbar.Children.OfType<FrameworkElement>()
            .Where(child => child.Visibility == Visibility.Visible && child.ActualWidth > 0)
            .GroupBy(child => Math.Round((Top(child, toolbar) + child.ActualHeight / 2) / 8)).ToArray();
        Require(rows.Length >= (wrapped ? 2 : 1), $"工具栏未按预期显示或换行，页宽 {page.ActualWidth}，行数 {rows.Length}");
        foreach (var row in rows)
        {
            var left = row.Min(child => Left(child, page));
            var right = page.ActualWidth - row.Max(child => Left(child, page) + child.ActualWidth);
            Require(left >= 0 && right >= 0 && Math.Abs(left - right) <= 3,
                $"工具栏没有逐行居中，页宽 {page.ActualWidth}，左右留白 {left:0.0}/{right:0.0} DIP");
        }
    }

    private async Task FavoritesNavigationAsync()
    {
        static void Invoke(Button button)
        {
            var provider = FrameworkElementAutomationPeer.CreatePeerForElement(button)?.GetPattern(PatternInterface.Invoke)
                as IInvokeProvider ?? throw new InvalidOperationException("标题栏按钮没有 UIA 调用入口");
            provider.Invoke();
        }

        static void RequireOfflinePlex(EmbyConnection connection)
        {
            Require(connection.IsPlex, "收藏探针需要 Plex 来源");
            // 实时连接不经过 FakeTransport。与连接实际取用的握手入口一致，在构造套接字前拒绝。
            try { _ = EmbyRealtimeProtocol.Handshake(connection); }
            catch (ArgumentException error) when (error.ParamName == "deviceId") { return; }
            throw new InvalidOperationException("匿名收藏探针不允许生成 Plex 实时握手");
        }

        // 只给本用例一个无设备号的合成身份。假 REST 恢复仍读原有的服务器、账号和收藏数据。
        var device = new DeviceIdentity(DeviceIdentity.ClientName, "offline-shell", "", "test");
        using var fixture = await CreateFixture(device: device).SelectDefaultAsync();
        // 必须早于切换来源。TryRestoreAsync 可以先通知页面，不能等新主页已挂载才检查。
        RequireOfflinePlex(fixture.Session.Capture().CurrentConnection with { ServerKind = MediaServerKind.Plex });
        fixture.Settings.Ui.ShowHomeBanner = false;
        var bannerImage = await FixtureImageAsync(1280, 720);
        var bannerItem = new EmbyItem
        {
            Id = "home-navigation-banner",
            Name = "首页轮播",
            Type = EmbyItemType.Movie,
            BackdropImageTags = ["backdrop"],
            Overview = "从侧栏进入收藏，返回主页后轮播图保持在标题栏下方。"
        };
        fixture.Session.Capture().Bind(bannerItem);
        var favorite = new EmbyItem
        {
            Id = "favorite-season",
            Name = "收藏的第一季",
            Type = EmbyItemType.Season,
            UserData = new EmbyUserData()
        };
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bannerImage) });
            if (path.EndsWith("/Items/Latest", StringComparison.Ordinal))
                return Task.FromResult(Json(new[] { bannerItem }));
            if (path.EndsWith("/Items/Resume", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = Array.Empty<EmbyItem>(), TotalRecordCount = 0 }));
            if (path.Contains("/FavoriteItems/", StringComparison.Ordinal))
            {
                favorite.UserData.IsFavorite = request.Method == HttpMethod.Post;
                return Task.FromResult(Json(favorite.UserData));
            }
            if (Query(request, "Filters")?.Contains("IsFavorite", StringComparison.Ordinal) == true)
                return Task.FromResult(Json(new
                {
                    Items = favorite.UserData.IsFavorite ? new[] { favorite } : [],
                    TotalRecordCount = favorite.UserData.IsFavorite ? 1 : 0
                }));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        fixture.Actions.FavoritesChanged = shell.RefreshFavorites;
        fixture.Actions.TitleStripChanged = shell.SetTitleStrip;
        _root.Children.Add(shell);
        try
        {
            await LayoutAtClientSizeAsync(shell, 1240, 760);
            await EnterSidebarAsync(shell);
            await shell.Favorites.RefreshAsync();
            var sidebar = Get<NavigationView>(shell, "Sidebar");
            var homeItem = Get<NavigationViewItem>(shell, "SidebarHome");
            var favoritesItem = Get<NavigationViewItem>(shell, "SidebarFavorites");
            var settingsItem = Get<NavigationViewItem>(shell, "SidebarSettings");
            var homeButton = Get<Button>(shell, "HomeButton");
            var favoritesButton = Get<Button>(shell, "FavoritesButton");
            var settingsButton = Get<Button>(shell, "SettingsButton");
            var searchButton = Get<Button>(shell, "SearchButton");
            var backButton = Get<Button>(shell, "BackButton");
            var forwardButton = Get<Button>(shell, "ForwardButton");
            var toggle = Get<Button>(shell, "NavToggleButton");
            var box = Get<AutoSuggestBox>(shell, "TitleSearchBox");
            var appTitle = Get<TextBlock>(shell, "AppTitleLabel");
            var actions = Get<StackPanel>(shell, "TitleActions");
            var favoritesTitle = (string)favoritesItem.Content;
            Require(!string.IsNullOrWhiteSpace(favoritesTitle) && favoritesTitle != "Momoka", "侧栏收藏缺少页面名称");

            void RequireTitle(string expected)
            {
                Require(appTitle.Text == expected && appTitle.Visibility == Visibility.Visible
                    && appTitle.ActualWidth > 0 && appTitle.ActualHeight > 0 && !appTitle.IsTextTrimmed
                    && Left(appTitle, shell) >= Left(actions, shell) + actions.ActualWidth + 7
                    && Top(appTitle, shell) >= 0 && Top(appTitle, shell) + appTitle.ActualHeight <= HomePage.ChromeHeight
                    && (box.Visibility != Visibility.Visible || Left(appTitle, shell) + appTitle.ActualWidth <= Left(box, shell)),
                    $"标题栏应完整显示「{expected}」，实际「{appTitle.Text}」，宽度 {shell.ActualWidth:0} DIP");
                var probe = shell.ProbeTitleActions();
                Require(probe.Ok, "标题栏布局不合法：" + probe.Detail);
            }

            async Task CaptureTitleAsync(string stage, string expected)
            {
                foreach (var width in new[] { 1240, 600 })
                {
                    await LayoutAtClientSizeAsync(shell, width, 760);
                    RequireTitle(expected);
                    if (shell.Pages.Content is LibraryPage favorites) RequireFavoritesHeader(favorites);
                    await SaveProbeScreenAsync($"favorites-{stage}-{width}-screen.png");
                }
            }

            // 主页和设置在侧栏，收藏入口由内容决定，标题栏不重复放置。
            await LayoutAsync(shell);
            RequireTitle("Momoka");
            Require(favoritesItem.Visibility == Visibility.Collapsed && favoritesButton.Visibility == Visibility.Collapsed,
                "没有收藏时仍显示收藏入口");
            Require(ReferenceEquals(sidebar.SelectedItem, homeItem) && homeItem.Visibility == Visibility.Visible
                && settingsItem.Visibility == Visibility.Visible && Top(homeItem, shell) < Top(settingsItem, shell)
                && homeButton.Visibility == Visibility.Collapsed && settingsButton.Visibility == Visibility.Collapsed,
                "主页或设置未移至侧栏，或标题栏出现重复入口");
            Require(box.Visibility == Visibility.Visible && searchButton.Visibility == Visibility.Collapsed,
                "宽窗主页未显示居中搜索框");
            Require(backButton.Visibility == Visibility.Collapsed && !backButton.IsEnabled
                && forwardButton.Visibility == Visibility.Collapsed && !forwardButton.IsEnabled
                && toggle.Visibility == Visibility.Visible && Top(toggle, shell) + toggle.ActualHeight <= HomePage.ChromeHeight,
                "主页的返回、前进或导航开关状态错误");
            Require(shell.Pages.Margin.Top == 0, "标题栏又给页面留了旧的顶部占位");
            await SaveProbeScreenAsync("favorites-star-home-empty-screen.png");

            // 收藏季后，实际侧栏在主页下方露出收藏项。
            ItemCommands.ToggleFavorite(fixture.Session, shell, new CardItem(favorite, fixture.Images, 170));
            await UntilAsync(() => shell.Favorites.HasItems);
            await LayoutAsync(shell);
            Require(favoritesItem.Visibility == Visibility.Visible && VisibleArea(favoritesItem, shell) > 0
                && Top(homeItem, shell) < Top(favoritesItem, shell) && Top(favoritesItem, shell) < Top(settingsItem, shell)
                && favoritesButton.Visibility == Visibility.Collapsed, "收藏未出现在侧栏主页和设置之间，或标题栏入口重复");
            RequireTitle("Momoka");
            await SaveProbeScreenAsync("favorites-star-home-screen.png");

            SelectSidebarItem(favoritesItem);
            await UntilAsync(() => shell.CurrentTag == LibraryRequest.FavoritesTag
                && shell.Pages.Content is LibraryPage { ViewModel.IsReady: true });
            var page = (LibraryPage)shell.Pages.Content;
            Require(page.ViewModel.Cards.Count == 1 && page.ViewModel.Cards[0].Item.Type == EmbyItemType.Season,
                "侧栏收藏没有打开包含季的收藏页面");
            Require(page.ViewModel.FavoriteAccountFilterVisibility == Visibility.Collapsed
                && Get<Button>(page, "FavoriteAccountButton").Visibility == Visibility.Collapsed,
                "单账号收藏页仍显示账号筛选");
            Require(backButton.Visibility == Visibility.Visible && backButton.IsEnabled,
                "收藏页的返回没有露出来或按不动");
            foreach (var width in new[] { 1240, 760, 600 })
            {
                await LayoutAtClientSizeAsync(shell, width, 760);
                Require(ReferenceEquals(sidebar.SelectedItem, favoritesItem), "收藏页未选中侧栏收藏项");
                RequireTitle(favoritesTitle);
                RequireFavoritesHeader(page);
                await SaveReturnFrameAsync(shell, $"favorites-{width}.png");
                await SaveProbeScreenAsync($"favorites-{width}-screen.png");
            }

            // 取消最后一项后侧栏入口收起，仍在收藏页，标题也应保留。
            ItemCommands.ToggleFavorite(fixture.Session, shell, page.ViewModel.Cards[0]);
            await UntilAsync(() => !shell.Favorites.HasItems && page.ViewModel.Cards.Count == 0);
            await LayoutAsync(shell);
            Require(favoritesItem.Visibility == Visibility.Collapsed, "取消最后一项收藏后侧栏入口没有收起");
            Require(page.ViewModel.ShowEmptyNotice && shell.CurrentTag == LibraryRequest.FavoritesTag,
                "取消最后一项收藏没有停留在空收藏页");
            RequireTitle(favoritesTitle);
            await SaveReturnFrameAsync(shell, "favorites-empty.png");
            await CaptureTitleAsync("empty", favoritesTitle);

            // 从空收藏页返回主页，标题恢复为应用名。
            Invoke(backButton);
            await UntilAsync(() => shell.CurrentTag == "home");
            await LayoutAsync(shell);
            RequireTitle("Momoka");
            Require(shell.Pages.Margin.Top == 0, "无轮播主页缓存返回残留旧导航空间");
            var home = (HomePage)shell.Pages.Content;
            var banner = Get<HomeBanner>(home, "Banner");
            fixture.Settings.Ui.ShowHomeBanner = true;
            await home.ViewModel.ApplyLayoutAsync();
            await UntilAsync(() => banner.FrontPicture is not null);
            ItemCommands.ToggleFavorite(fixture.Session, shell, new CardItem(favorite, fixture.Images, 170));
            await UntilAsync(() => shell.Favorites.HasItems);
            foreach (var width in new[] { 1280, 760, 600 })
            {
                await LayoutAtClientSizeAsync(shell, width, 820);
                var center = banner.TransformToVisual(shell).TransformPoint(new(0, 0));
                // 商店侧栏版式下轮播固定落在标题栏之下（2026-12-21 沉浸模式退役，不再按显示模式分档）。
                var expectedTop = HomePage.ChromeHeight + 20;
                Require(shell.Pages.Margin.Top == 0 && Math.Abs(center.Y - expectedTop) < 1,
                    $"轮播没有按显示模式摆放（实测 {center.Y:0}、预期 {expectedTop}）");
                RequireTitle("Momoka");
                Require(favoritesItem.Visibility == Visibility.Visible, "轮播页的收藏入口没有恢复");
                await SaveProbeScreenAsync($"home-favorites-banner-{width}-screen.png");
            }
            fixture.Settings.Ui.ShowHomeBanner = false;
            await home.ViewModel.ApplyLayoutAsync();
            await LayoutAsync(shell);
            Require(shell.Pages.Margin.Top == 0, "关闭轮播后残留旧导航留白");
            await SaveProbeScreenAsync("home-favorites-no-banner-screen.png");

            // 窄窗先展开导航抽屉，经侧栏进入收藏，再沿同一条历史返回和前进。
            if (sidebar.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal && !sidebar.IsPaneOpen) Invoke(toggle);
            await UntilAsync(() => favoritesItem.IsLoaded && VisibleArea(favoritesItem, shell) > 0);
            SelectSidebarItem(favoritesItem);
            await UntilAsync(() => shell.CurrentTag == LibraryRequest.FavoritesTag && shell.ActiveContentReady);
            await LayoutAsync(shell);
            RequireTitle(favoritesTitle);
            Invoke(backButton);
            await UntilAsync(() => shell.CurrentTag == "home" && shell.ActiveContentReady);
            await LayoutAsync(shell);
            Require(favoritesItem.Visibility == Visibility.Visible && ReferenceEquals(sidebar.SelectedItem, homeItem),
                "返回主页后收藏入口丢失或主页没有选中");
            Require(backButton.Visibility == Visibility.Collapsed && !backButton.IsEnabled && shell.Pages.CanGoForward,
                "返回主页后返回键仍可用或前进历史丢失");
            await CaptureTitleAsync("back-home", "Momoka");
            // 侧栏模式没有前进按钮，调用 Alt+→ 与鼠标侧键共用的历史入口。
            Call(shell, "GoForward");
            await UntilAsync(() => shell.CurrentTag == LibraryRequest.FavoritesTag && shell.ActiveContentReady);
            Require(shell.Pages.Content is LibraryPage { ViewModel.Cards.Count: 1 }
                && ReferenceEquals(sidebar.SelectedItem, favoritesItem), "前进未恢复收藏内容和侧栏选中项");
            await CaptureTitleAsync("forward", favoritesTitle);

            // 已登录时打开登录卡，收起浏览入口，只留大号返回。
            Call(shell, "ShowSignIn", new object?[] { null, false, null });
            Require(favoritesItem.Visibility == Visibility.Collapsed && favoritesButton.Visibility == Visibility.Collapsed,
                "登录卡仍显示收藏入口");
            Require(appTitle.Visibility == Visibility.Collapsed && toggle.Visibility == Visibility.Collapsed
                && homeButton.Visibility == Visibility.Collapsed && settingsButton.Visibility == Visibility.Collapsed
                && searchButton.Visibility == Visibility.Collapsed
                && backButton.Visibility == Visibility.Collapsed, "登录卡上仍露出浏览入口");
            Require(Get<Button>(shell, "SignInReturnButton").Visibility == Visibility.Visible,
                "已登录的登录卡没有大号返回");
            fixture.Session.SignOut();
            fixture.Transport.Reply = new PlexStateProbeServer(false).ReplyAsync;
            await LayoutAtClientSizeAsync(shell, 1240, 760);
            await fixture.SelectAsync("home-navigation-plex.invalid", kind: MediaServerKind.Plex);
            RequireOfflinePlex(fixture.Session.Capture().CurrentConnection);
            await (Task)Call(shell, "EnterShellAsync")!;
            await LayoutAsync(shell);
            Require(fixture.Session.Sources.Count == 1 && shell.Pages.Content is HomePage,
                "收藏探针没有进入单一 Plex 来源的主页");
            Require(favoritesItem.Visibility == Visibility.Collapsed && favoritesButton.Visibility == Visibility.Collapsed
                && shell.Pages.Margin.Top == 0, "纯 Plex 仍显示收藏入口或残留占位");
            RequireTitle("Momoka");
            await SaveProbeScreenAsync("home-favorites-plex-screen.png");
            fixture.Session.SignOut();
            fixture.Transport.Reply = (request, _) => Query(request, "Filters")?.Contains("IsFavorite", StringComparison.Ordinal) == true
                ? Task.FromResult(Json(new { Items = new[] { favorite }, TotalRecordCount = 1 }))
                : Task.FromResult(FakeTransport.Standard(request));
            await fixture.SelectAsync("home-navigation-restored.invalid");
            await (Task)Call(shell, "EnterShellAsync")!;
            await shell.Favorites.RefreshAsync();
            await LayoutAsync(shell);
            Require(favoritesItem.Visibility == Visibility.Visible && favoritesButton.Visibility == Visibility.Collapsed,
                "恢复有收藏的来源后未恢复侧栏收藏入口");
            RequireTitle("Momoka");
            await SaveProbeScreenAsync("home-favorites-restored-screen.png");
        }
        finally
        {
            shell.Favorites.Dispose();
            RemoveProbeShell(shell);
            ResizeInspect(1420, 980);
        }
    }

    private async Task FavoritesRaceAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        using var vm = new FavoritesViewModel();
        vm.Attach(fixture.Session.Capture());
        var old = Pending<HttpResponseMessage>();
        fixture.Transport.Reply = (_, _) => old.Task;
        var first = vm.RefreshAsync();
        fixture.Transport.Reply = (_, _) => Task.FromResult(Items(0, 0));
        await vm.RefreshAsync();
        old.SetResult(Items(1, 1));
        await first;
        Require(!vm.HasItems, "旧收藏刷新覆盖最新空结果");

        var previous = Pending<HttpResponseMessage>();
        fixture.Transport.Reply = (_, _) => previous.Task;
        var switching = vm.RefreshAsync();
        fixture.Transport.Reply = (request, _) => Task.FromResult(FakeTransport.Standard(request));
        await fixture.SelectAsync("b.invalid");
        vm.Attach(fixture.Session.Capture());
        fixture.Transport.Reply = (_, _) => Task.FromResult(Items(0, 0));
        await vm.RefreshAsync();
        previous.SetResult(Items(1, 1));
        await switching;
        Require(!vm.HasItems, "旧账号收藏回填新账号");

        var signingOut = Pending<HttpResponseMessage>();
        fixture.Transport.Reply = (_, _) => signingOut.Task;
        var clearing = vm.RefreshAsync();
        vm.Clear();
        signingOut.SetResult(Items(1, 1));
        await clearing;
        Require(!vm.HasItems, "登录界面被迟到响应重新显示收藏按钮");
    }

    /// <summary>两个在线账号的收藏直接聚在一页；分账号筛选只问选中账号，迟到响应不覆盖新筛选。</summary>
    private async Task FavoriteAccountsAsync()
    {
        using var fixture = CreateFixture();
        using var preference = new ProbeMotionScope();
        await fixture.SelectAsync("a.invalid", "账号甲");
        var first = fixture.Session.Capture();
        await fixture.SelectAsync("b.invalid", "账号乙");
        var second = fixture.Session.Capture();
        var firstItem = new EmbyItem
        {
            Id = "favorite-a",
            Name = "甲账号的收藏",
            Type = EmbyItemType.Movie,
            UserData = new EmbyUserData { IsFavorite = true }
        };
        var secondItem = new EmbyItem
        {
            Id = "favorite-b",
            Name = "乙账号的收藏",
            Type = EmbyItemType.Movie,
            UserData = new EmbyUserData { IsFavorite = true }
        };
        var reads = new ConcurrentQueue<(string Host, int Offset)>();
        var secondReply = Pending<HttpResponseMessage>();
        var holdSecond = false;
        fixture.Transport.Reply = (request, _) =>
        {
            if (Query(request, "Filters")?.Contains("IsFavorite", StringComparison.Ordinal) == true)
            {
                var host = request.RequestUri!.Host;
                reads.Enqueue((host, int.Parse(Query(request, "StartIndex") ?? "0")));
                if (host == "b.invalid" && holdSecond) return secondReply.Task;
                var item = host == "a.invalid" ? firstItem : secondItem;
                return Task.FromResult(Json(new { Items = new[] { item }, TotalRecordCount = 1 }));
            }
            return Task.FromResult(FakeTransport.Standard(request));
        };
        var frame = AddProbeFrame();
        LibraryPage? page = null;
        try
        {
            ResizeProbeClient(1280, 900);
            frame.Navigate(typeof(LibraryPage), LibraryRequest.Favorites(fixture.Services));
            page = (LibraryPage)frame.Content;
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            Require(page.ViewModel.Cards.Count == 2
                && page.ViewModel.Cards.Select(card => card.Item.Id).OrderBy(id => id, StringComparer.Ordinal)
                    .SequenceEqual(new[] { "favorite-a", "favorite-b" })
                && page.ViewModel.Cards.Select(card => card.Scope?.Key).Distinct().Count() == 2,
                "收藏页没有直接聚合两个在线账号的收藏");
            Require(page.ViewModel.FavoriteAccountFilterVisibility == Visibility.Visible, "多账号收藏页没有显示账号筛选");
            Require(page.ViewModel.FavoriteAccountLabel == "全部账号", "账号筛选默认不是全部账号");
            await LayoutAsync(page);
            var button = Get<Button>(page, "FavoriteAccountButton");
            Require(button.Visibility == Visibility.Visible, "账号筛选按钮没有显示");
            RequireFavoritesHeader(page);
            Require(button.Focus(FocusState.Keyboard), "收藏账号按钮无法获取键盘焦点");
            var entries = page.BuildFavoriteAccountMenu();
            Require(string.Join(',', entries.Select(entry => entry.Label)) == "全部账号,a.invalid · 账号甲,b.invalid · 账号乙",
                "账号筛选菜单顺序或文字不对");
            Require(entries.Count(entry => entry.IsChecked) == 1 && entries[0].IsChecked, "账号筛选默认勾错了");
            InvokeButton(button);
            await LayoutAsync(page);
            await UntilAsync(() => OpenMenuPopups().Length > 0);
            await LayoutAsync(page);
            RequireMenuChrome("收藏账号浮层");
            await RequireChevronAsync(button, true);
            var accountRoots = OpenMenuPopups().Select(popup => popup.Child as DependencyObject)
                .Where(child => child is not null).Cast<DependencyObject>().ToArray();
            var checkedRow = accountRoots.SelectMany(root => Descendants(root)).OfType<ListViewItem>()
                .First(item => Descendants(item).OfType<FontIcon>().Any(icon => icon.Visibility == Visibility.Visible));
            var check = Descendants(checkedRow).OfType<FontIcon>().First(icon => icon.Visibility == Visibility.Visible);
            Require(BrushColor(check.Foreground) == ThemeHost.ToColor(ThemeHost.Current.Colors.Accent),
                "收藏账号菜单的勾没有用强调色（EgMenuCheckIconStyle）");
            await SaveProbeScreenAsync("favorites-accounts-menu-screen.png", OpenMenuPopup());
            var list = Get<ListView>(page, "FavoriteAccountList");
            var choice = list.Items.OfType<FavoriteAccountEntry>().Single(row => row.Key == second.Key);
            var container = (ListViewItem)list.ContainerFromItem(choice);
            var rowPeer = FrameworkElementAutomationPeer.CreatePeerForElement(container);
            var listPeer = FrameworkElementAutomationPeer.CreatePeerForElement(list);
            var itemPeer = listPeer?.GetChildren()?.Where(child => child.GetAutomationControlType() == AutomationControlType.ListItem)
                .ElementAtOrDefault(list.IndexFromContainer(container));
            var choose = itemPeer?.GetPattern(PatternInterface.Invoke) as IInvokeProvider
                ?? rowPeer?.GetPattern(PatternInterface.Invoke) as IInvokeProvider
                ?? throw new InvalidOperationException($"收藏账号选项不可调用：{itemPeer?.GetType().Name} / {rowPeer?.GetType().Name}");
            var wall = Get<ItemsView>(page, "CardWall");
            HomeMotion.ApplyPreference(true);
            Require(HomeMotion.CurrentBoard(wall) is null, "首次进入收藏时额外启动整墙切换");
            var before = reads.Count;
            choose.Invoke();
            if (HomeMotion.AnimationsEnabled)
                await SampleLibraryMotionAsync("收藏账号切换", wall, () => wall.Opacity, screen: "favorites-accounts-changing-screen.png");
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy && page.ViewModel.Cards.Count == 1);
            await UntilAsync(() => HomeMotion.CurrentBoard(wall) is null && !button.Flyout.IsOpen);
            Require(wall.Opacity == 1 && button.FocusState != FocusState.Unfocused, "切换收藏账号后结果或焦点未复位");
            await RequireChevronAsync(button, false);
            Require(page.ViewModel.Cards[0].Item.Id == "favorite-b" && page.ViewModel.Cards[0].Scope?.Key == second.Key,
                "按账号筛选后仍混入其他账号");
            Require(page.ViewModel.FavoriteAccountLabel == "b.invalid · 账号乙", "账号筛选按钮没有跟随选中账号");
            Require(page.BuildFavoriteAccountMenu().Single(entry => entry.IsChecked).Key == second.Key,
                "账号筛选菜单没有勾中选中账号");
            Require(reads.Skip(before).All(read => read.Host == "b.invalid"), "按账号筛选后仍向其他来源发请求");
            await LayoutAsync(page);
            RequireFavoritesHeader(page);
            await SaveProbeScreenAsync("favorites-accounts-filtered-screen.png");
            await LayoutAtClientSizeAsync(page, 440, 760);
            RequireFavoritesHeader(page, wrapped: true);
            await SaveProbeScreenAsync("favorites-accounts-wrapped-screen.png");
            await LayoutAtClientSizeAsync(page, 1280, 900);
            RequireFavoritesHeader(page);

            await page.ViewModel.ChooseFavoriteAccountAsync(second.Key);
            await page.ViewModel.ChooseFavoriteAccountAsync("missing");
            Require(HomeMotion.CurrentBoard(wall) is null, "重复或无效的收藏账号重播了结果切换");
            Require(page.ViewModel.Cards.Count == 1 && page.ViewModel.FavoriteAccountLabel == "b.invalid · 账号乙",
                "未知账号改变了收藏筛选");

            reads.Clear();
            HomeMotion.ApplyPreference(false);
            holdSecond = true;
            var switching = page.ViewModel.ChooseFavoriteAccountAsync(null);
            await UntilAsync(() => reads.Any(read => read.Host == "b.invalid"));
            var narrowed = page.ViewModel.ChooseFavoriteAccountAsync(first.Key);
            holdSecond = false;
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy && page.ViewModel.Cards.Count == 1
                && page.ViewModel.Cards[0].Item.Id == "favorite-a");
            secondReply.SetResult(Json(new { Items = new[] { secondItem }, TotalRecordCount = 1 }));
            await switching;
            await narrowed;
            Require(page.ViewModel.Cards.Count == 1 && page.ViewModel.Cards[0].Item.Id == "favorite-a"
                && page.ViewModel.FavoriteAccountLabel == "a.invalid · 账号甲", "迟到的另一账号收藏覆盖了筛选结果");

            await page.ViewModel.ChooseFavoriteAccountAsync(null);
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy && page.ViewModel.Cards.Count == 2);
            Require(HomeMotion.CurrentBoard(wall) is null && wall.Opacity == 1, "关闭动画后收藏账号切换仍有残留");
            Require(page.ViewModel.FavoriteAccountLabel == "全部账号", "回到全部账号后按钮文字没有复原");
            Require(first.IsAvailable && second.IsAvailable, "收藏筛选改变了在线来源");
            Require(fixture.Transport.Requests.All(value => value.StartsWith("GET ", StringComparison.Ordinal)),
                "收藏聚合验证产生了写操作");
        }
        finally
        {
            secondReply.TrySetResult(Json(new { Items = new[] { secondItem }, TotalRecordCount = 1 }));
            page?.Release();
            _root.Children.Remove(frame);
            ResizeInspect(1420, 980);
        }
    }

    private async Task DeletePreservesListAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var items = Enumerable.Range(0, 120).Select(index => new EmbyItem
        { Id = "delete-" + index, Name = $"影片 {index:000}", Type = EmbyItemType.Movie }).ToList();
        var reads = 0;
        var writes = 0;
        var failDelete = false;
        fixture.Transport.Reply = (request, _) =>
        {
            if (request.Method == HttpMethod.Delete)
            {
                if (failDelete) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
                writes++;
                items.RemoveAll(item => request.RequestUri!.AbsolutePath.EndsWith("/" + item.Id, StringComparison.Ordinal));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            if (Query(request, "StartIndex") is { } offset)
            {
                reads++;
                return Task.FromResult(Json(new { Items = items.Skip(int.Parse(offset)).Take(20).ToArray(), TotalRecordCount = items.Count }));
            }
            return Task.FromResult(FakeTransport.Standard(request));
        };
        var frame = AddProbeFrame();
        LibraryPage? page = null;
        try
        {
            ResizeInspect(1040, 800);
            frame.Navigate(typeof(LibraryPage), new LibraryRequest { Services = fixture.Services, Title = "删除位置回归", ParentId = "library" });
            page = (LibraryPage)frame.Content;
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            await page.ViewModel.LoadUntilAsync(79);
            await LayoutAsync(page);
            var scroll = Get<ItemsView>(page, "CardWall").ScrollView!;
            scroll.ScrollTo(0, 1200, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
            await UntilAsync(() => Math.Abs(scroll.VerticalOffset - 1200) <= 1);
            var offset = scroll.VerticalOffset;
            var before = page.ViewModel.Cards.ToArray();
            var count = reads;
            var removed = before[25];
            await SaveReturnFrameAsync(page, "delete-before.png");

            async Task ConfirmDeleteAsync(CardItem card, bool confirm)
            {
                var receipt = Pending<bool>();
                fixture.Actions.CaptureNotify = (_, severity) =>
                {
                    if (severity == InfoBarSeverity.Error) receipt.TrySetResult(false);
                };
                ItemCommands.Run(ItemCommand.Delete, fixture.Session, fixture.Actions, page, card,
                    changed: () => throw new InvalidOperationException("删除不应重载第一页"), removed: removedCard =>
                    {
                        page.RemovalCallback()(removedCard);
                        receipt.TrySetResult(true);
                    });
                ContentDialog? dialog = null;
                await UntilAsync(() => (dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
                    .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>().FirstOrDefault()) is not null);
                await LayoutAsync(dialog!);
                Require(dialog!.DefaultButton == ContentDialogButton.Close, "删除确认默认按钮改变");
                var button = Descendants(dialog).OfType<Button>().Single(control => control.Name == (confirm ? "PrimaryButton" : "CloseButton"));
                var closed = Pending<bool>();
                void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args) => closed.TrySetResult(true);
                dialog.Closed += OnClosed;
                try
                {
                    ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    if (confirm) Require(await receipt.Task.WaitAsync(TimeSpan.FromSeconds(5)) == !failDelete,
                        "删除回执与当前失败夹具不一致");
                    else Require(!receipt.Task.IsCompleted, "取消删除仍收到写入回执");
                }
                finally
                {
                    dialog.Closed -= OnClosed;
                    fixture.Actions.CaptureNotify = null;
                }
            }

            await ConfirmDeleteAsync(removed, false);
            Require(writes == 0 && page.ViewModel.Cards.SequenceEqual(before), "取消删除改变了列表");
            failDelete = true;
            await ConfirmDeleteAsync(removed, true);
            Require(writes == 0 && page.ViewModel.Cards.SequenceEqual(before), "失败删除改变了列表");
            failDelete = false;
            await ConfirmDeleteAsync(removed, true);
            await UntilAsync(() => page.ViewModel.Cards.Count == before.Length - 1);
            await LayoutAsync(page);
            Require(writes == 1 && reads == count && page.ViewModel.Cards.SequenceEqual(before.Where(card => card != removed)),
                $"删除重读分页或重建了未删除卡片：writes={writes}，reads={count}→{reads}，rows={before.Length}→{page.ViewModel.Cards.Count}，retained={page.ViewModel.Cards.SequenceEqual(before.Where(card => card != removed))}，offset={offset:0}→{scroll.VerticalOffset:0}，extent={scroll.ExtentHeight:0}，viewport={scroll.ViewportHeight:0}");
            Require(Math.Abs(scroll.VerticalOffset - offset) <= 1, $"删除跳动：{offset} → {scroll.VerticalOffset}");
            await SaveReturnFrameAsync(page, "delete-after.png");
            await SaveProbeScreenAsync("delete-after-screen.png");
            await page.ViewModel.LoadUntilAsync(99);
            Require(page.ViewModel.Cards.Select(card => card.Item.Id).Distinct().Count() == page.ViewModel.Cards.Count,
                "删除后继续分页重复条目");
            Require(page.ViewModel.Cards.Select(card => card.Item.Id).SequenceEqual(items.Take(page.ViewModel.Cards.Count).Select(item => item.Id)),
                "删除后分页漏项");
        }
        finally
        {
            page?.Release();
            page?.ViewModel.Dispose();
            _root.Children.Remove(frame);
            ResizeInspect(1420, 980);
        }
    }

    private async Task DeletePagingRaceAsync()
    {
        // 删除后搜索从头补足至少一个浏览批次。服务器每次只给 20 项时，要连续取两页。
        await CheckDeletePagingAsync(LibraryBrowse.ChunkSize, [0]);
        await CheckDeletePagingAsync(20, [0, 20]);
    }

    private async Task CheckDeletePagingAsync(int pageSize, int[] refreshOffsets)
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        using var vm = fixture.Library();
        var items = Enumerable.Range(0, 60).Select(index => new EmbyItem
        { Id = "race-" + index, Name = $"影片 {index:000}", Type = EmbyItemType.Movie }).ToList();
        var pending = Pending<HttpResponseMessage>();
        var requested = Pending<bool>();
        var offsets = new ConcurrentQueue<int>();
        fixture.Transport.Reply = (request, _) =>
        {
            var offset = int.Parse(Query(request, "StartIndex") ?? "0");
            offsets.Enqueue(offset);
            if (offset == pageSize && requested.TrySetResult(true)) return pending.Task;
            return Task.FromResult(Json(new { Items = items.Skip(offset).Take(pageSize).ToArray(), TotalRecordCount = items.Count }));
        };
        await vm.ReloadAsync();
        var before = vm.Cards.ToArray();
        Require(before.Length == pageSize, $"删除前首页应有 {pageSize} 项，实际 {before.Length}");
        var stalePage = items.Skip(pageSize).Take(pageSize).ToArray();
        vm.LoadMore();
        try
        {
            await UntilAsync(() => requested.Task.IsCompleted || !vm.Busy);
            Require(vm.Busy && requested.Task.IsCompleted && offsets.SequenceEqual([0, pageSize]),
                $"未挂起删除前的第二页，页长 {pageSize}，请求偏移 {string.Join(',', offsets)}");
            items.RemoveAt(5);
            Require(await vm.RemoveAsync(before[5], vm.QueryToken), "删除未移除当前卡片");
            var refreshed = vm.Cards.ToArray();
            var expected = pageSize * refreshOffsets.Length;
            Require(offsets.Skip(2).SequenceEqual(refreshOffsets) && refreshed.Length == expected
                && refreshed.Select(card => card.Item.Id).SequenceEqual(items.Take(expected).Select(item => item.Id)),
                $"删除后应补至 {expected} 项，实际 {refreshed.Length}，请求偏移 {string.Join(',', offsets)}");
            Require(refreshed.Take(before.Length - 1).SequenceEqual(before.Where(card => card != before[5])),
                $"删除后重建或错排了保留卡片，页长 {pageSize}");
            pending.SetResult(Json(new { Items = stalePage, TotalRecordCount = 60 }));
            await SettleAsync();
            var total = Get<int>(vm, "_total");
            Require(!vm.Busy && vm.HasMore && vm.Cards.SequenceEqual(refreshed) && total == items.Count,
                $"旧分页回填，页长 {pageSize}，卡片 {expected}→{vm.Cards.Count}，总数 {total}，忙碌 {vm.Busy}");
            Require(await vm.LoadUntilAsync(items.Count - 1) == items.Count - 1
                && vm.Cards.Select(card => card.Item.Id).SequenceEqual(items.Select(item => item.Id)),
                $"删除后继续翻页漏项或重复，页长 {pageSize}，请求偏移 {string.Join(',', offsets)}");
        }
        finally { pending.TrySetCanceled(); }
        var oldToken = vm.QueryToken;
        fixture.Transport.Reply = (_, _) => Task.FromResult(Items(pageSize, 60, "new"));
        await vm.SearchAsync("new");
        var current = vm.Cards.ToArray();
        Require(current.Length == pageSize && current[0].Item.Id == "new0", $"未切换到新查询，页长 {pageSize}");
        Require(!await vm.RemoveAsync(before[0], oldToken) && !await vm.RemoveAsync(current[0], oldToken)
            && vm.Cards.SequenceEqual(current), $"旧菜单删除了新查询的卡片，页长 {pageSize}");
    }

    private async Task DeleteContainerAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        using var vm = new LibraryViewModel();
        vm.Attach(LibraryRequest.Favorites(fixture.Services), fixture.Actions, fixture.SettingsService,
            fixture.Session, fixture.Images, fixture.Capabilities);
        var series = Series();
        var season = Season("a");
        var episode = Episode("a");
        var kept = new EmbyItem { Id = "kept", Name = "保留的影片", Type = EmbyItemType.Movie };
        fixture.Transport.Reply = (_, _) => Task.FromResult(Json(new { Items = new[] { series, season, episode, kept }, TotalRecordCount = 4 }));
        await vm.ReloadAsync();
        var original = vm.Cards.Last();
        fixture.Transport.Reply = (_, _) => Task.FromResult(Json(new { Items = new[] { kept }, TotalRecordCount = 1 }));
        Require(await vm.RemoveAsync(vm.Cards[0], vm.QueryToken) && vm.Cards.Count == 1
            && ReferenceEquals(vm.Cards[0], original) && !vm.HasMore, "整剧删除残留后代或重建了保留卡片");

        var waiting = Pending<HttpResponseMessage>();
        fixture.Transport.Reply = (_, _) => waiting.Task;
        var reload = vm.ReloadAsync();
        Require(vm.Busy && vm.Cards.Count == 1, "未进入保留旧卡片的新查询");
        fixture.Transport.Reply = (_, _) => Task.FromResult(Items(2, 2, "new-order"));
        Require(await vm.RemoveAsync(original, vm.QueryToken), "查询切换中的删除未重新读取新查询");
        waiting.SetResult(Items(1, 1, "stale"));
        await reload;
        Require(vm.Cards.Count == 2 && vm.Cards.All(card => card.Item.Id.StartsWith("new-order", StringComparison.Ordinal)),
            "查询切换中删除混入旧排序");

        fixture.Transport.Reply = (_, _) => Task.FromResult(Json(new { Items = new[] { series, season, episode, kept }, TotalRecordCount = 4 }));
        await vm.ReloadAsync();
        var delayed = Pending<HttpResponseMessage>();
        fixture.Transport.Reply = (_, _) => delayed.Task;
        var removingSeries = vm.RemoveAsync(vm.Cards[0], vm.QueryToken);
        fixture.Transport.Reply = (_, _) => Task.FromResult(Items(0, 0));
        Require(await vm.RemoveAsync(vm.Cards.Last(), vm.QueryToken), "第二次删除未重读在途容器变更");
        delayed.SetResult(Json(new { Items = new[] { kept }, TotalRecordCount = 1 }));
        await removingSeries;
        Require(vm.Cards.Count == 0 && !vm.HasMore, "交错删除取消重读后留下已删除后代");
    }

    private async Task DeleteDetailCardAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        using var vm = fixture.Detail();
        fixture.Transport.Reply = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/Similar", StringComparison.Ordinal)
            ? Task.FromResult(Items(20, 20, "similar")) : Task.FromResult(FakeTransport.Standard(request));
        await vm.ReloadAsync();
        var seasons = vm.SeasonShelf!.Cards.ToArray();
        var similar = vm.SimilarShelf!.Cards.ToArray();
        var episodes = vm.EpisodeShelf!.Cards.ToArray();
        await vm.RemoveAsync(similar[10]);
        Require(vm.SimilarShelf.Cards.SequenceEqual(similar.Where(card => card != similar[10]))
            && vm.SeasonShelf.Cards.SequenceEqual(seasons) && vm.EpisodeShelf.Cards.SequenceEqual(episodes),
            "详情页删除更多类似重建其他货架");
        await vm.RemoveAsync(episodes[0]);
        Require(vm.Episodes.Count == 0 && vm.EpisodeShelf.Cards.Count == 0 && vm.PlayTarget is null,
            "删除当前播放目标后保留了无效单集");
        Require(vm.SeasonShelf.Cards.SequenceEqual(seasons), "删除单集重建全部剧季");

        var next = Episode("a");
        next.Id = "ep-next";
        using var episodePage = new DetailViewModel();
        episodePage.Attach(DetailRequest.For(fixture.Services, Episode("a")), fixture.Actions, fixture.SettingsService,
            fixture.Session, fixture.Images);
        fixture.Transport.Reply = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/Episodes", StringComparison.Ordinal)
            ? Task.FromResult(Json(new { Items = new[] { Episode("a"), next } })) : Task.FromResult(FakeTransport.Standard(request));
        await episodePage.ReloadAsync();
        await episodePage.RemoveAsync(episodePage.EpisodeShelf!.Cards[0]);
        Require(episodePage.PlayTarget is null && episodePage.CurrentItem is null && episodePage.TitleLink is null
            && episodePage.EpisodeShelf!.Cards.Count == 0 && episodePage.NoticeMessage?.Contains("已从服务器移除", StringComparison.Ordinal) == true,
            "删除当前单集仍保留主体、播放目标、标题操作或旧货架");

        using var targetPage = fixture.Detail();
        fixture.Transport.Reply = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/Episodes", StringComparison.Ordinal)
            ? Task.FromResult(Json(new { Items = new[] { Episode("a"), next } }))
            : request.RequestUri.AbsolutePath.EndsWith("/Similar", StringComparison.Ordinal) ? Task.FromResult(Items(3, 3))
            : Task.FromResult(FakeTransport.Standard(request));
        await targetPage.ReloadAsync();
        var targetReply = Pending<HttpResponseMessage>();
        fixture.Transport.Reply = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/Items/ep-next", StringComparison.Ordinal)
            ? targetReply.Task : Task.FromResult(FakeTransport.Standard(request));
        var selecting = targetPage.RemoveAsync(targetPage.EpisodeShelf!.Cards[0]);
        await targetPage.RemoveAsync(targetPage.SimilarShelf!.Cards[0]);
        targetReply.SetResult(Json(next));
        await selecting;
        Require(targetPage.PlayTarget?.Id == next.Id, "删除推荐撤销了正在补选的播放目标");

        using var loadingPage = fixture.Detail();
        var seasonsReply = Pending<HttpResponseMessage>();
        fixture.Transport.Reply = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/Seasons", StringComparison.Ordinal)
            ? seasonsReply.Task : request.RequestUri.AbsolutePath.EndsWith("/Similar", StringComparison.Ordinal)
                ? Task.FromResult(Items(3, 3)) : Task.FromResult(FakeTransport.Standard(request));
        var loading = loadingPage.ReloadAsync();
        await UntilAsync(() => loadingPage.SimilarShelf!.Cards.Count > 0);
        await loadingPage.RemoveAsync(loadingPage.SimilarShelf!.Cards[0]);
        Require(loadingPage.Busy, "删除推荐提前结束首屏加载");
        seasonsReply.SetResult(Json(new { Items = new[] { Season("a") } }));
        await loading;
        Require(loadingPage.Episodes.Count > 0 && loadingPage.PlayTarget is not null, "删除推荐丢失首屏剧季及播放目标");
    }
}
