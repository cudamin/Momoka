using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Media;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Plex;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;

namespace Momoka.Shell;

/// <summary>
/// Plex 封面与媒体卡片「更多」菜单的匿名离线实跑：真实 PosterCard 的 More 按钮打开真实 MenuFlyout，
/// 从菜单项点击媒体信息、加入播放列表/合集、刷新元数据、确认后扫描、全部播放/随机播放，并核销权限不足、
/// 只读/smart 容器、取消、未知写提示、卡片回收与媒体库多选态。全部走内存假 PMS，未连接真实 PMS 或 plex.tv 账号。
/// </summary>
internal sealed partial class ShellNavigationProbe
{
    private async Task PlexMenuAsync()
    {
        var evidence = new List<object>();
        await PlexMenuMultiSelectFlowAsync(evidence);
        await PlexMenuFullFlowAsync(evidence);
        await PlexMenuReadOnlyFlowAsync(evidence);
        await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "plex-menu-receipt.json"),
            JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
    }

    private async Task PlexMenuFullFlowAsync(List<object> evidence)
    {
        using var fixture = CreateFixture();
        var server = new PlexMenuProbeServer { SplitPages = true };
        fixture.Transport.Reply = server.ReplyAsync;
        fixture.Transport.AllowPlexProfile = true;
        await fixture.SelectAsync("plex-menu.invalid", user: "42", kind: MediaServerKind.Plex);
        var shell = PlexMenuHost();
        var actions = new PlexMenuProbeActions(shell, server);
        var scope = fixture.Session.Capture();
        var movieSeed = scope.Bind(server.MovieSeed());
        var seriesSeed = scope.Bind(server.SeriesSeed());
        var librarySeed = scope.Bind(server.LibrarySeed());
        var smartSeed = scope.Bind(server.SmartPlaylistSeed());
        var moviePoster = new PosterCard { Card = new CardItem(movieSeed, fixture.Images, 240) };
        var seriesPoster = new PosterCard { Card = new CardItem(seriesSeed, fixture.Images, 240) };
        var libraryPoster = new PosterCard { Card = new CardItem(librarySeed, fixture.Images, 240) };
        var smartPoster = new PosterCard { Card = new CardItem(smartSeed, fixture.Images, 240) };
        foreach (var poster in new[] { moviePoster, seriesPoster, libraryPoster, smartPoster })
            poster.ActionRequested += (_, args) => ItemCommands.Handle(fixture.Session, actions, poster, args);
        var movieHost = PosterHost(moviePoster);
        var hosts = new[] { movieHost, PosterHost(seriesPoster), PosterHost(libraryPoster), PosterHost(smartPoster) };
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 24,
            Margin = new Thickness(36, 70, 36, 0)
        };
        foreach (var host in hosts) panel.Children.Add(host);
        var frame = Get<Frame>(shell, "ContentFrame");
        frame.Content = panel;
        ResizeProbeClient(1400, 900);
        _root.Children.Add(shell);
        try
        {
            _window!.Activate();
            await LayoutAsync(shell);
            await UntilAsync(() => new[] { moviePoster, seriesPoster, libraryPoster, smartPoster }
                .All(poster => poster.IsLoaded && poster.ActualWidth > 0 && poster.ActualHeight > 0));

            // 1) 电影菜单：顺序、分隔线、真实展开截图。
            var movieItems = await OpenMenuAsync(moviePoster);
            var movieLabels = movieItems.Select(item => item.Text).ToArray();
            Require(movieItems.FirstOrDefault()?.Tag is ItemCommand.PlayFromBeginning, "Plex 电影菜单缺少从头开始");
            Require(movieItems.Where(item => item.Tag is not ItemCommand.PlayFromBeginning).Select(item => item.Text).SequenceEqual(new[]
            {
                "加入播放列表…", "添加到合集…", "标记为已观看", "刷新元数据", "媒体信息"
            }), "Plex 电影菜单项或顺序不符：" + string.Join('|', movieLabels));
            Require(MenuSeparators() == 1, "Plex 电影菜单应有 1 条分组分隔线");
            RequirePosterMenu();
            await SaveProbeScreenAsync("plex-menu-movie-screen.png", OpenMenuPopups());
            evidence.Add(new { Surface = "movie-menu", Labels = movieLabels, Separators = MenuSeparators() });

            // 2) 从实际菜单点击媒体信息，验证 2 个版本、3 个分段及令牌隔离。
            await ClickMenuItemAsync(moviePoster, "媒体信息");
            var infoDialog = await WaitDialogAsync("媒体信息");
            var summary = Named<TextBlock>(infoDialog, "PlexMediaInfoSummary").Text;
            Require(summary.Contains("共 2 个版本", StringComparison.Ordinal)
                && summary.Contains("3 个文件分段", StringComparison.Ordinal), "媒体信息版本/分段统计不符：" + summary);
            var parts = Descendants(infoDialog).OfType<TextBlock>().Where(text => text.Name == "PlexMediaInfoPart")
                .Select(text => text.Text).ToArray();
            Require(parts.Length == 3, "媒体信息没有为三个 Part 分别列出文件");
            Require(parts[0].Contains("movie-cd1.mkv", StringComparison.Ordinal)
                && parts[1].Contains("movie-cd2a.mp4", StringComparison.Ordinal)
                && parts[2].Contains("movie-cd2b.mp4", StringComparison.Ordinal),
                "媒体信息分段路径或顺序错误：" + string.Join('|', parts));
            Require(!Descendants(infoDialog).OfType<TextBlock>().Any(text =>
                (text.Text ?? "").Contains("offline-fixture-token", StringComparison.Ordinal)),
                "媒体信息弹窗泄露了令牌");
            RequirePosterControls(infoDialog, "plex-menu-media-info-screen.png");
            await SaveProbeScreenAsync("plex-menu-media-info-screen.png", PopupContaining(infoDialog));
            await InvokeMediaCardDialogAsync(infoDialog, "CloseButton");
            await UntilAsync(() => OpenDialogArray().Length == 0);
            evidence.Add(new { Surface = "media-info", Summary = summary, Parts = parts });

            // 3) 加入播放列表：已有列表（只列可编辑视频列表）、新建、未知写不自动重试。
            server.ChangeTotal = true;
            var writesBeforePaging = server.Writes.Count;
            await ClickMenuItemAsync(moviePoster, "加入播放列表…");
            var changedTotal = await WaitToastAsync("加入播放列表失败", InfoBarSeverity.Error);
            Require(server.PlaylistOffsets.SequenceEqual([0, 2]) && server.Writes.Count == writesBeforePaging
                && OpenDialogArray().Length == 0, "分页总数变化时应拒绝展示残缺列表和写入");
            await ClearToastAsync(shell);
            server.ChangeTotal = false;
            await ClickMenuItemAsync(moviePoster, "加入播放列表…");
            var playlistDialog = await WaitDialogAsync("加入播放列表");
            Require(server.PlaylistOffsets.SequenceEqual([0, 2, 0, 2]), "恢复后必须从头按原始条目数翻页");
            evidence.Add(new { Surface = "playlist-recovery", Error = changedTotal, Offsets = server.PlaylistOffsets.ToArray() });
            var playlistCombo = Named<ComboBox>(playlistDialog, "PlexPlaylist");
            Require(playlistCombo.Items.Count == 1
                && playlistCombo.Items[0] is EmbyItem { Name: "我的视频列表" },
                "播放列表弹窗应只列可编辑的视频列表");
            playlistCombo.SelectedIndex = 0;
            await LayoutAsync(playlistDialog);
            RequirePosterControls(playlistDialog, "plex-menu-playlist-dialog-screen.png");
            await SaveProbeScreenAsync("plex-menu-playlist-dialog-screen.png", PopupContaining(playlistDialog));
            await InvokeMediaCardDialogAsync(playlistDialog, "PrimaryButton");
            await UntilAsync(() => server.Writes.Any(write => write == "PUT /playlists/61/items"));
            var playlistToast = await WaitToastAsync("已把「Plex 多版本电影」加入播放列表", InfoBarSeverity.Success);
            await ClearToastAsync(shell);
            evidence.Add(new { Surface = "playlist-existing", Writes = server.Writes.ToArray(), Toast = playlistToast });

            await ClickMenuItemAsync(moviePoster, "加入播放列表…");
            var newPlaylistDialog = await WaitDialogAsync("加入播放列表");
            Named<TextBox>(newPlaylistDialog, "PlexPlaylistName").Text = "离线新建列表";
            await LayoutAsync(newPlaylistDialog);
            await InvokeMediaCardDialogAsync(newPlaylistDialog, "PrimaryButton");
            await UntilAsync(() => server.Writes.Any(write => write == "POST /playlists"));
            var newPlaylistToast = await WaitToastAsync("已新建播放列表「离线新建列表」", InfoBarSeverity.Success);
            await ClearToastAsync(shell);
            evidence.Add(new { Surface = "playlist-new", Writes = server.Writes.ToArray(), Toast = newPlaylistToast });

            server.PlaylistAddFailure = HttpStatusCode.ServiceUnavailable;
            await ClickMenuItemAsync(moviePoster, "加入播放列表…");
            var uncertainPlaylistDialog = await WaitDialogAsync("加入播放列表");
            Named<ComboBox>(uncertainPlaylistDialog, "PlexPlaylist").SelectedIndex = 0;
            await LayoutAsync(uncertainPlaylistDialog);
            var playlistWrites = server.Writes.Count(write => write.StartsWith("PUT /playlists/61/items", StringComparison.Ordinal));
            await InvokeMediaCardDialogAsync(uncertainPlaylistDialog, "PrimaryButton");
            var uncertainPlaylistToast = await WaitToastAsync("未能确认加入播放列表的结果", InfoBarSeverity.Warning);
            Require(server.Writes.Count(write => write.StartsWith("PUT /playlists/61/items", StringComparison.Ordinal))
                == playlistWrites + 1, "未知写被自动重试");
            await ClearToastAsync(shell);
            await ClickMenuItemAsync(moviePoster, "加入播放列表…");
            var readbackToast = await WaitToastAsync("上一次加入播放列表的结果未能确认", InfoBarSeverity.Warning);
            Require(server.PlaylistOffsets.Count == 8, "未知写提示前不应重新读取播放列表");
            Require(OpenDialogArray().Length == 0, "未知写核对提示出现前不应再次打开播放列表弹窗");
            Require(server.Writes.Count(write => write.StartsWith("PUT /playlists/61/items", StringComparison.Ordinal))
                == playlistWrites + 1, "核对提示后仍发送了写入");
            await ClearToastAsync(shell);
            server.PlaylistAddFailure = null;
            evidence.Add(new
            {
                Surface = "playlist-uncertain",
                Toast = uncertainPlaylistToast,
                ReadbackToast = readbackToast,
                Writes = playlistWrites + 1
            });

            // 4) 添加到合集：只列可编辑合集、取消不发写、已有/新建及未知写核对。
            await ClickMenuItemAsync(moviePoster, "添加到合集…");
            var collectionDialog = await WaitDialogAsync("添加到合集");
            Require(server.CollectionOffsets.SequenceEqual([0, 2]), "合集分页应跳过上一页的全部原始条目");
            var collectionList = Named<ListView>(collectionDialog, "List");
            Require(collectionList.Items.Count == 1
                && collectionList.Items[0] is EmbyItem { Name: "假合集" },
                "合集弹窗应只列可编辑的普通合集");
            RequirePosterControls(collectionDialog, "plex-menu-collection-dialog-screen.png");
            await SaveProbeScreenAsync("plex-menu-collection-dialog-screen.png", PopupContaining(collectionDialog));
            await InvokeMediaCardDialogAsync(collectionDialog, "CloseButton");
            await UntilAsync(() => OpenDialogArray().Length == 0);
            Require(!server.Writes.Any(write => write.Contains("/library/collections", StringComparison.Ordinal)),
                "取消合集弹窗仍发送了写入");
            evidence.Add(new
            {
                Surface = "collection-cancel",
                CollectionWrites = server.Writes.Where(write =>
                write.Contains("/library/collections", StringComparison.Ordinal)).ToArray()
            });

            await ClickMenuItemAsync(moviePoster, "添加到合集…");
            var existingCollectionDialog = await WaitDialogAsync("添加到合集");
            Named<ListView>(existingCollectionDialog, "List").SelectedIndex = 0;
            await LayoutAsync(existingCollectionDialog);
            await InvokeMediaCardDialogAsync(existingCollectionDialog, "PrimaryButton");
            await UntilAsync(() => server.Writes.Any(write => write == "PUT /library/collections/90/items"));
            var collectionToast = await WaitToastAsync("已把「Plex 多版本电影」加入合集「假合集」", InfoBarSeverity.Success);
            await ClearToastAsync(shell);

            await ClickMenuItemAsync(moviePoster, "添加到合集…");
            var newCollectionDialog = await WaitDialogAsync("添加到合集");
            Named<TextBox>(newCollectionDialog, "NewBox").Text = "离线新建合集";
            await LayoutAsync(newCollectionDialog);
            await InvokeMediaCardDialogAsync(newCollectionDialog, "PrimaryButton");
            await UntilAsync(() => server.Writes.Any(write => write == "POST /library/collections"));
            var newCollectionToast = await WaitToastAsync("已新建合集「离线新建合集」", InfoBarSeverity.Success);
            await ClearToastAsync(shell);

            server.CollectionWriteFailure = HttpStatusCode.ServiceUnavailable;
            await ClickMenuItemAsync(moviePoster, "添加到合集…");
            var uncertainCollectionDialog = await WaitDialogAsync("添加到合集");
            Named<ListView>(uncertainCollectionDialog, "List").SelectedIndex = 0;
            await LayoutAsync(uncertainCollectionDialog);
            var collectionWrites = server.Writes.Count(write => write.StartsWith("PUT /library/collections/90/items", StringComparison.Ordinal));
            await InvokeMediaCardDialogAsync(uncertainCollectionDialog, "PrimaryButton");
            var uncertainCollectionToast = await WaitToastAsync("未能确认加入合集的结果", InfoBarSeverity.Warning);
            Require(server.Writes.Count(write => write.StartsWith("PUT /library/collections/90/items", StringComparison.Ordinal))
                == collectionWrites + 1, "合集未知写被自动重试");
            await ClearToastAsync(shell);
            await ClickMenuItemAsync(moviePoster, "添加到合集…");
            var collectionReadback = await WaitToastAsync("上一次加入合集的结果未能确认", InfoBarSeverity.Warning);
            Require(server.CollectionOffsets.Count == 8 && server.Writes.Count(write => write.StartsWith(
                "PUT /library/collections/90/items", StringComparison.Ordinal)) == collectionWrites + 1,
                "未知写提示前不应重读或重写合集");
            Require(OpenDialogArray().Length == 0, "合集未知写核对提示出现前不应再次打开合集弹窗");
            await ClearToastAsync(shell);
            server.CollectionWriteFailure = null;
            evidence.Add(new
            {
                Surface = "collection",
                Offsets = server.CollectionOffsets.ToArray(),
                Toast = collectionToast,
                NewToast = newCollectionToast,
                UncertainToast = uncertainCollectionToast,
                ReadbackToast = collectionReadback
            });

            // 5) 刷新元数据：确认后 PUT，无二次确认；权限不足时不发写并给出错误提示。
            await ClickMenuItemAsync(moviePoster, "刷新元数据");
            await UntilAsync(() => server.RefreshCalls == 1);
            var refreshToast = await WaitToastAsync("已请求刷新「Plex 多版本电影」的元数据", InfoBarSeverity.Success);
            Require(server.Writes.Contains("PUT /library/metadata/10/refresh"), "刷新元数据没有走 PUT 路由");
            Require(server.Requests.All(request => !request.Contains("offline-fixture-token", StringComparison.Ordinal)),
                "令牌进入了请求 URL");
            await ClearToastAsync(shell);
            evidence.Add(new { Surface = "refresh", Toast = refreshToast, RefreshCalls = server.RefreshCalls });

            server.Caps = new PlexMenuCapabilities(true, true, true, false, false, false, false, false);
            actions.MenuOverride = new PlexMenuCapabilities(true, true, true, true, true, true, true, true);
            await ClickMenuItemAsync(moviePoster, "刷新元数据");
            var refreshDenied = await WaitToastAsync("刷新元数据失败", InfoBarSeverity.Error);
            Require(server.RefreshCalls == 1, "权限不足时仍发送了刷新元数据写入");
            Require(refreshDenied.Contains("刷新元数据", StringComparison.Ordinal), "刷新权限不足提示缺少原因");
            await ClearToastAsync(shell);
            evidence.Add(new { Surface = "refresh-denied", Toast = refreshDenied, RefreshCalls = server.RefreshCalls });
            server.Caps = new PlexMenuCapabilities(true, true, true, true, true, true, true, true);
            actions.MenuOverride = null;

            // 6) 媒体库分区：菜单有打开与扫描，扫描先二次确认，取消不写，确认后 GET 刷新。
            var libraryItems = await OpenMenuAsync(libraryPoster);
            var libraryLabels = libraryItems.Select(item => item.Text).ToArray();
            Require(libraryLabels.SequenceEqual(new[] { "打开", "扫描媒体库文件" }),
                "Plex 媒体库卡片菜单应有打开与扫描：" + string.Join('|', libraryLabels));
            Require(MenuSeparators() == 1, "Plex 媒体库菜单应有 1 条分隔线");
            RequirePosterMenu();
            await SaveProbeScreenAsync("plex-menu-library-screen.png", OpenMenuPopups());
            await ClickMenuItemAsync(libraryPoster, "扫描媒体库文件");
            var scanDialog = await WaitDialogAsync("扫描媒体库文件");
            RequirePosterControls(scanDialog, "plex-menu-scan-confirm-screen.png");
            await SaveProbeScreenAsync("plex-menu-scan-confirm-screen.png", PopupContaining(scanDialog));
            await InvokeMediaCardDialogAsync(scanDialog, "CloseButton");
            await UntilAsync(() => OpenDialogArray().Length == 0);
            Require(server.ScanCalls == 0, "取消扫描确认后仍发送了请求");

            await ClickMenuItemAsync(libraryPoster, "扫描媒体库文件");
            var scanConfirm = await WaitDialogAsync("扫描媒体库文件");
            await InvokeMediaCardDialogAsync(scanConfirm, "PrimaryButton");
            await UntilAsync(() => server.ScanCalls == 1);
            var scanToast = await WaitToastAsync("已请求扫描「Plex 媒体库」的媒体库文件", InfoBarSeverity.Success);
            Require(server.Requests.Any(request => request.StartsWith("GET ", StringComparison.Ordinal)
                && request.EndsWith("/library/sections/1/refresh", StringComparison.Ordinal)), "扫描媒体库没有走 GET 刷新路由");
            await ClearToastAsync(shell);

            server.Caps = new PlexMenuCapabilities(true, true, true, false, false, false, false, false);
            actions.MenuOverride = new PlexMenuCapabilities(true, true, true, true, true, true, true, true);
            await ClickMenuItemAsync(libraryPoster, "扫描媒体库文件");
            var scanDeniedConfirm = await WaitDialogAsync("扫描媒体库文件");
            await InvokeMediaCardDialogAsync(scanDeniedConfirm, "PrimaryButton");
            var scanDenied = await WaitToastAsync("扫描媒体库文件失败", InfoBarSeverity.Error);
            Require(server.ScanCalls == 1, "扫描权限不足时仍发送了刷新请求");
            await ClearToastAsync(shell);
            server.Caps = new PlexMenuCapabilities(true, true, true, true, true, true, true, true);
            actions.MenuOverride = null;
            evidence.Add(new
            {
                Surface = "scan",
                Screen = "plex-menu-scan-confirm-screen.png",
                Toast = scanToast,
                DeniedToast = scanDenied,
                ScanCalls = server.ScanCalls
            });

            // 7) 电视剧：全部播放/随机播放走队列展开与容器分页头。
            var seriesItems = await OpenMenuAsync(seriesPoster);
            var seriesLabels = seriesItems.Select(item => item.Text).ToArray();
            Require(seriesLabels.SequenceEqual(new[]
            {
                "全部播放", "随机播放", "加入播放列表…", "添加到合集…", "标记为已观看", "刷新元数据"
            }), "Plex 剧集菜单项或顺序不符：" + string.Join('|', seriesLabels));
            RequirePosterMenu();
            await SaveProbeScreenAsync("plex-menu-series-screen.png", OpenMenuPopups());
            await ClickMenuItemAsync(seriesPoster, "全部播放");
            await UntilAsync(() => actions.PlayedQueues.Count == 1);
            Require(actions.PlayedFirst[0] == "40" && actions.PlayedQueues[0].SequenceEqual(new[] { "40", "41" }),
                "全部播放没有按季集顺序展开：" + string.Join(',', actions.PlayedQueues[0]));
            Require(server.ChildHeaders.Count == 2
                && server.ChildHeaders.All(headers => headers == ("0", "200")),
                "Plex 队列展开没有携带分页头：" + string.Join('|', server.ChildHeaders));
            await ClickMenuItemAsync(seriesPoster, "随机播放");
            await UntilAsync(() => actions.PlayedQueues.Count == 2);
            Require(actions.PlayedQueues[1].Order().SequenceEqual(new[] { "40", "41" }),
                "随机播放队列内容不完整：" + string.Join(',', actions.PlayedQueues[1]));
            evidence.Add(new
            {
                Surface = "series-play",
                Queue = actions.PlayedQueues[0],
                Shuffled = actions.PlayedQueues[1],
                ChildHeaders = server.ChildHeaders.Select(headers => headers.Item1 + "/" + headers.Item2).ToArray()
            });

            // 8) 只读/smart 播放列表：仍可播放与打开，但不出现编辑、删除或合集入口。
            var smartItems = await OpenMenuAsync(smartPoster);
            var smartLabels = smartItems.Select(item => item.Text).ToArray();
            Require(smartLabels.SequenceEqual(new[] { "全部播放", "随机播放", "打开" }),
                "只读/smart 播放列表菜单不应出现编辑或删除：" + string.Join('|', smartLabels));
            RequirePosterMenu();
            await SaveProbeScreenAsync("plex-menu-smart-playlist-screen.png", OpenMenuPopups());
            await CloseMenusAsync();
            evidence.Add(new { Surface = "smart-playlist", Labels = smartLabels });

            // 9) 卡片回收：弹窗打开期间海报卸载，弹窗收起且不发送写入。
            await ClickMenuItemAsync(moviePoster, "加入播放列表…");
            var recycleDialog = await WaitDialogAsync("加入播放列表");
            var beforeRecycle = server.Writes.Count;
            panel.Children.Remove(movieHost);
            await UntilAsync(() => OpenDialogArray().Length == 0);
            Require(server.Writes.Count == beforeRecycle, "卡片回收后仍发送了清单写入");
            evidence.Add(new { Surface = "card-recycle", DialogClosed = true, Writes = server.Writes.Count });
        }
        finally
        {
            Get<DispatcherTimer>(shell, "_toast").Stop();
            frame.Content = null;
            _root.Children.Remove(shell);
        }

        async Task<MenuFlyoutItem[]> OpenMenuAsync(PosterCard poster)
        {
            await CloseMenusAsync();
            // 写入提示可能先于 ContentDialog 的退出动画出现。等模板还完焦点再走下一次键盘入口。
            await UntilAsync(() => OpenDialogArray().Length == 0);
            await LayoutAsync(poster);
            // 弹窗可能把焦点还给同一张海报。原地改变焦点来源不一定触发 GotFocus，
            // 模拟键盘从另一张卡片重新进入，再验证真实的操作层、命中和更多按钮。
            var neighbor = hosts.First(host => !ReferenceEquals(host.Content, poster));
            Require(neighbor.Focus(FocusState.Keyboard), "无法移到相邻的海报");
            await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(poster.XamlRoot), neighbor)
                && neighbor.FocusState == FocusState.Keyboard);
            await WaitForDiagnosticsFrameAsync();
            await FocusPosterActionsAsync(poster);
            var more = Get<Button>(poster, "MoreButton");
            new ButtonAutomationPeer(more).Invoke();
            MenuFlyoutItem[] items = [];
            await UntilAsync(() =>
            {
                items = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                    .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>().ToArray();
                return items.Length > 0;
            });
            var presenter = await WaitPlexMenuLayoutAsync();
            RequireStreamlinedItemMenu(items, poster.Card!.Item);
            var bounds = presenter.TransformToVisual(_root).TransformBounds(
                new Windows.Foundation.Rect(0, 0, presenter.ActualWidth, presenter.ActualHeight));
            Require(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= _root.ActualWidth + 1
                && bounds.Bottom <= _root.ActualHeight + 1, "Plex 更多菜单超出窗口：" + bounds);
            return items;
        }

        async Task ClickMenuItemAsync(PosterCard poster, string label)
        {
            var items = await OpenMenuAsync(poster);
            var target = items.FirstOrDefault(item => item.Text == label);
            Require(target is not null, $"Plex 菜单缺少「{label}」，实际：{string.Join('|', items.Select(item => item.Text))}");
            new MenuFlyoutItemAutomationPeer(target!).Invoke();
            // 离线队列回执可能早于菜单关闭。让 Flyout 完成自己的退出和焦点还原，避免下次打开时强关 Popup。
            await UntilAsync(() => OpenMenuPopups().Length == 0);
        }

        async Task<ContentDialog> WaitDialogAsync(string title)
        {
            ContentDialog? dialog = null;
            await UntilAsync(() =>
            {
                dialog = OpenDialogArray().FirstOrDefault(value =>
                    value.Title is string valueTitle && valueTitle.Contains(title, StringComparison.Ordinal));
                return dialog is not null && dialog.Visibility == Visibility.Visible;
            });
            dialog!.ApplyTemplate();
            await LayoutAsync(dialog!);
            return dialog!;
        }

        async Task<string> WaitToastAsync(string contains, InfoBarSeverity severity)
        {
            var toast = Get<InfoBar>(shell, "Toast");
            await UntilAsync(() => toast.IsOpen && toast.Message.Contains(contains, StringComparison.Ordinal));
            await LayoutAsync(toast);
            Require(toast.Severity == severity, $"提示级别不符：预期 {severity}，实际 {toast.Severity}（{toast.Message}）");
            return toast.Message;
        }

        async Task ClearToastAsync(ShellPage host)
        {
            var toast = Get<InfoBar>(host, "Toast");
            Get<DispatcherTimer>(host, "_toast").Stop();
            toast.IsOpen = false;
            await LayoutAsync(host);
        }

        ContentDialog[] OpenDialogArray() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>().Distinct().ToArray();

        int MenuSeparators() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutSeparator>().Count();

        async Task CloseMenusAsync()
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .Where(popup => Descendants(popup.Child).OfType<MenuFlyoutPresenter>().Any()).ToArray())
                popup.IsOpen = false;
            await UntilAsync(() => !VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutPresenter>().Any());
        }
    }

    private async Task<MenuFlyoutPresenter> WaitPlexMenuLayoutAsync()
    {
        // 菜单项有了标签时，Popup 还可能处在首次测量之前。等待真实模板完成布局再读尺寸。
        MenuFlyoutPresenter? presenter = null;
        await UntilAsync(() =>
        {
            presenter = OpenMenuPopups().SelectMany(popup => Descendants(popup.Child))
                .OfType<MenuFlyoutPresenter>().SingleOrDefault();
            return presenter is not null && PanelVisible(presenter);
        });
        await LayoutAsync(presenter!);
        Require(PanelVisible(presenter!), "Plex 更多菜单没有可截图的实际尺寸");
        return presenter!;
    }

    private async Task PlexMenuReadOnlyFlowAsync(List<object> evidence)
    {
        using var fixture = CreateFixture();
        var server = new PlexMenuProbeServer
        {
            Caps = new PlexMenuCapabilities(true, true, true, false, false, false, false, false)
        };
        fixture.Transport.Reply = server.ReplyAsync;
        fixture.Transport.AllowPlexProfile = true;
        await fixture.SelectAsync("plex-menu-ro.invalid", user: "42", kind: MediaServerKind.Plex);
        var shell = PlexMenuHost();
        var actions = new PlexMenuProbeActions(shell, server);
        var scope = fixture.Session.Capture();
        var poster = new PosterCard { Card = new CardItem(scope.Bind(server.MovieSeed()), fixture.Images, 240) };
        poster.ActionRequested += (_, args) => ItemCommands.Handle(fixture.Session, actions, poster, args);
        var frame = Get<Frame>(shell, "ContentFrame");
        frame.Content = new StackPanel { Margin = new Thickness(36, 70, 36, 0), Children = { PosterHost(poster) } };
        ResizeProbeClient(760, 900);
        _root.Children.Add(shell);
        try
        {
            _window!.Activate();
            await LayoutAsync(shell);
            await UntilAsync(() => poster.IsLoaded && poster.ActualWidth > 0 && poster.ActualHeight > 0);
            await FocusPosterActionsAsync(poster);
            new ButtonAutomationPeer(Get<Button>(poster, "MoreButton")).Invoke();
            MenuFlyoutItem[] items = [];
            await UntilAsync(() =>
            {
                items = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                    .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>().ToArray();
                return items.Length > 0;
            });
            var labels = items.Select(item => item.Text).ToArray();
            RequireStreamlinedItemMenu(items, poster.Card!.Item);
            Require(items.Select(item => item.Tag).SequenceEqual(new object[] { ItemCommand.PlayFromBeginning, ItemCommand.MediaInfo }),
                "只读共享用户不应看到标记已看、清单、刷新或扫描：" + string.Join('|', labels));
            await WaitPlexMenuLayoutAsync();
            RequirePosterMenu();
            await SaveProbeScreenAsync("plex-menu-readonly-movie-screen.png", OpenMenuPopups());
            evidence.Add(new { Surface = "readonly-movie-menu", Labels = labels });
        }
        finally
        {
            Get<DispatcherTimer>(shell, "_toast").Stop();
            frame.Content = null;
            _root.Children.Remove(shell);
        }
    }

    private async Task PlexMenuMultiSelectFlowAsync(List<object> evidence)
    {
        using var fixture = CreateFixture();
        var server = new DiscoveryFiltersServer(await FixtureImageAsync(400, 600));
        fixture.Transport.Reply = server.ReplyAsync;
        await fixture.SelectAsync("plex-menu-multi.invalid", kind: MediaServerKind.Plex);
        fixture.Settings.AggregateMode = false;
        fixture.Actions.PlexMenu = PlexMenuCapabilities.None;
        var scope = fixture.Session.Capture();
        var frame = AddProbeFrame();
        LibraryPage? page = null;
        try
        {
            ResizeProbeClient(1280, 900);
            page = NavigateLibrary(frame, fixture.LibraryRoot("匿名 Plex 影片库", "1", "movies", scope));
            await UntilAsync(() => page.IsReady && !page.ViewModel.Busy);
            var wall = Get<ItemsView>(page, "CardWall");
            var container = Descendants(wall).OfType<ItemContainer>().First(value => value.Child is PosterCard { Card: not null });
            var card = (PosterCard)container.Child;
            // 匿名剧集只剩多选入口，退出选择必须重新计算它的可用性。
            card.Card!.Item.Type = EmbyItemType.Series;
            fixture.Session.NotifyPermissionsChanged(scope);
            await WaitForDiagnosticsFrameAsync();
            await FocusPosterActionsAsync(card);
            new ButtonAutomationPeer(Get<Button>(card, "MoreButton")).Invoke();
            MenuFlyoutItem? select = null;
            await UntilAsync(() => (select = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>()
                .FirstOrDefault(item => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(item) == "LibrarySelectItem")) is not null);
            var labels = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>().Select(item => item.Text).ToArray();
            Require(labels.SequenceEqual(new[] { "多选" }), "Plex 匿名剧集应只保留多选入口：" + string.Join('|', labels));
            new MenuFlyoutItemAutomationPeer(select!).Invoke();
            var count = Get<TextBlock>(page, "LibrarySelectionCount");
            await UntilAsync(() => wall.SelectedItems.Count == 1 && count.ActualHeight > 0);
            await LayoutAsync(count);
            await SaveProbeScreenAsync("plex-menu-multiselect-screen.png");
            evidence.Add(new { Surface = "multiselect", Labels = labels, Selected = wall.SelectedItems.Count });
            fixture.Session.NotifyPermissionsChanged(scope);
            await WaitForDiagnosticsFrameAsync();
            Require(card.Card.MoreVisibility == Visibility.Collapsed, "多选期间权限更新后应收起普通更多入口");
            new AppBarButtonAutomationPeer(Get<AppBarButton>(page, "LibraryEndSelection")).Invoke();
            await UntilAsync(() => !card.Card.IsSelecting && wall.SelectedItems.Count == 0);
            await WaitForDiagnosticsFrameAsync();
            Require(card.Card.MoreVisibility == Visibility.Visible, "退出多选后未恢复唯一的更多入口");
            await FocusPosterActionsAsync(card);
            new ButtonAutomationPeer(Get<Button>(card, "MoreButton")).Invoke();
            await UntilAsync(() => OpenMenuPopups().SelectMany(popup => Descendants(popup.Child))
                .OfType<MenuFlyoutItem>().Any(item => item.Text == "多选"));
            await SaveProbeScreenAsync("plex-menu-multiselect-restored-screen.png", OpenMenuPopups());
            foreach (var popup in OpenMenuPopups()) popup.IsOpen = false;
            await UntilAsync(() => OpenMenuPopups().Length == 0);
            Require(fixture.Actions.Plays == 0, "多选入口验证不得起播");
            evidence.Add(new { Surface = "multiselect-restored", MoreVisible = true, Plays = fixture.Actions.Plays });
        }
        finally
        {
            ClearAndRemoveProbeFrame(frame, page);
        }
    }

    private static T Named<T>(DependencyObject root, string name) where T : FrameworkElement =>
        Descendants(root).OfType<T>().FirstOrDefault(element => element.Name == name)
        ?? throw new InvalidOperationException("找不到对话框控件：" + name);

    private static Button PosterHost(PosterCard poster) => new()
    {
        Content = poster,
        Padding = new Thickness(0),
        BorderThickness = new Thickness(0),
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        MinWidth = 0,
        MinHeight = 0
    };

    private static ShellPage PlexMenuHost()
    {
        var shell = new ShellPage();
        Get<FrameworkElement>(shell, "SignIn").Visibility = Visibility.Collapsed;
        Get<FrameworkElement>(shell, "ContentHost").Visibility = Visibility.Visible;
        return shell;
    }

    private sealed class PlexMenuProbeServer
    {
        internal const string Token = "offline-fixture-token";
        public PlexMenuCapabilities Caps { get; set; } = new(true, true, true, true, true, true, true, true);
        public HttpStatusCode? RefreshFailure { get; set; }
        public HttpStatusCode? PlaylistAddFailure { get; set; }
        public HttpStatusCode? CollectionWriteFailure { get; set; }
        public int RefreshCalls { get; private set; }
        public int ScanCalls { get; private set; }
        public bool SplitPages { get; init; }
        public bool ChangeTotal { get; set; }
        public List<int> PlaylistOffsets { get; } = [];
        public List<int> CollectionOffsets { get; } = [];
        public List<string> Writes { get; } = [];
        public List<string> Requests { get; } = [];
        public List<(string Start, string Size)> ChildHeaders { get; } = [];

        public EmbyItem MovieSeed() => new()
        {
            Id = "10",
            Name = "Plex 多版本电影",
            Type = EmbyItemType.Movie,
            PlexSectionId = "1",
            RunTimeTicks = 7200_000_000,
            UserData = new EmbyUserData { Played = false }
        };

        public EmbyItem SeriesSeed() => new()
        {
            Id = "30",
            Name = "Plex 离线剧集",
            Type = EmbyItemType.Series,
            PlexSectionId = "2",
            ChildCount = 2,
            UserData = new EmbyUserData { UnplayedItemCount = 2 }
        };

        public EmbyItem LibrarySeed() => new()
        {
            Id = "1",
            Name = "Plex 媒体库",
            Type = EmbyItemType.CollectionFolder,
            CollectionType = "movies",
            PlexSectionId = "1"
        };

        public EmbyItem SmartPlaylistSeed() => new()
        {
            Id = "64",
            Name = "只读智能列表",
            Type = EmbyItemType.Playlist,
            PlexPlaylistType = "video",
            PlexSmart = true,
            PlexReadOnly = true
        };

        public Task<HttpResponseMessage> ReplyAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            var path = uri.AbsolutePath;
            Require(!uri.AbsoluteUri.Contains(Token, StringComparison.Ordinal), "Plex 令牌进入 URL：" + uri);
            if (uri.Host == "plex.tv")
            {
                Require(request.Method == HttpMethod.Get && path == "/api/v2/user", "Plex 账号请求端点不符");
                Require(request.Headers.TryGetValues("X-Plex-Token", out var profileTokens) && profileTokens.Single() == Token,
                    "Plex 账号资料请求缺少令牌头");
                return ReplyText("{\"id\":42,\"anonymous\":false}");
            }
            Require(uri.Host.EndsWith(".invalid", StringComparison.Ordinal), "Plex 探针拒绝真实网络目标");
            if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal)
                || path.EndsWith("/api/v1/sys/version", StringComparison.Ordinal))
                return Reply(new(HttpStatusCode.NotFound));
            // 身份发现和恢复探针本身允许匿名；其余 Plex API 请求必须把令牌放在请求头里。
            if (path.EndsWith("/identity", StringComparison.Ordinal))
                return Reply(Json(new
                {
                    MediaContainer = new { machineIdentifier = "plex-menu-machine", version = "1.41.2" }
                }));
            if (path.EndsWith("/library/sections", StringComparison.Ordinal))
                return Reply(Json(new { MediaContainer = new { Directory = Array.Empty<object>() } }));
            Require(request.Headers.TryGetValues("X-Plex-Token", out var tokens) && tokens.Contains(Token),
                "Plex 请求缺少令牌头：" + path);
            Requests.Add(request.Method.Method + " " + path);
            if (path.EndsWith("/media/providers", StringComparison.Ordinal))
                return Reply(Json(Provider(Caps)));
            if (path.EndsWith("/library/metadata/10/refresh", StringComparison.Ordinal))
            {
                Require(request.Method == HttpMethod.Put, "刷新元数据必须使用 PUT");
                Require(string.IsNullOrEmpty(uri.Query), "刷新元数据地址不应携带查询或令牌");
                RefreshCalls++;
                Writes.Add("PUT /library/metadata/10/refresh");
                if (RefreshFailure is { } failure) return Reply(new(failure));
                return Reply(Json(new { MediaContainer = new { } }));
            }
            if (path.EndsWith("/library/sections/1/refresh", StringComparison.Ordinal))
            {
                Require(request.Method == HttpMethod.Get, "扫描媒体库必须使用 GET 刷新路由");
                Require(string.IsNullOrEmpty(uri.Query), "扫描元数据地址不应携带查询或令牌");
                ScanCalls++;
                return Reply(new(HttpStatusCode.NoContent));
            }
            if (path.EndsWith("/library/metadata/30/children", StringComparison.Ordinal))
            {
                RecordChildHeaders(request);
                return Reply(Json(new
                {
                    MediaContainer = new
                    {
                        totalSize = 1,
                        Metadata = new[]
                        {
                            new { ratingKey = "31", type = "season", title = "第 1 季", index = 1,
                                leafCount = 2, viewedLeafCount = 0, librarySectionID = 2 }
                        }
                    }
                }));
            }
            if (path.EndsWith("/library/metadata/31/children", StringComparison.Ordinal))
            {
                RecordChildHeaders(request);
                var start = Header(request, "X-Plex-Container-Start", 0);
                var size = Header(request, "X-Plex-Container-Size", 200);
                var episodes = Enumerable.Range(1, 2).Where(index => index > start && index <= start + size)
                    .Select(index => new
                    {
                        ratingKey = (39 + index).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        type = "episode",
                        title = "第 " + index + " 集",
                        index,
                        librarySectionID = 2,
                        parentRatingKey = "31",
                        grandparentRatingKey = "30"
                    }).ToArray();
                return Reply(Json(new { MediaContainer = new { totalSize = 2, Metadata = episodes } }));
            }
            if (path.EndsWith("/library/metadata/10", StringComparison.Ordinal))
                return Reply(Json(MovieMetadata()));
            if (path.EndsWith("/playlists/all", StringComparison.Ordinal))
                return ContainerPage(request, PlaylistOffsets,
                [
                    new { ratingKey = "61", type = "playlist", playlistType = "video", title = "我的视频列表",
                        smart = false, readOnly = false, librarySectionID = "1" },
                    new { ratingKey = "62", type = "playlist", playlistType = "video", title = "只读共享列表",
                        smart = false, readOnly = true, librarySectionID = "1" },
                    new { ratingKey = "63", type = "playlist", playlistType = "audio", title = "音乐列表",
                        smart = false, readOnly = false, librarySectionID = "1" },
                    new { ratingKey = "64", type = "playlist", playlistType = "video", title = "智能列表",
                        smart = true, readOnly = false, librarySectionID = "1" }
                ]);
            if (path.EndsWith("/playlists/61", StringComparison.Ordinal))
                return Reply(Json(new
                {
                    MediaContainer = new
                    {
                        Metadata = new[]
                        {
                            new { ratingKey = "61", type = "playlist", playlistType = "video", title = "我的视频列表",
                                smart = false, readOnly = false, librarySectionID = "1" }
                        }
                    }
                }));
            if (path.EndsWith("/playlists/61/items", StringComparison.Ordinal))
            {
                Require(request.Method == HttpMethod.Put, "往已有播放列表添加必须使用 PUT");
                Writes.Add("PUT /playlists/61/items");
                if (PlaylistAddFailure is { } failure) return Reply(new(failure));
                return Reply(Json(new { MediaContainer = new { } }));
            }
            if (path.EndsWith("/playlists", StringComparison.Ordinal))
            {
                Require(request.Method == HttpMethod.Post, "新建播放列表必须使用 POST");
                Writes.Add("POST /playlists");
                if (PlaylistAddFailure is { } failure) return Reply(new(failure));
                return Reply(Json(new
                {
                    MediaContainer = new
                    {
                        Metadata = new[]
                        {
                            new { ratingKey = "65", type = "playlist", playlistType = "video",
                                title = Query(request, "title") ?? "新建列表", smart = false, readOnly = false,
                                librarySectionID = "1" }
                        }
                    }
                }));
            }
            if (path.EndsWith("/library/sections/1/collections", StringComparison.Ordinal))
                return ContainerPage(request, CollectionOffsets,
                [
                    new { ratingKey = "90", type = "collection", title = "假合集", librarySectionID = "1",
                        subtype = "movie", smart = false, readOnly = false },
                    new { ratingKey = "91", type = "collection", title = "只读合集", librarySectionID = "1",
                        subtype = "movie", smart = false, readOnly = true },
                    new { ratingKey = "92", type = "collection", title = "智能合集", librarySectionID = "1",
                        subtype = "movie", smart = true, readOnly = false }
                ]);
            if (path.EndsWith("/library/collections/90", StringComparison.Ordinal))
                return Reply(Json(new
                {
                    MediaContainer = new
                    {
                        Metadata = new[]
                        {
                            new { ratingKey = "90", type = "collection", title = "假合集", librarySectionID = "1",
                                subtype = "movie", smart = false, readOnly = false }
                        }
                    }
                }));
            if (path.EndsWith("/library/collections/90/items", StringComparison.Ordinal))
            {
                Require(request.Method == HttpMethod.Put, "往已有合集添加必须使用 PUT");
                Writes.Add("PUT /library/collections/90/items");
                if (CollectionWriteFailure is { } failure) return Reply(new(failure));
                return Reply(Json(new { MediaContainer = new { } }));
            }
            if (path.EndsWith("/library/collections", StringComparison.Ordinal))
            {
                Require(request.Method == HttpMethod.Post, "新建合集必须使用 POST");
                Writes.Add("POST /library/collections");
                if (CollectionWriteFailure is { } failure) return Reply(new(failure));
                return Reply(Json(new
                {
                    MediaContainer = new
                    {
                        Metadata = new[]
                        {
                            new { ratingKey = "95", type = "collection",
                                title = Query(request, "title") ?? "新建合集", librarySectionID = "1",
                                subtype = "movie", smart = false, readOnly = false }
                        }
                    }
                }));
            }
            Require(path is "/media" or "/media/" || path.EndsWith("/media", StringComparison.Ordinal)
                || path.EndsWith("/media/", StringComparison.Ordinal), "Plex 菜单探针出现未登记端点：" + path);
            return Reply(Json(new
            {
                MediaContainer = new
                {
                    machineIdentifier = "plex-menu-machine",
                    friendlyName = "匿名 Plex",
                    version = "1.41.2"
                }
            }));
        }

        private static JsonObject Provider(PlexMenuCapabilities caps)
        {
            var features = new JsonArray();
            if (caps.Playlist)
                features.Add(new JsonObject { ["type"] = "playlist", ["key"] = "/playlists/", ["requires"] = "nonAnonymousAccount" });
            if (caps.Collection)
                features.Add(new JsonObject { ["type"] = "collection", ["key"] = "/library/collections/", ["requires"] = "nonAnonymousAccount" });
            if (caps.Manage) features.Add(new JsonObject { ["type"] = "manage" });
            if (caps.PlayQueue) features.Add(new JsonObject { ["type"] = "playqueue" });
            if (caps.Scrobble || caps.Unscrobble)
            {
                var timeline = new JsonObject { ["type"] = "timeline" };
                if (caps.Scrobble) timeline["scrobbleKey"] = "scrobble";
                if (caps.Unscrobble) timeline["unscrobbleKey"] = "unscrobble";
                features.Add(timeline);
            }
            var provider = new JsonObject
            {
                ["identifier"] = PlexClient.LibraryIdentifier,
                ["protocols"] = caps.Stream ? "stream,download" : "download",
                ["Feature"] = features
            };
            return new JsonObject { ["MediaContainer"] = new JsonObject { ["MediaProvider"] = new JsonArray(provider) } };
        }

        private static object MovieMetadata() => new
        {
            MediaContainer = new
            {
                Metadata = new[]
                {
                    new
                    {
                        ratingKey = "10", title = "Plex 多版本电影", type = "movie", librarySectionID = 1,
                        duration = 7_200_000, summary = "仅协议级离线夹具，不代表真实 PMS 数据。", viewCount = 0,
                        Media = new object[]
                        {
                            new
                            {
                                id = "m1", videoResolution = "1080p", container = "mkv", bitrate = 8000,
                                Part = new[]
                                {
                                    new
                                    {
                                        id = "p1", file = "/library/movies/movie-cd1.mkv", size = "1073741824",
                                        duration = "3600000",
                                        Stream = new object[]
                                        {
                                            new { streamType = "1", displayTitle = "1080p" },
                                            new { streamType = "2", displayTitle = "AAC 2.0", language = "eng" }
                                        }
                                    }
                                }
                            },
                            new
                            {
                                id = "m2", videoResolution = "4K", container = "mp4", bitrate = 20000,
                                Part = new object[]
                                {
                                    new
                                    {
                                        id = "p2", file = "/library/movies/movie-cd2a.mp4", size = "2147483648",
                                        duration = "3600000",
                                        Stream = new object[] { new { streamType = "1", displayTitle = "4K" } }
                                    },
                                    new
                                    {
                                        id = "p3", file = "/library/movies/movie-cd2b.mp4", size = "2147483648",
                                        duration = "3600000",
                                        Stream = new object[] { new { streamType = "1", displayTitle = "4K" } }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        };

        private Task<HttpResponseMessage> ContainerPage(HttpRequestMessage request, List<int> offsets, object[] items)
        {
            if (!SplitPages) return Reply(Json(new { MediaContainer = new { totalSize = items.Length, Metadata = items } }));
            var offset = Header(request, "X-Plex-Container-Start", -1);
            offsets.Add(offset);
            Require(offset is 0 or 2 && Header(request, "X-Plex-Container-Size", -1) == 200, "清单分页头不符");
            // 第一页同时含可编辑和智能条目，第二页重复首项。既要按原始数推进，又要过滤并跨页去重。
            var totalSize = items.Length + 2 + (ChangeTotal && offset == 0 ? 1 : 0);
            object[] page = offset == 0 ? [items[0], items[^1]] : items;
            return Reply(Json(new { MediaContainer = new { totalSize, Metadata = page } }));
        }

        private void RecordChildHeaders(HttpRequestMessage request)
        {
            var start = request.Headers.TryGetValues("X-Plex-Container-Start", out var starts) ? starts.Single() : "";
            var size = request.Headers.TryGetValues("X-Plex-Container-Size", out var sizes) ? sizes.Single() : "";
            ChildHeaders.Add((start, size));
        }

        private static int Header(HttpRequestMessage request, string name, int fallback) =>
            request.Headers.TryGetValues(name, out var values)
            && int.TryParse(values.FirstOrDefault(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;

        private static Task<HttpResponseMessage> Reply(HttpResponseMessage response) => Task.FromResult(response);

        private static Task<HttpResponseMessage> ReplyText(string json) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
    }

    private sealed class PlexMenuProbeActions(ShellPage shell, PlexMenuProbeServer server) : IShellActions
    {
        public PlexMenuCapabilities? MenuOverride { get; set; }
        public List<string> PlayedFirst { get; } = [];
        public List<string[]> PlayedQueues { get; } = [];
        private static InvalidOperationException Refused() => new("Plex 菜单探针拒绝播放、外部动作和真实账号");

        public PlexMenuCapabilities? PlexMenuFor(EmbySessionScope scope) => MenuOverride ?? server.Caps;
        public void Notify(string message, InfoBarSeverity severity = InfoBarSeverity.Informational) => shell.Notify(message, severity);
        public void ReportMarkedWatched(EmbyItem item) { }
        public void SetTitleStrip(TitleStrip strip) => shell.SetTitleStrip(strip);
        public bool MoviePilotEnabled => false;
        public bool AniBtEnabled => false;
        public bool MoviePilotMediaManagementEnabled => false;
        public bool MoviePilotSmartReorganizeEnabled => false;
        public event EventHandler? MoviePilotAvailabilityChanged { add { } remove { } }
        public Task PlayAsync(EmbyItem item, EmbyItem? parent = null, PlaybackChoice? choice = null,
            IReadOnlyList<EmbyItem>? episodes = null)
        {
            PlayedFirst.Add(item.Id);
            PlayedQueues.Add(episodes is null ? Array.Empty<string>() : episodes.Select(value => value.Id).ToArray());
            return Task.CompletedTask;
        }
        public void OpenItem(EmbyItem item) => throw Refused();
        public void RefreshFavorites(EmbyItem? changed = null) => throw Refused();
        public bool TryOpenLibrary(string id, EmbySessionScope? source = null) => throw Refused();
        public void OpenGenre(string genre, EmbySessionScope? source = null) => throw Refused();
        public void OpenRow(HomeLayout.HomeRowTarget target, EmbySessionScope? source = null) => throw Refused();
        public void OpenSignIn(ServerProfile? server = null, bool newAccount = false) => throw Refused();
        public Task SwitchProfileAsync(ServerProfile server, AccountProfile? account) => Task.FromException(Refused());
        public void OpenMoviePilotMedia(MoviePilotMedia media, MoviePilotSubscription? subscription = null) => throw Refused();
        public void SearchMoviePilotVersions(EmbyItem item) => throw Refused();
        public void SearchAniBtVersions(EmbyItem item) => throw Refused();
        public void ShowMoviePilotReorganize(MoviePilotTransferContext context) => throw Refused();
        public void ShowMoviePilotHistoryAction(EmbySessionScope scope, EmbyItem item, MoviePilotHistoryAction action) => throw Refused();
        public void ShowAniBtScrape(EmbySessionScope scope, EmbyItem item) => throw Refused();
        public void ShowMissingEpisodes(EmbyItem item, IReadOnlyList<EmbyItem> missing) => throw Refused();
    }
}
