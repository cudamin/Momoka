using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Media;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 仅在两个独选诊断轮中记录到展开前。窗口消息内只取粗分类，不落盘、不记录窗口标识。
    private List<string>? _libraryForegroundTrace;
    private long _libraryTraceStart;
    private int _libraryTraceCase;
    private bool _libraryTraceComplete;

    private void BeginLibraryForegroundTrace()
    {
        if (!_options.ProbeShell || _options.InspectShell || DualScreenProbe.IsPaired || _options.Screen != ScreenPlacement.Primary
            || _options.ProbeSections is not { Count: 1 } selected
            || !(selected.Contains(ShellProbeSections.Covers) || selected.Contains(ShellProbeSections.LibraryControls))) return;
        _libraryForegroundTrace = [];
        _libraryTraceStart = Environment.TickCount64;
        _window!.FocusChanged += ObserveLibraryActivation;
        TraceLibraryForeground("before-show");
    }

    private void ObserveLibraryActivation(bool active) => TraceLibraryForeground(active ? "activate" : "deactivate");

    private void TraceLibraryForeground(string step)
    {
        if (_libraryTraceComplete || _libraryForegroundTrace is not { } trace || _window is not { } window) return;
        if (trace.Count >= 256)
        {
            if (trace.Count == 256) trace.Add("truncated");
            return;
        }
        var foreground = Interop.Native.GetForegroundWindow();
        var kind = foreground == 0 ? "none" : foreground == window.Handle ? "main"
            : Interop.Native.GetWindowThreadProcessId(foreground, out var owner) == 0 ? "unknown"
            : owner == Environment.ProcessId ? "same-process" : "other-process";
        if (Interop.Native.GetForegroundWindow() != foreground) kind = "changed";
        if (step is "timeout" or "confirm" or "end-case") _libraryTraceComplete = true;
        trace.Add($"seq={trace.Count + 1} ms={Environment.TickCount64 - _libraryTraceStart} case={_libraryTraceCase} step={step} fg={kind}");
    }

    private void DetachLibraryForegroundTrace()
    {
        if (_libraryForegroundTrace is not null) _window!.FocusChanged -= ObserveLibraryActivation;
    }

    private void FlushLibraryForegroundTrace()
    {
        if (_libraryForegroundTrace is not { } trace) return;
        _libraryForegroundTrace = null;
        foreach (var line in trace) Momoka.Diagnostics.Log.Info("封面前台观察", line);
    }

    // 只用匿名内存图片与真实 Popup；显式展示不证明鼠标静止计时，也不移动指针或启动播放。
    private async Task HomeLibraryHoverAsync()
    {
        TraceLibraryForeground("library-start");
        using var fixture = CreateFixture();
        await fixture.SelectAsync("library-hover.invalid");
        TraceLibraryForeground("fixture-selected");
        var originalMotion = HomeMotion.PreferenceLevel;
        var originalGpu = HomeMotion.GpuPreferenceEnabled;
        var systemAnimations = new UISettings().AnimationsEnabled;
        var originalTrailers = ShellPrefs.Trailers;
        var originalTopMost = _window!.TopMost;
        var pictures = new List<BitmapImage>();
        foreach (var width in new[] { 120, 140, 160 })
        {
            var picture = await PosterLoader.DecodeAsync(await FixtureImageAsync(width, 180), 130);
            Require(picture is not null, "匿名库封面图片没有解码");
            pictures.Add(picture!);
        }
        var poster = new PosterCard
        {
            CardWidth = CardSize.LibraryWidth,
            PosterHeight = CardSize.HeightFor(CardSize.LibraryWidth, true),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 240, 0, 0)
        };
        var stage = new Grid { Padding = new Thickness(24), MinHeight = 650, IsHitTestVisible = false };
        stage.Children.Add(poster);
        var cards = new List<CardItem>();
        var readings = new List<string>();
        var captures = new List<string>();
        var focusReadings = new List<string>();
        var foregroundConfirmed = false;
        var focusLost = false;
        _root.Children.Add(stage);
        try
        {
            HomeMotion.ApplyPreference(false);
            ShellPrefs.ApplyTrailers(new TrailerSettings { HoverAutoplay = false });
            await LayoutAtClientSizeAsync(stage, 1280, 900);
            TraceLibraryForeground("stage-ready");
            var card = CreateCard("library-hover", EmbyItemType.CollectionFolder);
            card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Wall, pictures);
            poster.Card = card;
            TraceLibraryForeground("poster-before-layout");
            await LayoutAsync(poster);
            TraceLibraryForeground("poster-ready");
            if (!new AccessibilitySettings().HighContrast)
            {
                await ConfirmLibraryForegroundAsync();
                if (!DualScreenProbe.IsSecondary) _window.TopMost = true;
            }
            var preview = await ShowAsync(card);
            void ObservePreview(string step)
            {
                var popup = Get<Popup>(poster, "_previewHost");
                readings.Add($"{step} foreground={Interop.Native.GetForegroundWindow() == _window!.Handle} " +
                    $"popup={popup.IsOpen} open={Get<bool>(poster, "_previewOpen")} loaded={poster.IsLoaded}/{preview.IsLoaded} " +
                    $"original={ReferenceEquals(poster.Card, card)} child={ReferenceEquals(popup.Child, preview)} " +
                    $"bound={ReferenceEquals(Get<CardItem?>(preview, "_card"), card)}");
            }
            await SameCoverAsync(card, preview, "九宫格");
            Require(Get<Button>(preview, "PlayButton").Visibility == Visibility.Collapsed
                && Get<Grid>(preview, "EditSubscriptionSlot").Visibility == Visibility.Collapsed,
                "媒体库封面预览出现播放或编辑订阅动作");

            foreach (var preset in new[] { HomeLibraryCoverPresets.Stack, HomeLibraryCoverPresets.FilmDrift,
                HomeLibraryCoverPresets.Aurora, HomeLibraryCoverPresets.Gradient })
            {
                card.ApplyHomeLibraryCoverImages(preset, HomeLibraryCoverPresets.RequiresArtwork(preset) ? pictures : []);
                await SameCoverAsync(card, preview, preset);
                if (preset is not (HomeLibraryCoverPresets.FilmDrift or HomeLibraryCoverPresets.Aurora)
                    || new AccessibilitySettings().HighContrast) continue;
                var layers = Descendants(PreviewCover(preview)).OfType<FrameworkElement>()
                    .Where(element => element.RenderTransform is TranslateTransform).ToArray();
                Require(layers.Length == 2, "预览缺少动态封面图层");
                var aurora = preset == HomeLibraryCoverPresets.Aurora;
                var initial = ReadLayers();
                foreach (var accelerated in new[] { false, true })
                {
                    var restored = false;
                    foreach (var level in new[] { UiAnimationLevel.Full, UiAnimationLevel.Reduced, UiAnimationLevel.Full, UiAnimationLevel.Off })
                    {
                        HomeMotion.ApplyPreference(level, accelerated);
                        var moving = systemAnimations && level == UiAnimationLevel.Full;
                        var scenario = $"{preset} {level} GPU={accelerated} 系统动画={systemAnimations}";
                        if (moving) await UntilAsync(() => MovedFrom(initial));
                        else await UntilAsync(() => ReadLayers().SequenceEqual(initial));
                        var before = ReadLayers();
                        await WaitForDiagnosticsFrameAsync();
                        if (moving) await UntilAsync(() => MovedFrom(before));
                        var after = ReadLayers();
                        readings.Add($"{scenario} 图层横移与透明度 {string.Join(", ", before)} → {string.Join(", ", after)}");
                        Require(moving || after.SequenceEqual(initial), scenario + " 静态图层恢复后仍在移动");
                        RequireCurrentPreview(poster, card, preview, scenario);
                        if (accelerated && (level == UiAnimationLevel.Reduced || level == UiAnimationLevel.Full && restored))
                            await CaptureLibraryPreviewAsync($"library-hover-{(aurora ? "aurora" : "film")}-{level}-screen.png", card, preview);
                        if (level == UiAnimationLevel.Reduced) restored = true;
                    }
                }

                // 极光两层还会分别改变透明度。两次独立读数排除整段停在同一非初始位置的假阳性。
                double[] ReadLayers() => layers.SelectMany(layer =>
                {
                    var x = ((TranslateTransform)layer.RenderTransform).X;
                    return aurora ? new[] { x, layer.Opacity } : new[] { x };
                }).ToArray();

                bool MovedFrom(double[] values) => ReadLayers().Zip(values).All(pair => pair.First != pair.Second);
            }
            var heldCover = PreviewCover(preview).Content;
            preview.SetArtwork(pictures[0]);
            preview.SetLogo(pictures[1]);
            Field(preview, "_pendingArtwork", pictures[2]);
            Call(preview, "ApplyPendingArtwork");
            await LayoutAsync(preview);
            Require(ReferenceEquals(heldCover, PreviewCover(preview).Content)
                && Get<Image>(preview, "PreviewImage").Source is null
                && Get<Image>(preview, "TransitionImage").Source is null
                && Get<Grid>(preview, "LogoSlot").Visibility == Visibility.Collapsed
                && Get<Image>(preview, "LogoImage").Source is null,
                "迟到宽图、淡入队列或徽标替换了覆盖封面");
            ObservePreview("关闭覆盖前");
            card.ApplyHomeLibraryCoverImages(null, []);
            await LayoutAsync(preview);
            ObservePreview("关闭覆盖后");
            RequireCurrentPreview(poster, card, preview, "关闭覆盖后");
            Require(PreviewCover(preview).Content is null, "关闭覆盖后预览仍保留预设封面");
            typeof(CardItem).GetProperty(nameof(CardItem.Poster))!.SetValue(card, pictures[1]);
            await LayoutAsync(preview);
            ObservePreview("普通封面到达后");
            RequireCurrentPreview(poster, card, preview, "普通封面到达后");
            Require(ReferenceEquals(Get<Image>(preview, "PreviewImage").Source, pictures[1]),
                "关闭覆盖后晚到的普通封面没有补回已展开面板");
            card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Wall, []);
            await SameCoverAsync(card, preview, "图片未到");
            card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Wall, pictures);
            await SameCoverAsync(card, preview, "图片晚到");
            Require(new AccessibilitySettings().HighContrast
                || Descendants(PreviewCover(preview)).OfType<Image>().Count() == 9,
                "晚到图片没有填满九宫格");
            var coverHost = PreviewCover(preview);
            Call(poster, "ClosePreview", true);
            await UntilAsync(() => !Get<bool>(poster, "_previewOpen"));
            Require(coverHost.Content is null, "关闭与 Reset 没有释放预览封面");
            card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Stack, pictures);
            await SettleAsync();
            Require(coverHost.Content is null, "关闭后旧卡变化回填了预览封面");
            readings.Add("五种封面预设、迟到宽图/徽标拒绝、关闭覆盖后晚图与 Reset 解绑通过");

            var playlist = new CardItem(ProbeLibrary("empty-list", "自定义片单", "playlists"), fixture.Images,
                CardSize.LibraryWidth, wide: true)
            { IsHomeLibrary = true };
            cards.Add(playlist);
            poster.Card = playlist;
            await LayoutAsync(poster);
            preview = await ShowAsync(playlist);
            await SameCoverAsync(playlist, preview, "播放列表无图");
            Require(new AccessibilitySettings().HighContrast || Descendants(PreviewCover(preview)).OfType<FontIcon>()
                .Any(icon => icon.Glyph == "\uE8FD"), "改名的播放列表库没有分类插画");
            typeof(CardItem).GetProperty(nameof(CardItem.Poster))!.SetValue(playlist, pictures[0]);
            await LayoutAsync(preview);
            RequireCurrentPreview(poster, playlist, preview, "播放列表原图到达");
            Require(Get<ContentPresenter>(poster, "LibraryCoverHost").Content is null && PreviewCover(preview).Content is null
                && ReferenceEquals(Get<Image>(preview, "PreviewImage").Source, pictures[0]), "播放列表原图仍被插画覆盖");
            Call(poster, "ClosePreview", true);

            var entry = CreateCard("empty-entry", EmbyItemType.Playlist);
            poster.Card = entry;
            await LayoutAsync(poster);
            preview = await ShowAsync(entry);
            Require(Get<ContentPresenter>(poster, "LibraryCoverHost").Content is null && PreviewCover(preview).Content is null,
                "无图播放列表条目或展开面板残留首页库插画");
            preview.SetArtwork(pictures[1]);
            await UntilAsync(() => ReferenceEquals(Get<Image>(preview, "PreviewImage").Source, pictures[1]));
            RequireCurrentPreview(poster, entry, preview, "播放列表条目宽图到达");
            Require(PreviewCover(preview).Content is null, "播放列表条目的真实宽图被遮挡");
            readings.Add("首页播放列表入口缺图显示插画，库内条目和悬停预览不套用插画，原图及预览宽图正常显示");
            Call(poster, "ClosePreview", true);

            foreach (var key in new[] { HomeLayout.MoviePilotMovies, HomeLayout.MoviePilotSeries })
            {
                var opens = 0;
                var subscription = CreateCard(key, EmbyItemType.CollectionFolder, () => opens++);
                subscription.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Wall, pictures);
                poster.Card = subscription;
                await LayoutAsync(poster);
                preview = await ShowAsync(subscription);
                await SameCoverAsync(subscription, preview, key);
                Require(Get<Button>(preview, "PlayButton").Visibility == Visibility.Collapsed
                    && Get<Grid>(preview, "EditSubscriptionSlot").Visibility == Visibility.Collapsed,
                    "订阅媒体库入口预览出现播放或编辑单条订阅动作");
                Require(opens == 0 && subscription.Scope is null && subscription.Item.Source is null,
                    "展开订阅媒体库预览触发导航或绑定媒体服务器");
                var content = PreviewCover(preview).Content;
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Gradient, []);
                await SettleAsync();
                Require(ReferenceEquals(content, PreviewCover(preview).Content), "复用面板仍监听上一张库卡");
                Call(poster, "ClosePreview", true);
                subscription.ApplyHomeLibraryCoverImages(null, []);
                typeof(CardItem).GetProperty(nameof(CardItem.Poster))!.SetValue(subscription, pictures[0]);
                preview = await ShowAsync(subscription);
                preview.SetArtwork(pictures[1]);
                preview.SetLogo(pictures[2]);
                Require(PreviewCover(preview).Content is null
                    && ReferenceEquals(Get<Image>(preview, "PreviewImage").Source, pictures[0])
                    && Get<Grid>(preview, "LogoSlot").Visibility == Visibility.Collapsed
                    && Get<Button>(preview, "PlayButton").Visibility == Visibility.Collapsed
                    && Get<Grid>(preview, "EditSubscriptionSlot").Visibility == Visibility.Collapsed,
                    "未覆盖的订阅媒体库入口没有保留本身封面，或出现单条媒体动作");
                Call(poster, "ClosePreview", true);
                readings.Add(key + "：覆盖与默认封面均可展开，播放与编辑隐藏，旧卡不能回填");
            }

            foreach (var (key, type, navigate, selecting) in new[]
            {
                ("folder-hover", EmbyItemType.Folder, true, false),
                ("person-hover", EmbyItemType.Person, false, false),
                (HomeLayout.MoviePilotMovies, EmbyItemType.CollectionFolder, true, true)
            })
            {
                var blocked = CreateCard(key, type, navigate ? () => { } : null);
                blocked.IsSelecting = selecting;
                poster.Card = blocked;
                await LayoutAsync(poster);
                Require(poster.ShowPreviewForShot() is null && !Get<bool>(poster, "_previewOpen"),
                    $"不应展开的卡片打开了预览：{key} / selecting={selecting}");
            }
            Require(fixture.Actions.Plays == 0 && fixture.Actions.Opened == 0, "展示预览不能进入播放或详情服务");
            readings.Add("普通文件夹导航、人物与选择模式拦截通过；未移动指针、未起播");
            poster.Card = null;
            stage.Visibility = Visibility.Collapsed;
            await HomeLibraryHoverNavigationAsync(pictures, readings);
        }
        finally
        {
            TraceLibraryForeground("end-case");
            _window.FocusChanged -= WatchLibraryFocus;
            if (!DualScreenProbe.IsSecondary) _window.TopMost = originalTopMost;
            Call(poster, "ClosePreview", true);
            poster.Card = null;
            foreach (var card in cards) card.AbandonPoster();
            _root.Children.Remove(stage);
            HomeMotion.ApplyPreference(originalMotion, originalGpu);
            ShellPrefs.ApplyTrailers(originalTrailers);
            ResizeInspect(1420, 980);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "library-hover.txt"), readings);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "library-hover-capture.txt"), captures);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "library-hover-focus.txt"), focusReadings);
        }

        // 只等待宿主启动时已请求的前台状态。首次确认之后，失焦再恢复也不继续实拍。
        void WatchLibraryFocus(bool active)
        {
            if (active || focusLost) return;
            focusLost = true;
            focusReadings.Add($"{DateTimeOffset.Now:HH:mm:ss.fff} lost confirmed={foregroundConfirmed}");
        }

        async Task ConfirmLibraryForegroundAsync()
        {
            Require(!DualScreenProbe.IsSecondary, "覆盖预览仅允许主屏实拍");
            var polls = 0;
            bool Active() => _window!.Handle != 0 && Interop.Native.GetForegroundWindow() == _window.Handle;
            void Record(string phase, bool active) => focusReadings.Add(
                $"{DateTimeOffset.Now:HH:mm:ss.fff} {phase} polls={polls} foreground={active} lost={focusLost}");
            Record("waiting", Active());
            TraceLibraryForeground("waiting");
            try
            {
                await UntilAsync(() => { polls++; return Active(); }, attempts: 120);
            }
            catch (TimeoutException error)
            {
                Record("timeout", Active());
                TraceLibraryForeground("timeout");
                throw new TimeoutException("覆盖预览展开前未等到主窗自然取得前台，详见 library-hover-focus.txt", error);
            }
            _window.FocusChanged += WatchLibraryFocus;
            await WaitForDiagnosticsFrameAsync();
            var active = Active();
            Record("confirm", active);
            TraceLibraryForeground("confirm");
            Require(!focusLost && active, "覆盖预览展开前主窗已失去前台");
            foregroundConfirmed = true;
        }

        // 拍屏包含异步等待。期间发生的关闭或失焦即使已恢复，也不能把原卡画面记成展开的预览。
        async Task CaptureLibraryPreviewAsync(string name, CardItem card, CardPreview preview)
        {
            Require(foregroundConfirmed && !focusLost, $"覆盖预览截图前曾失去前台 {name}，详见 library-hover-focus.txt");
            var window = _window!;
            var root = _root.XamlRoot;
            var popup = Get<Popup>(poster, "_previewHost");
            var cover = PreviewCover(preview).Content;
            string? interrupted = null;

            void Record(string state) => captures.Add($"{DateTimeOffset.Now:HH:mm:ss.fff} {name} {state}");
            void Interrupt(string reason)
            {
                interrupted ??= reason;
                Record(reason);
            }
            void Focus(bool active)
            {
                if (!active) Interrupt("focus-lost");
            }
            void HostChanged(XamlRoot sender, XamlRootChangedEventArgs args)
            {
                if (!sender.IsHostVisible) Interrupt("host-hidden");
            }
            void Closed(object? sender, object args) => Interrupt("popup-closed");
            void Unloaded(object sender, RoutedEventArgs args) => Interrupt(ReferenceEquals(sender, poster)
                ? "poster-unloaded" : "preview-unloaded");

            void Check(string step)
            {
                var foreground = Interop.Native.GetForegroundWindow() == window.Handle;
                var host = root.IsHostVisible && _root.XamlRoot == root && poster.XamlRoot == root
                    && preview.XamlRoot == root && popup.XamlRoot == root;
                var original = ReferenceEquals(poster.Card, card) && ReferenceEquals(Get<Popup>(poster, "_previewHost"), popup);
                var open = Get<bool>(poster, "_previewOpen");
                var child = ReferenceEquals(popup.Child, preview);
                var bound = ReferenceEquals(Get<CardItem?>(preview, "_card"), card);
                var content = cover is not null && ReferenceEquals(PreviewCover(preview).Content, cover);
                var visible = preview.Visibility == Visibility.Visible && preview.ActualWidth > 0 && preview.ActualHeight > 0;
                var state = $"{step} foreground={foreground} host={host} original={original} popup={popup.IsOpen} open={open} " +
                    $"loaded={poster.IsLoaded}/{preview.IsLoaded} visible={visible} child={child} bound={bound} " +
                    $"cover={content} interrupted={interrupted ?? "none"}";
                Record(state);
                Require(foreground && host && original && popup.IsOpen && open && poster.IsLoaded && preview.IsLoaded
                    && visible && child && bound && content && interrupted is null, $"覆盖预览截图中断 {name} {state}");
            }

            try
            {
                window.FocusChanged += Focus;
                root.Changed += HostChanged;
                popup.Closed += Closed;
                poster.Unloaded += Unloaded;
                preview.Unloaded += Unloaded;
                Check("before");
                await SaveProbeScreenAsync(name, PopupContaining(preview));
                Check("after");
            }
            finally
            {
                preview.Unloaded -= Unloaded;
                poster.Unloaded -= Unloaded;
                popup.Closed -= Closed;
                root.Changed -= HostChanged;
                window.FocusChanged -= Focus;
            }
        }

        CardItem CreateCard(string key, string type, Action? navigate = null)
        {
            var item = new EmbyItem { Id = key, Name = "匿名库封面 " + key, Type = type };
            if (navigate is null) fixture.Session.Capture().Bind(item);
            var card = new CardItem(item, fixture.Images, CardSize.LibraryWidth, wide: true, navigate: navigate);
            cards.Add(card);
            return card;
        }

        async Task<CardPreview> ShowAsync(CardItem card)
        {
            Require(poster.ShowPreviewForShot() == card.Title, "媒体库卡片没有打开悬停预览：" + card.Item.Id);
            var preview = Get<CardPreview>(poster, "_preview");
            preview.IsHitTestVisible = false;
            await LayoutAsync(preview);
            return preview;
        }

        async Task SameCoverAsync(CardItem card, CardPreview preview, string scenario)
        {
            await LayoutAsync(poster);
            await LayoutAsync(preview);
            RequireCurrentPreview(poster, card, preview, scenario);
            var source = Get<ContentPresenter>(poster, "LibraryCoverHost");
            var target = PreviewCover(preview);
            Require(source.Content is not null && target.Content is not null, scenario + "：原卡或预览没有预设封面");
            Require(!ReferenceEquals(source.Content, target.Content), scenario + "：两个宿主复用了同一个 UI 元素");
            var surface = Get<Border>(preview, "TransitionCover");
            Require(source.ActualWidth > 0 && source.ActualHeight > 0
                && target.ActualWidth > 0 && target.ActualHeight > 0
                && target.Content is FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 }
                && Math.Abs(target.ActualWidth - surface.ActualWidth) < 1
                && Math.Abs(target.ActualHeight - surface.ActualHeight) < 1,
                scenario + "：覆盖封面没有以非零尺寸铺满预览媒体区域");
            var originalImages = Descendants(source).OfType<Image>().Select(image => image.Source).ToArray();
            var previewImages = Descendants(target).OfType<Image>().Select(image => image.Source).ToArray();
            Require(originalImages.SequenceEqual(previewImages), scenario + "：原卡与预览海报来源或次序不同");
            var originalText = Descendants(source).OfType<TextBlock>().Select(text => text.Text).ToArray();
            var previewText = Descendants(target).OfType<TextBlock>().Select(text => text.Text).ToArray();
            Require(originalText.SequenceEqual(previewText) && previewText.Contains(card.Title),
                scenario + "：原卡与预览封面标题不同");
            Require(Get<TextBlock>(preview, "TitleText").Text == card.Title, scenario + "：预览标题不属于当前卡片");
        }

        static ContentPresenter PreviewCover(CardPreview preview)
        {
            Require(preview.FindName("PreviewLibraryCoverHost") is ContentPresenter,
                "覆盖媒体库封面后，悬停预览缺少相同封面构图宿主");
            return (ContentPresenter)preview.FindName("PreviewLibraryCoverHost");
        }
    }

    private static void RequireCurrentPreview(PosterCard poster, CardItem card, CardPreview preview, string scenario)
    {
        var popup = Get<Popup>(poster, "_previewHost");
        Require(popup.IsOpen && Get<bool>(poster, "_previewOpen") && ReferenceEquals(popup.Child, preview)
            && ReferenceEquals(Get<CardItem?>(preview, "_card"), card), scenario + "：预览已关闭或换卡");
    }

    private async Task HomeLibraryHoverNavigationAsync(IReadOnlyList<BitmapImage> pictures, List<string> readings)
    {
        using var server = new SubscriptionProbeServer { Poster = await FixtureImageAsync() };
        using var fixture = CreateFixture(server);
        await fixture.SelectAsync("library-hover-navigation.invalid");
        await ConnectMoviePilotAsync(fixture);
        fixture.Settings.Ui.AnimationsEnabled = false;
        fixture.Settings.Ui.ShowHomeBanner = false;
        fixture.Settings.Ui.HomeLibraryPlacement = HomeLibraryPlacement.BelowCarousel;
        var library = new EmbyItem
        {
            Id = "library-hover-navigation",
            Name = "匿名媒体库",
            Type = EmbyItemType.CollectionFolder,
            CollectionType = "movies"
        };
        fixture.Session.Capture().Bind(library);
        var opened = new List<string>();
        var frame = new Frame { IsHitTestVisible = false };
        HomePage? home = null;
        PosterCard? activePoster = null;
        _root.Children.Add(frame);
        try
        {
            Require(frame.Navigate(typeof(HomePage), new HomeRequest(fixture.Services, [library], null)
            {
                OpenSubscriptionLibrary = opened.Add
            }), "订阅媒体库悬停导航夹具没有进入首页");
            home = (HomePage)frame.Content;
            await UntilAsync(() => home.IsReady && home.Subscriptions.ViewModel.IsReady
                && !home.Subscriptions.ViewModel.Busy
                && home.ViewModel.LibraryShelf?.Cards.Count(card => card.IsNavigation) == 2, attempts: 240);
            await LayoutAsync(home);
            var strip = Descendants(home).OfType<ShelfStrip>()
                .Single(candidate => ReferenceEquals(candidate.ItemsSource, home.ViewModel.LibraryShelf!.Cards));
            CardItem? stale = null;
            foreach (var key in new[] { HomeLayout.MoviePilotMovies, HomeLayout.MoviePilotSeries })
            {
                var card = home.ViewModel.LibraryShelf!.Cards.Single(candidate => candidate.IsNavigation && candidate.Item.Id == key);
                card.ApplyHomeLibraryCoverImages(HomeLibraryCoverPresets.Wall, pictures);
                strip.FocusOn(home.ViewModel.LibraryShelf.Cards.IndexOf(card));
                await LayoutAsync(strip);
                activePoster = Descendants(strip).OfType<PosterCard>().Single(candidate => ReferenceEquals(candidate.Card, card));
                Require(activePoster.ShowPreviewForShot() == card.Title, key + "：真实首页订阅库卡没有展开");
                var preview = Get<CardPreview>(activePoster, "_preview");
                preview.IsHitTestVisible = false;
                await LayoutAsync(preview);
                var details = Get<Button>(preview, "DetailsButton");
                Require(opened.Count == (stale is null ? 0 : 1), "展开预览提前触发了分类导航");
                ((IInvokeProvider)new ButtonAutomationPeer(details).GetPattern(PatternInterface.Invoke)).Invoke();
                await UntilAsync(() => opened.LastOrDefault() == key);
                Require(opened.Count == (stale is null ? 1 : 2), key + "：预览详情重复导航");
                await UntilAsync(() => !Get<bool>(activePoster, "_previewOpen"));
                stale = card;
                activePoster = null;
            }
            fixture.Settings.MoviePilot.Enabled = false;
            await UntilAsync(() => home.ViewModel.LibraryShelf?.Cards.All(card => !card.IsNavigation) != false);
            var before = opened.Count;
            var detached = new PosterCard { Card = stale };
            Call(home, "OnCardActionRequested", detached, new CardActionEventArgs(CardAction.Details, new Button()));
            Require(opened.Count == before, "连接失效后的旧订阅库卡仍能导航");
            Require(opened.SequenceEqual(new[] { HomeLayout.MoviePilotMovies, HomeLayout.MoviePilotSeries })
                && fixture.Actions.Plays == 0 && fixture.Actions.Opened == 0 && server.Writes.Count == 0,
                "订阅库预览导航的分类、动作数或只读约束不成立");
            readings.Add("真实首页电影/电视剧预览详情各导航一次；失效旧卡拒绝，无播放与写入");
        }
        finally
        {
            if (activePoster is not null) Call(activePoster, "ClosePreview", true);
            home?.Release();
            _root.Children.Remove(frame);
        }
    }
}
