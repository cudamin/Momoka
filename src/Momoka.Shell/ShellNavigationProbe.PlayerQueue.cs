using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>The current player and native picker are real; the handle cannot load media or report history.</summary>
    private async Task PlayerQueueAsync()
    {
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = CreateFixture();
        await fixture.SelectAsync("queue-picker.invalid");
        var scope = fixture.Session.Capture();
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, "queue-picker"));
        paths.EnsureCreated();
        using var client = new DandanPlayClient(fixture.Settings, Path.Combine(paths.Root, "cache"), new RejectNetwork());
        var shaders = new ShaderGroupResolver(fixture.Settings.Shaders);
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("队列选择探针禁止创建真实后端"), new PlaybackPlanner(fixture.Settings, shaders), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client);
        var page = new PlayerPage();
        page.Attach(vm, new ShellPage(), _window!);
        var playing = scope.Bind(new EmbyItem { Id = "playing", Name = "本次播放 · 离线夹具", Type = EmbyItemType.Movie });
        var intent = Get<StartIntent>(vm, "_startIntent").Begin();
        Field(vm, "_activeIntent", intent);
        Field(vm, "_nowPlaying", playing);
        Field(vm, "_playbackScope", scope);
        Get<SessionPlaybackQueue>(vm, "_sessionQueue").Begin();
        Field(playback, "_current", new SkipProbeHandle());
        _root.Children.Add(page);
        page.ShowChromeForShot(null, sampleMinimize: false);
        fixture.Transport.Reply = (request, token) =>
        {
            token.ThrowIfCancellationRequested();
            Require(request.Method == HttpMethod.Get, "本次队列只读探针禁止服务器写入");
            return Task.FromResult(Query(request, "SearchTerm") is not null ? Json(new
            {
                Items = new[] { new EmbyItem { Id = "next", Name = "下一部 · 本次队列", Type = EmbyItemType.Movie } },
                TotalRecordCount = 1
            }) : FakeTransport.Standard(request));
        };
        var checkMotion = _options.ProbeSections?.Contains(ShellProbeSections.MicroMotion) == true;
        using var originalMotion = checkMotion ? new ProbeMotionScope() : null;
        ContentDialog? openManager = null;
        try
        {
            foreach (var width in new[] { 1280, 760, 360 })
            {
                if (checkMotion) HomeMotion.ApplyPreference(width != 760);
                await LayoutAtClientSizeAsync(page, width, 900);
                Require(vm.CanArrangeQueue, "正在播放的离线句柄没有排队入口");
                Call(page, "RebuildPictureMenu");
                var menu = Get<MenuFlyout>(page, "PictureMenu");
                Require(!menu.Items.OfType<MenuFlyoutSubItem>().Any(item => item.Name == "PlayerSessionVideoQueue"),
                    "本次播放队列仍在画面菜单顶层");
                var navigation = menu.Items.OfType<MenuFlyoutSubItem>().Single(item => item.Text == UiText.Translate("导航"));
                var queue = navigation.Items.OfType<MenuFlyoutSubItem>().Single(item => item.Name == "PlayerSessionVideoQueue");
                Require(queue.Items.OfType<MenuFlyoutItem>().Any(item => item.Name == "PlayerQueueNext")
                    && queue.Items.OfType<MenuFlyoutItem>().Any(item => item.Name == "PlayerQueueAppend"), "播放画面菜单缺少队列操作");
                Require(!queue.Items.OfType<MenuFlyoutItem>().Any(item => item.Name == "PlayerQueueManage"), "空队列显示了待播项管理");
                var choosing = page.ShowQueueDialogAsync(_root.XamlRoot, next: true);
                await UntilAsync(() => DialogsFor(_root.XamlRoot).Length == 1);
                var dialog = DialogsFor(_root.XamlRoot)[0];
                Require(DialogDismiss.GetClosesOnOutsideClick(dialog), "播放队列选择框未继承点外取消");
                // Popup 里出现 ContentDialog 不等于模板已展开：等搜索框长进视觉树，超时仍如实报缺控件。
                TextBox? term = null;
                await UntilAsync(() => (term = Descendants(dialog).OfType<TextBox>()
                    .FirstOrDefault(element => element.Name == "VideoQueueSearchTerm")) is not null);
                term!.Text = "下一部";
                Button? search = null;
                await UntilAsync(() => (search = Descendants(dialog).OfType<Button>()
                    .FirstOrDefault(element => element.Name == "VideoQueueSearch")) is not null);
                new ButtonAutomationPeer(search!).Invoke();
                ListView? results = null;
                await UntilAsync(() => (results = Descendants(dialog).OfType<ListView>()
                    .FirstOrDefault(element => element.Name == "VideoQueueSearchResults")) is not null);
                await UntilAsync(() => results!.Items.Count > 0);
                results!.SelectedIndex = 0;
                await LayoutAsync(dialog);
                await SaveProbeScreenAsync($"video-queue-picker-{width}-screen.png", PopupContaining(dialog));
                new ButtonAutomationPeer(Descendants(dialog).OfType<Button>().Single(element => element.Name == "PrimaryButton")).Invoke();
                await choosing;
                Require(vm.PendingQueue.Count == 1 && vm.PendingQueue[0].Item.Id == "next", "原生确认未安排本次队列");
                Call(page, "RebuildPictureMenu");
                navigation = menu.Items.OfType<MenuFlyoutSubItem>().Single(item => item.Text == UiText.Translate("导航"));
                queue = navigation.Items.OfType<MenuFlyoutSubItem>().Single(item => item.Name == "PlayerSessionVideoQueue");
                Require(queue.Items.OfType<MenuFlyoutItem>().Any(item => item.Name == "PlayerQueueManage")
                    && queue.Items.OfType<MenuFlyoutItem>().Any(item => item.Name == "PlayerQueueClear"), "已有待播项但缺少管理或清空入口");
                Require(vm.Queue(scope.Bind(new EmbyItem { Id = "last", Name = "最后一部", Type = EmbyItemType.Movie }),
                    next: false), "管理界面夹具无法追加第二项");
                // 让删除前后都超过可见高度，避免对话框自动居中改变屏幕坐标。
                var sample = checkMotion && width == 1280;
                if (sample)
                    for (var i = 0; i < 8; i++)
                        Require(vm.Queue(scope.Bind(new EmbyItem { Id = $"tail-{i}", Name = $"待播影片 {i + 1}", Type = EmbyItemType.Movie }),
                            next: false), "管理界面无法准备补位行");
                var managing = page.ShowQueueManagementAsync(_root.XamlRoot);
                await UntilAsync(() => DialogsFor(_root.XamlRoot).Length == 1);
                var manager = DialogsFor(_root.XamlRoot)[0];
                openManager = manager;
                Require(DialogDismiss.GetClosesOnOutsideClick(manager), "待播管理未继承点外关闭");
                ListView? pending = null;
                await UntilAsync(() => (pending = Descendants(manager).OfType<ListView>()
                    .FirstOrDefault(element => element.Name == "VideoQueuePendingItems")) is not null);
                await LayoutAsync(manager);
                Require(pending!.Items.Count == (sample ? 10 : 2) && Descendants(manager).OfType<TextBlock>().Any(label => label.Text == scope.DisplayName),
                    "待播管理未显示待播项或其来源");
                void Click(string name) => new ButtonAutomationPeer(Descendants(manager).OfType<Button>()
                    .Single(button => button.Name == name)).Invoke();
                Click("VideoQueueMoveDown");
                await UntilAsync(() => vm.PendingQueue[0].Item.Id == "last" && pending.SelectedIndex == 1);
                if (sample)
                {
                    await VerifyQueueRemovalAsync(manager, pending, vm);
                    // 同一颗按钮连续操作，旧转场不得覆盖新选择。
                    for (var count = 9; count > 1; count--)
                    {
                        Click("VideoQueueRemove");
                        await UntilAsync(() => pending.Items.Count == count - 1 && vm.PendingQueue.Count == count - 1);
                    }
                }
                else
                {
                    if (checkMotion && width == 760)
                        Require(!HomeMotion.AnimationsEnabled && pending.ItemContainerTransitions is { Count: 0 }, "关闭动画后待播管理仍有行转场");
                    Click("VideoQueueRemove");
                }
                await UntilAsync(() => vm.PendingQueue.Count == 1 && vm.PendingQueue[0].Item.Id == "last");
                Require(pending.SelectedIndex == 0 && pending.Items.Count == 1, "删除末行没有选回相邻待播项");
                Click("VideoQueueRemove");
                await UntilAsync(() => !vm.HasPendingQueue && pending.Visibility == Visibility.Collapsed);
                manager.Hide();
                await managing;
                openManager = null;
                var cancel = page.ShowQueueDialogAsync(_root.XamlRoot, next: false);
                await UntilAsync(() => DialogsFor(_root.XamlRoot).Length == 1);
                DialogsFor(_root.XamlRoot)[0].Hide();
                await cancel;
                Require(!vm.HasPendingQueue, "取消选择仍安排媒体");
            }
            var writes = fixture.Transport.Requests.Count(request => !request.StartsWith("GET ", StringComparison.Ordinal));
            if (checkMotion)
                await WritePerformanceEvidenceAsync("video-queue-remove-actions.json", new { fixture.Actions.Plays, writes });
            Require(fixture.Actions.Plays == 0 && writes == 0, "本次队列选择意外起播或服务器写入");
        }
        finally
        {
            openManager?.Hide();
            originalMotion?.Restore();
            Field(playback, "_current", null);
            page.Detach();
            page.Shutdown();
            _root.Children.Remove(page);
            page.ReleaseVideoSurface();
            await vm.ShutdownAsync();
        }
    }

    private async Task VerifyQueueRemovalAsync(ContentDialog manager, ListView pending, PlayerViewModel vm)
    {
        Require(HomeMotion.AnimationsEnabled, "Windows 已关闭动画，无法取证待播行补位中帧");
        Require(pending.ItemContainerTransitions.OfType<AddDeleteThemeTransition>().Any()
            && pending.ItemContainerTransitions.OfType<RepositionThemeTransition>().Any(), "待播行缺少删除或补位转场");
        var remove = Descendants(manager).OfType<Button>().Single(button => button.Name == "VideoQueueRemove");
        Require(remove.Focus(FocusState.Keyboard), "待播移除按钮无法取得键盘焦点");
        await SaveProbeScreenAsync("video-queue-remove-before-screen.png", PopupContaining(manager));
        var removed = (ListViewItem)pending.Items[1];
        var neighbor = (ListViewItem)pending.Items[2];
        var origin = removed.TransformToVisual(pending).TransformPoint(default).Y;
        var distance = neighbor.TransformToVisual(pending).TransformPoint(default).Y - origin;
        Require(distance > 0 && neighbor.IsLoaded, "待播相邻行没有完成布局");
        var source = (TextBlock)((StackPanel)neighbor.Content).Children[1];
        // 原生转场由合成器播放。仅给被测行的来源文字着色，沿现有实屏采样链跟踪它的像素位置。
        var window = _window!;
        var topMost = window.TopMost;
        try
        {
            window.TopMost = true;
            source.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Lime);
            await LayoutAsync(manager);
            await SettleUnexpectedPopupsAsync(PopupContaining(manager));
            RequireIslandMatchesClient();
            var hwnd = window.Handle;
            var step = distance * pending.XamlRoot.RasterizationScale;
            // 首帧确定实际标记，只连续读回这一行的完整移动范围。读数仍是客户区绝对像素。
            var first = CompositionPlaybackProbe.CaptureMotionFrame(hwnd, 0, null);
            var client = first.Bounds;
            var initial = Read(first);
            Require(initial.Visible && initial.Stable, "待播行未取得稳定的起始实屏标记");
            var region = new MotionCaptureRegion(MotionProbeEvidence.RepositionArea(initial, step, client.ClientWidth, client.ClientHeight), 0);
            var samples = new List<MotionMarkerFrame>();
            var timings = new List<MotionCaptureTiming>();
            CompositionPlaybackProbe.MotionScreenFrame? middle = null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var ready = Pending<bool>();
            var sampler = MotionScreenSampler.RunAsync(() => CompositionPlaybackProbe.CaptureMotionFrame(hwnd, clock.ElapsedMilliseconds, region),
                (frame, timing) =>
                {
                    var sample = Read(frame);
                    samples.Add(sample);
                    timings.Add(timing);
                    if (timing.Index > 0 && timing.CaptureMs < 60 && sample.Visible && sample.Stable) ready.TrySetResult(true);
                    var travel = initial.Top - sample.Top;
                    if (middle is null && sample.Stable && sample.Visible && travel > step * .1 && travel < step * .9)
                        middle = frame;
                }, () => clock.Elapsed.TotalMilliseconds, 1400, 16, CancellationToken.None);
            double invokedAt;
            try
            {
                await ready.Task.WaitAsync(TimeSpan.FromMilliseconds(900));
                invokedAt = clock.Elapsed.TotalMilliseconds;
                new ButtonAutomationPeer(remove).Invoke();
            }
            finally { await sampler; }
            var final = Read(CompositionPlaybackProbe.CaptureMotionFrame(hwnd, clock.ElapsedMilliseconds, region));
            await WritePerformanceEvidenceAsync("video-queue-remove-frames.json", new { initial, samples, final, step, region, timings, invokedAt });
            if (middle is null) throw new InvalidOperationException("未观察到待播相邻行的原生补位中帧");
            await middle.SaveAsync(Path.Combine(_options.Paths.LogDirectory, "video-queue-remove-middle-screen.png"));
            Require(final.Stable && final.Visible && Math.Abs(initial.Top - final.Top - step) <= 2,
                "待播相邻行没有在实屏补齐一行");
        }
        finally
        {
            source.ClearValue(TextBlock.ForegroundProperty);
            window.TopMost = topMost;
        }
        Require(vm.PendingQueue.Count == 9 && vm.PendingQueue[1].Item.Id == "tail-0" && pending.Items.Count == 9
            && ReferenceEquals(pending.SelectedItem, neighbor) && pending.SelectedIndex == 1 && remove.IsEnabled
            && remove.FocusState != FocusState.Unfocused && Math.Abs(neighbor.TransformToVisual(pending).TransformPoint(default).Y - origin) < 1,
            "待播移除改变了邻行、选择、焦点或补位位置");
        await SaveProbeScreenAsync("video-queue-remove-after-screen.png", PopupContaining(manager));

        static MotionMarkerFrame Read(CompositionPlaybackProbe.MotionScreenFrame frame)
        {
            var pixels = frame.Pixels;
            return MotionProbeEvidence.ReadCrop(pixels.Bytes, pixels.Width, pixels.Height, pixels.Stable, pixels.At, false, frame.Bounds);
        }
    }

    private static ContentDialog[] DialogsFor(XamlRoot root) => VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
        .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>().Distinct().ToArray();
}
