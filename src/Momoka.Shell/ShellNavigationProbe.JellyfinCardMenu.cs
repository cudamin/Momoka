using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Services;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

/// <summary>
/// Jellyfin 封面卡片「更多」菜单的匿名离线实跑：12.4 与 10.10.7 两个版本方言各走一遍，点开真实
/// MenuFlyout 核对文案与版本感知差异，真实触发「从头开始」「从这里开始播放」「下载」「全部下载」「媒体信息」；
/// 断言弹窗与复制按钮，再进入真实多选态并验证权限收紧后的行收敛。假服务器只回只读 GET，
/// 下载写到探针日志目录，复制仅写夹具内存，不接触真实服务器、账号、下载目录与系统剪贴板。
/// </summary>
internal sealed partial class ShellNavigationProbe
{
    private async Task JellyfinCardMenuAsync()
    {
        Require(_options.ProbeShell && _options.AnonymousProbe, "Jellyfin 卡片菜单仅允许匿名外壳探针");
        var restoreTheme = ThemeHost.Capture();
        var originalDownloadRoot = ItemCommands.DownloadRoot;
        var downloadRoot = Path.Combine(_options.Paths.LogDirectory, "jellyfin-card-menu-downloads-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(downloadRoot);
        var receipts = new List<object>();
        var poster = await FixtureImageAsync();
        try
        {
            ItemCommands.DownloadRoot = () => downloadRoot;
            foreach (var uses12 in new[] { true, false })
            {
                var tag = uses12 ? "12" : "10";
                var version = uses12 ? "12.4.0" : "10.10.7";
                using var fixture = CreateFixture();
                var clipboard = fixture.Actions.MediaInfoClipboard;
                var server = new JellyfinCardMenuServer(uses12, poster);
                fixture.Transport.Reply = (request, token) =>
                {
                    Require(request.RequestUri?.Host == "jellyfin-card-menu.invalid", "Jellyfin 菜单请求超出匿名夹具");
                    return server.ReplyAsync(request, token);
                };
                await fixture.SelectAsync("jellyfin-card-menu.invalid", kind: MediaServerKind.Jellyfin);
                var source = fixture.Session.Capture();
                var capabilities = new ServerCapabilities(fixture.Session);
                await capabilities.ProbeAsync();
                fixture.Actions.MenuPermissions = scope => capabilities.PermissionsFor(scope.Key);
                var permissions = capabilities.PermissionsFor(source.Key);
                Require(permissions.IsAdministrator == true && permissions.CanDownload == true
                    && permissions.CanDeleteContent == true && permissions.CanManageSubtitles == true
                    && permissions.CanManageCollections == true && permissions.CanUploadSubtitles == true,
                    $"Jellyfin {version} 账号策略没有按 /Users/Me 的 Policy 读全：{permissions}");
                var notices = new List<(string Message, InfoBarSeverity Severity)>();
                fixture.Actions.CaptureNotify = (message, severity) => notices.Add((message, severity));
                var plays = new List<(EmbyItem Item, IReadOnlyList<EmbyItem>? Episodes)>();
                fixture.Actions.CapturePlay = (item, episodes) => plays.Add((item, episodes));
                var frame = AddProbeFrame();
                LibraryPage? page = null;
                var screenshots = new List<string>();
                try
                {
                    _window!.Activate();
                    ResizeProbeClient(1100, 900);
                    page = NavigateLibrary(frame, fixture.LibraryRoot($"匿名 Jellyfin 卡片菜单 {tag}", "jf-menu", "movies", source));
                    ThemeHost.Register(page);
                    ThemeHost.Apply(new UiSettings { Theme = UiThemes.DefaultId, AppearanceMode = UiThemes.ModeDark, TransparencyEffects = true });
                    await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy && page.ViewModel.Cards.Count == 4);
                    Require(!page.ViewModel.NoticeOpen, $"Jellyfin {version} 卡片菜单库初次浏览失败");
                    await LayoutAtClientSizeAsync(page, 1100, 900);
                    await UntilAsync(() => Descendants(page).OfType<PosterCard>().Count(card => card.Card is not null) == 4);
                    foreach (var id in new[] { "season-a", "movie-a", "series-a", "boxset-a" })
                        Require(Descendants(page).OfType<PosterCard>().Any(card => card.Card?.Item.Id == id),
                            $"Jellyfin {version} 卡片墙缺少 {id}");

                    // 1. 电影卡：从头开始与网页原生的列表播放、媒体信息等入口并存。
                    await OpenCardMenuAsync("movie-a", page!);
                    var movieMenu = MenuLabels();
                    Require(MenuItems().Length > 0 && MenuSeparatorCount() == 2,
                        $"Jellyfin {version} 电影菜单缺少分组分隔线：{string.Join(" / ", movieMenu)}");
                    Require(movieMenu.All(label => label.Length <= 8),
                        $"Jellyfin {version} 电影菜单出现过宽的行：{string.Join(" / ", movieMenu)}");
                    Require(MenuItems().Any(row => row.Tag is ItemCommand.PlayFromBeginning), $"Jellyfin {version} 电影缺少从头开始");
                    AssertOrder(movieMenu, $"Jellyfin {version} 电影",
                        "从头开始", "从这里开始播放", "多选", "加入集合", "加入播放列表…", "下载", "删除媒体",
                        "编辑元数据", "修改图片", "修改字幕", "刮削元数据", "媒体信息", "刷新元数据");
                    Require(movieMenu[0] != "多选", $"Jellyfin {version} 电影「多选」不能排在菜单最顶：{string.Join(" / ", movieMenu)}");
                    Require(!movieMenu.Contains("全部下载"), $"Jellyfin {version} 单部电影不应出现「全部下载」");
                    RequirePosterMenu(expectDetail: true);
                    await SaveProbeScreenAsync($"jellyfin-card-menu-movie-{tag}-screen.png", OpenMenuPopup());
                    screenshots.Add($"jellyfin-card-menu-movie-{tag}-screen.png");

                    // 2. 剧集卡：无「从这里开始播放」、无「媒体信息」，有「全部下载」「删除系列」。
                    await OpenCardMenuAsync("series-a", page!);
                    var seriesMenu = MenuLabels();
                    AssertOrder(seriesMenu, $"Jellyfin {version} 剧集", "播放", "随机播放",
                        "多选", "加入集合", "加入播放列表…", "全部下载", "删除系列",
                        "编辑元数据", "修改图片", "刮削元数据", "刷新元数据");
                    Require(seriesMenu[0] != "多选", $"Jellyfin {version} 剧集「多选」不能排在菜单最顶：{string.Join(" / ", seriesMenu)}");
                    Require(!seriesMenu.Contains("打开"), $"Jellyfin {version} 剧集卡仍有打开");
                    Require(!seriesMenu.Contains("从这里开始播放"), $"Jellyfin {version} 剧集卡不应出现「从这里开始播放」");
                    Require(!seriesMenu.Contains("下载") && !seriesMenu.Contains("媒体信息") && !seriesMenu.Contains("修改字幕"),
                        $"Jellyfin {version} 剧集卡露出只属于单文件的入口：{string.Join(" / ", seriesMenu)}");
                    RequirePosterMenu(expectDetail: true);
                    await SaveProbeScreenAsync($"jellyfin-card-menu-series-{tag}-screen.png", OpenMenuPopup());
                    screenshots.Add($"jellyfin-card-menu-series-{tag}-screen.png");

                    // 3. 季卡：网页端 playallfromhere 与容器播放、全部下载按两版本原能力展示。
                    await OpenCardMenuAsync("season-a", page!);
                    var seasonMenu = MenuLabels();
                    AssertOrder(seasonMenu, $"Jellyfin {version} 季", "播放", "从这里开始播放", "随机播放", "打开",
                        "多选", "加入集合", "加入播放列表…", "全部下载");
                    Require(seasonMenu[0] != "多选", $"Jellyfin {version} 季「多选」不能排在菜单最顶：{string.Join(" / ", seasonMenu)}");
                    Require(!seasonMenu.Contains("下载") && !seasonMenu.Contains("媒体信息") && !seasonMenu.Contains("修改字幕"),
                        $"Jellyfin {version} 季卡露出只属于单文件的入口：{string.Join(" / ", seasonMenu)}");

                    // 4. 合集卡：只有 12.x 有「全部下载」，10.x 明确收起；两版本都不出现「从这里开始播放」。
                    await OpenCardMenuAsync("boxset-a", page!);
                    var boxsetMenu = MenuLabels();
                    AssertOrder(boxsetMenu, $"Jellyfin {version} 合集", "播放", "随机播放", "打开",
                        "多选", "加入集合", "加入播放列表…");
                    Require(boxsetMenu[0] != "多选", $"Jellyfin {version} 合集「多选」不能排在菜单最顶：{string.Join(" / ", boxsetMenu)}");
                    Require(boxsetMenu.Contains("全部下载") == uses12,
                        $"Jellyfin {version} 合集「全部下载」按版本感知不对：{string.Join(" / ", boxsetMenu)}");
                    Require(!boxsetMenu.Contains("从这里开始播放") && !boxsetMenu.Contains("下载")
                        && !boxsetMenu.Contains("媒体信息") && !boxsetMenu.Contains("修改字幕"),
                        $"Jellyfin {version} 合集卡露出不该有的入口：{string.Join(" / ", boxsetMenu)}");
                    Require(boxsetMenu.Contains("删除"), $"Jellyfin {version} 合集卡缺少删除");

                    // 5. 真实点击保留的「从头开始」：只起播当前电影，不再展开点击卡之后的混合内容。
                    plays.Clear();
                    await OpenCardMenuAsync("movie-a", page!);
                    InvokeMenu(ItemCommand.PlayFromBeginning);
                    await WaitFor(() => plays.Count == 1, 6000, $"Jellyfin {version}「从头开始」没有起播");
                    var (playItem, playEpisodes) = plays[0];
                    var playQueue = playEpisodes?.Select(item => item.Id).ToArray() ?? [];
                    Require(playItem.Id == "movie-a", $"Jellyfin {version}「从头开始」起播项不对：{playItem.Id}");
                    Require(playQueue.Length == 0 || playQueue.SequenceEqual(["movie-a"]),
                        $"Jellyfin {version}「从头开始」展开了其他混合内容：{string.Join(',', playQueue)}");
                    await UntilAsync(() => OpenMenuPopups().Length == 0);

                    // 6. 从实际菜单点击从这里开始播放，当前卡之后的可见容器展开为队列。
                    plays.Clear();
                    await OpenCardMenuAsync("movie-a", page!);
                    InvokeMenu(ItemCommand.PlayAllFromHere);
                    await WaitFor(() => plays.Count == 1, 6000, $"Jellyfin {version}「从这里开始播放」没有起播");
                    var (fromHereItem, fromHereEpisodes) = plays[0];
                    var fromHereQueue = fromHereEpisodes?.Select(item => item.Id).ToArray() ?? [];
                    Require(fromHereItem.Id == "movie-a" && fromHereQueue.Length > 0 && fromHereQueue[0] == "movie-a"
                        && fromHereQueue.Contains("e1") && fromHereQueue.Contains("e2")
                        && fromHereQueue.Contains("box-movie-one") && fromHereQueue.Contains("box-movie-two")
                        && !fromHereQueue.Contains("season-a"),
                        $"Jellyfin {version}「从这里开始播放」队列不符合点击卡及其后可见卡：{string.Join(',', fromHereQueue)}");
                    await UntilAsync(() => OpenMenuPopups().Length == 0);

                    // 7. 从实际菜单点击媒体信息，核对按 id 读取、弹窗、复制与版本路由。
                    notices.Clear();
                    var detailReadsBefore = server.Details;
                    await OpenCardMenuAsync("movie-a", page!);
                    InvokeMenu(ItemCommand.MoreMediaInfo);
                    await WaitFor(() => OpenDialogs().Length == 1, 6000, $"Jellyfin {version} 媒体信息弹窗没有打开");
                    var dialog = OpenDialogs().Single();
                    await LayoutAsync(dialog);
                    await Task.Delay(180);
                    var title = dialog.Title?.ToString() ?? "";
                    Require(title == "媒体信息 · 离线电影甲", $"Jellyfin {version} 媒体信息弹窗标题不对：{title}");
                    var dialogText = string.Join("\n", Descendants(dialog).OfType<TextBlock>().Select(text => text.Text));
                    Require(dialogText.Contains("4K HDR") && dialogText.Contains("1080p")
                        && dialogText.Contains("3840x2160") && dialogText.Contains("HEVC")
                        && dialogText.Contains("音频") && dialogText.Contains("字幕") && dialogText.Contains("视频"),
                        $"Jellyfin {version} 媒体信息弹窗正文缺少版本/流明细");
                    var copyButtons = Descendants(dialog).OfType<Button>()
                        .Where(button => AutomationProperties.GetAutomationId(button) is { Length: > 0 } automationId
                            && automationId.StartsWith("MediaInfoCopy", StringComparison.Ordinal)).ToArray();
                    Require(copyButtons.Any(button => AutomationProperties.GetAutomationId(button) == "MediaInfoCopySource0")
                        && copyButtons.Any(button => AutomationProperties.GetAutomationId(button) == "MediaInfoCopyStream0_0"),
                        $"Jellyfin {version} 媒体信息弹窗缺少复制按钮：{string.Join(',', copyButtons.Select(AutomationProperties.GetAutomationId))}");
                    Require(server.Details > detailReadsBefore,
                        $"Jellyfin {version} 媒体信息没有按 id 重新读取完整条目");
                    var infoRequest = server.Requests.Last(request => request.Contains("/Items/movie-a", StringComparison.Ordinal)
                        && !request.Contains("/Download", StringComparison.Ordinal));
                    if (uses12)
                        Require(!infoRequest.Contains("/Users/user/Items/movie-a", StringComparison.Ordinal)
                            && infoRequest.Contains("UserId=user", StringComparison.Ordinal)
                            && !infoRequest.Contains("Fields=", StringComparison.Ordinal),
                            $"Jellyfin {version} 媒体信息 12.x 路由没有剥用户前缀或仍带 Fields：{infoRequest}");
                    else
                        Require(infoRequest.Contains("/Users/user/Items/movie-a", StringComparison.Ordinal)
                            && !infoRequest.Contains("UserId=", StringComparison.Ordinal)
                            && infoRequest.Contains("Fields=", StringComparison.Ordinal)
                            && infoRequest.Contains("Chapters", StringComparison.Ordinal),
                            $"Jellyfin {version} 媒体信息 10.x 路由没有保留用户前缀与 Fields：{infoRequest}");
                    Require(server.Segments > 0, $"Jellyfin {version} 媒体信息没有按 10.10+ 读取媒体分段");
                    var expectedSource = server.ExpectedSource(isAdministrator: true);
                    var video = expectedSource.Streams[0].CopyText;
                    Require(expectedSource.CopyText.Contains(uses12 ? "大小: 1.5 GB" : "大小: 1536 MB")
                        && expectedSource.CopyText.Contains("路径: ") && expectedSource.CopyText.Contains("简体中文")
                        && video.Contains("分辨率: 3840x2160") && video.Contains("编解码器: HEVC")
                        && !video.Contains("路径: ") && !video.Contains("国语 AAC") && !video.Contains("简体中文"),
                        $"Jellyfin {version} 媒体源和视频流的复制范围不符");
                    var copyNotice = await CopyAsync(dialog, "MediaInfoCopySource0", expectedSource.CopyText);
                    var failureNotice = await CopyAsync(dialog, "MediaInfoCopyStream0_0", video, reject: true);
                    var retryNotice = await CopyAsync(dialog, "MediaInfoCopyStream0_0", video);
                    RequirePosterControls(dialog, $"jellyfin-card-menu-mediainfo-{tag}-screen.png");
                    await SaveProbeScreenAsync($"jellyfin-card-menu-mediainfo-{tag}-screen.png", PopupContaining(dialog));
                    screenshots.Add($"jellyfin-card-menu-mediainfo-{tag}-screen.png");
                    dialog.Hide();
                    await UntilAsync(() => OpenDialogs().Length == 0);

                    // 7. 真实点击「下载」：单个电影落一个文件到探针日志目录。
                    var filesBeforeMovie = DownloadFiles();
                    notices.Clear();
                    await OpenCardMenuAsync("movie-a", page!);
                    InvokeMenu(ItemCommand.Download);
                    await WaitFor(() => notices.Any(notice => notice.Message.StartsWith("已下载", StringComparison.Ordinal)
                        || notice.Severity == InfoBarSeverity.Error), 8000, $"Jellyfin {version} 电影下载没有结束");
                    Require(notices.Any(notice => notice.Message.StartsWith("已下载到", StringComparison.Ordinal)
                        && notice.Severity == InfoBarSeverity.Informational),
                        $"Jellyfin {version} 电影下载没有成功回执：{string.Join(" | ", notices.Select(notice => notice.Message))}");
                    var movieFiles = DownloadFiles().Except(filesBeforeMovie).ToArray();
                    Require(movieFiles.Length == 1 && Path.GetExtension(movieFiles[0]) == ".mkv"
                        && new FileInfo(movieFiles[0]).Length == 24,
                        $"Jellyfin {version} 电影下载落盘不对：{string.Join(',', movieFiles)}");

                    // 8. 真实点击剧集卡「全部下载」：逐集落盘，缺媒体源的第 2 集补问详情后下载。
                    var filesBeforeSeries = DownloadFiles();
                    notices.Clear();
                    await OpenCardMenuAsync("series-a", page!);
                    InvokeMenu(ItemCommand.DownloadAll);
                    await WaitFor(() => notices.Any(notice => notice.Message.StartsWith("已下载", StringComparison.Ordinal)
                        || notice.Severity == InfoBarSeverity.Error), 10000, $"Jellyfin {version} 全部下载没有结束");
                    var seriesNotice = notices.FirstOrDefault(notice => notice.Message.Contains("已下载 2 个文件", StringComparison.Ordinal));
                    Require(seriesNotice.Message is { Length: > 0 } && seriesNotice.Severity == InfoBarSeverity.Informational,
                        $"Jellyfin {version} 全部下载没有成功回执：{string.Join(" | ", notices.Select(notice => notice.Message))}");
                    var seriesFiles = DownloadFiles().Except(filesBeforeSeries).ToArray();
                    Require(seriesFiles.Length == 2 && seriesFiles.Any(path => path.EndsWith(".mkv", StringComparison.Ordinal))
                        && seriesFiles.Any(path => path.EndsWith(".mp4", StringComparison.Ordinal)),
                        $"Jellyfin {version} 全部下载落盘不对：{string.Join(',', seriesFiles)}");
                    var episodesRequest = server.Requests.Last(request => request.Contains("/Shows/series-a/Episodes", StringComparison.Ordinal));
                    Require(episodesRequest.Contains("UserId=user", StringComparison.Ordinal)
                        && episodesRequest.Contains("MediaSources", StringComparison.Ordinal),
                        $"Jellyfin {version} 全部下载没有带用户与文件字段请求剧集：{episodesRequest}");
                    Require(server.Requests.Any(request => request.Contains("/Items/e2", StringComparison.Ordinal)),
                        $"Jellyfin {version} 全部下载没有为缺媒体源的单集补问详情");

                    // 9. 12.x 合集卡「全部下载」：递归子项后逐项补详情落盘；10.x 菜单没有这一行。
                    string[] boxsetFiles = [];
                    if (uses12)
                    {
                        var filesBeforeBoxset = DownloadFiles();
                        notices.Clear();
                        await OpenCardMenuAsync("boxset-a", page!);
                        InvokeMenu(ItemCommand.DownloadAll);
                        await WaitFor(() => notices.Any(notice => notice.Message.StartsWith("已下载", StringComparison.Ordinal)
                            || notice.Severity == InfoBarSeverity.Error), 10000, "Jellyfin 12 合集全部下载没有结束");
                        var boxsetNotice = notices.FirstOrDefault(notice => notice.Message.Contains("已下载 2 个文件", StringComparison.Ordinal));
                        Require(boxsetNotice.Message is { Length: > 0 } && boxsetNotice.Severity == InfoBarSeverity.Informational,
                            $"Jellyfin 12 合集全部下载没有成功回执：{string.Join(" | ", notices.Select(notice => notice.Message))}");
                        boxsetFiles = DownloadFiles().Except(filesBeforeBoxset).ToArray();
                        Require(boxsetFiles.Length == 2
                            && boxsetFiles.Any(path => path.EndsWith(".mkv", StringComparison.Ordinal))
                            && boxsetFiles.Any(path => path.EndsWith(".mp4", StringComparison.Ordinal)),
                            $"Jellyfin 12 合集全部下载落盘不对：{string.Join(',', boxsetFiles)}");
                        Require(server.Requests.Any(request => request.Contains("ParentId=boxset-a", StringComparison.Ordinal)
                            && request.Contains("Recursive=true", StringComparison.Ordinal)),
                            "Jellyfin 12 合集全部下载没有递归读取合集子项");
                    }

                    // 10. 多选态：从封面更多菜单点「选择」进入正式多选，全选 4 项后核对命令与截图。
                    CloseMenus();
                    await UntilAsync(() => OpenMenuPopups().Length == 0);
                    await LayoutAsync(page);
                    var movieCard = Descendants(page).OfType<PosterCard>().First(card => card.Card?.Item.Id == "movie-a");
                    movieCard.EnsureActionLayer();
                    Call(page, "OnCardActionRequested", movieCard,
                        new CardActionEventArgs(CardAction.More, Get<Button>(movieCard, "MoreButton")));
                    await UntilAsync(() => MenuItems().Any(item =>
                        AutomationProperties.GetAutomationId(item) == "LibrarySelectItem"));
                    InvokeMenuById("LibrarySelectItem");
                    await UntilAsync(() => Get<FrameworkElement>(page, "LibraryBatchSurface").Visibility == Visibility.Visible);
                    Require(Get<ItemsView>(page, "CardWall").SelectedItems.Count == 1,
                        "从封面更多菜单进入多选没有选中当前卡");
                    for (var index = 0; index < 4; index++) Call(page, "ProbeSelectBatch", index);
                    await UntilAsync(() => Get<ItemsView>(page, "CardWall").SelectedItems.Count == 4);
                    await LayoutAsync(page);
                    Require(Get<TextBlock>(page, "LibrarySelectionCount").Text.Contains('4'),
                        $"Jellyfin {version} 多选计数没有更新：{Get<TextBlock>(page, "LibrarySelectionCount").Text}");
                    var batchCommands = page.ProbeBatchCommands();
                    foreach (var expected in new[]
                    {
                        ItemCommand.Play, ItemCommand.PlayFromBeginning, ItemCommand.Shuffle, ItemCommand.MarkPlayed,
                        ItemCommand.Favorite, ItemCommand.AddToCollection, ItemCommand.AddToPlaylist,
                        ItemCommand.RefreshMetadata, ItemCommand.Delete
                    })
                        Require(batchCommands.Contains(expected), $"Jellyfin {version} 多选缺少 {expected}：{string.Join(',', batchCommands)}");
                    Require(!batchCommands.Contains(ItemCommand.ScanLibraryFiles)
                        && !batchCommands.Contains(ItemCommand.RemoveFromLibrary),
                        $"Jellyfin {version} 多选露出 Emby/飞牛专属命令：{string.Join(',', batchCommands)}");
                    await SaveProbeScreenAsync($"jellyfin-card-menu-selection-{tag}-screen.png");
                    screenshots.Add($"jellyfin-card-menu-selection-{tag}-screen.png");
                    Call(page, "ProbeEndSelection");
                    await UntilAsync(() => Get<FrameworkElement>(page, "LibraryBatchSurface").Visibility == Visibility.Collapsed);
                    Require(Get<ItemsView>(page, "CardWall").SelectedItems.Count == 0, "退出多选没有清空选择");
                    await SettleAsync();

                    // 11. 权限收紧后菜单即时收敛：从头开始和用户状态保留，下载、删除、管理入口收起。
                    fixture.Actions.MenuPermissions = _ => new ItemMenuPermissions(
                        IsAdministrator: false, CanDownload: false, CanDeleteContent: false,
                        CanManageSubtitles: false, CanManageCollections: false, CanUploadSubtitles: false);
                    await OpenCardMenuAsync("movie-a", page!);
                    var limitedMenu = MenuLabels();
                    Require(MenuItems().Any(row => row.Tag is ItemCommand.PlayFromBeginning), $"Jellyfin {version} 受限电影菜单缺少从头开始");
                    foreach (var expected in new[] { "从这里开始播放", "加入播放列表…", "媒体信息" })
                        Require(limitedMenu.Contains(expected), $"Jellyfin {version} 受限菜单缺少「{expected}」：{string.Join(" / ", limitedMenu)}");
                    foreach (var hidden in new[]
                    {
                        "下载", "全部下载", "删除媒体", "编辑元数据", "修改图片", "修改字幕", "刮削元数据",
                        "刷新元数据", "重新扫描媒体库", "加入集合"
                    })
                        Require(!limitedMenu.Contains(hidden), $"Jellyfin {version} 受限菜单仍露出「{hidden}」：{string.Join(" / ", limitedMenu)}");
                    RequirePosterMenu(expectDetail: true);
                    await SaveProbeScreenAsync($"jellyfin-card-menu-limited-{tag}-screen.png", OpenMenuPopup());
                    screenshots.Add($"jellyfin-card-menu-limited-{tag}-screen.png");
                    InvokeMenu(ItemCommand.MoreMediaInfo);
                    await WaitFor(() => OpenDialogs().Length == 1, 6000, $"Jellyfin {version} 受限媒体信息未打开");
                    var limitedDialog = OpenDialogs().Single();
                    await LayoutAsync(limitedDialog);
                    var limited = server.ExpectedSource(isAdministrator: false).CopyText;
                    Require(!limited.Contains("路径: ") && !limited.Contains("movie-4k.mkv"),
                        $"Jellyfin {version} 受限账号复制内容含文件路径");
                    var limitedNotice = await CopyAsync(limitedDialog, "MediaInfoCopySource0", limited);
                    limitedDialog.Hide();
                    await UntilAsync(() => OpenDialogs().Length == 0);
                    await UntilAsync(() => OpenMenuPopups().Length == 0);
                    Require(clipboard.Attempts == 4 && clipboard.Writes == 3, $"Jellyfin {version} 复制次数不符");

                    Require(server.Requests.All(request => !request.Contains("api_key", StringComparison.OrdinalIgnoreCase)
                        && !request.Contains("token=", StringComparison.OrdinalIgnoreCase)),
                        $"Jellyfin {version} 探针请求把令牌写进了查询串");
                    Require(server.Requests.All(request => !request.Contains("/Users/user/Items", StringComparison.Ordinal) || !uses12),
                        "Jellyfin 12.x 仍在请求旧的 /Users/{userId}/Items 别名");

                    receipts.Add(new
                    {
                        Version = version,
                        UsesJellyfin12Routes = uses12,
                        Permissions = permissions,
                        MovieMenu = movieMenu,
                        SeriesMenu = seriesMenu,
                        SeasonMenu = seasonMenu,
                        BoxSetMenu = boxsetMenu,
                        LimitedMovieMenu = limitedMenu,
                        PlayFromBeginning = new { Item = playItem.Id, Queue = playQueue },
                        PlayAllFromHere = new { Item = fromHereItem.Id, Queue = fromHereQueue },
                        MediaInfo = new
                        {
                            Title = title,
                            infoRequest,
                            server.Segments,
                            CopyNotice = copyNotice,
                            FailureNotice = failureNotice,
                            RetryNotice = retryNotice,
                            LimitedNotice = limitedNotice,
                            clipboard.Attempts,
                            clipboard.Writes
                        },
                        Downloads = new
                        {
                            Movie = movieFiles.Select(Path.GetFileName).ToArray(),
                            Series = seriesFiles.Select(Path.GetFileName).ToArray(),
                            BoxSet = boxsetFiles.Select(Path.GetFileName).ToArray(),
                            server.Downloaded
                        },
                        BatchCommands = batchCommands.Select(command => command.ToString()).ToArray(),
                        Screenshots = screenshots,
                        Reads = server.Requests.Count
                    });
                }
                finally
                {
                    CloseMenus();
                    foreach (var dialog in OpenDialogs()) dialog.Hide();
                    ClearAndRemoveProbeFrame(frame, page);
                }

                async Task<string> CopyAsync(ContentDialog owner, string id, string expectedText, bool reject = false)
                {
                    var button = Descendants(owner).OfType<Button>().Single(value => AutomationProperties.GetAutomationId(value) == id);
                    Require(clipboard.Owns(button) && button.IsLoaded && button.IsEnabled,
                        $"Jellyfin {version} {id} 未绑定本夹具内存剪贴板或按钮不可用，拒绝点击");
                    var attempts = clipboard.Attempts;
                    var writes = clipboard.Writes;
                    var before = clipboard.Text;
                    notices.Clear();
                    clipboard.RejectNext = reject;
                    new ButtonAutomationPeer(button).Invoke();
                    await WaitFor(() => notices.Count > 0, 3000, $"Jellyfin {version} {id} 未收到复制回执");
                    Require(notices.Count == 1 && clipboard.Attempts == attempts + 1 && !clipboard.RejectNext,
                        $"Jellyfin {version} {id} 未收到唯一一次复制尝试与回执");
                    var notice = notices.Single();
                    if (reject)
                        Require(notice == ("复制失败", InfoBarSeverity.Warning)
                            && clipboard.Writes == writes && clipboard.Text == before,
                            $"Jellyfin {version} {id} 拒绝写入后误报成功或旧内容被覆盖");
                    else
                        Require(notice == ("已复制媒体信息", InfoBarSeverity.Informational)
                            && clipboard.Writes == writes + 1 && clipboard.Text == expectedText
                            && !expectedText.Contains("1080p") && !expectedText.Contains("://")
                            && !expectedText.Contains("token", StringComparison.OrdinalIgnoreCase)
                            && !expectedText.Contains("api_key", StringComparison.OrdinalIgnoreCase),
                            $"Jellyfin {version} {id} 复制范围、内容或成功回执不符");
                    return notice.Message;
                }
            }
            await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "jellyfin-card-menu-receipt.json"),
                JsonSerializer.Serialize(receipts, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally
        {
            ItemCommands.DownloadRoot = originalDownloadRoot;
            restoreTheme();
            ResizeProbeClient(1420, 980);
        }

        static void AssertOrder(string[] labels, string stage, params string[] expected)
        {
            var cursor = -1;
            foreach (var label in expected)
            {
                var index = Array.IndexOf(labels, label);
                Require(index >= 0, $"{stage} 菜单缺少「{label}」：{string.Join(" / ", labels)}");
                Require(index > cursor, $"{stage} 菜单顺序不符（「{label}」位置 {index} 应晚于前一项 {cursor}）：{string.Join(" / ", labels)}");
                cursor = index;
            }
        }

        async Task OpenCardMenuAsync(string id, LibraryPage current)
        {
            CloseMenus();
            await UntilAsync(() => OpenMenuPopups().Length == 0);
            await LayoutAsync(current);
            var card = Descendants(current).OfType<PosterCard>().FirstOrDefault(value => value.Card?.Item.Id == id);
            Require(card is not null, $"卡片墙没有找到 {id}");
            card!.EnsureActionLayer();
            new ButtonAutomationPeer(Get<Button>(card, "MoreButton")).Invoke();
            await WaitFor(() => MenuItems().Length > 0, 5000, $"打开 {id} 的更多菜单超时");
            RequireStreamlinedItemMenu(MenuItems(), card.Card!.Item);
            Require(MenuItems().All(row => row.Tag is not (ItemCommand.ScanLibrary or ItemCommand.ViewMissingEpisodes)),
                $"Jellyfin {id} 菜单出现额外的整机扫描或遗漏集");
        }

        void InvokeMenu(ItemCommand command)
        {
            var item = MenuItems().SingleOrDefault(value => value.Tag is ItemCommand current && current == command);
            Require(item is not null, $"菜单上没有 {command}：{string.Join(" / ", MenuItems().Select(value => value.Text))}");
            new MenuFlyoutItemAutomationPeer(item!).Invoke();
        }

        void InvokeMenuById(string automationId)
        {
            var item = MenuItems().SingleOrDefault(value => AutomationProperties.GetAutomationId(value) == automationId);
            Require(item is not null, $"菜单上没有 {automationId}");
            new MenuFlyoutItemAutomationPeer(item!).Invoke();
        }

        void CloseMenus()
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .Where(popup => Descendants(popup.Child).OfType<MenuFlyoutPresenter>().Any()).ToArray())
                popup.IsOpen = false;
        }

        MenuFlyoutItem[] MenuItems() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>().ToArray();

        string[] MenuLabels() => MenuItems().Select(item => item.Text).ToArray();

        int MenuSeparatorCount() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutSeparator>().Count();

        ContentDialog[] OpenDialogs() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>().Distinct().ToArray();

        string[] DownloadFiles() => Directory.Exists(downloadRoot)
            ? Directory.GetFiles(downloadRoot, "*", SearchOption.AllDirectories)
                .Where(path => !path.EndsWith(".part", StringComparison.OrdinalIgnoreCase)).ToArray()
            : [];

        static async Task WaitFor(Func<bool> ready, int milliseconds, string label)
        {
            var deadline = Environment.TickCount64 + milliseconds;
            while (Environment.TickCount64 < deadline)
            {
                if (ready()) return;
                await Task.Delay(40);
            }
            Require(ready(), label);
        }
    }

    private sealed class JellyfinCardMenuServer(bool uses12, byte[] poster)
    {
        private string Version => uses12 ? "12.4.0" : "10.10.7";
        private const string MediaRoot = @"E:\离线媒体\";
        public List<string> Requests { get; } = [];
        public List<string> Downloaded { get; } = [];
        public int Details { get; private set; }
        public int Segments { get; private set; }

        internal JellyfinMediaInfoSource ExpectedSource(bool isAdministrator) =>
            JellyfinMediaInfo.Build(MovieDetail(), isAdministrator, uses12).Sources[0];

        public Task<HttpResponseMessage> ReplyAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var path = request.RequestUri!.AbsolutePath;
            Require(request.Method == HttpMethod.Get, "Jellyfin 卡片菜单探针拒绝非只读请求：" + request.Method + " " + path);
            Requests.Add(Uri.UnescapeDataString(path + request.RequestUri.Query));
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(Picture(poster));
            if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal) || path.EndsWith("/System/Info", StringComparison.Ordinal))
                return Task.FromResult(Json(new { ProductName = "Jellyfin", ServerName = "离线 Jellyfin 卡片菜单", Version, Id = "jf-card-menu", IsRestricted = false }));
            if (path.EndsWith("/Users/Me", StringComparison.Ordinal) || path.EndsWith("/Users/user", StringComparison.Ordinal))
                return Task.FromResult(Json(new
                {
                    Id = "user",
                    Name = "离线用户",
                    Policy = new
                    {
                        IsAdministrator = true,
                        EnableContentDownloading = true,
                        EnableContentDeletion = true,
                        EnableSubtitleManagement = true,
                        EnableSubtitleDownloading = true,
                        EnableCollectionManagement = true
                    }
                }));
            if (path.EndsWith("/Views", StringComparison.Ordinal) || path.EndsWith("/UserViews", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = Array.Empty<EmbyItem>(), TotalRecordCount = 0 }));
            if (path.EndsWith("/Items/Filters", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Genres = Array.Empty<string>(), OfficialRatings = Array.Empty<string>(), Tags = Array.Empty<string>(), Years = Array.Empty<string>() }));
            if (path.EndsWith("/MediaSegments/movie-a", StringComparison.Ordinal))
            {
                Segments++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            if (path.EndsWith("/Download", StringComparison.Ordinal))
            {
                var id = path.Split('/')[^2];
                Downloaded.Add(id);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes("offline-download-" + id))
                });
            }
            if (path.EndsWith("/Shows/series-a/Episodes", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = EpisodesWithFiles(), TotalRecordCount = 2 }));
            if (path.EndsWith("/Items", StringComparison.Ordinal))
                return Task.FromResult(Json(ItemsPayload(request)));
            if (path.EndsWith("/Items/movie-a", StringComparison.Ordinal))
            {
                Details++;
                return Task.FromResult(Json(MovieDetail()));
            }
            if (path.EndsWith("/Items/e1", StringComparison.Ordinal))
            {
                Details++;
                return Task.FromResult(Json(EpisodeDetail("e1", "第 1 集", 1, "mkv")));
            }
            if (path.EndsWith("/Items/e2", StringComparison.Ordinal))
            {
                Details++;
                return Task.FromResult(Json(EpisodeDetail("e2", "第 2 集", 2, "mp4")));
            }
            if (path.EndsWith("/Items/box-movie-one", StringComparison.Ordinal))
            {
                Details++;
                return Task.FromResult(Json(BoxMovieDetail("box-movie-one", "合集影片一", "mkv", 1_048_576)));
            }
            if (path.EndsWith("/Items/box-movie-two", StringComparison.Ordinal))
            {
                Details++;
                return Task.FromResult(Json(BoxMovieDetail("box-movie-two", "合集影片二", "mp4", 524_288)));
            }
            return Task.FromResult(Json(Array.Empty<object>()));
        }

        private object ItemsPayload(HttpRequestMessage request)
        {
            var parent = Query(request, "ParentId");
            var start = int.TryParse(Query(request, "StartIndex"), out var parsed) ? parsed : 0;
            EmbyItem[] items = parent switch
            {
                "jf-menu" => LibraryItems(),
                "series-a" or "season-a" => EpisodesWithFiles(),
                "boxset-a" => BoxMovieSummaries(),
                _ => []
            };
            return new
            {
                Items = start >= items.Length ? Array.Empty<EmbyItem>() : items.Skip(start).ToArray(),
                TotalRecordCount = items.Length
            };
        }

        private static EmbyItem[] LibraryItems()
        {
            var series = new EmbyItem
            {
                Id = "series-a",
                Name = "离线剧集乙",
                Type = EmbyItemType.Series,
                IsFolder = true,
                ProductionYear = 2024,
                Status = "Continuing",
                UserData = new EmbyUserData { UnplayedItemCount = 2 }
            };
            PrepareItem(series);
            var season = new EmbyItem
            {
                Id = "season-a",
                Name = "第 1 季",
                Type = EmbyItemType.Season,
                IsFolder = true,
                SeriesId = "series-a",
                SeriesName = "离线剧集乙",
                ParentIndexNumber = 1,
                IndexNumber = 1,
                UserData = new EmbyUserData()
            };
            PrepareItem(season);
            var movie = new EmbyItem
            {
                Id = "movie-a",
                Name = "离线电影甲",
                Type = EmbyItemType.Movie,
                MediaType = "Video",
                UserData = new EmbyUserData { Played = false, IsFavorite = false }
            };
            PrepareItem(movie);
            var boxset = new EmbyItem
            {
                Id = "boxset-a",
                Name = "离线合集丙",
                Type = EmbyItemType.BoxSet,
                IsFolder = true,
                UserData = new EmbyUserData()
            };
            PrepareItem(boxset);
            // 顺序：[季, 电影, 剧集, 合集]。电影与剧集在中间列，展开的长菜单不会遮住截图守卫的四角取样点。
            return [season, movie, series, boxset];
        }

        private static EmbyItem[] EpisodesWithFiles()
        {
            var first = Episode("e1", "第 1 集", 1, played: true);
            first.MediaSources.Add(EpisodeSource("e1", "第 1 集", 1, "mkv"));
            first.Path = MediaRoot + @"离线剧集乙\S01E01.mkv";
            return [first, Episode("e2", "第 2 集", 2, played: false)];
        }

        private EmbyItem EpisodeDetail(string id, string name, int index, string container)
        {
            var item = Episode(id, name, index, played: id == "e1");
            item.Path = MediaRoot + $@"离线剧集乙\S01E{index:00}.{container}";
            item.MediaSources.Add(EpisodeSource(id, name, index, container));
            return item;
        }

        private static EmbyItem Episode(string id, string name, int index, bool played)
        {
            var item = new EmbyItem
            {
                Id = id,
                Name = name,
                Type = EmbyItemType.Episode,
                MediaType = "Video",
                SeriesId = "series-a",
                SeriesName = "离线剧集乙",
                SeasonId = "season-a",
                SeasonName = "第 1 季",
                ParentIndexNumber = 1,
                IndexNumber = index,
                UserData = new EmbyUserData { Played = played }
            };
            PrepareItem(item);
            return item;
        }

        private static MediaSource EpisodeSource(string id, string name, int index, string container) => new()
        {
            Id = "src-" + id,
            ItemId = id,
            Name = name,
            Path = MediaRoot + $@"离线剧集乙\S01E{index:00}.{container}",
            Container = container,
            Formats = [container],
            Type = "Default",
            Size = 262_144 + index * 1024,
            MediaStreams =
            [
                new MediaStream
                {
                    Index = 0, Type = "Video", Codec = container == "mkv" ? "h264" : "hevc",
                    DisplayTitle = name, Width = 1920, Height = 1080, IsDefault = true
                }
            ]
        };

        private EmbyItem MovieDetail()
        {
            var item = new EmbyItem
            {
                Id = "movie-a",
                Name = "离线电影甲",
                Type = EmbyItemType.Movie,
                MediaType = "Video",
                Path = MediaRoot + @"离线电影甲\movie-4k.mkv",
                UserData = new EmbyUserData { Played = false, IsFavorite = false },
                MediaSources =
                [
                    new MediaSource
                    {
                        Id = "src-4k", ItemId = "movie-a", Name = "4K HDR",
                        Path = MediaRoot + @"离线电影甲\movie-4k.mkv",
                        Container = "mkv", Formats = ["mkv", "hevc"], Type = "Default", Size = 1_610_612_736,
                        MediaStreams =
                        [
                            new MediaStream
                            {
                                Index = 0, Type = "Video", Codec = "hevc", CodecTag = "hvc1",
                                DisplayTitle = "4K HDR HEVC", Width = 3840, Height = 2160, BitRate = 15_000_000,
                                ReferenceFrameRate = 23.976, AverageFrameRate = 23.976, RealFrameRate = 23.976,
                                IsAVC = false, VideoRange = "HDR", VideoRangeType = "DOVIWithHDR10",
                                VideoDoViTitle = "Dolby Vision", DvVersionMajor = 1, DvProfile = 8, IsDefault = true
                            },
                            new MediaStream
                            {
                                Index = 1, Type = "Audio", Codec = "aac", DisplayTitle = "国语 AAC 5.1",
                                Language = "chi", DisplayLanguage = "中文", ChannelLayout = "5.1",
                                Channels = 6, BitRate = 640_000, IsDefault = true
                            },
                            new MediaStream
                            {
                                Index = 2, Type = "Subtitle", Codec = "srt", DisplayTitle = "简体中文",
                                Language = "chi", DisplayLanguage = "中文", IsDefault = true
                            }
                        ]
                    },
                    new MediaSource
                    {
                        Id = "src-1080", ItemId = "movie-a", Name = "1080p",
                        Path = MediaRoot + @"离线电影甲\movie-1080.mp4",
                        Container = "mp4", Formats = ["mp4", "h264"], Type = "Alternative", Size = 536_870_912,
                        MediaStreams =
                        [
                            new MediaStream
                            {
                                Index = 0, Type = "Video", Codec = "h264", DisplayTitle = "1080p H.264",
                                Width = 1920, Height = 1080, BitRate = 5_000_000, IsAVC = true,
                                AverageFrameRate = 24, RealFrameRate = 24, IsDefault = true
                            },
                            new MediaStream
                            {
                                Index = 1, Type = "Audio", Codec = "aac", DisplayTitle = "国语 AAC 2.0",
                                Language = "chi", DisplayLanguage = "中文", Channels = 2,
                                BitRate = 128_000, IsDefault = true
                            }
                        ]
                    }
                ]
            };
            PrepareItem(item);
            return item;
        }

        private static EmbyItem[] BoxMovieSummaries()
        {
            var one = new EmbyItem
            {
                Id = "box-movie-one",
                Name = "合集影片一",
                Type = EmbyItemType.Movie,
                MediaType = "Video",
                UserData = new EmbyUserData()
            };
            PrepareItem(one);
            var two = new EmbyItem
            {
                Id = "box-movie-two",
                Name = "合集影片二",
                Type = EmbyItemType.Movie,
                MediaType = "Video",
                UserData = new EmbyUserData()
            };
            PrepareItem(two);
            return [one, two];
        }

        private static EmbyItem BoxMovieDetail(string id, string name, string container, long size)
        {
            var item = new EmbyItem
            {
                Id = id,
                Name = name,
                Type = EmbyItemType.Movie,
                MediaType = "Video",
                Path = MediaRoot + $@"离线合集丙\{name}.{container}",
                UserData = new EmbyUserData(),
                MediaSources =
                [
                    new MediaSource
                    {
                        Id = "src-" + id, ItemId = id, Name = name,
                        Path = MediaRoot + $@"离线合集丙\{name}.{container}",
                        Container = container, Formats = [container], Type = "Default", Size = size,
                        MediaStreams =
                        [
                            new MediaStream
                            {
                                Index = 0, Type = "Video", Codec = container == "mkv" ? "h264" : "hevc",
                                DisplayTitle = name, Width = 1920, Height = 1080, IsDefault = true
                            }
                        ]
                    }
                ]
            };
            PrepareItem(item);
            return item;
        }

        private static void PrepareItem(EmbyItem item)
        {
            item.ImageTags[EmbyImageStore.Primary] = "fixture";
            item.CanDownload = true;
            item.CanDelete = true;
        }
    }
}
