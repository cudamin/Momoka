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
