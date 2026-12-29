using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Music;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Platform;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task<(EmbyItem[] Tracks, MusicVolumeBackend Backend, PlaybackService Playback, MusicPlaybackViewModel Model)>
        CreateMusicModesAsync(Fixture fixture)
    {
        fixture.Settings.Playback.ReportProgressToServer = false;
        var scope = fixture.Session.Capture();
        var cover = await MusicCoverAsync(3);
        var tracks = Enumerable.Range(1, 2).Select(index => scope.Bind(new EmbyItem
        {
            Id = "mode-song-" + index,
            Name = index == 1 ? "日落之前" : "纸飞机",
            Artists = ["林间电台"],
            Album = "海岸公路",
            ImageTags = new() { ["Primary"] = "mode-art" },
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
            if (request.RequestUri!.AbsolutePath.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(cover) });
            var track = tracks.FirstOrDefault(item => request.RequestUri!.AbsolutePath.EndsWith("/Items/" + item.Id, StringComparison.Ordinal));
            return Task.FromResult(track is null
                ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) : Json(track));
        };
        var backend = new MusicVolumeBackend
        {
            Lyrics = "[00:00]风从海岸的尽头吹来\n[00:10]把旧车站的时钟拨慢\n[00:20]等最后一班车经过\n[00:30]我们赶在日落之前\n[00:40]把远方折成一只纸船\n[00:50]沿着潮声漂向夏天\n[01:00]灯塔照亮了海平面\n[01:10]也照亮你微笑的侧脸\n[01:20]晚风吹过了站牌\n[01:30]车窗外是盛开的云\n[01:40]我们赶在日落之前\n[01:50]回到最初的海岸线"
        };
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("播放模式探针禁止视频或原生播放"),
            new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders)),
            audioBackendFactory: () => backend);
        return (tracks, backend, playback, new MusicPlaybackViewModel(playback, fixture.Session, fixture.Images,
            new UiDispatcher(DispatcherQueue.GetForCurrentThread()), fixture.SettingsService));
    }

    /// <summary>真实播放页、底栏及队列控件联动；自然结束只由匿名后端发出。</summary>
    private async Task MusicModesAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var (tracks, backend, playback, model) = await CreateMusicModesAsync(fixture);
        using var vm = model;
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
            await LayoutAtClientSizeAsync(bar, 1280, 800);
            await VerifyVolumeAsync(bar, 37, "bar");
            var pause = Get<Button>(bar, "PauseButton");
            var pauseGlyph = Get<MorphingStateGlyph>(bar, "PauseGlyph");
            Invoke(pause);
            await UntilAsync(() => vm.Paused);
            await UntilAsync(() => !pauseGlyph.IsAnimating && pauseGlyph.IsAlternate && Math.Abs(pauseGlyph.Progress - 1) < 0.001);
            RequireSettledGlyph(pauseGlyph, true, "MusicModes 暂停端点");
            // 先由底栏选列表循环，再用完整页的菜单选单曲循环。
            Invoke(barRepeat);
            await UntilAsync(() => vm.Repeat == MusicRepeat.All);
            Invoke(Get<Button>(bar, "TitleButton"));
            await UntilAsync(() => page.Visibility == Visibility.Visible);
            await LayoutAsync(page);
            Require(pageShuffle.Visibility == Visibility.Visible && pageShuffle.ActualWidth > 0,
                "播放页随机按钮未显示");
            Check(MusicRepeat.All, false, "从底栏标题打开播放页");
            var pagePlay = Get<Button>(page, "PlayButton");
            var pagePauseGlyph = Get<MorphingStateGlyph>(page, "PauseGlyph");
            Invoke(pagePlay);
            await UntilAsync(() => !vm.Paused);
            await UntilAsync(() => !pauseGlyph.IsAnimating && !pauseGlyph.IsAlternate && Math.Abs(pauseGlyph.Progress) < 0.001);
            RequireSettledGlyph(pauseGlyph, false, "MusicModes 恢复播放端点");
            await UntilAsync(() => !pagePauseGlyph.IsAnimating && !pagePauseGlyph.IsAlternate && Math.Abs(pagePauseGlyph.Progress) < 0.001);
            RequireSettledGlyph(pagePauseGlyph, false, "MusicModes 播放页播放键端点");
            await VerifyVolumeAsync(page, 90, "page");
            await UntilAsync(() => vm.HasLyrics && vm.CoverArtwork?.Poster is not null);
            backend.Handle.PublishPosition(34);
            await UntilAsync(() => vm.ActiveLyric?.Text == "我们赶在日落之前");
            backend.Handle.PublishPosition(54);
            await UntilAsync(() => vm.ActiveLyric?.Text == "沿着潮声漂向夏天");
            foreach (var (width, height) in new[] { (1280, 800), (360, 600), (860, 480), (1100, 800) })
            {
                ResizeProbeClient(width, height);
                await UntilAsync(() => Math.Abs(page.ActualWidth - width) < 1 && Math.Abs(page.ActualHeight - height) < 1);
                await LayoutAsync(page);
                await SaveMusicLayoutAsync($"music-player-{width}x{height}");
                Require(Math.Abs(page.ActualWidth - width) < 1 && Math.Abs(page.ActualHeight - height) < 1,
                    $"截图时窗口已变为 {page.ActualWidth}×{page.ActualHeight}");
                var column = Get<StackPanel>(page, "NowPlaying");
                var controls = Get<Grid>(page, "TransportRow");
                var seek = Get<Slider>(page, "SeekSlider");
                var art = Get<Border>(page, "CoverFrame");
                var credits = Get<StackPanel>(page, "Credits");
                var lyrics = Get<Grid>(page, "LyricsHost");
                // 整窗播放页不再给 48 DIP 标题栏让位：封面从 20 顶边距 + 64 页头之下开始。
                Require(art.ActualWidth > 0 && art.ActualWidth == art.ActualHeight
                    && art.TransformToVisual(page).TransformPoint(new()).Y >= 84 - 1
                    && art.TransformToVisual(credits).TransformPoint(new()).Y + art.ActualHeight <= 1
                    && credits.TransformToVisual(controls).TransformPoint(new()).Y + credits.ActualHeight <= 1
                    && Math.Abs(seek.ActualWidth - column.ActualWidth) <= 1,
                    $"{width}×{height} 封面或歌名与上下操作区重叠");
                // 舞台高度由 MusicPlayerLayout.StageHeight 算：整窗减去页顶/底 20、页头 64、页脚 56。
                Require((lyrics.Visibility == Visibility.Visible) == (width >= 860 && MusicPlayerLayout.StageHeight(height) >= 320),
                    $"{width}×{height} 歌词栏断点不符：{lyrics.Visibility}，舞台高度 {Get<Grid>(page, "Stage").ActualHeight}");
                var right = 0d;
                foreach (var id in new[] { "ShuffleButton", "PreviousButton", "PlayButton", "NextButton", "VolumeButton" })
                {
                    var control = Get<Button>(page, id);
                    var point = control.TransformToVisual(page).TransformPoint(new());
                    Require(control.ActualWidth >= 40 && point.X >= right - 0.5 && point.X + control.ActualWidth <= page.ActualWidth
                        && point.Y + control.ActualHeight <= page.ActualHeight, $"{width}×{height} 的 {id} 被挤压或越界");
                    right = point.X + control.ActualWidth;
                }
                var play = Get<Button>(page, "PlayButton");
                Require(Math.Abs(play.TransformToVisual(art).TransformPoint(new()).X + play.ActualWidth / 2 - art.ActualWidth / 2) <= 1,
                    "播放键没有对齐封面中线");
                var queue = Get<Button>(page, "QueueButton");
                var corner = queue.TransformToVisual(page).TransformPoint(new());
                Require(corner.X + queue.ActualWidth >= width - 29 && corner.Y + queue.ActualHeight >= height - 28
                    && controls.TransformToVisual(queue).TransformPoint(new()).Y + controls.ActualHeight <= 1,
                    "队列不在右下角，或左栏操作键溢出");
                if (lyrics.Visibility == Visibility.Visible)
                {
                    var list = Get<ListView>(page, "LyricsList");
                    var line = (ListViewItem)list.ContainerFromItem(vm.ActiveLyric);
                    var center = line.TransformToVisual(list).TransformPoint(new()).Y + line.ActualHeight / 2;
                    Require(Math.Abs(center - list.ActualHeight / 2) <= line.ActualHeight,
                        $"当前歌词没有保留上下文，落点 {center}，歌词区高度 {list.ActualHeight}");
                }
                trace.Add(new { width = page.ActualWidth, height = page.ActualHeight, cover = art.ActualWidth, lyrics = lyrics.Visibility.ToString(), column = column.ActualWidth });
            }

            Invoke(pageShuffle);
            await UntilAsync(() => vm.Shuffle);
            Check(MusicRepeat.All, true, "开启随机保留已有列表循环");
            await VerifySavedShuffleAsync("page", true);
            Invoke(pageShuffle);
            await UntilAsync(() => !vm.Shuffle);
            Check(MusicRepeat.All, false, "关闭随机保留列表循环");
            await VerifySavedShuffleAsync("page", false);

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
            var note = Get<TextBlock>(page, "LyricsNote");
            await UntilAsync(() => vm.HasLyrics && vm.LyricsSynced);
            Require(note.Visibility == Visibility.Collapsed, "时间轴歌词误显示纯文本说明");
            // 下一首仅有纯文本标签，让换曲经过真实的歌词读取和页面绑定。
            backend.Lyrics = "匿名歌词第一行\n匿名歌词第二行";
            Invoke(pageShuffle);
            await UntilAsync(() => vm.Shuffle && vm.Repeat == MusicRepeat.None);
            Check(MusicRepeat.None, true, "播放页开启随机自动退出单曲循环");
            await FinishTrackAsync(tracks[1].Id, "开启随机后自然结束切换另一首");
            Require(Get<TextBlock>(page, "TrackTitle").Text == tracks[1].Name, "自动下一曲未更新播放页歌名");
            await UntilAsync(() => vm.HasLyrics && !vm.LyricsSynced && vm.Lyrics.Count == 2);
            await LayoutAsync(page);
            await SaveMusicLayoutAsync("music-random-next");
            Require(Get<Grid>(page, "LyricsHost").Visibility == Visibility.Visible
                && note.Visibility == Visibility.Visible && note.ActualHeight > 0 && !string.IsNullOrWhiteSpace(note.Text),
                $"纯文本歌词说明不可见：{note.Visibility}，高度 {note.ActualHeight}");
            trace.Add(new { step = "切换到纯文本歌词", lines = vm.Lyrics.Count, note = note.Text, height = note.ActualHeight });

            Invoke(pageShuffle);
            await UntilAsync(() => !vm.Shuffle);
            Check(MusicRepeat.None, false, "关闭随机保留顺序播放");
            Invoke(Get<Button>(page, "CollapseButton"));
            await UntilAsync(() => page.Visibility == Visibility.Collapsed);
            Require(bar.IsLoaded && bar.Visibility == Visibility.Visible, "收起播放页后底栏不可见");
            Check(MusicRepeat.None, false, "收起播放页后底栏仍显示顺序播放");
            var toggle = (IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(barShuffle)!.GetPattern(PatternInterface.Toggle);
            foreach (var enabled in new[] { true, false })
            {
                toggle.Toggle();
                await UntilAsync(() => vm.Shuffle == enabled && barShuffle.IsChecked == enabled);
                await VerifySavedShuffleAsync("bar", enabled);
                await SaveMusicLayoutAsync(enabled ? "music-shuffle-on" : "music-shuffle-off");
            }
            workflowCompleted = true;

            async Task VerifySavedShuffleAsync(string surface, bool expected)
            {
                Require(await fixture.SettingsService.FlushAsync(), "播放模式未能写入匿名设置");
                var store = new SettingsStore(fixture.Services.GetRequiredService<AppPaths>(), PassthroughSecretProtector.Instance);
                var saved = store.LoadStrict();
                using var settings = new SettingsService(store, saved);
                using var restored = new MusicPlaybackViewModel(playback, fixture.Session, fixture.Images, fixture.Dispatcher, settings);
                Require(saved.Ui.MusicPlaybackShuffle == expected && restored.Shuffle == expected, "重新加载后未恢复随机播放状态");
                trace.Add(new { surface, savedShuffle = saved.Ui.MusicPlaybackShuffle, restoredShuffle = restored.Shuffle });
            }

            async Task VerifyVolumeAsync(FrameworkElement surface, int level, string name)
            {
                var button = Get<Button>(surface, "VolumeButton");
                var slider = MusicSlider(surface);
                var panel = Get<MusicVolumePanel>(surface, "VolumePanel");
                var mute = Get<Button>(panel, "MuteButton");
                var volumeGlyph = Get<MorphingStateGlyph>(surface, "VolumeGlyph");
                var muteGlyph = Get<MorphingStateGlyph>(panel, "MuteGlyph");
                var readout = Get<TextBlock>(panel, "VolumeReadout");
                Invoke(button);
                try
                {
                    await UntilAsync(() => button.Flyout.IsOpen && slider.IsLoaded);
                    await LayoutAsync(panel);
                    var range = (IRangeValueProvider)FrameworkElementAutomationPeer.CreatePeerForElement(slider)!.GetPattern(PatternInterface.RangeValue);
                    range.SetValue(level);
                    await UntilAsync(() => readout.Text == $"{level}%" && backend.Handle!.Status.Volume == level
                        && MusicSlider(bar).Value == level && MusicSlider(page).Value == level && fixture.Settings.Audio.Volume == level);
                    Require(mute.TransformToVisual(slider).TransformPoint(new()).X + mute.ActualWidth <= 0
                        && slider.TransformToVisual(readout).TransformPoint(new()).X + slider.ActualWidth <= 0
                        && slider.ActualHeight >= 32 && panel.ActualHeight <= 48, "音量弹层没有保留单排和原生滑杆热区");
                    FrameworkElement presenter = panel;
                    while (presenter is not FlyoutPresenter && VisualTreeHelper.GetParent(presenter) is FrameworkElement parent)
                        presenter = parent;
                    Require(presenter is FlyoutPresenter, "音量条未挂在原生浮层中");
                    await CapturePanelAsync(muted: false);
                    RequireSettledGlyph(volumeGlyph, false, name + " 音量端点静音前");
                    RequireSettledGlyph(muteGlyph, false, name + " 面板静音端点前");
                    var label = AutomationProperties.GetName(mute);
                    Invoke(mute);
                    await UntilAsync(() => vm.Muted && volumeGlyph.IsAlternate && muteGlyph.IsAlternate);
                    await UntilAsync(() => !volumeGlyph.IsAnimating && !muteGlyph.IsAnimating);
                    Require(AutomationProperties.GetName(mute) != label
                        && volumeGlyph.CurrentGlyph is PathIcon volumeIcon && volumeIcon.Data == (surface == page ? page.Icons : bar.Icons).Silent
                        && muteGlyph.CurrentGlyph is PathIcon muteIcon && muteIcon.Data == panel.Icons.Silent,
                        "静音键未同步图形或朗读名称");
                    RequireSettledGlyph(volumeGlyph, true, name + " 音量端点静音后");
                    RequireSettledGlyph(muteGlyph, true, name + " 面板静音端点后");
                    await CapturePanelAsync(muted: true);
                    Invoke(mute);
                    await UntilAsync(() => !vm.Muted && !volumeGlyph.IsAlternate && !muteGlyph.IsAlternate);
                    await UntilAsync(() => !volumeGlyph.IsAnimating && !muteGlyph.IsAnimating);
                    Require(AutomationProperties.GetName(mute) == label && vm.Volume == level, "取消静音后读数或按钮名称不符");
                    RequireSettledGlyph(volumeGlyph, false, name + " 音量端点取消静音后");
                    RequireSettledGlyph(muteGlyph, false, name + " 面板静音端点取消静音后");
                    trace.Add(new { volume = level, surface = name, muteRoundTrip = true });

                    async Task CapturePanelAsync(bool muted)
                    {
                        // 原生浮层可拥有独立窗口，普通 RenderTargetBitmap 不能稳定读取其模板父项。
                        await WaitForDiagnosticsFrameAsync();
                        var popup = PopupContaining(panel);
                        bool Current() => popup.Length == 1 && popup[0].IsOpen && button.Flyout.IsOpen && panel.IsLoaded
                            && panel.ActualWidth > 0 && panel.ActualHeight > 0 && vm.Muted == muted
                            && muteGlyph.IsAlternate == muted && volumeGlyph.IsAlternate == muted;
                        Require(Current(), "音量弹层已关闭或静音状态不匹配");
                        var step = muted ? "-muted" : "";
                        await SaveProbeScreenAsync($"music-volume-{name}{step}-screen.png", popup);
                        Require(Current() && ReferenceEquals(PopupContaining(panel).Single(), popup[0]),
                            "采屏过程中音量弹层已更换或静音状态改变");
                    }
                }
                finally { button.Flyout.Hide(); }
                await UntilAsync(() => !button.Flyout.IsOpen);
            }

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
                    input = "WinUI Button and MenuFlyoutItem automation Invoke, ToggleButton automation Toggle",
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
