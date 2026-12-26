using System.Net;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 用户令 2026-12-16：媒体详情页完成「删记录和源文件」「删记录和库文件」「删除记录及两端」之后要丝滑切回
    /// 首页。真实 Shell、真实主页海报点击、真实详情页与媒体管理确认窗，只连匿名假传输：三项都从暖主页返回并
    /// 完成封面返回转场；删光时等转场落定再走主页离场摘卡且后台核对不带回来；仅删源文件保留卡片；仅删记录
    /// 留在详情。单集有其他集仍切相邻集，删光才回首页（用户确认 2026-12-16）。
    /// </summary>
    private async Task MoviePilotDetailDeleteReturnAsync()
    {
        var motion = HomeMotion.PreferenceEnabled;
        var observations = new List<string>();
        Exception? failure = null;
        try
        {
            foreach (var action in new[] { MoviePilotHistoryAction.DeleteSource,
                MoviePilotHistoryAction.DeleteDestination, MoviePilotHistoryAction.DeleteAll })
                await CheckMovie(action);
            await CheckMovie(MoviePilotHistoryAction.DeleteRecord);
            await CheckIntermediatePage();
            await CheckDetachedHistory(clearSnapshot: false);
            await CheckDetachedHistory(clearSnapshot: true);
            await CheckEpisode(episodes: 2, MoviePilotHistoryAction.DeleteSource);
            await CheckEpisode(episodes: 2, MoviePilotHistoryAction.DeleteSource, hidePrevious: true);
            await CheckEpisode(episodes: 1, MoviePilotHistoryAction.DeleteSource);
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            HomeMotion.ApplyPreference(motion);
            try { await File.WriteAllLinesAsync(Path.Combine(_options.Paths.LogDirectory, "mp-delete-motion.txt"), observations); }
            catch (Exception logError) when (failure is not null)
            {
                throw new AggregateException("删除返回和回执写入均失败", failure, logError);
            }
        }

        async Task CheckMovie(MoviePilotHistoryAction action)
        {
            var server = new DetailDeleteReturnServer { Poster = await FixtureImageAsync(260, 375) };
            using var fixture = await CreateFixture(server).SelectDefaultAsync();
            fixture.Settings.Ui.ShowHomeBanner = false;
            fixture.Settings.Ui.AnimationsEnabled = true;
            fixture.Transport.Reply = server.EmbyAsync;
            var service = await ConnectMoviePilotAsync(fixture);
            await service.HistoryCapabilitiesAsync(CancellationToken.None);
            var shell = AddProbeShell(fixture);
            fixture.Actions.CaptureOpen = shell.OpenItem;
            var frame = shell.Pages;
            MoviePilotMediaManagementDialog? dialog = null;
            var receipts = new List<CardDetailTransitionReceipt>();
            Action? detach = null;
            bool? returnPrepared = null;
            bool? detailVisible = null;
            bool? homeLoadedAtEnd = null;
            bool? cardLoadedAtEnd = null;
            bool? imageAtEnd = null;
            bool? artworkAtEnd = null;
            int? removalAtEnd = null;
            WeakReference<PosterCard>? clicked = null;
            var timings = new BrowseTimingSink();
            var ownTiming = false;
            NavigationTimingRun? deletion = null;
            void Observe(CardDetailTransitionReceipt receipt)
            {
                receipts.Add(receipt);
                if (receipt.Direction != "return" || !receipt.Terminal) return;
                if (frame.Content is HomePage page)
                {
                    homeLoadedAtEnd = page.IsLoaded;
                    removalAtEnd = page.RemovalMotions;
                }
                if (clicked?.TryGetTarget(out var poster) == true)
                {
                    cardLoadedAtEnd = poster.IsLoaded;
                    imageAtEnd = poster.ConnectedPoster.Source is not null;
                    artworkAtEnd = poster.Card?.LoadedPosterArtwork is not null;
                }
            }
            void Navigating(object sender, NavigatingCancelEventArgs args)
            {
                if (detach is null && args.NavigationMode == NavigationMode.New && args.Parameter is DetailRequest)
                    detach = CardDetailTransition.Observe(frame, Observe);
                if (args.NavigationMode == NavigationMode.Back)
                {
                    returnPrepared = CardDetailTransition.Returning(frame);
                    if (frame.Content is DetailPage departing)
                        detailVisible = CardDetailTransition.VisibleImage(departing.ConnectedPoster);
                }
            }
            frame.Navigating += Navigating;
            var suffix = action switch
            {
                MoviePilotHistoryAction.DeleteSource => "source",
                MoviePilotHistoryAction.DeleteDestination => "destination",
                MoviePilotHistoryAction.DeleteAll => "all",
                _ => "record"
            };
            try
            {
                HomeMotion.ApplyPreference(true);
                ResizeInspect(1280, 900);
                await LayoutAsync(shell);
                await (Task)Call(shell, "EnterShellAsync")!;
                await UntilAsync(() => shell.ActiveContentReady);
                var home = (HomePage)frame.Content;
                await UntilAsync(() => home.IsReady && Cards(home).Any(card => card.Item.Id == DetailDeleteReturnServer.MovieId));
                await LayoutAsync(home);
                PosterCard? source = null;
                await UntilAsync(() =>
                {
                    source = Descendants(home).OfType<PosterCard>().FirstOrDefault(card =>
                        card.Card?.Item.Id == DetailDeleteReturnServer.MovieId && CardDetailTransition.ArrangedImage(card.ConnectedPoster));
                    return source is not null;
                });
                Require(source is not null, "前置条件不成立：主页没有已呈现的电影海报");
                clicked = new(source!);
                await source!.Card!.EnsurePosterAsync();
                await UntilAsync(() => !source.PosterArrivalRunning);
                Button? button = null;
                for (var parent = VisualTreeHelper.GetParent(source); parent is not null; parent = VisualTreeHelper.GetParent(parent))
                    if (parent is Button found) { button = found; break; }
                Require(button is not null, "主页海报没有生产点击按钮");
                await SaveProbeScreenAsync($"mp-detail-delete-{suffix}-home-before.png");
                ((IInvokeProvider)new ButtonAutomationPeer(button!).GetPattern(PatternInterface.Invoke)).Invoke();
                await UntilAsync(() => frame.Content is DetailPage { IsReady: true });
                var detail = (DetailPage)frame.Content;
                await UntilAsync(() => receipts.Any(receipt => receipt.Direction == "forward" && (receipt.Completed || receipt.Terminal))
                    || !HomeMotion.AnimationsEnabled, 120);
                if (HomeMotion.AnimationsEnabled)
                    Require(receipts.Any(receipt => receipt.Direction == "forward" && receipt.Started),
                        "前置条件不成立：主页点击进入详情没有启动封面关联转场");
                await LayoutAsync(detail);
                var scope = fixture.Session.Capture();
                var item = scope.Bind(server.Movie());
                var latestBefore = server.LatestReads;
                // 在 ShowAsync 前建立异步上下文，关闭后外壳自动 GoBack 没有新的返回按钮点击。
                // 仅在探针自己拥有记录器时启动和释放，不覆盖宿主的诊断。
                if (action != MoviePilotHistoryAction.DeleteRecord && !NavigationTiming.Enabled)
                {
                    NavigationTiming.Start(new NavigationTimingRecorder(timings));
                    ownTiming = true;
                    deletion = NavigationTiming.Click("detail-delete");
                }
                var operation = (Task)Call(shell, "ShowMoviePilotHistoryActionAsync", scope, item, action)!;
                await UntilAsync(() => (dialog = Get<MoviePilotMediaManagementDialog?>(shell, "_moviePilotDialog"))
                    is { IsPrimaryButtonEnabled: true });
                Require(dialog is not null && dialog.Records.Count == 1 && server.Writes == 0,
                    "媒体管理确认窗未列出一条记录或提前提交");
                await LayoutAsync(dialog!);
                await SaveProbeScreenAsync($"mp-detail-delete-{suffix}-dialog.png", PopupContaining(dialog!));
                await InvokeMediaCardDialogAsync(dialog!, "PrimaryButton");
                await UntilAsync(() => server.Writes == 1 && dialog!.PrimaryButtonText.Length == 0 && dialog.CloseButtonText == "关闭");
                var sourceDeleted = action is MoviePilotHistoryAction.DeleteSource or MoviePilotHistoryAction.DeleteAll;
                var destinationDeleted = action is MoviePilotHistoryAction.DeleteDestination or MoviePilotHistoryAction.DeleteAll;
                Require(server.LastQuery == $"?deletesrc={(sourceDeleted ? "true" : "false")}&deletedest={(destinationDeleted ? "true" : "false")}",
                    "删除范围与所选档位不一致");
                Require(dialog!.SourceFilesRemoved == sourceDeleted && dialog.LibrarySubjectRemoved == destinationDeleted,
                    "确认结果没有准确区分源文件与媒体库文件是否删光");
                await InvokeMediaCardDialogAsync(dialog, "CloseButton");
                await operation;

                if (action == MoviePilotHistoryAction.DeleteRecord)
                {
                    Require(ReferenceEquals(frame.Content, detail) && detail.ViewModel.CurrentItem?.Id == DetailDeleteReturnServer.MovieId,
                        "仅删除记录离开了详情页");
                    Require(Cards(home).Any(card => card.Item.Id == DetailDeleteReturnServer.MovieId) && home.RemovalMotions == 0,
                        "仅删除记录误摘了主页卡片");
                    Require(receipts.All(receipt => receipt.Direction != "return"), "仅删除记录误走了返回转场");
                    return;
                }

                Require(frame.Content is HomePage, $"删除（{action}）完成后没有切回首页");
                var landed = (HomePage)frame.Content;
                Require(ReferenceEquals(landed, home), $"删除（{action}）回首页没有复用暖主页实例");
                await UntilAsync(() => landed.IsLoaded && !landed.ViewModel.Busy, 200);
                await LayoutAsync(landed);
                if (HomeMotion.AnimationsEnabled)
                {
                    var terminals = receipts.Where(receipt => receipt.Direction == "return" && receipt.Terminal).ToArray();
                    var stages = timings.Snapshot().Where(entry => entry.RunId == deletion?.RunId &&
                        (entry.Stage.StartsWith("card-return-", StringComparison.Ordinal) || entry.Stage is "page-loaded" or "first-layout"))
                        .Select(entry => $"{entry.Stage}@{entry.ElapsedMs:F0}ms");
                    observations.Add($"{action} prepared={returnPrepared} visible={detailVisible} loaded={homeLoadedAtEnd}/{cardLoadedAtEnd} "
                        + $"image={imageAtEnd}/{artworkAtEnd} removals={removalAtEnd}/{landed.RemovalMotions} "
                        + $"ownClock={ownTiming} stages={string.Join(",", stages)} receipts={string.Join(" | ", receipts)}");
                    Require(returnPrepared == true && removalAtEnd == 0 &&
                        terminals is [{ Started: true, Completed: true, TimedOut: false, Reason: ConnectedMotionReason.None }],
                        $"删除（{action}）回首页没有完成封面返回转场。返回准备={returnPrepared}，详情图可见={detailVisible}，"
                        + $"终态时首页/卡片已加载={homeLoadedAtEnd}/{cardLoadedAtEnd}，位图/实际图标识存在={imageAtEnd}/{artworkAtEnd}，"
                        + $"终态时/当前摘卡次数={removalAtEnd}/{landed.RemovalMotions}，仍在返回={CardDetailTransition.Returning(frame)}，"
                        + $"自有计时={ownTiming}，阶段={string.Join(" | ", stages)}，回执={string.Join(" | ", receipts)}");
                    Require(!CardDetailTransition.Returning(frame), "删除回首页后返回转场没有落定");
                }
                Require(Get<bool>(landed, "_shelfEntranceSuppressed"), "删除回首页仍播放了货架入场动画");
                Require(!Get<Button>(shell, "BackButton").IsEnabled && !Get<Button>(shell, "ForwardButton").IsEnabled
                    && frame.BackStack.Count == 0 && frame.ForwardStack.Count == 0,
                    "已删详情仍留在返回或前进历史里");
                var removed = (RemovedMedia)fixture.Services.GetService(typeof(RemovedMedia))!;
                Require(landed.RemovalMotions == (destinationDeleted ? 1 : 0), destinationDeleted
                    ? $"删除（{action}）回首页没有走主页离场摘卡或重复摘卡"
                    : "删记录和源文件保留了库文件，却把主页卡片摘掉了");
                if (destinationDeleted)
                {
                    Require(Cards(landed).All(card => card.Item.Id != DetailDeleteReturnServer.MovieId),
                        $"删除（{action}）后主页仍显示已删条目");
                    Require(Cards(landed).Any(card => card.Item.Id == DetailDeleteReturnServer.OtherId),
                        $"删除（{action}）误删了对照条目");
                    Require(landed.ViewModel.Slides.All(slide => slide.Item.Id != DetailDeleteReturnServer.MovieId),
                        $"删除（{action}）后主页轮播仍显示已删条目");
                    Require(removed.Hides(item), "删除库文件后没有记住本次运行内隐藏");
                    await UntilAsync(() => server.LatestReads > latestBefore && !Get<bool>(landed.ViewModel, "_watchBusy"), 200);
                    await LayoutAsync(landed);
                    Require(Cards(landed).All(card => card.Item.Id != DetailDeleteReturnServer.MovieId),
                        $"删除（{action}）后主页后台核对把已删条目带回来了");
                }
                else
                {
                    Require(Cards(landed).Any(card => card.Item.Id == DetailDeleteReturnServer.MovieId),
                        "删记录和源文件保留了库文件，却把主页卡片摘掉了");
                    Require(!removed.Hides(item), "仅删源文件误记成媒体库已删除");
                }
                await SaveProbeScreenAsync($"mp-detail-delete-{suffix}-home-after.png");
            }
            finally
            {
                if (ownTiming) NavigationTiming.Stop();
                detach?.Invoke();
                frame.Navigating -= Navigating;
                dialog?.Hide();
                Call(shell, "StopMoviePilotMonitoring");
                RemoveProbeShell(shell);
                ResizeInspect(1420, 980);
            }
        }

        // 主页不是紧挨着的上一页（主页 → 中间页 → 详情）：删除后丢掉中间页直接回主页，历史里不留已删详情。
        async Task CheckIntermediatePage()
        {
            var server = new DetailDeleteReturnServer { Poster = await FixtureImageAsync(260, 375) };
            using var fixture = await CreateFixture(server).SelectDefaultAsync();
            fixture.Settings.Ui.ShowHomeBanner = false;
            fixture.Transport.Reply = server.EmbyAsync;
            var service = await ConnectMoviePilotAsync(fixture);
            await service.HistoryCapabilitiesAsync(CancellationToken.None);
            var shell = AddProbeShell(fixture);
            var frame = shell.Pages;
            MoviePilotMediaManagementDialog? dialog = null;
            try
            {
                ResizeInspect(1280, 900);
                await LayoutAsync(shell);
                await (Task)Call(shell, "EnterShellAsync")!;
                await UntilAsync(() => shell.ActiveContentReady);
                Require(frame.Content is HomePage, "前置条件不成立：外壳未进入主页");
                frame.Navigate(typeof(Page), null, new SuppressNavigationTransitionInfo());
                var scope = fixture.Session.Capture();
                var item = scope.Bind(server.Movie());
                frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, item), new SuppressNavigationTransitionInfo());
                var detail = (DetailPage)frame.Content;
                await UntilAsync(() => detail.IsReady);
                Require(frame.BackStack.Count == 2 && frame.BackStack[0].SourcePageType == typeof(HomePage),
                    "前置条件不成立：返回栈不是主页、中间页、详情");
                var operation = (Task)Call(shell, "ShowMoviePilotHistoryActionAsync", scope, item,
                    MoviePilotHistoryAction.DeleteDestination)!;
                await UntilAsync(() => (dialog = Get<MoviePilotMediaManagementDialog?>(shell, "_moviePilotDialog"))
                    is { IsPrimaryButtonEnabled: true });
                await InvokeMediaCardDialogAsync(dialog!, "PrimaryButton");
                await UntilAsync(() => server.Writes == 1 && dialog!.PrimaryButtonText.Length == 0);
                await InvokeMediaCardDialogAsync(dialog!, "CloseButton");
                await operation;
                Require(frame.Content is HomePage, "主页隔着中间页时删除完成没有直接回首页");
                var landed = (HomePage)frame.Content;
                await UntilAsync(() => landed.IsLoaded && !landed.ViewModel.Busy, 200);
                await LayoutAsync(landed);
                Require(frame.BackStack.Count == 0 && frame.ForwardStack.Count == 0
                    && !Get<Button>(shell, "BackButton").IsEnabled && !Get<Button>(shell, "ForwardButton").IsEnabled,
                    "隔着中间页回首页后仍留着中间页或已删详情的返回/前进历史");
                Require(landed.RemovalMotions == 1 && Cards(landed).All(card => card.Item.Id != DetailDeleteReturnServer.MovieId)
                    && Cards(landed).Any(card => card.Item.Id == DetailDeleteReturnServer.OtherId),
                    "隔着中间页回首页后没有摘掉已删卡片或误删对照卡片");
                Require(Get<bool>(landed, "_shelfEntranceSuppressed"), "隔着中间页回首页仍播放了货架入场动画");
            }
            finally
            {
                dialog?.Hide();
                Call(shell, "StopMoviePilotMonitoring");
                RemoveProbeShell(shell);
                ResizeInspect(1420, 980);
            }
        }

        // 返回栈里没有主页（例如直接落在详情）：显式导航回主页，抑制货架入场并清掉已删详情，不留下可返回/前进的详情。
        // clearSnapshot=true 进一步清掉主页缓存与快照，验证冷主页重载也在记住已删条目后启动且不带回已删项。
        async Task CheckDetachedHistory(bool clearSnapshot)
        {
            var server = new DetailDeleteReturnServer { Poster = await FixtureImageAsync(260, 375) };
            using var fixture = await CreateFixture(server).SelectDefaultAsync();
            fixture.Settings.Ui.ShowHomeBanner = false;
            fixture.Transport.Reply = server.EmbyAsync;
            var service = await ConnectMoviePilotAsync(fixture);
            await service.HistoryCapabilitiesAsync(CancellationToken.None);
            var shell = AddProbeShell(fixture);
            var frame = shell.Pages;
            MoviePilotMediaManagementDialog? dialog = null;
            try
            {
                ResizeInspect(1280, 900);
                await LayoutAsync(shell);
                await (Task)Call(shell, "EnterShellAsync")!;
                await UntilAsync(() => shell.ActiveContentReady);
                Require(frame.Content is HomePage, "前置条件不成立：外壳未进入主页");
                var home = (HomePage)frame.Content;
                await UntilAsync(() => home.IsReady && Cards(home).Any(card => card.Item.Id == DetailDeleteReturnServer.MovieId));
                await LayoutAsync(home);
                frame.Navigate(typeof(Page), null, new SuppressNavigationTransitionInfo());
                var scope = fixture.Session.Capture();
                var item = scope.Bind(server.Movie());
                frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, item), new SuppressNavigationTransitionInfo());
                var detail = (DetailPage)frame.Content;
                await UntilAsync(() => detail.IsReady);
                frame.BackStack.Clear();
                if (clearSnapshot)
                {
                    var cacheSize = frame.CacheSize;
                    frame.CacheSize = 0;
                    frame.CacheSize = cacheSize;
                    ((BrowseSnapshotStore)fixture.Services.GetService(typeof(BrowseSnapshotStore))!).Clear();
                }
                Require(frame.BackStack.Count == 0, "前置条件不成立：返回栈里仍留着主页");
                var latestBefore = server.LatestReads;
                var operation = (Task)Call(shell, "ShowMoviePilotHistoryActionAsync", scope, item,
                    MoviePilotHistoryAction.DeleteDestination)!;
                await UntilAsync(() => (dialog = Get<MoviePilotMediaManagementDialog?>(shell, "_moviePilotDialog"))
                    is { IsPrimaryButtonEnabled: true });
                await InvokeMediaCardDialogAsync(dialog!, "PrimaryButton");
                await UntilAsync(() => server.Writes == 1 && dialog!.PrimaryButtonText.Length == 0);
                await InvokeMediaCardDialogAsync(dialog!, "CloseButton");
                await operation;
                Require(frame.Content is HomePage, "历史里没有主页时删除完成没有切回首页");
                var landed = (HomePage)frame.Content;
                await UntilAsync(() => landed.IsLoaded && !landed.ViewModel.Busy && server.LatestReads > latestBefore, 200);
                await LayoutAsync(landed);
                Require(frame.BackStack.Count == 0 && frame.ForwardStack.Count == 0
                    && !Get<Button>(shell, "BackButton").IsEnabled && !Get<Button>(shell, "ForwardButton").IsEnabled,
                    "显式回首页后仍留着已删详情的返回或前进历史");
                Require(Get<bool>(landed, "_shelfEntranceSuppressed"), "显式回首页仍播放了货架入场动画");
                Require(Cards(landed).All(card => card.Item.Id != DetailDeleteReturnServer.MovieId)
                    && Cards(landed).Any(card => card.Item.Id == DetailDeleteReturnServer.OtherId),
                    "显式回首页后没有摘掉已删卡片或误删对照卡片");
                var removed = (RemovedMedia)fixture.Services.GetService(typeof(RemovedMedia))!;
                Require(removed.Hides(item), "显式回首页后没有记住本次运行内隐藏");
                await Task.Delay(150);
                await LayoutAsync(landed);
                Require(Cards(landed).All(card => card.Item.Id != DetailDeleteReturnServer.MovieId),
                    "显式回首页后的核对或冷重载把已删条目带回来了");
            }
            finally
            {
                dialog?.Hide();
                Call(shell, "StopMoviePilotMonitoring");
                RemoveProbeShell(shell);
                ResizeInspect(1420, 980);
            }
        }

        async Task CheckEpisode(int episodes, MoviePilotHistoryAction action, bool hidePrevious = false)
        {
            var server = new EpisodeDetailReturnServer(episodes) { Poster = await FixtureImageAsync(260, 375) };
            using var fixture = await CreateFixture(server).SelectDefaultAsync();
            fixture.Settings.Ui.ShowHomeBanner = false;
            fixture.Settings.Ui.AnimationsEnabled = true;
            fixture.Transport.Reply = server.MediaAsync;
            var service = await ConnectMoviePilotAsync(fixture);
            await service.HistoryCapabilitiesAsync(CancellationToken.None);
            var shell = AddProbeShell(fixture);
            var frame = shell.Pages;
            ResizeInspect(1280, 900);
            try
            {
                await LayoutAsync(shell);
                await (Task)Call(shell, "EnterShellAsync")!;
                await UntilAsync(() => shell.ActiveContentReady);
                var scope = fixture.Session.Capture();
                var item = scope.Bind(server.Current());
                var removed = (RemovedMedia)fixture.Services.GetService(typeof(RemovedMedia))!;
                frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, item));
                var detail = (DetailPage)frame.Content;
                await UntilAsync(() => detail.IsReady && detail.ViewModel.Episodes.Count == episodes);
                if (hidePrevious) removed.Remember(scope.Bind(server.EpisodeItem(1)));
                await LayoutAsync(detail);
                await (Task)Call(shell, "ShowMoviePilotHistoryActionAsync", scope, item, action)!;
                Require(server.Writes == 1 && server.LastQuery == "?deletesrc=true&deletedest=false",
                    "单集仅删源没有按选定范围提交一次");
                if (episodes > 1 && !hidePrevious)
                {
                    await UntilAsync(() => frame.Content is DetailPage { IsReady: true } landed
                        && landed.ViewModel.CurrentItem?.IndexNumber == 1, 160);
                    Require(frame.Content is DetailPage { IsReady: true } landed && landed.ViewModel.CurrentItem?.IndexNumber == 1,
                        "单集还有其他集时没有切到相邻集");
                    Require(!removed.Hides(item), "单集还有相邻集时误记删除");
                }
                else
                {
                    Require(frame.Content is HomePage, hidePrevious
                        ? "其余相邻集已隐藏时单集仅删源没有回首页"
                        : "唯一一集仅删源后没有回首页");
                    Require(!removed.Hides(item), "单集仅删源仍保留库文件，却把主页卡片记成已删");
                }
            }
            finally
            {
                Call(shell, "StopMoviePilotMonitoring");
                RemoveProbeShell(shell);
                ResizeInspect(1420, 980);
            }
        }

        static IEnumerable<CardItem> Cards(HomePage home) => home.ViewModel.Shelves.SelectMany(shelf => shelf.Cards);
    }

    private sealed class DetailDeleteReturnServer : HttpMessageHandler
    {
        internal byte[] Poster { get; init; } = [];
        internal const string MovieId = "mp-detail-return-movie";
        internal const string OtherId = "mp-detail-return-other";
        private const string Title = "离线详情删除回首页测试电影";
        public int Writes { get; private set; }
        public string LastQuery { get; private set; } = "";
        public int LatestReads { get; private set; }

        internal EmbyItem Movie() => new()
        {
            Id = MovieId,
            Name = Title,
            Type = EmbyItemType.Movie,
            Path = "/library/movie.mkv",
            ProviderIds = new Dictionary<string, string> { ["Tmdb"] = "1" },
            ImageTags = new Dictionary<string, string> { ["Primary"] = "poster" },
            RunTimeTicks = TimeSpan.FromMinutes(100).Ticks,
            ProductionYear = 2026,
            MediaSources = [new MediaSource
            {
                Id = "source-movie", Name = "1080p", Path = "/library/movie.mkv", Container = "mkv",
                MediaStreams = [new() { Type = "Video", Codec = "h264", Width = 1920, Height = 1080 }]
            }]
        };

        internal static EmbyItem Other() => new()
        {
            Id = OtherId,
            Name = "离线详情删除回首页对照电影",
            Type = EmbyItemType.Movie,
            Path = "/library/other.mkv",
            ImageTags = new Dictionary<string, string> { ["Primary"] = "poster" }
        };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.RequestUri!.Host == "moviepilot.invalid", "详情删除回首页探针拒绝真实 MoviePilot");
            token.ThrowIfCancellationRequested();
            var path = request.RequestUri.AbsolutePath;
            if (path.EndsWith("login/access-token", StringComparison.Ordinal)) return Json(new { access_token = "fixture-token" });
            if (path.EndsWith("dashboard/system", StringComparison.Ordinal)) return Json(new { version = "fixture" });
            if (path.EndsWith("user/current", StringComparison.Ordinal)) return Json(new { is_active = true, is_superuser = true });
            if (path.EndsWith("system/global/user", StringComparison.Ordinal)) return Json(new { AI_AGENT_ENABLE = false });
            if (path.EndsWith("/subscribe/", StringComparison.Ordinal)) return Json(Array.Empty<object>());
            if (path == "/api/v1/history/transfer" && request.Method == HttpMethod.Get)
                return Json(new
                {
                    success = true,
                    data = new
                    {
                        total = 1,
                        list = new[]
                        {
                            new
                            {
                                id = 1, title = Title, type = "电影", status = true, mode = "softlink",
                                media_source = "themoviedb", media_id = "1",
                                src = "/downloads/movie.mkv", dest = "/library/movie.mkv",
                                src_fileitem = new { storage = "local", type = "file", path = "/downloads/movie.mkv" },
                                dest_fileitem = new { storage = "local", type = "file", path = "/library/movie.mkv" }
                            }
                        }
                    }
                });
            if (path == "/api/v1/history/transfer" && request.Method == HttpMethod.Delete)
            {
                Writes++;
                LastQuery = request.RequestUri.Query;
                await request.Content!.ReadAsStringAsync(token);
                var deleteSource = LastQuery.Contains("deletesrc=true", StringComparison.Ordinal);
                var deleteDestination = LastQuery.Contains("deletedest=true", StringComparison.Ordinal);
                return Json(new
                {
                    success = true,
                    data = new
                    {
                        source = new { status = deleteSource ? "deleted" : "not_requested" },
                        destination = new { status = deleteDestination ? "deleted" : "not_requested" },
                        history = "deleted"
                    }
                });
            }
            throw new InvalidOperationException("详情删除回首页探针拒绝未登记 MoviePilot 请求：" + request.Method + " " + path);
        }

        internal Task<HttpResponseMessage> EmbyAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Require(request.Method == HttpMethod.Get, "详情删除回首页探针拒绝媒体服务器写入");
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Poster) });
            if (path.EndsWith("/Items/Resume", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = new[] { Movie(), Other() }, TotalRecordCount = 2 }));
            if (path.EndsWith("/Items/Latest", StringComparison.Ordinal))
            {
                LatestReads++;
                return Task.FromResult(Json(new[] { Movie(), Other() }));
            }
            if (path.EndsWith("/Shows/NextUp", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = Array.Empty<EmbyItem>(), TotalRecordCount = 0 }));
            if (path.EndsWith("/Items/" + MovieId, StringComparison.Ordinal)) return Task.FromResult(Json(Movie()));
            if (path.EndsWith("/Items/" + OtherId, StringComparison.Ordinal)) return Task.FromResult(Json(Other()));
            if (path.EndsWith("/Items", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = Array.Empty<EmbyItem>(), TotalRecordCount = 0 }));
            return Task.FromResult(FakeTransport.Standard(request));
        }

        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
        { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(value), System.Text.Encoding.UTF8, "application/json") };
    }

    private sealed class EpisodeDetailReturnServer(int episodes) : HttpMessageHandler
    {
        internal byte[] Poster { get; init; } = [];
        public int Writes { get; private set; }
        public string LastQuery { get; private set; } = "";
        private EmbyItem Series() => new()
        {
            Id = "detail-return-series",
            Name = "离线详情删除回首页剧集",
            Type = EmbyItemType.Series,
            ProviderIds = new() { ["Tmdb"] = "4242" },
            ChildCount = episodes
        };
        private static EmbyItem Season() => new()
        {
            Id = "detail-return-season",
            Name = "第 1 季",
            Type = EmbyItemType.Season,
            IndexNumber = 1,
            SeriesId = "detail-return-series",
            SeriesName = "离线详情删除回首页剧集"
        };
        internal EmbyItem Current() => Episode(episodes);
        internal EmbyItem EpisodeItem(int number) => Episode(number);
        private EmbyItem Episode(int number) => new()
        {
            Id = $"detail-return-e{number}",
            Name = $"第 {number} 集",
            Type = EmbyItemType.Episode,
            SeriesId = "detail-return-series",
            SeriesName = "离线详情删除回首页剧集",
            SeasonId = "detail-return-season",
            ParentId = "detail-return-season",
            IndexNumber = number,
            ParentIndexNumber = 1,
            Path = $"/library/S01E{number:00}.mkv",
            PremiereDate = DateTimeOffset.UnixEpoch.AddDays(number),
            RunTimeTicks = TimeSpan.FromMinutes(23).Ticks,
            ImageTags = new Dictionary<string, string> { ["Primary"] = "poster" },
            MediaSources = [new MediaSource
            {
                Id = $"source-{number}", Name = "1080p", Path = $"/library/S01E{number:00}.mkv",
                Container = "mkv", MediaStreams = [new() { Type = "Video", Codec = "h264", Width = 1920, Height = 1080 }]
            }]
        };

        internal Task<HttpResponseMessage> MediaAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Require(request.Method == HttpMethod.Get, "详情删除回首页探针拒绝媒体服务器写入");
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Poster) });
            if (path.EndsWith("/Items/detail-return-series", StringComparison.Ordinal)) return Task.FromResult(Json(Series()));
            if (path.EndsWith("/Items/detail-return-season", StringComparison.Ordinal)) return Task.FromResult(Json(Season()));
            var number = Enumerable.Range(1, episodes).FirstOrDefault(value => path.EndsWith($"/Items/detail-return-e{value}", StringComparison.Ordinal));
            if (number > 0) return Task.FromResult(Json(Episode(number)));
            if (path.Contains("/Shows/detail-return-series/", StringComparison.Ordinal))
                return Task.FromResult(path.EndsWith("/Seasons", StringComparison.Ordinal)
                    ? Json(new { Items = new[] { Season() }, TotalRecordCount = 1 })
                    : Json(new { Items = Enumerable.Range(1, episodes).Select(Episode).ToArray(), TotalRecordCount = episodes }));
            if (path.EndsWith("/Items/Latest", StringComparison.Ordinal)) return Task.FromResult(Json(Array.Empty<EmbyItem>()));
            if (path.EndsWith("/Items/Resume", StringComparison.Ordinal) || path.EndsWith("/Shows/NextUp", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = Array.Empty<EmbyItem>(), TotalRecordCount = 0 }));
            if (path.EndsWith("/Items", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = Array.Empty<EmbyItem>(), TotalRecordCount = 0 }));
            return Task.FromResult(FakeTransport.Standard(request));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.RequestUri!.Host == "moviepilot.invalid", "详情删除回首页探针拒绝真实 MoviePilot");
            token.ThrowIfCancellationRequested();
            var path = request.RequestUri.AbsolutePath;
            if (path.EndsWith("login/access-token", StringComparison.Ordinal)) return Json(new { access_token = "fixture-token" });
            if (path.EndsWith("dashboard/system", StringComparison.Ordinal)) return Json(new { version = "fixture" });
            if (path.EndsWith("user/current", StringComparison.Ordinal)) return Json(new { is_active = true, is_superuser = true });
            if (path.EndsWith("system/global/user", StringComparison.Ordinal)) return Json(new { AI_AGENT_ENABLE = false });
            if (path.EndsWith("/subscribe/", StringComparison.Ordinal)) return Json(Array.Empty<object>());
            if (path == "/api/v1/history/transfer" && request.Method == HttpMethod.Get)
                return Json(new
                {
                    success = true,
                    data = new
                    {
                        total = 1,
                        list = new[]
                        {
                            new
                            {
                                id = 21, title = Series().Name, type = "电视剧", status = true, mode = "copy",
                                media_source = "themoviedb", media_id = "4242", seasons = "S01", episodes = $"E{episodes:00}",
                                src_fileitem = new { storage = "local", type = "file", path = $"/downloads/S01E{episodes:00}.mkv" },
                                dest_fileitem = new { storage = "local", type = "file", path = Current().Path }
                            }
                        }
                    }
                });
            if (path == "/api/v1/history/transfer" && request.Method == HttpMethod.Delete)
            {
                Writes++;
                LastQuery = request.RequestUri.Query;
                await request.Content!.ReadAsStringAsync(token);
                return Json(new
                {
                    success = true,
                    data = new
                    {
                        source = new { status = "deleted" },
                        destination = new { status = "not_requested" },
                        history = "deleted"
                    }
                });
            }
            throw new InvalidOperationException("详情删除回首页探针拒绝未登记 MoviePilot 请求：" + request.Method + " " + path);
        }

        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
        { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(value), System.Text.Encoding.UTF8, "application/json") };
    }
}
