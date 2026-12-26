using System.Net;
using System.Text.Json;
using Momoka.Emby;
using Momoka.Music;
using Momoka.Playback;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // UIA 只操作真实分区、搜索与重试控件。第一份专辑响应在服务边界挂起，等用户切回且滚到底后才放行。
    private async Task MusicSectionMotionAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var server = new MusicPagingProbeServer { Total = MusicCatalog.PageSize };
        var first = Pending<CancellationToken>();
        var release = Pending<bool>();
        var returned = Pending<bool>();
        var failRefresh = false;
        var filtered = new MusicPagingProbeServer { Total = 3 };
        fixture.Transport.Reply = async (request, token) =>
        {
            if (Query(request, "SearchTerm") == "probe") return await filtered.ReplyAsync(request, token);
            var response = await server.ReplyAsync(request, token);
            if (!response.IsSuccessStatusCode) return response;
            if (Query(request, "IncludeItemTypes") == EmbyItemType.MusicAlbum && first.TrySetResult(token))
            {
                await release.Task;
                returned.TrySetResult(true);
            }
            else if (failRefresh)
            {
                failRefresh = false;
                response.Dispose();
                return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("anonymous failure") };
            }
            return response;
        };

        var preference = HomeMotion.PreferenceEnabled;
        var frame = AddProbeFrame();
        var samples = new List<object>();
        try
        {
            HomeMotion.ApplyPreference(true);
            ResizeProbeClient(1100, 760);
            var request = fixture.LibraryRoot("音乐分区", "music-section", "music", fixture.Session.Capture());
            Require(frame.Navigate(typeof(MusicLibraryPage), request), "音乐分区页未导航");
            var page = (MusicLibraryPage)frame.Content;
            var model = page.ViewModel;
            await UntilAsync(() => model.IsReady && model.Rows.Count == MusicCatalog.PageSize);
            await LayoutAsync(page);
            var wall = Get<Grid>(page, "WallHost");
            var tracks = Get<Grid>(page, "TrackView");
            var count = Get<TextBlock>(page, "MusicCount");
            var notice = Get<InfoBar>(page, "Notice");
            var input = Get<AutoSuggestBox>(page, "MusicSearch");
            var tabs = Enum.GetValues<MusicSection>().ToDictionary(section => section,
                section => Get<ToggleButton>(page, section + "Tab"));
            var animated = HomeMotion.AnimationsEnabled;

            static bool Settled(Grid host) => HomeMotion.CurrentBoard(host) is null && host.Opacity == 1
                && (host.RenderTransform as TranslateTransform)?.Y is null or 0;
            void Record(string phase, Grid host) => samples.Add(new
            {
                phase,
                section = model.Section.ToString(),
                host = host.Name,
                rows = model.Rows.Count,
                count = count.Text,
                error = notice.IsOpen,
                active = HomeMotion.CurrentBoard(host) is not null,
                opacity = host.Opacity,
                offsetY = (host.RenderTransform as TranslateTransform)?.Y ?? 0,
                selected = tabs.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key.ToString()).ToArray()
            });
            void Toggle(MusicSection section)
            {
                var tab = tabs[section];
                Require(tab.IsLoaded && tab.ActualWidth > 0 && tab.Focus(FocusState.Keyboard), $"{section} 无法键盘聚焦");
                ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(tab)!.GetPattern(PatternInterface.Toggle)).Toggle();
            }
            async Task<Storyboard?> SelectAsync(MusicSection section)
            {
                var host = MusicCatalog.UsesCoverWall(section) ? wall : tracks;
                var previous = HomeMotion.CurrentBoard(host);
                Toggle(section);
                await UntilAsync(() => model.Section == section && !model.Busy && tabs[section].IsChecked == true
                    && (!HomeMotion.AnimationsEnabled || HomeMotion.CurrentBoard(host) is { } board && !ReferenceEquals(board, previous)));
                var current = HomeMotion.CurrentBoard(host);
                current?.Pause();
                Require(tabs.Values.Count(tab => tab.IsChecked == true) == 1 && model.Rows.Count > 0
                    && host.Visibility == Visibility.Visible && Settled(host == wall ? tracks : wall)
                    && (current is not null) == HomeMotion.AnimationsEnabled, $"{section} 选中、内容或入场状态错误");
                Record("selected", host);
                return current;
            }

            Require(Settled(tracks) && tabs[MusicSection.Tracks].IsChecked == true, "初次加载重复入场或歌曲未选中");
            Toggle(MusicSection.Albums);
            var old = await first.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Require(model.Busy && count.Text.Length == 0, "专辑首次加载仍显示歌曲计数");
            var artistBoard = await SelectAsync(MusicSection.Artists);
            var albumBoard = await SelectAsync(MusicSection.Albums);
            Require(old.IsCancellationRequested && (artistBoard is null || !ReferenceEquals(artistBoard, albumBoard)),
                "专辑折返未取消旧请求或旧入场");
            if (albumBoard is not null)
            {
                double previousOpacity = -1;
                foreach (var (phase, ms) in new[] { ("start", 0), ("middle", 52) })
                {
                    albumBoard.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                    await WaitForDiagnosticsFrameAsync();
                    await SaveProbeScreenAsync($"music-section-{phase}-screen.png");
                    Record(phase, wall);
                    Require(wall.Opacity > previousOpacity && wall.Opacity < 1, $"专辑{phase}帧未渐显");
                    var y = (wall.RenderTransform as TranslateTransform)?.Y ?? 0;
                    Require(ms == 0 ? Math.Abs(wall.Opacity - .68) < .01 && Math.Abs(y - 4) < .01
                        : wall.Opacity is > .90 and < .99 && y is > 0 and < 1,
                        $"专辑 {ms} ms 帧透明度 {wall.Opacity:F3}、位移 {y:F2}，首帧应可读，52 ms 后位移应不足 1 DIP");
                    previousOpacity = wall.Opacity;
                }
                albumBoard.Resume();
            }
            await UntilAsync(() => Settled(wall));
            Record("end", wall);
            await SaveProbeScreenAsync("music-section-end-screen.png");
            var scroll = Get<ItemsView>(page, "MusicWall").ScrollView ?? throw new InvalidOperationException("专辑未实现滚动宿主");
            await ScrollMusicWallAsync(scroll, true, "section-tail");
            var offset = scroll.VerticalOffset;
            var requests = server.Requests.Count;
            Toggle(MusicSection.Albums);
            release.TrySetResult(true);
            await returned.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await LayoutAsync(page);
            Require(offset > 0 && Math.Abs(offset - scroll.VerticalOffset) < 1 && server.Requests.Count == requests
                && tabs[MusicSection.Albums].IsChecked == true && Settled(wall), "重复点击或旧回包重置了滚位、选中或入场");
            var retained = scroll.VerticalOffset;

            await SelectAsync(MusicSection.Playlists);
            failRefresh = true;
            InvokeMusicPaging(Descendants(input).OfType<Button>().Single(button => button.Name == "QueryButton"));
            await UntilAsync(() => notice.IsOpen && !model.Busy);
            Require(Settled(wall) && count.Text.Length == 0 && model.Rows.Count == 0, "刷新失败残留计数、旧列表或入场");
            Record("failed", wall);
            await SaveProbeScreenAsync("music-section-failed-screen.png");
            InvokeMusicPaging(Get<Button>(page, "MusicRetryButton"));
            await UntilAsync(() => !notice.IsOpen && !model.Busy && model.Rows.Count == MusicCatalog.PageSize);
            Require(Settled(wall) && count.Text == MusicCatalog.CountLabel(MusicSection.Playlists, MusicCatalog.PageSize),
                "重试未恢复计数，或重复触发分区入场");
            Record("retry", wall);
            await SaveProbeScreenAsync("music-section-retry-screen.png");

            await SelectAsync(MusicSection.Tracks);
            Require(input.Focus(FocusState.Keyboard), "搜索无法聚焦");
            input.Text = "probe";
            InvokeMusicPaging(Descendants(input).OfType<Button>().Single(button => button.Name == "QueryButton"));
            await UntilAsync(() => !model.Busy && model.Rows.Count == filtered.Total);
            Require(filtered.Requests.Count == 1 && Settled(tracks), "搜索未中断入场或重复提交");
            Record("search", tracks);
            await SaveProbeScreenAsync("music-section-search-screen.png");
            HomeMotion.ApplyPreference(false);
            await SelectAsync(MusicSection.Favorites);
            Require(Settled(tracks), "关动画切换收藏后未立即落定");
            Record("disabled", tracks);
            HomeMotion.ApplyPreference(true);
            await SelectAsync(MusicSection.Albums);
            Require(frame.Navigate(typeof(Page), null, new SuppressNavigationTransitionInfo()), "音乐分区离页失败");
            await WaitForDiagnosticsFrameAsync();
            Require(Settled(wall) && Settled(tracks) && fixture.Actions.Plays == 0, "离页仍有分区入场或意外播放");
            Record("left", wall);
            await WritePerformanceEvidenceAsync("music-section.json", new
            {
                animated,
                physicalKeys = false,
                cancelled = old.IsCancellationRequested,
                offset,
                retained,
                pausedSamplesMs = animated ? new[] { 0, 52 } : [],
                samples
            });
        }
        finally
        {
            release.TrySetResult(true);
            HomeMotion.ApplyPreference(preference);
            ClearAndRemoveProbeFrame(frame, frame.Content as IShellContent, clearBackStack: true);
        }
    }

    /// <summary>Real page, finite wall host and native invoke with anonymous 81/160-item pages.</summary>
    private async Task MusicPagingAsync(bool failEntryLocator = false)
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var server = new MusicPagingProbeServer();
        fixture.Transport.Reply = server.ReplyAsync;
        var playback = new PlaybackService(fixture.Session, fixture.Settings, () => new MusicProbeBackend(),
            new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders)), allowPlayback: false);
        using var music = new MusicPlaybackViewModel(playback, fixture.Session, fixture.Images, fixture.Dispatcher, fixture.SettingsService);
        var shell = new ShellPage();
        Get<FrameworkElement>(shell, "SignIn").Visibility = Visibility.Collapsed;
        Get<FrameworkElement>(shell, "Chrome").Visibility = Visibility.Collapsed;
        var host = Get<Grid>(shell, "ContentHost");
        host.Visibility = Visibility.Visible;
        host.Padding = new Thickness(0);
        shell.MusicBarHost.Attach(music);
        Field(shell, "_music", music);
        _root.Children.Add(shell);
        var evidence = new List<object>();
        var request = new LibraryRequest
        { Services = fixture.Services, Title = "音乐分页", ParentId = "music", CollectionType = "music", Source = fixture.Session.Capture() };
        try
        {
            Require(shell.Pages.Navigate(typeof(MusicLibraryPage), request), "音乐分页页未导航");
            var page = (MusicLibraryPage)shell.Pages.Content;
            await UntilAsync(() => page.ViewModel.IsReady && page.ViewModel.Rows.Count == MusicCatalog.PageSize);
            foreach (var section in new[] { MusicSection.Albums, MusicSection.Artists, MusicSection.Playlists })
            {
                var type = section switch
                {
                    MusicSection.Albums => EmbyItemType.MusicAlbum,
                    MusicSection.Artists => EmbyItemType.MusicArtist,
                    _ => EmbyItemType.Playlist
                };
                foreach (var total in new[] { 81, 160 })
                {
                    foreach (var width in new[] { 600, 760, 1280 })
                    {
                        server.Total = total;
                        server.Requests.Clear();
                        server.FailNextMore = false;
                        await page.ViewModel.SelectAsync(section);
                        Require(page.ViewModel.Rows.Count == MusicCatalog.PageSize && page.ViewModel.MoreAvailable, "墙首屏缺少实际余页");
                        ResizeProbeClient(width, 760);
                        music.Title = "匿名音乐栏";
                        music.Duration = 180;
                        music.Visible = true;
                        await LayoutAsync(shell);
                        Call(shell, "PlaceMusicBar");
                        await LayoutAsync(shell);
                        var more = Get<Button>(page, "WallMoreButton");
                        if (failEntryLocator) AutomationProperties.SetAutomationId(more, "MusicPagingWrongLocator");
                        Require(Descendants(page).OfType<Button>().SingleOrDefault(button => AutomationProperties.GetAutomationId(button) == "MusicWallLoadMore") == more,
                            "分页按钮的原生自动化定位失效");
                        Require(more.Visibility == Visibility.Visible && more.ActualWidth > 0 && more.ActualHeight > 0,
                            "封面墙分页按钮未渲染");
                        Require(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(more)) && more.Focus(FocusState.Keyboard),
                            "分页按钮缺少名称或不能键盘聚焦");
                        var point = more.TransformToVisual(page).TransformPoint(new());
                        var moreHeight = more.ActualHeight;
                        var barPoint = shell.MusicBarHost.TransformToVisual(page).TransformPoint(new());
                        Require(point.X >= -0.5 && point.X + more.ActualWidth <= page.ActualWidth + 0.5
                            && point.Y >= -0.5 && point.Y + more.ActualHeight <= barPoint.Y + 0.5,
                            "分页按钮越过页面或被悬浮播放栏覆盖");
                        Require(more.Margin.Bottom >= shell.MusicBarHost.ActualHeight + 32
                            && Get<ItemsView>(page, "MusicWall").Padding.Bottom >= shell.MusicBarHost.ActualHeight + 64,
                            "分页按钮/墙滚动区的音乐栏避让没有同步");
                        var first = page.ViewModel.Rows[0];
                        var showFailure = section == MusicSection.Playlists && total == 160 && width == 760;
                        if (showFailure)
                        {
                            server.FailNextMore = true;
                            InvokeMusicPaging(more);
                            await UntilAsync(() => !page.ViewModel.Busy);
                            await LayoutAsync(page);
                            Require(page.ViewModel.Rows.Count == MusicCatalog.PageSize && ReferenceEquals(first, page.ViewModel.Rows[0])
                                && page.ViewModel.NoticeOpen && page.ViewModel.MoreAvailable && more.Visibility == Visibility.Visible,
                                "余页失败丢失旧列表、错误或重试入口");
                        }
                        InvokeMusicPaging(more);
                        await UntilAsync(() => !page.ViewModel.Busy && page.ViewModel.Rows.Count == total);
                        await LayoutAsync(page);
                        MusicPagingProbeServer.ValidateLoaded(total, page.ViewModel.Rows.Select(row => row.Item).ToArray(), page.ViewModel.MoreAvailable, type);
                        Require(ReferenceEquals(first, page.ViewModel.Rows[0]) && more.Visibility == Visibility.Collapsed,
                            "余页重建首项或末页按钮未收起");
                        Require(server.Requests.Count(entry => entry.Offset == MusicCatalog.PageSize) == (showFailure ? 2 : 1)
                            && server.Requests.All(entry => entry.Limit == MusicCatalog.PageSize), "分页请求的边界或重试次数不符");
                        // Scroll the real wall to its loaded end, then confirm the last item owns a visible/focusable container.
                        var wall = Get<ItemsView>(page, "MusicWall");
                        var scroll = wall.ScrollView ?? throw new InvalidOperationException("音乐墙没有原生滚动宿主");
                        MusicArtworkProbeRules.Viewport(Get<Grid>(page, "WallScroll").ActualHeight, scroll.ViewportHeight);
                        var scrollKey = $"paging-{section}-{total}-{width}";
                        await ScrollMusicWallAsync(scroll, true, scrollKey);
                        var lastCard = await FocusMusicItemAsync(wall, total - 1,
                            MusicPagingProbeServer.ItemId(type, total - 1), scrollKey);
                        var repeater = Descendants(wall).OfType<ItemsRepeater>().Single();
                        var last = (FrameworkElement)repeater.TryGetElement(total - 1)!;
                        var endPoint = last.TransformToVisual(scroll).TransformPoint(new());
                        evidence.Add(new
                        {
                            section = section.ToString(),
                            total,
                            width,
                            rows = page.ViewModel.Rows.Count,
                            loadMoreX = point.X,
                            loadMoreY = point.Y,
                            loadMoreHeight = moreHeight,
                            barY = barPoint.Y,
                            lastId = lastCard.Item.Id,
                            endY = endPoint.Y,
                            retry = showFailure,
                            offsetRequests = server.Requests.Select(entry => entry.Offset).ToArray(),
                            physicalKeys = false
                        });
                        if (section == MusicSection.Albums && total == 160 && width == 1280
                            || section == MusicSection.Artists && total == 81 && width == 600
                            || showFailure)
                            await SaveProbeScreenAsync($"music-paging-{section}-{total}-{width}-screen.png");
                    }
                }
            }
            music.Visible = false;
            Call(shell, "PlaceMusicBar");
            await UntilAsync(() => shell.MusicBarHost.Visibility == Visibility.Collapsed);
            Require(Get<Button>(page, "WallMoreButton").Margin.Bottom == 0 && Get<ItemsView>(page, "MusicWall").Padding.Bottom == 32,
                "音乐栏关闭后分页避让没有恢复");
            Require(!playback.IsPlaying, "分页探针意外开始播放");
            File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, "music-paging-receipt.json"), JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally
        {
            (shell.Pages.Content as IShellContent)?.Release();
            _root.Children.Remove(shell);
            await playback.ShutdownAsync();
        }
    }

    private static void InvokeMusicPaging(Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
}
