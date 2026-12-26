using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotSubscriptionPosterRefreshAsync()
    {
        using var server = new SubscriptionProbeServer { Poster = await FixtureImageAsync(), FailedImageUrl = "https://poster.invalid/1.png" };
        var (_, service) = SubscriptionService(server);
        var view = new MoviePilotSubscriptionsView();
        _root.Children.Add(view);
        view.Attach(service, null);
        try
        {
            await UntilAsync(() => view.ViewModel.IsReady);
            await LayoutAsync(view);
            var card = view.ViewModel.Movies[0];
            await UntilAsync(() => server.ImageRequests.Contains(server.FailedImageUrl));
            await SettleAsync();
            var requests = server.ImageRequests.Count;
            var failedRequests = server.ImageRequests.Count(url => url == "https://poster.invalid/1.png");
            Require(card.Poster is null, "失败图片没有保留占位");
            await SettleAsync();
            Require(server.ImageRequests.Count == requests, "失败图片自动循环重试");
            server.FailedImageUrl = null;
            await view.ViewModel.ReloadAsync();
            await UntilAsync(() => card.Poster is not null);
            Require(ReferenceEquals(card, view.ViewModel.Movies[0]), "刷新重建了订阅卡片");
            var retried = server.ImageRequests.Count(url => url == "https://poster.invalid/1.png");
            Require(retried == failedRequests + 1, $"失败图片刷新请求次数错误：刷新前 {failedRequests}，刷新后 {retried}");
            var oldPoster = card.Poster;
            server.Items[1]["poster"] = "https://poster.invalid/replaced.png";
            await view.ViewModel.ReloadAsync();
            await UntilAsync(() => card.Poster is not null && !ReferenceEquals(card.Poster, oldPoster));
            Require(server.ImageRequests.Count(url => url == "https://poster.invalid/replaced.png") == 1, "换图没有使用新的 URL");
            requests = server.ImageRequests.Count;
            await view.ViewModel.ReloadAsync();
            await SettleAsync();
            Require(server.ImageRequests.Count == requests, "成功的图片被刷新反复请求");
        }
        finally { view.Release(); _root.Children.Remove(view); }
    }

    private async Task MoviePilotSubscriptionFilesRecoveryAsync()
    {
        using var server = new SubscriptionProbeServer { Poster = await FixtureImageAsync() };
        var (_, service) = SubscriptionService(server);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var pending = Pending<HttpResponseMessage>();
        fixture.Transport.Reply = (request, _) => request.RequestUri!.AbsolutePath.Contains("/Episodes", StringComparison.Ordinal)
            ? pending.Task : Task.FromResult(Json(new { Items = new[] { new EmbyItem { Id = "linked-show", Type = EmbyItemType.Series, ProviderIds = new() { ["Tmdb"] = "4" } } } }));
        var scope = fixture.Session.Capture();
        var page = new MoviePilotSubscriptionPage();
        _root.Children.Add(page);
        page.Attach(new(service, subscription, scope, _ => Task.CompletedTask));
        try
        {
            var vm = page.ViewModel;
            await UntilAsync(() => vm.Episodes.Count > 0 && page.MediaViewModel.IsReady);
            var seasons = Get<MoviePilotMediaSeasonsView>(page, "MediaSeasons");
            seasons.StartBringIntoView();
            await LayoutAsync(page);
            seasons.ShowSubscriptionFiles();
            await LayoutAsync(page);
            // ItemsRepeater 换过一遍数据之后，旧那一格的容器要等布局把它收走：这一句等它收干净再量。
            // 收不干净（真在屏上画出两行同一个集）就照实报数 —— 2026-10-18 之前这里是一次 `Single`，
            // 撞上那半拍只给一句「Sequence contains more than one matching element」，看不出是几个、是哪个键。
            Button[] plays = [];
            for (var attempt = 0; attempt < 40; attempt++)
            {
                plays = [.. Descendants(seasons).OfType<Button>().Where(button => button.Name == "PlaySubscriptionEpisode"
                    && ReferenceEquals(button.Command, vm.Episodes[0].PlayCommand))];
                if (plays.Length == 1) break;
                await Task.Delay(25);
                await LayoutAsync(page);
            }
            Require(plays.Length == 1, $"订阅集列表里第一集的播放键有 {plays.Length} 个（应为 1）");
            var playButton = plays[0];
            var headPlay = Get<Button>(page, "PlayMediaLibraryItem");
            Require(playButton.Visibility == Visibility.Collapsed && headPlay.Visibility == Visibility.Collapsed, "匹配完成前出现播放入口");
            pending.SetResult(Json(new
            {
                Items = new[] { new EmbyItem { Id = "play-1", Type = EmbyItemType.Episode, ParentIndexNumber = 1,
                IndexNumber = 1, SeriesId = "linked-show", Path = "/library/01.mkv" } }
            }));
            await UntilAsync(() => vm.IsReady);
            Require(vm.Episodes[0].HasPlayableTarget, "没有匹配到假播放条目：" + vm.PlaybackStatus + "；" + vm.NoticeMessage);
            Require(playButton.Visibility == Visibility.Visible, "匹配完成后原行按钮没有显示");
            Require(headPlay.Visibility == Visibility.Visible && playButton.IsEnabled, "匹配完成没有更新原播放按钮");
            vm.Working = true;
            Require(playButton.Visibility == Visibility.Visible && !playButton.IsEnabled, "忙碌时播放按钮消失或仍允许重复操作");
            vm.Working = false;
            vm.AttachPlayback(null, null);
            Require(playButton.Visibility == Visibility.Collapsed && headPlay.Visibility == Visibility.Collapsed
                && vm.PlaybackHint.Contains("Jellyfin", StringComparison.Ordinal) && vm.PlaybackStatus == vm.PlaybackHint
                && !vm.PlayFirstCommand.CanExecute(null), "播放能力撤销后仍保留可播数或操作");
            using (var otherLogin = await CreateFixture().SelectDefaultAsync())
            {
                var forwarded = false;
                vm.AttachPlayback(otherLogin.Session.Capture(), _ => { forwarded = true; return Task.CompletedTask; });
                await vm.PlayFirstCommand.ExecuteAsync(null);
                await vm.Episodes[0].PlayCommand.ExecuteAsync(null);
                Require(!forwarded && !vm.Episodes[0].CanPlay && headPlay.Visibility == Visibility.Collapsed
                    && vm.PlaybackHint.Contains("刷新", StringComparison.Ordinal), "另一登录身份复用了旧账号的目标");
            }
            vm.AttachPlayback(scope, _ => Task.CompletedTask);
            Require(playButton.Visibility == Visibility.Visible && vm.PlaybackHint.Length == 0
                && vm.PlaybackStatus == "本季已入库 1 集，当前账号可播 1 集", "播放能力恢复后入口或状态未恢复");

            foreach (var width in new[] { 600, 760, 600 })
            {
                ResizeProbeClient(width, 1000);
                await UntilAsync(() => Math.Abs(page.ActualWidth - width) < 2);
                seasons.StartBringIntoView();
                await LayoutAsync(page);
                var statistics = Descendants(seasons).OfType<ItemsRepeater>().Single(repeater =>
                    repeater.Name == "EpisodeStatistics" && ReferenceEquals(repeater.ItemsSource, vm.Episodes));
                var episode = (FrameworkElement)statistics.GetOrCreateElement(0);
                var picture = Descendants(episode).OfType<Border>().Single(border => border.Name == "EpisodeArtwork");
                picture.StartBringIntoView();
                await LayoutAsync(page);
                var row = (Grid)picture.Parent;
                var content = (StackPanel)row.Children[1];
                var actions = (StackPanel)row.Children[2];
                await SaveSettledFrameAsync(page, $"mp-subscription-files-recovery-{width}.png");
                Require(content.ActualWidth >= 200,
                    $"集名、日期和状态被固定海报挤窄：page={page.ActualWidth}, row={row.ActualWidth}, content={content.ActualWidth}, picture={picture.ActualWidth}, actions={actions.ActualWidth}, contentRow={Grid.GetRow(content)}");
                // 窄行按行宽三分之一收图（上限 144、保持 16:9），不再要求固定 144；尺寸在下一拍落定。
                try
                {
                    await UntilAsync(() =>
                    {
                        var expected = Math.Min(144, row.ActualWidth / 3);
                        return Grid.GetRow(content) == 0 && picture.Visibility == Visibility.Visible
                            && Math.Abs(picture.ActualWidth - expected) < 1
                            && Math.Abs(picture.ActualHeight - expected * 9 / 16) < 1;
                    });
                }
                catch (TimeoutException error)
                {
                    var expected = Math.Min(144, row.ActualWidth / 3);
                    throw new InvalidOperationException(
                        $"有图行没有保持紧凑的左右布局：row={row.ActualWidth:0.#}，picture={picture.ActualWidth:0.#}×{picture.ActualHeight:0.#}，expected={expected:0.#}", error);
                }
                Require(actions.TransformToVisual(row).TransformPoint(default).X + actions.ActualWidth <= row.ActualWidth + 1, "播放或搜索按钮超出行宽");
            }
            vm.FilterIndex = 1;
            var files = vm.Episodes;
            server.PendingGroup = Pending<HttpResponseMessage>();
            server.PendingGroup.SetResult(Json(new[] { new { season_number = 1, episode_count = 4, name = "另一种分季" } }));
            var ninth = page.MediaViewModel.Groups.Where(group => group.Group.Id == "grp-9").ToArray();
            Require(ninth.Length == 1, $"剧集组 grp-9 有 {ninth.Length} 个（应为 1）");
            await page.MediaViewModel.SelectGroupAsync(ninth[0]);
            var ninthSeasons = page.MediaViewModel.Seasons.ToArray();
            Require(ninthSeasons.Length == 1, $"grp-9 的季有 {ninthSeasons.Length} 行（应为 1）");
            var other = ninthSeasons[0];
            Require(other.Files is null && other.MediaEpisodesVisibility == Visibility.Visible && !seasons.HasSubscriptionFiles,
                "另一剧集组的同号季仍装载原订阅统计");
            Require(!page.BuildMoreMenu().Items.OfType<MenuFlyoutItem>().Any(item => item.Text == "文件统计"), "无统计落点仍显示文件统计菜单");
            other.Expanded = true;
            await UntilAsync(() => other.Episodes.Count > 0);
            var root = page.MediaViewModel.Groups.Where(group => group.Group.Id.Length == 0).ToArray();
            Require(root.Length == 1, $"原组（没有剧集组编号）有 {root.Length} 个（应为 1）");
            await page.MediaViewModel.SelectGroupAsync(root[0]);
            var loaded = page.MediaViewModel.Seasons.Where(row => row.Files is not null).ToArray();
            Require(loaded.Length == 1, $"装着订阅统计的季有 {loaded.Length} 行（应为 1）");
            var restored = loaded[0];
            Require(!restored.Expanded && ReferenceEquals(restored.FilesEpisodes, files) && restored.FilesFilterIndex == 1, "切回原组没有恢复统计及筛选");
            var staleEpisode = vm.Episodes[0];
            server.Items.Remove(subscription.Id);
            await vm.ReloadAsync();
            Require(vm.Episodes.Count == 0 && !staleEpisode.HasPlayableTarget && vm.PlayFirstVisibility == Visibility.Collapsed
                && vm.PlaybackStatus.Length == 0 && vm.LibraryBadge.Length == 0,
                "订阅读取 404 后仍保留旧入库统计或可播放目标");
            Require(server.Writes.Count == 0, "浏览、匹配或切组意外写入订阅");
        }
        finally
        {
            pending.TrySetResult(Json(new { Items = Array.Empty<EmbyItem>() }));
            page.Release(); _root.Children.Remove(page); ResizeInspect(1420, 980);
        }
    }

    private async Task MoviePilotSubscriptionRecreateAsync()
    {
        foreach (var (series, editor) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            using var server = new SubscriptionProbeServer { Poster = await FixtureImageAsync() };
            var (_, service) = SubscriptionService(server);
            var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries == series);
            var page = new MoviePilotSubscriptionPage();
            _root.Children.Add(page);
            page.Attach(new(service, subscription));
            try
            {
                await UntilAsync(() => page.ViewModel.IsReady && page.MediaViewModel.IsReady);
                page.ViewModel.UseConfirm((_, _, _) => Task.FromResult(true));
                if (editor) await RemoveFromDetailEditorAsync(page, server, series);
                else await page.ManageSubscriptionAsync(MoviePilotSubscriptionAction.Delete);
                Require(server.Writes.Count == 1 && !server.Items.ContainsKey(subscription.Id), "取消没有仅提交一次");
                Require(page.ViewModel.Deleted && page.ViewModel.DetailStatus == "已取消订阅" && page.SubscriptionVisibility == Visibility.Collapsed, "取消后仍显示旧订阅状态");
                var subscribe = Get<Button>(page, "ChooseSubscribeSeasons");
                Require(subscribe.IsEnabled && Get<TextBlock>(page, "SubscribeText").Text == "订阅"
                    && AutomationProperties.GetName(subscribe) == "订阅" && !page.MediaViewModel.IsFullySubscribed
                    && page.ViewModel.SubscribedSeasons == 0 && page.MediaViewModel.SubscribeGlyph == "\uEB51",
                    $"{(editor ? "编辑器" : "更多菜单")}取消{subscription.Media.Type}后主操作未同步，仍为「{page.MediaViewModel.SubscribeLabel}」");
                Require(page.ViewModel.DetailSummaryFacts.Any(fact => fact.Label == "入库情况" && fact.Value == (series ? "部分入库" : "已入库")),
                    "取消后资料卡没有保留最后一次入库快照");
                Require(page.ViewModel.Episodes.Count == 0 && page.ViewModel.LibraryBadge.Length == 0
                    && page.ViewModel.DetailMetrics.Count == 0 && page.ViewModel.PlayFirstVisibility == Visibility.Collapsed,
                    "取消后仍展示原订阅的入库统计或播放目标");
                Require(page.MediaViewModel.Seasons.All(row => row.Subscription is null && row.CurrentSubscription is null), "取消后季仍标记为已订阅");
                Require(((MoviePilotSubscriptionRequest)page.NavigationRequest!).Subscription is null, "返回历史仍保存已取消编号");

                var picker = new MoviePilotMediaViewModel();
                try
                {
                    picker.Attach(service, subscription.Media, picker: true);
                    await picker.ReloadAsync();
                    picker.Seasons[0].Selected = true;
                    Require((await picker.SubmitAsync()).Succeeded, "重新订阅未成功：" + picker.NoticeMessage);
                }
                finally { picker.Cancel(); }
                await page.RefreshSubscriptionStateAsync();
                var current = page.ViewModel.Selected!.Subscription;
                Require(current.Id != subscription.Id && page.ViewModel.CanWriteSelected && !page.ViewModel.Deleted, "重新订阅后仍被旧编号或 Deleted 锁住");
                Require(((MoviePilotSubscriptionRequest)page.NavigationRequest!).Subscription?.Id == current.Id, "返回历史没有更新订阅编号");
                await page.ManageSubscriptionAsync(MoviePilotSubscriptionAction.Pause);
                Require(server.Writes.Count == 3 && server.Writes[^1].EndsWith("/status/" + current.Id, StringComparison.Ordinal), "后续操作没有使用新订阅编号");
            }
            finally { RemoveProbePage(page); }
        }
    }

    // 菜单和按钮不返回 ShowAsync。先订阅 Closed，以免把关闭动画中弹层离树当成操作已完成。
    private async Task InspectSubscriptionDialogAsync(ContentDialog dialog, ContentDialogResult expected,
        Func<bool> released, Func<Task> inspect)
    {
        var closed = Pending<ContentDialogResult>();
        dialog.Closed += (_, args) => closed.TrySetResult(args.Result);
        await WithMoviePilotDialogCleanupAsync(async () =>
        {
            await inspect();
            var result = await closed.Task.WaitAsync(MoviePilotDialogTimeout);
            Require(result == expected, $"订阅弹窗关闭结果为 {result}，期望 {expected}");
        }, async () =>
        {
            await CloseMoviePilotDialogAsync(dialog, closed.Task);
            await UntilAsync(released);
        });
    }

    private async Task RemoveFromDetailEditorAsync(MoviePilotSubscriptionPage page, SubscriptionProbeServer server, bool series)
    {
        ContentDialog? OpenEditor() => VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
            .Where(popup => popup.IsOpen && popup.Child is not null).SelectMany(popup => Descendants(popup.Child))
            .OfType<ContentDialog>().SingleOrDefault(dialog => dialog.Content is MoviePilotSubscriptionEditor);
        await LayoutAsync(page);
        InvokeSubscriptionButton(Get<Button>(page, "MoreActions"));
        await UntilAsync(() => DetailMenuItems().Any(item => item.Text == "编辑"));
        new MenuFlyoutItemAutomationPeer(DetailMenuItems().Single(item => item.Text == "编辑")).Invoke();
        await UntilAsync(() => OpenEditor() is not null);
        var dialog = OpenEditor() ?? throw new InvalidOperationException("编辑订阅窗口意外关闭");
        bool Released() => OpenEditor() is null && !page.ViewModel.Working && !page.ViewModel.Busy && !page.MediaViewModel.Busy;
        await InspectSubscriptionDialogAsync(dialog, ContentDialogResult.None, Released, async () =>
        {
            var editor = (MoviePilotSubscriptionEditor)dialog.Content;
            await UntilAsync(() => editor.ViewModel.IsReady);
            await LayoutAsync(editor);
            var remove = FooterButton(dialog, "SecondaryButton");
            var confirmation = Get<Border>(editor, "RemoveConfirmation");
            InvokeSubscriptionButton(remove);
            await UntilAsync(() => confirmation.Visibility == Visibility.Visible);
            await LayoutAsync(dialog);
            var keep = RequireSubscriptionConfirmation(dialog, editor, $"{PanelThemeTag}-subscription-detail-keep");
            await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), keep));
            InvokeSubscriptionButton(keep);
            await UntilAsync(() => confirmation.Visibility == Visibility.Collapsed && ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), remove));
            Require(server.Writes.Count == 0 && !page.ViewModel.Deleted, "编辑器中保留订阅仍执行了删除");
            InvokeSubscriptionButton(remove);
            await UntilAsync(() => confirmation.Visibility == Visibility.Visible);
            InvokeSubscriptionButton(Get<Button>(editor, "ConfirmRemoveSubscription"));
        });
        await LayoutAsync(page);
        await SaveProbeScreenAsync(series ? "mp-editor-removed-series-screen.png" : "mp-editor-removed-movie-screen.png");
    }

    private async Task MoviePilotMovieReviewAsync()
    {
        using var server = new SubscriptionProbeServer();
        await SetSubscriptionArtworkAsync(server);
        var (_, service) = SubscriptionService(server);
        var movie = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => !item.IsSeries);
        var page = new MoviePilotSubscriptionPage();
        using var mount = MountProbePage(page);
        page.Attach(new(service, movie));
        ContentDialog? Review() => VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
            .Where(popup => popup.IsOpen && popup.Child is not null).SelectMany(popup => Descendants(popup.Child))
            .OfType<ContentDialog>().SingleOrDefault(dialog => dialog.Title as string == "核对订阅操作");
        await UntilAsync(() => page.ViewModel.IsReady && page.MediaViewModel.IsReady && page.MediaViewModel.MovieSubscription is not null);
        await LayoutAsync(page);
        server.UncertainNextWrite = true;
        InvokeSubscriptionButton(Get<Button>(page, "ChooseSubscribeSeasons"));
        await UntilAsync(() => page.MovieNeedsReview && page.ViewModel.Deleted && page.MediaViewModel.CanInteract
            && !Get<bool>(page, "_choosingSeasons"));
        Require(server.Writes.Count == 1 && !server.Items.ContainsKey(movie.Id), "匿名电影取消没有恰好发送一次");
        foreach (var confirm in new[] { false, true })
        {
            InvokeSubscriptionButton(Get<Button>(page, "MoreActions"));
            await UntilAsync(() => DetailMenuItems().Any(item => item.Text == "核对后继续"));
            new MenuFlyoutItemAutomationPeer(DetailMenuItems().Single(item => item.Text == "核对后继续")).Invoke();
            await UntilAsync(() => Review() is not null);
            var dialog = Review() ?? throw new InvalidOperationException("电影核对弹窗意外关闭");
            var expected = confirm ? ContentDialogResult.Primary : ContentDialogResult.None;
            bool Released() => !Get<bool>(page, "_choosingSeasons") && Review() is null;
            await InspectSubscriptionDialogAsync(dialog, expected, Released, async () =>
            {
                await UntilAsync(() => DetailMenuItems().Length == 0);
                await LayoutAsync(dialog);
                Require(dialog.DefaultButton == ContentDialogButton.Close, "核对不应默认确认");
                RequirePosterControls(dialog, $"{PanelThemeTag}-subscription-movie-review");
                if (!confirm) await SaveProbeScreenAsync("mp-movie-review-screen.png", PopupContaining(dialog));
                InvokeSubscriptionButton(FooterButton(dialog, confirm ? "PrimaryButton" : "CloseButton"));
            });
            await UntilAsync(() => page.MovieNeedsReview != confirm && page.MediaViewModel.CanInteract);
            Require(server.Writes.Count == 1 && !server.Items.ContainsKey(movie.Id), "电影核对重放了订阅请求");
        }
        Require(page.BuildMoreMenu().Items.OfType<MenuFlyoutItem>().All(item => item.Text != "核对后继续")
            && page.MediaViewModel.SubscribeLabel == "订阅", "电影核对完毕未恢复新增入口");
    }

    private async Task MoviePilotSubscriptionReviewAsync()
    {
        using var server = new SubscriptionProbeServer { Poster = await FixtureImageAsync() };
        var (_, service) = SubscriptionService(server);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First();
        var page = new MoviePilotSubscriptionPage();
        _root.Children.Add(page);
        page.Attach(new(service, subscription));
        try
        {
            var vm = page.ViewModel;
            await UntilAsync(() => vm.IsReady && page.MediaViewModel.IsReady);
            vm.UseConfirm((_, _, _) => Task.FromResult(true));
            server.UncertainNextWrite = true;
            await page.ManageSubscriptionAsync(MoviePilotSubscriptionAction.Pause);
            Require(vm.NeedsReview(vm.Selected!) && !vm.CanWriteSelected, "不明回执没有锁定写操作");
            Require(vm.NoticeActionVisibility == Visibility.Collapsed
                && Get<Button>(page, "RetrySubscriptionFiles").Visibility == Visibility.Collapsed, "结果不明的写操作误给了重试入口");
            await page.RefreshSubscriptionStateAsync();
            var menu = page.BuildMoreMenu().Items.OfType<MenuFlyoutItem>().ToArray();
            Require(menu.Single(item => item.Text == "核对后继续").IsEnabled, "详情菜单缺少可用的核对入口");
            Require(menu.Where(item => item.Text is "恢复订阅" or "重置订阅" or "编辑" or "搜索" or "取消订阅").All(item => !item.IsEnabled), "待核对状态仍开放写操作");
            Require(!menu.Single(item => item.Text == "编辑").IsEnabled, "待核对状态下仍可从更多菜单编辑订阅");
            await page.ManageSubscriptionAsync(MoviePilotSubscriptionAction.Reset);
            Require(server.Writes.Count == 1, "结果不明后再次发出了写请求");
            vm.UseConfirm((_, _, _) => Task.FromResult(false));
            await vm.ReviewAsync(vm.Selected!);
            Require(vm.NeedsReview(vm.Selected!), "取消核对却解除了限制");
            vm.UseConfirm((_, _, _) => Task.FromResult(true));
            await vm.ReviewAsync(vm.Selected!);
            Require(vm.CanWriteSelected && server.Writes.Count == 1, "核对没有恢复编辑或擅自重放了操作");
            Require(page.BuildMoreMenu().Items.OfType<MenuFlyoutItem>().Single(item => item.Text == "编辑").IsEnabled,
                "核对后更多菜单没有恢复编辑入口");
            await page.ManageSubscriptionAsync(MoviePilotSubscriptionAction.Resume);
            Require(server.Writes.Count == 2 && vm.DetailStatus == "订阅中", "核对后的操作未恢复");

            var oldItems = server.Items.Values.Select(item => item.DeepClone()).ToArray();
            var lateList = Pending<HttpResponseMessage>();
            server.PendingList = lateList;
            var oldRefresh = vm.RefreshAfterMediaChangesAsync();
            Require(vm.Busy && !vm.CanWriteSelected, "重定位读取期间仍可写订阅");
            server.PendingList = null;
            server.Items.Remove(subscription.Id);
            await vm.RefreshAfterMediaChangesAsync();
            Require(vm.Deleted, "最新列表未呈现订阅已移除");
            lateList.SetResult(Json(new { success = true, data = oldItems }));
            await oldRefresh;
            Require(vm.Deleted && !vm.CanWriteSelected && server.Writes.Count == 2, "迟到列表恢复了旧订阅或补发操作");
        }
        finally { RemoveProbePage(page); }
    }
}
