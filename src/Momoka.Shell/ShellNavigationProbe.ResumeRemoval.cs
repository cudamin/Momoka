using System.Collections.Concurrent;
using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task ResumeRemovalAsync()
    {
        using var preference = new ProbeMotionScope();
        var poster = await FixtureImageAsync(640, 360);
        try
        {
            HomeMotion.ApplyPreference(true);
            await CheckResumeRemovalAsync(poster, aggregate: true);
            if (HomeMotion.SystemAnimationsEnabled)
            {
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, HomeMotion.GpuPreferenceEnabled);
                await CheckResumeRemovalAsync(poster, aggregate: true);
            }
            HomeMotion.ApplyPreference(false);
            await CheckResumeRemovalAsync(poster, aggregate: false);
            await CheckResumeRemovalAsync(poster, aggregate: true, moveFocus: true);
            foreach (var kind in new[] { MediaServerKind.Jellyfin, MediaServerKind.Plex })
                await CheckUnsupportedResumeAsync(kind, poster);
        }
        finally
        {
            preference.Restore();
            ResizeInspect(1420, 980);
        }
    }

    private async Task CheckResumeRemovalAsync(byte[] image, bool aggregate, bool moveFocus = false)
    {
        using var fixture = CreateFixture();
        var writes = new ConcurrentQueue<string>();
        var hidden = new ConcurrentDictionary<string, bool>();
        var latestReads = 0;
        var resumeReads = 0;
        var keepOnRead = !aggregate;
        var waitOnRead = false;
        var pending = Pending<HttpResponseMessage>();
        var started = Pending<CancellationToken>();
        var position = TimeSpan.FromMinutes(18).Ticks;
        EmbyItem Movie(int index, string host)
        {
            var item = AggregateMovie(index, host);
            item.UserData = new() { PlaybackPositionTicks = position };
            return item;
        }

        fixture.Transport.Reply = (request, cancellation) =>
        {
            var uri = request.RequestUri!;
            var path = uri.AbsolutePath;
            if (request.Method != HttpMethod.Get)
            {
                writes.Enqueue($"{request.Method} {uri.Host}{path}?Hide={Query(request, "Hide")}");
                Require(request.Method == HttpMethod.Post && path.EndsWith("/HideFromResume", StringComparison.Ordinal)
                    && Query(request, "Hide") == "true", "续播移除误发媒体删除或进度写入");
                if (!keepOnRead) hidden.TryAdd(uri.Host + "/" + path.Split('/')[^2], true);
                return Task.FromResult(Json(new EmbyUserData { PlaybackPositionTicks = position }));
            }
            if (path.EndsWith("/Views", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = new[] { AggregateLibrary() }, TotalRecordCount = 1 }));
            if (path.EndsWith("/Items/Resume", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref resumeReads);
                if (waitOnRead)
                {
                    started.TrySetResult(cancellation);
                    return pending.Task;
                }
                var items = Enumerable.Range(0, aggregate ? 2 : 1).Select(index => Movie(index, uri.Host))
                    .Where(item => !hidden.ContainsKey(uri.Host + "/" + item.Id)).ToArray();
                if (keepOnRead && !writes.IsEmpty) items[0].Name = "服务器仍保留续播";
                return Task.FromResult(Json(new { Items = items, TotalRecordCount = items.Length }));
            }
            if (path.EndsWith("/Items/Latest", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref latestReads);
                return Task.FromResult(Json(new[] { Movie(0, uri.Host), Movie(1, uri.Host) }));
            }
            if (path.EndsWith("/Shows/NextUp", StringComparison.Ordinal)) return Task.FromResult(Items(0, 0));
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(image) });
            return Task.FromResult(FakeTransport.Standard(request));
        };
        await fixture.SelectAsync("a.invalid", "first");
        if (aggregate) await fixture.SelectAsync("b.invalid", "second");
        var libraries = await SourceLibraries.LoadAsync(fixture.Session, CancellationToken.None);
        fixture.Settings.Ui.HomeRows = HomeLayout.Save(HomeLayout.Plan([new() { Key = HomeLayout.Resume }], libraries.Items));
        var frame = new Frame();
        _root.Children.Add(frame);
        try
        {
            ResizeProbeClient(aggregate ? 1280 : 760, 900);
            frame.Navigate(typeof(HomePage), new HomeRequest(fixture.Services, libraries.Items, null));
            var page = (HomePage)frame.Content;
            await UntilAsync(() => page.IsReady && page.ViewModel.Shelves.Any(row => row.HomeKey == HomeLayout.Resume));
            var shelf = page.ViewModel.Shelves.Single(row => row.HomeKey == HomeLayout.Resume);
            Require(shelf.Cards.Count == (aggregate ? 4 : 1), "初始续播记录数不符");
            var card = shelf.Cards[aggregate ? 2 : 0];
            var latest = page.ViewModel.Shelves.Single(row => row.LibraryId is not null && row.Source?.Key == card.Scope!.Key);
            var copy = latest.Cards.Single(other => other.Item.IdentityKey == card.Item.IdentityKey);
            var remaining = shelf.Cards.Where(other => other != card).ToArray();
            var scroller = Get<ScrollView>(page, "Scroller");
            var repeater = Get<ItemsRepeater>(page, "ShelfRepeater");
            await LayoutAsync(page);
            var rowRoot = HomeMotion.TargetOf((FrameworkElement)repeater.TryGetElement(page.HomeRows.IndexOf(latest)))!;
            await UntilAsync(() => HomeMotion.CurrentBoard(rowRoot) is null);
            if (moveFocus)
            {
                waitOnRead = true;
                await InvokeResumeMenuAsync(ResumePoster(page, card), ItemCommand.HideFromResume);
                await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var entries = await OpenResumeMenuAsync(ResumePoster(page, remaining[0]));
                var focused = entries.First(entry => entry.IsEnabled && entry.Visibility == Visibility.Visible);
                await LayoutAsync(focused);
                Require(focused.Focus(FocusState.Keyboard), "未能把焦点移到另一张卡的菜单");
                await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), focused));
                await SaveProbeScreenAsync("resume-focus-away-before.png", PopupContaining(focused));
                Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), focused), "回执到达前新菜单已失焦");
                pending.TrySetResult(Json(new { Items = new[] { Movie(0, "a.invalid") }, TotalRecordCount = 1 }));
                await UntilAsync(() => !shelf.Cards.Contains(card));
                await WaitForDiagnosticsFrameAsync();
                Require(shelf.Cards.SequenceEqual(remaining) && writes.Count == 1, "迟到的续播核对改动了其他卡片或重复写入");
                Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), focused), "迟到的续播核对抢走了另一个菜单的焦点");
                await SaveProbeScreenAsync("resume-focus-away.png", PopupContaining(focused));
                return;
            }
            if (keepOnRead)
            {
                await InvokeResumeMenuAsync(ResumePoster(page, card), ItemCommand.HideFromResume);
                await UntilAsync(() => shelf.Cards.Count == 1 && shelf.Cards[0].Item.Name == "服务器仍保留续播");
                await WaitForDiagnosticsFrameAsync();
                card = shelf.Cards[0];
                var retained = ResumePoster(page, card);
                Require(writes.Count == 1 && retained.IsHitTestVisible && Get<FrameworkElement>(retained, "Root").Opacity > 0.99,
                    "重读返回同一记录后卡片不可见或重复提交");
                var retainedHost = Get<FocusWatch>(retained, "_focus").HostControl;
                var hover = Get<Grid?>(retained, "Hover");
                Require(retainedHost?.FocusState == FocusState.Keyboard && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), retainedHost)
                    && hover is { Visibility: Visibility.Visible, Opacity: 1 } && Get<Button?>(retained, "MoreButton") is { IsLoaded: true, ActualWidth: > 0 },
                    $"重读后未保留键盘操作层，焦点={retainedHost?.FocusState}，显示={hover?.Visibility}，不透明度={hover?.Opacity}");
                keepOnRead = false;
            }
            var target = ResumePoster(page, card);
            var root = Get<FrameworkElement>(target, "Root");
            var otherRoot = Get<FrameworkElement>(ResumePoster(page, copy), "Root");
            var reduced = HomeMotion.IsReduced;
            var suffix = reduced ? "aggregate-reduced" : aggregate ? "aggregate" : "last";
            await SaveProbeScreenAsync($"resume-{suffix}-before.png");
            var offset = scroller.VerticalOffset;
            var beforeLatest = latestReads;
            var beforeResume = resumeReads;
            var opacity = new List<double>();
            var movement = new List<double>();
            var adjacent = aggregate ? ResumePoster(page, remaining[^1]) : null;
            var neighborStart = adjacent?.TransformToVisual(scroller).TransformPoint(default).X;
            var targetX = target.TransformToVisual(scroller).TransformPoint(default).X;
            var replay = false;
            var gpuSwitchDuringReposition = false;
            var fadeTracks = 0;
            var fadeMilliseconds = 0d;
            var opacityAt36 = 1d;
            var sampleAt = 0;
            var sampleOpacity = 1d;
            void Sample(object? sender, object args)
            {
                opacity.Add(root.Opacity);
                if (adjacent is { IsLoaded: true } && ReferenceEquals(adjacent.Card, remaining[^1]))
                    movement.Add(adjacent.TransformToVisual(scroller).TransformPoint(default).X);
                replay |= HomeMotion.CurrentBoard(rowRoot) is not null || otherRoot.Opacity < 0.99;
            }
            CompositionTarget.Rendering += Sample;
            try
            {
                await InvokeResumeMenuAsync(target, ItemCommand.HideFromResume);
                if (HomeMotion.AnimationsEnabled)
                {
                    // 独立合成的淡出有时只能在 UI 线程读到起止值。暂停真正的离场时钟核对中帧。
                    Storyboard? fade = null;
                    await UntilAsync(() => target.IsRemoving && (fade = Get<FeedbackMotion?>(target, "_motion")?.Current) is not null);
                    fade!.Pause();
                    try
                    {
                        fadeTracks = fade.Children.Count;
                        fadeMilliseconds = fade.Children[0].Duration.TimeSpan.TotalMilliseconds;
                        Require(fadeTracks == (reduced ? 1 : 4) && fadeMilliseconds == (reduced ? 100 : 190)
                            && fade.Children.All(child => child.Duration.TimeSpan.TotalMilliseconds == fadeMilliseconds),
                            $"{suffix} 离场轨道或时间不符，{fadeTracks} 轨，{fadeMilliseconds}ms");
                        CheckGpuSwitchDuringMotion("续播离场", () => target.IsRemoving
                            && ReferenceEquals(Get<FeedbackMotion?>(target, "_motion")?.Current, fade));
                        fade.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(36));
                        await WaitForDiagnosticsFrameAsync();
                        await UntilAsync(() => reduced ? root.Opacity is > .2 and < .35 : root.Opacity is > .98 and < 1);
                        opacityAt36 = root.Opacity;
                        sampleAt = reduced ? 36 : 120;
                        if (!reduced)
                        {
                            await SaveProbeScreenAsync($"resume-{suffix}-36ms.png");
                            fade.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(sampleAt));
                            await UntilAsync(() => root.Opacity is > 0.05 and < 0.95);
                        }
                        sampleOpacity = root.Opacity;
                        var pose = Get<CompositeTransform>(target, "CardMotion");
                        Require(!reduced || pose.ScaleX == 1 && pose.ScaleY == 1 && pose.TranslateY == 0,
                            "精简离场仍有缩放或上移");
                        Require(shelf.Cards.Contains(card) && !Get<FocusWatch>(target, "_focus").HostControl!.IsHitTestVisible,
                            "续播卡淡出时提前摘除或仍可命中");
                        opacity.Add(root.Opacity);
                        await SaveProbeScreenAsync($"resume-{suffix}-leaving.png");
                        Require(target.IsRemoving && root.Opacity is > 0.05 and < 0.95 && shelf.Cards.Contains(card),
                            "取图时已离开离场中帧，不能作为中帧证据");
                    }
                    finally { if (ReferenceEquals(Get<FeedbackMotion?>(target, "_motion")?.Current, fade)) fade.Resume(); }
                }
                if (HomeMotion.AnimationsEnabled && adjacent is not null)
                {
                    // 先检查短暂补位，等待业务空闲和额外布局可能错过它。
                    await UntilAsync(() => adjacent.RenderTransform is TranslateTransform);
                    var drift = adjacent.RenderTransform;
                    CheckGpuSwitchDuringMotion("续播相邻卡补位", () => adjacent.IsLoaded && ReferenceEquals(adjacent.Card, remaining[^1])
                        && ReferenceEquals(drift, adjacent.RenderTransform));
                    gpuSwitchDuringReposition = true;
                }
                await UntilAsync(() => !shelf.Cards.Contains(card) && !page.ViewModel.Busy);
                await LayoutAsync(page);
                await UntilAsync(() => adjacent?.RenderTransform is not TranslateTransform);
                await WaitForDiagnosticsFrameAsync();
            }
            finally { CompositionTarget.Rendering -= Sample; }

            var host = card.Scope!.Connection.UserId == "first" ? "a.invalid" : "b.invalid";
            var expected = $"POST {host}/media/emby/Users/{card.Scope.Connection.UserId}/Items/{card.Item.Id}/HideFromResume?Hide=true";
            await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, $"resume-{suffix}.json"),
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    writes,
                    latestReads = latestReads - beforeLatest,
                    resumeReads = resumeReads - beforeResume,
                    replay,
                    opacity,
                    movement,
                    gpuSwitchDuringReposition,
                    level = HomeMotion.EffectiveLevel.ToString(),
                    fadeTracks,
                    fadeMilliseconds,
                    opacityAt36,
                    sampleAt,
                    sampleOpacity,
                    neighborStart,
                    targetX,
                    animated = HomeMotion.AnimationsEnabled,
                    offset,
                    after = scroller.VerticalOffset,
                    retained = shelf.Cards.SequenceEqual(remaining)
                }));
            Require(writes.SequenceEqual(Enumerable.Repeat(expected, aggregate ? 1 : 2)), "Emby 写入目标、账号、次数或 Hide 标志错误");
            Require(latestReads == beforeLatest && !replay, "续播移除重读或重播了无关货架");
            Require(resumeReads > beforeResume && latest.Cards.Contains(copy) && copy.Item.ResumeTicks == position
                && shelf.Cards.SequenceEqual(remaining), "续播移除丢失进度、误改副本或未保留邻卡");
            Require(HomeMotion.AnimationsEnabled == opacity.Any(sample => sample > 0 && sample < 0.99), "续播卡片淡出与开关不符");
            Require(Math.Abs(scroller.VerticalOffset - Math.Min(offset, scroller.ScrollableHeight)) < 1,
                "移除一条续播改变了有效滚动位置");
            if (aggregate)
            {
                var moved = movement.Any(x => x > targetX + 1 && x < neighborStart - 1);
                Require(neighborStart > targetX && movement.Count > 0 && Math.Abs(movement[^1] - targetX) < 1
                    && HomeMotion.AnimationsEnabled == moved,
                    $"续播相邻卡未按动画开关补位：档位={HomeMotion.EffectiveLevel}，补位中帧={moved}，采样数={movement.Count}");
                await UntilAsync(() => ResumeFocused(page, remaining[^1]));
                Require(remaining[^1].Item.Id == card.Item.Id && remaining[^1].Scope!.Key != card.Scope.Key,
                    "聚合账号的同号邻卡丢失");
            }
            else
            {
                Require(!page.HomeRows.Contains(shelf) && !page.ViewModel.Shelves.Contains(shelf), "末张移除后仍保留空货架");
                Require(FocusManager.GetFocusedElement(page.XamlRoot) is Control { IsLoaded: true, IsEnabled: true } focus
                    && Descendants(page).Contains(focus) && focus.Visibility == Visibility.Visible, "末张移除后没有可见焦点");
            }
            await SaveProbeScreenAsync($"resume-{suffix}-after.png");
            // 展开页和迟到回包在完整档单独验证。精简在同一首页和同一匿名数据重复上述控件动作。
            if (aggregate && !reduced)
            {
                frame.Navigate(typeof(LibraryPage), LibraryRequest.ForRow(fixture.Services, HomeLayout.HomeRowTarget.Resume));
                var expanded = (LibraryPage)frame.Content;
                await UntilAsync(() => expanded.ViewModel.IsReady && expanded.ViewModel.Cards.Count == 3);
                await LayoutAsync(expanded);
                var cards = expanded.ViewModel.Cards;
                var removed = cards[1];
                var neighbor = cards[2];
                var reads = resumeReads;
                await InvokeResumeMenuAsync(ResumePoster(expanded, removed), ItemCommand.HideFromResume);
                await UntilAsync(() => cards.Count == 2 && !expanded.ViewModel.Busy);
                Require(!cards.Contains(removed) && cards.Contains(neighbor) && resumeReads > reads && writes.Count == 2,
                    "展开页续播移除未保留原相邻卡或未重读");
                await UntilAsync(() => ResumeFocused(expanded, neighbor));
                await SaveProbeScreenAsync("resume-expanded-after.png");

                // 再移除一项，服务边界故意忽略取消。离页后旧集合和新页都不得接受它的空回包。
                var beforeLeave = cards.ToArray();
                waitOnRead = true;
                await InvokeResumeMenuAsync(ResumePoster(expanded, neighbor), ItemCommand.HideFromResume);
                var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
                waitOnRead = false;
                frame.Navigate(typeof(HomePage), new HomeRequest(fixture.Services, libraries.Items, null));
                await UntilAsync(() => token.IsCancellationRequested);
                pending.TrySetResult(Items(0, 0));
                var current = (HomePage)frame.Content;
                await UntilAsync(() => current.IsReady && current.ViewModel.Shelves.Any(row => row.HomeKey == HomeLayout.Resume && row.Cards.Count == 1));
                await WaitForDiagnosticsFrameAsync();
                Require(cards.SequenceEqual(beforeLeave) && ReferenceEquals(frame.Content, current) && writes.Count == 3,
                    "离页后的续播回包修改旧集合或切换了页面");
            }
            Require(((RemovedMedia)fixture.Services.GetService(typeof(RemovedMedia))!).Count == 0 && fixture.Actions.Plays == 0,
                "续播移除误登记删除或触发播放");
        }
        finally
        {
            pending.TrySetResult(Items(0, 0));
            if (moveFocus && frame.XamlRoot is not null) DismissResumeMenus(frame);
            (frame.Content as IShellContent)?.Release();
            _root.Children.Remove(frame);
        }
    }

    private async Task CheckUnsupportedResumeAsync(MediaServerKind kind, byte[] image)
    {
        using var fixture = CreateFixture();
        var plex = new PlexStateProbeServer(false);
        fixture.Transport.Reply = (request, token) => kind == MediaServerKind.Plex ? plex.ReplyAsync(request, token)
            : Task.FromResult(JellyfinResponse(request, image));
        await fixture.SelectAsync(kind: kind);
        var item = plex.Seed();
        item.RunTimeTicks = TimeSpan.FromMinutes(60).Ticks;
        item.UserData!.PlaybackPositionTicks = TimeSpan.FromMinutes(20).Ticks;
        var card = new CardItem(fixture.Session.Capture().Bind(item), fixture.Images, 240);
        var poster = new PosterCard { Card = card };
        poster.ActionRequested += (_, args) => ItemCommands.Handle(fixture.Session, fixture.Actions, poster, args);
        var host = new Button { Content = poster };
        _root.Children.Add(host);
        try
        {
            await LayoutAsync(host);
            var rows = await OpenResumeMenuAsync(poster);
            Require(rows.All(row => row.Tag is not (ItemCommand.HideFromResume or ItemCommand.RemoveContinueWatching))
                && plex.Writes == 0 && fixture.Transport.Requests.All(record => record.StartsWith("GET ", StringComparison.Ordinal)),
                $"{kind} 出现续播移除入口或写入");
        }
        finally
        {
            DismissResumeMenus(host);
            _root.Children.Remove(host);
        }
    }

    private static void DismissResumeMenus(FrameworkElement host)
    {
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(host.XamlRoot)
            .Where(value => Descendants(value.Child).OfType<MenuFlyoutPresenter>().Any()).ToArray()) popup.IsOpen = false;
    }

    private static PosterCard ResumePoster(FrameworkElement page, CardItem item) => Descendants(page).OfType<PosterCard>()
        .First(poster => ReferenceEquals(poster.Card, item) && poster.IsLoaded && poster.ActualWidth > 0);

    private static bool ResumeFocused(FrameworkElement page, CardItem item) => Descendants(page).OfType<PosterCard>()
        .Any(poster => ReferenceEquals(poster.Card, item) && poster.IsLoaded && poster.IsHitTestVisible
            && Get<FrameworkElement>(poster, "Root").Opacity > 0.99
            && Get<FocusWatch>(poster, "_focus").HostControl?.FocusState == FocusState.Keyboard);

    private static async Task<MenuFlyoutItem[]> OpenResumeMenuAsync(PosterCard poster)
    {
        MenuFlyoutItem[] Items() => VisualTreeHelper.GetOpenPopupsForXamlRoot(poster.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>().ToArray();
        await UntilAsync(() => Items().Length == 0);
        await FocusPosterActionsAsync(poster);
        new ButtonAutomationPeer(Get<Button>(poster, "MoreButton")).Invoke();
        await UntilAsync(() => Items().Length > 0);
        return Items();
    }

    private static async Task InvokeResumeMenuAsync(PosterCard poster, ItemCommand command)
    {
        var rows = await OpenResumeMenuAsync(poster);
        var entry = rows.Single(row => Equals(row.Tag, command));
        Require(entry.IsEnabled && entry.Visibility == Visibility.Visible, "续播移除菜单项不可用");
        new MenuFlyoutItemAutomationPeer(entry).Invoke();
    }
}
