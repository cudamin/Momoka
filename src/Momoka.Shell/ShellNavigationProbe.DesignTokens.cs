using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 三次都跑完全相同的夹具。这里只取实际值，预期和变体身份仅由 tools/check-design-tokens.py 指定。
    private Task DesignTokensAsync() => new DesignTokenCapture(this).RunAsync();

    private sealed class DesignTokenCapture(ShellNavigationProbe probe)
    {
        private static readonly (string Label, int Width)[] Steps =
            [("below", 719), ("at", 720), ("above", 721), ("back", 719), ("wide", 1960)];
        private readonly List<object> _frames = [];
        private readonly List<object> _transitions = [];
        private readonly List<object> _resizeAttempts = [];
        private string? _lostForegroundAt;
        private (int Width, int Height) _expectedPixels;
        private double _scale;
        private string _stage = "start";
        private Grid Root => probe._root;
        private DisplayArea Display => DisplayArea.GetFromWindowId(
            Microsoft.UI.Win32Interop.GetWindowIdFromWindow(probe._window!.Handle), DisplayAreaFallback.Nearest);

        internal async Task RunAsync()
        {
            Require(!DualScreenProbe.IsPaired && Display.IsPrimary, "设计参数实屏对照须由主屏单独运行");
            var restore = ThemeHost.Capture();
            var window = probe._window!;
            var handle = window.Handle;
            Require(Interop.Native.GetWindowRect(handle, out var original), "无法读取探针原窗口");
            var work = Display.WorkArea;
            var id = Guid.NewGuid().ToString("N");
            try
            {
                // 每轮只在采样前申请一次前台。控件 Focus 成功或窗口置顶都不能证明主窗处于前台。
                _stage = "foreground";
                if (!HasForeground()) window.Activate();
                await UntilAsync(HasForeground, attempts: 120);
                window.FocusChanged += WatchForeground;
                await WaitForDiagnosticsFrameAsync();
                RequireForeground();
                ApplyTheme(UiThemes.ModeDark);
                var poster = await CoverMarkedImageAsync(400, 600);
                var backdrop = await CoverMarkedImageAsync(960, 540);
                _stage = "home";
                await HomeAsync(poster, backdrop);
                _stage = "library";
                await LibraryAsync(poster, search: false);
                _stage = "search";
                await LibraryAsync(poster, search: true);
                _stage = "loading";
                await PostersAsync(poster, backdrop);
                _stage = "groups";
                await GroupsAsync(poster);
                RequireForeground();
                Require(_resizeAttempts.Count == 0, "设计参数采样发生移窗重试，详见 design-tokens.json，须重采整轮");
                _stage = "complete";
            }
            finally
            {
                try
                {
                    window.FocusChanged -= WatchForeground;
                    restore();
                    Require(Interop.Native.SetWindowPos(handle, IntPtr.Zero, original.Left, original.Top, original.Width, original.Height,
                        Interop.Native.SwpNoZOrder | Interop.Native.SwpNoActivate), "无法恢复探针窗口");
                }
                finally
                {
                    await probe.WritePerformanceEvidenceAsync("design-tokens.json", new
                    {
                        id,
                        stage = _stage,
                        work = new[] { work.X, work.Y, work.Width, work.Height },
                        lostForegroundAt = _lostForegroundAt,
                        resizeAttempts = _resizeAttempts,
                        transitions = _transitions,
                        frames = _frames
                    });
                }
            }
        }

        private static void ApplyTheme(string mode) => ThemeHost.Apply(new UiSettings
        {
            AppearanceMode = mode,
            TransparencyEffects = ThemeHost.TransparencyEnabled
        });

        private static double[] Radius(CornerRadius value) =>
            [value.TopLeft, value.TopRight, value.BottomRight, value.BottomLeft];

        private static double[] Sides(Thickness value) => [value.Left, value.Right];

        private static double[] Box(FrameworkElement element, UIElement root, Popup? popup = null)
        {
            var box = Bounds(element, root);
            return [box.X + (popup?.HorizontalOffset ?? 0), box.Y + (popup?.VerticalOffset ?? 0), box.Width, box.Height];
        }

        private static double[] Insets(FrameworkElement element, FrameworkElement page, Thickness padding = default)
        {
            var box = Bounds(element, page);
            return [box.Left + padding.Left, page.ActualWidth - box.Right + padding.Right];
        }

        private static float[]? RectangleClip(UIElement element) =>
            ElementCompositionPreview.GetElementVisual(element).Clip is Microsoft.UI.Composition.RectangleClip clip
                ? [clip.TopLeftRadius.X, clip.TopLeftRadius.Y, clip.TopRightRadius.X, clip.TopRightRadius.Y,
                    clip.BottomRightRadius.X, clip.BottomRightRadius.Y, clip.BottomLeftRadius.X, clip.BottomLeftRadius.Y]
                : null;

        private static object ShimmerRead(FrameworkElement host)
        {
            var shimmer = Descendants(host).OfType<Shimmer>().Single();
            return new
            {
                radius = Radius(shimmer.CornerRadius),
                active = shimmer.IsActive,
                clip = RectangleClip(shimmer),
                drawing = ElementCompositionPreview.GetElementChildVisual(shimmer) is not null
            };
        }

        private bool HasForeground() => probe._window is { } window && window.Handle != IntPtr.Zero
            && Interop.Native.GetForegroundWindow() == window.Handle;

        private void WatchForeground(bool active)
        {
            if (!active) _lostForegroundAt ??= _stage;
        }

        private void RequireForeground()
        {
            WatchForeground(HasForeground());
            Require(_lostForegroundAt is null, $"设计参数采样在 {_lostForegroundAt} 失去主窗前台，须重采整轮");
        }

        private object InputState()
        {
            var focus = FocusManager.GetFocusedElement(Root.XamlRoot) as FrameworkElement;
            var handle = probe._window!.Handle;
            var hasBounds = Interop.Native.GetWindowRect(handle, out var rect);
            var hasPointer = Interop.Native.GetCursorPos(out var point);
            return new
            {
                foreground = HasForeground(),
                focused = focus?.GetType().Name,
                name = focus?.Name,
                state = focus?.FocusState.ToString(),
                pointerInside = ProbeCaptureGuard.PointerInsideWindow(hasBounds, (rect.Left, rect.Top, rect.Right, rect.Bottom),
                    hasPointer, (point.X, point.Y))
            };
        }

        // 与键盘导航探针分开。给实际可聚焦元素明确的指针焦点，不关焦点视觉、不注入鼠标事件。
        private async Task SetPointerFocusAsync(FrameworkElement target, string key)
        {
            _stage = key;
            RequireForeground();
            var before = InputState();
            var accepted = target.Focus(FocusState.Pointer);
            await LayoutAsync(target);
            _transitions.Add(new { key, before, accepted, after = InputState() });
            RequireForeground();
            Require(accepted && ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot), target)
                && target.FocusState == FocusState.Pointer, $"{key} 未取得稳定指针焦点");
        }

        private bool MatchesTarget()
        {
            var root = Root.XamlRoot;
            return probe._window!.ClientSize == _expectedPixels && root.RasterizationScale == _scale
                && Math.Abs(root.Size.Width * _scale - _expectedPixels.Width) < 0.5
                && Math.Abs(root.Size.Height * _scale - _expectedPixels.Height) < 0.5;
        }

        private async Task ResizeAsync(int width)
        {
            _scale = Root.XamlRoot.RasterizationScale;
            var window = probe._window!;
            var work = Display.WorkArea;
            var height = Math.Min(840, (int)((work.Height - 48) / _scale));
            _expectedPixels = ((int)Math.Round(width * _scale), (int)Math.Round(height * _scale));
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                probe.ResizeProbeClient(width, height);
                await UntilAsync(MatchesTarget, 200);
                Require(Interop.Native.GetWindowRect(window.Handle, out var rect), "无法读取探针窗口边界");
                // 移动时不能回写刚取出的尺寸。移窗及布局完成后再验一次，防止外部调整使上一断点回流。
                var x = work.X + Math.Max(0, (work.Width - rect.Width) / 2);
                var y = work.Y + Math.Max(0, (work.Height - rect.Height) / 2);
                Require(Interop.Native.SetWindowPos(window.Handle, IntPtr.Zero, x, y, 0, 0,
                    Interop.Native.SwpNoSize | Interop.Native.SwpNoZOrder | Interop.Native.SwpNoActivate), "无法将探针窗口移入主屏工作区");
                await LayoutAsync(Root);
                if (MatchesTarget()) return;
                var actual = window.ClientSize;
                _resizeAttempts.Add(new { width, height, attempt, client = new[] { actual.Width, actual.Height }, input = InputState() });
            }
            Require(false, $"探针移窗后未稳定在 {_expectedPixels}，实测 {window.ClientSize}");
        }

        private async Task ShotAsync(string key, FrameworkElement page, object data, params Popup[] popups)
        {
            _stage = key;
            RequireForeground();
            var window = probe._window!;
            Require(MatchesTarget(), $"{key} 截图前预期 {_expectedPixels}，实测 {window.ClientSize}");
            var before = InputState();
            var display = Display;
            var work = display.WorkArea;
            Require(Interop.Native.GetWindowRect(window.Handle, out var rect), "无法复核探针窗口边界");
            var screen = display.IsPrimary && rect.Left >= work.X && rect.Top >= work.Y
                && rect.Right <= work.X + work.Width && rect.Bottom <= work.Y + work.Height;
            Require(screen || key.EndsWith("-wide", StringComparison.Ordinal) && popups.Length == 0, "实拍窗口不在主屏工作区内");
            var file = $"design-tokens-{key}-{(screen ? "screen" : "render")}.png";
            if (screen) await probe.SaveProbeScreenAsync(file, popups);
            else await probe.SaveSettledFrameAsync(Root, file);
            _frames.Add(new
            {
                key,
                file,
                screen,
                primary = display.IsPrimary,
                scale = Root.XamlRoot.RasterizationScale,
                client = new[] { window.ClientSize.Width, window.ClientSize.Height },
                width = Root.XamlRoot.Size.Width,
                page = Box(page, Root),
                theme = page.ActualTheme.ToString(),
                before,
                after = InputState(),
                data
            });
            RequireForeground();
            Require(MatchesTarget(), $"{key} 截图后预期 {_expectedPixels}，实测 {window.ClientSize}");
        }

        private async Task HomeAsync(byte[] poster, byte[] backdrop)
        {
            using var fixture = probe.CreateFixture();
            fixture.Settings.Ui.CarouselLayout = CarouselLayout.Store;
            await fixture.SelectAsync();
            var libraries = HomePosterLibraries(fixture, "tokens-home-", 3);
            var items = HomeMovies("tokens-banner-", 5);
            var ui = fixture.Settings.Ui;
            ui.ShowHomeBanner = true;
            ui.CarouselCount = items.Length;
            ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, libraries));
            foreach (var row in ui.HomeRows) row.Visible = row.Key is HomeLayout.Libraries or HomeLayout.Resume;
            fixture.Transport.Reply = HomeReplies(path => path.Contains("/Images/Backdrop", StringComparison.Ordinal) ? backdrop : poster,
                latest: items, resume: HomeMovies("tokens-shelf-", 6));
            await ResizeAsync(720);
            await probe.WithProbeFrameAsync(async frame =>
            {
                ThemeHost.Register(frame);
                var home = NavigateProbeHome(frame, fixture, libraries);
                var zone = Get<Grid>(home, "BannerZone");
                var overlay = Get<Grid>(home, "Overlay");
                var banner = Get<HomeBanner>(home, "Banner");
                var shelf = Get<ItemsRepeater>(home, "ShelfRepeater");
                var scroller = Get<ScrollView>(home, "Scroller");
                var atNavigation = new { zone = Sides(zone.Margin), overlay = Sides(overlay.Padding) };
                await UntilAsync(() => home.IsReady && home.ViewModel.Slides.Count == items.Length, 240);
                banner.ApplyDwell(HomeCarousel.MaxDwellSeconds);
                foreach (var (label, width) in Steps)
                {
                    await ResizeAsync(width);
                    await UntilAsync(() => StoreCarouselPainted(banner), 400);
                    await SetPointerFocusAsync(Get<Grid>(banner, "Root"), "home-" + label);
                    Require(banner.Layout == CarouselLayout.Store, "没有进入商店轮播");
                    await ShotAsync("home-" + label, home, new
                    {
                        zone = Sides(zone.Margin),
                        overlay = Sides(overlay.Padding),
                        banner = Insets(banner, home),
                        shelf = Insets(shelf, home),
                        hero = Box(Get<Border>(banner, "HeroClip"), Root),
                        card = Radius(Get<Border>(banner, "HeroClip").CornerRadius),
                        atNavigation
                    });
                    if (scroller.ScrollableHeight > 0) await ScrollProbeAsync(scroller, scroller.ScrollableHeight);
                    await LayoutAsync(home);
                    var first = await FirstPosterAsync(shelf);
                    await ShotAsync("shelf-" + label, home, new { shelf = Insets(shelf, home), art = Box(Get<Border>(first, "Art"), Root) });
                    if (scroller.VerticalOffset > 0) await ScrollProbeAsync(scroller, 0);
                }
            });

        }

        private async Task<PosterCard> FirstPosterAsync(FrameworkElement host)
        {
            PosterCard? first = null;
            await UntilAsync(() =>
            {
                first = Descendants(host).OfType<PosterCard>()
                    .Where(card => card.IsLoaded && card.ActualWidth > 0 && card.Card is not null)
                    .Select(card => (card, box: Bounds(card, Root)))
                    .Where(pair => pair.box.Top >= -1 && pair.box.Top < Root.ActualHeight - 28 && pair.box.Left >= -1)
                    .OrderBy(pair => pair.box.Top).ThenBy(pair => pair.box.Left).FirstOrDefault().card;
                return first is not null;
            }, 200);
            return first!;
        }

        private async Task LibraryAsync(byte[] poster, bool search)
        {
            using var fixture = await probe.CreateFixture().SelectDefaultAsync();
            var movies = HomeMovies(search ? "tokens-search-" : "tokens-library-", 9);
            fixture.Transport.Reply = WithImages(_ => poster, (request, path) =>
                (search ? Query(request, "SearchTerm") is not null : path.EndsWith("/Items/Resume", StringComparison.Ordinal))
                    ? Json(new { Items = movies, TotalRecordCount = movies.Length }) : null);
            await ResizeAsync(719);
            await probe.WithProbeFrameAsync(async frame =>
            {
                ThemeHost.Register(frame);
                var page = NavigateLibrary(frame, search ? LibraryRequest.Search(fixture.Services)
                    : LibraryRequest.ForRow(fixture.Services, HomeLayout.HomeRowTarget.Resume));
                await LayoutAsync(page);
                if (search) await page.ViewModel.SearchAsync("离线测试");
                await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy, 200);
                foreach (var (label, width) in Steps)
                {
                    await ResizeAsync(width);
                    await LayoutAsync(page);
                    var margin = Sides(Get<Grid>(page, "PageRoot").Margin);
                    var header = Insets(Get<Grid>(page, "HeaderGrid"), page);
                    if (search)
                    {
                        var input = Get<AutoSuggestBox>(page, "SearchInput");
                        var text = Descendants(input).OfType<TextBox>().First();
                        await SetPointerFocusAsync(text, "search-" + label);
                        var groups = Get<ItemsRepeater>(page, "SearchGroupsList");
                        var first = await FirstPosterAsync(groups);
                        await ShotAsync("search-" + label, page, new
                        {
                            margin,
                            header,
                            results = Insets(groups, page),
                            box = Box(input, Root),
                            search = Radius(input.CornerRadius),
                            text = Radius(text.CornerRadius),
                            count = page.ViewModel.SearchGroups.Sum(group => group.Cards.Count),
                            art = Box(Get<Border>(first, "Art"), Root)
                        });
                    }
                    else
                    {
                        var wall = Get<ItemsView>(page, "CardWall");
                        var first = await FirstPosterAsync(wall);
                        await ShotAsync("library-" + label, page, new
                        {
                            margin,
                            header,
                            wall = Insets(wall, page, wall.Padding),
                            scrollRight = Insets(page.TableScroll, page)[1],
                            alpha = page.AlphaShown,
                            art = Box(Get<Border>(first, "Art"), Root)
                        });
                    }
                }
            });
        }

        private async Task PostersAsync(byte[] poster, byte[] backdrop)
        {
            using var fixture = await probe.CreateFixture().SelectDefaultAsync();
            var item = ProbeMovie("tokens-poster", "匿名海报", "poster", "backdrop");
            var library = fixture.Session.Capture().Bind(ProbeLibrary("tokens-loading", "离线媒体库"));
            var list = Pending<bool>();
            var image = Pending<bool>();
            var reply = CardDetailReplies(() => item,
                path => path.Contains("/Images/Backdrop", StringComparison.Ordinal) ? backdrop : poster, "设计参数只允许匿名读取");
            fixture.Transport.Reply = async (request, token) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/Items", StringComparison.Ordinal)) await list.Task.WaitAsync(token);
                if (path.Contains("/Images/", StringComparison.Ordinal)) await image.Task.WaitAsync(token);
                return await reply(request, token);
            };
            await ResizeAsync(1140);
            try
            {
                await probe.WithProbeFrameAsync(async frame =>
                {
                    ThemeHost.Register(frame);
                    var page = NavigateLibrary(frame, LibraryRequest.ForLibrary(fixture.Services, library,
                        HomeLayout.LibraryKey(library), fixture.Session.Capture()));
                    var placeholders = Get<Canvas>(page, "LibraryLoadingPosters");
                    await UntilAsync(() => placeholders.Children.Count > 0 && placeholders.Visibility == Visibility.Visible, 240);
                    await LayoutAsync(placeholders);
                    var tile = (Border)placeholders.Children[0];
                    await ShotAsync("loading", page, new
                    {
                        art = Box(tile, Root),
                        frame = Radius(tile.CornerRadius),
                        shimmer = ShimmerRead(tile)
                    });
                    list.SetResult(true);
                    var wall = Get<ItemsView>(page, "CardWall");
                    var source = await FirstPosterAsync(wall);
                    await UntilAsync(() => source.Card?.ImagePending == true, 200);
                    await LayoutAsync(source);
                    item = source.Card!.Item;
                    await ReadCardAsync("pending");
                    image.SetResult(true);
                    await WaitImageAsync();
                    await ReadCardAsync("arrived");
                    await PreviewAsync(source, page);

                    // 对同一已实现的模板容器走清空、绑定新条目、重新取图；不冒充滚动触发的虚拟化回收。
                    var before = source.ConnectedPoster.Source;
                    var next = fixture.Session.Capture().Bind(ProbeMovie("tokens-rebound", "另一张海报", "poster"));
                    var rebound = new CardItem(next, fixture.Images, (int)Math.Round(source.Card!.CardWidth));
                    source.Card = null;
                    source.Card = rebound;
                    await rebound.EnsurePosterAsync();
                    await WaitImageAsync();
                    Require(!ReferenceEquals(before, source.ConnectedPoster.Source), "重绑后仍在显示旧图源");
                    await ReadCardAsync("rebound");
                    ApplyTheme(UiThemes.ModeLight);
                    await UntilAsync(() => source.ActualTheme == ElementTheme.Light);
                    await LayoutAsync(source);
                    await ReadCardAsync("light");
                    ApplyTheme(UiThemes.ModeDark);
                    await UntilAsync(() => source.ActualTheme == ElementTheme.Dark);
                    await LayoutAsync(source);
                    await ReadCardAsync("dark");

                    async Task WaitImageAsync()
                    {
                        await UntilAsync(() => source.ConnectedPoster.Source is BitmapSource { PixelWidth: > 0 }
                            && !source.PosterArrivalRunning, 240);
                        await LayoutAsync(source);
                    }

                    async Task ReadCardAsync(string key)
                    {
                        Require(Descendants(wall).Contains(source), "海报容器已被替换");
                        var inner = Get<Grid>(source, "ArtContent");
                        var art = Get<Border>(source, "Art");
                        var clip = ElementCompositionPreview.GetElementVisual(inner).Clip as CompositionGeometricClip;
                        var rounded = clip?.Geometry as CompositionRoundedRectangleGeometry;
                        await ShotAsync(key, page, new
                        {
                            id = source.Card!.Item.Id,
                            pending = source.Card.ImagePending,
                            image = source.ConnectedPoster.Source is BitmapSource,
                            art = Box(art, Root),
                            content = Box(inner, Root),
                            frame = Radius(art.CornerRadius),
                            surface = Radius(Get<Border>(source, "PosterSurface").CornerRadius),
                            library = Radius(Get<Border>(source, "LibraryCoverSurface").CornerRadius),
                            clip = rounded is null ? null : new[] { rounded.CornerRadius.X, rounded.CornerRadius.Y },
                            clipSize = rounded is null ? null : new[] { rounded.Size.X, rounded.Size.Y },
                            shimmer = ShimmerRead(inner)
                        });
                    }
                });
            }
            finally
            {
                list.TrySetResult(true);
                image.TrySetResult(true);
            }
            _stage = "detail";
            await probe.WithProbeFrameAsync(async frame =>
            {
                ThemeHost.Register(frame);
                Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, item),
                    new SuppressNavigationTransitionInfo()), "离线详情导航失败");
                var detail = (DetailPage)frame.Content;
                await UntilAsync(() => detail.IsReady && detail.ViewModel.StillImage is not null, 240);
                await LayoutAsync(detail);
                var still = Get<Border>(detail, "PosterStill");
                await ShotAsync("detail", detail, new
                {
                    art = Box(still, Root),
                    frame = Radius(still.CornerRadius),
                    shimmer = ShimmerRead(still),
                    surface = Radius(Get<Border>(detail, "PosterSurface").CornerRadius),
                    shade = Radius(Get<Border>(detail, "CoverShade").CornerRadius),
                    button = Radius(Get<Button>(detail, "CoverButton").CornerRadius),
                    image = Get<Image>(detail, "PosterImage").Source is BitmapSource
                });
            });
            Require(fixture.Actions.Plays == 0, "设计参数探针触发了播放");
        }

        private async Task PreviewAsync(PosterCard source, LibraryPage page)
        {
            _stage = "preview";
            var window = probe._window!;
            var original = window.TopMost;
            try
            {
                window.TopMost = true;
                Require(source.ShowPreviewForShot() == source.Card!.Title, "实际海报没有打开预览");
                var preview = Get<CardPreview>(source, "_preview");
                var popup = Get<Popup>(source, "_previewHost");
                preview.IsHitTestVisible = false;
                await UntilAsync(() => Get<Image>(preview, "PreviewImage").Source is BitmapSource
                    && Get<CancellationTokenSource?>(source, "_previewArtwork") is null, 240);
                await LayoutAsync(preview);
                var media = Get<Border>(preview, "Media");
                Require(popup.IsOpen && ReferenceEquals(popup.Child, preview), "海报预览已关闭");
                await ShotAsync("preview", page, new
                {
                    art = Box(media, preview, popup),
                    frame = Radius(media.CornerRadius),
                    surface = Radius(Get<Border>(preview, "TransitionCover").CornerRadius),
                    card = Radius(Get<Border>(preview, "Surface").CornerRadius),
                    details = Radius(Get<Button>(preview, "DetailsButton").CornerRadius),
                    clip = RectangleClip(Get<Grid>(preview, "Panel"))
                }, popup);
            }
            finally
            {
                try { Call(source, "ClosePreview", true); }
                finally { window.TopMost = original; }
            }
        }

        private async Task GroupsAsync(byte[] poster)
        {
            using var server = new SubscriptionProbeServer { Poster = poster };
            var (_, service) = SubscriptionService(server);
            var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
            var dialog = new MoviePilotSeasonPicker { XamlRoot = Root.XamlRoot };
            dialog.ViewModel.Attach(service, subscription.Media, picker: true);
            try
            {
                await dialog.ViewModel.ReloadAsync();
                var showing = dialog.ShowAsync();
                try
                {
                    await LayoutAsync(dialog);
                    var group = Descendants(dialog).OfType<Button>().First(button => button.Name == "PickEpisodeGroup" && button.ActualWidth > 0);
                    var selection = Descendants(group).OfType<Border>().First(border => border.Name == "EpisodeGroupSelection");
                    var season = Descendants(dialog).OfType<Border>().First(border => border.Name == "SeasonSelection");
                    var toggle = Descendants(dialog).OfType<Button>().First(button => button.Name == "ToggleSeasonCard");
                    var image = Descendants(toggle).OfType<Border>().First(border => border.Child is Image);
                    await ShotAsync("picker", Root, new
                    {
                        button = Radius(group.CornerRadius),
                        selection = Radius(selection.CornerRadius),
                        season = Radius(season.CornerRadius),
                        image = Radius(image.CornerRadius)
                    }, probe.PopupContaining(dialog));
                }
                finally { dialog.Hide(); await showing; }

                var seasons = new MoviePilotMediaSeasonsView { Margin = new Thickness(32) };
                seasons.Attach(dialog.ViewModel);
                Root.Children.Add(seasons);
                try
                {
                    await LayoutAsync(seasons);
                    var group = Descendants(seasons).OfType<Button>().First(button => button.Name == "SwitchEpisodeGroup" && button.ActualWidth > 0);
                    await ShotAsync("seasons", seasons, new { button = Radius(group.CornerRadius) });
                }
                finally { Root.Children.Remove(seasons); }
            }
            finally { dialog.ViewModel.Cancel(); }
            Require(server.Writes.Count == 0, "剧集组样式只读取匿名资料，禁止提交订阅");
        }
    }
}
