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

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 在 HTTP 边界扣住回执。UIA 调用真实卡片和详情按钮，等待期间也要检查图标和动画。
    private async Task ProbeUserStateMotionAsync()
    {
        var evidence = new List<object>();
        var preference = HomeMotion.PreferenceEnabled;
        try
        {
            HomeMotion.ApplyPreference(true);
            foreach (var surface in new[] { "Poster", "Column", "NarrowMovie", "NarrowEpisode" })
                await CheckAsync(surface);
            await CheckEpisodeHandoffAsync(evidence);
        }
        finally
        {
            HomeMotion.ApplyPreference(preference);
            await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "confirmed-state.json"),
                JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
        }

        async Task CheckAsync(string surface)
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
                        && Get<FrameworkElement>(detail, "CompactBlock").Visibility == Visibility.Collapsed,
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
                        await SaveProbeScreenAsync("confirmed-episode-sticky-screen.png");
                        await ScrollProbeAsync(scroll, 0);
                        await UntilAsync(() => header.Visibility == Visibility.Collapsed && !header.IsHitTestVisible && anchor.Opacity == 1);
                        Require(ReferenceEquals(FocusManager.GetFocusedElement(detail.XamlRoot), anchor), "窄版收起后焦点未回到可见播放键");
                        await SaveProbeScreenAsync("confirmed-episode-focus-return-screen.png");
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
                    var otherGlyphs = detail is null ? null : Get<Grid>(detail, "Compact" + field + "Glyphs");
                    await UntilAsync(() => glyphs.IsLoaded && glyphs.ActualWidth > 0 && glyphs.ActualHeight > 0);
                    var button = poster is not null ? Get<Button>(poster, stem + "Button") : DetailButton(field);
                    await UntilAsync(() => button.IsEnabled);
                    bool Value() => glyphs.Children[1].Visibility == Visibility.Visible;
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
                                Require(Value() == target, stem + " 回弹没有跟随确认后的图标");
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
                            && glyphs.Children[0].Visibility != glyphs.Children[1].Visibility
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
                    Require(writes.Count == count + 1 && pulses.Count == 0 && icon.Children[1].Visibility == Visibility.Visible,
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
