using System.Net;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Services;
using Momoka.Shell.Interop;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// Emby 封面「更多」菜单与新增弹窗的匿名离线实跑：真实 LibraryPage 的 PosterCard 通过悬停「更多」按钮
    /// 打开真实 MenuFlyout，点「媒体信息」走真实 <c>ItemCommands.MediaInfo</c> 与按需请求弹出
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
        var topMost = _window!.TopMost;
        ShellPage? shell = null;
        try
        {
            _window.TopMost = true;
            // 电影菜单（含新增行）约 158×821：1100×860 的客户区放不下，底部「媒体信息」「删除」会被窗口裁掉。
            // 加高客户区并把窗口在工作区内居中，让整张菜单落在客户区内；菜单横向仍避开 5%/95% 两侧取样点。
            ResizeProbeClient(1100, 1240);
            CenterProbeWindow();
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
            Require(labels.Contains("媒体信息") && labels.Contains("从头播放") && labels.Contains("从这里播放"),
                "Emby 封面更多菜单缺少新增命令：" + string.Join("、", labels));
            Require(labels.Contains("多选"), "媒体库封面更多菜单缺少多选入口");
            RequirePosterMenu();
            await SaveMenuScreenAsync("emby-card-menu-screen.png", OpenMenuPopup());

            var info = MenuItems().Single(row => row.Tag is ItemCommand.MediaInfo);
            new MenuFlyoutItemAutomationPeer(info).Invoke();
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
            Require(server.MissingRequests == 1 && server.WriteRequests == 0 && fixture.Actions.Plays == 0,
                "合集遗漏项探针多发请求、写入或播放");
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
            _window.TopMost = topMost;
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

    /// <summary>Emby 封面菜单探针的假服务器：两台电影、一条合集、合集遗漏项与按需媒体信息详情。</summary>
    private sealed class EmbyCardMenuProbeServer(byte[] poster)
    {
        public int DetailRequests { get; private set; }
        public int MissingRequests { get; private set; }
        public int WriteRequests { get; private set; }

        public Task<HttpResponseMessage> ReplyAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method != HttpMethod.Get)
            {
                WriteRequests++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            }
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(poster) });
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
    }
}
