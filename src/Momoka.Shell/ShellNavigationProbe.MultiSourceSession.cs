using System.Diagnostics;
using System.Net;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MultiSourceSignInAsync()
    {
        using var fixture = CreateFixture();
        var artwork = await FixtureImageAsync(400, 600);
        fixture.Transport.Reply = HomeSettingsReplies(HomeSettingsMovie("signin-return"), () => artwork,
            [ProbeLibrary("movies", "电影", poster: "poster")]);
        await fixture.SelectAsync();
        var server = fixture.Session.Server!;
        var original = fixture.Session.Capture();
        var offline = new AccountProfile { Username = "待登录的另一个账号", UserId = "offline-user" };
        server.Accounts.Add(offline);
        var shell = AddProbeShell(fixture);
        try
        {
            await LayoutAsync(shell);
            await (Task)Call(shell, "EnterShellAsync")!;
            await UntilAsync(() => shell.ActiveContentReady);

            Require(shell.AccountMenuIdentity == "1 个账号在线",
                $"聚合账号菜单顶部不是在线数量：{shell.AccountMenuIdentity}");
            Require(Get<ToggleSwitch>(shell, "AggregateModeItem").IsOn, "聚合开关未同步当前模式");
            fixture.Settings.AggregateMode = false;
            shell.RefreshAccountMenus();
            Require(!Get<ToggleSwitch>(shell, "AggregateModeItem").IsOn, "关闭聚合后开关未更新");
            Require(shell.AccountMenuIdentity == "离线服务器 · user", "关闭聚合后菜单没有恢复当前身份");
            fixture.Settings.AggregateMode = true;
            shell.RefreshAccountMenus();

            await shell.SwitchProfileAsync(server, offline);
            Require(shell.SignInVisible && shell.SignInRoot.ViewModel.Username == offline.Username
                && shell.SignInRoot.ViewModel.Password.Length == 0,
                "登录指定离线账号时错误回填了默认账号或其保存密码");
            Require(original.IsAvailable && fixture.Session.Sources.Count == 1,
                "打开另一个账号的登录表单不应退出已在线账号");

            // 登录卡可见时拨设置页的聚合模式：绑定的按钮文案当场更新，但草稿不被 Prepare 清空。
            var vm = shell.SignInRoot.ViewModel;
            vm.Password = "offline-unsaved-draft";
            var textChanges = 0;
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.SignInText)) textChanges++; };
            using var serversVm = new ViewModels.ServersViewModel();
            serversVm.Attach(fixture.Actions, fixture.SettingsService, fixture.Session);
            await serversVm.ReloadAsync();
            serversVm.AggregateMode = false;
            await UntilAsync(() => textChanges > 0 && vm.SignInText == "登录并切换");
            Require(vm.Password == "offline-unsaved-draft" && vm.Username == offline.Username,
                "模式刷新清空了登录草稿");
            var textBefore = textChanges;
            serversVm.AggregateMode = true;
            await UntilAsync(() => textChanges > textBefore && vm.SignInText == "登录并添加");
            var loginButton = Descendants(shell.SignInRoot).OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, vm.SignInCommand));
            Require((string)loginButton.Content == "登录并添加", "登录按钮绑定没有跟上模式文案");

            shell.OpenSignIn(server, newAccount: true);
            await LayoutAsync(shell);
            Require(shell.SignInRoot.ViewModel.Username.Length == 0 && shell.SignInRoot.ViewModel.Password.Length == 0,
                "添加账号仍预填已有账号的用户名或密码");
            // 2026-12-11 用户令：登录页左上角不显示主页、设置、搜索；已登录的「添加账号」只留一颗大号返回。
            var home = Get<Button>(shell, "HomeButton");
            var settings = Get<Button>(shell, "SettingsButton");
            var search = Get<Button>(shell, "SearchButton");
            var returnButton = Get<Button>(shell, "SignInReturnButton");
            Require(home.Visibility == Visibility.Collapsed && settings.Visibility == Visibility.Collapsed
                && search.Visibility == Visibility.Collapsed,
                $"登录页仍显示左上角浏览入口：主页 {home.Visibility}、设置 {settings.Visibility}、搜索 {search.Visibility}");
            Require(returnButton.Visibility == Visibility.Visible && returnButton.IsEnabled
                && returnButton.ActualWidth >= 48 && returnButton.ActualHeight >= 36,
                $"添加账号时左上角没有大号返回：{returnButton.Visibility}、{returnButton.ActualWidth:0}×{returnButton.ActualHeight:0}");
            await SaveProbeScreenAsync("signin-account-return.png");
            InvokeButton(returnButton);
            await UntilAsync(() => !shell.SignInVisible && shell.CurrentTag == "home" && shell.ActiveContentReady);
            Require(returnButton.Visibility == Visibility.Collapsed && home.Visibility == Visibility.Collapsed,
                "从添加账号返回后仍显示登录卡返回键或重复的标题栏主页键");
            Require(original.IsAvailable && fixture.Session.Sources.Count == 1,
                "取消添加账号时改变了已有来源");

            // 浏览态的主页入口在侧栏，窄窗先通过导航按钮展开抽屉。
            var sidebar = Get<NavigationView>(shell, "Sidebar");
            var sidebarHome = Get<NavigationViewItem>(shell, "SidebarHome");
            if (sidebar.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal && !sidebar.IsPaneOpen)
            {
                var toggle = Get<Button>(shell, "NavToggleButton");
                Require(toggle.IsEnabled && VisibleArea(toggle, shell) > 0, "窄窗返回后无法打开导航");
                InvokeButton(toggle);
            }
            await UntilAsync(() => sidebarHome.IsLoaded && VisibleArea(sidebarHome, shell) > 0);
            Require(sidebarHome.IsEnabled && ReferenceEquals(sidebar.SelectedItem, sidebarHome),
                "从添加账号返回后侧栏主页不可用或没有选中");
            Require(shell.Pages.Content is HomePage { IsReady: true, LoadedCount: > 0 } returned && !returned.ViewModel.NoticeOpen,
                "取消添加账号后没有恢复匿名主页内容或仍有加载错误");
            await SaveProbeScreenAsync("signin-account-back-home.png");
        }
        finally
        {
            shell.Favorites.Dispose();
            RemoveProbeShell(shell);
        }
    }

    private async Task SourceCaptionTransitionsAsync()
    {
        using var fixture = CreateFixture();
        var poster = await FixtureImageAsync(400, 600);
        var backdrop = await FixtureImageAsync(1280, 720);
        fixture.Settings.Ui.ShowHomeBanner = true;
        fixture.Settings.Ui.CarouselCount = HomeCarousel.MinSlots;
        fixture.Settings.Ui.CarouselSeconds = 60;
        fixture.Settings.Ui.HomeLibraryPlacement = HomeLibraryPlacement.BelowCarousel;
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var host = request.RequestUri.Host;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(path.Contains("/Images/Primary", StringComparison.Ordinal) ? poster : backdrop)
                });
            if (path.EndsWith("/Views", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = new[] { AggregateLibrary() }, TotalRecordCount = 1 }));
            if (path.EndsWith("/Items/Latest", StringComparison.Ordinal))
                return Task.FromResult(Json(new[] { AggregateMovie(0, host), AggregateMovie(1, host) }));
            if (path.EndsWith("/Items/Resume", StringComparison.Ordinal))
                return Task.FromResult(AggregatePage(host, "", 0, 2, 2));
            if (path.EndsWith("/Shows/NextUp", StringComparison.Ordinal)) return Task.FromResult(Items(0, 0));
            if (path.EndsWith("/Items/shared-0", StringComparison.Ordinal))
                return Task.FromResult(Json(AggregateMovie(0, host)));
            if (path.EndsWith("/Items", StringComparison.Ordinal))
                return Task.FromResult(AggregatePage(host, Query(request, "SearchTerm") ?? "共享影片", 0, 2, 2));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        await fixture.SelectAsync("a.invalid", "账号甲");
        var server = fixture.Session.Server!;
        server.Name = "家庭库";
        var first = fixture.Session.Capture();
        var secondAccount = new AccountProfile { Username = "账号乙", UserId = "账号乙" };
        server.Accounts.Add(secondAccount);
        Require(fixture.Session.Sources.Count == 1, "未登录的保存账号被算成在线来源");
        var shell = AddProbeShell(fixture);
        try
        {
            await LayoutAtClientSizeAsync(shell, 1280, 1000);
            await (Task)Call(shell, "EnterShellAsync")!;
            var single = await CurrentHomeAsync(1);
            await CheckHomeAsync(single, "single");
            await CheckBrowsingAsync();
            shell.GoTo("home");
            single = await CurrentHomeAsync(1);

            secondAccount.ProtectedAccessToken = PassthroughSecretProtector.Instance.Protect("offline-fixture-token");
            Require(await fixture.Session.TryRestoreAsync(server, secondAccount, CancellationToken.None), "第二个假账号恢复失败");
            await UntilAsync(() => !ReferenceEquals(shell.Pages.Content, single));
            var multiple = await CurrentHomeAsync(2);
            Require(first.IsAvailable && fixture.Session.Sources.Select(source => source.ServerProfileId).Distinct().Count() == 1,
                "同服务器第二账号登录退出了第一账号，或没有形成两个独立来源");
            shell.RefreshAccountMenus();
            Require(Get<TextBlock>(shell, "AccountOnlineItem").Text == "2 个账号在线",
                "多账号时账号菜单没有独立显示在线账号数");
            await CheckHomeAsync(multiple, "same-server-two");
            await CheckBrowsingAsync();
            shell.GoTo("home");
            multiple = await CurrentHomeAsync(2);

            fixture.Session.SignOut(server, secondAccount);
            await UntilAsync(() => !ReferenceEquals(shell.Pages.Content, multiple));
            var remaining = await CurrentHomeAsync(1);
            Require(first.IsAvailable && secondAccount.AutoConnect == false, "退出第二账号改变了原账号或自动恢复偏好");
            await CheckHomeAsync(remaining, "single-restored");
            await CheckBrowsingAsync();
            var remoteServer = new ServerProfile { Name = "外网库", Url = "https://b.invalid/media" };
            var remoteAccount = new AccountProfile
            {
                Username = "账号丙",
                UserId = "账号丙",
                ProtectedAccessToken = PassthroughSecretProtector.Instance.Protect("offline-fixture-token")
            };
            remoteServer.Accounts.Add(remoteAccount);
            fixture.Settings.Servers.Add(remoteServer);
            Require(await fixture.Session.TryRestoreAsync(remoteServer, remoteAccount, CancellationToken.None), "跨服务器假账号恢复失败");
            await UntilAsync(() => !ReferenceEquals(shell.Pages.Content, remaining));
            var crossServer = await CurrentHomeAsync(2);
            Require(MediaVersionDiscovery.HasMultipleServers(fixture.Session.Sources), "跨服务器夹具没有连接两个服务器");
            await CheckHomeAsync(crossServer, "two-servers");
            await CheckBrowsingAsync();
            Require(fixture.Actions.Plays == 0, "来源文字回归意外请求播放");
        }
        finally
        {
            Get<LoadGeneration>(shell, "_identityLoads").Cancel();
            Call(shell, "StopMoviePilotMonitoring");
            Field(shell, "_session", null);
            fixture.Session.Dispose();
            await SettleAsync();
            shell.Favorites.Dispose();
            RemoveProbeShell(shell);
            ResizeInspect(1420, 980);
        }

        async Task<HomePage> CurrentHomeAsync(int accounts)
        {
            try
            {
                await UntilAsync(() => !shell.SignInVisible && shell.CurrentTag == "home"
                    && shell.Pages.Content is HomePage { IsReady: true }
                    && shell.LibraryViews.Count == accounts
                    && Get<string>(shell, "_displayedSources") == (string)Call(shell, "SourcesStamp")!);
            }
            catch (TimeoutException error)
            {
                var home = shell.Pages.Content as HomePage;
                throw new InvalidOperationException($"等待 {accounts} 账号主页失败：page={shell.Pages.Content?.GetType().Name}, "
                    + $"tag={shell.CurrentTag}, ready={home?.IsReady}, signedOut={shell.SignInVisible}, "
                    + $"libraries={shell.LibraryViews.Count}, cards={home?.ViewModel.LibraryShelf?.Cards.Count}, "
                    + $"slides={home?.ViewModel.Slides.Count}, sources={fixture.Session.Sources.Count}, "
                    + $"stamp={Get<string>(shell, "_displayedSources")}, current={(string)Call(shell, "SourcesStamp")!}", error);
            }
            var ready = (HomePage)shell.Pages.Content;
            Require(ready.ViewModel.LibraryShelf?.Cards.Count == accounts,
                $"主页来源卡片数量错误：expected={accounts}, actual={ready.ViewModel.LibraryShelf?.Cards.Count}");
            Require(ready.ViewModel.Slides.Count == Math.Min(accounts * 2, HomeCarousel.MinSlots),
                $"轮播数量与合法张数不符：accounts={accounts}, actual={ready.ViewModel.Slides.Count}");
            return ready;
        }

        async Task CheckHomeAsync(HomePage home, string stage)
        {
            var sources = fixture.Session.Sources.ToArray();
            var libraries = Get<Dictionary<string, LibraryRequest>>(shell, "_libraries").Values.ToArray();
            Require(libraries.Length == sources.Length && libraries.All(library => library.Source is not null
                && library.Title == "电影"), "媒体库导航标题不应显示服务器名称或用户名");
            // 聚合模式（两个及以上在线账号）时侧栏库项写「用户名 · 库名」；单账号时就是库名。
            var sidebarLibraries = Get<NavigationView>(shell, "Sidebar").MenuItems.OfType<NavigationViewItem>()
                .Where(item => item.Tag is string tag && tag.StartsWith("library:", StringComparison.Ordinal)).ToArray();
            Require(sidebarLibraries.Length == libraries.Length && libraries.All(library =>
                    sidebarLibraries.Any(item => item.Tag as string == library.Tag
                        && item.Content as string == SourceCaption.Prefix(library.Title, library.Source, sources.Length > 1))),
                "侧边栏库项没有按账号用户名标来源");
            foreach (var width in new[] { 1280, 760 })
            {
                await LayoutAtClientSizeAsync(home, width, 1000);
                await Task.WhenAll(home.ViewModel.LibraryShelf!.Cards.Select(card => card.EnsurePosterAsync()));
                var banner = Get<HomeBanner>(home, "Banner");
                await UntilAsync(() => banner.Current?.Picture is not null);

                // 字块是从 Opacity 0 用 600 毫秒抬起来的，第二行再晚 70 毫秒（HomeBanner.Rise），而 Show、Apply 和
                // OnLoaded 都会重新起一遍 —— 账号退出后主页重建时，一次晚到的幻灯片重设可能正好落进这段窗口，所以
                // 定死的 1 秒证明不了动画已经收尾。这里改成盯着两行字的透明度直到落定，等的时候让钟和动画照常跑；
                // 上限 5 秒够正常一轮加一次迟到的重放，超时仍按失败处理：截图不得在淡入时拍摄，不能靠等得更久或
                // 放宽阈值来兑现。
                var titleRow = Get<FrameworkElement>(banner, "TitleRow");
                var captionRow = Get<FrameworkElement>(banner, "CaptionRow");
                var limit = TimeSpan.FromSeconds(5);
                var waited = Stopwatch.StartNew();
                while (titleRow.Opacity <= 0.99 || captionRow.Opacity <= 0.99)
                {
                    if (waited.Elapsed >= limit)
                    {
                        var index = Get<int>(banner, "_index");
                        throw new InvalidOperationException(
                            $"首页截图不能在轮播文字仍然淡入时拍摄：阶段 {stage}、宽 {width}，等满 {limit.TotalSeconds:0} 秒仍未落定"
                            + $"（TitleRow {titleRow.Opacity:0.000}、CaptionRow {captionRow.Opacity:0.000}，"
                            + $"当前第 {index + 1}/{home.ViewModel.Slides.Count} 张「{banner.Current?.Title}」）");
                    }

                    await Task.Delay(25);
                }
                AssertAggregateLabels(home, sources);
                await SaveProbeScreenAsync($"aggregate-home-{stage}-{width}-screen.png");

                // 多账号时再往下滚一屏：媒体库卡片名称和「最近添加」货架标题的账号用户名前缀要留下实屏证据。
                if (sources.Length > 1 && width == 1280)
                {
                    var scroller = Get<ScrollView>(home, "Scroller");
                    scroller.ScrollTo(0, 620, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
                    await LayoutAsync(home);
                    await Task.Delay(200);
                    await SaveProbeScreenAsync($"aggregate-home-{stage}-{width}-labels-screen.png");
                    scroller.ScrollTo(0, 0, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
                    await LayoutAsync(home);
                }
            }
        }

        async Task CheckBrowsingAsync()
        {
            shell.OpenSearch();
            await UntilAsync(() => shell.Pages.Content is LibraryPage);
            var search = (LibraryPage)shell.Pages.Content;
            await search.ViewModel.SearchAsync("共享影片");
            await LayoutAsync(search);
            var sources = fixture.Session.Sources.ToArray();
            AssertAggregateLabels(search, sources);
            foreach (var source in sources)
                search.ViewModel.RememberSearch(search.ViewModel.Cards.First(card => card.Scope?.Key == source.Key).Item);
            await search.ViewModel.SearchAsync("");
            Require(search.ViewModel.RecentSearches.Count == sources.Length
                && search.ViewModel.RecentSearches.All(row => row.TypeLabel == "电影"),
                "最近搜索不应追加服务器名称或用户名");
            shell.GoTo("home");
            await CurrentHomeAsync(sources.Length);
            foreach (var source in sources)
            {
                Require(shell.TryOpenLibrary("shared-library", source), "媒体库导航没有保留来源");
                await UntilAsync(() => shell.Pages.Content is LibraryPage { IsReady: true });
                var library = (LibraryPage)shell.Pages.Content;
                await LayoutAsync(library);
                Require(library.ViewModel.Cards.All(card => card.Scope?.Key == source.Key), "媒体库内容路由到了另一账号");
                AssertAggregateLabels(library, source);
                var selected = library.ViewModel.Cards[0].Item;
                shell.OpenDetail(DetailRequest.For(fixture.Services, selected));
                await UntilAsync(() => shell.Pages.Content is DetailPage { IsReady: true });
                var detail = (DetailPage)shell.Pages.Content;
                await UntilAsync(() => detail.ViewModel.Sources.Count == sources.Length * 2);
                var versions = Get<IReadOnlyList<MediaVersion>>(detail.ViewModel, "_versions");
                var showServer = MediaVersionDiscovery.HasMultipleServers(sources);
                Require(detail.ViewModel.Sources.All(row =>
                {
                    var owner = versions.Single(version => ReferenceEquals(version.Source, row.Source)).Item.Source!;
                    var size = row.Source.Id == "shared-file" ? "2 GB" : "512 MB";
                    var expected = $"{size} · " + (showServer ? $"{owner.ServerName} · " : "") + row.Source.Name;
                    return row.Text == expected && !row.Text.Contains(owner.Connection.UserName, StringComparison.Ordinal);
                }), "版本选择应为体积、服务器名、原文件名；单服务器（含多账号）不显示服务器名或用户名");
                if (source.Key == sources[0].Key)
                {
                    // 检查台此前滚过主页；选择栏要实际在视口内且可打开，不能只凭旧布局宽度。
                    await ScrollProbeAsync(Get<ScrollView>(detail, "Body"), 0);
                    await LayoutAsync(detail);
                    var picker = Get<EgPicker>(detail, detail.ViewModel.ColumnPickersVisibility == Visibility.Visible
                        ? "ColumnSourcePicker" : "SourcePicker");
                    Require(picker.ItemsSource == detail.ViewModel.Sources && picker.DisplayMemberPath == "Text",
                        "版本选择没有绑定带来源规则的文本");
                    Require(detail.PickerReady && picker.ActualWidth > 0, "版本选择栏尚未进入可打开布局");
                    picker.IsDropDownOpen = true;
                    await UntilAsync(() => picker.PopupPart?.IsOpen == true);
                    await Task.Delay(250);
                    // 展开后选择栏会按列表宽度重新排版，页面也要跟着重排一遍；只等弹层动画不够，
                    // 否则窗口边缘会停留在上一拍的版面，实屏取样会如实报出露底。
                    await LayoutAsync(detail);
                    await SaveProbeScreenAsync($"aggregate-version-{(showServer ? "multi-server" : sources.Length > 1 ? "same-server" : "single")}-screen.png", picker.PopupPart!);
                    picker.IsDropDownOpen = false;
                }
                Require(new[] { detail.ViewModel.EpisodeShelf, detail.ViewModel.SeasonShelf, detail.ViewModel.SimilarShelf }
                    .All(shelf => shelf is not null && shelf.Cards.All(card => card.Subtitle == card.Item.CardSubtitle)),
                    "详情货架不应追加来源文字");
                shell.GoTo("home");
                await CurrentHomeAsync(sources.Length);
            }
        }
    }

    private async Task MultiSourceDefaultExpiryAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var originalServer = fixture.Session.Server!;
        var originalAccount = fixture.Session.Account!;
        var original = fixture.Session.Capture();
        await fixture.SelectAsync("b.invalid");
        var remaining = fixture.Session.Capture();
        fixture.Session.SelectSource(original);
        foreach (var source in fixture.Session.Sources) fixture.Session.TakeRestoredViews(source);
        fixture.Transport.Reply = (request, _) =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/Views", StringComparison.Ordinal))
                return Task.FromResult(FakeTransport.Standard(request));
            return Task.FromResult(request.RequestUri.Host == "a.invalid"
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : Json(new
                {
                    Items = new[] { new EmbyItem { Id = "remaining-library", Name = "仍在线的媒体库",
                    Type = EmbyItemType.CollectionFolder, CollectionType = "movies" } }
                }));
        };
        var shell = AddProbeShell(fixture);
        try
        {
            await LayoutAsync(shell);
            await shell.SwitchProfileAsync(originalServer, originalAccount);
            await UntilAsync(() => !shell.SignInVisible && shell.CurrentTag == "home" && shell.ActiveContentReady);
            Require(!original.IsAvailable && remaining.IsAvailable && remaining.IsCurrent,
                "默认账号失效时未保留另一账号作为默认来源");
            Require(shell.LibraryViews.Count == 1 && shell.LibraryViews[0].Id == "remaining-library"
                && shell.LibraryViews[0].Source?.Key == remaining.Key,
                "切换处理中丢掉来源变更通知，未恢复到仍在线账号的主页");
        }
        finally
        {
            shell.Favorites.Dispose();
            RemoveProbeShell(shell);
        }
    }
}
