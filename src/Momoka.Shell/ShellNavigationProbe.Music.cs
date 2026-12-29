using System.ComponentModel;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Music;
using Momoka.Playback;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 独立布局检查不注入系统鼠标输入，仅导出 WinUI 渲染帧。完整音乐分区仍保留实屏与滚轮检查。
    private bool RenderMusicLayout => _options.ProbeSections?.Contains(ShellProbeSections.MusicLayout) == true
        && !_options.ProbeSections.Contains(ShellProbeSections.Music);

    private async Task MusicLayoutChecksAsync()
    {
        var section = RenderMusicLayout ? ShellProbeSections.MusicLayout : ShellProbeSections.Music;
        await CaseAsync("音乐库原序、搜索、失败重试和专辑往返", MusicLibraryOrderAsync, 60, TabSection(section));
        if (_options.ProbeSections is { Count: 1 } tabs && tabs.Contains(ShellProbeSections.PageTabs))
            await CaseAsync("音乐底栏展开与收起、两处音量面板只读核对（禁播）", MusicIdleSurfacesAsync, 30, ShellProbeSections.PageTabs);
        await CaseAsync("音乐播放页随机退出单曲循环与自然换曲", MusicModesAsync, 60, section);
        await CaseAsync("音乐播放页全窗口：浏览与系统标题栏收起，自带收起/最小化/最大化/关闭四键", MusicPlayerTitleBarAsync, 60, section);
        await CaseAsync("音乐媒体库与底部亚克力播放栏", MusicAsync, 120, section);
    }

    private Task SaveMusicLayoutAsync(string name) => RenderMusicLayout
        ? SaveSettledFrameAsync(_root, name + "-render.png")
        : SaveProbeScreenAsync(name + "-screen.png");

    private async Task MusicLibraryOrderAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        fixture.Session.TakeRestoredViews();
        var (tracks, _) = await MusicSamplesAsync(fixture);
        // 专辑卡通过 IShellActions 打开子页。导航交给真实外壳，读取仍走匿名服务。
        var shell = new ShellPage();
        shell.Attach(new MoviePilotSubtitleProbeServices(fixture.Services, shell));
        Field(shell, "_window", _window);
        _root.Children.Add(shell);
        try
        {
            await LayoutAtClientSizeAsync(shell, 1280, 900);
            await EnterSidebarAsync(shell);
            var sidebar = Get<NavigationView>(shell, "Sidebar");
            await OpenAsync("music-library-first");
            await OpenAsync("music-library-reopen");
            if (sidebar.IsPaneOpen)
            {
                Invoke(Get<Button>(shell, "NavToggleButton"));
                await UntilAsync(() => !sidebar.IsPaneOpen);
            }
            await LayoutAtClientSizeAsync(shell, 600, 560);
            await CheckAsync("music-library-minimum");
            await LayoutAtClientSizeAsync(shell, 360, 900);
            Require(shell.ActualWidth <= 361 && !sidebar.IsPaneOpen, "未进入侧栏收起的窄窗状态");
            await CheckAsync("music-library-narrow");
            await LayoutAtClientSizeAsync(shell, 1280, 900);
            var current = (MusicLibraryPage)shell.Pages.Content;
            var changes = 0;
            void OnSection(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(MusicLibraryViewModel.Section)) changes++;
            }
            current.ViewModel.PropertyChanged += OnSection;
            try
            {
                await ProbePageTabPairAsync("music", current, Get<ToggleButton>(current, "TracksTab"), Get<ToggleButton>(current, "AlbumsTab"),
                    () => current.ViewModel.Section == MusicSection.Tracks, () => current.ViewModel.Section == MusicSection.Albums,
                    ready: () => current.ViewModel.IsReady && !current.ViewModel.Busy, changes: () => changes);
            }
            finally { current.ViewModel.PropertyChanged -= OnSection; }
            Toggle(Get<ToggleButton>(current, "AlbumsTab"));
            await UntilAsync(() => current.ViewModel.IsReady && current.ViewModel.Section == MusicSection.Albums);
            await LayoutAsync(current);
            Toggle(Get<ToggleButton>(current, "TracksTab"));
            await UntilAsync(() => current.ViewModel.IsReady && current.ViewModel.Section == MusicSection.Tracks);
            await CheckAsync(null);

            var search = Get<AutoSuggestBox>(current, "MusicSearch");
            var query = Descendants(search).OfType<Button>().Single(button => button.Name == "QueryButton");
            Require(Get<ToggleButton>(current, "TracksTab").Focus(FocusState.Keyboard), "测量音乐搜索前无法移开焦点");
            await LayoutAsync(current);
            var searchRest = CheckTrailingSearch(search, "music-rest", false);
            await SaveMusicLayoutAsync("search-music-rest");
            var editor = Descendants(search).OfType<TextBox>().Single();
            Require(editor.Focus(FocusState.Keyboard), "音乐搜索无法键盘聚焦");
            editor.Text = tracks[0].Name;
            await UntilAsync(() => current.ViewModel.Search == tracks[0].Name && search.Text == tracks[0].Name);
            await LayoutAsync(search);
            var searchFocus = CheckTrailingSearch(search, "music-focus", true);
            var clear = Descendants(editor).OfType<Button>().Single(button => button.Name == "DeleteButton");
            var clearBounds = Bounds(clear, search);
            Require(PanelVisible(clear) && clearBounds.Width > 0 && clearBounds.Right <= Bounds(query, search).Left + 1,
                "音乐搜索原生清除与右侧查询重叠");
            await SaveMusicLayoutAsync("search-music-typed");
            Invoke(query);
            await UntilAsync(() => current.ViewModel.IsReady && current.ViewModel.Rows.Count == 1);
            await LayoutAsync(current);
            Require(editor.Focus(FocusState.Keyboard), "歌曲搜索后无法重新聚焦");
            await UntilAsync(() => PanelVisible(clear));
            Invoke(clear);
            await UntilAsync(() => current.ViewModel.Search.Length == 0 && search.Text.Length == 0);
            await LayoutAsync(search);
            Require(!PanelVisible(clear) && ReferenceEquals(FocusManager.GetFocusedElement(search.XamlRoot), editor),
                "清空音乐搜索后清除键未收起或编辑器丢失焦点");
            await SaveMusicLayoutAsync("search-music-cleared");
            Invoke(query);
            await UntilAsync(() => current.ViewModel.IsReady && current.ViewModel.Rows.Count == tracks.Length);
            await CheckAsync(null);
            Require(searchRest && searchFocus, "音乐搜索的框面或右侧放大镜位置不一致");

            // 只有读取失败才出现重试。用原生查询按钮触发失败，再从错误栏恢复。
            var reply = fixture.Transport.Reply;
            fixture.Transport.Reply = (request, token) => Query(request, "IncludeItemTypes") == EmbyItemType.Audio
                ? Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)) : reply?.Invoke(request, token);
            try
            {
                Invoke(query);
                await UntilAsync(() => current.ViewModel.NoticeOpen && current.ViewModel.IsReady);
                await LayoutAsync(current);
                var retry = Get<Button>(current, "MusicRetryButton");
                Require(current.ViewModel.Rows.Count == 0 && retry.IsLoaded && retry.ActualWidth > 0, "读取失败后仍有歌曲或无法重试");
                await SaveMusicLayoutAsync("music-library-error");
            }
            finally { fixture.Transport.Reply = reply; }
            Invoke(Get<Button>(current, "MusicRetryButton"));
            await UntilAsync(() => current.ViewModel.IsReady && current.ViewModel.Rows.Count == tracks.Length);
            Require(!current.ViewModel.NoticeOpen, "重试成功后仍显示加载失败");
            await CheckAsync("music-library-retried");

            Toggle(Get<ToggleButton>(current, "AlbumsTab"));
            await UntilAsync(() => current.ViewModel.IsReady && current.ViewModel.Section == MusicSection.Albums);
            await LayoutAsync(current);
            await WaitForPageTabAsync(current);
            CheckMusicLibraryHeader(current, "AlbumsTab");
            await SaveMusicLayoutAsync("music-library-albums");
            var wall = Get<ItemsView>(current, "MusicWall");
            var libraryTitle = current.ViewModel.Title;
            // 音乐墙通过 x:Bind 接图，容器本身不持有 CardItem 的 DataContext。
            var repeater = Descendants(wall).OfType<ItemsRepeater>().Single();
            await UntilAsync(() => repeater.TryGetElement(0) is ItemContainer { IsLoaded: true, ActualWidth: > 0 });
            var album = (ItemContainer)repeater.TryGetElement(0)!;
            var albumTitle = current.ViewModel.Rows[0].Title;
            Require(Descendants(album).OfType<TextBlock>().Any(label => label.Text == albumTitle && label.ActualWidth > 0),
                "专辑墙首张封面没有显示对应的专辑名");
            new ItemContainerAutomationPeer(album).Invoke();
            await UntilAsync(() => shell.Pages.Content is MusicLibraryPage { ViewModel.IsReady: true } next
                && !ReferenceEquals(next, current));
            await LayoutAsync(shell);
            var detail = (MusicLibraryPage)shell.Pages.Content;
            Require(detail.ViewModel.Title == albumTitle && Get<TextBlock>(shell, "AppTitleLabel").Text == detail.ViewModel.Title,
                "下钻后标题栏没有跟随当前专辑");
            Require(Get<Border>(detail, "SectionSurface").Visibility == Visibility.Collapsed
                && Math.Abs(Top(Get<WrapRow>(detail, "Toolbar"), detail) - 32) <= 1,
                "下钻后分区栏仍占位");
            await SaveMusicLayoutAsync("music-library-album-tracks");

            Invoke(Get<Button>(shell, "BackButton"));
            await UntilAsync(() => shell.Pages.Content is MusicLibraryPage { ViewModel.IsReady: true } root
                && !ReferenceEquals(root, detail));
            await LayoutAsync(shell);
            var restored = (MusicLibraryPage)shell.Pages.Content;
            Require(restored.ViewModel.Title == libraryTitle && restored.ViewModel.Section == MusicSection.Tracks
                && Get<Border>(restored, "SectionSurface").Visibility == Visibility.Visible,
                "从专辑返回后没有恢复音乐库标题和歌曲分区");
            await CheckAsync("music-library-album-back");

            async Task OpenAsync(string frame)
            {
                if (shell.Pages.Content is MusicLibraryPage)
                {
                    SelectSidebarItem(Get<NavigationViewItem>(shell, "SidebarHome"));
                    await UntilAsync(() => shell.Pages.Content is HomePage && shell.ActiveContentReady);
                    await LayoutAsync(shell);
                }
                var tag = HomeLayout.LibraryKey(shell.LibraryViews.Single(view => view.Id == "music"));
                SelectSidebarItem(sidebar.MenuItems.OfType<NavigationViewItem>().Single(item => Equals(item.Tag, tag)));
                await UntilAsync(() => shell.Pages.Content is MusicLibraryPage page && page.ViewModel.IsReady);
                await CheckAsync(frame);
            }

            static void Toggle(FrameworkElement control) =>
                ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(control)!.GetPattern(PatternInterface.Toggle)).Toggle();

            async Task CheckAsync(string? frame)
            {
                var page = (MusicLibraryPage)shell.Pages.Content;
                var list = Get<ListView>(page, "MusicRows");
                await LayoutAsync(list);
                var title = Get<TextBlock>(shell, "AppTitleLabel");
                Require(title.Text == page.ViewModel.Title && title.Visibility == Visibility.Visible && title.ActualWidth > 0
                    && (shell.ActualWidth < 600 || !title.IsTextTrimmed), $"音乐库标题缺失或被截断，窗口宽 {shell.ActualWidth}");
                await WaitForPageTabAsync(page);
                CheckMusicLibraryHeader(page, "TracksTab");
                var toolbar = Get<WrapRow>(page, "Toolbar");
                Require(toolbar.Children.OfType<FrameworkElement>().Select(item => item.Name).SequenceEqual(["MusicCount", "MusicSearch"]),
                    "音乐列表工具栏应只保留数量和搜索框");
                var songs = list.Items.Cast<CardItem>().Select(card => card.Item).ToArray();
                Require(songs.Select(song => song.Id).SequenceEqual(tracks.Select(track => track.Id)), "重新进库或切回歌曲后顺序不符");
                Require(list.ContainerFromIndex(0) is ListViewItem row && Descendants(row).OfType<TextBlock>()
                    .Any(text => text.ActualWidth > 0 && text.Text == songs[0].Name), "首行没有显示对应的歌名");
                if (frame is not null) await SaveMusicLayoutAsync(frame);
            }
        }
        finally { RemoveNavigatingSidebar(shell); }
    }

    private static void CheckMusicLibraryHeader(MusicLibraryPage page, string selected)
    {
        var tabs = Get<WrapRow>(page, "SectionTabs");
        var surface = Get<Border>(page, "SectionSurface");
        var toolbar = Get<WrapRow>(page, "Toolbar");
        var active = tabs.Children.OfType<ToggleButton>().Single(tab => tab.IsChecked == true);
        Require(active.Name == selected, $"选中的音乐分区应为 {selected}");
        RequirePageTab(active);
        Require(Math.Abs(Left(surface, page) + surface.ActualWidth / 2 - page.ActualWidth / 2) <= 1.5
            && Math.Abs(Top(surface, page) - 32) <= 1
            && Math.Abs(Top(toolbar, page) - Top(surface, page) - surface.ActualHeight - 12) <= 1.5,
            "音乐分区轨道没有居中，或与工具栏间距不正确");
        foreach (var row in new[] { tabs, toolbar })
        {
            var boxes = row.Children.OfType<FrameworkElement>().Where(item => item.Visibility == Visibility.Visible)
                .Select(Box).ToArray();
            Require(boxes.Length > 0 && boxes.All(box => box.Width > 0 && box.Height > 0), row.Name + " 存在零尺寸项");
            for (var first = 0; first < boxes.Length;)
            {
                var last = first;
                while (last + 1 < boxes.Length && boxes[last + 1].Top < boxes[first].Bottom) last++;
                Require(Math.Abs(boxes[first].Left + boxes[last].Right - Box(page).Left - Box(page).Right) <= 3,
                    $"音乐库 {row.Name} 第 {first + 1} 项所在行没有居中，页面宽 {page.ActualWidth:0.#}");
                first = last + 1;
            }
        }
    }

    private static async Task<(EmbyItem[] Tracks, EmbyItem[] Albums)> MusicSamplesAsync(Fixture fixture)
    {
        var scope = fixture.Session.Capture();
        string[] names = ["夜航", "林间有雾", "城市漫游", "日落之前", "纸飞机", "潮汐线", "晚风来信", "折射", "云端车站", "冬日晴空", "余温", "时间的河流"];
        string[] artists = ["南屿", "雾岛乐团", "East River", "林间电台", "周知夏", "深蓝计划", "许澄", "木星来客", "白塔"];
        string[] records = ["远处的灯塔", "四月的森林", "After Hours", "海岸公路", "小小的冒险", "蓝色回声", "夏日放映室", "光的另一面", "星际旅行"];
        var pictures = new Dictionary<string, byte[]>();
        for (var index = 0; index < records.Length; index++)
            pictures["album-" + index] = await MusicCoverAsync(index);
        var tracks = Enumerable.Range(0, names.Length).Select(index => new EmbyItem
        {
            Id = "music-" + index,
            Name = names[index],
            Type = EmbyItemType.Audio,
            Artists = [artists[index % artists.Length]],
            Album = records[index % records.Length],
            RunTimeTicks = TimeSpan.FromSeconds(170 + (index * 47 % 96)).Ticks,
            ImageTags = new() { ["Primary"] = "music-art" }
        }).ToArray();
        for (var index = 0; index < tracks.Length; index++)
            pictures[tracks[index].Id] = pictures["album-" + index % records.Length];
        // 封面墙那一半要的是专辑：方形封面加艺术家，第二行不该把专辑名再写一遍。
        var albums = Enumerable.Range(0, records.Length).Select(index => new EmbyItem
        {
            Id = "album-" + index,
            Name = records[index],
            Type = EmbyItemType.MusicAlbum,
            AlbumArtists = [new EmbyNamedId { Id = "artist-" + index, Name = artists[index] }],
            ChildCount = 10,
            ImageTags = new() { ["Primary"] = "album-art" }
        }).ToArray();
        foreach (var track in tracks) scope.Bind(track);
        foreach (var album in albums) scope.Bind(album);
        fixture.Transport.Reply = (request, _) =>
        {
            Require(request.Method == HttpMethod.Get, "音乐 UI 探针拒绝写入");
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/Views", StringComparison.Ordinal))
                return Task.FromResult(Json(new ItemsResult { Items = [ProbeLibrary("music", "音乐库", "music")], TotalRecordCount = 1 }));
            if (path.Contains("/Images/", StringComparison.Ordinal) && pictures.TryGetValue(request.RequestUri.Segments[^3].TrimEnd('/'), out var picture))
                return Task.FromResult(Picture(picture));
            return Task.FromResult(Query(request, "IncludeItemTypes") switch
            {
                EmbyItemType.MusicAlbum => Json(new ItemsResult { Items = [.. albums], TotalRecordCount = albums.Length }),
                EmbyItemType.Audio when Query(request, "SearchTerm") == tracks[0].Name => Json(new ItemsResult { Items = [tracks[0]], TotalRecordCount = 1 }),
                EmbyItemType.Audio => Json(new ItemsResult { Items = [.. tracks], TotalRecordCount = tracks.Length }),
                _ => FakeTransport.Standard(request)
            });
        };
        return (tracks, albums);
    }

    /// <summary>Real WinUI controls with anonymous data and a backend that cannot start media.</summary>
    private async Task MusicAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var scope = fixture.Session.Capture();
        var (tracks, albums) = await MusicSamplesAsync(fixture);
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => new MusicProbeBackend(), new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders)), allowPlayback: false);
        using var vm = new MusicPlaybackViewModel(playback, fixture.Session, fixture.Images, fixture.Dispatcher, fixture.SettingsService);
        var shell = new ShellPage();
        // 外壳整棵上屏（侧栏探针同一条路）：把 Frame 从外壳里摘出来塞进别的容器会当场 COM 异常。
        // PlaceMusicBar 认的是 ContentFrame.Content，音乐页必须导航在外壳自己的 Frame 里；播放栏也直接用
        // 外壳那份，位置与 MaxWidth 全跟产品标记走。登录卡与外壳行由探针收起，只留浏览区和播放栏。
        Get<FrameworkElement>(shell, "SignIn").Visibility = Visibility.Collapsed;
        Get<FrameworkElement>(shell, "Chrome").Visibility = Visibility.Collapsed;
        var host = Get<Grid>(shell, "ContentHost");
        host.Visibility = Visibility.Visible;
        host.Padding = new Thickness(0);
        var frame = shell.Pages;
        var bar = shell.MusicBarHost;
        bar.Attach(vm);
        _root.Children.Add(shell);
        var originalTheme = ThemeHost.Current;
        void Place() => Call(shell, "PlaceMusicBar");
        try
        {
            Field(shell, "_music", vm);
            // AttachMusic 平时挂着这条反馈：栏从隐藏变显示，量过第一遍才有高度，避让要再算一次。
            // 探针不走 AttachMusic，手动挂同一条。
            bar.SizeChanged += (_, _) => Place();
            Field(shell, "_current", LibraryRequest.FavoritesTag);
            Place();
            Require(shell.Pages.Margin.Top == 0 && shell.Pages.Margin.Bottom == 0,
                "未播放音乐时残留旧首页导航占位");
            vm.Visible = true;
            Place();
            Require(shell.Pages.Margin.Top == 0 && shell.Pages.Margin.Bottom >= 92,
                "显示音乐栏后顶部多出导航占位或底部未留空间");
            shell.Favorites.HasItems = true;
            Place();
            Require(shell.Pages.Margin.Top == 0 && shell.Pages.Margin.Bottom >= 92,
                "收藏入口出现改变了音乐栏预留");
            vm.Visible = false;
            Place();
            // 收起是 140ms 淡出，避让在落定那一拍才归还。
            await UntilAsync(() => bar.Visibility == Visibility.Collapsed);
            Require(shell.Pages.Margin.Top == 0 && shell.Pages.Margin.Bottom == 0,
                "停止音乐后没有清除预留空间");
            var request = new LibraryRequest { Services = fixture.Services, Title = "音乐", ParentId = "music", CollectionType = "music", Source = scope };
            Require(frame.Navigate(typeof(MusicLibraryPage), request), "音乐页未导航");
            var page = (MusicLibraryPage)frame.Content;
            await UntilAsync(() => page.ViewModel.IsReady && page.ViewModel.Rows.Count == tracks.Length);
            vm.Title = tracks[3].Name;
            vm.Subtitle = MusicCatalog.Subtitle(tracks[3]);
            vm.Artwork = new CardItem(tracks[3], fixture.Images, 48, aspect: 1);
            vm.Artwork.ClaimCard(bar);
            await vm.Artwork.EnsurePosterAsync(Task.CompletedTask);
            vm.Duration = 215;
            vm.Position = 78;
            vm.PositionClock = "1:18";
            vm.DurationClock = "3:35";
            vm.Volume = AudioSettings.MusicVolumeMaximum;
            foreach (var track in tracks) vm.Queue.Add(track);
            vm.Visible = true;
            vm.Paused = true;
            await LayoutAsync(shell);
            Place();
            await LayoutAsync(shell);
            Require(shell.Pages.Margin.Bottom == 0, "音乐页还在整行让位，胶囊压不到封面墙");
            Require(Get<ListView>(page, "MusicRows").Padding.Bottom >= bar.ActualHeight,
                "曲目表没有给悬浮播放栏留避让");

            // 曲目表里「正在放的是哪一首」：把播放栏换曲那一下交给页面真正的事件处理，不是直接改行。
            Field(page, "_music", vm);
            vm.CurrentKey = tracks[3].IdentityKey;
            Call(page, "OnMusicChanged", vm, new PropertyChangedEventArgs(nameof(MusicPlaybackViewModel.CurrentKey)));
            Require(page.ViewModel.Rows.Single(row => row.Item.IdentityKey == vm.CurrentKey).IsPlaying
                && page.ViewModel.Rows.Count(row => row.IsPlaying) == 1,
                "正在播放的那一行没有被标出来");
            Require(Get<Grid>(page, "TrackHeader").Visibility == Visibility.Visible, "曲目表没有列头");

            foreach (var theme in UiThemes.All)
            {
                ThemeHost.Apply(theme.Id);
                foreach (var width in new[] { 1280, 760, 360 })
                {
                    await LayoutAtClientSizeAsync(shell, width, 760);
                    Place();
                    await LayoutAsync(shell);
                    var surface = Get<Border>(bar, "Surface");
                    var glass = Get<Border>(bar, "SurfaceGlass");
                    Require(glass.Background is AcrylicBrush && glass.Visibility == Visibility.Visible,
                        "音乐栏不是亚克力画刷（或压在封面上的那几页把胶囊底收起来了）");
                    Require(surface.BorderThickness == new Thickness(0), "音乐栏恢复了厚重描边");
                    Require(bar.TransformToVisual(page).TransformPoint(new()).Y < page.ActualHeight - 8,
                        $"{width} 窗口下播放栏没有压在页面内容上");
                    if (bar.ActualWidth >= 480)
                    {
                        // 单行看的是「第二行没有内容、三块都住在第 0 行」。2026-11-27 窗口进度条按触摸热区
                        // 改成 32 高（847042d），宽窗胶囊因此稳定在 84 左右；旧的 ≤80 读数从那以后一直误报，
                        // 不能拿它当单行判据。两行回退（窄窗）是 40+40+8 间距加 16 边距，高度下限 104。
                        var barGrid = Get<Grid>(bar, "BarGrid");
                        Require(Grid.GetRow(Get<StackPanel>(bar, "Transport")) == 0
                            && Grid.GetRow(Get<StackPanel>(bar, "Extras")) == 0
                            && Grid.GetRow(Get<Grid>(bar, "TrackInfo")) == 0
                            && barGrid.RowDefinitions[1].ActualHeight <= 0.5,
                            $"{width} 窗口下播放栏排成了两行");
                        Require(bar.ActualHeight < 100, $"{width} 窗口下单行胶囊过高：{bar.ActualHeight:0.#}");
                        Require(surface.CornerRadius.TopLeft >= bar.ActualHeight / 2 - 0.5, "播放栏不是胶囊形状");
                    }
                    var seek = Get<Slider>(bar, "SeekSlider");
                    var trackInfo = Get<Grid>(bar, "TrackInfo");
                    Require(seek.ActualWidth <= 360.5, "进度条仍过长");
                    Require(trackInfo.ActualWidth <= 360.5 && Math.Abs(trackInfo.ActualWidth - seek.ActualWidth) <= 0.5,
                        "进度条缩短后信息区仍留着大片空白");
                    Require(surface.ActualWidth <= 865, "胶囊没有随短进度一起收紧");
                    if (width >= 760) Require(seek.ActualWidth >= 120, "进度条缩成了短点，无法正常拖动");
                    Require(Math.Abs(seek.TransformToVisual(trackInfo).TransformPoint(new()).X) <= 0.5,
                        "缩短进度条改变了原来的左边缘");
                    Require(Get<ListView>(page, "MusicRows").Padding.Bottom >= bar.ActualHeight,
                        $"{width} 窗口下曲目表没有给悬浮播放栏留避让");
                    Require(MusicSlider(bar).Maximum == AudioSettings.MusicVolumeMaximum, "音乐音量上限不一致");
                    foreach (var name in new[] { "PreviousButton", "PauseButton", "StopButton", "NextButton", "QueueButton", "VolumeButton" })
                    {
                        var button = Get<Button>(bar, name);
                        var point = button.TransformToVisual(bar).TransformPoint(new());
                        Require(button.ActualWidth > 0 && point.X >= -1 && point.X + button.ActualWidth <= bar.ActualWidth + 1,
                            $"{width} 窗口下 {name} 超出音乐栏");
                        Require(FrameworkElementAutomationPeer.CreatePeerForElement(button) is not null, name + " 缺少自动化节点");
                    }
                    var row = (ListViewItem)Get<ListView>(page, "MusicRows").ContainerFromIndex(0);
                    var credits = (Grid)((FrameworkElement)row.ContentTemplateRoot).FindName("CompactCredits");
                    var wide = width >= 760;
                    Require((Get<TextBlock>(page, "AlbumHeader").Visibility == Visibility.Visible) == wide
                        && (credits.Visibility == Visibility.Collapsed) == wide,
                        $"{width} 曲目列头与副标题没有随窗口同步切换");
                    var transport = Get<StackPanel>(bar, "Transport");
                    Require(transport.Children.OfType<Button>().Select(button => button.Name)
                        .SequenceEqual(["PreviousButton", "PauseButton", "StopButton", "NextButton"]), "底栏左侧四键顺序有变");
                    if (bar.ActualWidth >= 480)
                    {
                        var cover = Get<Button>(bar, "CoverButton");
                        Require(transport.TransformToVisual(cover).TransformPoint(new()).X + transport.ActualWidth <= 0
                            && cover.TransformToVisual(trackInfo).TransformPoint(new()).X + cover.ActualWidth <= 0,
                            "封面应位于播放控制和曲目信息之间");
                    }
                    if (theme == UiThemes.All[0] && width == 1280)
                        await SaveSettledFrameAsync(surface, "music-transport-render.png");
                    await SaveMusicLayoutAsync($"music-{theme.Id}-{width}");
                    if (theme == UiThemes.All[0] && width == 1280)
                    {
                        var shuffle = Get<ToggleButton>(bar, "ShuffleButton");
                        var toggle = (IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(shuffle)!.GetPattern(PatternInterface.Toggle);
                        toggle.Toggle();
                        Require(vm.Shuffle && shuffle.IsChecked == true, "随机输入没有同步真实状态");
                        toggle.Toggle();
                        Require(!vm.Shuffle && shuffle.IsChecked == false, "随机输入没有恢复或重复翻转");
                        foreach (var name in new[] { "PreviousButton", "PauseButton", "StopButton", "NextButton", "ShuffleButton", "RepeatButton", "FavoriteButton", "QueueButton", "VolumeButton" })
                        {
                            var button = Get<ContentControl>(bar, name);
                            var icon = name switch
                            {
                                "PauseButton" => (PathIcon)Get<MorphingStateGlyph>(bar, "PauseGlyph").CurrentGlyph!,
                                "VolumeButton" => (PathIcon)Get<MorphingStateGlyph>(bar, "VolumeGlyph").CurrentGlyph!,
                                _ => (PathIcon)button.Content
                            };
                            Require(icon.Data is not null && button.ActualWidth == 40, name + " 矢量图或原有热区丢失");
                            var point = icon.TransformToVisual(button).TransformPoint(new());
                            Require(Math.Abs(point.Y + icon.ActualHeight / 2 - button.ActualHeight / 2) <= 1,
                                name + " 图标垂直偏离按钮中心");
                        }
                        vm.Favorite = true;
                        Require(Get<PathIcon>(bar, "FavoriteIcon").Data == bar.Icons.Favorite(true), "收藏后图标没有切换实心");
                        vm.RepeatLabel = "单曲循环";
                        Require(Get<PathIcon>(bar, "RepeatIcon").Data == bar.Icons.Repeat("单曲循环"), "单曲循环图标没有更新");
                        toggle.Toggle();
                        await LayoutAsync(shell);
                        await SaveMusicLayoutAsync("music-icons-selected-1280");
                        toggle.Toggle();
                        vm.Favorite = false;
                        vm.RepeatLabel = "顺序播放";
                        Require(Get<PathIcon>(bar, "FavoriteIcon").Data == bar.Icons.Favorite(false)
                            && Get<PathIcon>(bar, "RepeatIcon").Data == bar.Icons.Repeat("顺序播放")
                            && !vm.Shuffle && shuffle.IsChecked == false, "图标状态往返没有恢复");
                        var fullSurfaceWidth = surface.ActualWidth;
                        vm.FavoriteVisibility = Visibility.Collapsed;
                        await LayoutAsync(shell);
                        Require(Math.Abs(surface.ActualWidth - (fullSurfaceWidth - 42)) <= 0.5,
                            "隐藏收藏入口后胶囊仍残留按钮空位");
                        vm.FavoriteVisibility = Visibility.Visible;
                        await LayoutAsync(shell);
                    }

                    CheckMusicLibraryHeader(page, "TracksTab");
                    var search = Get<AutoSuggestBox>(page, "MusicSearch");
                    var searchLeft = search.TransformToVisual(page).TransformPoint(new()).X;
                    var searchRight = searchLeft + search.ActualWidth;
                    File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "music-layout.txt"),
                        $"{theme.Id} {width}: page={page.ActualWidth:0.#} pill={Get<Border>(page, "SectionSurface").ActualWidth:0.#} "
                        + $"search={search.Width:0.#}/{search.ActualWidth:0.#} [{searchLeft:0.#}..{searchRight:0.#}] "
                        + $"lane={page.ActualWidth - 20:0.#} rows={page.ViewModel.Rows.Count} seek={seek.ActualWidth:0.#} info={trackInfo.ActualWidth:0.#} surface={surface.ActualWidth:0.#} bar={bar.ActualWidth:0.#}x{bar.ActualHeight:0.#}{Environment.NewLine}");
                    Require(search.ActualWidth >= 179, $"{width} 窗口下搜索框窄到不可用：{search.ActualWidth:0.#}");
                    Require(searchLeft >= 19 && searchRight <= page.ActualWidth - 19, $"{width} 窗口下搜索框越过页边：{searchLeft:0.#}..{searchRight:0.#}");
                }

                // 专辑那一半：同一份数据换成方形封面墙。曲目表与墙互斥，列头跟着收起。
                ResizeProbeClient(1280, 860);
                SelectTab("AlbumsTab");
                await UntilAsync(() => page.ViewModel.IsReady && page.ViewModel.Rows.Count == albums.Length);
                await LayoutAsync(shell);
                Place();
                await LayoutAsync(shell);
                Require(page.ViewModel.WallVisibility == Visibility.Visible
                    && page.ViewModel.TrackViewVisibility == Visibility.Collapsed, "专辑分区没有换成封面墙");
                Require(Get<Grid>(page, "TrackHeader").Visibility == Visibility.Collapsed, "封面墙上还留着曲目表列头");
                Require(Get<ItemsView>(page, "MusicWall").ActualWidth > 0, "封面墙没有画出宽度");
                Require(page.ViewModel.Rows[0].CardWidth == MusicCatalog.WallTileWidth, "封面墙格子宽度不是 170");
                Require(Get<ItemsView>(page, "MusicWall").Padding.Bottom >= bar.ActualHeight + 16,
                    "封面墙没有给悬浮播放栏留避让");
                var tiles = Descendants(Get<ItemsView>(page, "MusicWall")).OfType<ItemContainer>()
                    .Where(tile => tile.ActualWidth > 0).Select(tile => tile.TransformToVisual(page).TransformPoint(new()))
                    .OrderBy(point => point.Y).ThenBy(point => point.X).ToArray();
                Require(tiles.Length == albums.Length && tiles[^1].Y > tiles[0].Y
                    && Math.Abs(tiles[^1].X - tiles[2].X) < 1, "末行专辑没有对齐首行的列");
                await SaveMusicLayoutAsync($"music-wall-{theme.Id}-1280");

                SelectTab("TracksTab");
                await UntilAsync(() => page.ViewModel.IsReady && page.ViewModel.Rows.Count == tracks.Length);
                await LayoutAsync(shell);
            }
            var peer = new ButtonAutomationPeer(Get<Button>(bar, "StopButton"));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => !vm.Visible && vm.Queue.Count == 0);
            Require(!playback.IsPlaying, "停止控件意外启动播放");
            Place();
            // 停止后播放栏先淡出再收起，避让也在落定那一拍才归还。
            await UntilAsync(() => bar.Visibility == Visibility.Collapsed);
            Require(bar.Visibility == Visibility.Collapsed, "停止后播放栏没有收起");
            Require(Get<ItemsView>(page, "MusicWall").Padding.Bottom == 32
                && Get<ListView>(page, "MusicRows").Padding.Bottom == 0, "停止后没有归还滚动区避让");
            page.Release();

            void SelectTab(string name)
            {
                var tab = Get<ToggleButton>(page, name);
                ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(tab)!.GetPattern(PatternInterface.Toggle)).Toggle();
            }
        }
        finally
        {
            _root.Children.Remove(shell);
            (frame.Content as IShellContent)?.Release();
            vm.Artwork?.AbandonPoster();
            ThemeHost.Apply(originalTheme.Id);
        }
    }
    private async Task MusicPlayerTitleBarAsync()
    {
        var restore = ThemeHost.Capture();
        var failures = new List<string>();
        try
        {
            // 固定 Dark 的整窗播放页不随外观切换；浅色与深色都从正常音乐库入口进页，确认两档主题下
            // 浏览标题栏都被收起、页顶四键与版面都完整。
            await MusicTitleVisitAsync(ElementTheme.Light, failures);
            await MusicTitleVisitAsync(ElementTheme.Dark, failures);
            Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }
        finally { restore(); }
    }

    private async Task MusicTitleVisitAsync(ElementTheme expected, List<string> failures)
    {
        var light = expected == ElementTheme.Light;
        ThemeHost.Apply(new UiSettings { AppearanceMode = light ? UiThemes.ModeLight : UiThemes.ModeDark });
        using var originalAnimations = new ProbeMotionScope();
        using var fixture = CreateFixture();
        fixture.Settings.Ui.AnimationsEnabled = false;
        var cover = await MusicCoverAsync(0);
        var track = new EmbyItem
        {
            Id = "music-titlebar-1",
            Name = "夜航",
            Type = EmbyItemType.Audio,
            Artists = ["南屿"],
            Album = "远处的灯塔",
            RunTimeTicks = TimeSpan.FromSeconds(215).Ticks,
            ImageTags = new() { ["Primary"] = "music-art" }
        };
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(cover) });
            if (path.EndsWith("/Views", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = new[] { ProbeLibrary("music", "音乐库", "music") } }));
            if (Query(request, "IncludeItemTypes") == EmbyItemType.Audio)
                return Task.FromResult(Json(new ItemsResult { Items = [track], TotalRecordCount = 1 }));
            return Task.FromResult(FakeTransport.Standard(request));
        };

        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => new MusicProbeBackend(), new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders)), allowPlayback: false);
        using var vm = new MusicPlaybackViewModel(playback, fixture.Session, fixture.Images, fixture.Dispatcher, fixture.SettingsService);
        var shell = AddSidebarShell(fixture, forwardTitleStrip: true);
        var musicPlayer = Get<MusicPlayerPage>(shell, "MusicPlayer");
        var chrome = Get<Grid>(shell, "Chrome");
        var content = Get<Grid>(shell, "ContentHost");
        var collapseButton = Get<Button>(musicPlayer, "CollapseButton");
        var minimizeButton = Get<Button>(musicPlayer, "MinimizeButton");
        var maximizeButton = Get<Button>(musicPlayer, "MaximizeButton");
        var closeButton = Get<Button>(musicPlayer, "CloseButton");
        var windowBar = Get<Grid>(musicPlayer, "WindowBar");
        try
        {
            HomeMotion.ApplyPreference(false);
            await fixture.SelectAsync();
            fixture.Session.Capture().Bind(track);
            Field(shell, "_music", vm);
            Call(shell, "AttachMusic");
            await LayoutAtClientSizeAsync(shell, 1240, 820);
            await EnterSidebarAsync(shell);
            var musicKey = HomeLayout.LibraryKey(shell.LibraryViews.Single(view => view.Id == "music"));
            shell.GoTo(musicKey);
            await UntilAsync(() => shell.Pages.Content is MusicLibraryPage musicLib && musicLib.ViewModel.IsReady);
            await LayoutAsync(shell);

            vm.Title = track.Name;
            vm.Subtitle = MusicCatalog.Subtitle(track);
            vm.CoverArtwork = new CardItem(track, fixture.Images, 320, aspect: 1);
            vm.CoverArtwork.ClaimCard(musicPlayer);
            await vm.CoverArtwork.EnsurePosterAsync(Task.CompletedTask);
            vm.Visible = true;
            vm.Paused = true;
            await LayoutAsync(shell);
            Require(chrome.Visibility == Visibility.Visible, "进入音乐库时浏览标题栏应先可见");

            Call(shell, "OpenMusicPage");
            await UntilAsync(() => musicPlayer.Visibility == Visibility.Visible);
            await LayoutAsync(shell);

            // 整窗覆盖：浏览标题栏和宿主系统标题栏同时收起；音乐页占满整个客户区，不能只是贴在旧标题栏下面。
            Require(chrome.Visibility == Visibility.Collapsed, "整窗音乐播放页未收起浏览标题栏 Chrome");
            Require(content.Visibility == Visibility.Collapsed, "整窗音乐播放页未收起内容区");
            Require(_window?.PlaybackTitleBar == true, "整窗音乐播放页未接管系统标题栏（PlaybackTitleBar 未收起）");
            Require(musicPlayer.ActualWidth + 0.5 >= shell.ActualWidth && musicPlayer.ActualHeight + 0.5 >= shell.ActualHeight,
                $"音乐播放页没有盖满客户区：page={musicPlayer.ActualWidth:0.#}x{musicPlayer.ActualHeight:0.#} shell={shell.ActualWidth:0.#}x{shell.ActualHeight:0.#}");
            Require(windowBar.ActualWidth > 0 && windowBar.ActualHeight >= 64, "页顶窗口条未占位");

            // 页顶只留收起播放页、最小化、最大化/还原、关闭四颗；原来的全屏显示键与系统三键都不在这张页上。
            var top = musicPlayer.Content as FrameworkElement;
            Require(top is not null && top.FindName("FullscreenButton") is null, "音乐播放页仍保留了全屏显示按钮");
            foreach (var (name, button) in new[] { ("收起播放页", collapseButton), ("最小化", minimizeButton), ("最大化", maximizeButton), ("关闭", closeButton) })
            {
                Require(button.Visibility == Visibility.Visible && button.IsEnabled && button.ActualWidth > 0 && button.ActualHeight > 0,
                    $"页顶 {name} 按键不可用：{button.Visibility}/{button.IsEnabled}/{button.ActualWidth:0.#}x{button.ActualHeight:0.#}");
                Require(button.IsTabStop, $"页顶 {name} 按键不在 Tab 序列");
            }
            Require(minimizeButton.ActualWidth is >= 35 and <= 36 && maximizeButton.ActualHeight is >= 35 and <= 36,
                "窗口三键不是与视频播放页相同的 35×35 档");
            double X(FrameworkElement element) => element.TransformToVisual(musicPlayer).TransformPoint(default).X;
            Require(X(minimizeButton) < X(maximizeButton) && X(maximizeButton) < X(closeButton),
                $"页顶窗口按键未按系统顺序从左到右排列：最小化 {X(minimizeButton):0.#} 最大化 {X(maximizeButton):0.#} 关闭 {X(closeButton):0.#}");
            Require(X(collapseButton) + collapseButton.ActualWidth <= X(minimizeButton) - 1,
                "收起播放页与窗口三键没有分居页顶左右两侧 / 或互相重叠");

            await CaptureAsync(light ? "music-player-fullwindow-light" : "music-player-fullwindow", expected);
            if (!light)
            {
                ThemeHost.Apply(new UiSettings { AppearanceMode = UiThemes.ModeLight });
                await CaptureAsync("music-player-fullwindow-light-live", ElementTheme.Light);
                await LayoutAtClientSizeAsync(shell, 760, 820);
                await CaptureAsync("music-player-fullwindow-narrow", ElementTheme.Light);
                await LayoutAtClientSizeAsync(shell, 1240, 820);
                ThemeHost.Apply(new UiSettings { AppearanceMode = UiThemes.ModeDark });
                await CaptureAsync("music-player-fullwindow-dark-restored", ElementTheme.Dark);
            }

            async Task CaptureAsync(string name, ElementTheme theme)
            {
                await LayoutAsync(shell);
                await SaveMusicLayoutAsync(name);
                Require(chrome.Visibility == Visibility.Collapsed && _window?.PlaybackTitleBar == true,
                    $"{name} 整窗播放期间浏览或系统标题栏仍露出来");
                Require(musicPlayer.ActualWidth + 0.5 >= shell.ActualWidth && musicPlayer.ActualHeight + 0.5 >= shell.ActualHeight,
                    $"{name} 音乐播放页未覆盖整个客户区");
                var title = Get<TextBlock>(musicPlayer, "TrackTitle");
                var subtitle = Get<TextBlock>(musicPlayer, "TrackSubtitle");
                Require(title.Text == track.Name && !string.IsNullOrWhiteSpace(subtitle.Text), "缺少匿名曲目文字");
                var frame = new RenderTargetBitmap();
                await frame.RenderAsync(shell);
                var buffer = await frame.GetPixelsAsync();
                var pixels = new byte[buffer.Length];
                using var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer);
                reader.ReadBytes(pixels);
                var scale = shell.XamlRoot.RasterizationScale;
                var song = Read(title, 1, 1);
                var artist = Read(subtitle, 1, 1);
                var line = $"{name} title={song:F2} subtitle={artist:F2} scale={scale} hc={NativePanelContrast} "
                    + $"expected={theme} shell={shell.ActualTheme} chrome={chrome.Visibility} playbackTitleBar={_window?.PlaybackTitleBar} "
                    + $"page={musicPlayer.ActualWidth:0.#}x{musicPlayer.ActualHeight:0.#} shell={shell.ActualWidth:0.#}x{shell.ActualHeight:0.#} plays={fixture.Actions.Plays}";
                await File.AppendAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "music-fullwindow.txt"), line + Environment.NewLine);
                if (fixture.Actions.Plays != 0 || song < 3 || artist < 4.5) failures.Add(line);

                double Read(FrameworkElement node, double left, double top)
                {
                    var origin = node.TransformToVisual(shell).TransformPoint(default);
                    var x0 = (int)Math.Ceiling((origin.X + left) * scale);
                    var x1 = (int)Math.Floor((origin.X + Math.Min(node.ActualWidth - left, 108)) * scale);
                    var y0 = (int)Math.Ceiling((origin.Y + top) * scale);
                    var y1 = (int)Math.Floor((origin.Y + node.ActualHeight - top) * scale);
                    Require(x0 >= 0 && y0 >= 0 && x0 < x1 && y0 < y1 && x1 <= frame.PixelWidth && y1 <= frame.PixelHeight,
                        $"{name} 取样越界 {node.Name}");
                    var samples = new List<double>();
                    for (var y = y0; y < y1; y++)
                        for (var x = x0; x < x1; x++)
                        {
                            var i = (y * frame.PixelWidth + x) * 4;
                            samples.Add(ThemeColor.Rgb(pixels[i + 2], pixels[i + 1], pixels[i]).Luminance);
                        }
                    samples.Sort();
                    var trim = samples.Count / 100;
                    return (samples[samples.Count - trim - 1] + 0.05) / (samples[trim] + 0.05);
                }
            }

            static void InvokeButton(Button button) =>
                ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

            // 最大化/还原走同一条生产链：按一下切到最大化并换还原字形，再按一下回到窗口档。
            var originalMaximize = AutomationProperties.GetName(maximizeButton);
            InvokeButton(maximizeButton);
            await UntilAsync(() => _window?.IsMaximized == true);
            await LayoutAsync(shell);
            Require(Get<FontIcon>(musicPlayer, "MaximizeGlyph").Glyph == "\uE923"
                && AutomationProperties.GetName(maximizeButton) == "还原",
                "最大化后没有换还原字形或还原名称");
            InvokeButton(maximizeButton);
            await UntilAsync(() => _window?.IsMaximized == false);
            await LayoutAsync(shell);
            Require(Get<FontIcon>(musicPlayer, "MaximizeGlyph").Glyph == "\uE922"
                && AutomationProperties.GetName(maximizeButton) == originalMaximize,
                "还原后没有回到最大化字形或名称");

            // 最小化走窗口自身：先拿真实 HostWindow.IsIconic，再恢复，不把音乐页收起。
            InvokeButton(minimizeButton);
            await UntilAsync(() => Interop.Native.IsIconic(_window!.Handle));
            Require(musicPlayer.Visibility == Visibility.Visible && chrome.Visibility == Visibility.Collapsed,
                "最小化后音乐页被误收起，或浏览标题栏提前恢复");
            _window!.Activate();
            await LayoutAsync(shell);

            // 「收起播放页」只回播放栏，不关窗口：页消失，标题栏和系统标题栏都恢复。
            InvokeButton(collapseButton);
            await UntilAsync(() => musicPlayer.Visibility == Visibility.Collapsed);
            await LayoutAsync(shell);
            Require(chrome.Visibility == Visibility.Visible && _window?.PlaybackTitleBar == false,
                $"收起播放页后浏览标题栏或系统标题栏未恢复：chrome={chrome.Visibility} playback={_window?.PlaybackTitleBar}");
            Require(Interop.Native.IsWindowVisible(_window!.Handle) && !Interop.Native.IsIconic(_window.Handle),
                "收起播放页把窗口关掉或最小化了");
            await SaveMusicLayoutAsync(light ? "music-player-collapse-light" : "music-player-collapse-dark");

            // 再次打开仍能盖满；关闭键真按会关掉探针共用的宿主窗口，所以「关闭」只核对它在屏、
            // 有正式 UIA 调用语义，真正关窗由主应用里正常退出覆盖，不能在这个共用窗口里真按。
            Call(shell, "OpenMusicPage");
            await UntilAsync(() => musicPlayer.Visibility == Visibility.Visible);
            await LayoutAsync(shell);
            var closePeer = new ButtonAutomationPeer(closeButton);
            Require(closePeer.GetPattern(PatternInterface.Invoke) is IInvokeProvider
                && !string.IsNullOrWhiteSpace(closePeer.GetName()),
                "关闭键缺少正式 UIA 调用语义或名称");
            Require(chrome.Visibility == Visibility.Collapsed && _window?.PlaybackTitleBar == true
                && musicPlayer.ActualWidth + 0.5 >= shell.ActualWidth && musicPlayer.ActualHeight + 0.5 >= shell.ActualHeight,
                "再次打开后没有恢复整窗状态");
        }
        finally
        {
            musicPlayer.Release();
            vm.CoverArtwork?.AbandonPoster();
            RemoveNavigatingSidebar(shell);
            originalAnimations.Restore();
        }
    }

    // 本地生成方形唱片封面，切换分区后可辨认串图、裁切和占位符未消失的问题。
    private static Task<byte[]> MusicCoverAsync(int index)
    {
        int[] skies = [0x172445, 0x20443D, 0x292444, 0x345A85, 0xA95150, 0x1C3654, 0x593C62, 0x754332, 0x292A59];
        int[] horizons = [0xF8B396, 0xCBDFB0, 0xDC7A91, 0xFFA176, 0xFFD793, 0x60C6DF, 0xFAA289, 0xF5C391, 0xADA0EF];
        const int size = 480;
        var pixels = new byte[size * size * 4];
        var grain = new Random(index);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                double u = (double)x / size, v = (double)y / size;
                var glow = Math.Min(1, v * 1.55);
                var distance = Math.Pow(u - (0.28 + index % 4 * 0.14), 2) + Math.Pow(v - 0.40, 2);
                var sun = distance < 0.012 + index % 3 * 0.008;
                var light = 1d;
                for (var layer = 0; layer < 4; layer++)
                {
                    var ridge = 0.54 + layer * 0.092 + Math.Sin(u * (5 + index) + layer * 3 + index) * 0.073
                        + Math.Sin(17 * u + layer + index) * 0.027;
                    if (v < ridge) continue;
                    sun = false;
                    glow = 0.46 - layer * 0.14;
                    light = 0.92 - layer * 0.17;
                }
                var noise = grain.Next(-6, 7);
                var offset = (y * size + x) * 4;
                for (var c = 0; c < 3; c++)
                {
                    var sky = (skies[index] >> (c * 8)) & 255;
                    var horizon = (horizons[index] >> (c * 8)) & 255;
                    var tone = sun ? 222 + c * 16 : (sky + (horizon - sky) * glow) * light;
                    pixels[offset + c] = (byte)Math.Clamp(tone + noise, 0, 255);
                }
                pixels[offset + 3] = 255;
            }
        }
        return EncodeFixturePngAsync(pixels, size, size);
    }

    // 没有曲目、媒体源、账号或播放句柄。只设置页面展示值，不向服务发布播放状态。
    private async Task MusicIdleSurfacesAsync()
    {
        Require(!ShellProbeSections.AllowsPointer(_options.ProbeSections) && _parkedPointer is null, "音乐只读探针不接受系统指针");
        using var fixture = CreateFixture();
        var guard = new IdleMusicSettings(fixture.Settings);
        fixture.Settings.Playback.ReportProgressToServer = false;
        var saved = (fixture.Settings.Audio.Volume, fixture.Settings.Ui.MusicPlaybackShuffle);
        fixture.Transport.Reply = (_, _) => throw guard.Reject("网络请求");
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw guard.Reject("视频后端"), new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders)),
            allowPlayback: false, audioBackendFactory: () => throw guard.Reject("音频后端"));
        using var vm = new MusicPlaybackViewModel(playback, fixture.Session, fixture.Images, fixture.Dispatcher, guard)
        {
            BeforeStart = () => throw guard.Reject("播放意图"),
            Title = "离线展示",
            Subtitle = "无媒体源",
            Visible = true,
            Paused = true,
            Volume = 37,
            FavoriteVisibility = Visibility.Collapsed
        };
        var bar = new MusicPlayerBar { VerticalAlignment = VerticalAlignment.Bottom };
        var page = new MusicPlayerPage { Visibility = Visibility.Collapsed };
        try
        {
            bar.Attach(vm);
            page.Attach(vm, _window!);
            bar.ExpandRequested += Expand;
            page.CollapseRequested += page.Close;
            _root.Children.Add(bar);
            _root.Children.Add(page);
            await LayoutAtClientSizeAsync(bar, 1120, 740);
            Require(page.Visibility == Visibility.Collapsed, "音乐整页初始状态错误");
            await InspectAsync(bar, "bar");
            Invoke(VisibleButton(bar, "TitleButton"));
            await UntilAsync(() => page.Visibility == Visibility.Visible && page.IsHitTestVisible);
            await LayoutAsync(page);
            await InspectAsync(page, "page");
            Invoke(VisibleButton(page, "CollapseButton"));
            await UntilAsync(() => page.Visibility == Visibility.Collapsed && !page.IsHitTestVisible);
            await LayoutAsync(bar);
            Require(VisibleButton(bar, "TitleButton").IsEnabled && Get<TextBlock>(bar, "TrackTitle").Text == vm.Title,
                "收起后音乐底栏入口或标题丢失");
        }
        finally
        {
            bar.ExpandRequested -= Expand;
            page.CollapseRequested -= page.Close;
            page.Release();
            bar.Release();
            _root.Children.Remove(page);
            _root.Children.Remove(bar);
            VerifyIdle();
        }

        void Expand() => page.Open();

        static Button VisibleButton(FrameworkElement surface, string name)
        {
            var button = Get<Button>(surface, name);
            Require(button.IsLoaded && button.Visibility == Visibility.Visible && button.IsHitTestVisible
                && button.ActualWidth > 0 && button.ActualHeight > 0 && button.IsEnabled, "音乐按钮不可达：" + name);
            return button;
        }

        async Task InspectAsync(FrameworkElement surface, string name)
        {
            VerifyIdle();
            Require(Get<TextBlock>(surface, "TrackTitle").Text == "离线展示", "标题未绑定到只读展示值");
            await SaveSettledFrameAsync(surface, $"music-idle-{name}-render.png");
            var button = VisibleButton(surface, "VolumeButton");
            var panel = Get<MusicVolumePanel>(surface, "VolumePanel");
            var flyout = button.Flyout ?? throw new InvalidOperationException("缺少音量弹层");
            Require(!flyout.IsOpen && AutomationProperties.GetName(button) == vm.VolumeLabel, "音量入口初态不符");
            Popup owner;
            try
            {
                Invoke(button);
                await UntilAsync(() => flyout.IsOpen && panel.IsLoaded);
                await LayoutAsync(panel);
                var slider = Get<Slider>(panel, "VolumeSlider");
                var mute = VisibleButton(panel, "MuteButton");
                await WaitForDiagnosticsFrameAsync();
                owner = PopupContaining(panel).Single();
                bool Current() => owner.IsOpen && flyout.IsOpen && panel.IsLoaded && panel.ActualWidth > 0 && panel.ActualHeight > 0
                    && ReferenceEquals(PopupContaining(panel).Single(), owner) && ReferenceEquals(panel.ViewModel, vm)
                    && slider.IsLoaded && slider.ActualWidth > 0 && slider.ActualHeight > 0
                    && slider.Minimum == 0 && slider.Maximum == 100 && slider.Value == 37
                    && Get<TextBlock>(panel, "VolumeReadout").Text == "37%"
                    && AutomationProperties.GetName(mute) == vm.MuteLabel;
                Require(Current(), "音量弹层的归属、读数或按钮名称错误");
                if (DualScreenProbe.IsSecondary || _options.Screen != ScreenPlacement.Primary)
                    await SaveSettledFrameAsync(panel, $"music-idle-{name}-volume-render.png");
                else
                    await SaveProbeScreenAsync($"music-idle-{name}-volume-screen.png", owner);
                Require(Current(), "取图期间音量面板更换、关闭或读数改变");
            }
            finally { flyout.Hide(); }
            await UntilAsync(() => !flyout.IsOpen && !owner.IsOpen);
            VerifyIdle();
        }

        void VerifyIdle()
        {
            Require(guard.Attempts == 0 && fixture.Transport.Requests.Count == 0
                && saved == (fixture.Settings.Audio.Volume, fixture.Settings.Ui.MusicPlaybackShuffle), "只读音乐探针触发了外部操作或设置变更");
            Require(playback.Generation == 0 && !playback.IsPlaying && !playback.IsAudioOnly && playback.NowPlaying is null
                && !vm.HasIntent && !vm.Preparing && vm.CurrentItem is null && vm.CurrentKey.Length == 0 && vm.Queue.Count == 0
                && vm.Visible && vm.Paused && vm.Volume == 37 && !vm.Muted, "只读音乐探针出现播放状态或音量变化");
        }
    }

    // 先登记再拒绝，即使异步调用者已捕捉异常，核对点也会失败。
    private sealed class IdleMusicSettings(AppSettings settings) : Momoka.Services.ISettingsService
    {
        private int _attempts;
        internal int Attempts => Volatile.Read(ref _attempts);
        internal InvalidOperationException Reject(string operation)
        {
            Interlocked.Increment(ref _attempts);
            return new InvalidOperationException("只读音乐探针禁止" + operation);
        }
        public AppSettings Settings { get; } = settings;
        public bool HasUnsavedChanges => false;
        public event EventHandler? SaveStateChanged { add { } remove { } }
        public void Save() => throw Reject("保存");
        public void SaveDeferred() => throw Reject("延后保存");
        public bool TrySave() => throw Reject("尝试保存");
        public Task<bool> FlushAsync() => throw Reject("刷盘");
        public ServerProfile ResolveServer(string url) => throw Reject("修改服务器");
        public AccountProfile ResolveAccount(ServerProfile server, string username) => throw Reject("修改账号");
        public void ExportPreferences(string path) => throw Reject("导出");
        public AppSettings ReadBackup(string path) => throw Reject("读取备份");
    }

    private sealed class MusicProbeBackend : IPlaybackBackend
    {
        public string DisplayName => "离线音乐探针";
        public string? Validate() => null;
        public Task<IPlaybackHandle> StartAsync(PlaybackRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("音乐 UI 探针禁止真实播放");
    }
}
