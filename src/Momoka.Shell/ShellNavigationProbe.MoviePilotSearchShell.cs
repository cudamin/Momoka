using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Platform;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Updates;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 同窗 MoviePilot 搜索弹层的搜索区、取消关闭，以及设置页的默认搜索站点。
    /// 通过生产搜索入口与实际按钮驱动，检查主窗宽窄布局、底页保持、选站和断线恢复。
    /// </summary>
    private async Task MoviePilotSearchShellAsync()
    {
        var server = new SearchProbeServer();
        using var fixture = await CreateFixture(server, new AniBtProbeServer()).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        var scale = _root.XamlRoot.RasterizationScale;

        var shell = AddProbeShell(fixture);
        // 弹层已经搬进主窗（2026-12-04），所以这里不再另起一扇窗、也不再动主窗的置顶：
        // 拍屏那一趟 SaveProbeScreenAsync 自己会把窗口提到最前。
        var hostSize = new Windows.Graphics.SizeInt32(
            Microsoft.UI.Windowing.AppWindow.GetFromWindowId(
                Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_window!.Handle)).Size.Width,
            Microsoft.UI.Windowing.AppWindow.GetFromWindowId(
                Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_window!.Handle)).Size.Height);
        try
        {
            // 与同窗搜索那条通过的用例同一姿势：先把窗口定到一档，再让外壳第一次排版。
            await LayoutAtWindowSizeAsync(shell, (int)Math.Round(1050 * scale), (int)Math.Round(850 * scale));
            await (Task)Call(shell, "EnterShellAsync")!;
            var bottomPage = shell.Pages.Content;
            var bottomTag = shell.CurrentTag;
            var backStack = shell.Pages.BackStack.ToArray();
            var forwardStack = shell.Pages.ForwardStack.ToArray();
            Require(bottomPage is not null, "搜索弹层用例没有正常进入底页");

            void RequireBottomPage() => Require(ReferenceEquals(shell.Pages.Content, bottomPage)
                && shell.CurrentTag == bottomTag && shell.Pages.BackStack.SequenceEqual(backStack)
                && shell.Pages.ForwardStack.SequenceEqual(forwardStack), "搜索弹层改变了底页或前进后退历史");

            shell.SearchMoviePilotVersions("测试资源", episode: 2);
            var searchDialog = shell.SearchDialog;
            var view = searchDialog.View;
            var picker = Get<MoviePilotSitePicker>(view, "SearchSitePicker");
            await UntilAsync(() => picker.CurrentDialog is { IsLoaded: true, IsPrimaryButtonEnabled: true } sites
                && sites.ViewModel.Sites.Count == 3);
            Require(!fixture.Settings.MoviePilot.DirectSearchWithDefaultSites && searchDialog.IsOpen
                && !server.Paths.Any(path => path.Contains("search/title", StringComparison.Ordinal)), "首次搜索未等待选站确认");
            var initial = picker.CurrentDialog!;
            Require(initial.PrimaryButtonText == "搜索", "版本选站弹窗没有搜索按钮");
            await SaveProbeScreenAsync("mp-versions-confirm-sites-screen.png", PopupContaining(initial));
            Press(Get<Button>(initial, "CloseSiteDialog"));
            await UntilAsync(() => picker.CurrentDialog is null);
            await LayoutAsync(view);
            _window.Activate();
            RequireSameWindow();
            RequireBottomPage();

            var input = Get<AutoSuggestBox>(view, "SearchInput");
            var query = Descendants(input).OfType<Button>().Single(button => button.Name == "QueryButton");
            Require(searchDialog.IsOpen && input.Text == "测试资源" && !view.ViewModel.Busy
                && !server.Paths.Any(path => path.Contains("search/title", StringComparison.Ordinal)), "取消选站后仍然查询或丢失关键词");
            Press(query);
            await ConfirmVersionSitesAsync();
            await UntilAsync(() => view.ViewModel.IsReady && !view.ViewModel.Busy);
            Require(server.Paths.Count(path => path.Contains("search/title?keyword=", StringComparison.Ordinal)) == 1
                && view.ViewModel.Browser.SelectedEpisode == "E02", "重新确认站点后关键词查询次数不正确或丢失目标集");

            // 页面上那两行字去了（用户 2026-10-30：「移除…搜索框下方…搜索站点」）。
            Require(!Descendants(view).OfType<TextBlock>().Any(text => text.Text == "搜索 MoviePilot 资源"),
                "搜索框上方仍有「搜索 MoviePilot 资源」那行标题");
            Require(input.Header is null or "", "搜索框仍带着 Header 标题");
            // 框与搜索页同高、同一档圆角。
            Require(Math.Abs(input.MinHeight - 36) < 0.5 && input.CornerRadius == new CornerRadius(10),
                $"搜索框未使用最小高度 36、圆角 10 的共享样式：{input.MinHeight} / {input.CornerRadius}");
            RequireSearchRadius(input);
            Require(picker.Visibility == Visibility.Collapsed, "版本搜索中仍出现独立站点入口");

            foreach (var width in new[] { 900, 640, 480 })
            {
                var height = width switch { 900 => 680, 640 => 560, _ => 520 };
                ResizeInspect((int)Math.Round(width * scale), (int)Math.Round(height * scale));
                _window.Activate();
                await LayoutAsync(view);
                await Task.Delay(120);

                var inputBox = Box(view, input);
                var queryBox = Box(view, query);
                Require(inputBox.Width > 200 && inputBox.Height >= 35,
                    $"{width} 宽时搜索框量出来的尺寸不对：{inputBox}");
                Require(queryBox.Right <= inputBox.Right + 1 && queryBox.Top >= inputBox.Top - 1 && queryBox.Bottom <= inputBox.Bottom + 1
                    && queryBox.Width == 64 && queryBox.Height == 32 && query.IsTabStop,
                    $"{width} 宽时搜索按钮位置或尺寸错误：query={queryBox}, input={inputBox}");
                RequireSameWindow();
                RequireBottomPage();

                await SaveProbeScreenAsync($"mp-search-dialog-{width}-screen.png");
            }

            await CloseSearchAsync();
            RequireBottomPage();

            // 挂起响应由服务边界替身控制，点击正常关闭按钮后交付迟到结果。
            var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            server.PendingResource = pending;
            var pendingKeyword = Uri.EscapeDataString("关闭取消搜索");
            shell.SearchMoviePilotVersions("关闭取消搜索");
            await ConfirmVersionSitesAsync();
            await UntilAsync(() => searchDialog.IsOpen && view.ViewModel.Busy
                && server.Paths.Any(path => path.Contains("search/title?keyword=" + pendingKeyword, StringComparison.Ordinal)));
            var pendingToken = CurrentLoadToken(view.ViewModel);
            Require(!pendingToken.IsCancellationRequested, "挂起搜索在关闭弹层前已被取消");
            await CloseSearchAsync();
            Require(pendingToken.IsCancellationRequested && !view.ViewModel.Busy, "关闭搜索弹层没有取消加载状态");
            pending.TrySetResult(Json(Array.Empty<object>()));
            server.PendingResource = null;
            await SettleAsync();
            Require(!searchDialog.IsOpen, "已取消搜索的迟到响应重新打开了弹层");
            RequireBottomPage();

            async Task ConfirmVersionSitesAsync()
            {
                await UntilAsync(() => picker.CurrentDialog is { IsLoaded: true, IsPrimaryButtonEnabled: true } sites
                    && sites.ViewModel.Sites.Count == 3);
                ClickDialogPrimary(picker.CurrentDialog!);
                await UntilAsync(() => picker.CurrentDialog is null);
            }

            var page = CreateMoviePilotSettingsPage(fixture, service);
            await page.ViewModel.ReloadAsync();
            // 夹具把设置页直接挂到主窗。给它独立的不透明底色，避免主页内容透过设置页。
            page.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["EgWindowBrush"];
            _root.Children.Add(page);
            try
            {
                BeginSettingsFixtureVisit(page);
                // 这条是 OnNavigatedTo 里的那根线；直接挂页的夹具不走导航，得自己接上，断线/恢复才看得见。
                page.WatchMoviePilot(service);
                await LayoutAsync(page);
                ResizeInspect((int)Math.Round(1100 * scale), (int)Math.Round(900 * scale));
                page.SelectedCategory = "MoviePilot";
                await LayoutAsync(page);

                var row = page.ViewModel.Sections.SelectMany(section => section.Rows)
                    .OfType<SettingMoviePilotRow>().Single();
                var sites = Descendants(page).OfType<MoviePilotSitePicker>()
                    .Single(picker => picker.Name == "DefaultSearchSites");
                // x:Bind 收的是外面那一截（StackPanel）；选择器自己的 Visibility 一直是 Visible，
                // 被父级收起来才是屏幕上真的没有了。
                var sitesBlock = (FrameworkElement)sites.Parent;
                Require(row.SitesAvailable && sitesBlock.Visibility == Visibility.Visible,
                    "连接可用时设置页没有「默认搜索站点」这一条");
                Require(Get<TextBlock>(sites, "SiteLabel").Text == "默认搜索站点",
                    "设置页站点入口前面的字不是「默认搜索站点」");
                Require(Box(page, sites).Height > 0 && Box(page, sites).Width > 0, "设置页站点入口没有画出来");
                Require(row.SearchSites.Summary == "默认站点", $"设置页站点入口的初始读数不是默认站点：{row.SearchSites.Summary}");
                ToggleSwitch? DirectToggle() => Descendants(page).OfType<ToggleSwitch>()
                    .SingleOrDefault(toggle => toggle.DataContext is SettingToggleRow { Label: "直接按默认站点搜索" });
                var direct = DirectToggle() ?? throw new InvalidOperationException("设置页没有直接搜索开关");
                Require(!direct.IsOn && AutomationProperties.GetName(direct) == "直接按默认站点搜索", "直接搜索默认打开或读屏名称有误");
                await SaveProbeScreenAsync("settings-moviepilot-sites-default-screen.png");
                ((IToggleProvider)new ToggleSwitchAutomationPeer(direct).GetPattern(PatternInterface.Toggle)).Toggle();
                await UntilAsync(() => direct.IsOn && fixture.Settings.MoviePilot.DirectSearchWithDefaultSites);

                // AniBT 下载卡：连接可用且开关打开时露出来，读得到假服务器的下载器与目录；
                // 选完立刻落到服务连接的偏好里，留给 AniBT 下载确认框预选。
                var downloadCard = page.ViewModel.Sections.Single(section =>
                    section.Category == "MoviePilot" && section.Title == "AniBT 下载");
                await UntilAsync(() => downloadCard.Rows.OfType<SettingChoiceRow>()
                    .Any(item => item.Label == "默认下载器" && item.Choices.Count >= 3));
                var downloaderRow = downloadCard.Rows.OfType<SettingChoiceRow>().Single(item => item.Label == "默认下载器");
                var pathRow = downloadCard.Rows.OfType<SettingTextRow>().Single(item => item.Label == "下载目录");
                Require(downloaderRow.Choices.Any(choice => choice.Label == "qBittorrent"),
                    "AniBT 下载卡没有读到假服务器的下载器");
                Require(pathRow.Placeholder == "自动" && pathRow.Text.Length == 0,
                    $"AniBT 下载目录的初始值不是「自动」：{pathRow.Text}");
                pathRow.Text = "/downloads/anime";
                downloaderRow.Selected = downloaderRow.Choices.Single(choice => choice.Label == "qBittorrent");
                await UntilAsync(() =>
                {
                    var saved = service.AniBtDownloadPreference();
                    return saved.Downloader == "qBittorrent" && saved.SavePath == "/downloads/anime";
                });

                // 窄一档的设置窗口里这一条也不能顶出卡片：设置窗口最窄就是 760。
                await LayoutAtWindowSizeAsync(page, (int)Math.Round(760 * scale), (int)Math.Round(900 * scale));
                var narrow = Box(page, sites);
                Require(narrow.Width > 80 && narrow.Right <= page.ActualWidth - 20,
                    $"760 宽设置页里「默认搜索站点」被裁切或顶出卡片：{narrow}，页宽 {page.ActualWidth}");
                await SaveProbeScreenAsync("settings-moviepilot-sites-760-screen.png");
                await LayoutAtWindowSizeAsync(page, (int)Math.Round(1100 * scale), (int)Math.Round(900 * scale));

                var (dialog, opening) = await OpenSiteDialogAsync(sites, "设置页");
                var draft = dialog.ViewModel;
                await UntilAsync(() => draft.Sites.Count == 3);
                Get<CheckBox>(dialog, "UseDefaultSites").IsChecked = false;
                draft.Sites.Single(site => site.Id == 2).Selected = true;
                await UntilAsync(() => dialog.IsPrimaryButtonEnabled);
                ClickDialogPrimary(dialog);
                Require(await opening.WaitAsync(TimeSpan.FromSeconds(15)) == ContentDialogResult.Primary, "设置页站点网格没有以确认关闭");
                await UntilAsync(() => service.SearchSitePreference().SiteIds.Contains(2));
                Require(!service.SearchSitePreference().UseDefault, "设置页选了站点但存下来仍是默认站点");
                await LayoutAsync(page);
                await SaveProbeScreenAsync("settings-moviepilot-sites-screen.png");

                // 断线：这一截整块收起（不是置灰），连接配置和测试按钮照旧在；恢复后原选择跟着回来。
                fixture.Settings.MoviePilot.Enabled = false;
                await UntilAsync(() => !row.SitesAvailable);
                await LayoutAsync(page);
                Require(sitesBlock.Visibility == Visibility.Collapsed, "断线后「默认搜索站点」仍显示");
                Require(DirectToggle() is null && fixture.Settings.MoviePilot.DirectSearchWithDefaultSites, "断线后直接搜索开关仍可见或偏好丢失");
                Require(Descendants(page).OfType<ToggleSwitch>().Any(toggle => toggle.Header as string == "启用"),
                    "断线后连「启用」开关也一起收起了");
                await SaveProbeScreenAsync("settings-moviepilot-sites-offline-screen.png");
                fixture.Settings.MoviePilot.Enabled = true;
                Require(await service.RefreshAvailabilityAsync(), "恢复后 MoviePilot 仍不可用");
                await UntilAsync(() => row.SitesAvailable);
                await LayoutAsync(page);
                Require(sitesBlock.Visibility == Visibility.Visible, "连接恢复后「默认搜索站点」没有回来");
                Require(DirectToggle()?.IsOn == true, "连接恢复后直接搜索开关丢失原值");
                Require(!row.SearchSites.UseDefault && row.SearchSites.Selection?.Ids.Contains(2) == true,
                    "收起再恢复之后原来的站点选择丢了");

                // 设置页选的站点进入同一个 Shell 持有的搜索弹层。
                page.Visibility = Visibility.Collapsed;
                server.Paths.Clear();
                shell.SearchMoviePilotVersions("设置页默认站点");
                await UntilAsync(() => searchDialog.IsOpen && view.ViewModel.IsReady && !view.ViewModel.Busy
                    && server.Paths.Any(path => path.Contains("search/title?keyword=", StringComparison.Ordinal)));
                await LayoutAsync(view);
                Require(ReferenceEquals(shell.SearchDialog, searchDialog), "重开搜索没有复用原来的同窗弹层");
                RequireSameWindow();
                RequireBottomPage();
                Require(server.Paths.Any(path => path.Contains("sites=2", StringComparison.Ordinal)),
                    "设置页选的默认站点没有进入关键词搜索请求");
                Require(picker.CurrentDialog is null && picker.Visibility == Visibility.Collapsed && picker.ViewModel.Summary == "站点乙",
                    "开启直接搜索后仍弹窗或未按设置的默认站点搜索");
                await CloseSearchAsync();
                RequireBottomPage();
            }
            finally
            {
                page.Release();
                // 弹层是独立 popup 根：页面离树之前先关掉，免得后一个用例在主窗口上开弹层时撞到它。
                ClosePopups();
                _root.Children.Remove(page);
            }
        }
        finally
        {
            fixture.Settings.MoviePilot.Enabled = false;
            ClosePopups();
            server.PendingResource?.TrySetResult(Json(Array.Empty<object>()));
            Call(shell, "ReleaseContent");
            Call(shell, "StopMoviePilotMonitoring");
            shell.SignInRoot.Detach();
            _root.Children.Remove(shell);
            ResizeInspect(hostSize.Width, hostSize.Height);
            _window.Activate();
            await SettleAsync();
        }

        async Task CloseSearchAsync()
        {
            var dialog = shell.SearchDialog;
            var close = Descendants(dialog).OfType<Button>().Single(button => button.Name == "SearchDialogClose");
            Require(close.IsEnabled, "搜索弹层的关闭按钮不可操作");
            ((IInvokeProvider)new ButtonAutomationPeer(close).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => !dialog.IsOpen);
        }

        void RequireSameWindow() => Require(ReferenceEquals(shell.SearchDialog.XamlRoot, shell.XamlRoot)
            && ReferenceEquals(shell.SearchDialog.View.XamlRoot, shell.XamlRoot)
            && ReferenceEquals(shell.XamlRoot, _root.XamlRoot), "搜索弹层没有留在主窗 XamlRoot");

        void ClosePopups()
        {
            if (_root.XamlRoot is not { } root) return;
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root)) popup.IsOpen = false;
        }

        Rect Box(FrameworkElement root, FrameworkElement element)
        {
            var origin = element.TransformToVisual(root).TransformPoint(default);
            return new Rect(origin, new Size(element.ActualWidth, element.ActualHeight));
        }
    }

    /// <summary>挂一张真的设置页：连接用夹具里那一个已经验证过的 MoviePilot 服务，其余都是本机隔离件。</summary>
    private SettingsPage CreateMoviePilotSettingsPage(Fixture fixture, MoviePilotService service)
    {
        var fonts = new FontLibrary();
        Field(fonts, "_scan", Task.FromResult(FontCatalogue.Empty));
        var paths = CreateProbePaths("settings-moviepilot-sites");
        var page = new SettingsPage();
        page.ViewModel.Attach(fixture.SettingsService, new ShaderStaging(fixture.Settings), fonts, paths,
            fixture.Launcher, fixture.Startup, new AudioDeviceCatalogue(() => null), () => Task.CompletedTask,
            _ => Task.CompletedTask, () => Task.CompletedTask, service,
            new MoviePilotCredentials(PassthroughSecretProtector.Instance), new UpdateClient(new RejectNetwork()),
            fixture.Capabilities, fixture.Images);
        return page;
    }
}
