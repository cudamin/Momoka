using System.Diagnostics;
using System.Net;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Emby;
using Momoka.Playback;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// Drive the actual bar and full-page buttons through their UIA peers, with anonymous local tracks
    /// and the no-native-playback music backend. This deliberately avoids system mouse/keyboard input.
    /// </summary>
    private async Task MusicMotionAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        fixture.Settings.Playback.ReportProgressToServer = false;
        fixture.Settings.Audio.Volume = 50;
        var scope = fixture.Session.Capture();
        var covers = new[] { await MusicCoverAsync(2), await MusicCoverAsync(7), await MusicCoverAsync(4), await MusicCoverAsync(1) };
        string[] titles = ["海岸来信", "远山与灯", "晚到的风", "春山", "无封面", "损坏的唱片", "第二束光"];
        var tracks = titles.Select((title, index) => scope.Bind(new EmbyItem
        {
            Id = "music-motion-" + index,
            Name = title,
            Type = EmbyItemType.Audio,
            Artists = ["匿名乐队"],
            Album = "离线动效专辑",
            ImageTags = index == 4 ? new() : new() { ["Primary"] = "music-motion-art-" + index },
            UserData = new EmbyUserData(),
            RunTimeTicks = TimeSpan.FromMinutes(3).Ticks,
            MediaSources = [new MediaSource
            {
                Id = "music-motion-source-" + index,
                Container = "flac",
                SupportsDirectPlay = true,
                RunTimeTicks = TimeSpan.FromMinutes(3).Ticks,
                MediaStreams = [new MediaStream { Type = "Audio", Index = 0, Codec = "flac", IsDefault = true }]
            }]
        })).ToArray();

        string? failFavoriteFor = null;
        var favoriteRequests = new List<string>();
        var failedFavorites = 0;
        var pendingFavorite = Pending<HttpResponseMessage>();
        var delayedArt = new MusicArtReply();
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/FavoriteItems/", StringComparison.Ordinal))
            {
                var id = path[(path.LastIndexOf('/') + 1)..];
                favoriteRequests.Add(request.Method.Method + " " + id);
                Require(request.Method is var method && (method == HttpMethod.Post || method == HttpMethod.Delete),
                    "音乐收藏探针只允许匿名 POST/DELETE 收藏请求");
                if (!pendingFavorite.Task.IsCompleted) return pendingFavorite.Task;
                if (id == failFavoriteFor)
                {
                    failedFavorites++;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
                }
                return Task.FromResult(Json(new EmbyUserData { IsFavorite = request.Method == HttpMethod.Post }));
            }

            Require(request.Method == HttpMethod.Get, "音乐动效探针拒绝非收藏写入");
            if (path.Contains("/Images/", StringComparison.Ordinal))
            {
                var id = request.RequestUri.Segments[^3].TrimEnd('/');
                var index = Array.FindIndex(tracks, track => track.Id == id);
                if (index is < 0 or 4) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                if (index == 2) return delayedArt.ReplyAsync(covers[index]);
                byte[] bytes = index == 5 ? [1, 2, 3, 4] : covers[index % covers.Length];
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
            }

            var item = tracks.SingleOrDefault(track => path.EndsWith("/Items/" + track.Id, StringComparison.Ordinal));
            return Task.FromResult(item is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : Json(item));
        };

        var backend = new MusicVolumeBackend { Lyrics = "[00:00.00]窗外的晨光\n[00:08.00]照进小小的房间" };
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("音乐动效探针禁止创建视频或原生播放后端"),
            new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders)),
            audioBackendFactory: () => backend);
        using var vm = new MusicPlaybackViewModel(playback, fixture.Session, fixture.Images,
            new Momoka.Shell.Platform.UiDispatcher(DispatcherQueue.GetForCurrentThread()), fixture.SettingsService);

        var originalMotion = HomeMotion.PreferenceEnabled;
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        // Use the real shell-owned bar/page and route their UIA actions through OpenMusicPage/CloseMusicPageCore.
        // AttachMusic normally runs after the video PlayerViewModel is attached, so seed the anonymous music VM
        // before it and replace that unrelated video-stop callback before the first track starts.
        Field(shell, "_window", _window);
        Field(shell, "_music", vm);
        Call(shell, "AttachMusic");
        vm.BeforeStart = () => Task.CompletedTask;
        var bar = shell.MusicBarHost;
        var page = Get<MusicPlayerPage>(shell, "MusicPlayer");
        var barFavoriteIcon = Get<PathIcon>(bar, "FavoriteIcon");
        var pageFavoriteIcon = Get<PathIcon>(page, "FavoriteIcon");
        var barPulses = new HashSet<Microsoft.UI.Xaml.Media.Animation.Storyboard>();
        var pagePulses = new HashSet<Microsoft.UI.Xaml.Media.Animation.Storyboard>();
        void ObserveFavorites(object? sender, object args)
        {
            if (GlyphPulse.CurrentBoard(barFavoriteIcon) is { } barPulse) barPulses.Add(barPulse);
            if (GlyphPulse.CurrentBoard(pageFavoriteIcon) is { } pagePulse) pagePulses.Add(pagePulse);
        }
        var trace = new List<object>();
        var workflowCompleted = false;
        string? failure = null;
        Task? playing = null;
        _root.Children.Add(shell);

        try
        {
            HomeMotion.ApplyPreference(true);
            Require(HomeMotion.AnimationsEnabled,
                "Windows 当前关闭了动画效果；不修改系统设置，无法证明启用态动效帧");
            ResizeProbeClient(1280, 800);
            await LayoutAsync(shell);

            playing = vm.PlayAsync(tracks[0], tracks);
            await UntilAsync(() => backend.Handle is not null && vm.Visible && vm.CurrentItem?.Id == tracks[0].Id);
            await backend.Handle!.Listening.Task.WaitAsync(TimeSpan.FromSeconds(5));
            backend.Handle.PublishVolume(50);
            await UntilAsync(() => !vm.Preparing && vm.CurrentKey == tracks[0].IdentityKey);
            await LayoutAsync(shell);
            await UntilAsync(() => bar.ArtworkImage.Source is not null
                && Get<MorphingStateGlyph>(bar, "PauseGlyph").Glyphs.Count == 2
                && Get<MorphingStateGlyph>(bar, "VolumeGlyph").Glyphs.Count == 2);

            var barPause = Get<Button>(bar, "PauseButton");
            var barPauseGlyph = Get<MorphingStateGlyph>(bar, "PauseGlyph");
            var barVolumeGlyph = Get<MorphingStateGlyph>(bar, "VolumeGlyph");
            RequireSettledGlyph(barPauseGlyph, false, "音乐底栏初始暂停图标");
            RequireSettledGlyph(barVolumeGlyph, false, "音乐底栏初始音量图标");

            // A real pause command changes player state immediately, while the transport glyph is still in flight.
            Invoke(barPause);
            await UntilAsync(() => vm.Paused && barPauseGlyph.IsAlternate && barPauseGlyph.IsAnimating
                && barPauseGlyph.Progress is > 0 and < 1);
            Require(barPauseGlyph.Progress is > 0 and < 1 && barPauseGlyph.MorphPath?.Visibility == Visibility.Visible,
                "底栏播放/暂停没有进入几何形变中间态");
            trace.Add(GlyphEvidence("bar-pause-in-flight", barPauseGlyph));
            await SaveReturnFrameAsync(shell, "music-motion-bar-pause-render.png");
            await UntilAsync(() => !barPauseGlyph.IsAnimating && barPauseGlyph.Progress >= 0.999);
            RequireSettledGlyph(barPauseGlyph, true, "底栏暂停落定图标");
            trace.Add(GlyphEvidence("bar-paused", barPauseGlyph));

            // 在恢复播放的中间帧反向，再从暂停端点恢复播放。
            var pauseCommandCount = backend.Handle.Commands.Count;
            Invoke(barPause);
            await UntilAsync(() => !vm.Paused && barPauseGlyph.IsAnimating && barPauseGlyph.Progress is > 0 and < 1);
            Invoke(barPause);
            await UntilAsync(() => vm.Paused && !barPauseGlyph.IsAnimating);
            Require(backend.Handle.Commands.Count == pauseCommandCount + 2, "快速反向没有逐次发送播放命令");
            RequireSettledGlyph(barPauseGlyph, true, "底栏快速反向暂停");
            Invoke(barPause);
            await UntilAsync(() => !vm.Paused && !barPauseGlyph.IsAnimating);
            RequireSettledGlyph(barPauseGlyph, false, "底栏快速恢复播放图标");
            trace.Add(GlyphEvidence("bar-rapid-pause-resume", barPauseGlyph));

            // Successful favorite writes use the anonymous Emby endpoint and animate only after confirmation.
            var barFavorite = Get<Button>(bar, "FavoriteButton");
            var pageFavorite = Get<Button>(page, "FavoriteButton");
            CompositionTarget.Rendering += ObserveFavorites;
            Invoke(barFavorite);
            await UntilAsync(() => favoriteRequests.Count == 1);
            Require(!vm.Favorite && barPulses.Count == 0 && pagePulses.Count == 0
                && GlyphPulse.CurrentBoard(barFavoriteIcon) is null && GlyphPulse.CurrentBoard(pageFavoriteIcon) is null
                && AutomationProperties.GetName(barFavorite) == MusicPlayerBar.FavoriteLabel(false), "等待回执时提前确认了收藏");
            pendingFavorite.SetResult(Json(new EmbyUserData { IsFavorite = true }));
            await UntilAsync(() => vm.Favorite && tracks[0].UserData?.IsFavorite == true
                && favoriteRequests.Contains("POST " + tracks[0].Id));
            Require(GlyphPulse.CurrentBoard(pageFavoriteIcon) is null && favoriteRequests.Count == 1,
                "底栏收藏触发整页副本回弹或重复提交");
            await SampleLibraryMotionAsync("音乐收藏", barFavoriteIcon, () => ((ScaleTransform)barFavoriteIcon.RenderTransform).ScaleX);
            await SaveReturnFrameAsync(shell, "music-motion-favorite-success-render.png");
            await UntilAsync(() => GlyphPulse.CurrentBoard(barFavoriteIcon) is null);
            Require(vm.Favorite && barPulses.Count == 1 && pagePulses.Count == 0
                && Get<PathIcon>(bar, "FavoriteIcon").Data == bar.Icons.Favorite(true),
                "匿名收藏成功后底栏收藏状态或图标未更新");
            trace.Add(new { step = "bar-favorite-confirmed", favorite = vm.Favorite, request = favoriteRequests.LastOrDefault() });

            // This is the real ShellPage path: cover button -> OpenMusicPage -> connected artwork transition.
            await CaptureConnectedAsync("expand", Get<Button>(bar, "CoverButton"),
                () => page.Visibility == Visibility.Visible && page.IsLoaded && page.ArtworkImage.Source is not null);
            Require(ReferenceEquals(page.ViewModel, vm) && ReferenceEquals(bar.ViewModel, vm),
                "底栏和播放页未共用同一音乐会话");
            await UntilAsync(() => !page.IsArtworkConnected);
            await SaveSettledFrameAsync(page, "music-motion-artwork-expanded-render.png");
            await CheckLyricProgressAsync();
            await CheckPageInputAsync(animated: true);
            Require(AutomationProperties.GetName(pageFavorite) == MusicPlayerBar.FavoriteLabel(true)
                && GlyphPulse.CurrentBoard(pageFavoriteIcon) is null, "展开后收藏可访问名称未同步或重弹");
            Invoke(pageFavorite);
            await UntilAsync(() => !vm.Favorite && GlyphPulse.CurrentBoard(pageFavoriteIcon) is not null);
            Require(favoriteRequests.SequenceEqual(["POST " + tracks[0].Id, "DELETE " + tracks[0].Id])
                && GlyphPulse.CurrentBoard(barFavoriteIcon) is null && pageFavoriteIcon.Data == page.Icons.Favorite(false)
                && AutomationProperties.GetName(pageFavorite) == MusicPlayerBar.FavoriteLabel(false), "整页取消收藏没有独立确认");
            trace.Add(new { step = "page-unfavorite-confirmed", favorite = vm.Favorite, request = favoriteRequests[^1] });
            await UntilAsync(() => GlyphPulse.CurrentBoard(pageFavoriteIcon) is null);
            Require(barPulses.Count == 1 && pagePulses.Count == 1, "底栏与整页收藏确认次数错误");

            var pagePause = Get<Button>(page, "PlayButton");
            var pagePauseGlyph = Get<MorphingStateGlyph>(page, "PauseGlyph");
            var pageVolumeGlyph = Get<MorphingStateGlyph>(page, "VolumeGlyph");
            await UntilAsync(() => pagePauseGlyph.Glyphs.Count == 2 && pageVolumeGlyph.Glyphs.Count == 2);
            RequireSettledGlyph(pagePauseGlyph, false, "播放页初始暂停图标");
            Invoke(pagePause);
            await UntilAsync(() => vm.Paused && pagePauseGlyph.IsAnimating && pagePauseGlyph.IsAlternate);
            RequireSettledGlyph(barPauseGlyph, true, "播放页暂停后底栏同步状态");
            await SaveReturnFrameAsync(shell, "music-motion-page-pause-render.png");
            await UntilAsync(() => !pagePauseGlyph.IsAnimating && pagePauseGlyph.Progress >= 0.999);
            RequireSettledGlyph(pagePauseGlyph, true, "播放页暂停落定图标");

            await VerifyMusicVolumeAsync(page, "page");

            // CurrentKey drives the actual old-image crossfade and title reveal on both surfaces.
            var pageTitle = Get<TextBlock>(page, "TrackTitle");
            var barTitle = Get<TextBlock>(bar, "TrackTitle");
            var previousHandle = backend.Handle;
            var oldPageCover = page.ArtworkImage.Source;
            var nextButton = Get<Button>(page, "NextButton");
            var transitionWatch = Stopwatch.StartNew();
            Invoke(nextButton);
            // 曲名和封面分别在绑定与解码完成时启动。先观察到的时钟立即取样，不等另一条短动画。
            double? coverAtMs = null, titleAtMs = null;
            async Task SampleCoverAsync()
            {
                await UntilAsync(() => page.CoverFade is not null && page.ArtworkImage.Source is not null
                    && ReferenceEquals(page.FormerArtwork.Source, oldPageCover));
                coverAtMs = transitionWatch.Elapsed.TotalMilliseconds;
                await SampleLibraryMotionAsync("切歌封面", page.FormerArtwork, () => page.FormerArtwork.Opacity, page.CoverFade);
            }
            async Task SampleTitleAsync()
            {
                await UntilAsync(() => pageTitle.Text == tracks[1].Name && HomeMotion.CurrentBoard(pageTitle) is not null);
                titleAtMs = transitionWatch.Elapsed.TotalMilliseconds;
                await SampleLibraryMotionAsync("切歌标题", pageTitle, () => ((TranslateTransform)pageTitle.RenderTransform).Y);
            }
            await Task.WhenAll(SampleCoverAsync(), SampleTitleAsync());
            await UntilAsync(() => vm.CurrentKey == tracks[1].IdentityKey && vm.Title == tracks[1].Name
                && pageTitle.Text == tracks[1].Name && barTitle.Text == tracks[1].Name);
            Require(!ReferenceEquals(oldPageCover, page.ArtworkImage.Source), "切歌后播放页仍显示旧曲封面");
            trace.Add(new
            {
                step = "next-track-title-and-cover-transition",
                currentKey = vm.CurrentKey,
                title = pageTitle.Text,
                retainedFormerCover = coverAtMs.HasValue,
                titleBoardSeen = titleAtMs.HasValue,
                coverAtMs,
                titleAtMs,
                elapsedMilliseconds = transitionWatch.ElapsedMilliseconds,
                oldCover = oldPageCover?.GetType().Name,
                newCover = page.ArtworkImage.Source?.GetType().Name
            });
            await SaveReturnFrameAsync(shell, "music-motion-next-track-render.png");
            await UntilAsync(() => page.FormerArtwork.Source is null && bar.FormerArtwork.Source is null
                && HomeMotion.CurrentBoard(pageTitle) is null && HomeMotion.CurrentBoard(barTitle) is null, attempts: 20);
            await UntilAsync(() => backend.Handle is { } current && !ReferenceEquals(current, previousHandle)
                && current.Listening.Task.IsCompleted);
            backend.Handle!.PublishVolume(vm.Volume);
            await UntilAsync(() => !vm.Preparing);

            // A failed favorite write must not change the state or run the success-only pulse.
            failFavoriteFor = tracks[1].Id;
            Require(!vm.Favorite && tracks[1].UserData?.IsFavorite != true
                && GlyphPulse.CurrentBoard(pageFavoriteIcon) is null,
                "失败收藏前页面状态或图标动画未清空");
            Invoke(pageFavorite);
            await UntilAsync(() => failedFavorites == 1 && !vm.Favorite
                && tracks[1].UserData?.IsFavorite != true);
            await UntilAsync(() => Get<InfoBar>(shell, "Toast") is { IsOpen: true, Severity: InfoBarSeverity.Error }
                && !Get<bool>(vm, "_favoriteBusy"));
            Require(GlyphPulse.CurrentBoard(pageFavoriteIcon) is null
                && Get<PathIcon>(page, "FavoriteIcon").Data == page.Icons.Favorite(false),
                "匿名收藏失败后错误播放了成功动画或图标变成已收藏");
            trace.Add(new { step = "page-favorite-failure-no-pulse", failedFavorites, favorite = vm.Favorite });
            await SaveReturnFrameAsync(shell, "music-motion-favorite-failure-render.png");
            var notice = Get<InfoBar>(shell, "Toast");
            if (notice.IsOpen)
            {
                Invoke(Descendants(notice).OfType<Button>().Single(button => button.Name == "CloseButton"));
                await UntilAsync(() => !notice.IsOpen);
            }

            // Reverse connected artwork transition is triggered by the real page collapse button.
            await CaptureConnectedAsync("collapse", Get<Button>(page, "CollapseButton"),
                () => bar.Visibility == Visibility.Visible && bar.ArtworkImage.Source is not null);
            await UntilAsync(() => page.Visibility == Visibility.Collapsed && !page.IsArtworkConnected);
            Require(!page.IsHitTestVisible && !page.IsTabStop && HitsButton(Get<Button>(bar, "CoverButton")),
                "正常收起后旧播放页仍接收输入或底栏入口未恢复命中");
            failFavoriteFor = null;
            pendingFavorite = Pending<HttpResponseMessage>();
            Invoke(barFavorite);
            await UntilAsync(() => favoriteRequests.Count == 4 && Get<bool>(vm, "_favoriteBusy"));
            Require(favoriteRequests[^1] == "POST " + tracks[1].Id && GlyphPulse.CurrentBoard(barFavoriteIcon) is null,
                "底栏待确认曲目不正确或提前回弹");
            previousHandle = backend.Handle;
            Invoke(Get<Button>(bar, "PreviousButton"));
            await UntilAsync(() => vm.CurrentKey == tracks[0].IdentityKey && bar.ArtworkImage.Source is not null
                && backend.Handle is { } restored && !ReferenceEquals(restored, previousHandle) && restored.Listening.Task.IsCompleted);
            backend.Handle!.PublishVolume(vm.Volume);
            Invoke(Get<Button>(bar, "CoverButton"));
            await UntilAsync(() => page.Visibility == Visibility.Visible && bar.Visibility == Visibility.Collapsed);
            pendingFavorite.SetResult(Json(new EmbyUserData { IsFavorite = true }));
            await UntilAsync(() => !Get<bool>(vm, "_favoriteBusy") && !vm.Preparing && !page.IsArtworkConnected);
            Require(!vm.Favorite && GlyphPulse.CurrentBoard(pageFavoriteIcon) is null && GlyphPulse.CurrentBoard(barFavoriteIcon) is null
                && pageFavoriteIcon.Data == page.Icons.Favorite(false) && AutomationProperties.GetName(pageFavorite) == MusicPlayerBar.FavoriteLabel(false),
                "底栏上一曲的收藏回执污染了展开后的新曲目");
            trace.Add(new { step = "bar-favorite-late-after-track-and-expand", vm.CurrentKey, vm.Favorite });
            await MusicBackdropAsync(shell, page, tracks, backend, delayedArt, trace);

            // App-level animation-off path: do not touch the Windows preference; state and endpoint must settle now.
            HomeMotion.ApplyPreference(false);
            Require(!HomeMotion.AnimationsEnabled, "探针未能关闭应用自身的动画偏好");
            Invoke(Get<Button>(bar, "PauseButton"));
            await UntilAsync(() => vm.Paused && !barPauseGlyph.IsAnimating && barPauseGlyph.Progress == 1);
            RequireSettledGlyph(barPauseGlyph, true, "应用动画关闭时底栏暂停图标");
            Invoke(Get<Button>(bar, "VolumeButton"));
            await UntilAsync(() => Get<Button>(bar, "VolumeButton").Flyout.IsOpen);
            try
            {
                var mute = Get<Button>(Get<MusicVolumePanel>(bar, "VolumePanel"), "MuteButton");
                Invoke(mute);
                await UntilAsync(() => vm.Muted && !barVolumeGlyph.IsAnimating && barVolumeGlyph.Progress >= 0.999);
                RequireSettledGlyph(barVolumeGlyph, true, "应用动画关闭时静音图标");
                RequireSettledGlyph(pageVolumeGlyph, true, "应用动画关闭时播放页同步静音图标");
            }
            finally { Get<Button>(bar, "VolumeButton").Flyout.Hide(); }
            Invoke(Get<Button>(bar, "CoverButton"));
            await UntilAsync(() => page.Visibility == Visibility.Visible && !page.IsArtworkConnected);
            Require(!Get<MorphingStateGlyph>(page, "PauseGlyph").IsAnimating,
                "应用动画关闭后播放键仍在播放动画");
            await SaveReturnFrameAsync(shell, "music-motion-app-animation-off-render.png");
            await CheckPageInputAsync(animated: false);
            Invoke(Get<Button>(bar, "StopButton"));
            await UntilAsync(() => !vm.Visible && bar.Visibility == Visibility.Collapsed && vm.CurrentKey == "");
            Require(page.AmbientFade is null && Get<Image>(page, "FormerAmbient").Source is null
                && Get<Image>(page, "Ambient").Source is null, "停止后仍保留氛围图");
            Require(barPulses.Count == 1 && pagePulses.Count == 1 && favoriteRequests.Count == 4,
                "失败、切歌或迟到回执导致了额外的收藏动画或写入");

            workflowCompleted = true;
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
                CompositionTarget.Rendering -= ObserveFavorites;
                HomeMotion.ApplyPreference(false);
                pendingFavorite.TrySetCanceled();
                delayedArt.Release.TrySetResult(true);
                page.Close();
                Get<Button>(bar, "VolumeButton").Flyout.Hide();
                await vm.StopAsync();
                if (playing is not null) await playing.WaitAsync(TimeSpan.FromSeconds(5));
                bar.Release();
                page.Release();
                Require(!page.IsArtworkConnected && page.CoverFade is null && page.FormerArtwork.Source is null
                    && bar.FormerArtwork.Source is null, "关闭音乐界面后仍持有动效或旧封面");
                await playback.ShutdownAsync();
            }
            finally
            {
                _root.Children.Remove(shell);
                HomeMotion.ApplyPreference(originalMotion);
                await WritePerformanceEvidenceAsync("music-motion.json", new
                {
                    input = "actual MusicPlayerBar/MusicPlayerPage controls via ButtonAutomationPeer.Invoke and RangeValueProvider.SetValue",
                    workflowCompleted,
                    failure,
                    trace,
                    favoriteRequests,
                    observedBarPulses = barPulses.Count,
                    observedPagePulses = pagePulses.Count,
                    failedFavorites,
                    anonymousTracks = tracks.Select(track => new { track.Id, track.Name, track.ImageTags }).ToArray(),
                    realNetwork = false,
                    nativePlayback = false,
                    systemInput = false,
                    windowsAnimationPreferenceChanged = false,
                    appPreferenceRestored = HomeMotion.PreferenceEnabled == originalMotion
                });
            }
        }

        bool HitsButton(Button button)
        {
            var center = button.TransformToVisual(_root).TransformPoint(new(button.ActualWidth / 2, button.ActualHeight / 2));
            return VisualTreeHelper.FindElementsInHostCoordinates(center, _root).Contains(button);
        }

        async Task CheckPageInputAsync(bool animated)
        {
            var motion = Get<SurfaceMotion>(page, "_motion");
            var play = Get<Button>(page, "PlayButton");
            var collapse = Get<Button>(page, "CollapseButton");
            var expand = Get<Button>(bar, "CoverButton");
            var popup = Get<Button>(page, animated ? "QueueButton" : "VolumeButton");
            await UntilAsync(() => motion.IsShown && !motion.IsAnimating && !page.IsArtworkConnected && HitsButton(play));
            var handle = backend.Handle!;
            var commands = handle.Commands.Count;
            Invoke(popup);
            await UntilAsync(() => popup.Flyout.IsOpen);

            // 紧跟外壳已有的收起回调，记录输入移交的同一拍。轮询会漏掉短退场的首帧。
            var observed = Pending<bool>();
            Storyboard? exit = null;
            void ObserveCollapse()
            {
                exit = motion.CurrentBoard;
                exit?.Pause();
                var closed = !page.IsHitTestVisible && !page.IsTabStop && !motion.IsShown
                    && bar.Visibility == Visibility.Visible && bar.IsHitTestVisible;
                trace.Add(new
                {
                    step = "page-input-exit",
                    animated,
                    closed,
                    visible = page.Visibility.ToString(),
                    page.Opacity,
                    page.IsHitTestVisible,
                    page.IsTabStop,
                    motion.IsAnimating
                });
                observed.TrySetResult(closed && (animated
                    ? page.Visibility == Visibility.Visible && exit is not null
                    : page.Visibility == Visibility.Collapsed && exit is null && !page.IsArtworkConnected));
            }
            page.CollapseRequested += ObserveCollapse;
            try
            {
                Invoke(collapse);
                Require(await observed.Task.WaitAsync(TimeSpan.FromSeconds(2)), "收起按钮返回时音乐整页还可交互或没有同步落定");
            }
            finally { page.CollapseRequested -= ObserveCollapse; }

            await UntilAsync(() => !popup.Flyout.IsOpen && HitsButton(expand));
            await SettleUnexpectedPopupsAsync([]);
            Require(ReferenceEquals(FocusManager.GetFocusedElement(_root.XamlRoot), expand), "收起后焦点没有回到播放栏封面");
            Require(ReferenceEquals(handle, backend.Handle) && commands == handle.Commands.Count, "收起时误发播放命令");
            if (!animated)
            {
                await SaveProbeScreenAsync("music-motion-exit-disabled-screen.png");
                return;
            }

            foreach (var ms in new[] { 0, SurfaceMotion.ExitMilliseconds / 2 })
            {
                exit!.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                await SaveProbeScreenAsync($"music-motion-exit-{ms:000}-screen.png");
                var oldHit = HitsButton(play);
                var newHit = HitsButton(expand);
                trace.Add(new { step = "page-input-fading", ms, page.Opacity, oldHit, newHit });
                Require(!oldHit && newHit && !page.IsHitTestVisible && !page.IsTabStop && !popup.Flyout.IsOpen
                    && (ms == 0 ? page.Opacity >= 0.999 : page.Opacity is > 0 and < 1),
                    "退场中旧整页仍可点、底栏未接手或透明度不正确");
            }

            var reversingFrom = page.Opacity;
            Invoke(expand);
            await UntilAsync(() => motion.IsShown && page.IsHitTestVisible && page.IsTabStop && HitsButton(play));
            var enter = motion.CurrentBoard;
            Require(enter != exit && enter?.Children[0] is DoubleAnimation { From: { } start }
                && Math.Abs(reversingFrom - start) < 0.01, "中途重开没有从退场透明度接续");
            await UntilAsync(() => !motion.IsAnimating && !page.IsArtworkConnected);
            Require(page.Visibility == Visibility.Visible && bar.Visibility == Visibility.Collapsed && HitsButton(play)
                && ReferenceEquals(FocusManager.GetFocusedElement(_root.XamlRoot), collapse)
                && handle.Commands.Count == commands, "中途重开后旧退场收掉了整页、抢走焦点或误发命令");
            trace.Add(new { step = "page-input-reopened", reversingFrom, page.Opacity, page.IsHitTestVisible, page.IsTabStop });
            await SaveProbeScreenAsync("music-motion-exit-reopened-screen.png");
        }

        async Task CheckLyricProgressAsync()
        {
            var list = Get<ListView>(page, "LyricsList");
            TextBlock? Line(int index) => list.ContainerFromIndex(index) is ListViewItem item
                ? Descendants(item).OfType<TextBlock>().SingleOrDefault(line => line.Text == vm.Lyrics[index].Text)
                : null;
            await UntilAsync(() => vm.Lyrics.Count == 2 && list.ActualWidth > 0);
            backend.Handle!.PublishPosition(1);
            await UntilAsync(() => vm.ActiveLyric == vm.Lyrics[0]);
            await LayoutAsync(list);
            trace.Add(new
            {
                step = "lyric-template",
                active = vm.ActiveLyric?.Text,
                root = (list.ContainerFromIndex(0) as ListViewItem)?.ContentTemplateRoot?.GetType().Name,
                first = Line(0)?.Text,
                second = Line(1)?.Text
            });
            Require(Line(0) is { IsLoaded: true } && Line(1) is { IsLoaded: true }, "歌词模板未呈现两行文字");
            var first = Line(0)!;
            var second = Line(1)!;
            bool AtRest() => LyricMotion.CurrentBoard(first) is null && LyricMotion.CurrentBoard(second) is null
                && Math.Abs(first.Opacity - vm.Lyrics[0].ActiveOpacity) < 0.001
                && Math.Abs(second.Opacity - vm.Lyrics[1].ActiveOpacity) < 0.001;
            await UntilAsync(AtRest);
            var bright = first.Opacity;
            var dim = second.Opacity;
            Require(bright > dim && bright == 1, "歌词未显示首句高亮");
            await CaptureAsync("before");
            backend.Handle!.PublishPosition(9);
            await UntilAsync(() => vm.ActiveLyric == vm.Lyrics[1]);
            var fadeOut = LyricMotion.CurrentBoard(first);
            var fadeIn = LyricMotion.CurrentBoard(second);
            Require(fadeOut is not null && fadeIn is not null, "进度换句时两个可见歌词行未同时交接");
            fadeOut!.Pause();
            fadeIn!.Pause();
            foreach (var ms in new[] { 0, 80 })
            {
                fadeOut.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                fadeIn.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                await Task.Delay(60);
                await CaptureAsync($"{ms:000}");
            }
            var previous = first.Opacity;
            var next = second.Opacity;
            Require(previous > dim && previous < bright && next > dim && next < bright
                && Math.Abs(previous + next - bright - dim) < 0.01, "歌词中间帧没有一明一暗地交接");
            backend.Handle.PublishPosition(0);
            await UntilAsync(() => vm.ActiveLyric == vm.Lyrics[0]);
            var returning = LyricMotion.CurrentBoard(first);
            var leaving = LyricMotion.CurrentBoard(second);
            trace.Add(new
            {
                step = "lyric-reverse-start",
                first = first.Opacity,
                second = second.Opacity,
                sameRows = ReferenceEquals(first, Line(0)) && ReferenceEquals(second, Line(1)),
                returnFrom = (returning?.Children[0] as DoubleAnimation)?.From,
                leaveFrom = (leaving?.Children[0] as DoubleAnimation)?.From
            });
            Require(returning is not null && leaving is not null && returning != fadeOut && leaving != fadeIn,
                "切回首句未接续明暗过渡");
            returning!.Pause();
            leaving!.Pause();
            returning.SeekAlignedToLastTick(TimeSpan.Zero);
            leaving.SeekAlignedToLastTick(TimeSpan.Zero);
            await Task.Delay(60);
            await CaptureAsync("reverse");
            Require(Math.Abs(first.Opacity - previous) < 0.01 && Math.Abs(second.Opacity - next) < 0.01,
                "切回首句时歌词亮度跳变");
            HomeMotion.ApplyPreference(false);
            Require(AtRest() && first.Opacity == bright, "关闭动效后歌词未回到绑定值");
            backend.Handle.PublishPosition(9);
            await UntilAsync(() => vm.ActiveLyric == vm.Lyrics[1]);
            Require(AtRest() && second.Opacity == bright, "关闭动效后歌词仍渐变或未换句");
            await CaptureAsync("disabled");
            HomeMotion.ApplyPreference(true);
            backend.Handle.PublishPosition(0);
            await UntilAsync(() => vm.ActiveLyric == vm.Lyrics[0] && AtRest());
            await CaptureAsync("settled");

            async Task CaptureAsync(string state)
            {
                trace.Add(new { step = "lyric-" + state, first = first.Opacity, second = second.Opacity, active = vm.ActiveLyric?.Text });
                await SaveProbeScreenAsync($"music-lyric-{state}-screen.png");
            }
        }

        async Task CaptureConnectedAsync(string direction, Button button, Func<bool> ready)
        {
            // 原生关联动画只能在实屏取证。置顶和弹层退出先完成，在按钮操作前就开始观察渲染帧。
            var window = _window!;
            var previous = window.TopMost;
            var captured = Pending<CompositionPlaybackProbe.MotionScreenFrame>();
            var clock = new Stopwatch();
            double? first = null;
            void ReadConnected(object? sender, RenderedEventArgs args)
            {
                if (captured.Task.IsCompleted) return;
                try
                {
                    if (!page.IsArtworkConnected)
                    {
                        Require(first is null, "关联动画已结束，未能取得中间帧：" + direction);
                        return;
                    }
                    var now = clock.Elapsed.TotalMilliseconds;
                    first ??= now;
                    if (now - first.Value < 48 || !ready()) return;
                    RequireIslandMatchesClient();
                    Require(OpenProbePopups().Length == 0, "关联动画采样受到浮层遮挡");
                    var frame = CompositionPlaybackProbe.CaptureMotionFrame(window.Handle, clock.ElapsedMilliseconds, null);
                    Require(frame.Pixels.Stable && page.IsArtworkConnected && ready(), "捕获音乐封面时窗口或关联状态变化");
                    trace.Add(new
                    {
                        step = direction == "expand" ? "bar-to-page-connected-artwork" : "page-to-bar-connected-artwork",
                        connected = page.IsArtworkConnected,
                        firstMs = first,
                        captureMs = now,
                        barVisible = bar.Visibility.ToString(),
                        source = (direction == "expand" ? bar.ArtworkImage : page.ArtworkImage).Source?.GetType().Name,
                        target = (direction == "expand" ? page.ArtworkImage : bar.ArtworkImage).Source?.GetType().Name
                    });
                    captured.TrySetResult(frame);
                }
                catch (Exception error) { captured.TrySetException(error); }
            }
            try
            {
                window.TopMost = true;
                await SettleUnexpectedPopupsAsync([]);
                await WaitForDiagnosticsFrameAsync();
                RequireIslandMatchesClient();
                Require(!page.IsArtworkConnected, "前一段封面关联仍在运行");
                CompositionTarget.Rendered += ReadConnected;
                clock.Start();
                Invoke(button);
                var frame = await captured.Task.WaitAsync(TimeSpan.FromSeconds(4));
                await frame.SaveAsync(Path.Combine(_options.Paths.LogDirectory, $"music-motion-artwork-{direction}-screen.png"));
            }
            finally
            {
                CompositionTarget.Rendered -= ReadConnected;
                window.TopMost = previous;
            }
        }

        async Task VerifyMusicVolumeAsync(FrameworkElement surface, string name)
        {
            var button = Get<Button>(surface, "VolumeButton");
            var volumeGlyph = Get<MorphingStateGlyph>(surface, "VolumeGlyph");
            var panel = Get<MusicVolumePanel>(surface, "VolumePanel");
            var muteButton = Get<Button>(panel, "MuteButton");
            var muteGlyph = Get<MorphingStateGlyph>(panel, "MuteGlyph");
            var slider = MusicSlider(surface);
            var readout = Get<TextBlock>(panel, "VolumeReadout");
            Invoke(button);
            try
            {
                await UntilAsync(() => button.Flyout.IsOpen && slider.IsLoaded && muteGlyph.Glyphs.Count == 2);
                await LayoutAsync(panel);
                var range = (IRangeValueProvider)FrameworkElementAutomationPeer.CreatePeerForElement(slider)!
                    .GetPattern(PatternInterface.RangeValue);
                range.SetValue(37);
                await UntilAsync(() => vm.Volume == 37 && readout.Text == "37%"
                    && backend.Handle?.Status.Volume == 37);
                Require(!volumeGlyph.IsAlternate && !page.IsArtworkConnected,
                    $"{name}音量读数变化错误影响了静音／关联动画状态");
                var currentAudible = (PathIcon)volumeGlyph.CurrentGlyph!;
                Require(currentAudible.Data == page.Icons.Audible(37), $"{name}音量图标没有按音量更新声波状态");
                trace.Add(new { step = name + "-audible-volume", value = vm.Volume, glyph = GlyphEvidence(name + "-audible", volumeGlyph) });
                await SaveReturnFrameAsync(shell, $"music-motion-{name}-audible-render.png");

                // 轮询可能只读到两端的 0 或错过 150ms 内的共同帧。按提交帧记录，两个图标必须真正在交接。
                var bottomGlyph = Get<MorphingStateGlyph>(bar, "VolumeGlyph");
                var paired = Pending<bool>();
                var clock = Stopwatch.StartNew();
                var frames = new List<object>();
                trace.Add(new { step = name + "-mute-frames", frames });
                void ReadPair(object? sender, RenderedEventArgs args)
                {
                    var changed = vm.Muted && volumeGlyph.IsAlternate && muteGlyph.IsAlternate && bottomGlyph.IsAlternate;
                    var surfaceProgress = volumeGlyph.Progress;
                    var panelProgress = muteGlyph.Progress;
                    frames.Add(new { ms = clock.Elapsed.TotalMilliseconds, changed, surfaceProgress, panelProgress });
                    if (!changed || paired.Task.IsCompleted) return;
                    if (volumeGlyph.IsAnimating && muteGlyph.IsAnimating
                        && MotionProbeEvidence.MutePairInFlight(surfaceProgress, panelProgress))
                    {
                        trace.Add(new
                        {
                            step = name + "-muted-in-flight",
                            surface = GlyphEvidence(name + "-volume", volumeGlyph),
                            panel = GlyphEvidence(name + "-mute", muteGlyph)
                        });
                        paired.TrySetResult(true);
                    }
                    else if (!volumeGlyph.IsAnimating && !muteGlyph.IsAnimating) paired.TrySetResult(false);
                }
                CompositionTarget.Rendered += ReadPair;
                try
                {
                    Invoke(muteButton);
                    Require(await paired.Task.WaitAsync(TimeSpan.FromSeconds(2)),
                        $"{name}音量按钮与浮层静音键没有同步形变中间帧");
                    await SaveReturnFrameAsync(shell, $"music-motion-{name}-muted-render.png");
                    await UntilAsync(() => !volumeGlyph.IsAnimating && !muteGlyph.IsAnimating);
                }
                finally { CompositionTarget.Rendered -= ReadPair; }
                RequireSettledGlyph(volumeGlyph, true, name + "音量按钮静音落定");
                RequireSettledGlyph(muteGlyph, true, name + "浮层静音键落定");
                RequireSettledGlyph(Get<MorphingStateGlyph>(bar, "VolumeGlyph"), true, name + "底栏同步静音落定");

                // Rapidly reverse the same state using the real flyout button and verify the command is not delayed.
                var muteCommandCount = backend.Handle!.Commands.Count;
                Invoke(muteButton);
                Invoke(muteButton);
                await UntilAsync(() => backend.Handle.Commands.Count >= muteCommandCount + 2
                    && vm.Muted && volumeGlyph.IsAlternate && !volumeGlyph.IsAnimating
                    && Math.Abs(volumeGlyph.Progress - 1) < 0.001);
                RequireSettledGlyph(muteGlyph, true, name + "静音连续快速操作");
                trace.Add(new { step = name + "-rapid-mute-toggle", muted = vm.Muted, commands = backend.Handle.Commands.Count });
                await SaveReturnFrameAsync(shell, $"music-motion-{name}-rapid-mute-render.png");
            }
            finally { button.Flyout.Hide(); }
            await UntilAsync(() => !button.Flyout.IsOpen);
        }
    }

    private static void Invoke(Button button)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
        Require(button.IsEnabled && peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider,
            "动效探针的真实按钮缺少可用 Invoke：" + button.Name);
        ((IInvokeProvider)peer!.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    private static void RequireSettledGlyph(MorphingStateGlyph glyph, bool alternate, string step)
    {
        var selected = alternate ? 1 : 0;
        Require(glyph.IsAlternate == alternate && !glyph.IsAnimating
            && Math.Abs(glyph.Progress - (alternate ? 1 : 0)) < 0.001
            && glyph.Glyphs.Count == 2 && ReferenceEquals(glyph.CurrentGlyph, glyph.Glyphs[selected])
            && glyph.Glyphs[selected].Opacity >= 0.999 && glyph.Glyphs[1 - selected].Opacity <= 0.001,
            step + "未落在正确且可见的双端点图标状态");
        if (glyph.IsTransport)
            Require(glyph.MorphPath is not null && glyph.MorphPath.Visibility == Visibility.Collapsed,
                step + "的播放键形变路径没有在终态收起");
    }

    private static object GlyphEvidence(string step, MorphingStateGlyph glyph) => new
    {
        step,
        glyph.IsAlternate,
        glyph.IsTransport,
        glyph.IsAnimating,
        glyph.Progress,
        current = glyph.CurrentGlyph?.GetType().Name,
        opacity = glyph.Glyphs.Select(element => element.Opacity).ToArray(),
        morphVisibility = glyph.MorphPath?.Visibility.ToString()
    };
}
