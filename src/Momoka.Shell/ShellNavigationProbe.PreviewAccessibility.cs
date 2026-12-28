using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Interop;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 无指针分区走正式卡片截图入口。鼠标停留与按钮排除另由 PreviewButtonDwellAsync 检验。
    private async Task PreviewAccessibilityAsync()
    {
        const string title = "播放 {0} · Winter Lights and the Quiet Snowfall over the Northern Mountains · 山谷里的冬日来信";
        const string overview = "A winter journey through the mountains. On the longest night of the year, " +
            "lights begin to appear above the snow. 这是一段用于核对窄窗截断的匿名简介。";
        using var fixture = CreateFixture();
        await fixture.SelectAsync("preview-accessibility.invalid");
        var restore = ThemeHost.Capture();
        var language = UiText.Language;
        var topMost = _window!.TopMost;
        var log = Path.Combine(_options.Paths.LogDirectory, "preview-accessibility.txt");
        var failures = new List<string>();
        var readings = new List<string>();
        var stage = new Grid { IsHitTestVisible = false };
        _root.Children.Add(stage);
        try
        {
            if (!DualScreenProbe.IsSecondary) _window.TopMost = true;
            foreach (var (locale, mode, size, width, shade) in new[]
            {
                (UiLanguages.Chinese, UiThemes.ModeDark, 14, 760, 235),
                (UiLanguages.English, UiThemes.ModeLight, 14, 760, 25),
                (UiLanguages.Chinese, UiThemes.ModeLight, 20, 360, 235),
                (UiLanguages.English, UiThemes.ModeDark, 20, 360, 25)
            })
            {
                UiLanguage.Initialize(locale);
                ThemeHost.Apply(new UiSettings
                {
                    AppearanceMode = mode,
                    Appearance = new() { Shared = new UiAppearanceProfile { FontSize = size } }
                });
                await LayoutAtClientSizeAsync(stage, width, 720);
                Require(Math.Abs(_root.ActualWidth - width) < 2, "预览窗口未达到指定宽度");
                var english = locale == UiLanguages.English;
                var key = $"{locale}-{mode}-{size}-{width}";
                var image = await PreviewFixtureImageAsync((byte)shade);
                var poster = new PosterCard
                {
                    CardWidth = 170,
                    PosterHeight = 255,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var details = 0;
                poster.ActionRequested += (_, args) =>
                {
                    Require(args.Action == CardAction.Details, "预览详情触发了其他操作");
                    details++;
                };
                stage.Children.Add(poster);
                try
                {
                    foreach (var state in new[] { "resume", "play", "virtual" })
                    {
                        var item = new EmbyItem
                        {
                            Id = $"preview-{Guid.NewGuid():N}",
                            Name = title,
                            Overview = overview,
                            Type = state == "virtual" ? EmbyItemType.Episode : EmbyItemType.Movie,
                            RunTimeTicks = TimeSpan.FromMinutes(24).Ticks,
                            ProductionYear = 2026,
                            CommunityRating = 8.6f,
                            Genres = ["Drama", "Comedy", "Family"]
                        };
                        if (state == "resume") item.UserData = new() { PlaybackPositionTicks = TimeSpan.FromMinutes(6).Ticks };
                        if (state == "virtual") item.LocationType = "Virtual";
                        var card = new CardItem(fixture.Session.Capture().Bind(item), fixture.Images, 170,
                            upcoming: state == "virtual", fetchPoster: _ => Task.FromResult(image));
                        poster.Card = card;
                        try
                        {
                            await card.EnsurePosterAsync();
                            await UntilAsync(() => card.Poster is not null);
                            await LayoutAsync(poster);
                            Require(poster.ShowPreviewForShot() == card.Title, "媒体卡未打开预览");
                            await InspectAsync(poster, state, card.Title);
                        }
                        finally
                        {
                            Call(poster, "ClosePreview", true);
                            card.AbandonPoster();
                        }
                    }
                    Require(details == 3 && fixture.Actions.Plays == 0, "预览详情未准确执行或越界起播");
                }
                finally { stage.Children.Remove(poster); }

                var seasonal = new MoviePilotSubscriptionCard(new MoviePilotSubscription
                {
                    Id = 8,
                    Media = new MoviePilotMedia { Title = title, Type = "电视剧", Season = 2 },
                    Data = System.Text.Json.JsonSerializer.SerializeToElement(new { })
                });
                try
                {
                    if (seasonal.Title != title + (english ? " · Season 2" : " · 第 2 季"))
                        failures.Add($"{key} 订阅季名错误 {seasonal.Title}");
                }
                finally { seasonal.Release(); }
                var subscription = new MoviePilotSubscriptionCard(new MoviePilotSubscription
                {
                    Id = 7,
                    ShowSubscriber = true,
                    Media = new MoviePilotMedia
                    {
                        Title = title,
                        Type = "电视剧",
                        Overview = overview,
                        MediaSource = "themoviedb",
                        MediaId = "123456789012345678901234567890"
                    },
                    Data = System.Text.Json.JsonSerializer.SerializeToElement(new
                    {
                        total_episode = 12,
                        lack_episode = 5,
                        vote = 8.6,
                        username = title
                    })
                });
                var tile = new MoviePilotSubscriptionPoster { Card = subscription, Width = 170, Height = 255 };
                tile.DetailsRequested += (_, _) => details++;
                stage.Children.Add(tile);
                try
                {
                    subscription.Poster = await PosterLoader.DecodeAsync(image, 400);
                    await LayoutAsync(tile);
                    Call(tile, "OpenPreview");
                    await InspectAsync(tile, "subscription", subscription.Title);
                    Require(details == 4 && fixture.Actions.Plays == 0, "订阅预览未触发详情或越界起播");
                }
                finally
                {
                    Call(tile, "ClosePreview", true);
                    stage.Children.Remove(tile);
                    subscription.Release();
                }

                async Task InspectAsync(FrameworkElement owner, string state, string rawTitle)
                {
                    var id = $"{key}-{state}";
                    var popup = Get<Popup>(owner, "_previewHost");
                    var preview = Get<CardPreview>(owner, "_preview");
                    Require(popup.IsOpen && preview.IsHitTestVisible, $"{id} 预览不可交互");
                    preview.IsHitTestVisible = false;
                    await LayoutAsync(preview);
                    await UntilAsync(() => !Get<bool>(preview, "_running"));
                    await LayoutAsync(preview);
                    var sub = state == "subscription";
                    var resume = state == "resume";
                    var play = Get<Button>(preview, "PlayButton");
                    var action = sub ? Get<Button>(preview, "EditSubscriptionButton") : play;
                    var open = Get<Button>(preview, "DetailsButton");
                    var heading = Bounds(Get<StackPanel>(preview, "Heading"), preview);
                    var metadata = Get<TextBlock>(preview, "MetaText");
                    var meta = Bounds(metadata, preview);
                    var synopsis = Bounds(Get<TextBlock>(preview, "OverviewText"), preview);
                    var cover = Bounds(Get<Border>(preview, "TransitionCover"), preview);
                    var media = Bounds(Get<Border>(preview, "Media"), preview);
                    var text = Get<TextBlock>(preview, "TitleText");
                    var gap = state == "virtual" ? media.Right - heading.Right : Bounds(action, preview).Left - heading.Right;
                    readings.Add($"{id} theme={preview.ActualTheme} size={preview.ActualWidth}x{preview.ActualHeight} " +
                        $"titleFont={text.FontSize} heading={heading} gap={gap:0.##} meta={meta} media={media} image={shade} " +
                        $"overview={synopsis} cover={cover} trimmed={metadata.IsTextTrimmed}");
                    Check(preview.ActualTheme == (mode == UiThemes.ModeDark ? ElementTheme.Dark : ElementTheme.Light), "弹层系统控件主题未跟随页面");
                    Check(text.Text == rawTitle && text.ActualWidth > 0 && text.MaxLines == 2, "媒体原名或标题行数错误");
                    Check(Math.Abs(gap - (state == "virtual" ? 0 : 12)) <= 1.5, "标题与可见操作间距不符");
                    Check(meta.Right <= media.Right + 1.5, "资料行溢出内容边界");
                    Check(synopsis.Bottom <= media.Top + 1 && synopsis.Bottom <= cover.Top + 1, "图片覆盖简介");
                    Check(Math.Abs(media.Top - cover.Top) <= 1.5 && Math.Abs(media.Left - cover.Left) <= 1.5
                        && Math.Abs(media.Width - cover.Width) <= 1.5 && Math.Abs(media.Height - cover.Height) <= 1.5,
                        "实际封面与占位区域错位");
                    Check(Math.Max(media.Bottom, cover.Bottom) <= preview.ActualHeight + 1, "图片底部超出预览");
                    Check(play.Visibility == (sub || state == "virtual" ? Visibility.Collapsed : Visibility.Visible), "播放显隐错误");
                    Check(Get<FrameworkElement>(preview, "EditSubscriptionSlot").Visibility == (sub ? Visibility.Visible : Visibility.Collapsed), "编辑显隐错误");
                    Check(Get<StackPanel>(preview, "ResumeBlock").Visibility == (resume ? Visibility.Visible : Visibility.Collapsed), "续播显隐错误");
                    var expected = sub ? english ? $"View subscription details for {rawTitle}" : $"查看{rawTitle}订阅详情"
                        : english ? $"View details for {rawTitle}" : $"查看{rawTitle}详情";
                    Match("details", new ButtonAutomationPeer(open).GetName(), expected);
                    var rating = sub ? $"{8.6:0.0} / 10" : "8.6";
                    Match("rating", AutomationProperties.GetName(Get<TextBlock>(preview, "RatingText")),
                        english ? $"Rating {rating}" : $"评分 {rating}");
                    if (sub || resume)
                    {
                        var footer = Bounds(Get<StackPanel>(preview, sub ? "SubscriptionBlock" : "ResumeBlock"), preview);
                        readings.Add($"{id} footer={footer}");
                        Check(Math.Max(media.Bottom, cover.Bottom) <= footer.Top + 1 && footer.Bottom <= preview.ActualHeight + 1,
                            "底部信息被遮挡");
                    }
                    if (sub)
                    {
                        Match("edit", new ButtonAutomationPeer(action).GetName(), english ? "Edit subscription" : "编辑订阅");
                        Match("subscriber", Get<TextBlock>(preview, "SubscriptionUserText").Text, title);
                        Match("episodes", Get<TextBlock>(preview, "SubscriptionProgressText").Text, english ? "7 / 12 episodes" : "7 / 12 集");
                        Match("metadata", metadata.Text, "TMDB · 123456789012345678901234567890 · " + (english ? "TV series" : "电视剧"));
                        Check(metadata.TextTrimming == TextTrimming.CharacterEllipsis && metadata.IsTextTrimmed, "长编号未按剩余空间省略");
                    }
                    else if (state != "virtual")
                    {
                        var label = resume ? english ? "Resume" : "继续播放" : english ? "Play" : "播放";
                        Match("label", Get<TextBlock>(preview, "PlayText").Text, label);
                        Match("poster-tip", Get<CardItem>(preview, "_card").PlayActionTip,
                            resume ? english ? "Resume (6:00)" : "继续播放（6:00）" : english ? "Play now" : "立即播放");
                        Match("tip", ToolTipService.GetToolTip(play)?.ToString(), label);
                        Match("play", new ButtonAutomationPeer(play).GetName(),
                            resume ? english ? "Resume (6:00)" : "继续播放（6:00）" : label);
                        if (resume)
                        {
                            var progress = new ProgressBarAutomationPeer(Get<ProgressBar>(preview, "ResumeProgress"));
                            Match("progress", progress.GetName(), english ? "Watch progress 6:00 / 24:00" : "观看进度 6:00 / 24:00");
                        }
                    }
                    if (DualScreenProbe.IsSecondary)
                        await SaveSettledFrameAsync(preview, $"preview-accessibility-{id}-render.png");
                    else await SaveProbeScreenAsync($"preview-accessibility-{id}-screen.png", popup);
                    var count = details;
                    InvokeSubscriptionButton(open);
                    await UntilAsync(() => !popup.IsOpen && details > count);
                    Require(details == count + 1, "单次预览详情重复分发");

                    void Match(string field, string? actual, string value)
                    {
                        readings.Add($"{id} {field}={actual}");
                        Check(actual == value, $"{field} 期望 {value}，实测 {actual}");
                    }

                    void Check(bool condition, string message)
                    {
                        if (!condition) failures.Add($"{id} {message}");
                    }
                }
            }
            if (DualScreenProbe.IsSecondary) readings.Add("focus skipped=secondary-no-activation");
            else await CheckPreviewFocusAsync(fixture, readings, failures);
            if (!DualScreenProbe.IsSecondary) await CheckLatePreviewArtworkAsync(fixture, readings);
            Require(failures.Count == 0, $"预览有 {failures.Count} 处异常，详见 preview-accessibility.txt。{failures.FirstOrDefault()}");
        }
        finally
        {
            _root.Children.Remove(stage);
            UiLanguage.Initialize(language);
            restore();
            if (!DualScreenProbe.IsSecondary) _window.TopMost = topMost;
            ResizeInspect(1420, 980);
            File.WriteAllLines(log, readings.Concat(failures));
        }
    }

    // A 的宽图另有一个真实读者。换绑后仅取消弹层的需求，服务仍会完成该请求并实际解码。
    private async Task CheckLatePreviewArtworkAsync(Fixture fixture, List<string> readings)
    {
        var fallback = await PreviewFixtureImageAsync(235);
        var dark = await PreviewFixtureImageAsync(25);
        var landscape = await FixtureImageAsync(640, 320);
        var scope = fixture.Session.Capture();
        CardItem Card(string name) => new(scope.Bind(new EmbyItem
        {
            Id = $"late-{Guid.NewGuid():N}",
            Name = name,
            Type = EmbyItemType.Movie,
            ImageTags = new() { [EmbyImageStore.Thumb] = "wide" },
            Overview = "匿名宽图交接",
            Genres = ["Drama"],
            CommunityRating = 8.6f,
            LocalTrailerCount = 0
        }), fixture.Images, 170, fetchPoster: _ => Task.FromResult(fallback));
        var first = Card("Late A");
        var second = Card("Current B");
        var poster = new PosterCard { Card = first, CardWidth = 170, PosterHeight = 255 };
        var host = new Button { Content = poster, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var actions = 0;
        host.Click += (_, _) => actions++;
        poster.ActionRequested += (_, _) => actions++;
        var downloads = Get<SharedWork<byte[]?>>(fixture.Images, "_downloads");
        var held = Pending<bool>();
        var release = Pending<bool>();
        var oldRequests = 0;
        var newRequests = 0;
        var original = fixture.Transport.Reply;
        fixture.Transport.Reply = async (request, token) =>
        {
            Require(request.Method == HttpMethod.Get, "跨卡预览只允许匿名读取");
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith($"/Items/{first.Item.Id}/Images/Thumb", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref oldRequests);
                held.TrySetResult(true);
                await release.Task.WaitAsync(token).ConfigureAwait(false);
                return Picture(dark);
            }
            if (!path.EndsWith($"/Items/{second.Item.Id}/Images/Thumb", StringComparison.Ordinal))
                throw new InvalidOperationException("跨卡预览出现意外请求");
            Interlocked.Increment(ref newRequests);
            return Picture(landscape);
        };
        Task<BitmapImage?>? shared = null;
        _root.Children.Add(host);
        try
        {
            await Task.WhenAll(first.EnsurePosterAsync(), second.EnsurePosterAsync());
            await UntilAsync(() => first.Poster is not null && second.Poster is not null);
            await LayoutAsync(poster);
            Require(poster.ShowPreviewForShot() == first.Title, "跨卡预览未打开第一张卡");
            var popup = Get<Popup>(poster, "_previewHost");
            var preview = Get<CardPreview>(poster, "_preview");
            var picture = Get<Image>(preview, "PreviewImage");
            var transition = Get<Image>(preview, "TransitionImage");
            await held.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var oldToken = Get<CancellationTokenSource>(poster, "_previewArtwork").Token;
            var width = (int)Math.Round(preview.Width);
            shared = first.LoadPreviewArtworkAsync(width, CancellationToken.None);
            await UntilAsync(() => downloads.Demands == 2 && !Get<bool>(preview, "_running"));
            Require(oldRequests == 1 && !oldToken.IsCancellationRequested && !shared.IsCompleted
                && ReferenceEquals(picture.Source, first.Poster), "第一张卡未显示占位海报或未共享同一份待返回宽图");
            readings.Add($"late A waiting requests={oldRequests} demands={downloads.Demands} width={width}");
            await SaveProbeScreenAsync("preview-late-a-held-screen.png", popup);
            poster.Card = second;
            Require(oldToken.IsCancellationRequested && poster.ShowPreviewForShot() == second.Title,
                "换卡没有取消第一张卡的弹层请求或没有打开第二张卡");
            await LayoutAsync(preview);
            await UntilAsync(() => !Get<bool>(preview, "_running") && Get<CancellationTokenSource?>(poster, "_previewArtwork") is null
                && Get<Storyboard?>(preview, "_artworkFade") is null && Get<BitmapImage?>(preview, "_pendingArtwork") is null);
            var key = PosterCache.Key(scope.Connection, second.Item.Id, EmbyImageStore.Thumb, "wide", width);
            Require(PosterCache.TryGet(key, out var wide) && ReferenceEquals(wide, picture.Source)
                && !ReferenceEquals(wide, second.Poster) && wide.PixelWidth > wide.PixelHeight, "第二张卡没有显示本次读取的横图");
            var details = Get<Button>(preview, "DetailsButton");
            Require(details.Focus(FocusState.Keyboard), "第二张卡的详情未接受程序键盘聚焦");
            var mutations = 0;
            var pictureToken = picture.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) => mutations++);
            var transitionToken = transition.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) => mutations++);
            try
            {
                await SaveProbeScreenAsync("preview-late-b-ready-screen.png", popup);
                Require(!shared.IsCompleted && downloads.Demands == 1 && Current(), "旧请求提前结束或第二张卡未就绪");
                readings.Add($"late B ready requests={newRequests} oldCancelled={oldToken.IsCancellationRequested} focus=direct-keyboard");
                release.TrySetResult(true);
                var old = await shared.WaitAsync(TimeSpan.FromSeconds(5));
                Require(old is not null && old.PixelHeight > old.PixelWidth && !ReferenceEquals(old, wide), "旧宽图没有在换卡后解码");
                await WaitForDiagnosticsFrameAsync();
                await SaveProbeScreenAsync("preview-late-b-after-screen.png", popup);
                readings.Add($"late A decodedAfterB=true oldRequests={oldRequests} newRequests={newRequests} mutations={mutations} " +
                    $"demands={downloads.Demands} current={Current()} actions={actions} plays={fixture.Actions.Plays}");
                Require(oldRequests == 1 && newRequests == 1 && mutations == 0 && downloads.Demands == 0 && Current(),
                    "旧图迟到改变了新预览的图、标题、焦点或操作状态");
            }
            finally
            {
                picture.UnregisterPropertyChangedCallback(Image.SourceProperty, pictureToken);
                transition.UnregisterPropertyChangedCallback(Image.SourceProperty, transitionToken);
            }

            bool Current() => ReferenceEquals(Get<Popup>(poster, "_previewHost"), popup) && popup.IsOpen
                && ReferenceEquals(popup.Child, preview) && preview.IsHitTestVisible && Get<bool>(preview, "_shown")
                && ReferenceEquals(Get<CardItem>(preview, "_card"), second) && Get<TextBlock>(preview, "TitleText").Text == second.Title
                && ReferenceEquals(picture.Source, wide) && transition.Source is null && Get<BitmapImage?>(preview, "_pendingArtwork") is null
                && ReferenceEquals(FocusManager.GetFocusedElement(preview.XamlRoot), details) && details.FocusState == FocusState.Keyboard
                && actions == 0 && fixture.Actions.Plays == 0;
        }
        finally
        {
            release.TrySetResult(true);
            Call(poster, "ClosePreview", true);
            _root.Children.Remove(host);
            first.AbandonPoster();
            second.AbandonPoster();
            fixture.Transport.Reply = original;
            if (shared is not null) await shared;
        }
    }

    // 独立检查台才等待实际按键。复用自动分区的匿名卡片与宿主，但不走程序导航或直接聚焦。
    private async Task PreviewKeyboardAsync()
    {
        Require(_options.InspectShell && !DualScreenProbe.IsPaired, "预览按键只在独立匿名检查台观察");
        using var fixture = CreateFixture();
        await fixture.SelectAsync("preview-keys.invalid");
        var readings = new List<string> { $"run={Guid.NewGuid():N} process={Environment.ProcessId}" };
        var prompt = new TextBlock
        {
            Margin = new Thickness(24, 56, 24, 0),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetAutomationId(prompt, "PreviewKeyboardInstruction");
        AutomationProperties.SetLiveSetting(prompt, AutomationLiveSetting.Polite);
        _root.Children.Add(prompt);
        try
        {
            await CheckPreviewFocusAsync(fixture, readings, [], prompt);
            readings.Add($"complete steps=2 plays={fixture.Actions.Plays}");
        }
        finally
        {
            _root.Children.Remove(prompt);
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "preview-keyboard.txt"), readings);
        }
    }

    private async Task ObservePreviewTabAsync(Popup popup, CardPreview preview, FocusNavigationDirection direction,
        TextBlock prompt, List<string> readings, Func<object?, string> describe)
    {
        var root = preview.XamlRoot;
        var window = _window!;
        var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(window.Handle);
        bool Front() => Native.GetForegroundWindow() == window.Handle && Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
            id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).IsPrimary;
        var reverse = direction == FocusNavigationDirection.Previous;
        var expected = Get<Button>(preview, reverse ? "PlayButton" : "DetailsButton");
        var start = FocusManager.GetFocusedElement(root);
        readings.Add($"{direction} start={describe(start)} expected={expected.Name} foreground={Front()}");
        Require(Front() && popup.IsOpen && ReferenceEquals(start, popup), "预览开窗后未处于主屏前台或焦点起点已变");
        var keys = 0;
        var moves = 0;
        var validKey = false;
        var validMove = false;
        // 失去前台或换过弹层后，即使下一帧重新激活，也不能把迟到的键和移焦拼在一起。
        var current = true;
        void Activated(bool active) => current &= active;
        bool CheckSession()
        {
            current = current && Front() && popup.IsOpen && ReferenceEquals(popup.Child, preview)
                && ReferenceEquals(popup.XamlRoot, root) && ReferenceEquals(preview.XamlRoot, root)
                && expected.IsLoaded && expected.IsEnabled && expected.Visibility == Visibility.Visible;
            return current;
        }
        KeyRoutedEventArgs? seen = null;
        KeyEventHandler down = (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Tab || ReferenceEquals(seen, args)) return;
            seen = args;
            keys++;
            var shift = Native.ShiftHeld;
            var control = Native.CtrlHeld;
            var alt = Native.AltHeld;
            var repeat = args.KeyStatus.WasKeyDown;
            var before = FocusManager.GetFocusedElement(root);
            validKey = shift == reverse && !control && !alt && !repeat && CheckSession() && ReferenceEquals(before, start);
            readings.Add($"{direction} tab={keys} shift={shift} ctrl={control} alt={alt} repeat={repeat} before={describe(before)} validKey={validKey}");
        };
        void Getting(object sender, GettingFocusEventArgs args)
        {
            moves++;
            validMove = keys == 1 && CheckSession() && args.InputDevice == FocusInputDeviceKind.Keyboard && args.Direction == direction
                && ReferenceEquals(args.OldFocusedElement, start) && ReferenceEquals(args.NewFocusedElement, expected);
            readings.Add($"{direction} move={moves} device={args.InputDevice} direction={args.Direction} state={args.FocusState} " +
                $"old={describe(args.OldFocusedElement)} proposed={describe(args.NewFocusedElement)} validMove={validMove}");
        }
        // 轻关闭弹层自身可持焦。实际按键可能从 Popup 起步，不一定经过其 Child 的可视父链。
        var openToken = popup.RegisterPropertyChangedCallback(Popup.IsOpenProperty, (_, _) => current = false);
        window.FocusChanged += Activated;
        popup.AddHandler(UIElement.PreviewKeyDownEvent, down, handledEventsToo: true);
        preview.AddHandler(UIElement.PreviewKeyDownEvent, down, handledEventsToo: true);
        preview.GettingFocus += Getting;
        try
        {
            var prefix = reverse ? "preview-keyboard-previous" : "preview-keyboard-next";
            await SaveProbeScreenAsync($"{prefix}-start-screen.png", popup);
            Require(CheckSession() && keys == 0 && moves == 0 && ReferenceEquals(FocusManager.GetFocusedElement(root), start),
                $"{direction} 提示前起点或窗口已变化");
            prompt.Text = reverse ? "第 2 步  按一次 Shift+Tab，移到播放按钮。请勿按确认键。" : "第 1 步  按一次 Tab，移到详情按钮。请勿按确认键。";
            readings.Add($"{direction} ready");
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "preview-keyboard.txt"), readings);
            await UntilAsync(() => !CheckSession() || keys != 0 || moves != 0, attempts: 2400);
            Require(CheckSession(), $"{direction} 预览键盘观察中断，窗口或弹层已改变");
            await WaitForDiagnosticsFrameAsync();
            var actual = FocusManager.GetFocusedElement(root);
            readings.Add($"{direction} after={describe(actual)} keys={keys} moves={moves} open={popup.IsOpen} foreground={Front()}");
            Require(keys == 1 && validKey && moves == 1 && validMove && CheckSession()
                && ReferenceEquals(actual, expected) && expected.FocusState == FocusState.Keyboard,
                $"{direction} 缺少真实 Tab 按键、移焦事件或目标按钮键盘焦点，详见 preview-keyboard.txt");
            var box = expected.TransformToVisual(preview).TransformBounds(new Rect(0, 0, expected.ActualWidth, expected.ActualHeight));
            readings.Add($"{direction} target={expected.Name} bounds={box.X + popup.HorizontalOffset},{box.Y + popup.VerticalOffset}," +
                $"{box.Width},{box.Height} scale={root.RasterizationScale} systemFocus={expected.UseSystemFocusVisuals}");
            await SaveProbeScreenAsync($"{prefix}-focus-screen.png", popup);
            Require(CheckSession() && keys == 1 && moves == 1 && box.Width > 0 && box.Height > 0
                && ReferenceEquals(FocusManager.GetFocusedElement(root), expected) && expected.FocusState == FocusState.Keyboard,
                $"{direction} 拍屏期间焦点、按键或目标发生变化");
        }
        finally
        {
            window.FocusChanged -= Activated;
            popup.UnregisterPropertyChangedCallback(Popup.IsOpenProperty, openToken);
            readings.Add($"{direction} end={describe(FocusManager.GetFocusedElement(root))} keys={keys} moves={moves} open={popup.IsOpen} current={current}");
            prompt.Text = "";
            preview.GettingFocus -= Getting;
            preview.RemoveHandler(UIElement.PreviewKeyDownEvent, down);
            popup.RemoveHandler(UIElement.PreviewKeyDownEvent, down);
        }
    }

    // 单独挂首页同型的可聚焦宿主。前面的截图容器禁用命中，不用它推断实际 Tab 路径。
    private async Task CheckPreviewFocusAsync(Fixture fixture, List<string> readings, List<string> failures, TextBlock? prompt = null)
    {
        var image = await PreviewFixtureImageAsync(235);
        CardItem Card(string name) => new(fixture.Session.Capture().Bind(new EmbyItem
        {
            Id = $"focus-{Guid.NewGuid():N}",
            Name = name,
            Type = EmbyItemType.Movie,
            Overview = "匿名焦点检查",
            Genres = ["Drama"],
            CommunityRating = 8.6f,
            LocalTrailerCount = 0
        }), fixture.Images, 170, fetchPoster: _ => Task.FromResult(image));
        var first = Card("Focus A");
        var second = Card("Focus B");
        var poster = new PosterCard { Card = first, CardWidth = 170, PosterHeight = 255 };
        var host = new Button
        {
            Content = poster,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var hostClicks = 0;
        host.Click += (_, _) => hostClicks++;
        var actions = new List<(CardAction Action, CardItem? Card)>();
        poster.ActionRequested += (_, args) => actions.Add((args.Action, poster.Card));
        string Describe(object? value) => value switch
        {
            null => "none",
            UIElement target => $"{(ReferenceEquals(target, host) ? "host" : (target as FrameworkElement)?.Name)}/{target.GetType().Name}/{target.FocusState}",
            _ => $"other/{value.GetType().Name}"
        };
        void Losing(object sender, LosingFocusEventArgs args) => readings.Add(
            $"focus losing old={Describe(args.OldFocusedElement)} proposed={Describe(args.NewFocusedElement)} direction={args.Direction}");
        host.LosingFocus += Losing;
        _root.Children.Add(host);
        try
        {
            await Task.WhenAll(first.EnsurePosterAsync(), second.EnsurePosterAsync());
            await UntilAsync(() => first.Poster is not null && second.Poster is not null);
            await LayoutAsync(poster);
            Require(ReferenceEquals(Get<FocusWatch>(poster, "_focus").HostControl, host), "预览未接入卡片焦点宿主");
            var root = poster.XamlRoot;
            var navigation = new FindNextElementOptions { SearchRoot = root.Content };
            // Popup 可把焦点交给非 Control 对象。保留真实返回值，仅在判断按钮时收窄类型。
            object? Focused() => FocusManager.GetFocusedElement(root);
            string Location() => Describe(Focused());
            async Task DrainAsync()
            {
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Require(host.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ready.TrySetResult()),
                    "预览焦点检查无法排入界面队列");
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(2));
                await WaitForDiagnosticsFrameAsync();
            }

            foreach (var direction in new[] { FocusNavigationDirection.Next, FocusNavigationDirection.Previous })
            {
                Require(host.Focus(FocusState.Keyboard) && ReferenceEquals(Focused(), host) && host.FocusState == FocusState.Keyboard,
                    "预览宿主未获得键盘焦点");
                await DrainAsync();
                readings.Add($"focus {direction} preopen={Location()} hostState={host.FocusState}");
                Require(ReferenceEquals(Focused(), host) && host.FocusState == FocusState.Keyboard, "打开预览前宿主焦点已变化");
                Require(poster.ShowPreviewForShot() == first.Title, "持焦检查未打开第一张卡");
                readings.Add($"focus {direction} immediate={Location()} hostState={host.FocusState}");
                var popup = Get<Popup>(poster, "_previewHost");
                var preview = Get<CardPreview>(poster, "_preview");
                var open = Get<Button>(preview, "DetailsButton");
                await LayoutAsync(preview);
                await UntilAsync(() => !Get<bool>(preview, "_running"));
                if (prompt is not null)
                {
                    await ObservePreviewTabAsync(popup, preview, direction, prompt, readings, Describe);
                    Call(poster, "ClosePreview", true);
                    await DrainAsync();
                    var returned = ReferenceEquals(Focused(), host) && host.FocusState == FocusState.Keyboard;
                    readings.Add($"keys {direction} actions={actions.Count} hostClicks={hostClicks} plays={fixture.Actions.Plays} returned={returned} focus={Location()}");
                    Require(actions.Count == 0 && hostClicks == 0 && fixture.Actions.Plays == 0 && !popup.IsOpen && returned,
                        "预览 Tab 触发了操作、未正常收起或没有归还宿主键盘焦点");
                    continue;
                }
                var old = Descendants(preview).ToHashSet();
                bool Inside() => Focused() is Button { FocusState: FocusState.Keyboard } button && old.Contains(button);
                var start = Focused();
                var fromHost = ReferenceEquals(start, host) && host.FocusState == FocusState.Keyboard;
                var origin = fromHost ? "host" : start is null ? "root-empty" : "root-other";
                var route = Inside() ? "automatic" : "unobserved";
                readings.Add($"focus {direction} start={Describe(start)} hostState={host.FocusState} origin={origin} detailsTabStop={open.IsTabStop}");
                // 即使弹窗打开后根上暂时没有焦点，也从真实起点尝试一次。重复目标（含 null）即停。
                var visited = new HashSet<object?>(ReferenceEqualityComparer.Instance);
                while (!Inside() && popup.IsOpen && visited.Add(Focused()))
                {
                    var moved = FocusManager.TryMoveFocus(direction, navigation);
                    await WaitForDiagnosticsFrameAsync();
                    readings.Add($"focus {direction} moved={moved} to={Location()} open={popup.IsOpen}");
                    if (Inside()) route = !moved ? "automatic" : fromHost ? "tab" : origin;
                    if (!moved || Focused() is null) break;
                }
                // 直接聚焦只验证真实持焦后的退场，不能据此宣称从宿主 Tab 可达。
                if (!Inside())
                {
                    route = "direct-keyboard";
                    Require(popup.IsOpen && open.Focus(FocusState.Keyboard), "详情按钮不能获得真实键盘焦点");
                    await WaitForDiagnosticsFrameAsync();
                }
                readings.Add($"focus {direction} route={route} visited={visited.Count} before={Location()}");
                Require(Inside() && popup.IsOpen && Get<bool>(preview, "_shown") && ReferenceEquals(Get<CardItem>(preview, "_card"), first),
                    "退出前实际焦点不在第一张预览的按钮内");
                if (direction == FocusNavigationDirection.Next) Call(poster, "ClosePreview", false);
                else poster.Card = second;
                await UntilAsync(() => !popup.IsOpen);
                await DrainAsync();
                var restored = ReferenceEquals(Focused(), host) && host.FocusState == FocusState.Keyboard;
                var closed = !popup.IsOpen && !preview.IsHitTestVisible && !Get<bool>(preview, "_shown") && !Get<bool>(preview, "_running")
                    && !VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Contains(popup) && Get<CardItem?>(preview, "_card") is null;
                readings.Add($"focus {direction} after={Location()} restored={restored} closed={closed} actions={actions.Count} hostClicks={hostClicks}");
                if (!restored || !closed || actions.Count != 0 || hostClicks != 0 || fixture.Actions.Plays != 0)
                    failures.Add($"focus {direction} 预览收起或复用后未恢复宿主键盘焦点，或意外执行了操作");
            }

            if (prompt is not null) return;
            poster.Card = first;
            await LayoutAsync(poster);
            Require(poster.ShowPreviewForShot() == first.Title, "旧请求检查未重新打开第一张卡");
            await CheckOldInvokeAsync(Get<Popup>(poster, "_previewHost"), Get<CardPreview>(poster, "_preview"));

            async Task CheckOldInvokeAsync(Popup popup, CardPreview preview)
            {
                await LayoutAsync(preview);
                await UntilAsync(() => !Get<bool>(preview, "_running"));
                var open = Get<Button>(preview, "DetailsButton");
                var stale = (IInvokeProvider)new ButtonAutomationPeer(open).GetPattern(PatternInterface.Invoke);
                var clicks = 0;
                var reopened = false;
                var crossed = false;
                void Clicked(object sender, RoutedEventArgs args)
                {
                    clicks++;
                    if (clicks == 1) crossed = reopened && ReferenceEquals(poster.Card, second);
                    readings.Add($"focus click={clicks} owner={poster.Card?.Title} shown={Get<bool>(preview, "_shown")} actions={actions.Count}");
                }
                open.Click += Clicked;
                try
                {
                    Call(poster, "ClosePreview", false);
                    Require(!Get<bool>(preview, "_shown") && !preview.IsHitTestVisible, "旧预览退出时仍可交互");
                    readings.Add($"focus stale attached={popup.IsOpen} running={Get<bool>(preview, "_running")}");
                    // 在 A 退出时提交真实 UIA；不能等 B 打开后才调用旧 provider，那会成为一次有效的新请求。
                    stale.Invoke();
                    var synchronous = clicks;
                    poster.Card = second;
                    reopened = poster.ShowPreviewForShot() == second.Title;
                    await DrainAsync();
                    await UntilAsync(() => !Get<bool>(preview, "_running"));
                    readings.Add($"focus stale synchronous={synchronous} crossRound={(crossed ? "observed" : "unobserved")} " +
                        $"clicks={clicks} actions={actions.Count} hostClicks={hostClicks} reopened={reopened} open={popup.IsOpen}");
                    Require(clicks == 1 && actions.Count == 0 && hostClicks == 0 && reopened && popup.IsOpen && preview.IsHitTestVisible
                        && Get<bool>(preview, "_shown") && ReferenceEquals(Get<Popup>(poster, "_previewHost"), popup)
                        && ReferenceEquals(Get<CardItem>(preview, "_card"), second) && Get<TextBlock>(preview, "TitleText").Text == second.Title
                        && ReferenceEquals(Get<Button>(Get<CardPreview>(poster, "_preview"), "DetailsButton"), open),
                        "未收到旧详情 Click、请求穿透到新卡或新预览被关闭");
                    InvokeSubscriptionButton(open);
                    await UntilAsync(() => !popup.IsOpen && actions.Count > 0);
                    await DrainAsync();
                    readings.Add($"focus fresh clicks={clicks} actions={actions.Count} hostClicks={hostClicks} plays={fixture.Actions.Plays}");
                    Require(clicks == 2 && actions.Count == 1 && actions[0].Action == CardAction.Details && ReferenceEquals(actions[0].Card, second)
                        && !popup.IsOpen && !preview.IsHitTestVisible && !Get<bool>(preview, "_shown")
                        && hostClicks == 0 && fixture.Actions.Plays == 0, "新详情未准确执行一次或意外起播");
                }
                finally { open.Click -= Clicked; }
            }
        }
        finally
        {
            Call(poster, "ClosePreview", true);
            host.LosingFocus -= Losing;
            _root.Children.Remove(host);
            first.AbandonPoster();
            second.AbandonPoster();
        }
    }

    private static Task<byte[]> PreviewFixtureImageAsync(byte shade)
    {
        const int width = 200, height = 300;
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = pixels[i + 1] = pixels[i + 2] = shade;
            pixels[i + 3] = 255;
        }
        return EncodeFixturePngAsync(pixels, width, height);
    }

    // 每颗按钮先确认真实命中，再等过静止阈值。每张卡最后移到无操作处，防止预览整体失效造成假阳性。
    private async Task PreviewButtonDwellAsync()
    {
        Require(ShellProbeSections.AllowsPointer(_options.ProbeSections) && !DualScreenProbe.IsSecondary,
            "预览按钮检查只在允许系统鼠标的主屏分区运行");
        using var fixture = CreateFixture();
        await fixture.SelectAsync("preview-buttons.invalid");
        var image = await PreviewFixtureImageAsync(235);
        var item = new EmbyItem
        {
            Id = $"buttons-{Guid.NewGuid():N}",
            Name = "冬日来信",
            Type = EmbyItemType.Movie,
            Overview = "一封冬日的来信。",
            Genres = ["Drama"],
            CommunityRating = 8.6f,
            LocalTrailerCount = 0
        };
        var card = new CardItem(fixture.Session.Capture().Bind(item), fixture.Images, 170, fetchPoster: _ => Task.FromResult(image));
        var poster = new PosterCard { Card = card, CardWidth = 170, PosterHeight = 255 };
        var subscription = new MoviePilotSubscriptionCard(new MoviePilotSubscription
        {
            Id = 1,
            Media = new MoviePilotMedia { Title = "冬日来信", Type = "电视剧" },
            Data = System.Text.Json.JsonSerializer.SerializeToElement(new { total_episode = 12, lack_episode = 5 })
        })
        { Poster = await PosterLoader.DecodeAsync(await PreviewFixtureImageAsync(25), 400) };
        var tile = new MoviePilotSubscriptionPoster { Card = subscription, Width = 170, Height = 255 };
        var actions = 0;
        var more = 0;
        var failures = new List<string>();
        poster.ActionRequested += (_, e) =>
        {
            actions++;
            if (e.Action == CardAction.More && ReferenceEquals(e.Anchor, Get<Button>(poster, "MoreButton"))) more++;
        };
        tile.OpenRequested += (_, _) => actions++;
        tile.MenuRequested += (_, _) => { actions++; more++; };
        var label = new TextBlock
        {
            Text = "封面按钮停留检查",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 52, 0, 0)
        };
        var stage = new Grid();
        stage.Children.Add(label);
        var window = _window!;
        var topMost = window.TopMost;
        var pointer = new ShellProbePointer(window.Handle);
        var readings = new List<string>();
        var moved = 0;
        Point last = default;
        PointerEventHandler movement = (_, args) =>
        {
            last = args.GetCurrentPoint(_root).Position;
            moved++;
        };
        _root.Children.Add(stage);
        _root.AddHandler(UIElement.PointerMovedEvent, movement, true);
        try
        {
            window.TopMost = true;
            await LayoutAtClientSizeAsync(stage, 760, 720);
            readings.Add($"begin primary={!DualScreenProbe.IsSecondary} allowed={ShellProbeSections.AllowsPointer(_options.ProbeSections)} " +
                $"size={_root.ActualWidth}x{_root.ActualHeight} scale={_root.XamlRoot.RasterizationScale}");
            await FocusPointerWindowAsync(pointer, label);
            var located = pointer.PinAfterFocus();
            var focused = Native.GetForegroundWindow() == window.Handle;
            var down = Native.MouseButtonDown();
            readings.Add($"focused={focused} down={down} located={located}");
            Require(located && focused && !down, "聚焦后无法安全跟踪指针");
            await CheckAsync(poster, "CardMotion", ["PlayButton", "WatchedButton", "FavoriteButton", "MoreButton"]);
            await CheckAsync(tile, "PressMotion", ["SubscriptionMore"]);
            Require(actions == 0 && fixture.Actions.Plays == 0, "单纯停留不应触发播放或卡片操作");
            readings.Add($"dwellComplete=true actions={actions} plays={fixture.Actions.Plays}");
            var saved = HomeMotion.PreferenceLevel;
            var gpu = HomeMotion.GpuPreferenceEnabled;
            try
            {
                await CheckHeldAsync(poster, "CardMotion", "MoreButton");
                await CheckHeldAsync(tile, "PressMotion", "SubscriptionMore");
                Require(failures.Count == 0, string.Join("，", failures));
            }
            finally { HomeMotion.ApplyPreference(saved, gpu); }
            Require(actions == 2 && more == 2 && fixture.Actions.Plays == 0 && !Native.MouseButtonDown()
                && HomeMotion.PreferenceLevel == saved && HomeMotion.GpuPreferenceEnabled == gpu, "长按检查收尾未复位");
            readings.Add($"holdComplete=true more={more} actions={actions} plays={fixture.Actions.Plays} restored={saved}/{gpu}");
        }
        finally
        {
            _root.RemoveHandler(UIElement.PointerMovedEvent, movement);
            _root.Children.Remove(stage);
            card.AbandonPoster();
            subscription.Release();
            try { pointer.Dispose(); }
            finally
            {
                readings.Add($"pointerRestored={pointer.Restored} interruption={pointer.Interruption ?? "none"}");
                window.TopMost = topMost;
                ResizeInspect(1420, 980);
                File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "preview-button-dwell.txt"), readings);
            }
        }
        Require(pointer.Restored, "预览按钮检查未能确认指针已归还");

        async Task CheckAsync(FrameworkElement owner, string motion, string[] buttons)
        {
            owner.HorizontalAlignment = HorizontalAlignment.Center;
            owner.VerticalAlignment = VerticalAlignment.Center;
            var hover = Get<CoverHoverSession>(owner, "_hover");
            var transform = Get<CompositeTransform>(owner, motion);
            stage.Children.Add(owner);
            try
            {
                await LayoutAsync(owner);
                if (owner == poster)
                {
                    await card.EnsurePosterAsync();
                    await UntilAsync(() => card.Poster is not null);
                }
                var art = Bounds(Get<FrameworkElement>(owner, "Art"), _root);
                await MoveAsync(owner, new Point(art.Left + 22, art.Top + 45));
                await UntilAsync(() => hover.Hovered && hover.IsDwellPending);
                foreach (var name in buttons)
                {
                    owner.UpdateLayout();
                    var button = Get<Button>(owner, name);
                    var bounds = Bounds(button, _root);
                    Require(button.Visibility == Visibility.Visible && button.IsEnabled && bounds.Width > 0 && bounds.Height > 0,
                        $"{name} 不可交互，无法证明停留排除");
                    var point = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                    var target = await MoveAsync(button, point);
                    Require(!hover.IsDwellPending && !hover.IsDwellReady, $"{name} 未立即取消计时");
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    await Task.Delay(PosterHoverDwell.DelayMs + 150);
                    var shade = Get<Border>(owner, "HoverShade").Opacity;
                    readings.Add($"{name} moved={moved} hit={last} stationaryMs={watch.ElapsedMilliseconds} " +
                        $"pending={hover.IsDwellPending} ready={hover.IsDwellReady} open={hover.IsPreviewOpen} " +
                        $"scale={transform.ScaleX}/{transform.ScaleY} shade={shade:0.##}");
                    var stable = pointer.CheckPosition();
                    var held = pointer.Holds(target);
                    var hit = Hit(button, last);
                    var near = Native.GetCursorPos(out var at) && Math.Abs(at.X - target.X) <= 1 && Math.Abs(at.Y - target.Y) <= 1;
                    var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot).Select(p => p.Child?.GetType().Name);
                    readings.Add($"{name} stable={stable} held={held} near={near} foreground={Native.GetForegroundWindow() == window.Handle} " +
                        $"owns={pointer.Owns(target)} ownsOrPopup={pointer.Owns(target, ownedPopup: true)} left={Native.LeftButtonDown()} " +
                        $"right={Native.KeyDown((int)Windows.System.VirtualKey.RightButton)} hitButton={hit} over={button.IsPointerOver} " +
                        $"popups=[{string.Join(",", popups)}]");
                    Require(stable && held && hit, $"{name} 实际落点已变化");
                    Require(hover.Hovered && !hover.IsDwellPending && !hover.IsDwellReady && !hover.IsPreviewOpen
                        && !Get<bool>(owner, "_previewOpen") && Get<Popup?>(owner, "_previewHost")?.IsOpen != true,
                        $"{name} 静止时误触预览或丢失悬停");
                    Require(transform.ScaleX == 1 && transform.ScaleY == 1 && shade > .75, $"{name} 停留时封面放大或未压暗");
                    await CompositionPlaybackProbe.SaveScreenAsync(window,
                        Path.Combine(_options.Paths.LogDirectory, $"preview-button-{name}-screen.png"), validateEdges: false);
                    Require(pointer.CheckPosition() && pointer.Holds(target), $"{name} 取证期间指针已离开");
                }
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                var anchor = await MoveAsync(owner, new Point(art.Left + 34, art.Top + 63));
                await UntilAsync(() => hover.IsDwellPending);
                await UntilAsync(() => hover.IsPreviewOpen && Get<Popup>(owner, "_previewHost").IsOpen);
                Require(pointer.CheckPosition() && pointer.Holds(anchor, ownedPopup: true)
                    && elapsed.ElapsedMilliseconds >= PosterHoverDwell.DelayMs, "离开按钮后预览提前弹出或指针发生偏移");
                readings.Add($"{owner.GetType().Name} open=true observedMs={elapsed.ElapsedMilliseconds} actions={actions}");
            }
            finally
            {
                Call(owner, "ClosePreview", true);
                stage.Children.Remove(owner);
            }
        }

        // 无命令宿主的匿名卡片。只对命中确认过的右下角“更多”发一次按住和松开，截图编码留到松开后。
        async Task CheckHeldAsync(FrameworkElement owner, string motion, string name)
        {
            var hover = Get<CoverHoverSession>(owner, "_hover");
            var transform = Get<CompositeTransform>(owner, motion);
            var before = actions;
            var captures = new List<(string Step, CompositionPlaybackProbe.MotionScreenFrame Frame)>();
            stage.Children.Add(owner);
            try
            {
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
                await LayoutAsync(owner);
                if (owner == poster)
                {
                    await card.EnsurePosterAsync();
                    await UntilAsync(() => card.Poster is not null);
                }
                var art = Get<FrameworkElement>(owner, "Art");
                var rect = Bounds(art, _root);
                await MoveAsync(owner, new Point(rect.Left + 22, rect.Top + 45));
                await UntilAsync(() => hover.Hovered && !Moving());
                var button = Get<Button>(owner, name);
                var box = Bounds(button, _root);
                var target = await MoveAsync(button, new Point(box.Left + box.Width / 2, box.Top + box.Height / 2));
                Require(button.IsEnabled && button.IsLoaded && button.IsPointerOver && button.Visibility == Visibility.Visible
                    && button.Name is ("MoreButton" or "SubscriptionMore") && !hover.IsPreviewOpen && !hover.IsPressed
                    && !hover.IsDwellPending && Hit(button, last)
                    && VisualTreeHelper.FindElementsInHostCoordinates(last, _root).OfType<ButtonBase>().FirstOrDefault() == button
                    && Native.GetCursorPos(out var current) && pointer.Owns(current) && pointer.CheckPosition() && pointer.Holds(target),
                    $"{name} 更多按钮按下前命中失效");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                Require(MusicVolumeInput.LeftButton(true), $"{name} 左键按下未送达");
                try
                {
                    await UntilAsync(() => hover.IsPressed && button.IsPressed, attempts: 12);
                    await Task.Delay(150);
                    await UntilAsync(() => !Moving(), attempts: 12);
                    Capture("full");
                    HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                    Capture("gpu", screen: false);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                    Capture("reduced", screen: false);
                    HomeMotion.ApplyPreference(UiAnimationLevel.Off, true);
                    await Task.Delay(65);
                    Capture("off");
                }
                finally { Require(MusicVolumeInput.LeftButton(false), $"{name} 左键未释放"); }
                await UntilAsync(() => !hover.IsPressed && !button.IsPressed && !Native.LeftButtonDown());
                foreach (var (step, frame) in captures)
                    await frame.SaveAsync(Path.Combine(_options.Paths.LogDirectory, $"poster-hold-{name}-{step}-screen.png"));
                readings.Add($"{name} released=true more={more} actions={actions} plays={fixture.Actions.Plays} scale={transform.ScaleX}/{transform.ScaleY}");
                Require(pointer.CheckPosition() && pointer.Holds(target) && !Moving() && !hover.IsPreviewOpen
                    && transform.ScaleX == 1 && transform.ScaleY == 1 && actions == before + 1 && more == actions
                    && fixture.Actions.Plays == 0, $"{name} 松开后没有回原尺寸、命令不唯一或误触其它操作");

                bool Moving() => Get<FeedbackMotion?>(owner, "_motion")?.Current is not null;

                void Capture(string step, bool screen = true)
                {
                    Require(button.IsPressed && hover.IsPressed && !hover.IsPreviewOpen && !Moving() && actions == before
                        && Hit(button, last) && pointer.Owns(target) && Native.LeftButtonDown() && Native.GetCursorPos(out var at)
                        && Math.Abs(at.X - target.X) <= 1 && Math.Abs(at.Y - target.Y) <= 1, $"{name} 长按期间失去命中或触发其它动作");
                    var expected = step == "off" || !HomeMotion.SystemAnimationsEnabled ? 1 : .985;
                    var shade = Get<Border>(owner, "HoverShade").Opacity;
                    var shown = Bounds(art, _root);
                    readings.Add($"{name} step={step} heldMs={watch.ElapsedMilliseconds} system={HomeMotion.SystemAnimationsEnabled} " +
                        $"pressed={button.IsPressed}/{hover.IsPressed} expected={expected} scale={transform.ScaleX}/{transform.ScaleY} " +
                        $"layout={art.ActualWidth}x{art.ActualHeight} shown={shown.Width}x{shown.Height} shade={shade} actions={actions}");
                    if (Math.Abs(transform.ScaleX - expected) > .0001 || Math.Abs(transform.ScaleY - expected) > .0001
                        || Math.Abs(shown.Width - expected * art.ActualWidth) > .1 || Math.Abs(shown.Height - expected * art.ActualHeight) > .1
                        || shade < .75) failures.Add($"{name} {step} 长按缩放或静态遮罩异常");
                    if (!screen) return;
                    RequireIslandMatchesClient();
                    var frame = CompositionPlaybackProbe.CaptureMotionFrame(window.Handle, watch.ElapsedMilliseconds, null);
                    Require(frame.Pixels.Stable, $"{name} 取证期间客户区发生变化");
                    captures.Add((step, frame));
                }
            }
            finally { stage.Children.Remove(owner); }
        }

        bool Hit(FrameworkElement target, Point local) =>
            VisualTreeHelper.FindElementsInHostCoordinates(local, _root).Contains(target);

        async Task<NativePoint> MoveAsync(FrameworkElement expected, Point local)
        {
            var target = ProbeScreenPoint(local);
            if (ShellProbePointer.At(target))
            {
                local.X += 4;
                target = ProbeScreenPoint(local);
            }
            var before = moved;
            var scale = _root.XamlRoot.RasterizationScale;
            var destination = string.IsNullOrEmpty(expected.Name) ? expected.GetType().Name : expected.Name;
            var preHit = Hit(expected, local);
            var preForeground = Native.GetForegroundWindow() == window.Handle;
            var preOwns = pointer.Owns(target);
            var preDown = Native.MouseButtonDown();
            var preStable = pointer.CheckPosition();
            var sent = preHit && preForeground && preOwns && !preDown && preStable && pointer.TryMove(target);
            var pinned = false;
            try
            {
                Require(sent, $"无法安全移动到 {destination}");
                await UntilAsync(() => moved > before && Math.Abs(last.X - local.X) * scale <= 1.5
                    && Math.Abs(last.Y - local.Y) * scale <= 1.5 && pointer.Holds(target));
                pinned = Hit(expected, last) && pointer.Pin(target, out _);
                Require(pinned, $"指针未命中 {destination}");
                return target;
            }
            catch (TimeoutException error)
            {
                throw new TimeoutException($"{destination} 未确认指针送达，详见 preview-button-dwell.txt", error);
            }
            finally
            {
                var dx = (last.X - local.X) * scale;
                var dy = (last.Y - local.Y) * scale;
                readings.Add($"move={destination} layout={expected.ActualWidth}x{expected.ActualHeight} preHit={preHit} " +
                    $"preForeground={preForeground} preOwns={preOwns} preDown={preDown} preStable={preStable} " +
                    $"sent={sent} events={moved - before} scale={scale} dxPx={dx:0.##} dyPx={dy:0.##} " +
                    $"near={ShellProbePointer.At(target)} foreground={Native.GetForegroundWindow() == window.Handle} " +
                    $"owns={pointer.Owns(target)} ownsOrPopup={pointer.Owns(target, ownedPopup: true)} down={Native.MouseButtonDown()} " +
                    $"hit={moved > before && Hit(expected, last)} pinned={pinned}");
            }
        }
    }
}
