using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Services;
using Momoka.Shell.Interop;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// Emby 封面「更多」菜单与新增弹窗的匿名离线实跑：真实 LibraryPage 的 PosterCard 通过悬停「更多」按钮
    /// 打开真实 MenuFlyout，核对退役入口不再显示；再直接调用保留的媒体信息命令与按需请求弹出
    /// <see cref="ItemMediaInfoDialog"/>；再在真实 ShellPage 上对合集封面打开菜单、点「查看遗漏项」走真实
    /// <c>Collections/{id}/Missing</c> 并弹出 BoxSet 变体的 <see cref="MissingEpisodesDialog"/>。全程假 HTTP，
    /// 不登录真实账号、不写入、不播放。
    /// </summary>
    private async Task EmbyCardMenuAsync()
    {
        var poster = await FixtureImageAsync(300, 450);
        using var fixture = CreateFixture();
        var server = new EmbyCardMenuProbeServer(poster);
        fixture.Transport.Reply = server.ReplyAsync;
        await fixture.SelectAsync("emby-menu.invalid");
        var source = fixture.Session.Capture();
        var capabilities = new ServerCapabilities(fixture.Session);
        await capabilities.ProbeAsync();
        fixture.Actions.MenuPermissions = scope => capabilities.PermissionsFor(scope.Key);
        var frame = AddProbeFrame();
        LibraryPage? page = null;
        ShellPage? shell = null;
        try
        {
            // 保留加高客户区和居中定位，让整张菜单落在客户区内；菜单横向避开 5%/95% 两侧取样点。
            ResizeProbeClient(1100, 1240);
            CenterProbeWindow();
            if (!DualScreenProbe.IsSecondary) _window!.Activate();
            page = NavigateLibrary(frame, fixture.LibraryRoot("匿名电影库", "menu-lib", "movies", source));
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy && page.ViewModel.Cards.Count == 2);
            await LayoutAsync(page);
            // 第一张卡的「更多」落在页面最左，长菜单会盖住像素守卫的左下/左上取样点（同 collections 分片注释）。
            // 取最右一张真实卡片打开菜单：菜单落在中间偏右，不压 5%/95% 两侧取样点，保留严格宿主遮挡守卫。
            // Cards 已有数据时 ItemsView 仍可能正在生成容器，两张实际布局后再按横坐标取右侧。
            PosterCard[] visible = [];
            await UntilAsync(() =>
            {
                visible = Descendants(page).OfType<PosterCard>()
                    .Where(value => value.IsLoaded && PanelVisible(value) && value.Card?.Item.Id is "menu-movie" or "menu-second").ToArray();
                return visible.Length == 2 && visible[0].Card!.Item.Id != visible[1].Card!.Item.Id;
            });
            var card = visible.OrderByDescending(value => value.TransformToVisual(_root).TransformPoint(new Point(0, 0)).X).First();
            card.EnsureActionLayer();
            new ButtonAutomationPeer(Get<Button>(card, "MoreButton")).Invoke();
            await UntilAsync(() => MenuItems().Length > 0);
            var labels = MenuItems().Select(row => row.Text).ToArray();
            RequireStreamlinedItemMenu(MenuItems(), card.Card!.Item);
            Require(MenuItems().Any(row => row.Tag is ItemCommand.PlayFromBeginning),
                "Emby 封面更多菜单缺少从头开始：" + string.Join("、", labels));
            Require(MenuItems().Count(row => row.Tag is ItemCommand.MarkPlayed or ItemCommand.MarkUnplayed) == 1
                && MenuItems().All(row => row.Tag is not ItemCommand.HideFromResume), "Emby 普通卡观看或移出入口错误");
            Require(labels.Contains("多选"), "媒体库封面更多菜单缺少多选入口");
            await CheckLibraryMenuThemesAsync(card);
            // 菜单不再展示媒体信息；此处仅验证保留的底层命令、按需读取和弹窗。
            ItemCommands.Run(ItemCommand.MediaInfo, fixture.Session, fixture.Actions, page, card.Card!);
            await UntilAsync(() => DialogsFor(_root.XamlRoot).OfType<ItemMediaInfoDialog>().Any());
            var infoDialog = DialogsFor(_root.XamlRoot).OfType<ItemMediaInfoDialog>().Single();
            await LayoutAsync(infoDialog);
            await Task.Delay(300);
            var infoText = string.Join("\n", Descendants(infoDialog).OfType<TextBlock>().Select(block => block.Text));
            Require(infoText.Contains("分辨率", StringComparison.Ordinal)
                && infoText.Contains("1920 x 1080", StringComparison.Ordinal)
                && infoText.Contains("离线示例.1080p", StringComparison.Ordinal)
                && infoText.Contains("科幻", StringComparison.Ordinal),
                "媒体信息弹窗没有显示按需读到的媒体源、分辨率与标签");
            RequirePosterControls(infoDialog, "emby-media-info-dialog-screen.png");
            await SaveMenuScreenAsync("emby-media-info-dialog-screen.png", PopupContaining(infoDialog));
            infoDialog.Hide();
            await UntilAsync(() => !DialogsFor(_root.XamlRoot).Contains(infoDialog));
            Require(server.DetailRequests == 1 && server.WriteRequests == 0 && fixture.Actions.Plays == 0,
                "媒体信息探针多发请求、写入或播放");
            await CheckEmbyConversionCommandAsync(fixture, server, capabilities, page, card);

            CloseMenus();
            ClearAndRemoveProbeFrame(frame, page);
            page = null;

            shell = new ShellPage();
            shell.Attach(fixture.Services);
            Get<FrameworkElement>(shell, "SignIn").Visibility = Visibility.Collapsed;
            var shellRoot = Get<Grid>(shell, "Root");
            var boxPoster = new PosterCard
            {
                CardWidth = 180,
                PosterHeight = 270,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var stage = new Grid { MinHeight = 600 };
            stage.Children.Add(boxPoster);
            shellRoot.Children.Add(stage);
            _root.Children.Add(shell);
            var boxItem = fixture.Session.Capture().Bind(new EmbyItem
            {
                Id = "box-1",
                Name = "离线合集",
                Type = EmbyItemType.BoxSet,
                IsFolder = true,
                ImageTags = new() { ["Primary"] = "fixture" }
            });
            var boxCard = new CardItem(boxItem, fixture.Images, 180, fetchPoster: _ => Task.FromResult(poster));
            boxPoster.Card = boxCard;
            await boxCard.EnsurePosterAsync();
            await LayoutAsync(shell);
            await LayoutAsync(stage);
            ItemCommands.Show(fixture.Session, shell, boxPoster, boxCard, new Point(24, 24));
            await UntilAsync(() => MenuItems().Length > 0);
            RequireStreamlinedItemMenu(MenuItems(), boxItem);
            Require(MenuItems().Any(row => row.Tag is ItemCommand.ViewMissingItems && row.Text == "查看遗漏项"),
                "合集菜单缺少查看遗漏项");
            RequirePosterMenu();
            await SaveMenuScreenAsync("emby-boxset-menu-screen.png", OpenMenuPopup());
            var missingRow = MenuItems().Single(row => row.Tag is ItemCommand.ViewMissingItems);
            new MenuFlyoutItemAutomationPeer(missingRow).Invoke();
            await UntilAsync(() => DialogsFor(_root.XamlRoot).OfType<MissingEpisodesDialog>().Any());
            var missingDialog = DialogsFor(_root.XamlRoot).OfType<MissingEpisodesDialog>().Single();
            await LayoutAsync(missingDialog);
            Require(Equals(missingDialog.Title, "查看遗漏项"), "合集遗漏项表标题不是查看遗漏项");
            await Task.Delay(300);
            RequirePosterControls(missingDialog, "emby-boxset-missing-dialog-screen.png");
            await SaveMenuScreenAsync("emby-boxset-missing-dialog-screen.png", PopupContaining(missingDialog));
            missingDialog.Hide();
            await UntilAsync(() => !DialogsFor(_root.XamlRoot).Contains(missingDialog));
            // 复用已显示的海报，换成有续播进度的单集，实际点击更多按钮并检查完整分组。
            var episode = new CardItem(source.Bind(new EmbyItem
            {
                Id = "menu-episode",
                Name = "第一集",
                Type = EmbyItemType.Episode,
                MediaType = "Video",
                SeriesId = "menu-series",
                SeasonId = "menu-season",
                RunTimeTicks = 18000000000L,
                UserData = new() { PlaybackPositionTicks = 600000000L },
                ImageTags = new() { ["Primary"] = "fixture" }
            }), fixture.Images, 180, fetchPoster: _ => Task.FromResult(poster));
            boxPoster.VerticalAlignment = VerticalAlignment.Top;
            boxPoster.Card = episode;
            fixture.Actions.MoviePilotEnabled = true;
            boxPoster.ActionRequested += (_, args) => ItemCommands.Handle(fixture.Session, fixture.Actions, boxPoster, args,
                presenterStyle: (Style)Application.Current.Resources["EgDetailMenuPresenterStyle"],
                playFromHere: row => ItemCommands.PlayFromHere([episode], row), visible: [episode]);
            await episode.EnsurePosterAsync();
            boxPoster.EnsureActionLayer();
            await LayoutAsync(stage);
            new ButtonAutomationPeer(Get<Button>(boxPoster, "MoreButton")).Invoke();
            await UntilAsync(() => MenuItems().Any(row => row.Tag is ItemCommand.OpenSeason));
            await LayoutAsync(stage);
            RequirePosterMenu(expectDetail: true);
            var groups = RequireItemMenuGroups(Descendants(OpenMenuPopup().Child).OfType<MenuFlyoutItemBase>());
            Require(groups.Contains("│ 添加到合集… 加入播放列表… 添加到收藏 标记为已观看 │", StringComparison.Ordinal)
                && groups.Contains("搜索字幕… 删除 刷新元数据", StringComparison.Ordinal)
                && !groups.Contains("从继续观看移除", StringComparison.Ordinal), "Emby 单集菜单分组错误：" + groups);
            await SaveMenuScreenAsync("emby-episode-menu-screen.png", OpenMenuPopup());
            Require(server.MissingRequests == 1 && server.WriteRequests == server.ConversionWrites
                && fixture.Actions.Plays == 0,
                "合集遗漏项或单集菜单探针多发请求、写入或播放");
        }
        finally
        {
            CloseMenus();
            if (page is not null) ClearAndRemoveProbeFrame(frame, page);
            else _root.Children.Remove(frame);
            if (shell is not null)
            {
                if (shell.Content is IShellContent content) content.Release();
                _root.Children.Remove(shell);
            }
        }
        await CheckEmbyWebNavigationAsync();

        async Task CheckLibraryMenuThemesAsync(PosterCard card)
        {
            var restore = ThemeHost.Capture();
            var requested = _root.RequestedTheme;
            var background = _root.Background;
            var lostForeground = false;
            bool HasForeground() => Native.GetForegroundWindow() == _window!.Handle;
            void WatchForeground(bool active) { if (!active) lostForeground = true; }
            void RequireForeground() => Require(!lostForeground && HasForeground(), "媒体库菜单采样失去主窗前台，不能作为激活材质证据");
            try
            {
                CloseMenus();
                await UntilAsync(() => MenuItems().Length == 0);
                if (!HasForeground()) _window!.Activate();
                await UntilAsync(HasForeground, attempts: 120);
                _window!.FocusChanged += WatchForeground;
                RequireForeground();
                new ButtonAutomationPeer(Get<Button>(card, "MoreButton")).Invoke();
                await UntilAsync(() => MenuItems().Length > 0);
                // 在同一个菜单上切换深浅色与透明效果，再关闭重开，核实实色回退可恢复。
                await CaptureAsync("", new() { AppearanceMode = UiThemes.ModeDark });
                await CaptureAsync("-light", new() { AppearanceMode = UiThemes.ModeLight });
                await CaptureAsync("-solid", new() { AppearanceMode = UiThemes.ModeLight, TransparencyEffects = false });
                CloseMenus();
                await UntilAsync(() => MenuItems().Length == 0);
                var custom = new UiSettings { AppearanceMode = UiThemes.ModeDark, Appearance = new() { Shared = new() { Background = "#30203A" } } };
                ApplyTheme(custom);
                await LayoutAsync(card);
                new ButtonAutomationPeer(Get<Button>(card, "MoreButton")).Invoke();
                await UntilAsync(() => MenuItems().Length > 0);
                await CaptureAsync("-custom", custom);
                await CaptureAsync("-system", new() { AppearanceMode = UiThemes.ModeSystem });
                var buttonMenu = RequireItemMenuGroups(Descendants(OpenMenuPopup().Child).OfType<MenuFlyoutItemBase>());
                CloseMenus();
                await UntilAsync(() => MenuItems().Length == 0);
                // 通过 WinUI 自动化请求卡片的上下文菜单，与右键走同一条 ContextRequested 路径。
                new FrameworkElementAutomationPeer(card).ShowContextMenu();
                await UntilAsync(() => MenuItems().Length > 0);
                await CaptureAsync("-context", new() { AppearanceMode = UiThemes.ModeSystem });
                Require(buttonMenu == RequireItemMenuGroups(Descendants(OpenMenuPopup().Child).OfType<MenuFlyoutItemBase>()),
                    "媒体库右键菜单与更多按钮的命令或分组不同");
            }
            finally
            {
                _window!.FocusChanged -= WatchForeground;
                CloseMenus();
                restore();
                _root.RequestedTheme = requested;
                _root.Background = background;
                await UntilAsync(() => MenuItems().Length == 0);
                await LayoutAsync(card);
            }

            async Task CaptureAsync(string tag, UiSettings settings)
            {
                RequireForeground();
                ApplyTheme(settings);
                await LayoutAsync(card);
                RequirePosterMenu(inFrame: true, expectDetail: true);
                var popup = OpenMenuPopup();
                var menu = Descendants(popup.Child).OfType<MenuFlyoutPresenter>().Single();
                var material = (DetailMenuBackdrop)menu.SystemBackdrop;
                Require(material.TargetCount == 1, "媒体库菜单未连接唯一的弹层材质目标");
                Require(settings.TransparencyEffects || material.NeedsSolidSurface, "关闭透明效果后媒体库菜单未回退实色");
                Require(material.MaterialState.Contains("active=True", StringComparison.Ordinal), "前台菜单的材质未报告真实激活状态：" + material.MaterialState);
                var file = $"emby-card-menu{tag}-screen.png";
                await SaveMenuScreenAsync(file, popup);
                RequireForeground();
                Require(material.MaterialState.Contains("active=True", StringComparison.Ordinal), "截图后菜单材质已失活：" + material.MaterialState);
                await File.AppendAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "emby-card-menu-ownership.txt"),
                    $"file={file} theme={menu.ActualTheme} foreground={Native.GetForegroundWindow() == _window.Handle} material={material.MaterialState}\n");
            }

            void ApplyTheme(UiSettings settings)
            {
                ThemeHost.Apply(settings);
                _root.RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;
                _root.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
            }
        }

        MenuFlyoutItem[] MenuItems() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>().ToArray();
        void CloseMenus()
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .Where(popup => Descendants(popup.Child).OfType<MenuFlyoutPresenter>().Any()).ToArray()) popup.IsOpen = false;
        }
        void CenterProbeWindow()
        {
            var work = _window!.WorkArea();
            var outer = new NativeRect();
            Require(work.Width > 0 && work.Height > 0 && Native.GetWindowRect(_window.Handle, out outer), "探针无法读取工作区或窗口外框");
            Require(Native.SetWindowPos(_window.Handle, IntPtr.Zero,
                work.Left + Math.Max(0, (work.Width - outer.Width) / 2),
                work.Top + Math.Max(0, (work.Height - outer.Height) / 2),
                0, 0, Native.SwpNoSize | Native.SwpNoZOrder | Native.SwpNoActivate), "探针窗口居中失败");
        }
        // 截图前把客户区、弹层边界与 4 个守卫取样点归属写进日志，遮挡失败时能直接读出菜单压在哪一格。
        async Task SaveMenuScreenAsync(string name, params Popup[] popups)
        {
            var handle = _window!.Handle;
            var log = Path.Combine(_options.Paths.LogDirectory, "emby-card-menu-ownership.txt");
            if (Native.GetClientRect(handle, out var client))
            {
                var origin = new NativePoint();
                Native.ClientToScreen(handle, ref origin);
                await File.AppendAllTextAsync(log, $"file={name} origin={origin.X},{origin.Y} client={client.Width},{client.Height}\n");
                foreach (var popup in popups)
                    try
                    {
                        if (popup.Child is FrameworkElement child)
                        {
                            var bounds = child.TransformToVisual(_root).TransformBounds(new(0, 0, child.ActualWidth, child.ActualHeight));
                            await File.AppendAllTextAsync(log, $"file={name} popup={bounds}\n");
                        }
                    }
                    catch (Exception error) { await File.AppendAllTextAsync(log, $"file={name} popup=? {error.Message}\n"); }
                foreach (var (column, row) in new[] { (0.05, 0.2), (0.95, 0.2), (0.05, 0.8), (0.95, 0.8) })
                {
                    var point = new NativePoint { X = origin.X + (int)(client.Width * column), Y = origin.Y + (int)(client.Height * row) };
                    var under = Native.WindowFromPoint(point);
                    var root = Native.GetAncestor(under, Native.GaRoot);
                    Native.GetWindowThreadProcessId(under, out var process);
                    var className = new char[256];
                    var length = Native.GetClassName(under, className, className.Length);
                    await File.AppendAllTextAsync(log, $"file={name} point={point.X},{point.Y} expected={handle:X} under={under:X} root={root:X} pid={process} class={new string(className, 0, Math.Max(0, length))}\n");
                }
            }
            await SaveProbeScreenAsync(name, popups);
        }
    }

    private async Task CheckEmbyWebNavigationAsync()
    {
        using var fixture = CreateFixture();
        var server = new EmbyCardMenuProbeServer(await FixtureImageAsync(300, 450));
        fixture.Transport.Reply = (request, token) =>
            request.RequestUri!.AbsolutePath.EndsWith("/Items/menu-season", StringComparison.Ordinal)
                ? Task.FromResult(Json(new { Id = "menu-season", Type = "Season", Name = "第一季", SeriesId = "menu-series" }))
                : server.ReplyAsync(request, token);
        await fixture.SelectAsync("emby-web-menu.invalid");
        var scope = fixture.Session.Capture();
        var movie = new CardItem(scope.Bind(new EmbyItem { Id = "menu-first", Name = "前一部", Type = EmbyItemType.Movie }), fixture.Images, 180);
        var next = new CardItem(scope.Bind(new EmbyItem { Id = "menu-next", Name = "后一部", Type = EmbyItemType.Movie }), fixture.Images, 180);
        CardItem[] visible = [movie, next];
        var owner = new Button { Content = "Emby 原生菜单入口", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        _root.Children.Add(owner);
        MenuFlyout? menu = null;
        async Task<MenuFlyout> OpenAsync(CardItem card, IReadOnlyList<CardItem>? rows = null)
        {
            menu?.Hide();
            await UntilAsync(() => OpenMenuPopups().Length == 0);
            menu = ItemCommands.Show(fixture.Session, fixture.Actions, owner, card, null,
                playFromHere: rows is null ? null : row => ItemCommands.PlayFromHere(rows, row), visible: rows);
            await UntilAsync(() => menu.IsOpen && menu.Items.Count > 0);
            await LayoutAsync(owner);
            RequireStreamlinedItemMenu(menu.Items, card.Item);
            return menu;
        }
        try
        {
            await LayoutAsync(owner);
            var standalone = await OpenAsync(movie);
            Require(!standalone.Items.Any(row => row.Tag is ItemCommand.PlayAllFromHere), "Emby 没有实际列表仍显示从这里播放");
            var listed = await OpenAsync(movie, visible);
            var fromHere = listed.Items.OfType<MenuFlyoutItem>().Single(row => row.Tag is ItemCommand.PlayAllFromHere);
            fixture.Actions.CapturePlay = (_, _) => { };
            new MenuFlyoutItemAutomationPeer(fromHere).Invoke();
            await UntilAsync(() => fixture.Actions.Plays == 1);
            Require(fixture.Actions.LastPlayback is { } played && played.Item.Id == "menu-first"
                && played.Episodes!.Select(item => item.Id).SequenceEqual(["menu-first", "menu-next"]),
                "Emby 从这里播放没有沿实际列表提交当前卡与后续条目");

            var episode = new CardItem(scope.Bind(new EmbyItem
            {
                Id = "menu-episode",
                Name = "第一集",
                Type = EmbyItemType.Episode,
                SeriesId = "menu-series",
                SeasonId = "menu-season"
            }), fixture.Images, 180);
            var episodeMenu = await OpenAsync(episode);
            var season = episodeMenu.Items.OfType<MenuFlyoutItem>().Single(row => row.Tag is ItemCommand.OpenSeason);
            EmbyItem? opened = null;
            fixture.Actions.CaptureOpen = item => opened = item;
            new MenuFlyoutItemAutomationPeer(season).Invoke();
            await UntilAsync(() => opened is not null);
            Require(opened!.Id == "menu-season" && opened.Type == EmbyItemType.Season, "Emby 打开所属季没有读取并打开真实父季");
            var member = new CardItem(scope.Bind(new EmbyItem
            {
                Id = "menu-member",
                PlaylistItemId = "member-1",
                Name = "列表成员",
                Type = EmbyItemType.Movie
            }), fixture.Images, 180);
            var memberMenu = await OpenAsync(member, [member]);
            var details = memberMenu.Items.OfType<MenuFlyoutItem>().Single(row => row.Tag is ItemCommand.Details);
            new MenuFlyoutItemAutomationPeer(details).Invoke();
            await UntilAsync(() => opened?.Id == member.Item.Id);
            var orphan = new CardItem(scope.Bind(new EmbyItem { Id = "orphan", Type = EmbyItemType.Episode, SeriesId = "menu-series" }), fixture.Images, 180);
            Require(!(await OpenAsync(orphan)).Items.Any(row => row.Tag is ItemCommand.OpenSeason), "Emby 无 SeasonId 的单集显示打开所属季");
            var folder = new CardItem(scope.Bind(new EmbyItem { Id = "menu-folder", Type = EmbyItemType.Series, IsFolder = true }), fixture.Images, 180);
            Require(!(await OpenAsync(folder, [folder])).Items.Any(row => row.Tag is ItemCommand.PlayAllFromHere), "Emby 文件夹仍显示从这里播放");
            Require(server.WriteRequests == 0 && fixture.Actions.Plays == 1, "Emby 原生导航菜单检查产生意外写入或起播");
        }
        finally
        {
            menu?.Hide();
            _root.Children.Remove(owner);
            await UntilAsync(() => OpenMenuPopups().Length == 0);
        }
    }

    private async Task CheckEmbyConversionCommandAsync(Fixture fixture, EmbyCardMenuProbeServer server,
        ServerCapabilities capabilities, LibraryPage page, PosterCard poster)
    {
        var notices = new List<(string Message, InfoBarSeverity Severity)>();
        fixture.Actions.CaptureNotify = (message, severity) => notices.Add((message, severity));
        var source = poster.Card!.Item.Source!;
        var itemId = poster.Card.Item.Id;
        ContentDialog[] CurrentDialogs() => DialogsFor(_root.XamlRoot);
        async Task<ContentDialog> OpenAsync()
        {
            await UntilAsync(() => CurrentDialogs().Length == 0 && OpenMenuPopups().Length == 0);
            await LayoutAsync(poster);
            poster.EnsureActionLayer();
            var beforeReads = server.ConversionReads;
            var beforeNotices = notices.Count;
            new ButtonAutomationPeer(Get<Button>(poster, "MoreButton")).Invoke();
            MenuFlyoutItem? row = null;
            await UntilAsync(() => (row = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>()
                .SingleOrDefault(entry => entry.Tag is ItemCommand.Convert)) is not null);
            await LayoutAsync(row!);
            Require(row!.Text == "转换…", "转换菜单入口名称没有表明会打开表单");
            new MenuFlyoutItemAutomationPeer(row).Invoke();
            ContentDialog? dialog = null;
            await UntilAsync(() => OpenMenuPopups().Length == 0);
            try { await UntilAsync(() => (dialog = CurrentDialogs().SingleOrDefault()) is not null); }
            catch (TimeoutException error)
            {
                throw new InvalidOperationException($"转换表单未打开，读取 {beforeReads}→{server.ConversionReads}，通知 {beforeNotices}→{notices.Count}，末次提示 {notices.LastOrDefault().Message}", error);
            }
            await UntilAsync(() => dialog!.IsPrimaryButtonEnabled);
            await LayoutAsync(dialog!);
            return dialog!;
        }
        async Task CloseAsync(ContentDialog dialog)
        {
            var closed = Pending<bool>();
            dialog.Closed += (_, _) => closed.TrySetResult(true);
            InvokeButton((Button)DialogDismiss.TemplatePart(dialog, "CloseButton")!);
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await UntilAsync(() => CurrentDialogs().Length == 0);
            await LayoutAsync(page);
        }
        async Task SubmitAsync(ContentDialog dialog, int previousNotices)
        {
            InvokeButton((Button)DialogDismiss.TemplatePart(dialog, "PrimaryButton")!);
            await UntilAsync(() => CurrentDialogs().Length == 0 && notices.Count > previousNotices);
            await LayoutAsync(page);
        }
        try
        {
            var dialog = await OpenAsync();
            var reads = server.ConversionReads;
            ItemCommands.Run(ItemCommand.Convert, fixture.Session, fixture.Actions, page, poster.Card);
            await LayoutAsync(dialog);
            Require(CurrentDialogs().Length == 1 && server.ConversionReads == reads, "重复点击转换打开了第二张表单或发出重复读取");
            await CloseAsync(dialog);
            Require(server.ConversionWrites == 0, "取消转换表单仍提交了任务");

            dialog = await OpenAsync();
            var automatic = PanelPart<ToggleSwitch>(dialog, "BatchConversionNewContent");
            ((Microsoft.UI.Xaml.Automation.Provider.IToggleProvider)new ToggleSwitchAutomationPeer(automatic)
                .GetPattern(PatternInterface.Toggle)).Toggle();
            PanelPart<NumberBox>(dialog, "BatchConversionLimit").Value = 2;
            await SaveProbeScreenAsync("emby-conversion-command-screen.png", PopupContaining(dialog));
            var noticeCount = notices.Count;
            var readsBeforeSubmit = server.ConversionReads;
            var response = Pending<bool>();
            server.ConversionResponse = response;
            try
            {
                InvokeButton((Button)DialogDismiss.TemplatePart(dialog, "PrimaryButton")!);
                await UntilAsync(() => server.ConversionWrites == 1 && CurrentDialogs().Length == 0);
                var inFlightReads = server.ConversionReads;
                ItemCommands.Run(ItemCommand.Convert, fixture.Session, fixture.Actions, page, poster.Card);
                await LayoutAsync(page);
                Require(CurrentDialogs().Length == 0 && server.ConversionReads == inFlightReads
                    && server.ConversionWrites == 1, "转换提交尚未回执时重复触发了新任务");
                response.SetResult(true);
                await UntilAsync(() => notices.Count > noticeCount);
                await LayoutAsync(page);
            }
            finally { response.TrySetResult(true); server.ConversionResponse = null; }
            Require(server.ConversionWrites == 1 && server.ConversionReads == readsBeforeSubmit + 1
                && server.ConversionBodies[0].GetProperty("ItemIds").GetString() == itemId
                && server.ConversionBodies[0].GetProperty("TargetId").GetString() == "original"
                && server.ConversionBodies[0].GetProperty("SyncNewContent").GetBoolean()
                && server.ConversionBodies[0].GetProperty("ItemLimit").GetInt32() == 2
                && notices[^1].Message == "已提交转换任务，服务器在后台处理",
                "正常转换没有从菜单提交到当前账号条目、复验选项，或提交内容/成功提示错误");

            dialog = await OpenAsync();
            server.ConversionQualityAvailable = false;
            await SubmitAsync(dialog, notices.Count);
            Require(server.ConversionWrites == 1 && notices[^1].Severity == InfoBarSeverity.Error,
                "填表期间服务器撤销的画质仍被提交");
            server.ConversionQualityAvailable = true;

            server.ConversionFailure = true;
            dialog = await OpenAsync();
            await SubmitAsync(dialog, notices.Count);
            Require(server.ConversionWrites == 2 && notices[^1].Severity == InfoBarSeverity.Error, "服务器拒绝转换被误报成功");
            server.ConversionFailure = false;
            dialog = await OpenAsync();
            await SubmitAsync(dialog, notices.Count);
            Require(server.ConversionWrites == 3 && notices[^1].Message == "已提交转换任务，服务器在后台处理", "转换失败后无法重新打开并提交");

            server.ConversionUncertain = true;
            dialog = await OpenAsync();
            await SubmitAsync(dialog, notices.Count);
            Require(server.ConversionWrites == 4 && notices[^1].Severity == InfoBarSeverity.Warning, "转换回执未知被误报成功或被自动重发");
            server.ConversionUncertain = false;
            ItemCommands.Run(ItemCommand.Convert, fixture.Session, fixture.Actions, page, poster.Card);
            await UntilAsync(() => CurrentDialogs().SingleOrDefault()?.Title as string == "核对转换任务");
            dialog = CurrentDialogs().Single();
            await LayoutAsync(dialog);
            Require(server.ConversionWrites == 4, "核对未知转换结果之前重发了写入");
            await CloseAsync(dialog);
            ItemCommands.Run(ItemCommand.Convert, fixture.Session, fixture.Actions, page, poster.Card);
            await UntilAsync(() => CurrentDialogs().SingleOrDefault()?.Title as string == "核对转换任务");
            dialog = CurrentDialogs().Single();
            await LayoutAsync(dialog);
            InvokeButton((Button)DialogDismiss.TemplatePart(dialog, "PrimaryButton")!);
            await UntilAsync(() => CurrentDialogs().SingleOrDefault()?.Title as string == "转换");
            dialog = CurrentDialogs().Single();
            await UntilAsync(() => dialog.IsPrimaryButtonEnabled);
            await SubmitAsync(dialog, notices.Count);
            Require(server.ConversionWrites == 5, "明确核对后未能重新提交转换");

            dialog = await OpenAsync();
            server.CanConvert = false;
            await capabilities.ProbeAsync();
            await UntilAsync(() => CurrentDialogs().Length == 0);
            var before = server.ConversionReads;
            ItemCommands.Run(ItemCommand.Convert, fixture.Session, fixture.Actions, page, poster.Card);
            await LayoutAsync(page);
            Require(CurrentDialogs().Length == 0 && server.ConversionWrites == 5 && server.ConversionReads == before,
                "权限撤销后旧表单或直接命令仍发起转换");
            server.CanConvert = true;
            await capabilities.ProbeAsync();
            dialog = await OpenAsync();
            await CloseAsync(dialog);
            Require(source.IsAvailable && fixture.Actions.Plays == 0, "转换检查改变了来源或触发了播放");
        }
        finally
        {
            foreach (var dialog in CurrentDialogs()) dialog.Hide();
            fixture.Actions.CaptureNotify = null;
            server.ConversionFailure = server.ConversionUncertain = false;
            server.ConversionQualityAvailable = true;
        }
    }

    /// <summary>Emby 封面菜单探针的假服务器：电影、合集、媒体信息和内存转换任务。</summary>
    private sealed class EmbyCardMenuProbeServer(byte[] poster)
    {
        public int DetailRequests { get; private set; }
        public int MissingRequests { get; private set; }
        public int WriteRequests { get; private set; }
        public int ConversionReads { get; private set; }
        public int ConversionWrites { get; private set; }
        public bool CanConvert { get; set; } = true;
        public bool ConversionFailure { get; set; }
        public bool ConversionUncertain { get; set; }
        public bool ConversionQualityAvailable { get; set; } = true;
        public TaskCompletionSource<bool>? ConversionResponse { get; set; }
        public List<JsonElement> ConversionBodies { get; } = [];

        public Task<HttpResponseMessage> ReplyAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path.EndsWith("/Sync/Jobs", StringComparison.Ordinal))
                return ConvertAsync(request, token);
            if (request.Method != HttpMethod.Get)
            {
                WriteRequests++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            }
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(poster) });
            if (path.EndsWith("/Sync/Options", StringComparison.Ordinal))
            {
                ConversionReads++;
                Require(request.RequestUri.Query.Contains("IncludeProviders=ConvertSyncProvider", StringComparison.Ordinal),
                    "转换选项读取没有限定转换提供者");
                return Task.FromResult(Json(new EmbyConversionOptions
                {
                    Targets = [new() { Id = "original", Name = "原始媒体文件夹" }],
                    Options = ["Profile", "Quality", "SyncNewContent", "ItemLimit"],
                    ProfileOptions = [new() { Id = "mobile", Name = "Mobile", IsDefault = true, EnableQualityOptions = true }],
                    QualityOptions = ConversionQualityAvailable
                        ? [new() { Id = "4mbps", Name = "4 Mbps", IsDefault = true }] : []
                }));
            }
            if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal) || path.EndsWith("/System/Info", StringComparison.Ordinal))
                return Task.FromResult(Json(new { ProductName = "Emby", ServerName = "匿名电影库", Version = "4.10.3.0" }));
            if (path.EndsWith("/Users/Me", StringComparison.Ordinal) || path.EndsWith("/Users/user", StringComparison.Ordinal))
                return Task.FromResult(Json(new
                {
                    Id = "user",
                    Name = "user",
                    Policy = new
                    {
                        IsAdministrator = true,
                        EnableContentDownloading = true,
                        EnableContentDeletion = true,
                        EnableMediaConversion = CanConvert,
                        EnableSubtitleDownloading = true,
                        EnableSubtitleManagement = true,
                        EnableCollectionManagement = true
                    }
                }));
            if (path.EndsWith("/Collections/box-1/Missing", StringComparison.Ordinal))
            {
                MissingRequests++;
                return Task.FromResult(Json(new
                {
                    Items = new[]
                    {
                        new
                        {
                            Id = "miss-1", Name = "遗漏的影片一", Type = "Movie", MediaType = "Video",
                            Overview = "一部还没进库的续作，简介用来核对遗漏项表的两行说明。",
                            PremiereDate = "2025-02-14T00:00:00.0000000Z", ProductionYear = 2025
                        },
                        new
                        {
                            Id = "miss-2", Name = "遗漏的影片二", Type = "Movie", MediaType = "Video",
                            Overview = "另一部还没进库的影片。",
                            PremiereDate = "2024-09-01T00:00:00.0000000Z", ProductionYear = 2024
                        }
                    },
                    TotalRecordCount = 2
                }));
            }
            if (path.EndsWith("/Items/menu-movie", StringComparison.Ordinal) || path.EndsWith("/Items/menu-second", StringComparison.Ordinal))
            {
                DetailRequests++;
                var id = path[(path.LastIndexOf('/') + 1)..];
                return Task.FromResult(Json(new
                {
                    Id = id,
                    Name = id == "menu-movie" ? "离线示例 · 电影" : "离线示例 · 第二部",
                    Type = "Movie",
                    MediaType = "Video",
                    Path = "/media/movies/离线示例.1080p.mkv",
                    Tags = new[] { "科幻", "测试" },
                    Overview = "一段离线电影简介，用来核对封面菜单与媒体信息弹窗。",
                    ProductionYear = 2025,
                    CommunityRating = 8.6f,
                    RunTimeTicks = 72000000000L,
                    ImageTags = new Dictionary<string, string> { ["Primary"] = "fixture" },
                    UserData = new { PlaybackPositionTicks = 6000000000L, Played = false, IsFavorite = false },
                    MediaSources = new[]
                    {
                        new
                        {
                            Id = "src-1", Name = "1080p", Path = "/media/movies/离线示例.1080p.mkv",
                            Container = "mkv", Size = 8_589_934_592L, RunTimeTicks = 72000000000L, Bitrate = 8_000_000,
                            MediaStreams = new object[]
                            {
                                new { Type = "Video", Codec = "h264", Width = 1920, Height = 1080, BitRate = 7_500_000, AverageFrameRate = 23.976, BitDepth = 8, Index = 0 },
                                new { Type = "Audio", Codec = "aac", Language = "chi", Channels = 2, Index = 1 }
                            }
                        }
                    }
                }));
            }
            if (path.EndsWith("/Items", StringComparison.Ordinal))
            {
                return Task.FromResult(Json(new
                {
                    Items = new object[]
                    {
                        new
                        {
                            Id = "menu-movie", Name = "离线示例 · 电影", Type = "Movie", MediaType = "Video",
                            ProductionYear = 2025, CommunityRating = 8.6f, RunTimeTicks = 72000000000L,
                            ImageTags = new Dictionary<string, string> { ["Primary"] = "fixture" },
                            UserData = new { PlaybackPositionTicks = 6000000000L, Played = false, IsFavorite = false }
                        },
                        new
                        {
                            Id = "menu-second", Name = "离线示例 · 第二部", Type = "Movie", MediaType = "Video",
                            ProductionYear = 2024, CommunityRating = 7.8f, RunTimeTicks = 66000000000L,
                            ImageTags = new Dictionary<string, string> { ["Primary"] = "fixture" },
                            // 两部都带续播进度：无论排序把哪一张摆到右侧（菜单避开守卫取样点的那张），都能核对「从头播放」。
                            UserData = new { PlaybackPositionTicks = 6000000000L, Played = false, IsFavorite = false }
                        }
                    },
                    TotalRecordCount = 2
                }));
            }
            return Task.FromResult(FakeTransport.Standard(request));
        }

        private async Task<HttpResponseMessage> ConvertAsync(HttpRequestMessage request, CancellationToken token)
        {
            WriteRequests++;
            ConversionWrites++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            ConversionBodies.Add(body.RootElement.Clone());
            if (ConversionResponse is { } response) await response.Task.WaitAsync(token);
            if (ConversionUncertain) throw new HttpRequestException("匿名转换回执丢失");
            if (ConversionFailure) return new HttpResponseMessage(HttpStatusCode.BadRequest);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
}
