using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Composition;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Media;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Foundation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 匿名数据、真实控件与 Popup.Closed；不移动指针，不启动媒体播放。
    private async Task HoverPreviewAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync("hover-preview.invalid");
        var portrait = await FixtureImageAsync(400, 600);
        var landscape = await FixtureImageAsync(800, 400);
        var logoBytes = await FixtureImageAsync(420, 88);
        var originalTheme = ThemeHost.Current;
        var originalMotion = HomeMotion.PreferenceLevel;
        var originalGpu = HomeMotion.GpuPreferenceEnabled;
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        Get<FrameworkElement>(shell, "SignIn").Visibility = Visibility.Collapsed;
        var shellRoot = Get<Grid>(shell, "Root");
        var poster = new PosterCard { CardWidth = 170, PosterHeight = 255 };
        var stage = new Grid { Padding = new Thickness(24), MinHeight = 650 };
        poster.HorizontalAlignment = HorizontalAlignment.Center;
        poster.VerticalAlignment = VerticalAlignment.Top;
        poster.Margin = new Thickness(0, 260, 0, 0);
        stage.Children.Add(poster);
        var scroll = new ScrollViewer { Content = stage, IsHitTestVisible = false };
        shellRoot.Children.Add(scroll);
        _root.Children.Add(shell);
        var readings = new List<string>();
        var actions = 0;
        var runId = Guid.NewGuid().ToString("N");
        poster.ActionRequested += (_, args) =>
        {
            if (args.Action == CardAction.Details)
            {
                ItemCommands.Handle(fixture.Session, fixture.Actions, poster, args);
                return;
            }
            Require(args.Action == CardAction.Play, "预览按钮产生了非播放动作");
            actions++;
        };
        var originalTopMost = _window!.TopMost;
        try
        {
            // 弹窗打开后再切换宿主的置顶状态，可能使截图只拍到下面的原卡。
            _window.TopMost = true;
            TraceLibraryForeground("hover-top-on");
            foreach (var width in new[] { 1280, 760, 360 })
            {
                await LayoutAtClientSizeAsync(scroll, width, 900);
                Require(Math.Abs(_root.ActualWidth - width) < 2, "窗口实际宽度未到达请求值");
                Require(shell.KeyboardAcceleratorPlacementMode == Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden
                    && shellRoot.KeyboardAcceleratorPlacementMode == Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Auto,
                    "壳级快捷键提示未隐藏或业务控件提示被一并抑制");
                Require(shell.KeyboardAccelerators.Count == 2 && shell.KeyboardAccelerators.All(key => key.IsEnabled),
                    "关闭提示时移除了快捷键");
                Require(ToolTipService.GetToolTip(Get<Button>(shell, "BackButton"))?.ToString()?.Contains("返回", StringComparison.Ordinal) == true,
                    "返回按钮的显式提示丢失");
                foreach (var scenario in new[] { "resume", "empty", "virtual" })
                {
                    var pending = new ConcurrentQueue<TaskCompletionSource<HttpResponseMessage>>();
                    fixture.Transport.Reply = (request, token) =>
                    {
                        Require(request.Method == HttpMethod.Get, "悬停不能写入服务器");
                        if (request.RequestUri!.AbsolutePath.EndsWith("/Images/Logo", StringComparison.Ordinal))
                            return Task.FromResult(Picture(logoBytes));
                        if (!request.RequestUri!.AbsolutePath.EndsWith("/Images/Thumb", StringComparison.Ordinal))
                            return Task.FromResult(FakeTransport.Standard(request));
                        var response = Pending<HttpResponseMessage>();
                        pending.Enqueue(response);
                        return response.Task.WaitAsync(token);
                    };
                    var item = new EmbyItem
                    {
                        Id = $"hover-{runId}-{width}-{scenario}",
                        Name = scenario == "resume" ? "青之箱：冬季赛场上的约定与新的开始"
                            : scenario == "empty" ? "字段为空的影片" : "尚未播出的虚拟单集",
                        Type = scenario == "empty" ? EmbyItemType.Movie : EmbyItemType.Episode,
                        ImageTags = new() { [EmbyImageStore.Thumb] = "fixture-thumb" }
                    };
                    if (scenario == "resume")
                    {
                        item.SeriesName = item.Name;
                        item.ParentIndexNumber = 2;
                        item.IndexNumber = 5;
                        item.RunTimeTicks = TimeSpan.FromMinutes(24).Ticks;
                        item.CommunityRating = 8.6f;
                        item.Genres = ["Animation", "Comedy", "Romance"];
                        item.Overview = "终于迎来了冬季杯的首场比赛。在队友的鼓励下，带着共同的约定踏上赛场，迎接属于自己的挑战。";
                        item.UserData = new() { PlaybackPositionTicks = TimeSpan.FromMinutes(6).Ticks };
                        item.ParentLogoItemId = "series-logo";
                        item.ParentLogoImageTag = "logo";
                        item.PremiereDate = new DateTimeOffset(2026, 11, 13, 0, 0, 0, TimeSpan.Zero);
                    }
                    if (scenario == "virtual") item.LocationType = "Virtual";
                    var card = new CardItem(fixture.Session.Capture().Bind(item), fixture.Images, 170,
                        upcoming: scenario == "virtual", fetchPoster: _ => Task.FromResult(portrait));
                    poster.Card = card;
                    await card.EnsurePosterAsync();
                    await UntilAsync(() => card.Poster is not null);
                    await LayoutAsync(poster);
                    var caption = Get<Border>(poster, "CaptionSurface");
                    var cardHeight = poster.ActualHeight;
                    Require(caption.Opacity == 1, "复用的卡片没有显示标题");
                    Require(ShowPreview() == card.Title, "正式卡片未打开悬停预览");
                    var popup = Get<Popup>(poster, "_previewHost");
                    var preview = Get<CardPreview>(poster, "_preview");
                    await LayoutAsync(preview);
                    await UntilAsync(() => pending.Count >= 1);
                    var old = pending.ToArray()[0];
                    var scrollWatch = Get<PreviewScrollWatch>(poster, "_previewScrollWatch");
                    var sources = Get<List<FrameworkElement>>(scrollWatch, "_sources");
                    Require(sources.Contains(scroll), "展开后未监听卡片所在滚动视图");
                    popup.IsOpen = false;
                    await UntilAsync(() => !Get<bool>(poster, "_previewOpen")
                        && Get<CancellationTokenSource?>(poster, "_previewArtwork") is null);
                    Require(sources.Count == 0, "关闭后仍保留滚动监听");
                    Require(caption.Opacity == 1, "从弹层外部关闭后原卡标题没有恢复");
                    Require(ShowPreview() == card.Title, "关闭后无法重新打开");
                    Require(sources.Contains(scroll), "重新展开后未恢复滚动监听");
                    await LayoutAsync(preview);
                    await UntilAsync(() => pending.Count >= 2);
                    var image = Get<Image>(preview, "PreviewImage");
                    var media = Get<Border>(preview, "Media");
                    var fallback = image.Source;
                    Require(fallback is not null, "宽图未到时没有海报");
                    var before = new Size(preview.ActualWidth, preview.ActualHeight);
                    var mediaBefore = new Size(media.ActualWidth, media.ActualHeight);
                    Require(Math.Abs(mediaBefore.Height - CardPreviewPlacement.MediaHeight(mediaBefore.Width)) < 1,
                        $"{width}/{scenario} 海报占位阶段已偏离 2:1，实际 {mediaBefore}");
                    old.TrySetResult(Picture(landscape));
                    await Task.Delay(100);
                    Require(ReferenceEquals(image.Source, fallback), "旧请求覆盖重新打开的预览");
                    pending.ToArray()[1].TrySetResult(Picture(landscape));
                    try { await UntilAsync(() => image.Source is not null && !ReferenceEquals(image.Source, fallback)); }
                    catch
                    {
                        readings.Add($"图片到达等待失败：open={popup.IsOpen}/{Get<bool>(poster, "_previewOpen")}, shown={Get<bool>(preview, "_shown")}, running={Get<bool>(preview, "_running")}, pending={Get<BitmapImage?>(preview, "_pendingArtwork") is not null}, fade={Get<Storyboard?>(preview, "_artworkFade") is not null}, panel={Get<Grid>(preview, "Panel").Visibility}, root={preview.XamlRoot is not null}, source={image.Source is not null}");
                        throw;
                    }
                    await LayoutAsync(preview);
                    Require(Math.Abs(preview.ActualHeight - before.Height) < 1
                        && Math.Abs(media.ActualHeight - mediaBefore.Height) < 1, "宽图到达后浮层跳高");
                    RequireCurrentPreview(poster, card, preview, scenario + " 图片到达后");
                    var expectedHeight = CardPreviewPlacement.MediaHeight(media.ActualWidth);
                    Require(Math.Abs(media.ActualHeight - expectedHeight) < 1,
                        $"宽图视口比例变化：{width}/{scenario}，实际 {media.ActualWidth}×{media.ActualHeight}，目标高度 {expectedHeight}");
                    Require(Math.Abs(image.Width - media.ActualWidth) < 1
                        && Math.Abs(image.Height - media.ActualHeight) < 1,
                        $"图片未匹配媒体视口，图={image.Width}×{image.Height}，视口={media.ActualWidth}×{media.ActualHeight}，打开={popup.IsOpen}");
                    var play = Get<Button>(preview, "PlayButton");
                    Require(play.Visibility == card.PlayVisibility, "播放入口未沿用卡片能力");
                    var bounds = Bounds(preview, _root);
                    var artBounds = Bounds(Get<FrameworkElement>(poster, "Art"), _root);
                    var captionBounds = Bounds(caption, _root);
                    var cut = captionBounds.Top < bounds.Bottom && captionBounds.Bottom > bounds.Bottom;
                    var previewTitle = Get<TextBlock>(preview, "TitleText");
                    readings.Add($"{width}/{scenario}: caption={captionBounds} panel={bounds} cut={cut} " +
                        $"captionOpacity={caption.Opacity} title={previewTitle.Text} trimmed={previewTitle.IsTextTrimmed}");
                    // 原版的空资料卡在这里露出半行。先存画面，失败也能和修复后的同态对照。
                    if (scenario != "resume" || cut)
                        await SaveProbeScreenAsync($"hover-preview-{scenario}-{width}-screen.png", PopupContaining(preview));
                    Require(caption.Opacity == 0 && poster.ActualHeight == cardHeight,
                        $"预览重开时原卡标题仍在或货架高度改变：{width}/{scenario}，{captionBounds} / {bounds}");
                    Require(previewTitle.Text == card.Title && previewTitle.ActualHeight > 0
                        && (scenario != "empty" || !previewTitle.IsTextTrimmed), "预览标题缺字或与原卡不符");
                    Require(Math.Abs(bounds.Left + bounds.Width / 2 - artBounds.Left - artBounds.Width / 2) < 1
                        && Math.Abs(bounds.Top + bounds.Height / 2 - artBounds.Top - artBounds.Height / 2) < 1,
                        $"预览没有以封面中心对齐：panel={bounds}; art={artBounds}");
                    Require(!VisualTreeHelper.GetOpenPopupsForXamlRoot(shell.XamlRoot).Any(open => open.Child is ToolTip tip
                        && (tip.Content?.ToString()?.Contains("Alt", StringComparison.OrdinalIgnoreCase) ?? false)), "预览误弹出Alt快捷键提示");
                    Require(bounds.Left >= 10 && bounds.Top >= 10 && bounds.Right <= _root.ActualWidth - 10
                        && bounds.Bottom <= _root.ActualHeight - 10, $"预览越界：{bounds} / {_root.ActualWidth}x{_root.ActualHeight}");
                    foreach (var name in new[] { "TitleText", "MetaText", "GenresText", "OverviewText", "ResumeText" })
                    {
                        var text = Get<TextBlock>(preview, name);
                        if (text.Visibility != Visibility.Visible || text.ActualWidth <= 0) continue;
                        var box = Bounds(text, preview);
                        Require(box.Left >= 0 && box.Right <= preview.ActualWidth + 1
                            && box.Bottom <= preview.ActualHeight + 1, "文本越界：" + name);
                    }
                    if (scenario == "empty")
                        foreach (var name in new[] { "FactsBlock", "OverviewText", "ResumeBlock" })
                            Require(Get<FrameworkElement>(preview, name).Visibility == Visibility.Collapsed, "空字段未收起：" + name);
                    if (scenario == "resume")
                    {
                        await UntilAsync(() => Get<Image>(preview, "LogoImage").Source is not null);
                        Require(Bounds(Get<Image>(preview, "LogoImage"), preview).Bottom
                            <= Bounds(Get<TextBlock>(preview, "TitleText"), preview).Top, "徽标未在片名上方");
                        var ratingBounds = Bounds(Get<TextBlock>(preview, "RatingText"), preview);
                        var dateBounds = Bounds(Get<TextBlock>(preview, "MetaText"), preview);
                        var genresBounds = Bounds(Get<TextBlock>(preview, "GenresText"), preview);
                        Require(Math.Abs(ratingBounds.Top - dateBounds.Top) < 2 && Math.Abs(dateBounds.Top - genresBounds.Top) < 2,
                            "评分日期类型未排在一行");
                        Require(Get<TextBlock>(preview, "PlayText").Text == "继续播放", "续播文案错误");
                        Require(!Get<TextBlock>(preview, "MetaText").Text.Contains(item.SeriesName!, StringComparison.Ordinal), "重复剧名");
                        var progress = Get<ProgressBar>(preview, "ResumeProgress");
                        var peer = new ProgressBarAutomationPeer(progress);
                        Require(peer.GetAutomationId() == "CardPreviewProgress", "进度条无法定位");
                        var value = (IRangeValueProvider)peer.GetPattern(PatternInterface.RangeValue);
                        Require(value.Minimum == 0 && value.Maximum == 100 && Math.Abs(value.Value - 25) < 0.1, "进度条UIA读数错误");
                        var buttonPeer = new ButtonAutomationPeer(play);
                        Require(buttonPeer.GetAutomationId() == "CardPreviewPlay" && buttonPeer.GetName() == card.PlayActionTip,
                            "播放UIA名称或定位错误");
                        Require(play.ActualHeight >= 40, "播放按钮命中区域不足");
                        if (width == 1280)
                        {
                            foreach (var theme in UiThemes.All)
                            {
                                ThemeHost.Apply(theme);
                                await LayoutAsync(preview);
                                RequireCurrentPreview(poster, card, preview, theme.Id + " 截图前");
                                await SaveProbeScreenAsync($"hover-preview-{theme.Id}-screen.png", PopupContaining(preview));
                                RequireCurrentPreview(poster, card, preview, theme.Id + " 截图后");
                                CheckPicture(preview, popup, width, theme.Id);
                            }
                            ThemeHost.Apply(originalTheme);
                            HomeMotion.ApplyPreference(true);
                            if (HomeMotion.AnimationsEnabled)
                            {
                                await HoverArtworkFadeAsync(preview, readings);
                                // 只驱动预告宿主的淡入，验证开关收尾；不连接媒体或调用播放器。
                                Call(preview, "RevealTrailer");
                                var trailer = Get<FrameworkElement>(preview, "TrailerHost");
                                var fade = Get<Storyboard>(preview, "_trailerFade");
                                fade.Pause();
                                fade.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(80));
                                await UntilAsync(() => trailer.Opacity is > 0 and < 1);
                                HomeMotion.ApplyPreference(false);
                                Require(Get<Storyboard?>(preview, "_trailerFade") is null && trailer.Opacity == 1
                                    && trailer.Visibility == Visibility.Visible, "关动画后预告层仍半透明");
                                preview.StopTrailer();
                                HomeMotion.ApplyPreference(true);
                                var completed = 0;
                                preview.PlayEnter();
                                preview.PlayExit(() => completed++);
                                preview.PlayEnter();
                                await Task.Delay(300);
                                Require(completed == 0 && Get<Grid>(preview, "Panel").Visibility == Visibility.Visible, "反转执行旧关闭回调");
                                preview.PlayExit(() => completed++);
                                HomeMotion.ApplyPreference(false);
                                Require(completed == 1 && Get<Grid>(preview, "Panel").Visibility == Visibility.Collapsed, "关动画未立即落定");
                                await HoverMorphFramesAsync(preview, readings);
                                await HoverReducedFramesAsync(preview, readings);
                            }
                            else readings.Add("系统动画关闭，未覆盖有帧反转");
                            HomeMotion.ApplyPreference(originalMotion, originalGpu);
                            preview.PlayEnter();
                            await UntilAsync(() => !Get<bool>(preview, "_running"));
                            // 底边案例让整张原卡仍在视口内，避免焦点自动滚动按产品规则关闭预览。
                            foreach (var top in new[] { 0d, 550d })
                            {
                                Call(poster, "ClosePreview", true);
                                poster.Margin = new Thickness(0, top, 0, 0);
                                await LayoutAsync(poster);
                                Require(ShowPreview() == card.Title, "边界样本无法打开预览");
                                await LayoutAsync(preview);
                                RequireCurrentPreview(poster, card, preview, $"边界取样 {top}");
                                var edge = Bounds(preview, _root);
                                Require(top == 0 ? Math.Abs(edge.Top - 12) < 1 : Math.Abs(edge.Bottom - _root.ActualHeight + 12) < 1,
                                    $"顶底边界未正确夹取：{top}/{edge}");
                            }
                            Call(poster, "ClosePreview", true);
                            poster.Margin = new Thickness(0, 260, 0, 0);
                            await LayoutAsync(poster);
                            ShowPreview();
                            await LayoutAsync(preview);
                        }
                        await SaveProbeScreenAsync($"hover-preview-resume-{width}-screen.png", PopupContaining(preview));
                        CheckPicture(preview, popup, width, scenario);
                        var expected = actions + 1;
                        ((IInvokeProvider)buttonPeer.GetPattern(PatternInterface.Invoke)).Invoke();
                        await UntilAsync(() => actions == expected && !popup.IsOpen);
                        Require(ShowPreview() == card.Title, "播放后无法重开预览验证详情");
                        await LayoutAsync(preview);
                        var details = Get<Button>(preview, "DetailsButton");
                        var opened = fixture.Actions.Opened;
                        ((IInvokeProvider)new ButtonAutomationPeer(details).GetPattern(PatternInterface.Invoke)).Invoke();
                        await UntilAsync(() => fixture.Actions.Opened == opened + 1 && !popup.IsOpen);
                        Require(actions == expected, "打开详情错误触发了播放");
                    }
                    else CheckPicture(preview, popup, width, scenario);
                    if (scenario == "empty" && cut)
                    {
                        Call(poster, "ClosePreview", false);
                        Require(ShowPreview() == card.Title, "退场中断后空资料卡未重开");
                        await UntilAsync(() => !Get<bool>(preview, "_running"));
                        Require(popup.IsOpen && caption.Opacity == 0 && previewTitle.Text == card.Title,
                            "上次退场恢复了重开后的半截片名");
                    }
                    readings.Add($"{width}/{scenario}: panel={before}; media={mediaBefore}; Closed后重开通过");
                    Call(poster, "ClosePreview", true);
                    await UntilAsync(() => Get<CancellationTokenSource?>(poster, "_previewArtwork") is null);
                    Require(caption.Opacity == 1, "面板收起后原卡标题仍隐藏");
                    card.AbandonPoster();
                }
            }
            await CheckAlbumAsync();
            // 沿用最后一组已稳定的窄窗，独立订阅卡不受影视货架的滚动影响。
            scroll.Visibility = Visibility.Collapsed;
            await CheckSubscriptionAsync();
            TraceLibraryForeground("hover-subscription-complete");
            Require(actions == 3 && fixture.Actions.Opened == 3 && fixture.Actions.Plays == 0, "匿名动作次数错误或进入播放服务");
        }
        finally
        {
            TraceLibraryForeground("hover-top-before-restore");
            _window.TopMost = originalTopMost;
            TraceLibraryForeground("hover-top-restored");
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "hover-preview.txt"), readings);
            Call(poster, "ClosePreview", true);
            poster.Card?.AbandonPoster();
            shellRoot.Children.Remove(scroll);
            RemoveProbeShell(shell);
            TraceLibraryForeground("hover-shell-removed");
            ThemeHost.Apply(originalTheme);
            HomeMotion.ApplyPreference(originalMotion, originalGpu);
            ResizeInspect(1420, 980);
            TraceLibraryForeground("hover-size-restored");
        }

        async Task CheckAlbumAsync()
        {
            var square = await FixtureImageAsync(400, 400);
            var album = new EmbyItem { Id = "album-" + runId, Name = "匿名专辑", Type = EmbyItemType.MusicAlbum };
            var card = new CardItem(fixture.Session.Capture().Bind(album), fixture.Images, 170,
                fetchPoster: _ => Task.FromResult(square));
            var preview = Get<CardPreview>(poster, "_preview");
            try
            {
                HomeMotion.ApplyPreference(false);
                poster.PosterHeight = 170;
                poster.Card = card;
                await card.EnsurePosterAsync();
                await LayoutAsync(poster);
                Require(ShowPreview() == card.Title && ReferenceEquals(preview, Get<CardPreview>(poster, "_preview")),
                    "窄窗影视预览未能复用于专辑");
                await LayoutAsync(preview);
                var media = Get<Border>(preview, "Media");
                var image = Get<Image>(preview, "PreviewImage");
                Require(image.Source is BitmapSource { PixelWidth: > 0 } bitmap && bitmap.PixelWidth == bitmap.PixelHeight
                    && media.ActualWidth > 0 && Math.Abs(media.ActualHeight - media.ActualWidth) < 1
                    && Math.Abs(image.ActualHeight - media.ActualWidth) < 1 && !Get<bool>(preview, "_running"),
                    "关闭动画后专辑仍用旧影视框或图片被裁切");
                await SaveProbeScreenAsync("hover-preview-album-disabled-screen.png", PopupContaining(preview));
                CheckPicture(preview, Get<Popup>(poster, "_previewHost"), 360, "album");
                Call(poster, "ClosePreview", true);
                Require(image.Source is null && image.Stretch == Stretch.UniformToFill && Get<Border>(poster, "CaptionSurface").Opacity == 1,
                    "复用专辑退出后残留旧裁剪或原片名未恢复");

                HomeMotion.ApplyPreference(true);
                var popup = Get<Popup>(poster, "_previewHost");
                Require(ShowPreview() == card.Title, "专辑未能再次打开");
                await UntilAsync(() => image.Source is not null && !Get<bool>(preview, "_running"));
                Call(poster, "ClosePreview", false);
                Require(!preview.IsHitTestVisible && (!HomeMotion.AnimationsEnabled || popup.IsOpen), "专辑退场首帧未停止命中或提前消失");
                Get<CoverHoverSession>(poster, "_hover").OnSurfaceScrolled();
                Require(!popup.IsOpen && image.Source is null && !Get<bool>(preview, "_running"), "滚动未同步回收正在收起的专辑预览");
                Require(ShowPreview() == card.Title, "滚动中断后无法重开专辑");
                await UntilAsync(() => !Get<bool>(preview, "_running"));
                Require(popup.IsOpen && image.Source is not null && ReferenceEquals(Get<CardItem?>(preview, "_card"), card),
                    "旧退场回调清空了重开后的专辑");
                readings.Add($"专辑预览滚动中断后同帧清图，重开保持当前封面，动画={HomeMotion.AnimationsEnabled}");
            }
            finally
            {
                Call(poster, "ClosePreview", true);
                card.AbandonPoster();
                HomeMotion.ApplyPreference(originalMotion, originalGpu);
            }
        }

        async Task CheckSubscriptionAsync()
        {
            var card = new MoviePilotSubscriptionCard(new MoviePilotSubscription
            {
                Id = 7,
                Media = new MoviePilotMedia { Title = "冬日赛场", Type = "电视剧", Season = 2 },
                Data = System.Text.Json.JsonSerializer.SerializeToElement(new { total_episode = 12, lack_episode = 5 })
            });
            var subscription = new MoviePilotSubscriptionPoster { Card = card, Width = 170, Height = 255, IsHitTestVisible = false };
            var backdrop = await PosterLoader.DecodeAsync(landscape, 400) ?? throw new InvalidOperationException("未能解码匿名订阅背景图");
            var requests = 0;
            var posters = 0;
            subscription.PosterRequested += (_, _) => posters++;
            var clicks = new List<string>();
            subscription.PreviewRequested += (_, _) => requests++;
            subscription.DetailsRequested += (_, _) => Record("DetailsButton");
            subscription.EditRequested += (_, _) => Record("EditSubscriptionButton");
            shellRoot.Children.Add(subscription);
            try
            {
                await LayoutAsync(subscription);
                foreach (var name in new[] { "DetailsButton", "EditSubscriptionButton" })
                {
                    Call(subscription, "OpenPreview");
                    var popup = Get<Popup>(subscription, "_previewHost");
                    var preview = Get<CardPreview>(subscription, "_preview");
                    Require(popup.IsOpen && popup.IsLightDismissEnabled && preview.IsHitTestVisible,
                        "订阅预览未打开或按钮不可交互");
                    preview.IsHitTestVisible = false;
                    await LayoutAsync(preview);
                    Require(requests == 1 && Get<Button>(preview, "PlayButton").Visibility == Visibility.Collapsed
                        && Get<FrameworkElement>(preview, "EditSubscriptionSlot").Visibility == Visibility.Visible
                        && Get<TextBlock>(preview, "SubscriptionProgressText").Text == "7 / 12 集", "订阅预览的按钮、进度或背景图请求错误");
                    card.Backdrop ??= backdrop;
                    var picture = Get<Image>(preview, "PreviewImage");
                    await UntilAsync(() => !popup.IsOpen || ReferenceEquals(picture.Source, backdrop));
                    Require(popup.IsOpen && ReferenceEquals(picture.Source, backdrop), $"{name} 操作前弹窗已关闭或背景图未显示");
                    if (clicks.Count == 0)
                    {
                        await SaveProbeScreenAsync("hover-preview-subscription-screen.png", popup);
                        CheckPicture(preview, popup, 360, "subscription");
                    }
                    Require(popup.IsOpen, $"{name} 点击前订阅预览已关闭");
                    InvokeSubscriptionButton(Get<Button>(preview, name));
                    await UntilAsync(() => !popup.IsOpen && clicks.LastOrDefault() == name);
                }
                Require(clicks.Count == 2, "订阅预览重复触发操作");
                Call(subscription, "OpenPreview");
                var host = Get<Popup>(subscription, "_previewHost");
                var panel = Get<CardPreview>(subscription, "_preview");
                await UntilAsync(() => host.IsOpen && !Get<bool>(panel, "_running"));
                Call(subscription, "ClosePreview", false);
                subscription.Card = null;
                Require(!host.IsOpen && Get<Image>(panel, "PreviewImage").Source is null,
                    "订阅换卡后旧弹层或图片残留");
                subscription.Card = card;
                Require(posters == 2, $"订阅清空后重绑同一张卡片未恢复海报请求，次数={posters}");
                shellRoot.Children.Remove(subscription);
                await UntilAsync(() => !subscription.IsLoaded);
                readings.Add($"订阅离树时 live={Get<bool>(subscription, "_live")} connected={PreviewScrollWatch.IsConnected(subscription)} posters={posters}");
                subscription.Card = null;
                subscription.Card = card;
                Require(posters == 2 && Get<MoviePilotSubscriptionCard?>(subscription, "_observedCard") is null
                    && !Get<CoverHoverSession>(subscription, "_hover").IsAttached,
                    $"订阅离树后仍监听卡片或悬停，图片请求次数={posters}");
                card.Update(card.Subscription);
                Require(posters == 2, "离树后订阅资料更新又请求了图片");
                shellRoot.Children.Add(subscription);
                await UntilAsync(() => subscription.IsLoaded && posters >= 3);
                await LayoutAsync(subscription);
                Require(posters == 3 && ReferenceEquals(Get<MoviePilotSubscriptionCard?>(subscription, "_observedCard"), card)
                    && Get<CoverHoverSession>(subscription, "_hover").IsAttached,
                    "订阅重挂未恢复一次图片请求和悬停");
                card.Update(card.Subscription);
                Require(posters == 4, "订阅重挂后资料更新未恰好请求一次图片");
                shellRoot.Children.Remove(subscription);
                await UntilAsync(() => !subscription.IsLoaded);
                card.Update(card.Subscription);
                Require(posters == 4 && Get<MoviePilotSubscriptionCard?>(subscription, "_observedCard") is null,
                    "无换卡的离树过渡仍收到了资料更新");
                readings.Add("订阅退场清图，重绑、离树重绑和更新、重挂、重挂后更新和再离树更新的图片请求依次为 2、2、3、4、4");
                readings.Add("订阅预览：背景请求一次，详情和编辑各一次，均先关闭再通知");
            }
            finally
            {
                Call(subscription, "ClosePreview", true);
                if (shellRoot.Children.Contains(subscription)) shellRoot.Children.Remove(subscription);
                card.Release();
            }

            void Record(string name) => clicks.Add(Get<Popup>(subscription, "_previewHost").IsOpen ? "仍打开" : name);
        }

        string? ShowPreview()
        {
            var title = poster.ShowPreviewForShot();
            // 该用例只验显式状态与UIA动作，真实鼠标不能在截图期间触发离开计时。
            Get<CardPreview>(poster, "_preview").IsHitTestVisible = false;
            return title;
        }
        void CheckPicture(CardPreview preview, Popup popup, int width, string scenario)
        {
            Require(popup.IsOpen && ReferenceEquals(popup.Child, preview), "取样时预览已关闭或被替换");
            var image = Get<Image>(preview, "PreviewImage");
            var cover = Get<Border>(preview, "TransitionCover");
            // 独立弹层内的变换可能只返回局部坐标，按弹层在客户区内的实际偏移取样。
            var localBounds = Bounds(cover, preview);
            var pictureBounds = new Rect(popup.HorizontalOffset + localBounds.Left,
                popup.VerticalOffset + localBounds.Top, localBounds.Width, localBounds.Height);
            var imageVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(image);
            var surfaceVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(cover);
            readings.Add($"{width}/{scenario}: image={image.Source is not null}, size={image.ActualWidth}x{image.ActualHeight}, visible={image.Visibility}/{cover.Visibility}, opacity={image.Opacity}/{imageVisual.Opacity}, surface={pictureBounds}, visual={surfaceVisual.Scale}/{surfaceVisual.Offset}");
            // 卡面两侧保留窗口底色。核对岛尺寸和可见性，按图片区域取色，不套用全幅视频铺边规则。
            RequireIslandMatchesClient();
            var pixels = CompositionPlaybackProbe.CaptureMotionFrame(_window!.Handle, 0, null).Pixels;
            var scale = _root.XamlRoot.RasterizationScale;
            var x = (int)((pictureBounds.Left + pictureBounds.Width / 2) * scale);
            var y = (int)((pictureBounds.Top + pictureBounds.Height / 4) * scale);
            var pixel = (y * pixels.Width + x) * 4;
            Require(pixels.Stable && x >= 0 && x < pixels.Width && y >= 0 && y < pixels.Height
                && pixel >= 0 && pixel + 3 < pixels.Bytes.Length, "图片屏幕取样越界");
            readings.Add($"{width}/{scenario}: picture-screen-bgra={string.Join(',', pixels.Bytes[pixel..(pixel + 4)])}; at={x},{y}");
            Require(pixels.Bytes[pixel] > 55 || pixels.Bytes[pixel + 1] > 55 || pixels.Bytes[pixel + 2] > 55,
                "图片Source已赋值但实际屏幕仍是深色空图");
        }
    }

    private async Task HoverMorphFramesAsync(CardPreview preview, List<string> readings)
    {
        var state = Get<CompositionPropertySet>(preview, "_state");
        HomeMotion.ApplyPreference(true);
        state.StopAnimation("Progress");
        state.InsertScalar("Progress", 0);
        var title = Get<TextBlock>(preview, "TitleText");
        var titleWidth = title.ActualWidth;
        var frames = 0;
        var samples = new List<float>();
        void Frame(object? sender, object args)
        {
            var controller = state.TryGetAnimationController("Progress");
            frames++;
            samples.Add(controller?.Progress ?? -1);
            Require(Get<Grid>(preview, "Panel").Opacity == 1 && Get<Grid>(preview, "ContentRoot").Opacity == 1,
                "撑开动画不能淡入淡出");
            Require(Math.Abs(title.ActualWidth - titleWidth) < 1, "撑开时文字被重排");
        }
        CompositionTarget.Rendering += Frame;
        try { preview.PlayEnter(); await Task.Delay(350); }
        finally { CompositionTarget.Rendering -= Frame; }
        readings.Add($"撑开动画：frames={frames}，controller={string.Join(',', samples)}，整卡不透明且标题宽度不变");
        Require(frames >= 2, "没有收到撑开期间的呈现事件");
        // 冻结同一张竖图，量实际投影后的比例，外框变宽时图片本身不能跟着被拉扁。
        var image = Get<Image>(preview, "PreviewImage");
        var picture = image.Source as BitmapSource ?? throw new InvalidOperationException("缺少形变图片");
        var cover = Get<Border>(preview, "TransitionCover");
        foreach (var (progress, label) in new[] { (0f, "start"), (1f, "end"), (0.5f, "midpoint") })
        {
            state.InsertScalar("Progress", progress);
            await SaveProbeScreenAsync($"hover-preview-morph-{label}-screen.png", PopupContaining(preview));
            var viewport = Bounds(cover, preview);
            var photo = Bounds(image, preview);
            var ratio = (double)picture.PixelWidth / picture.PixelHeight;
            Require(photo.Width + 1 >= viewport.Width && photo.Height + 1 >= viewport.Height
                && Math.Abs(photo.Width - ratio * photo.Height) < 1.5
                && Math.Abs(photo.Left + photo.Width / 2 - viewport.Left - viewport.Width / 2) < 1.5
                && Math.Abs(photo.Top + photo.Height / 2 - viewport.Top - viewport.Height / 2) < 1.5,
                $"{label} 海报变形、偏心或露底，原比例 {ratio}，画面 {photo}，视口 {viewport}");
            Require(Math.Abs(title.ActualWidth - titleWidth) < 1 && Get<Grid>(preview, "ContentRoot").Opacity == 1,
                $"{label} 标题改变尺寸或透明度");
            readings.Add($"{label}: 图={photo}，视口={viewport}，标题宽={title.ActualWidth}");
        }
        var surface = Get<Border>(preview, "Surface");
        var corners = surface.CornerRadius;
        var clip = Get<RectangleClip>(preview, "_clip");
        Require(clip.TopLeftRadius == new System.Numerics.Vector2((float)corners.TopLeft)
            && clip.TopRightRadius == new System.Numerics.Vector2((float)corners.TopRight)
            && clip.BottomRightRadius == new System.Numerics.Vector2((float)corners.BottomRight)
            && clip.BottomLeftRadius == new System.Numerics.Vector2((float)corners.BottomLeft),
            "预览动画的裁剪与实际卡面圆角不一致");
        var middle = surface.TransformToVisual(preview).TransformBounds(new Rect(0, 0, surface.ActualWidth, surface.ActualHeight));
        Require(middle.Width > 170 && middle.Width < preview.ActualWidth - 1,
            $"半程边框没有实际撑开：{middle.Width:0.0}/{preview.ActualWidth:0.0}");
        Require(Get<Grid>(preview, "Panel").Opacity == 1, "半程卡片不应半透明");
        readings.Add($"冻结半程真实边框={middle}，最终={preview.ActualWidth:0.0}×{preview.ActualHeight:0.0}");
        state.InsertScalar("Progress", 1);
    }

    // 真实弹层上定点读取故事板。冻结采样仅验画面和折返起点，另跑自然结束，不用冻结时长估算帧率。
    private async Task HoverReducedFramesAsync(CardPreview preview, List<string> readings)
    {
        var gpu = HomeMotion.GpuPreferenceEnabled;
        var panel = Get<Grid>(preview, "Panel");
        var surface = Get<Border>(preview, "Surface");
        var main = Get<Image>(preview, "PreviewImage");
        var incoming = Get<Image>(preview, "TransitionImage");
        var closed = 0;
        preview.PlayExit(() => closed++);
        HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, gpu);
        Require(closed == 1 && panel.Visibility == Visibility.Collapsed && !Get<bool>(preview, "_running"),
            "完整档收起时换精简未立即交接");
        // 刚启动的收回弹簧在同一拍里被停掉并写回 Progress；先让这一拍提交，再测精简重开，
        // 避免合成器把停止瞬间冻结的旧进度盖回精简档写入的展开端。
        await LayoutAsync(preview);
        preview.PlayEnter();
        var enter = Get<Storyboard>(preview, "_panelFade");
        Require(Get<ViewDebounce?>(preview, "_completion") is null && Track(enter).From == 0 && Track(enter).To == 1,
            "精简档未从透明开始，或保留了完整档定时器");
        enter.Pause();
        enter.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(40));
        await LayoutAsync(preview);
        var opacity = panel.Opacity;
        var middle = Bounds(surface, preview);
        Require(opacity is > 0 and < 1 && Math.Abs(middle.Width - preview.ActualWidth) < 1
            && Math.Abs(middle.Height - preview.ActualHeight) < 1, $"精简档不应撑开边框，opacity={opacity}，bounds={middle}");
        await SaveProbeScreenAsync("hover-preview-reduced-enter-screen.png", PopupContaining(preview));
        preview.PlayExit(() => closed++);
        var exit = Get<Storyboard>(preview, "_panelFade");
        Require(Track(exit).From == opacity && Track(exit).To == 0, "精简收起未延续当前透明度");
        exit.Pause();
        exit.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(25));
        await LayoutAsync(preview);
        var reverse = panel.Opacity;
        Require(reverse > 0 && reverse < opacity, "精简反向后没有继续淡出");
        await SaveProbeScreenAsync("hover-preview-reduced-exit-screen.png", PopupContaining(preview));
        preview.PlayEnter();
        var reopen = Get<Storyboard>(preview, "_panelFade");
        Require(Track(reopen).From == reverse && Track(reopen).To == 1, "精简重开未从退场中帧接续");
        HomeMotion.ApplyPreference(UiAnimationLevel.Full, gpu);
        Require(panel.Visibility == Visibility.Visible && panel.Opacity == 1 && Get<Storyboard?>(preview, "_panelFade") is null,
            "重开时换完整未落定");
        await SaveProbeScreenAsync("hover-preview-reopened-screen.png", PopupContaining(preview));
        Require(closed == 1 && !Get<bool>(preview, "_running"), "上次关闭回调覆盖了新面板");

        var first = (await PosterLoader.DecodeAsync(await LibraryCoverFixtureAsync(1), 400))!;
        var latest = (await PosterLoader.DecodeAsync(await LibraryCoverFixtureAsync(2), 400))!;
        HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, gpu);
        preview.SetArtwork(first);
        var fade = Get<Storyboard>(preview, "_artworkFade");
        fade.Pause();
        fade.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(50));
        await LayoutAsync(preview);
        Require(Track(fade).From == 0 && Math.Abs(incoming.Opacity - 0.5) < 0.05 && panel.Opacity == 1
            && ReferenceEquals(incoming.Source, first), "精简图片交接时长、透明度或当前图错误");
        await SaveProbeScreenAsync("hover-preview-reduced-image-screen.png", PopupContaining(preview));
        preview.SetArtwork(latest);
        HomeMotion.ApplyPreference(UiAnimationLevel.Full, gpu);
        Require(ReferenceEquals(main.Source, latest) && incoming.Source is null && Get<Storyboard?>(preview, "_artworkFade") is null,
            "换档未采用最新图或仍覆盖着上一张图");
        HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, gpu);
        preview.PlayExit(() => closed++);
        await UntilAsync(() => closed == 2 && panel.Visibility == Visibility.Collapsed);
        preview.PlayEnter();
        await UntilAsync(() => !Get<bool>(preview, "_running"));
        Require(closed == 2 && panel.Opacity == 1 && ReferenceEquals(main.Source, latest), "精简自然收起、重开后留下旧时钟或旧图");
        await SaveProbeScreenAsync("hover-preview-reduced-settled-screen.png", PopupContaining(preview));
        readings.Add($"精简开合与图片轨各 100ms，面板={middle}，40ms 透明度={opacity}，反向 25ms={reverse}，关闭回调={closed}");
        HomeMotion.ApplyPreference(UiAnimationLevel.Full, gpu);

        static DoubleAnimation Track(Storyboard board)
        {
            var track = (DoubleAnimation)board.Children.Single();
            Require(track.Duration.TimeSpan == TimeSpan.FromMilliseconds(100), "精简轨道不止 100ms 或缺少预期时长");
            return track;
        }
    }

    private async Task HoverArtworkFadeAsync(CardPreview preview, List<string> readings)
    {
        var first = (await PosterLoader.DecodeAsync(await LibraryCoverFixtureAsync(1), 400))!;
        var second = (await PosterLoader.DecodeAsync(await LibraryCoverFixtureAsync(2), 400))!;
        var third = (await PosterLoader.DecodeAsync(await LibraryCoverFixtureAsync(3), 400))!;
        var image = Get<Image>(preview, "PreviewImage");
        var incoming = Get<Image>(preview, "TransitionImage");
        var cover = Get<Border>(preview, "TransitionCover");
        HomeMotion.ApplyPreference(false);
        preview.PlayEnter();
        await UntilAsync(() => !Get<bool>(preview, "_running"));
        preview.SetArtwork(first);
        Require(ReferenceEquals(image.Source, first), "关闭动画时未准备第一张图片");
        HomeMotion.ApplyPreference(true);
        preview.SetArtwork(second);
        var fade = Get<Storyboard?>(preview, "_artworkFade");
        Require(fade is not null, $"图片淡化未启动：shown={Get<bool>(preview, "_shown")}, running={Get<bool>(preview, "_running")}, enabled={HomeMotion.AnimationsEnabled}, source={image.Source is not null}, pending={Get<BitmapImage?>(preview, "_pendingArtwork") is not null}");
        if (fade is null) return;
        fade.Pause();
        fade.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(100));
        await LayoutAsync(preview);
        Require(ReferenceEquals(image.Source, first) && ReferenceEquals(incoming.Source, second)
            && Math.Abs(incoming.Opacity - 0.5) < 0.05 && image.Opacity == 1, "图片半程没有交叉混合或旧图提前消失");
        Require(Get<Grid>(preview, "Panel").Opacity == 1 && Get<Grid>(preview, "ContentRoot").Opacity == 1,
            "图片切换连带淡化了整卡和文字");
        var middleOpacity = incoming.Opacity;
        var popup = PopupContaining(preview).Single(p => ReferenceEquals(p.Child, preview));
        var middle = await PixelAsync(cover);
        await SaveProbeScreenAsync("hover-preview-image-midpoint-screen.png", PopupContaining(preview));
        fade.SeekAlignedToLastTick(TimeSpan.Zero);
        var start = await PixelAsync(cover);
        fade.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(199));
        var end = await PixelAsync(cover);
        Require(Enumerable.Range(0, 3).Any(channel => Math.Abs(start[channel] - end[channel]) > 30), "图片夹具没有足够色差");
        Require(Enumerable.Range(0, 3).All(channel => Math.Abs(middle[channel] - (start[channel] + end[channel]) / 2d) < 8)
            && middle[3] == 255, "半程像素没有混合两图或露出了背景");
        readings.Add($"图片交叉淡化冻结半程：opacity={middleOpacity:0.000}; start={string.Join(',', start)}; middle={string.Join(',', middle)}; end={string.Join(',', end)}");
        preview.SetArtwork(third);
        Require(ReferenceEquals(Get<BitmapImage>(preview, "_pendingArtwork"), third), "淡化期间未保留最新图片");
        fade.Resume();
        await UntilAsync(() => ReferenceEquals(image.Source, third) && Get<Storyboard?>(preview, "_artworkFade") is null);
        preview.SetArtwork(third);
        preview.SetArtwork(null);
        Require(Get<Storyboard?>(preview, "_artworkFade") is null && incoming.Source is null && incoming.Opacity == 0,
            "同图或空图重启动画，或完成后残留旧图");
        preview.SetArtwork(first);
        preview.SetArtwork(second);
        HomeMotion.ApplyPreference(false);
        Require(ReferenceEquals(image.Source, second) && Get<Storyboard?>(preview, "_artworkFade") is null,
            "关闭动画未立即显示最新图片");
        HomeMotion.ApplyPreference(true);
        preview.SetArtwork(first);
        var beforeExit = incoming.Source;
        preview.PlayExit(() => { });
        Require(ReferenceEquals(incoming.Source, beforeExit) && ReferenceEquals(image.Source, second), "收回第一帧突然换图");
        preview.PlayEnter();
        await UntilAsync(() => !Get<bool>(preview, "_running") && Get<Storyboard?>(preview, "_artworkFade") is null);
        preview.SetArtwork(third);
        var card = Get<CardItem>(preview, "_card");
        preview.Reset();
        await Task.Delay(250);
        Require(image.Source is null && incoming.Source is null && Get<Storyboard?>(preview, "_artworkFade") is null,
            "Reset后旧淡化回调恢复了图片");
        preview.Show(card);
        preview.PlayEnter();
        await UntilAsync(() => !Get<bool>(preview, "_running"));
        Call(preview, "OnUnloaded", preview, new RoutedEventArgs());
        Require(Get<bool>(preview, "_shown") && image.Source is not null,
            "仍在活动树的迟到Unloaded清空了重开预览");
        readings.Add("图片同源/空图、连续到达、关闭动画、收回反转、Reset迟到完成检查通过");

        async Task<byte[]> PixelAsync(FrameworkElement target)
        {
            Require(popup.IsOpen && ReferenceEquals(popup.Child, preview) && target.IsLoaded
                && target.ActualWidth > 0 && target.ActualHeight > 0, "预览已关闭或媒体表面离树，停止取样");
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(target);
            var bytes = (await bitmap.GetPixelsAsync()).ToArray();
            var offset = ((bitmap.PixelHeight / 2) * bitmap.PixelWidth + bitmap.PixelWidth / 2) * 4;
            return bytes[offset..(offset + 4)];
        }
    }
}
