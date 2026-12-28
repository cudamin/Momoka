using System.Diagnostics;
using Microsoft.UI.Composition;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 聚合主页有很多排（每个在线账号每个库一排）时，滚到底最后几排「最近添加」必须真的排出来。
    /// <para>
    /// 2026-11-18 用户报「聚合模式下主页的最近添加显示不全」：数据全到了（<see cref="HomePage.HomeRows"/>
    /// 里每一排都有卡片），但竖向货架用 <c>StackLayout</c> 虚拟化时只实现视口里的行、其余行按已实现行的
    /// 平均高度估总高；主页的宽卡排比海报排矮一截，十来排一起排时总高被估短，最后几排滚不到也长不出来。
    /// 这一条把窗口停在三个账号各五个库（十五排库货架 + 媒体库 + 继续观看），滚到 <c>ScrollableHeight</c>
    /// 之后要求最后那一排真的在屏上。
    /// </para>
    /// </summary>
    private async Task AggregateHomeRowsScrollAsync()
    {
        using var fixture = CreateFixture();
        var poster = await FixtureImageAsync(400, 600);
        var postersReady = Pending<bool>();
        async Task<HttpResponseMessage> PictureAsync(string path, CancellationToken token)
        {
            if (path.Contains("-latest-", StringComparison.Ordinal)) await postersReady.Task.WaitAsync(token);
            return Picture(poster);
        }
        fixture.Transport.Reply = (request, token) =>
        {
            var uri = request.RequestUri!;
            var path = uri.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return PictureAsync(path, token);
            if (path.EndsWith("/Views", StringComparison.Ordinal))
                return Task.FromResult(Json(new
                {
                    Items = new (string Id, string Name, string? Type)[]
                        {
                            ("movies", "电影", "movies"),
                            ("series", "电视节目", "tvshows"),
                            ("mixed", "混合内容", null),
                            ("music", "音乐", "music"),
                            ("homevideos", "家庭视频", "homevideos")
                        }
                        .Select(library => new EmbyItem
                        {
                            Id = uri.Host + "-" + library.Id,
                            Name = library.Name,
                            Type = EmbyItemType.CollectionFolder,
                            CollectionType = library.Type,
                            ImageTags = new() { ["Primary"] = "poster" }
                        }).ToArray(),
                    TotalRecordCount = 5
                }));
            if (path.EndsWith("/Items/Latest", StringComparison.Ordinal))
                return Task.FromResult(Json(Enumerable.Range(0, 24).Select(index => new EmbyItem
                {
                    Id = Query(request, "ParentId") + "-latest-" + index,
                    Name = "最近入库 " + index,
                    Type = EmbyItemType.Movie,
                    ImageTags = new() { ["Primary"] = "poster" }
                }).ToArray()));
            if (path.EndsWith("/Items/Resume", StringComparison.Ordinal)) return Task.FromResult(Items(1, 1, "resume-"));
            if (path.EndsWith("/Shows/NextUp", StringComparison.Ordinal)) return Task.FromResult(Items(0, 0));
            if (path.EndsWith("/Items", StringComparison.Ordinal)) return Task.FromResult(Items(6, 6));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        await fixture.SelectAsync("a.invalid", "账号甲");
        await fixture.SelectAsync("b.invalid", "账号乙");
        await fixture.SelectAsync("c.invalid", "账号丙");
        fixture.Settings.AggregateMode = true;
        // 关掉轮播，继续观看和媒体库都在首屏。两排宽卡比后面的海报排矮。
        fixture.Settings.Ui.ShowHomeBanner = false;
        var libraries = await SourceLibraries.LoadAsync(fixture.Session, CancellationToken.None);
        Require(libraries.Items.Count == 15, "夹具没有交出三个账号各五个库");

        await WithProbeFrameAsync(async frame =>
        {
            const int widthDip = 1280;
            const int heightDip = 800;
            ResizeProbeClient(widthDip, heightDip);
            var home = NavigateProbeHome(frame, fixture, libraries.Items);
            await UntilAsync(() => home.IsReady && home.HomeRows.Count == 17);
            await LayoutAsync(home);

            var scroller = Get<ScrollView>(home, "Scroller");
            // 旧窗口也有正的布局尺寸。等滚动视口切到这次请求的大小，再记录滚动范围和页眉刷新次数。
            await UntilAsync(() => Math.Abs(scroller.ViewportWidth - widthDip) < 1
                && Math.Abs(scroller.ViewportHeight - heightDip) < 1);
            var repeater = Get<ItemsRepeater>(home, "ShelfRepeater");
            Require(scroller.ScrollableHeight > 0, "主页内容没有超出窗口，夹具不足以验证滚到底");
            Require(Enumerable.Range(0, home.HomeRows.Count).All(index => repeater.TryGetElement(index) is not null),
                "主页竖向货架的排没有全部实现，后面的「最近添加」滚不到也长不出来");

            var last = home.HomeRows.Count - 1;
            var strips = Enumerable.Range(0, last + 1).Select(index =>
                HomeFoldMotion.Find<ShelfStrip>(repeater.TryGetElement(index))!).ToArray();
            var prepared = 0;
            var cleared = 0;
            foreach (var strip in strips)
            {
                var cards = Get<ItemsRepeater>(strip, "Repeater");
                cards.ElementPrepared += (_, _) => prepared++;
                cards.ElementClearing += (_, _) => cleared++;
            }
            var samples = new List<object>();
            var gaps = new List<string>();
            var lastRow = new HashSet<Shimmer>();
            var bottom = strips[last];
            var height = scroller.ScrollableHeight;
            var viewportWidth = scroller.ViewportWidth;
            var viewportHeight = scroller.ViewportHeight;
            var headerUpdates = 0;
            var firstPass = 0;
            int repeatPrepared;
            fixture.Actions.HomeHeaderChanged = () => headerUpdates++;
            var layouts = home.ForcedLayouts;
            // 让慢图停在可验证的等待状态，在滚动到位时就读控件，不能用截图前的停顿掩盖空白。
            try
            {
                HomeMotion.Enter(home, repeater, home.HomeRows.Count);
                foreach (var fraction in new[] { 1d, 0.75, 0.5, 0.25, 0, 0.25, 0.5, 0.75, 1, 0 })
                {
                    var started = Stopwatch.GetTimestamp();
                    await ScrollProbeAsync(scroller, fraction * height);
                    await WaitForDiagnosticsFrameAsync();
                    var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    if (fraction == 1)
                        Require(Math.Abs(scroller.VerticalOffset - scroller.ScrollableHeight) < 1,
                            $"目标落后于当前页底：{scroller.VerticalOffset}/{scroller.ScrollableHeight}");
                    var visible = 0;
                    var pending = 0;
                    foreach (var strip in strips)
                    {
                        var y = strip.TransformToVisual(scroller).TransformPoint(default).Y;
                        if (y < -strip.ActualHeight / 2 || y > scroller.ViewportHeight - strip.ActualHeight / 2) continue;
                        var count = 0;
                        strip.ForEachRealizedCard(card =>
                        {
                            if (VisibleArea(card, home) <= 0) return;
                            count++;
                            if (card.Card?.Item.Id?.Contains("-latest-", StringComparison.Ordinal) != true) return;
                            var shimmer = Descendants(card).OfType<Shimmer>().Single();
                            var visual = ElementCompositionPreview.GetElementChildVisual(shimmer);
                            if (fraction == 1 && ReferenceEquals(strip, bottom) && shimmer.IsActive && VisibleArea(shimmer, home) > 0)
                                lastRow.Add(shimmer);
                            if (shimmer.IsActive && VisibleArea(shimmer, home) > 0 && (HomeMotion.DecorativeAnimationsEnabled
                                ? visual is SpriteVisual { Size.X: > 0, Size.Y: > 0 } : visual is null)) pending++;
                            else gaps.Add($"{fraction} 等图时缺少流光占位，等待 {card.Card.ImagePending}，有图 {card.Card.Poster is not null}，"
                                + $"激活 {shimmer.IsActive}，加载 {shimmer.IsLoaded}，面积 {VisibleArea(shimmer, home):0}，视觉 {visual is not null}");
                        });
                        // 1280 宽至少能显示四张。只量过首卡的货架不能算已恢复。
                        if (count < Math.Min(4, Get<ItemsRepeater>(strip, "Repeater").ItemsSourceView.Count))
                            gaps.Add($"{fraction} 可见货架只显示了 {count} 张卡片");
                        visible += count;
                    }
                    if (visible == 0 || (fraction == 1 && pending == 0)) gaps.Add($"{fraction} 可见卡片或末排占位为空");
                    samples.Add(new { fraction, visible, pending, prepared, cleared, elapsedMs });
                    if (samples.Count == 5) firstPass = prepared;
                }
                repeatPrepared = prepared - firstPass;
                // 末排先在视口里真实显示，返回顶端后区分离屏与已回收。两种情形均不得残留子视觉。
                var offscreen = lastRow.Where(shimmer => shimmer.XamlRoot is null || VisibleArea(shimmer, home) == 0).ToArray();
                var retained = offscreen.Count(shimmer => shimmer.XamlRoot is not null && shimmer.IsActive);
                var stillRunning = offscreen.Count(shimmer => ElementCompositionPreview.GetElementChildVisual(shimmer) is not null);
                if (offscreen.Length == 0 || stillRunning != 0)
                    gaps.Add($"回顶后末排离屏或回收 {offscreen.Length} 张，仍有流光 {stillRunning} 张");
                await WritePerformanceEvidenceAsync("aggregate-home-scroll.json", new
                {
                    viewportWidth,
                    viewportHeight,
                    samples,
                    gaps,
                    repeatPrepared,
                    headerUpdates,
                    forcedLayouts = home.ForcedLayouts - layouts,
                    HomeMotion.AnimationsEnabled,
                    HomeMotion.DecorativeAnimationsEnabled,
                    offscreen = offscreen.Length,
                    retained,
                    stillRunning
                });
                await ScrollProbeAsync(scroller, height);
                Require(VisibleArea(bottom, home) > 0, "最后一排货架滚到底后仍不在屏上");
                await SaveProbeScreenAsync("aggregate-home-rows-waiting-screen.png");
            }
            finally { postersReady.TrySetResult(true); }
            bool VisiblePostersReady(ShelfStrip strip)
            {
                var total = 0;
                var ready = 0;
                strip.ForEachRealizedCard(card =>
                {
                    if (VisibleArea(card, home) <= 0) return;
                    total++;
                    if (card.ConnectedPoster.Source is not null && !Descendants(card).OfType<Shimmer>().Single().IsActive) ready++;
                });
                return total >= 4 && ready == total;
            }
            await UntilAsync(() => VisiblePostersReady(bottom));
            await SaveProbeScreenAsync("aggregate-home-rows-bottom-screen.png");
            bottom.JumpTo(12);
            var bottomCards = Get<ItemsRepeater>(bottom, "Repeater");
            await UntilAsync(() => bottom.Offset > 0 && bottomCards.TryGetElement(12) is FrameworkElement target
                && VisibleArea(target, home) > 0 && VisiblePostersReady(bottom));
            bottom.JumpTo(0);
            await UntilAsync(() => bottom.Offset < 1 && VisiblePostersReady(bottom));
            await ScrollProbeAsync(scroller, 0);
            await WaitForDiagnosticsFrameAsync();
            // 三个账号各有一张同 ID 的继续观看卡。按来源区分，避免重复卡片掩盖遗漏。
            CheckReturnedShelf(HomeLayout.Resume, 3);
            CheckReturnedShelf(HomeLayout.Libraries, 4);
            await SaveProbeScreenAsync("aggregate-home-rows-return-screen.png");
            Require(gaps.Count == 0, string.Join("；", gaps.Take(5)));
            Require(repeatPrepared <= strips.Length, "反向纵滚反复重建已经显示过的整排卡片");
            Require(headerUpdates == 0, $"主页滚动重复刷新固定页眉 {headerUpdates} 次");
            Require(fixture.Actions.Plays == 0, "货架滚动探针意外请求播放");

            void CheckReturnedShelf(string key, int minimum)
            {
                var shelf = home.HomeRows.OfType<CardShelf>().Single(row => row.HomeKey == key);
                var strip = strips[home.HomeRows.IndexOf(shelf)];
                Require(ReferenceEquals(strip.ItemsSource, shelf.Cards) && VisibleArea(strip, home) > 0,
                    $"反向滚动后{shelf.Title}没有恢复原横排");
                var visible = new HashSet<string>(StringComparer.Ordinal);
                strip.ForEachRealizedCard(card =>
                {
                    if (VisibleArea(card, home) > 0 && card.Card is { } item && shelf.Cards.Contains(item))
                        visible.Add(item.Item.IdentityKey);
                });
                Require(visible.Count >= minimum, $"反向滚动后{shelf.Title}只有 {visible.Count} 张不同的可见卡片，至少需要 {minimum} 张");
            }
        }, restoreWindow: true);
    }
}
