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

    // 单独挂首页同型的可聚焦宿主。前面的截图容器禁用命中，不用它推断实际 Tab 路径。
    private async Task CheckPreviewFocusAsync(Fixture fixture, List<string> readings, List<string> failures)
    {
        var image = await PreviewFixtureImageAsync(235);
        CardItem Card(string name) => new(fixture.Session.Capture().Bind(new EmbyItem
        {
            Id = $"focus-{Guid.NewGuid():N}", Name = name, Type = EmbyItemType.Movie,
            Overview = "匿名焦点检查", Genres = ["Drama"], CommunityRating = 8.6f, LocalTrailerCount = 0
        }), fixture.Images, 170, fetchPoster: _ => Task.FromResult(image));
        var first = Card("Focus A");
        var second = Card("Focus B");
        var poster = new PosterCard { Card = first, CardWidth = 170, PosterHeight = 255 };
        var host = new Button
        {
            Content = poster, Padding = new Thickness(0), BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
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
}
