using CommunityToolkit.WinUI.Controls;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.Foundation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static void RequireMoviePilotPosterActions(MoviePilotSearchPanel panel, string tag)
    {
        // 仅待核对的电影会同时显示三个动作，不能让折叠的核对键跳过尺寸检查。
        var result = panel.ViewModel.Results.Single(row => row.ReviewVisibility == Visibility.Visible);
        var poster = Descendants(panel).OfType<Grid>().Single(grid => grid.Name == "MediaPoster" && PanelVisible(grid)
            && Descendants(grid).OfType<Button>().Any(button => ReferenceEquals(button.Tag, result)));
        var size = PanelToken<double>("EgPanelPosterActionSize");
        var ink = BrushColor(PanelToken<Brush>("EgOnScrimBrush"));
        var tolerance = 1 / panel.XamlRoot.RasterizationScale;
        foreach (var (name, command) in new[] { ("SearchResources", result.SearchResourcesCommand),
            ("Subscribe", result.SubscribeCommand), ("ReviewMovieSubscription", result.ReviewCommand) })
        {
            var button = PanelPart<Button>(poster, name);
            Require(PanelVisible(button) && button.IsTabStop && button.IsEnabled && ReferenceEquals(button.Command, command)
                && AutomationProperties.GetName(button).Length > 0, $"{tag}/{name} 海报动作不可访问或命令有误");
            RequireDialogActionRadius(button, "EgIconButtonCornerRadius");
            Require(button.Style == PanelToken<Style>("EgPanelPosterActionStyle") && button.Padding == new Thickness(0)
                && button.BorderThickness == new Thickness(0) && button.Background is SolidColorBrush { Color.A: 0 }
                && Math.Abs(button.ActualHeight - size) <= tolerance && Math.Abs(button.ActualWidth - size) <= tolerance,
                $"{tag}/{name} 海报热区 {button.ActualWidth}×{button.ActualHeight} 应为 {size} 见方且无底色与描边");
            var face = PanelPart<ContentPresenter>(button, "ContentPresenter");
            Require(BrushColor(button.Foreground) == ink && button.Content is FontIcon icon && PanelVisible(icon)
                && BrushColor(icon.Foreground) == BrushColor(face.Foreground), $"{tag}/{name} 图标没有继承海报按钮前景");
        }
    }

    private async Task CheckSearchProgressBadgesAsync(string tag)
    {
        var server = new ClientFeaturesServer();
        using var transport = new DelayedSubtitleSearch(server);
        using var fixture = await CreateFixture(transport).SelectDefaultAsync();
        fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true;
        var service = await ConnectMoviePilotAsync(fixture);
        var media = new MoviePilotMedia
        {
            Title = "夏日列车",
            Year = 2026,
            Type = "电影",
            MediaSource = "themoviedb",
            MediaId = "123",
            ConnectionStamp = service.ConnectionStamp
        };
        var dialog = new MoviePilotSearchDialog();
        var card = Get<MoviePilotSearchProgressView>(dialog.Subtitles, "SearchProgress");
        ApplyPosterContrast(dialog, tag);
        ApplyPosterContrast(card, tag);
        _root.Children.Add(dialog);
        try
        {
            var search = dialog.ShowSubtitlesAsync(service, new MoviePilotDetailSearch(media, new(Subtitles: true), null));
            try
            {
                await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await LayoutAsync(dialog);
                var ink = BrushColor(PanelAccentText(tag, selected: false));
                var fill = BrushColor(PanelToken<Brush>("EgAccentSoftBrush"));
                Require(dialog.IsOpen && card.ViewModel.IsActive && card.ViewModel.TitleText == media.Title
                    && card.ViewModel.YearText.Length > 0, $"{tag} 字幕搜索没有显示片名和年份");
                foreach (var value in new[] { card.ViewModel.TitleText, card.ViewModel.YearText })
                {
                    var text = Descendants(card).OfType<TextBlock>().Single(t => PanelVisible(t) && t.Text == value);
                    Require(text.Parent is Border badge && badge.CornerRadius == PanelToken<CornerRadius>("EgCornerBadgeCornerRadius")
                        && BrushColor(badge.Background) == fill && BrushColor(text.Foreground) == ink && ink != fill,
                        $"{tag}/{value} 搜索进度标签应使用 {fill} 底和 {ink} 字，实际文字 {BrushColor(text.Foreground)}");
                }
                await SaveProbeScreenAsync($"poster-{tag}-search-progress.png");
                await CheckPosterViewportAsync(tag, "search", dialog, 640, 560, $"viewport-{tag}-search-short.png",
                    () => Require(dialog.IsOpen && card.ViewModel.IsActive && PanelVisible(card), "缩放窗口时搜索进度被关闭或隐藏"));
            }
            finally { transport.Resume.TrySetResult(true); await search; }
            Require(!card.ViewModel.IsActive && dialog.Subtitles.ViewModel.Subtitles.Single().Title == "字幕示例.zh.srt"
                && server.SubtitleReads == 1 && server.Downloads == 0, $"{tag} 字幕搜索未正常结束或发生下载");
        }
        finally { dialog.Hide(); _root.Children.Remove(dialog); }
    }

    // 等待实际请求到达再截图，不依赖网络延时或进度动画的某一帧。
    private sealed class DelayedSubtitleSearch(ClientFeaturesServer server) : DelegatingHandler(server)
    {
        internal TaskCompletionSource<bool> Entered { get; } = Pending<bool>();
        internal TaskCompletionSource<bool> Resume { get; } = Pending<bool>();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.Contains("/search/subtitle/media/", StringComparison.Ordinal))
            {
                Entered.TrySetResult(true);
                await Resume.Task.WaitAsync(token).ConfigureAwait(false);
            }
            return await base.SendAsync(request, token).ConfigureAwait(false);
        }
    }

    private async Task MoviePilotSearchDialogAsync()
    {
        var mpServer = new AniBtMoviePilotProbeServer();
        var animeServer = new AniBtProbeServer();
        using var fixture = await CreateFixture(mpServer, animeServer).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        var shell = AddProbeShell(fixture);
        MoviePilotDownloadDialog? child = null;
        var scale = _root.XamlRoot.RasterizationScale;
        try
        {
            await LayoutAtWindowSizeAsync(shell, (int)Math.Round(1050 * scale), (int)Math.Round(850 * scale));
            await (Task)Call(shell, "EnterShellAsync")!;
            var bottom = shell.Pages.Content;
            var back = shell.Pages.BackStack.ToArray();
            var forward = shell.Pages.ForwardStack.ToArray();
            var subject = new EmbyItem { Name = "离线示例动画", Type = EmbyItemType.Series };
            ((IShellActions)shell).SearchAniBtVersions(subject);
            var dialog = shell.SearchDialog;
            var panel = dialog.Anime;
            await UntilAsync(() => dialog.IsOpen && panel.ViewModel.IsReady && !panel.ViewModel.Busy
                && panel.ViewModel.Results.Count == 2);
            RequireBottom();
            Require(ReferenceEquals(dialog.XamlRoot, shell.XamlRoot) && panel.Visibility == Visibility.Visible
                && dialog.View.Visibility == Visibility.Collapsed, "AniBT 没有进入同一 XamlRoot 的搜索弹层");
            await LayoutAsync(panel);
            foreach (var width in new[] { 1050, 480 })
            {
                await LayoutAtWindowSizeAsync(dialog, (int)Math.Round(width * scale), (int)Math.Round(850 * scale));
                RequireGeometry();
                RequirePosterControls(dialog, $"AniBT-{width}");
                await SaveProbeScreenAsync($"mp-search-anibt-dialog-{width}.png");
            }
            await LayoutAtWindowSizeAsync(panel, (int)Math.Round(1050 * scale), (int)Math.Round(850 * scale));
            var list = Get<ItemsView>(panel, "AnimeResults");
            await UntilAsync(() => Descendants(list).OfType<ItemContainer>().Any(container => container.Name == "OpenAnimeResources"));
            var animeCard = Descendants(list).OfType<ItemContainer>().First(container => container.Name == "OpenAnimeResources");
            new ItemContainerAutomationPeer(animeCard).Invoke();
            await UntilAsync(() => panel.ViewModel.SelectedAnime?.BgmId == 123 && !panel.ViewModel.Busy
                && panel.ViewModel.Browser.Rows.Count == 3);
            await LayoutAsync(panel);
            var browser = Get<AniBtResourceBrowser>(panel, "ResourceBrowser");
            Get<Segmented>(browser, "ReleaseTabs").SelectedIndex = 1;
            await LayoutAsync(panel);
            var detailScroll = Get<ScrollViewer>(panel, "AnimeDetailScroll");
            detailScroll.ChangeView(null, browser.TransformToVisual(Get<StackPanel>(panel, "AnimeResourcesView")).TransformPoint(new Point()).Y, null, true);
            await LayoutAsync(panel);
            var releases = Get<ItemsRepeater>(browser, "ReleaseList");
            await UntilAsync(() => Descendants(releases).OfType<Expander>().Any());
            var group = Descendants(releases).OfType<Expander>().First();
            group.IsExpanded = true;
            await LayoutAsync(panel);
            var resource = panel.ViewModel.Browser.Rows[0];
            var download = Descendants(releases).OfType<Button>().First(button => button.Name == "DownloadResource"
                && ReferenceEquals(button.Command, resource.DownloadCommand));
            download.StartBringIntoView();
            await LayoutAsync(panel);
            ((IInvokeProvider)new ButtonAutomationPeer(download).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => (child = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<MoviePilotDownloadDialog>().FirstOrDefault()) is not null);
            await UntilAsync(() => !child!.ViewModel.Busy);
            await LayoutAsync(child!);
            Require(dialog.IsOpen && ReferenceEquals(child!.XamlRoot, dialog.XamlRoot) && child.ViewModel.CanSubmit
                && mpServer.MutationAttempts == 0, "AniBT 子下载确认与父弹层冲突或提前写入");
            RequireBottom();
            RequirePosterControls(child!, "mp-search-anibt-child-dialog.png");
            await SaveProbeScreenAsync("mp-search-anibt-child-dialog.png", PopupContaining(child!));
            var cancel = (Button)DialogDismiss.TemplatePart(child!, "CloseButton")!;
            ((IInvokeProvider)new ButtonAutomationPeer(cancel).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => !VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .Any(popup => Descendants(popup.Child).Contains(child!)) && resource.State == MoviePilotDownloadState.Idle);
            child = null;
            Require(dialog.IsOpen && panel.ViewModel.SelectedAnime?.BgmId == 123 && mpServer.MutationAttempts == 0,
                "取消子下载确认关闭了父搜索层、丢失选片或发起下载");
            RequireBottom();

            mpServer.Offline = true;
            Require(!await service.RefreshAvailabilityAsync(), "匿名断线未生效");
            await UntilAsync(() => !dialog.IsOpen && !panel.ViewModel.Busy);
            RequireBottom();
            var requests = animeServer.SearchCount;
            ((IShellActions)shell).SearchAniBtVersions(subject);
            await SettleAsync();
            Require(!dialog.IsOpen && animeServer.SearchCount == requests, "断线时 AniBT 入口仍打开或发出请求");
            mpServer.Offline = false;
            Require(await service.RefreshAvailabilityAsync(), "匿名连接未恢复");
            ((IShellActions)shell).SearchAniBtVersions(subject);
            await UntilAsync(() => dialog.IsOpen && !panel.ViewModel.Busy && panel.ViewModel.Results.Count == 2);
            RequireBottom();

            var delayed = animeServer.DelayNextSearch();
            ((IShellActions)shell).SearchAniBtVersions(new EmbyItem { Name = "延迟请求", Type = EmbyItemType.Series });
            await delayed.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var close = Get<Button>(dialog, "SearchDialogClose");
            ((IInvokeProvider)new ButtonAutomationPeer(close).GetPattern(PatternInterface.Invoke)).Invoke();
            Require(!dialog.IsOpen && !panel.ViewModel.Busy, "关闭按钮未取消父搜索层");
            delayed.Response.TrySetResult(AniBtProbeServer.SearchReply("已取消的迟到动画", 456));
            await SettleAsync();
            Require(!dialog.IsOpen && panel.ViewModel.Results.Count == 0 && panel.ViewModel.Browser.Rows.Count == 0
                && mpServer.MutationAttempts == 0 && fixture.Actions.Plays == 0,
                "关闭后的迟到响应重新打开或回填父搜索层");
            RequireBottom();

            ((IShellActions)shell).SearchAniBtVersions(subject);
            await UntilAsync(() => dialog.IsOpen && !panel.ViewModel.Busy && panel.ViewModel.Results.Count == 2);
            fixture.Settings.MoviePilot.AniBtEnabled = false;
            await UntilAsync(() => !dialog.IsOpen);
            RequireBottom();
            fixture.Settings.MoviePilot.AniBtEnabled = true;
            ((IShellActions)shell).SearchAniBtVersions(subject);
            await UntilAsync(() => dialog.IsOpen && !panel.ViewModel.Busy && panel.ViewModel.Results.Count == 2);
            ((IInvokeProvider)new ButtonAutomationPeer(close).GetPattern(PatternInterface.Invoke)).Invoke();
            Require(!dialog.IsOpen && mpServer.MutationAttempts == 0, "AniBT 恢复后关闭失败或发生写入");

            void RequireBottom() => Require(ReferenceEquals(shell.Pages.Content, bottom)
                && shell.Pages.BackStack.SequenceEqual(back) && shell.Pages.ForwardStack.SequenceEqual(forward),
                "AniBT 同窗流程改变底页或导航历史");

            void RequireGeometry()
            {
                var surface = Get<Border>(dialog, "SearchDialogSurface");
                var title = Get<TextBlock>(dialog, "SearchDialogTitle");
                var content = Get<Grid>(dialog, "SearchDialogContent");
                var commands = Get<Border>(dialog, "SearchDialogCommands");
                var closeButton = Get<Button>(dialog, "SearchDialogClose");
                Require(BrushColor(surface.Background) == BrushColor(commands.Background),
                    "应用内搜索弹窗正文与操作区底色不一致");
                var titleBox = Bounds(title);
                var contentBox = Bounds(content);
                var commandsBox = Bounds(commands);
                var closeBox = Bounds(closeButton);
                Require(surface.ActualWidth <= dialog.ActualWidth - 47 && surface.ActualHeight <= dialog.ActualHeight - 47
                    && titleBox.Left >= 23 && titleBox.Bottom + 11 <= contentBox.Top
                    && contentBox.Bottom <= commandsBox.Top + 1 && closeBox.Top >= commandsBox.Top + 23
                    && closeBox.Right <= surface.ActualWidth - 23 && closeBox.Height is >= 31 and <= 33
                    && ReferenceEquals(closeButton.Style, Application.Current.Resources["EgDialogSecondaryButtonStyle"]),
                    "搜索弹层标题、正文或底栏关闭按钮没有对齐统一弹窗间距与尺寸");
                Rect Bounds(FrameworkElement item) => item.TransformToVisual(surface).TransformBounds(new Rect(0, 0, item.ActualWidth, item.ActualHeight));
            }
        }
        finally
        {
            child?.Hide();
            animeServer.CancelDelays();
            shell.SearchDialog.Hide();
            Call(shell, "ReleaseContent");
            Call(shell, "StopMoviePilotMonitoring");
            shell.SignInRoot.Detach();
            _root.Children.Remove(shell);
        }
    }
}
