using System.Net;
using System.Text.Json.Nodes;
using Microsoft.UI.Composition;
using Momoka.AniBt;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 与首页一样，两排由同一份订阅读取驱动。检查台可直接挂载这两排，无需创建完整首页。
    private sealed class SubscriptionRows : UserControl
    {
        private readonly MoviePilotHomeSubscriptions _owner = new();
        internal MoviePilotSubscriptionsViewModel ViewModel => _owner.ViewModel;

        internal SubscriptionRows()
        {
            Content = new StackPanel
            {
                Spacing = PanelToken<double>("EgSpaceM"),
                Children =
                {
                    new MoviePilotSubscriptionsView { Row = _owner.Movies },
                    new MoviePilotSubscriptionsView { Row = _owner.Series }
                }
            };
        }

        internal void Attach(MoviePilotService service, Action<MoviePilotSubscription>? open)
        {
            _owner.Attach(service, open);
            ViewModel.UseConfirm(ConfirmDialog.ForLibrary(this, dialog => MoviePilotDialog.ShowAsync(dialog, service)));
        }

        internal void Release() => _owner.Release();
    }

    private async Task MoviePilotSubscriptionsAsync()
    {
        using var server = new SubscriptionProbeServer();
        server.Poster = await FixtureImageAsync();
        server.SubscriberAvatars = true;
        server.Items[4]["username"] = "second-user";
        server.Items[4]["last_update"] = DateTimeOffset.Now.AddDays(-4).ToString("O");
        server.Items[1]["name"] = "这是一个需要超过两行才能完整显示的电影订阅长标题，保留年份也不应该被遮挡";
        var (settings, service) = SubscriptionService(server);
        var view = new SubscriptionRows();
        var scroll = new ScrollViewer { Content = view, Padding = new Thickness(28) };
        var host = new Page { Content = scroll, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window)) };
        _root.Children.Add(host);
        MoviePilotSubscription? opened = null;

        // 「开应用／返回主页闪一下空板块」那一条（2026-10-08）：整块板块只在真有订阅时才立着 ——
        // 从前它认的是「MoviePilot 开着」，Attach 和 ReloadAsync 都在数据到达之前就把它摆上屏，屏上先出两块
        // 「暂无…」的空牌子、等异步请求回来才填卡片。
        //
        // 这一条用一块单独的视图模型量，而且**把那一趟列表请求扣在手里**（PendingList）：响应没放行之前，屏上
        // 该是什么、放开之后又该是什么，两头都读得到，不靠「哪一拍先跑」的运气。控件的 x:Bind 要等上场才求值，
        // 所以这里量的是 Visible 本身（绑定源），控件外那层 StackPanel 只是它的落点。
        await SubscriptionSectionVisibilityAsync(server);

        view.Attach(service, subscription => opened = subscription);
        try
        {
            var vm = view.ViewModel;
            await UntilAsync(() => vm.IsReady);
            Require(vm.Movies.Count == 3 && vm.Series.Count == 2, "订阅没有分成电影和电视剧：" + vm.NoticeMessage);
            await LayoutAsync(scroll);
            var rows = Descendants(view).OfType<MoviePilotSubscriptionsView>().ToArray();
            Require(rows.Length == 2 && rows.All(row => row.IsLoaded && row.ActualHeight > 0
                && row.Content is StackPanel { Visibility: Visibility.Visible } && ReferenceEquals(row.ViewModel, vm)),
                "订阅读回来了，两排没有同时出现或没有共用一份数据");
            Require(!Descendants(view).OfType<Button>().Any(button => button.Visibility == Visibility.Visible
                && (ReferenceEquals(button.Command, vm.RefreshCommand) || button.Content as string == "刷新订阅")),
                "主页订阅标题旁仍然露出「刷新订阅」");
            var reads = server.SubscriptionReads;
            foreach (var enabled in new[] { true, false })
            {
                rows[0].Row!.Owner.ApplyDragPaging(enabled);
                await LayoutAsync(scroll);
                foreach (var row in rows)
                {
                    var head = Descendants(row).OfType<ShelfHead>().Single();
                    var strip = Descendants(row).OfType<ShelfStrip>().Single();
                    var movies = row.Row!.Key == HomeLayout.MoviePilotMovies;
                    Require(head.Title == HomeLayout.FixedTitle(row.Row.Key) && head.Note == (movies ? vm.MoviesNote : vm.SeriesNote)
                        && strip.DragPaging == enabled && strip.Visibility == Visibility.Visible && strip.ActualHeight > 0
                        && ReferenceEquals(strip.ItemsSource, movies ? vm.Movies : vm.Series)
                        && !ReferenceEquals(strip.ItemsSource, movies ? vm.Series : vm.Movies),
                        "电影与电视剧标题、读数、拖动开关或封面来源串排");
                }
            }
            Require(rows.Select(row => row.Row!.Key).ToHashSet().SetEquals([HomeLayout.MoviePilotMovies, HomeLayout.MoviePilotSeries]),
                "缺少电影或电视剧订阅排");
            var notices = rows.Select(row => Descendants(row).OfType<InfoBar>().Single()).ToArray();
            vm.NoticeOpen = true;
            await UntilAsync(() => notices.All(bar => bar.IsOpen && bar.Visibility == Visibility.Visible));
            notices[1].IsOpen = false;
            await UntilAsync(() => !vm.NoticeOpen && notices.All(bar => !bar.IsOpen && bar.Visibility == Visibility.Collapsed));
            Require(server.SubscriptionReads == reads && server.Writes.Count == 0, "开关拖动或关闭提示重复读写订阅");
            foreach (var width in new[] { 1240, 760 })
            {
                ResizeInspect(width, 1000); await LayoutAsync(scroll);
                var covers = Descendants(view).OfType<Button>().Where(button => button.Name == "SubscriptionCover").ToArray();
                Require(covers.Length >= 2 && covers.All(button => button.Tag is MoviePilotSubscriptionCard), "模板封面没有绑定真实订阅或句柄");
                Require(Math.Abs(covers[0].ActualWidth - vm.Movies[0].CardWidth) < 1, "封面按钮未占满卡片宽度");
                var titles = Descendants(view).OfType<TextBlock>().Where(text => text.Name == "SubscriptionTitle").ToArray();
                Require(titles.Length >= 2 && titles.All(text => text.TextWrapping == TextWrapping.Wrap
                    && text.TextTrimming == TextTrimming.None && text.MaxLines == 0), "订阅片名仍截成两行或单行省略");
                var longTitle = titles.Single(text => text.Text.StartsWith("这是一个需要超过两行", StringComparison.Ordinal));
                Require(longTitle.ActualHeight > longTitle.FontSize * 3, "订阅长片名夹具没有实际展开到三行以上");
                foreach (var title in titles)
                {
                    DependencyObject? shelf = title;
                    while (shelf is not null && shelf is not ShelfStrip) shelf = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(shelf);
                    Require(shelf is ShelfStrip band && title.TransformToVisual(band).TransformPoint(new Windows.Foundation.Point(0, title.ActualHeight)).Y <= band.ActualHeight + 1,
                        "订阅封面下方片名超出货架底边");
                }
                await UntilAsync(() => vm.Movies[0].Poster is not null);
                // 2026-11-29 用户令：封面改成进订阅详情页，编辑只留在悬停预览的「编辑订阅」与「更多」菜单。
                InvokeSubscriptionButton(covers[0]);
                await UntilAsync(() => opened is not null);
                Require(opened is not null && server.Writes.Count == 0,
                    "封面没有导航到订阅详情页，或尚未保存已发生写入");
                Require(!Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(view.XamlRoot)
                    .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>().Any(),
                    "封面点击仍弹出编辑框");
                await SaveProbeScreenAsync($"mp-home-detail-{width}.png");
                await SaveSettledFrameAsync(host, $"mp-subscriptions-home-{width}.png");
                await SaveProbeScreenAsync($"mp-subscription-badges-{width}-screen.png");
            }
            var card = vm.Series[0];
            var menu = MoviePilotSubscriptionMenu.Create(view, vm, card, () => opened = card.Subscription, service);
            Require(menu.Items.OfType<MenuFlyoutItem>().Select(item => item.Text).SequenceEqual(
                new[] { "编辑", "搜索", "暂停", "重置", "分享", "订阅活动", "媒体详情", "文件统计", "执行日志", "取消订阅" }), "主页订阅菜单未对齐网页顺序");
            foreach (var action in new[] { "分享订阅", "订阅活动", "文件统计" })
            {
                ContentDialog? FindAction() => DialogsFor(view.XamlRoot).SingleOrDefault(item =>
                    AutomationProperties.GetAutomationId(item) == "SubscriptionActionDialog");
                Require(FindAction() is null, action + " 打开前仍有上一张订阅弹窗");
                var show = action switch
                {
                    "分享订阅" => MoviePilotSubscriptionActions.ShareAsync(view, vm, card, service),
                    "订阅活动" => MoviePilotSubscriptionActions.ActivityAsync(view, vm, card, service),
                    _ => MoviePilotSubscriptionActions.FilesAsync(view, vm, card, service)
                };
                // 分享实拍后模拟检查中断。show 返回才表示生产入口已释放 OpenRoots，下一轮在同一窗口打开活动。
                var interrupted = action == "分享订阅" ? new InvalidOperationException("匿名订阅分享检查中断") : null;
                ContentDialog? active = null;
                try
                {
                    await WithMoviePilotDialogCleanupAsync(InspectActionAsync, () => CloseMoviePilotDialogAsync(active ?? FindAction(), show));
                    Require(interrupted is null, "订阅分享检查中断被错误地当成成功");
                }
                catch (InvalidOperationException error) when (ReferenceEquals(error, interrupted))
                {
                    Require(show.IsCompletedSuccessfully && DialogsFor(view.XamlRoot).Length == 0, "分享检查中断后订阅弹窗仍被占用");
                }
                Require(server.Writes.Count == 0, "取消或只读弹窗触发服务器写入");

                async Task InspectActionAsync()
                {
                    await UntilAsync(() => show.IsCompleted || (active = FindAction()) is not null);
                    if (show.IsCompleted || active is not { } dialog)
                    {
                        await show.WaitAsync(MoviePilotDialogTimeout);
                        throw new InvalidOperationException(action + " 未打开或已提前关闭");
                    }
                    Require(Equals(dialog.Title, action), action + " 弹窗标题不符");
                    await UntilAsync(() => !Descendants(dialog).OfType<ProgressBar>().Any(bar => bar.Visibility == Visibility.Visible));
                    if (action is "订阅活动" or "文件统计")
                        await UntilAsync(() => Descendants(dialog).OfType<Expander>().Any());
                    var openBars = Descendants(dialog).OfType<InfoBar>().Where(bar => bar.IsOpen).ToArray();
                    Require(openBars.Length == 0,
                        action + "匿名数据读取失败：" + string.Join(" | ", openBars.Select(bar => bar.Message)));
                    if (action == "分享订阅") Require(!dialog.IsPrimaryButtonEnabled, "空分享表单仍可提交");
                    if (action == "订阅活动")
                    {
                        await UntilAsync(() => Descendants(dialog).OfType<Expander>().Any(item =>
                            AutomationProperties.GetAutomationId(item) == "SubscriptionActivityRow"));
                        Descendants(dialog).OfType<Expander>().Single(item =>
                            AutomationProperties.GetAutomationId(item) == "SubscriptionActivityRow").IsExpanded = true;
                        await LayoutAsync(dialog);
                        var details = Descendants(dialog).OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == "SubscriptionActivityDetails");
                        InvokeSubscriptionButton(details);
                        await UntilAsync(() => details.Visibility == Visibility.Collapsed);
                        Require(Descendants(dialog).OfType<TextBlock>().Any(text => text.Text.Contains("搜索完成", StringComparison.Ordinal)), "活动详情没有读取并显示");
                    }
                    await SaveProbeScreenAsync("mp-home-" + action + ".png", PopupContaining(dialog));
                    if (interrupted is not null) throw interrupted;
                }
            }
            var poster = Descendants(view).OfType<MoviePilotSubscriptionPoster>().First();
            var more = Get<Button>(poster, "SubscriptionMore");
            var shade = Get<Border>(poster, "HoverShade");
            poster.SetHovered(false);
            Require(more.Visibility == Visibility.Collapsed, "未悬停封面时订阅管理按钮仍然显示");
            poster.SetHovered(true); await LayoutAsync(poster);
            await UntilAsync(() => Math.Abs(shade.Opacity - 0.78) < 0.001);
            Require(!shade.IsHitTestVisible, "悬停遮罩拦截了封面操作");
            var avatar = Get<PersonPicture>(poster, "SubscriptionSubscriber");
            await UntilAsync(() => avatar.ProfilePicture is not null);
            Require(avatar.Visibility == Visibility.Visible && Equals(ToolTipService.GetToolTip(avatar), "订阅人：fixture"),
                "多用户头像或用户名提示缺失");
            var subscriptionArt = Get<Border>(poster, "Art");
            Require(subscriptionArt.BorderThickness == new Thickness(0), "主页订阅海报悬停仍有主题色外圈");
            var subscriptionCover = Get<Button>(poster, "SubscriptionCover");
            Require(subscriptionCover.Focus(FocusState.Keyboard), "主页订阅海报无法接受键盘焦点");
            await LayoutAsync(poster);
            Require(subscriptionArt.BorderThickness == new Thickness(0), "主页订阅海报聚焦仍有主题色外圈");
            var morePosition = more.TransformToVisual(poster).TransformPoint(default);
            Require(more.Visibility == Visibility.Visible && more.ActualWidth == 32 && more.ActualHeight == 32
                && Math.Abs(poster.ActualWidth - morePosition.X - more.ActualWidth - 7) < 1
                && Math.Abs(poster.ActualHeight - morePosition.Y - more.ActualHeight - 5) < 1, "更多按钮没有与媒体库封面右下角对齐");
            var seriesPoster = Descendants(view).OfType<MoviePilotSubscriptionPoster>().First(item => item.Card?.Subscription.IsSeries == true);
            seriesPoster.SetHovered(true); await LayoutAsync(seriesPoster);
            var progress = Get<Border>(seriesPoster, "SubscriptionProgress");
            var progressPosition = progress.TransformToVisual(seriesPoster).TransformPoint(default);
            var updated = Get<Grid>(seriesPoster, "SubscriptionUpdated");
            var updatedText = Get<TextBlock>(seriesPoster, "SubscriptionUpdatedText");
            Require(updated.Visibility == Visibility.Visible && updatedText.Text == "4天前"
                && updated.TransformToVisual(seriesPoster).TransformPoint(default).X >= progressPosition.X + progress.ActualWidth,
                "下载更新时间缺失或没有排在集数右侧");
            var seriesMore = Get<Button>(seriesPoster, "SubscriptionMore");
            Require(progress.Visibility == Visibility.Visible && progressPosition.X >= 0
                && progressPosition.Y >= seriesPoster.ActualHeight - progress.ActualHeight - 13
                && progressPosition.X + progress.ActualWidth < seriesMore.TransformToVisual(seriesPoster).TransformPoint(default).X,
                "订阅进度没有放在封面内部左下角，或与更多按钮重叠");
            Require(Descendants(progress).OfType<TextBlock>().Single().Text == seriesPoster.Card!.ProgressCount,
                "封面集数丢失或仍带有订阅进度标签");
            Require(!Descendants(view).OfType<TextBlock>().Any(text => text.Text is "订阅中" or "入库情况见文件统计" or "订阅进度"), "旧状态标签或说明仍然显示");
            // 焦点停在订阅区外面的滚动器上：刷新按钮已经按主页要求收起，不能再拿它当焦点目标；
            // 同时避免外部焦点残留干扰下面的合成悬停状态。
            scroll.IsTabStop = true;
            Require(scroll.Focus(FocusState.Programmatic), "订阅区外的焦点目标未取得焦点");
            await UntilAsync(() => ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(scroll.XamlRoot), scroll));
            // 这是由 SetHovered 驱动的状态探针，不要求用户停住鼠标。先结束上一步真实指针的watch，
            // 避免100ms定时退出覆盖本次合成状态，再等Storyboard实际落定而非假定固定毫秒已经提交一帧。
            Call(poster, "ResetMotion");
            poster.SetHovered(false);
            await UntilAsync(() => Math.Abs(poster.Zoom - 1) < 0.001 && more.Visibility == Visibility.Collapsed);
            var picture = Get<Border>(poster, "Picture");
            var stillBounds = Bounds(picture, poster);
            poster.SetHovered(true);
            if (HomeMotion.AnimationsEnabled)
            {
                using var saved = new ProbeMotionScope();
                var feedback = Get<FeedbackMotion>(poster, "_motion");
                var opening = feedback.Current ?? throw new InvalidOperationException("订阅遮罩未启动");
                opening.Pause();
                opening.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(60));
                await UntilAsync(() => shade.Opacity is > 0 and < 0.78);
                poster.SetHovered(true);
                Require(ReferenceEquals(opening, feedback.Current) && Bounds(picture, poster) == stillBounds,
                    "订阅封面重复进入重启了遮罩或改变尺寸");
                await SaveProbeScreenAsync("mp-subscription-hover-middle-screen.png");
                try
                {
                    HomeMotion.ApplyPreference(false);
                    Require(feedback.Current is null && Math.Abs(shade.Opacity - .78) < .001 && poster.Zoom == 1,
                        "订阅遮罩关动画后仍在变化");
                    poster.SetHovered(false);
                    Require(shade.Opacity == 0 && more.Visibility == Visibility.Collapsed, "无动画模式没有撤销遮罩");
                }
                finally { saved.Restore(); }
                poster.SetHovered(true);
            }
            // 另等正常悬停完成再量一次，不能只看刚开始时的封面尺寸。
            await UntilAsync(() => Math.Abs(shade.Opacity - 0.78) < 0.001 && more.Visibility == Visibility.Visible);
            var hoverBounds = Bounds(picture, poster);
            Require(Math.Abs(poster.Zoom - 1) < 0.001, "悬停仍放大了订阅封面");
            Require(Math.Abs(stillBounds.X - hoverBounds.X) < 0.01 && Math.Abs(stillBounds.Y - hoverBounds.Y) < 0.01
                && Math.Abs(stillBounds.Width - hoverBounds.Width) < 0.01 && Math.Abs(stillBounds.Height - hoverBounds.Height) < 0.01,
                "悬停改变了订阅封面画面尺寸或位置");
            await SaveSettledFrameAsync(host, "mp-subscription-hover.png");
            await SaveProbeScreenAsync("mp-subscription-hover-screen.png");
            poster.SetHovered(false);
            await UntilAsync(() => Math.Abs(poster.Zoom - 1) < 0.001 && more.Visibility == Visibility.Collapsed);
            Require(Math.Abs(poster.Zoom - 1) < 0.001 && more.Visibility == Visibility.Collapsed, "鼠标离开后封面缩放异常或管理按钮没有隐藏");
            await UntilAsync(() => shade.Opacity < 0.001);
            seriesPoster.SetHovered(false);
            var first = vm.Movies[0];
            await vm.ReloadAsync();
            Require(ReferenceEquals(first, vm.Movies[0]), "刷新重建卡片而丢失行状态");
            server.Items[4]["username"] = "fixture";
            await vm.ReloadAsync();
            Require(avatar.Visibility == Visibility.Collapsed && first.SubscriberAvatar is null,
                "恢复单用户后头像没有立即隐藏并清理");
            server.Items[4]["username"] = "second-user";
            await vm.ReloadAsync();
            await UntilAsync(() => avatar.Visibility == Visibility.Visible && avatar.ProfilePicture is not null);
            server.Items[4]["total_episode"] = 1000;
            server.Items[4]["lack_episode"] = 1;
            await vm.ReloadAsync();
            await LayoutAsync(seriesPoster);
            var metadata = Get<Border>(seriesPoster, "SubscriptionMetadata");
            var timeRight = updatedText.TransformToVisual(metadata).TransformPoint(new Windows.Foundation.Point(updatedText.ActualWidth, 0)).X;
            Require(updatedText.Text == "4天前" && timeRight <= metadata.ActualWidth + 1,
                "长集数挤掉了下载时间或越过底部标记");
            await SaveProbeScreenAsync("mp-subscription-long-progress-screen.png");
            server.Items[4]["total_episode"] = 4;
            server.Items[4]["lack_episode"] = 2;
            await vm.ReloadAsync();
            vm.UseConfirm((_, _, _) => Task.FromResult(false));
            await vm.ManageAsync(first, MoviePilotSubscriptionAction.Delete);
            Require(server.Writes.Count == 0 && vm.Movies.Count == 3, "取消确认仍然取消订阅");
            vm.UseConfirm((_, _, _) => Task.FromResult(true));
            await vm.ManageAsync(first, MoviePilotSubscriptionAction.Pause);
            Require(first.Subscription.Paused, "暂停后状态没有刷新");
            await vm.ManageAsync(first, MoviePilotSubscriptionAction.Resume);
            Require(!first.Subscription.Paused, "暂停后不能恢复");
            await vm.ManageAsync(first, MoviePilotSubscriptionAction.Search);
            await vm.ManageAsync(first, MoviePilotSubscriptionAction.Reset);
            Require(server.Writes.Count == 4 && server.Writes.Any(write => write == "POST /api/v1/subscribe/search/1"), "菜单动作没有对应实际请求");
            await vm.ManageAsync(first, MoviePilotSubscriptionAction.Delete);
            Require(vm.Movies.Count == 2 && !vm.Owns(first), "取消订阅后旧卡片仍可操作");
            settings.MoviePilot.Enabled = false;
            await vm.ReloadAsync();
            Require(vm.Visible == Visibility.Collapsed && vm.Movies.Count == 0, "关闭集成后仍显示旧订阅");
        }
        finally { view.Release(); _root.Children.Remove(host); ResizeInspect(1420, 980); }
    }

    private async Task CheckSeasonPickerDismissalAsync(MoviePilotSubscriptionPage page, SubscriptionProbeServer server)
    {
        var media = page.MediaViewModel;
        var vm = page.ViewModel;
        var detail = media.Detail;
        var first = vm.Episodes.FirstOrDefault();
        var subscribe = Get<Button>(page, "ChooseSubscribeSeasons");
        var search = Get<Button>(page, "SearchSubscription");
        var play = Get<Button>(page, "PlayMediaLibraryItem");
        static bool Available(Button button) => button is { Visibility: Visibility.Visible, IsEnabled: true, IsHitTestVisible: true };
        bool ActionsReady() => Available(subscribe) && Available(search) && Available(play) && vm.PlayFirstCommand.CanExecute(null);
        Require(first is { CanPlay: true } && media.CanInteract && ActionsReady(), "打开选季前，订阅、搜索或已入库播放入口不可用");

        // 匿名请求可能在同一帧返回。监听整个过程，避免只在关窗后看到已经恢复的按钮。
        var interrupted = false;
        void Observe(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(vm.Busy) or nameof(media.CanInteract) or nameof(vm.PlayFirstVisibility))
                interrupted |= media.Busy || vm.Busy || !media.CanInteract || vm.PlayFirstVisibility != Visibility.Visible;
        }
        MoviePilotSeasonPicker? OpenPicker() => VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
            .Where(popup => popup.Child is not null).SelectMany(popup => Descendants(popup.Child))
            .OfType<MoviePilotSeasonPicker>().SingleOrDefault();

        media.PropertyChanged += Observe;
        vm.PropertyChanged += Observe;
        try
        {
            foreach (var closeName in new[] { "DismissSeasonPicker", "CloseButton" })
            {
                InvokeSubscriptionButton(subscribe);
                await UntilAsync(() => OpenPicker() is not null);
                var dialog = OpenPicker() ?? throw new InvalidOperationException("选季窗口意外关闭");
                bool Released() => OpenPicker() is null && dialog.ViewModel.Detail is null && !Get<bool>(page, "_choosingSeasons");
                var reads = 0;
                await InspectSubscriptionDialogAsync(dialog, ContentDialogResult.None, Released, async () =>
                {
                    await UntilAsync(() => dialog.ViewModel.IsReady);
                    await LayoutAsync(dialog);
                    Require(dialog.ViewModel.Seasons.Any(row => row.Season.Number == 1 && row.Selected && row.CurrentSubscription is not null),
                        "重新打开选季时，第一季没有保留已订阅状态");
                    var nextSeason = dialog.ViewModel.Seasons.Single(row => row.Season.Number == 2);
                    Require(!nextSeason.Selected, "上一次已取消的选季草稿泄漏到新窗口");
                    if (closeName == "DismissSeasonPicker")
                    {
                        var toggle = Descendants(dialog).OfType<ToggleSwitch>().Single(control =>
                            control.Name == "SelectSubscribeSeason" && !control.IsOn && control.IsEnabled);
                        ((IToggleProvider)new ToggleSwitchAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
                        await UntilAsync(() => nextSeason.Selected);
                        await SaveProbeScreenAsync("mp-subscription-picker-open-screen.png", PopupContaining(dialog));
                    }
                    reads = server.SubscriptionReads;
                    InvokeSubscriptionButton(closeName == "CloseButton" ? FooterButton(dialog, closeName) : Get<Button>(dialog, closeName));
                });
                Require(!interrupted && ActionsReady() && ReferenceEquals(media.Detail, detail) && ReferenceEquals(vm.Episodes.FirstOrDefault(), first),
                    $"通过 {closeName} 关闭选季后，详情重载或订阅、搜索、播放入口短暂失效");
                Require(server.Writes.Count == 0 && server.SubscriptionReads == reads, $"通过 {closeName} 关闭选季触发写入或额外订阅回读");
            }
            await SaveProbeScreenAsync("mp-subscription-picker-closed-screen.png");
        }
        finally
        {
            media.PropertyChanged -= Observe;
            vm.PropertyChanged -= Observe;
        }
    }

    private async Task SubscriptionProgressToggleAsync()
    {
        var progress = new ProgressBar { Style = PanelToken<Style>("EgActivityBarStyle"), IsIndeterminate = true };
        using var saved = new ProbeMotionScope();
        _root.Children.Add(progress);
        try
        {
            await LayoutAsync(progress);
            var original = progress.Template;
            var still = ProgressMotion.GetStillTemplate(progress);
            Require(HomeMotion.AnimationsEnabled && original is not null && still is not null && !ReferenceEquals(original, still),
                "同帧切换前订阅等待条未启用原生动画，或缺少静态模板");
            // 两次通知可能落在同一帧。单独验证原生控件，避免流光、封面和详情请求影响结果。
            HomeMotion.ApplyPreference(false);
            Require(ReferenceEquals(progress.Template, original) && ProgressBarMatches(progress, true),
                "关闭动画未安装静态等待标记或改变了原生模板");
            saved.Restore();
            await LayoutAsync(progress);
            Require(progress.IsIndeterminate && ReferenceEquals(original, progress.Template) && ProgressBarMatches(progress, false),
                "快速切换动画后订阅等待条未恢复原动画与原生模板");
            RequireNativeProgressBar(progress, "subscription-toggle", waiting: true);
        }
        finally { _root.Children.Remove(progress); }
    }

    private async Task MoviePilotSubscriptionDetailAsync()
    {
        using var server = new SubscriptionProbeServer();
        server.Items[4]["description"] = "";
        server.SeriesCompanies = ["InternationalAnimationProductionAndDistributionCompanyInternationalAnimationProductionAndDistributionCompany", "长名称动画制作发行有限公司"];
        var shortOverview = server.SeriesOverview;
        server.SeriesOverview = ResponsiveOverview + ResponsiveOverview;
        server.PersonImagePath = "/person-initial-" + Guid.NewGuid().ToString("N") + "-";
        server.Poster = await FixtureImageAsync();
        // 下方三段（演职员／相关推荐／相似作品）这一轮换了版式，夹具给它们内容 —— 默认那三条 tmdb 接口回的是
        // 空数组，三段都收着，屏上什么都量不到。
        server.Related = true;
        var (searchSettings, service) = SubscriptionService(server);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
        using var fixture = await CreateFixture().SelectDefaultAsync();
        fixture.Transport.Reply = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.Contains("/Episodes", StringComparison.Ordinal)
            ? Json(new { Items = new[] { new EmbyItem { Id = "play-1", Type = EmbyItemType.Episode, ParentIndexNumber = 1, IndexNumber = 1, SeriesId = "linked-show", Path = "/library/01.mkv" } } })
            : Json(new { Items = new[] { new EmbyItem { Id = "linked-show", Type = EmbyItemType.Series, ProviderIds = new() { ["Tmdb"] = "4" } } } }));
        var played = new List<MoviePilotPlaybackTarget>();
        var searched = new List<string>();
        // 下方三段的读数（板底、带高、内层滚动面）—— 断言只说出「不对」，这几行说出屏上到底是什么。
        var relatedReadings = new List<string>();
        // 扣住首次详情：顶部进度与封面局部流光应在，真实头部仍可见且布局不被遮住。
        var detailGate = Pending<bool>();
        server.DetailGate = detailGate;
        var page = new MoviePilotSubscriptionPage();
        ResizeInspect(1240, 1000);
        _root.Children.Add(page);
        page.Attach(new(service, subscription, fixture.Session.Capture(),
            target => { played.Add(target); return Task.CompletedTask; }, keyword => searched.Add(keyword),
            Settings: fixture.SettingsService));
        try
        {
            var vm = page.ViewModel;
            await UntilAsync(() => page.MediaViewModel.InitialLoading);
            await LayoutAsync(page);
            var loadingPanel = Get<StackPanel>(page, "DetailLoadingStatus");
            var loadingProgress = Get<ProgressBar>(page, "DetailLoadingProgress");
            var loadingShimmer = Get<Shimmer>(page, "DetailPosterShimmer");
            var overviewPanel = Get<StackPanel>(page, "HeroOverview");
            var actions = Get<WrapRow>(page, "DetailActions");
            var emptyGap = Bounds(actions, page).Top - Bounds(Get<Grid>(page, "HeroGrid"), page).Bottom;
            Require(overviewPanel.Visibility == Visibility.Collapsed && Math.Abs(emptyGap - Get<StackPanel>(page, "BodyPrimary").Spacing) < 1,
                $"订阅快照没有剧情时仍占位，封面区与操作排间距 {emptyGap:0.#} DIP");
            Require(loadingProgress.Visibility == Visibility.Visible && loadingProgress.IsIndeterminate && loadingShimmer.IsActive
                && ElementCompositionPreview.GetElementChildVisual(loadingShimmer) is SpriteVisual,
                "首次读取媒体详情时顶部进度或封面局部流光没有启动");
            Require(Get<Grid>(page, "DetailContent").Visibility == Visibility.Visible && !loadingPanel.IsHitTestVisible,
                "加载时正文被隐藏，或顶部状态层拦截输入");
            using var motion = new ProbeMotionScope();
            var originalTemplate = loadingProgress.Template;
            var stillTemplate = ProgressMotion.GetStillTemplate(loadingProgress);
            var originalValue = loadingProgress.Value;
            Require(stillTemplate is not null && originalTemplate is not null && !ReferenceEquals(originalTemplate, stillTemplate),
                "订阅加载进度条缺少原生或静态模板");
            // 两次偏好切换之间不得等待布局。进度条若未及时生成静态内容，恢复后的首轮布局会失败。
            HomeMotion.ApplyPreference(false);
            try
            {
                Require(loadingShimmer.IsActive && ElementCompositionPreview.GetElementChildVisual(loadingShimmer) is null,
                    "关闭动画后封面流光仍在运行，或丢失加载状态");
                Require(ReferenceEquals(loadingProgress.Template, originalTemplate) && ProgressBarMatches(loadingProgress, true)
                    && loadingProgress.IsIndeterminate
                    && loadingProgress.Value == originalValue && VisualTreeHelper.GetChildrenCount(loadingProgress) > 0,
                    "关动画时进度条没有立即生成静态内容，或改变了等待语义");
            }
            finally { motion.Restore(); }
            await LayoutAsync(page);
            Require(ReferenceEquals(loadingProgress.Template, originalTemplate) && ProgressBarMatches(loadingProgress, false)
                && loadingProgress.IsIndeterminate
                && loadingProgress.Value == originalValue && ElementCompositionPreview.GetElementChildVisual(loadingShimmer) is SpriteVisual,
                "同帧恢复动画后订阅加载进度或封面流光未还原");
            await SaveSettledFrameAsync(page, "mp-subscription-loading-1240.png");
            // 默认窗口 1422×800：图下沿正好在首屏底边，加载浮层必须仍然落在视口里。
            ResizeInspect(1422, 800);
            await UntilAsync(() => page.ActualWidth >= 1400 && page.ActualHeight >= 700);
            await LayoutAsync(page);
            var loadingOrigin = loadingPanel.TransformToVisual(page).TransformPoint(default);
            Require(loadingOrigin.Y >= 0 && loadingOrigin.Y + loadingPanel.ActualHeight <= page.ActualHeight + 1,
                $"默认窗口里加载浮层落到视口外：Y {loadingOrigin.Y:0.0}，高 {loadingPanel.ActualHeight:0.0}，页高 {page.ActualHeight:0.0}");
            await SaveSettledFrameAsync(page, "mp-subscription-loading-1422.png");
            detailGate.SetResult(true);
            server.DetailGate = null;
            await UntilAsync(() => vm.IsReady && page.MediaViewModel.IsReady);
            await UntilAsync(() => !page.MediaViewModel.PosterPending);
            await LayoutAsync(page);
            Require(!page.MediaViewModel.InitialLoading && loadingProgress.Visibility == Visibility.Collapsed && !loadingShimmer.IsActive
                && loadingPanel.ActualHeight == 0,
                "媒体详情读取完成后顶部进度或封面流光没有收起");
            Require(page.MediaViewModel.Detail is not null, "媒体详情读取失败：" + page.MediaViewModel.NoticeMessage);
            await CheckSeasonPickerDismissalAsync(page, server);
            InvokeSubscriptionButton(Get<Button>(page, "PlayMediaLibraryItem"));
            await UntilAsync(() => played.Count == 1);
            Require(played[0].Item.Id == "play-1" && played[0].Parent?.Id == "linked-show", "关闭选季后，播放已入库没有选中正确剧集");
            played.Clear();
            ResizeProbeClient(360, 1000);
            await UntilAsync(() => Math.Abs(page.ActualWidth - 360) < 2);
            await LayoutAsync(page);
            RequireSubscriptionBodyLayout(page, false);
            await SaveProbeScreenAsync("mp-subscription-play-360-screen.png");
            ResizeProbeClient(1240, 1000);
            await UntilAsync(() => Math.Abs(page.ActualWidth - 1240) < 2);
            await LayoutAsync(page);
            await CheckSubscriptionOverviewAsync(page, server, shortOverview, relatedReadings);
            Require(vm.Episodes.Count == 4 && vm.Episodes.Count(episode => episode.InLibrary) == 1, "入库和下载被混为一谈：" + vm.NoticeMessage);
            Require(vm.Episodes[1].Status == "已下载 · 待入库", "待入库集状态丢失");
            Require(vm.Episodes[0].CanPlay && !vm.Episodes[1].CanPlay, "已入库没有播放入口或缺集允许播放");
            // 播出日期来自 TMDB 季集接口；「搜索这一集资源」只给已播出的集（用户令 2026-10-10）。
            Require(vm.Episodes[0].AirDateLabel == "播出 2026-01-01" && vm.Episodes[0].CanSearch,
                "已播出集没有显示播出日期或搜索入口：" + vm.Episodes[0].AirDateLabel);
            Require(vm.Episodes[2].AirDateLabel == "待播出 2999-01-01" && vm.Episodes[2].SearchVisibility == Visibility.Collapsed,
                "未播出集不该给搜索入口：" + vm.Episodes[2].AirDateLabel);
            Require(vm.Episodes[3].AirDateLabel.Length == 0 && vm.Episodes[3].SearchVisibility == Visibility.Collapsed,
                "没有播出日期的集不该显示日期或搜索入口");
            // 文件统计住进了订阅季的折叠栏（用户令 2026-10-12）：订阅季自动展开、电影用的独立面板收起、
            // 通用集列表让位。折叠栏里的块只有等行实现并展开之后才存在，先把季列表滚进视野让它自然实现，
            // 再按「唯一展开的那一个」找到订阅季 —— 不用 GetOrCreateElement，避免与实现时机赛跑。
            var seasonsView = Get<MoviePilotMediaSeasonsView>(page, "MediaSeasons");
            seasonsView.StartBringIntoView();
            await LayoutAsync(page);
            await UntilAsync(() => Descendants(seasonsView).OfType<Expander>().Any(control =>
                control.Name == "ExpandMediaSeason" && PanelVisible(control)));
            Require(page.MediaViewModel.Seasons.All(row => !row.Expanded), "季列表应默认收起");
            Require(Descendants(seasonsView).OfType<Expander>().All(control => !control.IsExpanded), "季栏默认展开");
            RequirePosterControls(seasonsView, $"{PanelThemeTag}-seasons-collapsed");
            await SaveProbeScreenAsync("mp-subscription-seasons-default-collapsed-screen.png");
            seasonsView.ShowSubscriptionFiles();
            await LayoutAsync(page);
            var host = Descendants(seasonsView).OfType<Expander>().First(expander => expander.Name == "ExpandMediaSeason" && expander.IsExpanded);
            RequirePosterControls(seasonsView, $"{PanelThemeTag}-seasons-expanded");
            // 电影那块独立的「入库与缺集」面板已按用户令（2026-10-12）整块删除：这一页上只该有折叠栏里
            // 这一份统计，页面上不再出现第二个「入库与缺集」（电影页上的显隐见 MoviePilotMovieSubscriptionDetailAsync）。
            Require(!Descendants(page).OfType<TextBlock>().Any(text => text.Text == "入库与缺集"), "页面上还立着独立的「入库与缺集」面板");
            Require(Descendants(host).OfType<ItemsRepeater>().Any(repeater => repeater.Name == "MediaEpisodeList" && repeater.Visibility == Visibility.Collapsed),
                "订阅季的通用集列表没有让位");
            Require(Descendants((Grid)host.Header).OfType<TextBlock>().Any(text => text.Text == vm.FileSummary)
                && Descendants((Grid)host.Header).OfType<TextBlock>().Any(text => text.Text == "未入库 3")
                && Descendants(host).OfType<TextBlock>().Count(text => text.Text == "已入库 1 / 4") == 1,
                "入库摘要没有统一放在季标题，或展开后重复显示");
            foreach (var width in new[] { 1240, 760 })
            {
                ResizeProbeClient(width, 1000);
                // 窗口尺寸是异步生效的，而自适应版式跟着窗口宽度走 —— 不等它落下来，下面读到的还是上一档。
                await UntilAsync(() => page.ActualWidth <= width + 2);
                await LayoutAsync(page);
                // 页顶那一帧：头部行（海报、片名、操作，右端是唯一那张资料卡）。下面几步会把页面滚到季列表，
                // 所以版面这一眼先在这儿拍 —— 「媒体信息」与「订阅信息」同在这一张卡里，卡底是亚克力
                //（用户令 2026-10-12）。
                Get<ScrollViewer>(page, "DetailScroll").ChangeView(null, 0, null, true);
                await LayoutAsync(page);
                var factsPanel = Get<Border>(page, "HeroFacts");
                var subscriptionFields = Get<ItemsRepeater>(page, "MediaFacts");
                var lastFact = (FrameworkElement)subscriptionFields.GetOrCreateElement(page.MediaViewModel.Facts.Count - 1);
                await LayoutAsync(page);
                var lastFactBottom = lastFact.TransformToVisual(factsPanel).TransformPoint(new Windows.Foundation.Point(0, lastFact.ActualHeight)).Y;
                Require(lastFactBottom > 0 && lastFactBottom <= factsPanel.ActualHeight - factsPanel.Padding.Bottom + 1
                    && double.IsNaN(factsPanel.Height) && !Descendants(factsPanel).OfType<ScrollViewer>().Any(),
                    $"资料卡仍裁掉字段或要求滚动：末行 {lastFactBottom:0.0}、卡高 {factsPanel.ActualHeight:0.0}");
                await SaveSettledFrameAsync(page, $"mp-subscription-header-{width}.png");
                await SaveProbeScreenAsync($"mp-subscription-fit-{width}-screen.png");
                await CheckCompanyWrappingAsync(page);
                // 窗口一变，季列表按新视口重新实现；把季列表重新滚进视野，折叠栏里的逐集行才有得读。
                seasonsView.StartBringIntoView();
                await LayoutAsync(page);
                RequireSeasonHeadings(page);
                host = Descendants(seasonsView).OfType<Expander>().First(expander => expander.Name == "ExpandMediaSeason" && expander.IsExpanded);
                await LayoutAsync(page);
                await SaveProbeScreenAsync($"mp-subscription-season-{width}-screen.png");
                await UntilAsync(() => vm.Episodes[0].Artwork is not null);
                // 展开季的表只在统计列表里；页面上另一份通用集列表被收起，它的封面同样叫 EpisodeArtwork，
                // 从整页取第一个会量到收起行而不是眼前这一行。
                var statistics = Descendants(host).OfType<ItemsRepeater>().First(repeater => repeater.Name == "EpisodeStatistics");
                var episodeRow = (FrameworkElement)statistics.GetOrCreateElement(0);
                await LayoutAsync(episodeRow);
                var picture = Descendants(episodeRow).OfType<Border>().Single(border => border.Name == "EpisodeArtwork");
                var pictureRow = (Grid)picture.Parent;
                // 2026-11-14 起窄行按行宽三分之一收图（上限 144、保持 16:9），固定 144 只在宽行成立；
                // 缩略图尺寸在下一拍才落定（防布局环），先等它到最终值再判。
                try
                {
                    await UntilAsync(() =>
                    {
                        var expected = Math.Min(144, pictureRow.ActualWidth / 3);
                        return picture.Visibility == Visibility.Visible && Math.Abs(picture.ActualWidth - expected) < 1
                            && Math.Abs(picture.ActualHeight - expected * 9 / 16) < 1;
                    });
                }
                catch (TimeoutException error)
                {
                    var expected = Math.Min(144, pictureRow.ActualWidth / 3);
                    throw new InvalidOperationException(
                        $"集封面没有使用紧凑的 {expected:0.#} × {expected * 9 / 16:0.#} 横版缩略图：row={pictureRow.ActualWidth:0.#}，picture={picture.ActualWidth:0.#}×{picture.ActualHeight:0.#}，size={picture.Width:0.#}×{picture.Height:0.#}，page={page.ActualWidth:0.#}，wide={page.MediaViewModel.WideLayout}", error);
                }
                var play = Descendants(episodeRow).OfType<Button>().First(button => button.Name == "PlaySubscriptionEpisode" && button.Visibility == Visibility.Visible);
                Require(play.Content is FontIcon && play.TransformToVisual(page).TransformPoint(default).X
                    > picture.TransformToVisual(page).TransformPoint(default).X + picture.ActualWidth, "播放图标不在封面和剧情右侧");
                var search = Descendants(episodeRow).OfType<Button>()
                    .First(button => button.Name == "SearchSubscriptionEpisode" && button.Visibility == Visibility.Visible);
                Require(search.Content is FontIcon
                    && search.TransformToVisual(page).TransformPoint(default).Y >= play.TransformToVisual(page).TransformPoint(default).Y,
                    "搜索按钮没有排在播放按钮下方");
                Require(!Descendants(page).OfType<TextBlock>().Any(text => text.Text.StartsWith("入库：", StringComparison.Ordinal)
                    || text.Text.StartsWith("下载：", StringComparison.Ordinal)), "剧情下方仍然显示文件路径");

                // 详情版式（参考 MoviePilot 的「订阅-详细」）：入库徽标、媒体信息、订阅信息都读到了内容，
                // 评分来自订阅快照。资料卡全页只有一张（用户令 2026-10-12「怎么变成两个卡片了」），
                // 卡上不再分「媒体信息」「订阅信息」两个小标题 —— 照网页端那张卡：评分星在最上面，下面一列
                // 「标签 / 值」（用户令 2026-10-12「为什么你弄了一个媒体信息一个订阅信息，只需要留这个」）。
                // 2026-11-17 用户令「给订阅详情页的卡片添加更多信息」：媒体字段之后补一小组订阅摘要。
                var facts = Get<Border>(page, "HeroFacts");
                Require(Get<Border>(page, "LibraryBadge").Visibility == Visibility.Visible && vm.LibraryBadge == "部分入库",
                    "入库徽标没有按文件统计显示");
                Require(Get<ItemsRepeater>(page, "SubscriptionFacts").ItemsSource is IReadOnlyList<MoviePilotSubscriptionFact> { Count: > 0 } summary
                    && summary.Any(fact => fact.Label == "订阅状态") && summary.Any(fact => fact.Label == "入库情况"),
                    "资料卡没有补上订阅摘要");
                // 「订阅规则」那块卡已按用户令（2026-10-12「电影订阅界面去掉订阅规则板块」）整块删掉：
                // 页面上不该再有这块标题，也不该再有它的列表或那句「沿用 MoviePilot 当前配置」的说明。
                Require(!Descendants(page).OfType<TextBlock>().Any(text => text.Text == "订阅规则")
                    && Descendants(page).OfType<FrameworkElement>().All(element => element.Name is not ("RulePanel" or "SubscriptionRules")),
                    "页面上还立着「订阅规则」板块");
                Require(Get<ItemsControl>(page, "SummaryMetrics").ItemsSource is IReadOnlyList<MoviePilotSubscriptionFact> { Count: 4 } counts
                    && counts.Select(metric => metric.Value).SequenceEqual(["2 / 4", "1", "1", "2"]),
                    "订阅快照进度与三种互斥入库读数不符");
                Require(Get<ItemsRepeater>(page, "MediaFacts").ItemsSource is IReadOnlyList<MoviePilotMediaFact> { Count: > 0 } mediaFacts
                    && mediaFacts.Any(fact => fact.Label == "片长") && mediaFacts.Any(fact => fact.Label == "评分人数")
                    && mediaFacts.Any(fact => fact.Label == "热度") && mediaFacts.Any(fact => fact.Label == "类型"),
                    "网页媒体字段没有补上规格、评分人数与热度");
                Require(!Descendants(facts).OfType<TextBlock>().Any(text => text.Text is "媒体信息" or "订阅信息" or "订阅编号"),
                    "资料卡还保留网页没有的小标题");
                Require(Get<TextBlock>(page, "MediaIdentity").Text == "TMDB 4"
                    && Bounds(Get<ItemsRepeater>(page, "SubscriptionFacts"), facts).Top > Bounds(Get<ItemsRepeater>(page, "MediaFacts"), facts).Bottom - 1,
                    "作品资料缺少带来源的编号，或订阅摘要覆盖了资料");
                // 评分留在头部；剧情说明排在封面下方，季在正文左列，资料卡在正文右列。
                var rating = Get<TextBlock>(page, "MediaRating");
                var heroOverview = Get<StackPanel>(page, "HeroOverview");
                var heroGrid = Get<Grid>(page, "HeroGrid");
                Require(rating.Text == "★ 8.5 / 10" && Descendants(heroGrid).Contains(rating),
                    "头部没有按媒体详情显示评分：" + rating.Text);
                Require(!Descendants(facts).OfType<TextBlock>().Any(text => text.Text == rating.Text),
                    "资料卡里还留着第二份评分");
                Require(!Descendants(heroOverview).OfType<TextBlock>().Any(text => text.Text == "简介")
                    && Descendants(page).OfType<TextBlock>().All(text => text.Text != "简介"),
                    "「简介」两个字还在页面上");
                // 2026-11-17 用户令「TMDB IMDb 移到 一场生日，两个世界。 下面」：链接跟标语同住头部文字列。
                var tagline = Get<TextBlock>(page, "MediaTagline");
                var sourceLinks = Get<ItemsControl>(page, "MediaSourceLinks");
                Require(Descendants(Get<StackPanel>(page, "HeroContent")).Contains(sourceLinks)
                    && sourceLinks.TransformToVisual(tagline).TransformPoint(default).Y >= tagline.ActualHeight - 0.5,
                    "资料站链接没有排在标语下面");
                Require(rating.TransformToVisual(page).TransformPoint(default).Y
                        < heroOverview.TransformToVisual(page).TransformPoint(default).Y,
                    "评分没有排在剧情说明上面");
                RequireSubscriptionBodyLayout(page, width >= 1080);
                // 一张卡：正文右栏那第二张（DetailFacts）已经取消，屏上只剩资料卡这一张。
                Require(Descendants(page).OfType<FrameworkElement>().All(element => element.Name != "DetailFacts"),
                    "页面上还立着第二张资料卡");
                // 资料卡是半透明卡片层（2026-11-28 起与设置卡同一支官方 EgCardFillBrush，压在固定剧照上；
                // 从前是 65% 亚克力，卡面看着不透）；简介那一块**不画底也不画外圈**
                //（用户令 2026-10-12「去掉这个背景」）：这几行字照电影详情页那样直接落在剧照上。
                Require(facts.Background is Microsoft.UI.Xaml.Media.AcrylicBrush
                    or Microsoft.UI.Xaml.Media.SolidColorBrush { Color.A: > 0 }, "资料卡的底不是当前主题卡片层");
                Require(heroOverview.BorderThickness == default(Thickness)
                    && heroOverview.Background is not Microsoft.UI.Xaml.Media.AcrylicBrush
                    && (heroOverview.Background is not Microsoft.UI.Xaml.Media.SolidColorBrush fill || fill.Color.A == 0),
                    "简介那一块还画着底色或外圈");
                Require(width >= 1080
                    ? Math.Abs(facts.ActualWidth - 288) < 1 && Grid.GetRow(facts) == 0 && Grid.GetColumn(facts) == 1
                    : facts.ActualWidth > 320 && ReferenceEquals(facts.Parent, Get<StackPanel>(page, "BodyFlow"))
                        && Grid.GetColumn(facts) == 0,
                    $"资料卡在 {width} 宽下没有并排或移到季列表下方");
                // 这一页不画加载条（用户令 2026-10-12：「不要显示那个加载条」；此前是两份数据合并成的
                // 一条进度，再往前是订阅与媒体详情各一条并排）。那条线落在「简介」与「演职员」之间那块
                // 空地方，看着像那一块在加载东西。详情正文仍不画线；资源搜索覆盖层使用自己的进度卡片。
                Require(!Descendants(Get<ScrollViewer>(page, "DetailScroll")).OfType<ProgressBar>().Any(),
                    "详情正文还留着加载条：" + string.Join("、", Descendants(Get<ScrollViewer>(page, "DetailScroll")).OfType<ProgressBar>()
                        .Select(bar => string.IsNullOrEmpty(bar.Name) ? "（无名）" : bar.Name)));

                // 操作排：编辑订阅保留在「更多」菜单里，详情页这排只显示常用动作。
                // 2026-10-19 起「搜索AniBT」也是一颗常驻在树上的键，只有日本动画才显示；这一条夹具不是动画。
                var rowButtons = Descendants(actions).OfType<Button>().Prepend(Get<Button>(page, "SearchSubscription")).ToArray();
                Require(rowButtons.Select(button => button.Name).SequenceEqual(
                        new[] { "SearchSubscription", "SearchAniBt", "ChooseSubscribeSeasons", "PlaySubscriptionTrailer", "MoreActions" }),
                    "操作排动作不符：" + string.Join("、", rowButtons.Select(button => button.Name)));
                var actionCorner = (CornerRadius)Application.Current.Resources["EgSmallSurfaceCornerRadius"];
                Require(rowButtons.All(button => button.CornerRadius == actionCorner)
                    && Get<Button>(page, "PlayMediaLibraryItem").CornerRadius == Get<Border>(page, "ManagementBar").CornerRadius,
                    "播放键和管理组外沿应该使用相同的主题圆角");
                Require(rowButtons[0].Content as string == "搜索资源" && rowButtons[1].Content as string == "搜索AniBT"
                    && rowButtons[3].Content as string == "预告片" && Get<TextBlock>(page, "PlayLabel").Text == vm.PlayFirstLabel && vm.PlayFirstLabel.Contains("第 1 集", StringComparison.Ordinal),
                    "操作按钮文案不对");
                Require(Descendants(rowButtons[2]).OfType<TextBlock>().Any(label => label.Text == "已订阅 1 季")
                    && Get<FontIcon>(page, "SubscribeHeart").Glyph == "\uEB52" && !page.MediaViewModel.IsFullySubscribed,
                    "第一季已订阅的两季剧集未显示部分订阅与实心爱心：" + page.MediaViewModel.SubscribeLabel);
                Require(Get<Button>(page, "PlaySubscriptionTrailer").Visibility == Visibility.Collapsed,
                    "夹具没有可用的库内预告片，预告片按钮却出现了");
                Require(Get<Button>(page, "SearchAniBt").Visibility == Visibility.Collapsed,
                    "非日本动画的订阅显示了「搜索AniBT」");
                // 这一条同时钉住「没有片源时隐藏播放键」的另一半：夹具里有已入库且能播的集，这颗键该在。
                Require(Get<Button>(page, "PlayMediaLibraryItem").Visibility == Visibility.Visible,
                    "当前 Emby 里有可播放条目，「播放已入库」却没有出现");
                // 收进菜单的那几颗：文案、次序与可用性都照它们原来在排上的样子（暂停那颗跟着订阅状态换说法）。
                // 菜单摊平成一层（用户令 2026-10-12：「订阅页面的更多按钮不要折叠，去掉重复的选项」）—— 原先
                // 「管理订阅」是个子菜单，摊开后里面还有一条「暂停」一条「重置」与外面那两条同动作。这里
                // 三条一起钉：不许再有第二层、项与次序一字不差、没有重名的项。
                var moreMenu = page.BuildMoreMenu();
                var moreItems = moreMenu.Items.OfType<MenuFlyoutItemBase>().ToArray();
                var moreLabels = moreItems.Select(item => item switch
                    { MenuFlyoutItem text => text.Text, MenuFlyoutSubItem sub => sub.Text, _ => "（分隔线）" }).ToArray();
                Require(moreItems.OfType<MenuFlyoutSubItem>().Count() == 0, "「更多」菜单里还留着一层折叠："
                    + string.Join("、", moreItems.OfType<MenuFlyoutSubItem>().Select(sub => sub.Text)));
                Require(moreLabels.SequenceEqual(new[] { "暂停订阅", "重置订阅", "编辑", "搜索", "文件统计", "刷新", "（分隔线）", "取消订阅" }),
                    "「更多」菜单里的项不对：" + string.Join("、", moreLabels));
                Require(moreLabels.Distinct().Count() == moreLabels.Length,
                    "「更多」菜单里有重复的项：" + string.Join("、", moreLabels));
                Require(moreItems.Take(4).All(item => item.IsEnabled == vm.CanManage) && moreItems[7].IsEnabled == vm.CanManage
                    && moreItems.Skip(4).Take(2).All(item => item.IsEnabled),
                    "「更多」菜单里的可用性与原来那几颗键不一致");
                await SaveSettledFrameAsync(page, $"mp-subscription-detail-{width}.png");

                // 集列表在折叠线以下，单独滚到它再拍一张：播出日期行和播放键下方那颗搜索键得看得见（2026-10-10）。
                // 用 ChangeView 定位而不是 StartBringIntoView —— 后者只保证「进入视野」，这里要的是它真的滚上来。
                var detailScroll = Get<ScrollViewer>(page, "DetailScroll");
                var episodeList = Descendants(host).OfType<ItemsRepeater>().First(repeater => repeater.Name == "EpisodeStatistics");
                var firstRow = Descendants(episodeList).OfType<Border>().First(border => border.Name == "EpisodeArtwork");
                var rowOffset = firstRow.TransformToVisual((UIElement)detailScroll.Content).TransformPoint(default).Y;
                await ScrollProbeAsync(detailScroll, rowOffset - 8);
                await LayoutAsync(page);
                await SaveSettledFrameAsync(page, $"mp-subscription-episodes-{width}.png");

                // 下方三段（演职员／相关推荐／相似作品）照电影详情页那三段（用户令 2026-10-12：「下方的演员和
                // 推荐啥的参考电影页面添加背景」）：每段一块 EgBodyPanelStyle 的板，板里是 ShelfHead 牌子接
                // ShelfStrip 货架带 —— 与 DetailPage 的「更多类似」「演职人员」两段同一种结构。
                // 这里同时钉住这一轮真正的那条因：原先这三段各套着一个内层 ScrollViewer，它会把竖向滚轮吃掉
                // ——指针停在哪条带上整页就滚不动（用户报「往下翻页之后不能往上翻」）。所以带子必须是
                // ShelfStrip（用的是 ScrollView），段里一个 ScrollViewer 都不许再有。
                var media = page.MediaViewModel;
                var previousPanel = (FrameworkElement)Get<StackPanel>(page, "SeasonPanel");
                if (!media.WideLayout)
                {
                    Require(Math.Abs(Bounds(facts, page).Top - Bounds(previousPanel, page).Bottom - media.BodySheetSpacing) <= 1,
                        "单列作品资料没有紧跟季区");
                    previousPanel = facts;
                    await ScrollProbeAsync(detailScroll, Bounds(facts, (UIElement)detailScroll.Content).Top);
                    await LayoutAsync(page);
                    await SaveProbeScreenAsync($"mp-subscription-facts-{width}-screen.png");
                }
                foreach (var name in new[] { "PeoplePanel", "RecommendationsPanel", "SimilarPanel" })
                {
                    var nextPanel = Get<StackPanel>(page, name);
                    var gap = nextPanel.TransformToVisual(page).TransformPoint(default).Y
                        - previousPanel.TransformToVisual(page).TransformPoint(default).Y - previousPanel.ActualHeight;
                    Require(Math.Abs(gap - media.BodySheetSpacing) <= 0.5, $"{name} 间距与正文节奏不符：{gap:0.000}");
                    previousPanel = nextPanel;
                }
                var sections = new (string Name, string Title, IReadOnlyList<MoviePilotRelatedCard> Cards)[]
                {
                    ("MediaPeople", "演员阵容", media.People),
                    ("MediaRecommendations", "相关推荐", media.Recommendations),
                    ("MediaSimilar", "相似作品", media.Similar)
                };
                foreach (var (name, title, cards) in sections)
                {
                    var strip = Get<ShelfStrip>(page, name);
                    // 商店卡片（2026-11-14 用户令参考微软商店）把每段改成「板 → 标题栏 Border + 内容 StackPanel」，
                    // 牌子与货架带各在卡头、卡身里。两者都不在内层再套 ScrollViewer。
                    var section = name switch
                    {
                        "MediaPeople" => Get<StackPanel>(page, "PeoplePanel"),
                        "MediaRecommendations" => Get<StackPanel>(page, "RecommendationsPanel"),
                        _ => Get<StackPanel>(page, "SimilarPanel")
                    };
                    var header = section.Children[0] as Border;
                    var content = section.Children[1] as StackPanel;
                    var head = header?.Child as ShelfHead;
                    Require(section.Children.Count == 2 && head?.Title == title
                        && content is not null && ReferenceEquals(content.Children.Single(), strip),
                        $"{name} 那一段不是「板 + 卡头 + 卡身货架带」：子项 "
                            + string.Join("、", section.Children.OfType<FrameworkElement>().Select(part => part.GetType().Name)));
                    var panel = section;
                    // 资料在正文右侧，单列时在季与货架之间。
                    var factsBox = Get<Border>(page, "HeroFacts");
                    var factsPosition = factsBox.TransformToVisual(page).TransformPoint(default);
                    var panelPosition = panel.TransformToVisual(page).TransformPoint(default);
                    var panelRight = panelPosition.X + panel.ActualWidth;
                    var overlaps = media.WideLayout ? panelRight > factsPosition.X + 0.5 : panelPosition.Y + 0.5 < factsPosition.Y + factsBox.ActualHeight;
                    var expectedWidth = Get<StackPanel>(page, "BodyFlow").ActualWidth;
                    Require(!overlaps && Math.Abs(panel.ActualWidth - expectedWidth) < 1,
                        $"{name} 应填满正文左列且不与资料卡重叠：{panel.ActualWidth:0.0}/{expectedWidth:0.0}");
                    // 2026-10-19 用户令「界面的卡片不要加白边」把 EgBodyPanelStyle 的静止描边收成 0，
                    // 这里仍要求板底，但不再要求外圈 —— 那根线是用户点名去掉的。
                    // 2026-11-28 起两档板底都是官方卡片层（EgCardFillBrush 半透明固体／亚克力），
                    // 商店档不再要求 A=255 的实心板；高对比度仍是系统实色。
                    var hasCardSurface = panel.Background is Microsoft.UI.Xaml.Media.SolidColorBrush { Color.A: > 0 }
                        or Microsoft.UI.Xaml.Media.AcrylicBrush { FallbackColor.A: > 0 };
                    Require(hasCardSurface
                            && ReferenceEquals(panel.Style, Application.Current.Resources["EgStoreDetailCardStyle"]),
                        $"{name} 那一段没有使用当前主题的商店卡面");
                    Require(Descendants(strip).OfType<ScrollViewer>().Count() == 0 && Descendants(strip).OfType<ScrollView>().Any(),
                        $"{name} 里还有内层 ScrollViewer —— 指针停在带上时它会吃掉整页的竖向滚轮");
                    Require(strip.Visibility == Visibility.Visible && ReferenceEquals(strip.ItemsSource, cards),
                        $"{name} 没有装着夹具内容（或整段收着）：{strip.Visibility}");
                    var padding = content!.Padding;
                    var innerWidth = panel.ActualWidth - padding.Left - padding.Right;
                    var tile = await MeasureSubscriptionShelfAsync(detailScroll, strip, cards, innerWidth, relatedReadings);
                    Require(tile.Background is SolidColorBrush { Color.A: 0 } && tile.BorderThickness == default(Thickness),
                        "演员或推荐封面下方仍有卡片底色或描边");
                    foreach (var state in new[] { "Normal", "PointerOver", "Pressed", "Disabled" })
                    {
                        VisualStateManager.GoToState(tile, state, false);
                        await LayoutAsync(tile);
                        var captionHost = Descendants(tile).OfType<ContentPresenter>().Single(presenter => ReferenceEquals(presenter.Content, tile.Content));
                        Require(captionHost.Background is null or SolidColorBrush { Color.A: 0 },
                            $"演员或推荐文字区域在 {state} 状态重新出现底色");
                    }
                    VisualStateManager.GoToState(tile, "Normal", false);
                    var artwork = Descendants(tile).OfType<Border>().First(border => border.Name == "RelatedArtwork");
                    Require(Math.Abs(tile.ActualWidth - 128) < 1 && Math.Abs(artwork.ActualHeight - 184) < 1,
                        $"{name} 单卡尺寸不应随列表收窄而改变：{tile.ActualWidth:0.0}×{artwork.ActualHeight:0.0}");
                    var titleText = Descendants(tile).OfType<TextBlock>().Single(text => text.Name == "RelatedTitle");
                    Require(titleText.Text == cards[0].Title && titleText.ActualHeight >= titleText.FontSize * 2,
                        $"{name} 首张卡片标题不符或没有换行：{titleText.Text}，高度 {titleText.ActualHeight}，字号 {titleText.FontSize}");
                    var subtitleText = Descendants(tile).OfType<TextBlock>().Single(text => text.Name == "RelatedSubtitle");
                    Require(titleText.TextWrapping == TextWrapping.Wrap && titleText.TextTrimming == TextTrimming.None
                        && titleText.MaxLines == 0 && titleText.TransformToVisual(tile).TransformPoint(default).Y >= artwork.ActualHeight,
                        "封面下片名仍被省略、限制行数或与图片重叠");
                    var subtitleBottom = subtitleText.TransformToVisual(tile).TransformPoint(new Windows.Foundation.Point(0, subtitleText.ActualHeight)).Y;
                    Require(subtitleBottom <= tile.ActualHeight + 1, "推荐卡片文字被底边裁掉");
                    var fillText = panel.Background is SolidColorBrush solidFill
                        ? solidFill.Color.ToString()
                        : panel.Background is AcrylicBrush acrylicFill ? $"acrylic {acrylicFill.TintColor}" : "（无）";
                    relatedReadings.Add($"{width} 宽 {name}：列表 {panel.ActualWidth:0.0}、相交 {overlaps}、卡片 {tile.ActualWidth:0.0}×{artwork.ActualHeight:0.0}、板底 {fillText}、带高 {strip.ActualHeight:0.0}、"
                        + $"牌子「{head!.Title}」、内层滚动面 ScrollView（无 ScrollViewer）");
                }
                Require(media.People.Count == 12 && media.Recommendations.Count == 12 && media.Similar.Count == 12,
                    $"下方三段的内容没有读回来：{media.People.Count}／{media.Recommendations.Count}／{media.Similar.Count}");
                // 卡片上的图是异步抓的：不等它落下来，那张截图上的三段就是三排空板（断言不看图，只截图不好看）。
                await UntilAsync(() => media.People.All(card => card.Poster is not null)
                    && media.Recommendations.All(card => card.Poster is not null)
                    && media.Similar.All(card => card.Poster is not null));
                await SaveSettledFrameAsync(page, $"mp-subscription-related-{width}.png");
            }
            var playButton = Descendants(page).OfType<Button>().First(button => button.Name == "PlaySubscriptionEpisode" && button.IsEnabled);
            InvokeSubscriptionButton(playButton);
            await UntilAsync(() => played.Count == 1);
            Require(played[0].Item.Id == "play-1" && played[0].Parent?.Id == "linked-show", "播放按钮没有送到正确的 Emby 剧集");
            // 集搜索按钮取第 1 集那一颗，不取「第一颗还亮着的」：集列表在折叠栏里按视口实现，宽度那两轮
            // 滚过之后第一集可能已经不在实现窗口里 —— 按「第一颗」取，实测跑到过第 2 集（那颗键送出的关键词
            // 本身没错，错的是这一行断言认错了行）。先把第一行叫回视野，再按读屏名认行：名是
            // 「搜索资源 · 第 1 集  新的开始」，后半截就是行自己的 RowTitle。
            var episodeRows = Descendants(host).OfType<ItemsRepeater>().First(repeater => repeater.Name == "EpisodeStatistics");
            episodeRows.GetOrCreateElement(0).StartBringIntoView();
            await LayoutAsync(page);
            var firstEpisode = "搜索资源 · " + vm.Episodes[0].RowTitle;
            var searchButton = Descendants(page).OfType<Button>().FirstOrDefault(button => button.Name == "SearchSubscriptionEpisode"
                && button.IsEnabled && AutomationProperties.GetName(button) == firstEpisode);
            Require(searchButton is not null, "页面上找不到第 1 集那一颗集搜索键（要找「" + firstEpisode + "」）：" + string.Join("、",
                Descendants(page).OfType<Button>().Where(button => button.Name == "SearchSubscriptionEpisode")
                    .Select(button => AutomationProperties.GetName(button) + (button.IsEnabled ? "" : "（不可用）"))));
            var episodePicker = Get<MoviePilotSitePicker>(page, "SearchSitePicker");
            foreach (var confirm in new[] { false, true })
            {
                InvokeSubscriptionButton(searchButton!);
                await UntilAsync(() => episodePicker.CurrentDialog is { IsLoaded: true, IsPrimaryButtonEnabled: true } current
                    && current.ViewModel.Sites.Count == 2);
                var dialog = episodePicker.CurrentDialog!;
                await LayoutAsync(dialog);
                Require(searched.Count == 0 && dialog.ViewModel.UseDefault, "集搜索未确认就跳转或沿用了已取消的选择");
                Toggle(Descendants(dialog).OfType<ToggleButton>().Single(button => button.Tag is MoviePilotSearchSiteRow { Id: 2 }));
                await UntilAsync(() => dialog.ViewModel.Selection?.Ids.SequenceEqual([2]) == true);
                if (confirm) ClickDialogPrimary(dialog);
                else
                {
                    await SaveProbeScreenAsync("mp-subscription-episode-sites-screen.png", PopupContaining(dialog));
                    InvokeSubscriptionButton(Get<Button>(dialog, "CloseSiteDialog"));
                }
                await UntilAsync(() => episodePicker.CurrentDialog is null);
                await LayoutAsync(page);
                if (!confirm) Require(searched.Count == 0 && service.SearchSitePreference().UseDefault, "集搜索取消后跳转或写入站点");
            }
            Require(searched.SequenceEqual(["漫长的旅途 S01 E01"]) && service.SearchSitePreference().SiteIds.SequenceEqual([2]),
                "集搜索确认后关键词、站点或跳转次数不正确");
            searchSettings.MoviePilot.DirectSearchWithDefaultSites = true;
            InvokeSubscriptionButton(searchButton!);
            Require(episodePicker.CurrentDialog is null && searched.SequenceEqual(["漫长的旅途 S01 E01", "漫长的旅途 S01 E01"]),
                "集搜索开启直搜后仍弹窗或没有按原季集跳转一次");
            var filter = Descendants(page).OfType<ComboBox>().First(combo => combo.Name == "EpisodeFilter");
            filter.SelectedIndex = 1;
            Require(vm.Episodes.Count == 1, "已入库筛选没有驱动视图模型");
            filter.SelectedIndex = 2;
            Require(vm.Episodes.Count == 3, "缺集筛选错误");
            filter.SelectedIndex = 0;
            var editor = new MoviePilotSubscriptionEditor();
            editor.Set(subscription);
            _root.Children.Remove(page); _root.Children.Add(editor);
            try
            {
                await LayoutAsync(editor);
                RequireSearchRadius(Get<TextBox>(editor, "KeywordInput"));
                Get<TextBox>(editor, "IncludeInput").Text = "WEB-DL";
                Get<NumberBox>(editor, "TotalInput").Value = 6;
                await SaveSettledFrameAsync(editor, "mp-subscription-editor.png");
                await vm.EditAsync(vm.Selected!, _ => Task.FromResult<MoviePilotSubscriptionEdit?>(editor.Read()));
                Require(server.Items[4]["include"]!.ToString() == "WEB-DL" && server.Items[4]["total_episode"]!.GetValue<int>() == 6, "编辑未保存输入字段");
                Require(server.Items[4]["sites"]![0]!.GetValue<int>() == 8, "编辑覆盖了未改动的站点");
                Require(vm.Episodes.Count == 6, "保存总集数后未刷新缺集");
            }
            finally { _root.Children.Remove(editor); _root.Children.Add(page); }
            vm.UseConfirm((_, _, _) => Task.FromResult(true));
            var oldEpisode = vm.Episodes[0];
            fixture.Session.SignOut();
            await oldEpisode.PlayCommand.ExecuteAsync(null);
            Require(played.Count == 1, "Emby 退出后旧播放按钮仍可调用");
            await vm.ManageAsync(vm.Selected!, MoviePilotSubscriptionAction.Delete);
            Require(vm.Deleted && !vm.CanManage, "取消订阅后详情仍允许写入");
            // 2026-11-29 用户报「演员阵容、相关推荐、相似作品卡片没有Shimmer效果」：封面取图时该亮，图到即停。
            // 放在本用例最后：夹具只扣住头像那一路再刷新一次，读完流光就把闸放开，不搅乱前面那串季与集读数。
            var related = page.MediaViewModel;
            Get<ShelfStrip>(page, "MediaPeople").StartBringIntoView();
            await LayoutAsync(page);
            var portraitGate = new TaskCompletionSource<bool>();
            server.PersonImagePath = "/person-probe-" + Guid.NewGuid().ToString("N") + "-";
            server.PersonImageRequestCount = 0;
            server.GatedPortraitRequestCount = 0;
            server.ImageGate = portraitGate;
            server.ImageGateUrl = server.PersonImagePath;
            try
            {
                await related.ReloadAsync();
                await UntilAsync(() => PortraitProbeReady(related.People.Count, related.People.All(card => card.ImagePending),
                    Volatile.Read(ref server.PersonImageRequestCount), Volatile.Read(ref server.GatedPortraitRequestCount)));
                var people = Get<ShelfStrip>(page, "MediaPeople");
                people.StartBringIntoView();
                await LayoutAsync(page);
                // 缩窗再刷新后可视树里还留着回收池的旧卡。逐项核对当前索引，并翻到末尾覆盖所有头像。
                var portraits = Get<ItemsRepeater>(people, "Repeater");
                var checkedIndices = new HashSet<int>();
                foreach (var target in new[] { 0, related.People.Count / 2, related.People.Count - 1 })
                {
                    people.FocusOn(target);
                    await UntilAsync(() => people.PendingFocus < 0 && Math.Abs(people.Offset - people.Requested) <= 1
                        && portraits.TryGetElement(target) is not null);
                    await LayoutAsync(people);
                    var animated = false;
                    for (var index = 0; index < related.People.Count; index++)
                    {
                        if (portraits.TryGetElement(index) is not { } tile) continue;
                        var shimmer = Descendants(tile).OfType<Shimmer>().Single(item => item.Name == "RelatedArtworkShimmer");
                        Require(shimmer.IsActive, $"演员 {index} 的头像仍在加载，封面没有起流光");
                        animated |= ElementCompositionPreview.GetElementChildVisual(shimmer) is SpriteVisual;
                        checkedIndices.Add(index);
                    }
                    Require(animated, $"定位演员 {target} 后没有流光画面");
                }
                Require(checkedIndices.Count == related.People.Count, $"头像流光只验证了 {checkedIndices.Count} 张");
                await SaveProbeScreenAsync("mp-subscription-portraits-loading-screen.png");
            }
            finally
            {
                portraitGate.TrySetResult(true);
                server.ImageGate = null;
                server.ImageGateUrl = "";
            }
            await UntilAsync(() => related.People.All(card => !card.ImagePending));
            await LayoutAsync(page);
            Require(Descendants(Get<ShelfStrip>(page, "MediaPeople")).OfType<Shimmer>()
                    .Where(shimmer => shimmer.Name == "RelatedArtworkShimmer").All(shimmer => !shimmer.IsActive),
                "头像到达后演员卡片的流光没有停");
            await SaveProbeScreenAsync("mp-subscription-portraits-ready-screen.png");
            var watch = Get<Microsoft.UI.Dispatching.DispatcherQueueTimer>(page, "_appearanceSystemTimer");
            Require(watch.IsRunning, "订阅页重新挂载后未恢复外观检查");
            page.Release();
            Require(!watch.IsRunning && Get<object?>(page, "_appearanceSystemTimer") is null, "订阅页离开后保留外观计时器");
        }
        finally
        {
            detailGate.TrySetCanceled();
            try { await File.WriteAllLinesAsync(Path.Combine(_options.Paths.LogDirectory, "mp-subscription-related-layout.txt"), relatedReadings); }
            finally { RemoveProbePage(page, restoreWindow: true); }
        }
    }

    // 外层滚到该段之后，横向虚拟化仍可能只实现了首卡。按当前索引和命令取样，忽略回收池。
    private async Task<Button> MeasureSubscriptionShelfAsync(ScrollViewer scroll, ShelfStrip strip,
        IReadOnlyList<MoviePilotRelatedCard> cards, double innerWidth, List<string> readings)
    {
        var scroller = Descendants(strip).OfType<ScrollView>().Single();
        var repeater = Get<ItemsRepeater>(strip, "Repeater");
        var area = Bounds(strip, (UIElement)scroll.Content);
        // 已经完整可见的带不动，其余只滚到最近一条边，避免连带改变后续的剧集检查。
        var offset = Math.Max(area.Bottom - scroll.ViewportHeight, Math.Min(scroll.VerticalOffset, area.Top));
        var target = Math.Clamp(offset, 0, scroll.ScrollableHeight);
        var label = $"{scroll.ActualWidth:0} 宽 {strip.Name}";
        var last = $"滚动前 y={scroll.VerticalOffset:0.0} 目标={target:0.0} 范围={area.Top:0.0}–{area.Bottom:0.0}";
        var samples = 0;
        bool Ready()
        {
            var bounds = Bounds(strip, scroll);
            var view = new SubscriptionShelfProbeEvidence(innerWidth, scroller.ViewportWidth, scroller.HorizontalOffset,
                bounds.Top, bounds.Bottom, scroll.ViewportHeight, repeater.ItemsSourceView?.Count ?? 0);
            var tiles = new List<SubscriptionShelfProbeEvidence.Tile>();
            for (var index = 0; index < view.VisibleCount && index < cards.Count && index < view.SourceCount; index++)
            {
                if (repeater.TryGetElement(index) is not Button { Name: "OpenRelatedMedia", IsLoaded: true } tile) continue;
                var art = Descendants(tile).OfType<Border>().SingleOrDefault(border => border.Name == "RelatedArtwork");
                var height = art is not null && PanelVisible(art) && PanelVisible(tile) ? art.ActualHeight : 0;
                tiles.Add(new(repeater.GetElementIndex(tile), Bounds(tile, scroller).Left, tile.ActualWidth, height,
                    ReferenceEquals(tile.Command, cards[index].OpenCommand)));
            }
            var right = tiles.Count == 0 ? 0 : tiles[^1].Left + tiles[^1].Width;
            last = $"采样 {++samples} y={scroll.VerticalOffset:0.0}/{scroll.ScrollableHeight:0.0} 目标={target:0.0} "
                + $"横向范围={scroller.ExtentWidth:0.0} 末卡右沿={right:0.0} 数据={cards.Count} {view} {string.Join("、", tiles)}";
            if (samples == 1) readings.Add($"{label} {last}");
            return Math.Abs(scroll.VerticalOffset - target) <= 1
                && cards.Count == SubscriptionShelfProbeEvidence.FixtureCount && view.Ready(tiles);
        }

        try
        {
            await ScrollProbeAsync(scroll, target);
            await UntilAsync(Ready);
            await WaitForDiagnosticsFrameAsync();
            Require(Ready(), "下一帧货架布局或绑定发生变化");
            readings.Add($"{label} 已排满 {last}");
            return repeater.TryGetElement(0) as Button
                ?? throw new InvalidOperationException($"{strip.Name} 的首张长标题卡片没有实现");
        }
        catch (Exception error)
        {
            var message = $"{label} 卡片没有排满卡身或绑定未就绪，{last}";
            readings.Add(message);
            try { await SaveReturnFrameAsync(scroll, $"mp-subscription-related-{scroll.ActualWidth:0}-{strip.Name}-failed.png"); }
            catch (Exception capture) { readings.Add($"失败后取帧异常 {capture.GetType().Name}"); }
            throw new InvalidOperationException(message, error);
        }
    }

    /// <summary>
    /// 流光就绪判据：十二张封面都在等，且生产图片服务的每一路在飞请求都已被夹具扣住。
    /// 生产并发上限是四路（2026-12-10 实测），不能要求十二路同时在飞 —— 那是一条永远等不到的判据。
    /// </summary>
    private static bool PortraitProbeReady(int count, bool allPending, int requests, int gated) =>
        count == 12 && allPending && requests is >= 1 and <= 12 && requests == gated;

    /// <summary>
    /// 电影订阅详情（用户令 2026-10-12：「删掉红框框出来的地方，还有上方那条什么都没有、纯占位置的」）。
    /// 电影没有季：正文那张季卡整块跟着收起，屏上不再留一条空底；原先给电影留的独立「入库与缺集」面板
    /// 整块删除，页面上不再有第二个落点。入库情况仍由头部徽标交代 —— 所以文件统计本身还要照读。
    /// </summary>
    private async Task MoviePilotMovieSubscriptionDetailAsync()
    {
        using var server = new SubscriptionProbeServer { Related = true };
        server.Poster = await FixtureImageAsync();
        var (_, service) = SubscriptionService(server);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => !item.IsSeries);
        var page = new MoviePilotSubscriptionPage();
        _root.Children.Add(page);
        // 这一条不接播放范围：只看版式与入库徽标，不碰 Emby 条目匹配，更不起播。
        page.Attach(new(service, subscription));
        try
        {
            var vm = page.ViewModel;
            await UntilAsync(() => vm.IsReady && page.MediaViewModel.Detail is not null);
            // 季视图的显隐是详情读完之后才发的通知（IsReady 先立起来），等它真的落下来再读版面。
            await UntilAsync(() => Get<StackPanel>(page, "SeasonPanel").Visibility == Visibility.Collapsed);
            // 1136 的正文约 944，正好能展示旧版资料卡限宽 520 留下的空位。
            foreach (var width in new[] { 1136, 760, 520, 503, 504, 505, 360, 1420 })
            {
                ResizeProbeClient(width, 1000);
                await UntilAsync(() => Math.Abs(page.ActualWidth - width) < 2);
                Get<ScrollViewer>(page, "DetailScroll").ChangeView(null, 0, null, true);
                await LayoutAsync(page);

                // ① 季卡：电影没有季，整块收起 —— 既不画空底，也不再占位置（用户说的就是「纯占位置的」那一条）。
                //    高度按季视图自己的读数算：收起的子树不参与布局，量到 0 才算真的没占。
                Require(Get<StackPanel>(page, "SeasonPanel").Visibility == Visibility.Collapsed, "电影页那条空的季面板没有收起");
                var seasonsView = Get<MoviePilotMediaSeasonsView>(page, "MediaSeasons");
                Require(seasonsView.ActualHeight == 0, $"电影页上的季视图仍占着 {seasonsView.ActualHeight:0.0} 的位置");

                // ② 红框那块独立面板：整块删除，标题与控件都不该再出现在页面上。
                Require(!Descendants(page).OfType<TextBlock>().Any(text => text.Text == "入库与缺集"), "电影页上还立着独立的「入库与缺集」面板");
                Require(Descendants(page).OfType<FrameworkElement>().All(element => element.Name is not ("SubscriptionFilesPanel" or "FilesHeading"
                    or "MovieEpisodeStatistics" or "MovieEpisodeFilter")), "电影页上还留着入库面板的控件");

                // ③ 入库情况改由头部徽标交代，所以文件统计本身还要读：徽标有结论、摘要不是失败文案。
                Require(Get<Border>(page, "LibraryBadge").Visibility == Visibility.Visible && vm.LibraryBadge == "已入库",
                    "头部入库徽标没有按电影的文件统计显示：" + vm.LibraryBadge);
                Require(vm.FileSummary == "电影已入库" && vm.Episodes.Count == 1, "电影的文件统计没有读回来：" + vm.FileSummary);

                // ④ 这一页正是用户圈出「订阅规则」那块卡的那一页（用户令 2026-10-12）：整块删掉之后，
                //    页面上不该再有那块标题、规则列表或那句「沿用 MoviePilot 当前配置」的说明。
                Require(!Descendants(page).OfType<TextBlock>().Any(text => text.Text == "订阅规则"
                    || text.Text.Contains("沿用 MoviePilot 当前配置", StringComparison.Ordinal)),
                    "电影页上还立着「订阅规则」板块");
                Require(Descendants(page).OfType<FrameworkElement>().All(element => element.Name is not ("RulePanel" or "SubscriptionRules")),
                    "电影页上还留着「订阅规则」的控件");

                // ⑤ 没有片源就不给播放入口（用户令 2026-10-12：「没有片源时隐藏在线播放按钮」）：这一条
                //    故意不接播放范围，也就没有可播放条目 —— 那颗键该收着。接上范围、真的匹配到条目的那一半
                //    在 MoviePilotSubscriptionDetailAsync 里钉（那里断言它是 Visible）。
                Require(Get<Button>(page, "PlayMediaLibraryItem").Visibility == Visibility.Collapsed,
                    "没有可播放片源，「播放已入库」却立着");
                await UntilAsync(() => page.MediaViewModel.People.Count > 0 && page.MediaViewModel.Recommendations.Count > 0);
                await LayoutAsync(page);
                var movieFacts = Get<Border>(page, "HeroFacts");
                var movieFactsPosition = movieFacts.TransformToVisual(page).TransformPoint(default);
                var movieFactsBottom = movieFactsPosition.Y + movieFacts.ActualHeight;
                var movieBodyFlow = Get<StackPanel>(page, "BodyFlow");
                foreach (var panelName in new[] { "PeoplePanel", "RecommendationsPanel", "SimilarPanel" })
                {
                    var relatedPanel = Get<StackPanel>(page, panelName);
                    var position = relatedPanel.TransformToVisual(page).TransformPoint(default);
                    var overlaps = page.MediaViewModel.WideLayout
                        ? position.X + relatedPanel.ActualWidth > movieFactsPosition.X + 0.5
                        : position.Y < movieFactsBottom;
                    Require(!overlaps && Math.Abs(relatedPanel.ActualWidth - movieBodyFlow.ActualWidth) < 1,
                        $"电影 {panelName} 应填满正文左列且不重叠：顶 {position.Y:0.0}、资料底 {movieFactsBottom:0.0}、宽 {relatedPanel.ActualWidth:0.0}/{movieBodyFlow.ActualWidth:0.0}");
                }
                RequireSubscriptionBodyLayout(page, false);
                if (width is 503 or 504 or 505)
                {
                    await SaveProbeScreenAsync($"mp-movie-header-{width}-screen.png");
                    continue;
                }
                await SaveSettledFrameAsync(page, $"mp-movie-subscription-detail-{width}.png");
                await SaveProbeScreenAsync($"mp-movie-overlap-{width}-screen.png");
                if (width == 360 && new Windows.UI.ViewManagement.UISettings().TextScaleFactor == 1)
                {
                    var icon = Get<FontIcon>(page, "SubscribeHeart");
                    var action = Get<Button>(page, "ChooseSubscribeSeasons");
                    Require(Get<TextBlock>(page, "SubscribeText") is { Visibility: Visibility.Visible, Text: "取消订阅", IsTextTrimmed: false }
                        && icon.Foreground is SolidColorBrush heart && action.Foreground is SolidColorBrush ink && heart.Color == ink.Color,
                        "窄窗电影只有低反差红心，未明示取消订阅");
                }
                if (width is 1136 or 360)
                    await CheckSubscriptionMenuAnchorAsync(Get<Button>(page, "MoreActions"), $"mp-detail-menu-{width}-screen.png");
            }

            // ⑥ 「更多」菜单在电影上的那一份：摊平的一层里没有「文件统计」（电影没有季折叠栏可滚），也没有
            //    「媒体详情」（这一页本来就是媒体详情，它原先与「文件统计」同去一处，用户令 2026-10-12
            //    「去掉重复的选项」把这一对合成落点准确的「文件统计」）。
            var movieMenu = page.BuildMoreMenu();
            var movieLabels = movieMenu.Items.OfType<MenuFlyoutItemBase>().Select(item => item switch
                { MenuFlyoutItem text => text.Text, MenuFlyoutSubItem sub => sub.Text, _ => "（分隔线）" }).ToArray();
            Require(movieLabels.SequenceEqual(new[] { "暂停订阅", "重置订阅", "编辑", "搜索", "刷新", "（分隔线）", "取消订阅" }),
                "电影页「更多」菜单里的项不对：" + string.Join("、", movieLabels));
        }
        finally { RemoveProbePage(page, restoreWindow: true); }
    }

    private async Task MoviePilotSubscriptionIdentityAsync()
    {
        using var server = new SubscriptionProbeServer();
        var (settings, service) = SubscriptionService(server);
        var vm = new MoviePilotSubscriptionsViewModel();
        vm.Attach(service);
        await vm.ReloadAsync();
        var card = vm.Movies[0];
        var confirm = Pending<bool>();
        vm.UseConfirm((_, _, _) => confirm.Task);
        var changing = vm.ManageAsync(card, MoviePilotSubscriptionAction.Delete);
        settings.MoviePilot.Username = "another-user";
        confirm.SetResult(true);
        await changing;
        Require(server.Writes.Count == 0, "切账号后旧确认仍发送写请求");
        await vm.ReloadAsync();
        Require(!vm.Owns(card), "切账号重载后沿用旧卡片");
        var late = server.HoldList();
        var loading = vm.ReloadAsync();
        vm.Cancel();
        late.SetResult(server.ListReply());
        await loading;
        Require(vm.Movies.Count == 0 && !vm.CanManage, "离页后迟到请求复活列表");
    }

    /// <summary>
    /// 订阅板块的显隐判据（2026-10-08「开应用／返回主页会闪一下空板块」）：把列表那一趟扣在手里，读「数据还没
    /// 回来」和「数据回来了」两头。判据是 <see cref="MoviePilotSubscriptionsViewModel.Visible"/>，不掺时序：
    /// 假传输同步完成与否都不影响结论。
    /// <para>
    /// 2026-10-20 起同一条用例还量「整排收起时屏上那两档」：读取途中必须是转圈，空态只留给读完了确实没有
    /// （<see cref="MoviePilotSubscriptionsViewModel.LoadingVisibility"/> /
    /// <see cref="MoviePilotSubscriptionsViewModel.EmptyStateVisibility"/>）。两者互斥，也都不许在整排立着时出现。
    /// </para>
    /// </summary>
    private async Task SubscriptionSectionVisibilityAsync(SubscriptionProbeServer server)
    {
        var (_, service) = SubscriptionService(server);
        var vm = new MoviePilotSubscriptionsViewModel();

        // 1. MoviePilot 开着、卡片一张都没有：整块收着。从前这里就是 Visible —— Attach 一上来凭 Enabled 把
        //    空板块摆上屏，正是开应用／返回主页看到的那一帧。这一拍还没开始读，所以屏上该是空态、不是转圈。
        vm.Attach(service);
        Require(vm.Visible == Visibility.Collapsed, "一条订阅也没有，空板块却要立起来（开应用／返回主页会闪一下）");
        Require(!vm.Loading && vm.LoadingVisibility == Visibility.Collapsed && vm.EmptyStateVisibility == Visibility.Visible,
            "还没开始读的时候屏上不是空态（转圈／空态两档对不上）");

        // 2. **列表还扣在手里**（真实的开应用那一拍）：整块仍须收着，等数据真回来才和内容一起出现。
        var gate = server.HoldList();
        var loading = vm.ReloadAsync();
        Require(vm.Visible == Visibility.Collapsed, "列表还扣在手里，板块就已经立起来了");
        // 读取途中是转圈那一档：从前这一拍屏上写的是「暂无电影订阅。」，几秒后卡片冒出来把它顶掉。
        Require(vm.Loading && vm.LoadingVisibility == Visibility.Visible,
            "列表还扣在手里，屏上没有转圈");
        Require(vm.EmptyStateVisibility == Visibility.Collapsed, "列表还扣在手里，空态就先把话说死了");
        gate.SetResult(server.ListReply());
        await loading;
        Require(vm.Movies.Count == 3 && vm.Visible == Visibility.Visible, "订阅读回来了，板块却没有立起来");
        Require(!vm.Loading && vm.LoadingVisibility == Visibility.Collapsed && vm.EmptyStateVisibility == Visibility.Collapsed,
            "内容回来了，转圈或空态还留在屏上");

        // 3. 一条订阅都没有的账号：读完了也不该出现这块（从前只看「开着 MoviePilot」就会摆出来）。
        var empty = server.HoldList();
        var reloading = vm.ReloadAsync();
        empty.SetResult(Json(new { success = true, data = Array.Empty<object>() }));
        await reloading;
        Require(vm.Movies.Count == 0 && vm.Series.Count == 0 && vm.Visible == Visibility.Collapsed,
            "一条订阅都没有，空板块还是立着");
        // 读完了确实一条也没有 —— 这时候才轮到空态说话，转圈必须停。
        Require(!vm.Loading && vm.LoadingVisibility == Visibility.Collapsed && vm.EmptyStateVisibility == Visibility.Visible,
            "读完了确实没有订阅，屏上却不是空态");

        server.PendingList = null;
        vm.Cancel();
    }

    /// <summary>
    /// 日本动画订阅详情上的那颗「搜索AniBT」：只验显示条件、点击接线与宽度布局，不打开第二个窗口，
    /// 也不请求 AniBT —— 外壳那一头由回调捕获，只读地去核对交出去的是订阅标题。
    /// </summary>
    private async Task MoviePilotAnimeSubscriptionDetailAsync()
    {
        using var server = new SubscriptionProbeServer { Anime = true };
        server.Poster = await FixtureImageAsync();
        var (_, service) = SubscriptionService(server);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
        AniBtSearchQuery? query = null;
        var page = new MoviePilotSubscriptionPage();
        _root.Children.Add(page);
        page.Attach(new(service, subscription, SearchAniBt: value => query = value));
        try
        {
            await UntilAsync(() => page.ViewModel.IsReady && page.MediaViewModel.IsReady);
            await UntilAsync(() => page.MediaViewModel.AniBtVisibility == Visibility.Visible);
            foreach (var width in new[] { 1420, 760 })
            {
                await LayoutAtWindowSizeAsync(page, width, 1000);
                var button = Get<Button>(page, "SearchAniBt");
                Require(button.Visibility == Visibility.Visible && button.IsEnabled && Equals(button.Content, "搜索AniBT"),
                    "日本动画订阅没有显示可用的「搜索AniBT」");
                await SaveSettledFrameAsync(page, $"mp-subscription-anibt-{width}.png");
            }
            InvokeSubscriptionButton(Get<Button>(page, "SearchAniBt"));
            Require(query == new AniBtSearchQuery("漫长的旅途", null),
                "AniBT 按钮没有把订阅标题交给搜索：" + query);
        }
        finally { RemoveProbePage(page, restoreWindow: true); }
    }

    private async Task CheckSubscriptionOverviewAsync(MoviePilotSubscriptionPage page,
        SubscriptionProbeServer server, string shortOverview, List<string> relatedReadings)
    {
        var overview = Get<TextBlock>(page, "HeroOverviewText");
        var toggle = Get<HyperlinkButton>(page, "HeroOverviewReadMore");
        var panel = Get<StackPanel>(page, "HeroOverview");
        var actions = Get<WrapRow>(page, "DetailActions");
        var media = page.MediaViewModel;
        void RequireActionGap()
        {
            var gap = Bounds(panel, page).Top - Bounds(actions, page).Bottom;
            Require(Math.Abs(gap - Get<StackPanel>(page, "BodyPrimary").Spacing) < 1, $"剧情说明没有紧跟在操作下方，间距 {gap:0.#} DIP");
        }
        try
        {
            // 2026-12-21 沉浸模式退役：订阅详情只剩商店版式 —— 长剧情两行省略、原生全文提示，没有「阅读更多」。
            await LayoutAsync(page);
            await UntilAsync(() => Volatile.Read(ref server.PersonImageRequestCount) == 12);
            await UntilAsync(() => media.People.All(card => !card.ImagePending));
            var tip = ToolTipService.GetToolTip(overview) as ToolTip
                ?? throw new InvalidOperationException("剧情控件没有原生全文提示");
            Require(overview.Text == server.SeriesOverview && overview.IsTextTrimmed && overview.MaxLines == 2
                && overview.TextTrimming == TextTrimming.CharacterEllipsis && toggle.Visibility == Visibility.Collapsed
                && tip is { Visibility: Visibility.Visible, Content: TextBlock full }
                && full.Text == overview.Text && full.TextWrapping == TextWrapping.Wrap, "商店版式长剧情没有两行省略及全文提示");
            RequireActionGap();
            await SaveProbeScreenAsync("mp-subscription-overview-store-screen.png");

            var groups = new[] { media.People, media.Recommendations, media.Similar };
            var previous = new MoviePilotRelatedCard?[groups.Length];
            async Task WaitForGroupsAsync(string stage)
            {
                bool Fresh(int index) => SubscriptionShelfProbeEvidence.Fresh(groups[index], previous[index]);
                var indices = Enumerable.Range(0, groups.Length);
                try { await UntilAsync(() => indices.All(Fresh)); }
                finally
                {
                    relatedReadings.Add($"{stage} 演员、推荐、相似的数量与首项更新 "
                        + string.Join("、", indices.Select(i => $"{groups[i].Count}/{Fresh(i)}")));
                }
            }
            await WaitForGroupsAsync("刷新前");
            for (var i = 0; i < groups.Length; i++) previous[i] = groups[i][0];
            server.SeriesOverview = shortOverview;
            await media.ReloadAsync();
            await WaitForGroupsAsync("刷新后");
            await LayoutAsync(page);
            Require(overview.Text == shortOverview && !overview.IsTextTrimmed && toggle.Visibility == Visibility.Collapsed,
                "刷新到短剧情后仍显示阅读更多");
            Require(!overview.IsTextTrimmed && tip.Visibility == Visibility.Collapsed && toggle.Visibility == Visibility.Collapsed,
                "商店版式短剧情仍显示全文入口");
        }
        finally
        {
            server.SeriesOverview = shortOverview;
        }
    }

    private static void InvokeSubscriptionButton(Button button)
    {
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    private async Task SeasonTrailingPlayAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var image = await FixtureImageAsync();
        var season = Season("a");
        season.Name = "第一季";
        season.ImageTags["Primary"] = "fixture";
        var episode = Episode("a");
        episode.ImageTags["Primary"] = "fixture";
        episode.ParentIndexNumber = 1;
        episode.Name = "新的旅程";
        episode.Overview = "一次突如其来的重逢，让熟悉的生活有了新的方向。";
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(image) });
            if (path.EndsWith("/Items/a", StringComparison.Ordinal)) return Task.FromResult(Json(season));
            if (path.EndsWith("/Episodes", StringComparison.Ordinal)) return Task.FromResult(Json(new { Items = new[] { episode } }));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        var played = new List<EmbyItem>();
        IReadOnlyList<EmbyItem>? siblings = null;
        fixture.Actions.CapturePlay = (item, episodes) => { played.Add(item); siblings = episodes; };
        var frame = AddProbeFrame();
        frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, season));
        try
        {
            var page = (DetailPage)frame.Content;
            await UntilAsync(() => page.IsReady);
            foreach (var width in new[] { 1240, 760 })
            {
                await LayoutAtWindowSizeAsync(page, width, 1000);
                var list = Get<ItemsRepeater>(page, "EpisodeList");
                var container = (FrameworkElement)list.GetOrCreateElement(0);
                container.StartBringIntoView();
                await LayoutAsync(page);
                var row = Descendants(container).OfType<EpisodeRow>().Single();
                var play = Get<Button>(row, "TrailingPlay");
                var picture = Get<Border>(row, "Art");
                Require(row.ShowTrailingPlay && play.Visibility == Visibility.Visible && play.Content is FontIcon, "季页面没有显示右侧播放图标");
                Require(play.TransformToVisual(row).TransformPoint(default).X >= picture.ActualWidth + 10, "季页面播放图标位置错误");
                await UntilAsync(() => row.Card?.Poster is not null);
                await SaveSettledFrameAsync(page, $"season-trailing-play-{width}.png");
                var opened = fixture.Actions.Opened;
                InvokeSubscriptionButton(play);
                Require(played.LastOrDefault()?.Id == episode.Id && siblings?.Any(item => item.Id == episode.Id) == true, "季页面播放图标没有携带正确的集和剧集列表");
                Require(fixture.Actions.Opened == opened, "播放图标同时触发行打开");
            }
        }
        finally { RemoveProbeFrame(frame); ResizeInspect(1420, 980); }
    }

    private static (AppSettings Settings, MoviePilotService Service) SubscriptionService(SubscriptionProbeServer server)
    {
        var settings = new AppSettings();
        settings.MoviePilot.Enabled = true; settings.MoviePilot.Url = "https://moviepilot.invalid:3001";
        settings.MoviePilot.Username = "fixture";
        var credentials = new MoviePilotCredentials(PassthroughSecretProtector.Instance);
        credentials.SetPassword(settings.MoviePilot, "fixture-password");
        return (settings, new MoviePilotService(new MoviePilotClient(server), credentials, settings));
    }

    private sealed class SubscriptionProbeServer : HttpMessageHandler
    {
        internal Dictionary<int, JsonObject> Items { get; } = Enumerable.Range(1, 5).ToDictionary(id => id, id => new JsonObject
        {
            ["id"] = id,
            ["name"] = id < 4 ? new[] { "星际远航", "夏日来信", "海岸线" }[id - 1] : "漫长的旅途",
            ["year"] = "2026",
            ["type"] = id < 4 ? "电影" : "电视剧",
            ["season"] = id < 4 ? null : id - 3,
            ["media_source"] = "themoviedb",
            ["media_id"] = id.ToString(),
            ["state"] = "R",
            ["poster"] = "https://poster.invalid/" + id + ".png",
            ["backdrop"] = "https://poster.invalid/backdrop-" + id + ".png",
            ["vote"] = 8.5,
            ["total_episode"] = id < 4 ? 0 : 4,
            ["lack_episode"] = 2,
            ["start_episode"] = 1,
            ["description"] = "一段关于相遇、离别与重逢的故事。订阅详情可查看媒体简介、管理订阅，并核对每集的入库情况。",
            ["sites"] = new JsonArray(8),
            ["keyword"] = "星际远航",
            ["quality"] = "BluRay",
            ["resolution"] = "1080p",
            ["downloader"] = "qbittorrent",
            ["save_path"] = "/媒体库/电视剧",
            ["search_interval"] = 6,
            ["username"] = "fixture",
            ["date"] = "2026-07-26T10:00:00",
            ["last_update"] = "2026-07-27T11:30:00",
            ["last_search"] = "2026-07-27T11:30:00",
            ["include"] = ""
        });
        internal List<string> Writes { get; } = [];
        internal List<JsonObject> WriteBodies { get; } = [];
        /// <summary>关键词语义资源搜索（<c>search/title</c>）收到的请求路径：跨页跳来有没有真搜看这里。</summary>
        internal List<string> KeywordSearches { get; } = [];
        internal List<string> MediaSearches { get; } = [];
        /// <summary>字幕搜索（<c>search/subtitle/media</c>）收到的请求路径，用来核对站点参数。</summary>
        internal List<string> SubtitleSearches { get; } = [];
        internal List<string> SiteCatalogueReads { get; } = [];
        internal TaskCompletionSource<HttpResponseMessage>? PendingGroup { get; set; }
        internal bool ManyPickerGroups { get; set; }
        internal TaskCompletionSource<HttpResponseMessage>? PendingExists { get; set; }
        internal bool FailSubscriptionCreate { get; set; }
        internal bool FailExists { get; set; }
        internal bool UncertainNextWrite { get; set; }
        internal string? FailedImageUrl { get; set; }
        internal List<string> ImageRequests { get; } = [];

        /// <summary>
        /// 演职员／相关推荐／相似作品这三段要不要给内容。默认关（返回空数组，那三段在页上收起）—— 只有
        /// 订阅详情那一条用例打开它：这三段正是「下方那几段的板底与货架带」要量的东西，而别的用例的断言
        /// 与截图都不看它们，凭空多三段只会让那些用例的版面跟着变。
        /// </summary>
        internal bool Related { get; set; }
        internal string SeriesOverview { get; set; } = "一段关于相遇、离别与重逢的故事。";
        internal string[] SeriesCompanies { get; set; } = ["Passione", "KADOKAWA", "Docomo Anime Store", "AT-X", "D-techno", "Crunchyroll", "armabianca", "BS11", "Kansai Television"];

        /// <summary>把电视剧那份媒体详情标成动画；只有「日本动画订阅的 AniBT 入口」那一条打开。</summary>
        internal bool Anime { get; set; }
        internal bool CompactEpisodes { get; set; }

        internal byte[] Poster { get; set; } = [];
        internal string? PopularPosterUrl { get; set; }
        internal int PopularReads { get; private set; }
        internal (string? Type, string? Sort, string? Genre, string? Rating) PopularQuery { get; private set; }
        internal Dictionary<string, byte[]> ImageReplies { get; } = [];
        internal bool SubscriberAvatars { get; set; }
        internal TaskCompletionSource<HttpResponseMessage>? PendingList { get; set; }
        internal TaskCompletionSource<HttpResponseMessage> HoldList() => PendingList = Pending<HttpResponseMessage>();
        internal HttpResponseMessage ListReply() => Json(new { success = true, data = Items.Values.ToArray() });
        internal int SubscriptionReads { get; private set; }
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ActivityReply { get; set; }

        /// <summary>把电视剧媒体详情那一趟扣在手里，用来读「首次读取中的加载动画」。</summary>
        internal TaskCompletionSource<bool>? DetailGate { get; set; }

        /// <summary>
        /// 把含 <see cref="ImageGateUrl"/> 的封面图扣在手里，用来读「相关卡片取图时的流光」。
        /// 不设时所有图照常立即回来；探针只在演员那一段打开它，并在断言后必然放行。
        /// </summary>
        internal TaskCompletionSource<bool>? ImageGate { get; set; }
        internal string ImageGateUrl { get; set; } = "";
        internal string PersonImagePath { get; set; } = "/person-";
        internal int PersonImageRequestCount;
        internal int GatedPortraitRequestCount;
        internal string DetailFailure { get; set; } = "";
        internal bool FailSubscriptionRead { get; set; }
        internal bool FailHistoryRead { get; set; }
        internal Func<HttpRequestMessage, HttpResponseMessage>? HistoryRead { get; init; }
        internal string? SeriesHistoryName { get; init; }
        private bool _historyReadFailed;
        internal bool FailStatistics { get; set; }
        internal bool NoLibrary { get; set; }
        internal bool MovieDownloaded { get; set; }
        internal bool EmptyStatistics { get; set; }
        internal bool ThirdInLibrary { get; set; }
        internal string SeriesTitle { get; set; } = "漫长的旅途";
        private int _requests;
        internal int RequestCount => Volatile.Read(ref _requests);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            Require(request.RequestUri!.Host == "moviepilot.invalid", "订阅探针拒绝真实网络");
            var path = request.RequestUri.AbsolutePath;
            if (path == "/api/v1/system/cache/image")
            {
                var url = Query(request, "url") ?? "";
                ImageRequests.Add(url);
                if (url.Contains(PersonImagePath, StringComparison.Ordinal))
                    Interlocked.Increment(ref PersonImageRequestCount);
                if (ImageGate is { } gate && url.Contains(ImageGateUrl, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref GatedPortraitRequestCount);
                    await gate.Task;
                }
                return new(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(url == FailedImageUrl ? []
                    : ImageReplies.TryGetValue(url, out var reply) ? reply : Poster)
                };
            }
            if (path.EndsWith("login/access-token", StringComparison.Ordinal)) return Json(new { access_token = "fixture-token", super_user = true });
            if (path == "/api/v1/user/") return Json(new[]
            {
                new { name = "fixture", avatar = SubscriberAvatars ? "data:image/png;base64," + Convert.ToBase64String(Poster) : "" },
                new { name = "second-user", avatar = "" }
            });
            if (path.EndsWith("dashboard/system", StringComparison.Ordinal)) return Json(new { version = "fixture" });
            if (path == "/api/v1/subscribe/popular" && PopularPosterUrl is { } posterUrl)
            {
                PopularQuery = (Query(request, "stype"), Query(request, "sort_type"), Query(request, "genre_id"), Query(request, "min_rating"));
                PopularReads++;
                var type = PopularQuery.Type == "电视剧" ? "电视剧" : "电影";
                return Json(new[] { new { title = $"热门{type}夹具", type, media_source = "themoviedb", media_id = "42", poster_path = posterUrl } });
            }
            if (request.Method == HttpMethod.Get && path.StartsWith("/api/v1/subscribe/history/", StringComparison.Ordinal))
            {
                if (HistoryRead is { } read) return read(request);
                if (FailHistoryRead)
                {
                    _historyReadFailed = true;
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }
                // 侧栏夹具在失败重试后进入空态，热门订阅夹具直接读取电影历史记录。
                object[] records = [];
                if (!_historyReadFailed && path == "/api/v1/subscribe/history/" + Uri.EscapeDataString("电影"))
                    records = [new { id = 42, name = "星际远航", type = "电影", media_source = "themoviedb", media_id = "42" }];
                if (!_historyReadFailed && SeriesHistoryName is { } name && path == "/api/v1/subscribe/history/" + Uri.EscapeDataString("电视剧"))
                    records = [new { id = 777, name, type = "电视剧", year = 2026, season = 0, media_source = "themoviedb", media_id = "42" }];
                var history = Json(records);
                history.Headers.Add("X-Total-Count", records.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
                return history;
            }
            // 资源搜索先问进度流：探针不支持 SSE，回 404 让客户端退回普通 GET（与其它资源探针一致）。
            if (path.EndsWith("/stream", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (path == "/api/v1/site/rss") return Json(new[] { new { id = 8, name = "站点八", is_active = true } });
            // 站点目录：详情页的站点表（按类型与不限类型两种路径）都读这一份。
            if (path == "/api/v1/site/" || path.StartsWith("/api/v1/site/media/", StringComparison.Ordinal))
            {
                SiteCatalogueReads.Add(path);
                return Json(new[]
                {
                    new { id = 1, name = "站点甲", is_active = true },
                    new { id = 2, name = "站点乙", is_active = true },
                    new { id = 3, name = "已停用站点", is_active = false }
                });
            }
            // 关键词资源（搜索页「MoviePilot 资源」那一格）：只记录请求，回一条能解析的卡片。
            if (path == "/api/v1/search/title" || path.StartsWith("/api/v1/search/media/", StringComparison.Ordinal))
            {
                var searches = path == "/api/v1/search/title" ? KeywordSearches : MediaSearches;
                searches.Add(request.RequestUri.PathAndQuery);
                return Json(new[]
                {
                    new
                    {
                        torrent_info = new { title = "漫长的旅途 S02E02 1080p WEB-DL-GROUP", site_name = "站点乙", size = 2147483648L,
                            seeders = 12, peers = 5, description = "夹具资源", downloadvolumefactor = 0 },
                        meta_info = new { begin_season = 2, begin_episode = 2, resource_pix = "1080p" },
                        media_info = new { title = "漫长的旅途", type = "电视剧", media_source = "themoviedb", media_id = "4" }
                    }
                });
            }
            // 字幕搜索（搜索页「MoviePilot 字幕」那一格）：同样只记录请求。
            if (path.StartsWith("/api/v1/search/subtitle/media/", StringComparison.Ordinal))
            {
                SubtitleSearches.Add(request.RequestUri.PathAndQuery);
                return Json(new[]
                {
                    new { title = "第 2 集 简体中文字幕", site_name = "站点乙", language = "简中", site = 2,
                        enclosure = "https://moviepilot.invalid/subtitle/fixture", season_episode = "S02E02", description = "夹具字幕" }
                });
            }
            if (path == "/api/v1/download/clients") return Json(new[] { new { name = "qbittorrent" } });
            if (path == "/api/v1/download/paths") return Json(new[] { new { name = "电视剧", download_path = "/媒体库/电视剧", save_path = "local:/媒体库/电视剧" } });
            if (path == "/api/v1/rule/groups") return Json(new { rule_groups = Array.Empty<object>() });
            if (request.Method == HttpMethod.Get && path is "/api/v1/subscribe/4/logs" or "/api/v1/subscribe/5/logs")
            {
                var stream = new ProgressEventStream();
                stream.Send("离线订阅 · 开始搜索");
                stream.Send("离线订阅 · 匹配到 2 条资源");
                var content = new StreamContent(stream);
                content.Headers.ContentType = new("text/event-stream");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }
            if (path == "/api/v1/subscribe/4/activity" && ActivityReply is { } activity)
                return await activity(request, cancellationToken);
            if (path == "/api/v1/subscribe/4/activity")
            {
                // 按天浏览：日组带着 since/until 来，活动必须落在那一天中午，否则浏览器判「不在所选日期内」。
                // 以前这条只回固定的一天，正好落在范围外，页面上就多出一条「不支持按天浏览」的通知。
                var now = DateTimeOffset.Now;
                var date = DateTimeOffset.TryParse(Query(request, "since"), out var since) ? since.ToLocalTime().Date : now.Date;
                return Json(new
                {
                    items = new[] { new { event_id = "fixture-event", kind = "search", source = "manual", status = "completed",
                        started_at = new DateTimeOffset(date.AddHours(12), now.Offset).ToString("yyyy-MM-dd'T'HH:mm:sszzz"),
                        details_loaded = false,
                        counts = new { matched = 2 }, details = new { reason = "订阅搜索完成" } } },
                    next_cursor = (string?)null,
                    supports_date_filter = true
                });
            }
            if (path == "/api/v1/subscribe/4/activity/fixture-event") return Json(new
            {
                event_id = "fixture-event",
                kind = "search",
                source = "manual",
                status = "completed",
                details_loaded = true,
                started_at = "2026-11-09T10:00:00+08:00",
                counts = new { qualified = 2 },
                details = new { reason = "订阅搜索完成" }
            });
            if (path.EndsWith("user/current", StringComparison.Ordinal)) return Json(new { is_active = true, is_superuser = true });
            if (path.EndsWith("system/global/user", StringComparison.Ordinal)) return Json(new { AI_AGENT_ENABLE = true });
            if (path == "/api/v1/system/setting/public/DefaultTvSubscribeConfig")
                return Json(new { success = true, data = new { value = new { best_version = 0, best_version_full = 0 } } });
            if (path == "/api/v1/mediaserver/exists_remote")
                return FailExists ? new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("{\"detail\":\"fixture forbidden\"}") }
                    : PendingExists is { } exists ? await exists.Task : Json(new { success = true, data = new Dictionary<string, int[]> { ["1"] = [1] } });
            // 演职员／相关推荐／相似作品：默认空 —— 这三段只有订阅详情页会读，别的用例不必凭空多三段内容。
            // 要看这三段的用例把 Related 打开（订阅详情那一条就是这么做的）：夹具给六个人、推荐与相似各六部，
            // 每一条都带一张图（走 /system/cache/image 那张假图）。
            if (path.StartsWith("/api/v1/tmdb/credits/", StringComparison.Ordinal)) return Json(Related ? RelatedPeople() : Array.Empty<object>());
            if (path.StartsWith("/api/v1/tmdb/recommend/", StringComparison.Ordinal) || path.StartsWith("/api/v1/tmdb/similar/", StringComparison.Ordinal)) return Json(Related ? RelatedMedia() : Array.Empty<object>());
            if (path == "/api/v1/media/4" || path == "/api/v1/media/9")
            {
                if (path.EndsWith("/4", StringComparison.Ordinal) && DetailGate is { } gate) await gate.Task;
                if (DetailFailure == "missing") return Json(new { success = true, data = (object?)null });
                if (DetailFailure == "mismatch") return Json(new { title = "另一部媒体", type = "电视剧", media_source = "themoviedb", media_id = "999" });
                if (DetailFailure == "network") throw new HttpRequestException("离线夹具连接失败");
                return Json(new
                {
                    title = SeriesTitle,
                    year = "2026",
                    type = "电视剧",
                    media_source = "themoviedb",
                    media_id = path.EndsWith("/9", StringComparison.Ordinal) ? "9" : "4",
                    tmdb_id = path.EndsWith("/9", StringComparison.Ordinal) ? 9 : 4,
                    original_name = "The Long Journey",
                    status = "Returning Series",
                    first_air_date = "2026-01-01",
                    last_air_date = "2027-01-08",
                    original_language = "ja",
                    vote_average = 8.5,
                    vote_count = 1234,
                    popularity = 88.5,
                    episode_run_time = new[] { 24 },
                    number_of_seasons = 2,
                    number_of_episodes = 8,
                    networks = new[] { "富士电视台", "TOKYO MX" },
                    poster_path = "https://poster.invalid/4.png",
                    backdrop_path = "https://poster.invalid/backdrop-4.png",
                    overview = SeriesOverview,
                    tagline = "下一次相遇，在旅途的尽头。",
                    // 2026-11-17 资料卡补类型一行；非动画夹具给一个普通类型，AniBT 判定仍只认动画。
                    genres = Anime ? new[] { new { name = "动画" } } : new[] { new { name = "剧情" } },
                    production_countries = new[] { new { name = "日本" } },
                    production_companies = SeriesCompanies.Select(name => new { name }),
                    season_info = new[] { new { season_number = 1, episode_count = 4, air_date = "2026-01-01", poster_path = "https://poster.invalid/4.png" }, new { season_number = 2, episode_count = 4, air_date = "2027-01-01", poster_path = "https://poster.invalid/4.png" } }
                });
            }
            // 媒体详情另给电影那一部一份像样的回话（id 1）。订阅列表里的条目用 name，媒体详情用 title，
            // 只回订阅对象的话 MoviePilotMediaParser.ToMedia 认不出标题、整趟会被判成「身份不匹配」。
            if (path == "/api/v1/media/1") return Json(new
            {
                title = "星际远航",
                year = "2026",
                type = "电影",
                media_source = "themoviedb",
                media_id = "1",
                tmdb_id = 1,
                original_title = "Star Voyage",
                status = "Released",
                release_date = "2026-05-01",
                original_language = "en",
                vote_average = 8.5,
                vote_count = 4321,
                popularity = 66.5,
                runtime = 132,
                genres = new[] { new { name = "科幻" } },
                poster_path = "https://poster.invalid/1.png",
                backdrop_path = "https://poster.invalid/backdrop-1.png",
                overview = "一艘船、一群人，和一段没有回程的航程。",
                tagline = "出发就是答案。",
                production_countries = new[] { new { name = "美国" } },
                production_companies = new[] { new { name = "Example Pictures" } }
            });
            if (path.StartsWith("/api/v1/media/group/seasons/", StringComparison.Ordinal))
            {
                if (path.EndsWith("grp-9", StringComparison.Ordinal) && PendingGroup is { } group) return await group.Task;
                return Json(new[] { new { season_number = path.EndsWith("grp-10", StringComparison.Ordinal) ? 7 : 3, episode_count = 4, name = "分组季", air_date = "2026-01-01", poster_path = "https://poster.invalid/4.png" } });
            }
            if (request.Method != HttpMethod.Get)
            {
                Writes.Add(request.Method.Method + " " + path);
                if (path == "/api/v1/subscribe/" && request.Method == HttpMethod.Post)
                {
                    if (FailSubscriptionCreate) return Json(new { success = false, message = "模拟订阅结果未确认" });
                    var added = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
                    WriteBodies.Add((JsonObject)added.DeepClone());
                    var addedId = Items.Keys.Max() + 1;
                    added["id"] = addedId; added["state"] = "R"; Items[addedId] = added;
                    return Json(new { success = true, data = new { id = addedId } });
                }
                if (path == "/api/v1/subscribe/" && request.Method == HttpMethod.Put)
                {
                    var patch = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
                    WriteBodies.Add((JsonObject)patch.DeepClone());
                    var id = patch["id"]!.GetValue<int>();
                    foreach (var pair in patch.Where(pair => pair.Key != "id")) Items[id][pair.Key] = pair.Value?.DeepClone();
                }
                else if (request.Method == HttpMethod.Delete) Items.Remove(int.Parse(path.Split('/')[^1]));
                else if (path.Contains("/status/", StringComparison.Ordinal)) Items[int.Parse(path.Split('/')[^1])]["state"] = Query(request, "state");
                if (UncertainNextWrite) { UncertainNextWrite = false; return Json(new { accepted = true }); }
                return Json(new { success = true, data = (object?)null });
            }
            if (path == "/api/v1/subscribe/")
            {
                SubscriptionReads++;
                return FailSubscriptionRead ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    : PendingList is { } pending ? await pending.Task : ListReply();
            }
            // 剧集组那一节的两趟：组列表（media/groups）与默认排序的季列表（media/seasons，只用来算「默认」那一项
            // 的季数/集数）。两条都得排在下面那个 int.Parse 兜底之前 —— 它们的末段不是订阅编号。
            if (path.StartsWith("/api/v1/media/groups/", StringComparison.Ordinal))
            {
                object[] groups =
                [
                    new { id = "grp-9", name = "Seasons", group_count = 4, episode_count = 110 },
                    new { id = "grp-10", name = "Cours", group_count = 4, episode_count = 48 }
                ];
                if (ManyPickerGroups) groups =
                [
                    .. groups,
                    new { id = "grp-11", name = "播出顺序", group_count = 3, episode_count = 48 },
                    new { id = "grp-12", name = "制作顺序", group_count = 2, episode_count = 48 }
                ];
                return Json(groups);
            }
            if (path == "/api/v1/media/seasons") return Json(new object[]
            {
                new { season_number = 1, episode_count = 4 },
                new { season_number = 2, episode_count = 4 }
            });
            // 集播出日期走 TMDB 季集接口（订阅的文件统计不带它，见 MoviePilotEpisodeAirDates）。四条各占一种形态：
            // 已播出、已播出、还没播、没有日期 —— 屏上就该是「播出 / 播出 / 待播出 / 不显示」，搜索入口只给前两条。
            if (path.Contains("/tmdb/", StringComparison.Ordinal) && CompactEpisodes)
                return Json(Enumerable.Range(1, 8).Select(number => new { episode_number = number, air_date = "2999-11-25", name = $"第 {number} 集", overview = "", still_path = "" }).ToArray());
            if (path.Contains("/tmdb/", StringComparison.Ordinal)) return Json(new object[]
            {
                new { episode_number = 1, air_date = "2026-01-01", name = "新的开始", overview = "一场意外的重逢，让旅途有了新的方向。", still_path = "https://poster.invalid/episode-1.png" },
                new { episode_number = 2, air_date = "2026-01-08", name = "重逢", overview = "熟悉的城市里，故事才刚刚开始。", still_path = "https://poster.invalid/episode-2.png" },
                new { episode_number = 3, air_date = "2999-01-01", name = "远方", overview = "", still_path = "https://poster.invalid/episode-3.png" },
                new { episode_number = 4, air_date = "", name = "归途", overview = "", still_path = "https://poster.invalid/episode-4.png" }
            });
            var itemId = int.Parse(path.Split('/')[^1]);
            if (!Items.TryGetValue(itemId, out var item)) return new(HttpStatusCode.NotFound);
            if (path.Contains("/files/", StringComparison.Ordinal) && FailStatistics)
                return Json(new { subscribe = (object?)null, episodes = new { } });
            if (path.Contains("/files/", StringComparison.Ordinal) && EmptyStatistics)
                return Json(new { subscribe = item, episodes = new { } });
            if (path.Contains("/files/", StringComparison.Ordinal) && CompactEpisodes)
                return Json(new
                {
                    success = true,
                    data = new
                    {
                        subscribe = item,
                        episodes = Enumerable.Range(1, 8).ToDictionary(
                    number => number.ToString(), number => new { title = $"第 {number} 集", description = "", backdrop = "", library = Array.Empty<object>(), download = Array.Empty<object>() })
                    }
                });
            // 文件统计：电视剧按集号给三条（已入库 / 已下载待入库 / 缺集）；电影按真实回话只给零号那一条
            //（见 MoviePilotSubscriptionFiles.Parse —— 电影的非零号条目一律跳过）。电影这一条给入库文件，
            // 好让入库徽标有结论可读。
            if (path.Contains("/files/", StringComparison.Ordinal)) return Json(new
            {
                success = true,
                data = new
                {
                    subscribe = item,
                    episodes = item["type"]!.GetValue<string>() == "电影"
                        ? new Dictionary<string, object>
                        {
                            ["0"] = new
                            {
                                title = item["name"]!.GetValue<string>(),
                                description = "",
                                backdrop = "https://poster.invalid/backdrop-1.png",
                                library = NoLibrary ? [] : new[] { new { file_path = "/媒体库/电影/星际远航.mkv" } },
                                download = MovieDownloaded ? new[] { new { file_path = "/下载/星际远航.mkv" } } : []
                            }
                        }
                        : new Dictionary<string, object>
                        {
                            ["1"] = new { title = "新的开始", description = "第一集", backdrop = "https://poster.invalid/episode-1.png", library = NoLibrary ? [] : new[] { new { file_path = "/媒体库/漫长的旅途/S01E01.mkv" } }, download = Array.Empty<object>() },
                            ["2"] = new { title = "重逢", description = "第二集", backdrop = "https://poster.invalid/episode-2.png", library = Array.Empty<object>(), download = new[] { new { file_path = "/下载/S01E02.mkv" } } },
                            ["3"] = new { title = "远方", description = "第三集", backdrop = "https://poster.invalid/episode-3.png", library = ThirdInLibrary ? new[] { new { file_path = "/library/03.mkv" } } : [], download = Array.Empty<object>() }
                        }
                }
            });
            return Json(new { success = true, data = item });
        }

        /// <summary>演职员夹具铺满宽窗并溢出，各有头像；完整验证原资料卡右侧也实际排入卡片。</summary>
        private object[] RelatedPeople() => Enumerable.Range(1, 12).Select(index => (object)new
        {
            id = "person-" + index,
            name = index == 1 ? "Doha Ramadan · 演员完整姓名" : "演员" + index,
            character = index == 1 ? "Laila · 需要换行的完整角色说明" : "角色 " + index,
            profile_path = "https://poster.invalid" + PersonImagePath + index + ".png"
        }).ToArray();

        /// <summary>相关推荐与相似作品各十二部，确保宽窗右侧有足够内容可见。</summary>
        private static object[] RelatedMedia() => Enumerable.Range(1, 12).Select(index => (object)new
        {
            title = index == 1 ? "书写人生与漫长的旅途：这是需要多行展示的完整电影名称" : "相关作品" + index,
            type = index % 2 == 0 ? "电影" : "电视剧",
            media_source = "themoviedb",
            media_id = 100 + index,
            year = "2025",
            overview = "一部相关的作品。",
            poster_path = "https://poster.invalid/related-" + index + ".png"
        }).ToArray();
    }
}
