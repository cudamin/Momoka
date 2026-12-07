using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Momoka.Emby;
using Momoka.Music;
using Momoka.Playback;
using Momoka.Shell.Platform;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>真实播放页、底栏及队列控件联动；自然结束只由匿名后端发出。</summary>
    private async Task MusicModesAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        fixture.Settings.Playback.ReportProgressToServer = false;
        var scope = fixture.Session.Capture();
        var tracks = Enumerable.Range(1, 2).Select(index => scope.Bind(new EmbyItem
        {
            Id = "mode-song-" + index,
            Name = "匿名播放模式歌曲 " + index,
            Type = EmbyItemType.Audio,
            RunTimeTicks = TimeSpan.FromMinutes(2).Ticks,
            MediaSources = [new MediaSource
            {
                Id = "mode-source-" + index, Container = "flac", SupportsDirectPlay = true,
                RunTimeTicks = TimeSpan.FromMinutes(2).Ticks,
                MediaStreams = [new MediaStream { Type = "Audio", Index = 0, Codec = "flac", IsDefault = true }]
            }]
        })).ToArray();
        fixture.Transport.Reply = (request, _) =>
        {
            Require(request.Method == HttpMethod.Get, "播放模式探针拒绝服务端写入");
            var track = tracks.FirstOrDefault(item => request.RequestUri!.AbsolutePath.EndsWith("/Items/" + item.Id, StringComparison.Ordinal));
            return Task.FromResult(track is null
                ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) : Json(track));
        };
        var backend = new MusicVolumeBackend();
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("播放模式探针禁止视频或原生播放"),
            new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders)),
            audioBackendFactory: () => backend);
        using var vm = new MusicPlaybackViewModel(playback, fixture.Session, fixture.Images,
            new UiDispatcher(DispatcherQueue.GetForCurrentThread()), fixture.SettingsService);
        var bar = new MusicPlayerBar { VerticalAlignment = VerticalAlignment.Bottom };
        bar.Attach(vm);
        var page = new MusicPlayerPage { Visibility = Visibility.Collapsed };
        page.Attach(vm, _window!);
        bar.ExpandRequested += () => page.Open();
        page.CollapseRequested += () => page.Close();
        var more = Get<Button>(page, "MoreButton");
        var repeatItem = Get<MenuFlyoutItem>(page, "RepeatMenuItem");
        var pageShuffle = Get<Button>(page, "ShuffleButton");
        var barShuffle = Get<ToggleButton>(bar, "ShuffleButton");
        var barRepeat = Get<Button>(bar, "RepeatButton");
        var queueRepeat = Get<Button>(bar, "QueueRepeatButton");
        var trace = new List<object>();
        var workflowCompleted = false;
        string? failure = null;
        var repeatClicks = 0;
        repeatItem.Click += (_, _) => repeatClicks++;
        _root.Children.Add(bar);
        _root.Children.Add(page);
        var playing = vm.PlayAsync(tracks[0], tracks);
        try
        {
            await UntilAsync(() => backend.Handle is not null && vm.Visible);
            await backend.Handle!.Listening.Task.WaitAsync(TimeSpan.FromSeconds(5));
            backend.Handle.PublishVolume(50);
            await UntilAsync(() => !vm.Preparing);
            ResizeProbeClient(1100, 800);
            await LayoutAsync(bar);
            // 先由底栏选列表循环，再用完整页的菜单选单曲循环。
            Invoke(barRepeat);
            await UntilAsync(() => vm.Repeat == MusicRepeat.All);
            Invoke(Get<Button>(bar, "TitleButton"));
            await UntilAsync(() => page.Visibility == Visibility.Visible);
            await LayoutAsync(page);
            Require(pageShuffle.Visibility == Visibility.Visible && pageShuffle.ActualWidth > 0,
                "播放页随机按钮未显示");
            Check(MusicRepeat.All, false, "从底栏标题打开播放页");

            Invoke(pageShuffle);
            await UntilAsync(() => vm.Shuffle);
            Check(MusicRepeat.All, true, "开启随机保留已有列表循环");
            Invoke(pageShuffle);
            await UntilAsync(() => !vm.Shuffle);
            Check(MusicRepeat.All, false, "关闭随机保留列表循环");

            Invoke(more);
            await UntilAsync(() => more.Flyout.IsOpen);
            var repeatPeer = FrameworkElementAutomationPeer.CreatePeerForElement(repeatItem);
            Require(repeatPeer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider, "循环菜单缺少自动化调用入口");
            ((IInvokeProvider)repeatPeer!.GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => vm.Repeat == MusicRepeat.One);
            Require(repeatClicks == 1, "循环菜单没有恰好触发一次 Click 事件");
            Check(MusicRepeat.One, false, "播放页更多菜单选中单曲循环");
            // 自动化 Invoke 可以触发命令而不收起弹层，完成菜单步骤后主动收尾。
            more.Flyout.Hide();
            await SettleUnexpectedPopupsAsync([]);
            // 先证明同一匿名输入确实走单曲循环，避免只检查标签而没有执行自然结束路径。
            await FinishTrackAsync(tracks[0].Id, "单曲循环自然结束仍重复本曲");
            Invoke(pageShuffle);
            await UntilAsync(() => vm.Shuffle && vm.Repeat == MusicRepeat.None);
            Check(MusicRepeat.None, true, "播放页开启随机自动退出单曲循环");
            await FinishTrackAsync(tracks[1].Id, "开启随机后自然结束切换另一首");
            Require(Get<TextBlock>(page, "TrackTitle").Text == tracks[1].Name, "自动下一曲未更新播放页歌名");
            await SaveProbeScreenAsync("music-random-next-screen.png");

            Invoke(pageShuffle);
            await UntilAsync(() => !vm.Shuffle);
            Check(MusicRepeat.None, false, "关闭随机保留顺序播放");
            Invoke(Get<Button>(page, "CollapseButton"));
            await UntilAsync(() => page.Visibility == Visibility.Collapsed);
            Require(bar.IsLoaded && bar.Visibility == Visibility.Visible, "收起播放页后底栏不可见");
            Check(MusicRepeat.None, false, "收起播放页后底栏仍显示顺序播放");
            workflowCompleted = true;

            async Task FinishTrackAsync(string expectedId, string step)
            {
                var previous = backend.Handle!;
                previous.End();
                await UntilAsync(() => backend.Handle is { } current && !ReferenceEquals(current, previous)
                    && vm.CurrentItem?.Id == expectedId);
                await backend.Handle!.Listening.Task.WaitAsync(TimeSpan.FromSeconds(5));
                backend.Handle.PublishVolume(50);
                await UntilAsync(() => !vm.Preparing);
                Require(vm.Visible && vm.Queue.Count == 2 && Get<TextBlock>(page, "TrackTitle").Text == vm.Title,
                    step + "未保留队列或未更新可见标题");
                trace.Add(new { step, track = vm.CurrentItem?.Id, queueIndex = vm.QueueIndex });
            }
            void Check(MusicRepeat expectedRepeat, bool expectedShuffle, string step)
            {
                Require(vm.Repeat == expectedRepeat && vm.Shuffle == expectedShuffle && barShuffle.IsChecked == expectedShuffle,
                    step + "的循环模式或底栏随机状态不同步");
                Require(AutomationProperties.GetName(barRepeat) == vm.DisplayRepeatLabel
                    && Equals(queueRepeat.Content, vm.DisplayRepeatLabel)
                    && repeatItem.Text == MusicPlayerPage.RepeatMenuLabel(vm.RepeatLabel),
                    step + "的底栏、队列和播放页循环文案不同步");
                trace.Add(new { step, repeat = expectedRepeat.ToString(), shuffle = vm.Shuffle, label = vm.RepeatLabel });
            }
        }
        catch (Exception error)
        {
            failure = error.ToString();
            throw;
        }
        finally
        {
            try
            {
                await WritePerformanceEvidenceAsync("music-playback-modes.json", new
                {
                    input = "WinUI Button and MenuFlyoutItem automation Invoke",
                    workflowCompleted,
                    failure,
                    trace,
                    repeatClicks,
                    currentTrack = vm.CurrentItem?.Id,
                    queueIndex = vm.QueueIndex,
                    repeat = vm.Repeat.ToString(),
                    shuffle = vm.Shuffle,
                    menuOpen = more.Flyout.IsOpen,
                    naturalEnd = "anonymous controlled backend EndOfFile",
                    realNetwork = false,
                    nativePlayback = false
                });
            }
            finally
            {
                try
                {
                    more.Flyout.Hide();
                    page.Close();
                    await vm.StopAsync();
                    await playing.WaitAsync(TimeSpan.FromSeconds(5));
                    await playback.ShutdownAsync();
                }
                finally
                {
                    _root.Children.Remove(page);
                    _root.Children.Remove(bar);
                }
            }
        }

        static void Invoke(Button button)
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
            Require(button.IsEnabled && peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider, "音乐按钮没有可用自动化入口：" + button.Name);
            ((IInvokeProvider)peer!.GetPattern(PatternInterface.Invoke)).Invoke();
        }
    }
}
