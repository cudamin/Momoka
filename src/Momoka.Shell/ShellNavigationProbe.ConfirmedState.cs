using System.Net;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Emby;
using Momoka.Shell.Localization;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;
using Windows.Graphics.Imaging;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 在 HTTP 边界扣住回执。UIA 调用真实卡片和详情按钮，等待期间也要检查图标和动画。
    private async Task ProbeUserStateMotionAsync()
    {
        var evidence = new List<object>();
        var checkNative = HomeMotion.SystemAnimationsEnabled;
        var missingProgress = new List<string>();
        using var preference = new ProbeMotionScope();
        try
        {
            HomeMotion.ApplyPreference(true);
            foreach (var surface in new[] { "Poster", "Column", "NarrowMovie", "NarrowEpisode" })
            {
                // 对照另建页面和匿名请求。同帧回归仍在全新的进度条上进行，关开之间绝不插入等待。
                if (surface == "NarrowEpisode" && checkNative) await CheckAsync(surface, progressControl: true);
                await CheckAsync(surface);
            }
            await CheckEpisodeHandoffAsync(evidence);
            Require(missingProgress.Count == 0, "未拍到单集刷新进度指示：" + string.Join("、", missingProgress));
        }
        finally
        {
            preference.Restore();
            await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "confirmed-state.json"),
                JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
        }

        async Task CheckAsync(string surface, bool progressControl = false)
        {
            using var fixture = CreateFixture();
            await fixture.SelectAsync("confirmed-state.invalid");
            var scope = fixture.Session.Capture();
            var state = new EmbyUserData();
            var episode = surface == "NarrowEpisode";
            var subject = new EmbyItem { Id = "confirmed", Name = "匿名影片", Type = episode ? EmbyItemType.Episode : EmbyItemType.Movie, UserData = state };
            if (episode)
            {
                // 单集简介只占两行。给真实的集列表、文件选项和演职人员填数据，才能滚过播放入口。
                subject.SeriesId = "show";
                subject.SeasonId = "a";
                subject.IndexNumber = 1;
                subject.ParentIndexNumber = 1;
                subject.Overview = "单集滚动验证，悬浮按钮应接替可见播放入口。";
                subject.MediaSources = [ResponsiveSource()];
                subject.People = Enumerable.Range(1, 10).Select(i => new EmbyPerson
                {
                    Id = $"actor-{i}",
                    Name = $"演员 {i}",
                    Role = $"角色 {i}",
                    Type = "Actor"
                }).ToList();
            }
            var other = new EmbyItem { Id = "other", Name = "另一部影片", Type = EmbyItemType.Movie, UserData = new() };
            var writes = new List<string>();
            var notices = new List<string>();
            var gate = Pending<HttpResponseMessage>();
            fixture.Actions.CaptureNotify = (message, _) => notices.Add(message);
            fixture.Transport.Reply = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (request.Method != HttpMethod.Get)
                {
                    writes.Add(request.Method.Method + " " + path);
                    return gate.Task;
                }
                if (path.EndsWith("/Items/confirmed", StringComparison.Ordinal)) return Task.FromResult(Json(subject));
                if (episode && path.EndsWith("/Episodes", StringComparison.Ordinal))
                    return Task.FromResult(Json(new { Items = new[] { subject }, TotalRecordCount = 1 }));
                if (path.EndsWith("/Items", StringComparison.Ordinal))
                    return Task.FromResult(Json(new { Items = new[] { subject, other }, TotalRecordCount = 2 }));
                return Task.FromResult(FakeTransport.Standard(request));
            };

            var frame = new Frame();
            _root.Children.Add(frame);
            var width = surface is "NarrowMovie" or "NarrowEpisode" ? 760 : 1320;
            ResizeProbeClient(width, episode ? 600 : 900);
            PosterCard? poster = null;
            DetailPage? detail = null;
            try
            {
                if (surface == "Poster")
                {
                    Require(frame.Navigate(typeof(LibraryPage), new LibraryRequest
                    {
                        Services = fixture.Services,
                        Source = scope,
                        Title = "电影",
                        ParentId = "1",
                        CollectionType = "movies"
                    }), "状态回执探针无法打开媒体库");
                    var library = (LibraryPage)frame.Content;
                    await UntilAsync(() => library.IsReady && !library.ViewModel.Busy
                        && (poster = Descendants(library).OfType<PosterCard>().FirstOrDefault(p => p.IsLoaded
                            && p.Card?.Item.Id == subject.Id && p.ActualWidth > 0)) is not null);
                    await FocusPosterActionsAsync(poster!);
                }
                else
                {
                    Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, scope.Bind(subject))),
                        "状态回执探针无法打开详情页");
                    detail = (DetailPage)frame.Content;
                    detail.AttachWindow(_window!);
                    // 匿名详情可在 Navigate 返回前就读完。等模板挂树并量到当前宽度后才能从可视树定位按钮。
                    await LayoutAsync(detail);
                    await UntilAsync(() => detail.IsLoaded && detail.IsReady && !detail.ViewModel.Busy
                        && detail.CurrentItem?.Id == subject.Id && detail.ViewModel.PageWidth > 0
                        && detail.ViewModel.IsCompact == episode);
                    Require(Get<FrameworkElement>(detail, "ColumnActions").Visibility == Visibility.Visible
                        && detail.FindName("CompactBlock") is null && PanelVisible(Get<Grid>(detail, "StoreCoverActions")),
                        surface + " 状态按钮未随现行详情布局显示");
                    if (episode)
                    {
                        var scroll = Get<ScrollView>(detail, "Body");
                        var anchor = Get<Button>(detail, "ColumnPlayButton");
                        var header = Get<Border>(detail, "StickyHeader");
                        var play = Get<Button>(detail, "StickyPlayButton");
                        await UntilAsync(() => anchor.ActualWidth > 0 && scroll.ScrollableHeight > 0
                            && detail.ViewModel.CastVisibility == Visibility.Visible);
                        await LayoutAsync(detail);
                        var threshold = anchor.TransformToVisual(scroll).TransformPoint(new Windows.Foundation.Point(0, anchor.ActualHeight / 3)).Y;
                        Require(threshold > 0 && threshold + 8 < scroll.ScrollableHeight, $"窄版单集无法滚过播放入口 {threshold:F1}/{scroll.ScrollableHeight:F1}");
                        await ScrollProbeAsync(scroll, threshold + 8);
                        await UntilAsync(() => header.Visibility == Visibility.Visible && header.IsHitTestVisible && anchor.Opacity == 0);
                        Require(play.Focus(FocusState.Keyboard), "窄版悬浮播放键无法聚焦");
                        if (!progressControl) await SaveProbeScreenAsync("confirmed-episode-sticky-screen.png");
                        await ScrollProbeAsync(scroll, 0);
                        await UntilAsync(() => header.Visibility == Visibility.Collapsed && !header.IsHitTestVisible && anchor.Opacity == 1);
                        Require(ReferenceEquals(FocusManager.GetFocusedElement(detail.XamlRoot), anchor), "窄版收起后焦点未回到可见播放键");
                        var idleStem = progressControl ? "confirmed-episode-control-idle" : "confirmed-episode-focus-return";
                        await SaveProbeScreenAsync(idleStem + "-screen.png");
                        Require(HomeMotion.DecorativeAnimationsEnabled == checkNative, "检查期间系统动画许可改变");
                        await CheckEpisodeProgressAsync(detail, fixture.Transport, subject, progressControl, idleStem, missingProgress);
                        if (progressControl) return;
                    }
                }

                Button DetailButton(string field)
                {
                    var page = detail!;
                    var id = "Column" + field + "Button";
                    var matches = Descendants(page).OfType<Button>().Where(b => AutomationProperties.GetAutomationId(b) == id).ToArray();
                    Require(matches.Length == 1, $"{id} 匹配到 {matches.Length} 个，详情宽度 {page.ViewModel.PageWidth:0.##}");
                    var button = matches[0];
                    var command = field == "Favorite" ? page.ViewModel.ToggleFavoriteCommand : page.ViewModel.ToggleWatchedCommand;
                    Require(button.IsLoaded && button.ActualWidth > 0 && button.ActualHeight > 0 && button.IsEnabled
                        && ReferenceEquals(button.Command, command), id + " 未呈现或未绑定正确的状态命令");
                    return button;
                }

                foreach (var field in new[] { "Favorite", "Watched" })
                {
                    var stem = (poster is null ? "Column" : "") + field;
                    var glyphs = Get<Grid>((object?)poster ?? detail!, stem + "Glyphs");
                    // 观察同屏另一颗真实按钮，回执不得带动错误图标。
                    var otherGlyphs = detail is null ? null : Get<Grid>(detail,
                        field == "Favorite" ? "ColumnWatchedGlyphs" : "ColumnFavoriteGlyphs");
                    await UntilAsync(() => glyphs.IsLoaded && glyphs.ActualWidth > 0 && glyphs.ActualHeight > 0);
                    var button = poster is not null ? Get<Button>(poster, stem + "Button") : DetailButton(field);
                    await UntilAsync(() => button.IsEnabled);
                    bool Value() => glyphs.Children[^1].Visibility == Visibility.Visible;
                    bool Idle() => poster is not null ? PendingPlexState(poster.Card!) == 0
                        : !detail!.ViewModel.ToggleWatchedCommand.IsRunning && !detail.ViewModel.ToggleFavoriteCommand.IsRunning;
                    Require(!Value() && GlyphPulse.CurrentBoard(glyphs) is null, stem + " 初次绑定错误");
                    Require(poster is null || glyphs.RenderTransform is not ScaleTransform, stem + " 未操作就创建了回弹缩放");
                    foreach (var outcome in new[] { "on", "off", "denied", "unchanged", "timeout", "no-motion", "interrupt" })
                    {
                        HomeMotion.ApplyPreference(outcome != "no-motion");
                        await UntilAsync(() => button.IsEnabled && Idle() && GlyphPulse.CurrentBoard(glyphs) is null);
                        var before = Value();
                        var originalName = AutomationProperties.GetName(button);
                        var count = writes.Count;
                        var messages = notices.Count;
                        gate = Pending<HttpResponseMessage>();
                        using var pulses = new ConfirmedPulseSamples(glyphs, otherGlyphs);
                        new ButtonAutomationPeer(button).Invoke();
                        await UntilAsync(() => writes.Count > count);
                        var route = field == "Favorite" ? "FavoriteItems" : "PlayedItems";
                        var method = before ? "DELETE" : "POST";
                        Require(writes.Count == count + 1 && writes[^1].StartsWith(method + " ", StringComparison.Ordinal)
                            && writes[^1].EndsWith($"/Users/user/{route}/confirmed", StringComparison.Ordinal), stem + " 写入目标或次数错误");
                        var early = pulses.Count != 0;
                        evidence.Add(new { surface, field, outcome, request = writes[^1], early, before, originalName });
                        Require(!early && Value() == before && AutomationProperties.GetName(button) == originalName,
                            stem + " 回执前已切换图标或提前回弹");
                        if (outcome == "on") await SaveReturnFrameAsync(frame, $"confirmed-{surface}-{field}-pending.png");
                        var changed = outcome is "on" or "off" or "no-motion" or "interrupt";
                        var target = changed ? !before : before;
                        var animated = changed && HomeMotion.AnimationsEnabled;
                        pulses.HoldFirst = animated;
                        if (field == "Favorite") state.IsFavorite = target;
                        else state.Played = target;
                        subject.UserData = state;
                        if (outcome == "timeout") gate.SetCanceled(); // 原账号仍在线，HTTP 截止时间与身份撤销不同。
                        else gate.SetResult(outcome == "denied" ? new(HttpStatusCode.Forbidden) : Json(state));
                        if (animated)
                        {
                            await UntilAsync(() => pulses.Count > 0 || pulses.OtherPulsed || Idle());
                            Require(pulses.Count == 1 && !pulses.OtherPulsed, surface + field + " 未在可见按钮上回弹");
                            pulses.HoldFirst = false;
                            var board = GlyphPulse.CurrentBoard(glyphs)!;
                            try
                            {
                                board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(GlyphPulse.HalfMilliseconds));
                                await UntilAsync(() => glyphs.RenderTransform is ScaleTransform scale && scale.ScaleX > 1.1);
                                Require(Value() == target, $"{stem} 回弹没有跟随确认后的图标（当前 {Value()}，应为 {target}，末个 {glyphs.Children[^1].Visibility}，名称 {AutomationProperties.GetName(button)}，模型 {detail?.ViewModel.Watched}/{detail?.ViewModel.WatchedVisibility}，当前 {detail?.CurrentItem?.IsWatched}/{detail?.CurrentItem?.UserStateReadRevision}，样本 {subject.UserData?.Played}）");
                                if (outcome == "on") await SaveReturnFrameAsync(frame, $"confirmed-{surface}-{field}-peak.png");
                                if (outcome == "interrupt")
                                {
                                    HomeMotion.ApplyPreference(false);
                                    Require(GlyphPulse.CurrentBoard(glyphs) is null, stem + " 关闭动画仍留有回弹");
                                }
                            }
                            finally { if (GlyphPulse.CurrentBoard(glyphs) == board) board.Resume(); }
                        }
                        await UntilAsync(Idle);
                        Require(writes.Count == count + 1 && Value() == target && notices.Count == messages + (outcome is "denied" or "timeout" ? 1 : 0),
                            $"{surface} {stem} {outcome} 确认状态 {Value()}/{target}，写入 {writes.Count - count} 次，新增提示 {string.Join("、", notices.Skip(messages))}");
                        Require(outcome != "timeout" || notices[^1] == UiText.Translate("未能确认保存结果，请刷新后核对"), stem + " 超时缺少核对提示");
                        Require(changed && HomeMotion.AnimationsEnabled || GlyphPulse.CurrentBoard(glyphs) is null, stem + " 拒绝、值未变或动画关闭时仍回弹");
                        await UntilAsync(() => GlyphPulse.CurrentBoard(glyphs) is null);
                        var name = AutomationProperties.GetName(button);
                        Require(!string.IsNullOrEmpty(name) && (name != originalName) == changed
                            && glyphs.Children.OfType<FontIcon>().First().Visibility != glyphs.Children[^1].Visibility
                            && (glyphs.RenderTransform is not ScaleTransform settled || settled.ScaleX == 1 && settled.ScaleY == 1),
                            stem + " 可访问名称、图标或缩放未落定");
                        Require(pulses.Count == (animated ? 1 : 0) && !pulses.OtherPulsed, stem + " 回弹次数或目标错误");
                        evidence.Add(new { surface, field, outcome, target, name, writes = writes.Count, notices = notices.Count, pulses = pulses.Count });
                        if (outcome == "on") await SaveReturnFrameAsync(frame, $"confirmed-{surface}-{field}-settled.png");
                    }
                    HomeMotion.ApplyPreference(true);
                }
                if (poster is not null)
                {
                    var origin = poster.Card!;
                    var icon = Get<Grid>(poster, "FavoriteGlyphs");
                    var count = writes.Count;
                    gate = Pending<HttpResponseMessage>();
                    using var pulses = new ConfirmedPulseSamples(icon);
                    new ButtonAutomationPeer(Get<Button>(poster, "MoreButton")).Invoke();
                    MenuFlyoutItem? favorite = null;
                    await UntilAsync(() => (favorite = VisualTreeHelper.GetOpenPopupsForXamlRoot(poster.XamlRoot)
                        .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>()
                        .FirstOrDefault(entry => Equals(entry.Tag, ItemCommand.Favorite))) is not null);
                    new MenuFlyoutItemAutomationPeer(favorite!).Invoke();
                    await UntilAsync(() => writes.Count > count);
                    gate.SetResult(Json(new EmbyUserData { IsFavorite = true }));
                    await UntilAsync(() => PendingPlexState(origin) == 0 && origin.IsFavorite);
                    Require(writes.Count == count + 1 && pulses.Count == 0 && icon.Children[^1].Visibility == Visibility.Visible,
                        "菜单收藏未同步，或错误触发海报回弹");
                    evidence.Add(new { surface, outcome = "menu", pulses = pulses.Count, origin.IsFavorite });
                }
                else if (detail is not null)
                {
                    var count = writes.Count;
                    var messages = notices.Count;
                    var button = DetailButton("Favorite");
                    var icon = Get<Grid>(detail, "ColumnFavoriteGlyphs");
                    using var pulses = new ConfirmedPulseSamples(icon);
                    gate = Pending<HttpResponseMessage>();
                    new ButtonAutomationPeer(button).Invoke();
                    await UntilAsync(() => writes.Count > count);
                    if (surface == "Column") fixture.Session.SignOut();
                    else await fixture.SelectAsync("other-state.invalid", "other");
                    gate.SetResult(Json(new EmbyUserData { IsFavorite = true }));
                    await UntilAsync(() => !detail.ViewModel.ToggleFavoriteCommand.IsRunning);
                    Require(writes.Count == count + 1 && notices.Count == messages && pulses.Count == 0
                        && detail.ViewModel.Favorite == scope.IsAvailable, surface + " 身份撤销或切换后误报");
                    evidence.Add(new { surface, outcome = "account", pulses = pulses.Count, scope.IsAvailable, detail.ViewModel.Favorite });
                }
            }
            finally
            {
                gate.TrySetCanceled();
                detail?.Release();
                if (frame.Content is LibraryPage library) library.Release();
                frame.Content = null;
                _root.Children.Remove(frame);
            }
        }
    }

    // 检查真实可视树。静态三点不得抢焦点、增加读屏控件或销毁原生裁剪。
    private static bool ProgressBarMatches(ProgressBar bar, bool still)
    {
        var template = ProgressMotion.GetStillTemplate(bar);
        if (template is null || bar.Template is null || ReferenceEquals(bar.Template, template)
            || VisualTreeHelper.GetChildrenCount(bar) == 0 || VisualTreeHelper.GetChild(bar, 0) is not Grid layout) return false;
        var surface = layout.Children.OfType<Border>().SingleOrDefault(part => part.Name == "ProgressBarRoot");
        if (surface?.Child is not Border { Clip: { } clip } || !ReferenceEquals(clip, bar.TemplateSettings.ClipRect)) return false;
        var marker = layout.Children.OfType<ContentControl>().SingleOrDefault(part => ReferenceEquals(part.Template, template));
        var state = VisualStateManager.GetVisualStateGroups(layout).Single(group => group.Name == "CommonStates").CurrentState?.Name;
        return still
            ? surface.Opacity == 0 && state == "Normal" && marker is { IsHitTestVisible: false, IsTabStop: false }
                && AutomationProperties.GetAccessibilityView(marker) == AccessibilityView.Raw && VisualTreeHelper.GetChildrenCount(marker) > 0
            : surface.Opacity == 1 && marker is null && (!bar.IsIndeterminate || state == "Indeterminate");
    }

    // 在单集真实刷新期间同帧关开动画。原生布局、边框和裁剪绑定应始终保留。
    private async Task CheckEpisodeProgressAsync(DetailPage page, FakeTransport transport, EmbyItem item,
        bool control, string idleStem, List<string> missing)
    {
        static Border? Host(ProgressBar bar) => Descendants(bar).OfType<Border>()
            .SingleOrDefault(part => part.Name == "ProgressBarRoot")?.Child as Border;

        using var preference = new ProbeMotionScope();
        var progress = Descendants(page).OfType<ProgressBar>()
            .Single(bar => bar.IsIndeterminate && ProgressMotion.GetStillTemplate(bar) is not null);
        var value = progress.Value;
        var original = transport.Reply;
        var read = Pending<bool>();
        var hold = Pending<HttpResponseMessage>();
        Task? reload = null;
        try
        {
            transport.Reply = (request, token) => request.Method == HttpMethod.Get
                && request.RequestUri!.AbsolutePath.EndsWith("/Items/confirmed", StringComparison.Ordinal)
                && read.TrySetResult(true) ? hold.Task : original?.Invoke(request, token);
            reload = page.ViewModel.ReloadAsync();
            await UntilAsync(() => read.Task.IsCompletedSuccessfully && page.ViewModel.Busy && progress.IsLoaded
                && progress.Visibility == Visibility.Visible && progress.ActualWidth > 0);
            progress.ApplyTemplate();
            var nativeTemplate = progress.Template;
            if (control)
            {
                Require(HomeMotion.DecorativeAnimationsEnabled && Host(progress)?.Clip is not null,
                    "未切档原生对照缺少模板或系统动画许可");
                await CaptureAsync("confirmed-episode-native", staticExpected: false);
                HomeMotion.ApplyPreference(false);
                progress.UpdateLayout();
                Require(ReferenceEquals(progress.Template, nativeTemplate) && ProgressBarMatches(progress, true), "对照未显示静态三点");
                await CaptureAsync("confirmed-episode-static", staticExpected: true);
            }
            else if (HomeMotion.DecorativeAnimationsEnabled)
            {
                var previous = Host(progress);
                Require(previous?.Clip is not null && ReferenceEquals(previous.Clip, progress.TemplateSettings.ClipRect),
                    "原生进度条尚未绑定裁剪");
                HomeMotion.ApplyPreference(false);
                Require(ReferenceEquals(progress.Template, nativeTemplate) && ReferenceEquals(Host(progress), previous)
                    && ProgressBarMatches(progress, true), "关闭动画后原生边框丢失或未显示静态三点");
                HomeMotion.ApplyPreference(true);
                progress.ApplyTemplate();
                progress.UpdateLayout();
                var current = Host(progress);
                Require(ReferenceEquals(progress.Template, nativeTemplate) && ReferenceEquals(previous, current)
                    && ProgressBarMatches(progress, false), "恢复动画后原生进度条边框、裁剪绑定或动画状态异常");
            }
            else Require(ProgressBarMatches(progress, true), "系统关闭动画时未保留静态进度条");
            if (!control) await CaptureAsync("confirmed-episode-progress", !HomeMotion.DecorativeAnimationsEnabled);
        }
        finally
        {
            transport.Reply = original;
            if (read.Task.IsCompletedSuccessfully) hold.TrySetResult(Json(item));
            else hold.TrySetCanceled();
            if (reload is not null) await reload;
        }
        await UntilAsync(() => !page.ViewModel.Busy && progress.Visibility == Visibility.Collapsed);
        Require(page.CurrentItem?.Id == item.Id && progress.IsIndeterminate && progress.Value == value,
            "刷新后单集或进度值改变");

        async Task CaptureAsync(string stem, bool staticExpected)
        {
            if (!await CaptureEpisodeProgressAsync(page, progress, stem, idleStem, staticExpected)) missing.Add(stem);
        }
    }

    // 使用同一次真实刷新之前的空闲帧。原生两条指示条的周期为 2 秒，单帧可能恰好都在裁剪区外。
    // 失败帧另存，保持整窗验证。副屏渲染图单列，不代替主屏取证。
    private async Task<bool> CaptureEpisodeProgressAsync(DetailPage page, ProgressBar progress,
        string stem, string idleStem, bool still)
    {
        var suffix = DualScreenProbe.IsSecondary ? "-render.png" : "-screen.png";
        var directory = _options.Paths.LogDirectory;
        var baseline = idleStem + suffix;
        var target = stem + suffix;
        var idle = await ReadAsync(baseline);
        var bounds = Bounds(progress, _root);
        var scale = _root.XamlRoot.RasterizationScale;
        var area = new MotionMarkerRegion((int)Math.Floor(bounds.Left * scale), (int)Math.Floor(bounds.Top * scale),
            (int)Math.Ceiling(bounds.Right * scale) - 1, (int)Math.Ceiling(bounds.Bottom * scale) - 1);
        var color = (progress.Foreground as SolidColorBrush)?.Color
            ?? throw new InvalidOperationException("无法核验进度条前景色");
        var samples = new List<object>();
        var start = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            for (var i = 1; ; i++)
            {
                await SaveProbeScreenAsync(stem + "-screen.png");
                var ms = start.ElapsedMilliseconds;
                var busy = await ReadAsync(target);
                Require(busy.Width == idle.Width && busy.Height == idle.Height && progress.IsLoaded && page.ViewModel.Busy
                    && progress.Visibility == Visibility.Visible && progress.IsIndeterminate && bounds.Equals(Bounds(progress, _root))
                    && scale == _root.XamlRoot.RasterizationScale && HomeMotion.DecorativeAnimationsEnabled != still
                    && ProgressBarMatches(progress, still),
                    "进度条取证时尺寸、档位、模板或可见性改变");
                var ink = MotionProbeEvidence.ProgressInk(idle.Pixels, busy.Pixels, idle.Width, idle.Height,
                    area, scale, still, color.R, color.G, color.B);
                var file = ink.Visible ? target : $"{stem}-wait-{i}" + suffix;
                if (!ink.Visible) File.Move(Path.Combine(directory, target), Path.Combine(directory, file));
                samples.Add(new
                {
                    file,
                    ms,
                    ink.LongestRun,
                    ink.ThreeDots,
                    ink.MaxDelta,
                    ink.Visible,
                    native = NativeFrame(progress)
                });
                if (ink.Visible) return true;
                if (still ? i >= 2 : ms >= 2200 && i >= 5) return false;
                if (DualScreenProbe.IsSecondary) await Task.Delay(180);
            }
        }
        finally
        {
            await WritePerformanceEvidenceAsync(stem + ".json", new
            {
                processId = Environment.ProcessId,
                baseline,
                idle.Width,
                idle.Height,
                area,
                scale,
                still,
                color.R,
                color.G,
                color.B,
                samples
            });
        }

        // 只记录现有帧取证后的模板状态。控件属性和视觉状态不参与像素判定。
        static object NativeFrame(ProgressBar bar)
        {
            var settings = bar.TemplateSettings;
            var clip = settings.ClipRect?.Rect;
            var parts = Descendants(bar).OfType<FrameworkElement>().Where(part => part.Name is
                "LayoutRoot" or "ProgressBarRoot" or "ProgressBarTrack" or "IndeterminateProgressBarIndicator"
                or "IndeterminateProgressBarIndicator2").ToArray();
            var layout = parts.FirstOrDefault(part => part.Name == "LayoutRoot");
            return new
            {
                bar.ActualWidth,
                bar.ActualHeight,
                bar.ShowPaused,
                bar.ShowError,
                clipWidth = clip?.Width,
                clipHeight = clip?.Height,
                settings.ContainerAnimationStartPosition,
                settings.ContainerAnimationEndPosition,
                settings.Container2AnimationStartPosition,
                settings.Container2AnimationEndPosition,
                state = layout is null ? null : VisualStateManager.GetVisualStateGroups(layout)
                    .FirstOrDefault(group => group.Name == "CommonStates")?.CurrentState?.Name,
                parts = parts.Select(part => new
                {
                    part.Name,
                    part.ActualWidth,
                    part.ActualHeight,
                    part.Opacity,
                    x = (part.RenderTransform as CompositeTransform)?.TranslateX
                }).ToArray()
            };
        }

        async Task<(byte[] Pixels, int Width, int Height)> ReadAsync(string file)
        {
            using var stream = File.OpenRead(Path.Combine(directory, file)).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.PngDecoderId, stream);
            var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
                new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
            return (pixels, (int)decoder.PixelWidth, (int)decoder.PixelHeight);
        }
    }

    private async Task CheckEpisodeHandoffAsync(List<object> evidence)
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync("handoff.invalid");
        var first = Episode("ep-3", "show");
        var next = Episode("ep-4", "show");
        var writes = new List<string>();
        var delayed = Pending<HttpResponseMessage>();
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method != HttpMethod.Get)
            {
                writes.Add(path);
                Require(request.Method == HttpMethod.Post && path.EndsWith("/ep-3", StringComparison.Ordinal), "换集时写入了错误的目标");
                if (path.EndsWith("/FavoriteItems/ep-3", StringComparison.Ordinal)) return delayed.Task;
                Require(path.EndsWith("/PlayedItems/ep-3", StringComparison.Ordinal), "换集探针遇到未知写入");
                return Task.FromResult(Json(new EmbyUserData { Played = true }));
            }
            if (path.EndsWith("/Items/Resume", StringComparison.Ordinal)) return Task.FromResult(Json(new { Items = new[] { first }, TotalRecordCount = 1 }));
            if (path.EndsWith("/Shows/NextUp", StringComparison.Ordinal)) return Task.FromResult(Json(new { Items = new[] { next }, TotalRecordCount = 1 }));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        var frame = new Frame();
        _root.Children.Add(frame);
        try
        {
            Require(frame.Navigate(typeof(LibraryPage), LibraryRequest.ForRow(fixture.Services, HomeLayout.HomeRowTarget.Resume)), "续播页导航失败");
            var page = (LibraryPage)frame.Content;
            PosterCard? Find(string id) => Descendants(page).OfType<PosterCard>().FirstOrDefault(p => p.IsLoaded && p.Card?.Item.Id == id);
            await UntilAsync(() => page.IsReady && Find(first.Id) is not null);
            var poster = Find(first.Id)!;
            var previous = poster.Card!;
            await FocusPosterActionsAsync(poster);
            using var outgoing = new ConfirmedPulseSamples(Get<Grid>(poster, "WatchedGlyphs"), Get<Grid>(poster, "FavoriteGlyphs"));
            new ButtonAutomationPeer(Get<Button>(poster, "FavoriteButton")).Invoke();
            await UntilAsync(() => writes.Count == 1);
            new ButtonAutomationPeer(Get<Button>(poster, "WatchedButton")).Invoke();
            await UntilAsync(() => page.ViewModel.Cards.Count == 1 && page.ViewModel.Cards[0].Item.Id == next.Id && Find(next.Id) is not null);
            var current = Find(next.Id)!;
            await FocusPosterActionsAsync(current);
            var heart = Get<Grid>(current, "FavoriteGlyphs");
            var check = Get<Grid>(current, "WatchedGlyphs");
            using var pulses = new ConfirmedPulseSamples(heart, check);
            delayed.SetResult(Json(new EmbyUserData { IsFavorite = true }));
            await UntilAsync(() => PendingPlexState(previous) == 0);
            Require(writes.Count == 2 && previous.IsFavorite && previous.Watched && current.Card is { IsFavorite: false, Watched: false }
                && outgoing.Count == 0 && !outgoing.OtherPulsed && pulses.Count == 0 && !pulses.OtherPulsed && fixture.Actions.Plays == 0,
                "已看交接或迟到的收藏回执污染了下一集");
            evidence.Add(new { surface = "resume", first = first.Id, next = next.Id, writes, pulses = pulses.Count, pulses.OtherPulsed });
            await SaveReturnFrameAsync(frame, "confirmed-next-episode.png");
        }
        finally
        {
            delayed.TrySetCanceled();
            if (frame.Content is LibraryPage page) page.Release();
            frame.Content = null;
            _root.Children.Remove(frame);
        }
    }

    private static async Task FocusPosterActionsAsync(PosterCard poster)
    {
        var focus = Get<FocusWatch>(poster, "_focus");
        await UntilAsync(() => focus.HostControl is { IsLoaded: true });
        var host = focus.HostControl!;
        Require(host.Focus(FocusState.Keyboard), "无法从键盘焦点展开真实海报操作层");
        await UntilAsync(() => host.FocusState == FocusState.Keyboard && ReferenceEquals(FocusManager.GetFocusedElement(poster.XamlRoot), host)
            && Get<Grid?>(poster, "Hover") is { Visibility: Visibility.Visible, Opacity: 1 }
            && Get<Button?>(poster, "MoreButton") is { IsLoaded: true, IsEnabled: true, Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 });
        // 键盘展开操作层，只有指针也在卡上时才应接收指针命中。
        Require(Get<Grid>(poster, "Hover").IsHitTestVisible == Get<bool>(poster, "_hovered"),
            "海报操作层的指针命中与悬停状态不一致");
    }

    // 按渲染帧记录实际在运行的 Storyboard，同一段动画跨帧只计一次，避免用终态猜测有没有回弹。
    private sealed class ConfirmedPulseSamples : IDisposable
    {
        private readonly FrameworkElement _target;
        private readonly FrameworkElement? _other;
        private readonly HashSet<Storyboard> _boards = [];

        internal ConfirmedPulseSamples(FrameworkElement target, FrameworkElement? other = null)
        {
            _target = target;
            _other = other;
            Observe();
            CompositionTarget.Rendering += OnRendering;
        }

        internal int Count { get { Observe(); return _boards.Count; } }
        internal bool HoldFirst { get; set; }
        internal bool OtherPulsed { get; private set; }
        internal void Observe()
        {
            if (GlyphPulse.CurrentBoard(_target) is { } board && _boards.Add(board) && HoldFirst && _boards.Count == 1)
                board.Pause();
            if (_other is not null && GlyphPulse.CurrentBoard(_other) is not null) OtherPulsed = true;
        }

        private void OnRendering(object? sender, object args) => Observe();
        public void Dispose() => CompositionTarget.Rendering -= OnRendering;
    }
}
