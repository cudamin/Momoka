using CommunityToolkit.WinUI.Controls;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static MoviePilotService ConfigureMoviePilot(Fixture fixture)
    {
        fixture.Settings.MoviePilot.Enabled = true;
        fixture.Settings.MoviePilot.Url = "https://moviepilot.invalid:3001";
        fixture.Settings.MoviePilot.Username = "fixture";
        new MoviePilotCredentials(PassthroughSecretProtector.Instance).SetPassword(fixture.Settings.MoviePilot, "fixture");
        return (MoviePilotService)fixture.Services.GetService(typeof(MoviePilotService))!;
    }

    private static async Task<MoviePilotService> ConnectMoviePilotAsync(Fixture fixture)
    {
        var service = ConfigureMoviePilot(fixture);
        Require(await service.RefreshAvailabilityAsync(), "假 MoviePilot 连接失败");
        return service;
    }

    private async Task MoviePilotAvailabilityAsync()
    {
        var mp = new SearchProbeServer();
        using var fixture = await CreateFixture(mp).SelectDefaultAsync();
        fixture.Settings.MoviePilot.Enabled = true;
        fixture.Settings.MoviePilot.LastConnected = DateTimeOffset.Now;
        var service = (MoviePilotService)fixture.Services.GetService(typeof(MoviePilotService))!;
        await WithProbeFrameAsync(async frame =>
        {
            var page = NavigateLibrary(frame, LibraryRequest.Search(fixture.Services));
            await LayoutAsync(page);
            var tabs = Get<Segmented>(page, "SourceTabs");
            RequireSearchSourceLayout(page, 0);
            await SelectSearchSourceAsync(tabs, 1);
            await LayoutAsync(page);
            var unavailable = Get<StackPanel>(page, "SearchUnavailableSurface");
            Require(unavailable.Visibility == Visibility.Visible, "未连接时没有恢复说明");
            var unavailableSearches = Searches(mp.Paths);
            await page.SubmitSearchAsync("不可用搜索");
            Require(Searches(mp.Paths) == unavailableSearches && tabs.SelectedIndex == 1,
                "未连接时仍发搜索或偷偷改回媒体库");
            await SaveProbeScreenAsync("moviepilot-unverified.png");
            await ConnectMoviePilotAsync(fixture);
            await UntilAsync(() => tabs.SelectedIndex == 1 && page.MoviePilotPanel is { Visibility: Visibility.Visible });
            mp.Offline = true;
            Require(!await service.RefreshAvailabilityAsync(), "断线仍被视为可用");
            await UntilAsync(() => tabs.Visibility == Visibility.Visible && tabs.SelectedIndex == 1
                && unavailable.Visibility == Visibility.Visible);
            Require(page.MoviePilotPanel is { Visibility: Visibility.Collapsed }
                && Get<Grid>(page, "EmbyContent").Visibility == Visibility.Collapsed
                && unavailable.Visibility == Visibility.Visible, "断线后没有保留来源并显示恢复说明");
            unavailableSearches = Searches(mp.Paths);
            await page.SubmitSearchAsync("断线后不可用搜索");
            Require(Searches(mp.Paths) == unavailableSearches && tabs.SelectedIndex == 1, "断线后仍在搜索或切换了来源");
            await SaveProbeScreenAsync("moviepilot-offline.png");
            mp.Offline = false;
            Require(await service.RefreshAvailabilityAsync(), "恢复后仍不可用");
            await UntilAsync(() => tabs.Visibility == Visibility.Visible && tabs.SelectedIndex == 1
                && page.MoviePilotPanel is { Visibility: Visibility.Visible } && unavailable.Visibility == Visibility.Collapsed);
            await SaveProbeScreenAsync("moviepilot-connected.png");
            await SelectSearchSourceAsync(tabs, 2);
            var versions = page.MoviePilotResources;
            if (versions is null) throw new InvalidOperationException("MP 资源来源没有创建面板");
            var picker = Get<MoviePilotSitePicker>(page, "SearchSitePicker");
            var beforeClose = Searches(mp.Paths);
            var opening = page.SubmitSearchAsync("站点选择期间关闭服务");
            await UntilAsync(() => picker.CurrentDialog is not null);
            fixture.Settings.MoviePilot.Enabled = false;
            await UntilAsync(() => tabs.Visibility == Visibility.Collapsed && tabs.SelectedIndex == 0
                && Get<Grid>(page, "EmbyContent").Visibility == Visibility.Visible && unavailable.Visibility == Visibility.Collapsed);
            Require(page.MoviePilotResources is null || page.MoviePilotResources.Visibility == Visibility.Collapsed,
                "关闭设置后资源面板没有收起");
            await UntilAsync(() => picker.CurrentDialog is null);
            await opening;
            Require(Searches(mp.Paths) == beforeClose, "关闭 MoviePilot 后旧站点弹窗仍发出查询");
            await LayoutAsync(page);
            RequireSearchSourceLayout(page, 0, enabled: false);
            await SaveProbeScreenAsync("moviepilot-disabled-screen.png");
            fixture.Settings.MoviePilot.Enabled = true;
            await UntilAsync(() => tabs.Visibility == Visibility.Visible);
            await LayoutAsync(page);
            RequireSearchSourceLayout(page, 0);
            await SelectSearchSourceAsync(tabs, 2);
            await UntilAsync(() => unavailable.Visibility == Visibility.Visible);
            Require(Searches(mp.Paths) == beforeClose, "重新开启但未验证时复用了旧连接");
        });
    }

    private async Task MoviePilotMenusAsync()
    {
        using var fixture = await CreateFixture(new SubscriptionProbeServer()).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        var anchor = new Button { Content = "离线菜单验证", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        _root.Children.Add(shell);
        _root.Children.Add(anchor);
        var subscriptions = new MoviePilotSubscriptionsViewModel();
        MenuFlyout? subscriptionMenu = null;
        var topMost = _window!.TopMost;
        try
        {
            // 在原生浮层显示之前置顶，否则拍屏时临时抬高宿主会遮住已打开的菜单。
            _window.TopMost = true;
            await LayoutAtClientSizeAsync(_root, 1120, 940);
            await LayoutAsync(anchor);
            var card = new CardItem(Series(), fixture.Images, 170);
            var connected = ItemCommands.Show(fixture.Session, shell, anchor, card, null);
            await UntilAsync(() => MenuItems().Any(item => item.Tag is ItemCommand.MoviePilotVersions));
            await LayoutAsync(anchor);
            RequirePosterMenu(inFrame: true);
            await SaveProbeScreenAsync("moviepilot-menu-connected.png", OpenMenuPopup());
            Require(connected.IsOpen, "连接态菜单拍屏时已关闭");
            RequirePosterMenu(inFrame: true);
            fixture.Settings.MoviePilot.Enabled = false;
            await UntilAsync(() => MenuItems().Length == 0);
            Require(ItemCommands.Build(fixture.Session, shell, anchor, card).Items
                .All(item => item.Tag is not (ItemCommand.MoviePilotVersions or ItemCommand.MoviePilotReorganizeMenu)), "关闭后菜单仍有 MP 入口");

            fixture.Settings.MoviePilot.Enabled = true;
            Require(await service.RefreshAvailabilityAsync(), "菜单恢复前连接失败");
            var person = new CardItem(new EmbyItem { Id = "person", Name = "离线演员", Type = EmbyItemType.Person }, fixture.Images, 170);
            ItemCommands.Show(fixture.Session, shell, anchor, person, null);
            await UntilAsync(() => MenuItems().Length > 0);
            fixture.Settings.MoviePilot.Enabled = false;
            await SettleAsync();
            Require(MenuItems().Length > 0, "MP 关闭误关普通 Emby 菜单");
            CloseMenus();

            fixture.Settings.MoviePilot.Enabled = true;
            Require(await service.RefreshAvailabilityAsync(), "订阅菜单恢复前连接失败");
            anchor.VerticalAlignment = VerticalAlignment.Center;
            await LayoutAsync(anchor);
            subscriptions.Attach(service);
            await subscriptions.ReloadAsync();
            // 文件统计使用独立弹窗，电影也有有效落点；社区分享仅适用于电视剧。
            subscriptionMenu = MoviePilotSubscriptionMenu.Create(anchor, subscriptions, subscriptions.Movies[0], () => { }, service);
            subscriptionMenu.ShowAtMenuAnchor(anchor);
            await UntilAsync(() => MenuItems().Length > 0);
            Require(MenuItems().Select(item => item.Text).SequenceEqual(new[] { "编辑", "搜索", "暂停", "重置", "订阅活动", "媒体详情", "文件统计", "执行日志", "取消订阅" }),
                "电影订阅菜单动作或顺序不对：" + string.Join("、", MenuItems().Select(item => item.Text)));
            subscriptionMenu.Hide();
            await UntilAsync(() => MenuItems().Length == 0);
            subscriptionMenu = MoviePilotSubscriptionMenu.Create(anchor, subscriptions, subscriptions.Series[0], () => { }, service);
            subscriptionMenu.ShowAtMenuAnchor(anchor);
            await UntilAsync(() => MenuItems().Length > 0);
            Require(MenuItems().Select(item => item.Text).SequenceEqual(new[] { "编辑", "搜索", "暂停", "重置", "分享", "订阅活动", "媒体详情", "文件统计", "执行日志", "取消订阅" }), "电视剧订阅菜单动作或顺序不对："
                + string.Join("、", MenuItems().Select(item => item.Text)));
            await LayoutAsync(anchor);
            RequirePosterMenu(inFrame: true, expectDetail: true);
            await SaveProbeScreenAsync("mp-home-subscription-menu.png", OpenMenuPopup());
            Require(subscriptionMenu.IsOpen, "订阅菜单拍屏时已关闭");
            RequirePosterMenu(inFrame: true, expectDetail: true);
            fixture.Settings.MoviePilot.Enabled = false;
            await UntilAsync(() => MenuItems().Length == 0);
            await SaveProbeScreenAsync("moviepilot-menus-dismissed.png");
        }
        finally
        {
            _window.TopMost = topMost;
            subscriptionMenu?.Hide();
            CloseMenus();
            subscriptions.Cancel();
            Call(shell, "StopMoviePilotMonitoring");
            Call(shell, "ReleaseContent");
            shell.SignInRoot.Detach();
            _root.Children.Remove(anchor);
            _root.Children.Remove(shell);
        }

        MenuFlyoutItem[] MenuItems() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>().ToArray();

        void CloseMenus()
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .Where(popup => Descendants(popup.Child).OfType<MenuFlyoutPresenter>().Any()).ToArray()) popup.IsOpen = false;
        }
    }

    /// <summary>
    /// 2026-10-30 用户报：刚打开应用时「更多」里少几条（媒体管理、智能整理），过几秒菜单自己收起，再开才有。
    /// 根子是 MoviePilot 连接与账号能力分两趟探测，而菜单原先只在已经带着 MP 行时才听通知、且能力一到就整张收起。
    /// 这条把两趟探测的先后摆开：MP 未连上时开菜单 → 连接到达 → 管理能力到达，菜单要留在原地补齐；真掉线仍收起。
    /// </summary>
    private async Task MoviePilotMenuFillAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var shell = fixture.Actions;
        var anchor = new Button { Content = "更多菜单能力补齐", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _root.Children.Add(anchor);
        var topMost = _window!.TopMost;
        try
        {
            // 先置顶再开菜单：截图抬高宿主那一下会把已经打开的原生浮层压掉（见媒体管理那条）。
            _window.TopMost = true;
            await LayoutAsync(anchor);
            var card = new CardItem(Series(), fixture.Images, 170);
            ItemCommands.Show(fixture.Session, shell, anchor, card, null);
            await UntilAsync(() => MenuItems().Length > 0);
            Require(!Has(ItemCommand.MoviePilotVersions), "MoviePilot 未连接时菜单仍摆出搜索版本");

            // 第一趟探测回来了：连接可用，账号的媒体管理能力还没读到。
            shell.MoviePilotEnabled = true;
            shell.RaiseMoviePilotAvailabilityChanged();
            await UntilAsync(() => Has(ItemCommand.MoviePilotVersions));
            Require(MenuItems().Length > 0, "连接到达时把整张菜单收掉了");
            Require(!Has(ItemCommand.MoviePilotMediaManagement), "媒体管理能力未确认就摆出入口");

            // 第二趟：媒体管理与智能整理。排完等一拍再读：换行若把浮层带走，那一瞬的读数看不出来。
            shell.MoviePilotMediaManagementEnabled = true;
            shell.MoviePilotSmartReorganizeEnabled = true;
            shell.RaiseMoviePilotAvailabilityChanged();
            await UntilAsync(() => Has(ItemCommand.MoviePilotMediaManagement));
            await Task.Delay(350);
            Require(MenuItems().Length > 0, "管理能力到达时把整张菜单收掉了");
            Require(Submenu(ItemCommand.MoviePilotReorganizeMenu)?.Items.OfType<MenuFlyoutItem>()
                .Any(row => row.Tag is ItemCommand.MoviePilotSmartReorganize) == true, "「重新整理」里没有补上智能整理");
            await SaveProbeScreenAsync("moviepilot-menu-filled.png", OpenMenuPopup());

            // 真掉线：那几行点下去只会失败，整张收掉。
            shell.MoviePilotEnabled = false;
            shell.MoviePilotMediaManagementEnabled = false;
            shell.MoviePilotSmartReorganizeEnabled = false;
            shell.RaiseMoviePilotAvailabilityChanged();
            await UntilAsync(() => MenuItems().Length == 0);
        }
        finally
        {
            _window.TopMost = topMost;
            CloseMenus();
            _root.Children.Remove(anchor);
        }

        MenuFlyoutItem[] MenuItems() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>().ToArray();
        bool Has(ItemCommand command) => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child))
            .Any(node => node is MenuFlyoutItemBase item && item.Tag is ItemCommand value && value == command);
        MenuFlyoutSubItem? Submenu(ItemCommand command) => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutSubItem>()
            .FirstOrDefault(row => row.Tag is ItemCommand value && value == command);
        void CloseMenus()
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .Where(popup => Descendants(popup.Child).OfType<MenuFlyoutPresenter>().Any()).ToArray()) popup.IsOpen = false;
        }
    }

    private async Task MoviePilotUnavailableNavigationAsync()
    {
        var mp = new SubscriptionProbeServer { Poster = await FixtureImageAsync() };
        using var fixture = await CreateFixture(mp).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First();
        var shell = AddProbeShell(fixture);
        try
        {
            await (Task)Call(shell, "EnterShellAsync")!;
            await LayoutAsync(shell);
            shell.GoTo("home");
            await WaitAsync("主页加载", () => shell.ActiveContentReady);
            Call(shell, "OpenSubscription", subscription);
            shell.GoTo("home");
            fixture.Settings.MoviePilot.Enabled = false;
            await WaitAsync("清理返回历史", () => shell.Pages.BackStack.All(entry => entry.SourcePageType != typeof(MoviePilotSubscriptionPage)));
            Call(shell, "GoBack");
            Require(shell.Pages.Content is not MoviePilotSubscriptionPage, "返回复活了不可用订阅页");

            fixture.Settings.MoviePilot.Enabled = true;
            await service.RefreshAvailabilityAsync();
            Call(shell, "OpenSubscription", subscription);
            Call(shell, "GoBack");
            fixture.Settings.MoviePilot.Enabled = false;
            await WaitAsync("清理前进历史", () => shell.Pages.ForwardStack.All(entry => entry.SourcePageType != typeof(MoviePilotSubscriptionPage)));
            Call(shell, "GoForward");
            Require(shell.Pages.Content is not MoviePilotSubscriptionPage, "前进复活了不可用订阅页");

            fixture.Settings.MoviePilot.Enabled = true;
            await service.RefreshAvailabilityAsync();
            Call(shell, "OpenSubscription", subscription);
            var page = (MoviePilotSubscriptionPage)shell.Pages.Content;
            await WaitAsync("订阅详情加载", () => page.ViewModel.IsReady);
            await LayoutAsync(page);
            var asking = ConfirmDialog.For(page, dialog => MoviePilotDialog.ShowAsync(dialog, service))("暂停订阅", "离线测试", "暂停");
            await WaitAsync("操作弹窗打开", DialogOpen);
            fixture.Settings.MoviePilot.Enabled = false;
            Require(!await asking, "关闭设置后确认框仍接受操作");
            await WaitAsync("退出订阅详情", () => shell.Pages.Content is not MoviePilotSubscriptionPage);
            await WaitAsync("操作弹窗关闭", () => !DialogOpen());

            fixture.Settings.MoviePilot.Enabled = true;
            await service.RefreshAvailabilityAsync();
            Call(shell, "OpenSubscription", subscription);
            page = (MoviePilotSubscriptionPage)shell.Pages.Content;
            await WaitAsync("订阅详情加载", () => page.ViewModel.IsReady);
            await LayoutAsync(page);
            var editing = MoviePilotSubscriptionEditor.ShowAsync(page, subscription, service);
            await WaitAsync("操作弹窗打开", DialogOpen);
            fixture.Settings.MoviePilot.Enabled = false;
            Require(await editing is null, "关闭设置后编辑框仍返回改动");
            Require(mp.Writes.Count == 0, "关闭弹窗时提交了写请求");
            await WaitAsync("操作弹窗关闭", () => !DialogOpen());
            await SaveProbeScreenAsync("moviepilot-dialogs-dismissed.png");
        }
        finally
        {
            // 断言失败也必须关掉弹窗，避免下一条用例被 WinUI 的单弹窗限制连带阻塞。
            foreach (var dialog in OpenDialogs()) dialog.Hide();
            fixture.Settings.MoviePilot.Enabled = false;
            Call(shell, "StopMoviePilotMonitoring");
            RemoveProbeShell(shell);
        }

        async Task WaitAsync(string stage, Func<bool> ready)
        {
            try { await UntilAsync(ready); }
            catch (TimeoutException error)
            {
                throw new InvalidOperationException($"{stage}超时；连接可用={service.Available}，页面={shell.Pages.Content?.GetType().Name}", error);
            }
        }

        IEnumerable<ContentDialog> OpenDialogs() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>().Distinct().ToArray();

        bool DialogOpen() => OpenDialogs().Any();
    }
}
