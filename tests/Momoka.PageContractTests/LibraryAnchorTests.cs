using System.Reflection;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static class LibraryAnchorTests
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static int Run()
    {
        var cases = new (string Name, Action Run)[]
        {
            ("empty-after-window-change-clears-page-owner", EmptyWindow),
            ("empty-recovery-does-not-cancel-new-anchor-owner", EmptyThenNewOwner),
            ("query-replacement-clears-only-old-owner", QueryReplacement),
            ("new-request-zero-offset-does-not-reuse-old-scroll", ZeroOffset),
            ("already-at-target-zero-offset-skips-forced-layout", AlreadyAtTargetSkipsLayout),
            ("scroll-restoration-still-measures-unsettled-and-nonzero-positions", RestorePositions),
            ("reused-detached-wall-still-measures-on-return", ReusedWall),
            ("view-change-coalesces-before-paging-at-live-edge", PagingAtLiveEdge),
            ("short-window-does-not-prepend-while-scrolling-down", ShortWindowDirection),
            ("stale-view-changes-cannot-page-after-replacement", StalePaging),
            ("new-query-scroll-survives-pending-old-callback", ReplacedPaging),
            ("resize-during-prepend-restores-original-item-only-on-new-layout", ResizeDuringPrepend),
            ("wall-anchors-left-without-overwriting-scroll", WallAnchor),
            ("layout-unload-invalidates-queued-scroll-correction", LayoutUnload),
            ("restore-keeps-requested-anchor-until-scrolling-settles", KeepRequestedAnchor)
        };
        var failures = 0;
        foreach (var (name, run) in cases)
        {
            var fixture = new CardImageFixture(artwork: false);
            try { _images = fixture.Images; _scope = fixture.Scope; run(); Console.WriteLine("PASS " + name); }
            catch (Exception error) { failures++; Console.WriteLine("FAIL " + name + ": " + error.Message); }
            finally { CardImageContext.Run(() => fixture.DisposeAsync().AsTask()); }
        }
        Console.WriteLine($"TOTAL {cases.Length}; PASS {cases.Length - failures}; FAIL {failures}; SKIP 0");
        return failures == 0 ? 0 : 1;
    }

    private static Momoka.Emby.EmbyImageStore? _images;
    private static Momoka.Emby.EmbySessionScope? _scope;

    internal static void RegisterPaging()
    {
        TestHarness.Test("媒体库换视图只在缺少落点时有界补滚，换项和交还焦点后重新核对连续两帧", () =>
        {
            var state = new ViewSwitchAnchor();
            for (var frame = 1; frame <= 24; frame++)
            {
                Assert.True(state.NextFrame());
                Assert.Equal(frame is 1 or 8 or 16, state.ShouldBringIntoView(12));
            }
            Assert.False(state.NextFrame());

            state = new();
            Assert.True(state.NextFrame() && state.ShouldBringIntoView(0));
            Assert.False(state.Settled(0, 3, 60, 720));
            Assert.True(state.Settled(0, 3, 60.5, 720));
            Assert.True(state.ShouldBringIntoView(14));
            Assert.False(state.Settled(13, 10, 60, 720));
            Assert.False(state.Settled(13, 0, 60, 720));
            Assert.True(state.Settled(13, 0, 60, 720));
            state.Invalidate();
            Assert.False(state.Settled(13, 0, 60, 720));
            Assert.False(state.Settled(13, 0, 61, 720));
            Assert.False(state.Settled(10, 80, 719, 720));
            Assert.True(state.Settled(10, 80, 719, 720));
        });
        TestHarness.Test("媒体库换视图在第八帧已经接近落点时不重复定位，回收后失效", () =>
        {
            var state = new ViewSwitchAnchor();
            Assert.True(state.NextFrame() && state.ShouldBringIntoView(7));
            for (var frame = 2; frame <= 7; frame++) Assert.True(state.NextFrame());
            Assert.False(state.Settled(7, 3, 200, 700));
            Assert.True(state.NextFrame());
            Assert.False(state.ShouldBringIntoView(7));
            Assert.True(state.Settled(7, 3, 200, 700));
            Assert.False(state.Settled(5, 3, 200, 700));
            Assert.False(state.Settled(7, 3, 200, 700));
        });
        TestHarness.Test("媒体库：换视图按身份找回移位条目，移除后就近落在有效行", () => CardImageContext.Run(async () =>
        {
            await using var fixture = new CardImageFixture(artwork: false);
            var page = new LibraryPage();
            var cards = page.ViewModel.Cards;
            var first = fixture.Card;
            CardItem Other(string id) => new(fixture.Scope.Bind(new Momoka.Emby.EmbyItem
            {
                Id = id,
                Name = id,
                Type = Momoka.Emby.EmbyItemType.Movie
            }), fixture.Images, 170);
            cards.Add(first);
            page.CardWall.Children.Add(new PosterCard { Card = first, Y = -180 });
            var anchor = typeof(LibraryPage).GetMethod("ReadScrollAnchor", Members)!.Invoke(page, [false, true]);
            Assert.True(anchor is not null);
            Assert.Equal(0d, (double)anchor!.GetType().GetProperty("Y")!.GetValue(anchor)!);
            var resolve = typeof(LibraryPage).GetMethod("ResolveAnchorIndex", Members)!;
            int Index() => (int)resolve.Invoke(page, [anchor])!;

            Assert.Equal(0, Index());
            cards.Insert(0, Other("before"));
            cards.Add(Other("after"));
            Assert.Equal(1, Index());
            cards[1] = Other(first.Item.Id);
            Assert.Equal(1, Index());
            cards.RemoveAt(1);
            Assert.Equal(0, Index());
            page.ViewModel.WindowStart -= 20;
            Assert.Equal(1, Index());
            page.ViewModel.WindowStart += 40;
            Assert.Equal(0, Index());
            cards.Clear();
            Assert.Equal(-1, Index());
        }));
        TestHarness.Test("媒体库：卡片墙延迟创建滚动器后恢复位置并可继续翻页", () =>
        {
            var page = new LibraryPage();
            page.UnloadWall();
            typeof(LibraryPage).GetField("_pendingScroll", Members)!.SetValue(page, 360d);
            page.LoadWall();
            var scroll = new ScrollView { ViewportHeight = 100, ExtentHeight = 500 };
            page.CardWall.ScrollView = scroll;
            page.DispatcherQueue.Drain();
            scroll.RaiseViewChanged();
            page.DispatcherQueue.Drain();
            Assert.Equal(1, page.ViewModel.Next);
            Assert.Equal(360d, scroll.VerticalOffset);
            page.UnloadWall();
            Assert.Equal(0, page.CardWall.Listeners);
        });
        TestHarness.Test("媒体库：滚动器出现后立即离页，排队的恢复不得写回旧控件", () =>
        {
            var page = new LibraryPage();
            page.UnloadWall();
            page.LoadWall();
            typeof(LibraryPage).GetField("_pendingScroll", Members)!.SetValue(page, 360d);
            var old = new Microsoft.UI.Xaml.Controls.ScrollView();
            page.CardWall.ScrollView = old;
            page.UnloadWall();
            page.DispatcherQueue.Drain();
            Assert.Equal(0d, old.VerticalOffset);
            Assert.Equal(0, page.CardWall.Listeners);
            var current = new Microsoft.UI.Xaml.Controls.ScrollView();
            page.CardWall.ScrollView = current;
            page.LoadWall();
            Assert.Equal(360d, current.VerticalOffset);
            page.UnloadWall();
        });
        TestHarness.Test("媒体库：换模板解除旧分页订阅，卸载与重入不会丢失或重复翻页", () =>
        {
            var page = new LibraryPage();
            page.UnloadWall();
            var first = new ScrollView { VerticalOffset = 390, ViewportHeight = 100, ExtentHeight = 500 };
            page.CardWall.ScrollView = first;
            page.LoadWall();
            page.LoadWall();
            first.RaiseViewChanged();
            page.DispatcherQueue.Drain();
            Assert.Equal(1, page.ViewModel.Next);
            first.RaiseViewChanged();
            Assert.Equal(1, page.DispatcherQueue.Pending.Count);
            page.CardWall.ScrollView = null;
            first.RaiseViewChanged();
            page.DispatcherQueue.Drain();
            Assert.Equal(1, page.ViewModel.Next);
            var next = new Microsoft.UI.Xaml.Controls.ScrollView();
            page.ViewModel.HasPrevious = true;
            page.CardWall.ScrollView = next;
            next.RaiseViewChanged();
            page.DispatcherQueue.Drain();
            Assert.Equal(1, page.ViewModel.Previous);
            page.UnloadWall();
            page.UnloadWall();
            next.RaiseViewChanged();
            page.DispatcherQueue.Drain();
            page.CardWall.ScrollView = first;
            first.RaiseViewChanged();
            page.DispatcherQueue.Drain();
            Assert.Equal(1, page.ViewModel.Previous);
            Assert.Equal(1, page.ViewModel.Next);
            page.LoadWall();
            first.RaiseViewChanged();
            page.DispatcherQueue.Drain();
            Assert.Equal(2, page.ViewModel.Next);
            page.UnloadWall();
        });
    }

    private static void EmptyWindow()
    {
        var page = Page("old");
        Call(page, "BeforeWindowChange");
        Check(Get<bool>(page, "_restoringAnchor"), "WindowChanging must own a pending restore");
        page.ViewModel.Cards.Clear();
        page.CardWall.Children.Clear();
        page.ViewModel.Request.AnchorIdentityKey = null;
        Call(page, "AfterWindowChange");
        Check(!Get<bool>(page, "_restoringAnchor"), "empty window must release page restore flag");
        Check(Get<object?>(page, "_pendingAnchor") is null, "empty window must release page pending anchor");
        Check(Get<int>(page, "_anchorAttempts") == 0, "empty window must reset attempts");

        Add(page, "new");
        Check(!Get<bool>(page, "_restoringAnchor") && Get<object?>(page, "_pendingAnchor") is null,
            "later rows must remain eligible for ordinary paging");
        Call(page, "BeforeWindowChange");
        Call(page, "AfterWindowChange");
        page.DispatcherQueue.Drain();
        Check(!Get<bool>(page, "_restoringAnchor") && page.CardWall.BringCalls > 0,
            "nonempty follow-up anchor should restore and release normally");
    }

    private static void EmptyThenNewOwner()
    {
        var page = Page("old");
        Call(page, "BeforeWindowChange");
        Call(page, "RestorePendingAnchor");
        var oldVersion = Get<int>(page, "_anchorVersion");
        Check(page.DispatcherQueue.Pending.Count > 0, "old completion must be queued");
        page.ViewModel.Cards.Clear();
        page.CardWall.Children.Clear();
        Call(page, "AfterWindowChange");
        Check(Get<int>(page, "_anchorVersion") > oldVersion, "empty release must invalidate queued old callbacks");
        Add(page, "new");
        Call(page, "BeforeWindowChange");
        Call(page, "RestorePendingAnchor");
        var newVersion = Get<int>(page, "_anchorVersion");
        page.DispatcherQueue.Pending.Dequeue()();
        Check(Get<bool>(page, "_restoringAnchor") && Get<int>(page, "_anchorVersion") == newVersion,
            "queued old completion must not release the newer nonempty owner");
        page.DispatcherQueue.Drain();
        Check(!Get<bool>(page, "_restoringAnchor"), "new owner must complete");
    }

    private static void QueryReplacement()
    {
        var page = Page("old");
        Call(page, "BeforeWindowChange");
        Call(page, "RestorePendingAnchor");
        page.ViewModel.ChangeQuery();
        page.DispatcherQueue.Drain();
        Check(!Get<bool>(page, "_restoringAnchor") && Get<object?>(page, "_pendingAnchor") is null,
            "old query completion must release only its own state");
    }

    private static void ZeroOffset()
    {
        var page = Page("old");
        var scroll = Get<Microsoft.UI.Xaml.Controls.ScrollView>(page, "_scroll");
        scroll.VerticalOffset = 800;
        typeof(LibraryPage).GetField("_pendingScroll", Members)!.SetValue(page, 0d);
        Call(page, "ApplyPendingScroll");
        Check(scroll.VerticalOffset == 0, "new zero-offset request must return an already-used scroller to its top");
        Check(Get<double?>(page, "_pendingScroll") is null, "the zero-offset request must be consumed");
    }

    private static void AlreadyAtTargetSkipsLayout()
    {
        var page = Page("already-at-top");
        var scroll = Get<Microsoft.UI.Xaml.Controls.ScrollView>(page, "_scroll");
        page.CardWall.ScrollView = scroll;
        typeof(LibraryPage).GetField("_pendingScroll", Members)!.SetValue(page, 0d);
        Call(page, "ApplyPendingScroll");
        Check(page.CardWall.LayoutCalls == 0 && scroll.ScrollCalls == 0, "settled origin must skip synchronous layout and ScrollTo");
        Check(Get<double?>(page, "_pendingScroll") is null, "the already-settled request must be consumed");
        page.CardWall.Children.Clear();
        typeof(LibraryPage).GetField("_resumingWall", Members)!.SetValue(page, true);
        typeof(LibraryPage).GetField("_pendingScroll", Members)!.SetValue(page, 0d);
        typeof(LibraryPage).GetField("_scroll", Members)!.SetValue(page, null);
        Call(page, "ApplyPendingScroll");
        Check(Get<double?>(page, "_pendingScroll") == 0 && page.CardWall.LayoutCalls == 0,
            "a cached wall must wait for its live scroller");
        typeof(LibraryPage).GetField("_scroll", Members)!.SetValue(page, scroll);
        Call(page, "ApplyPendingScroll");
        Check(page.CardWall.LayoutCalls == 1 && scroll.ScrollCalls == 1 && page.CardWall.BringCalls == 1,
            "zero offset alone cannot prove that a detached first card is visible");
    }

    private static void RestorePositions()
    {
        foreach (var (x, y, target, moving) in new[] { (5d, 0d, 0d, false), (0d, 0.5d, 0d, false), (0d, 0d, 0d, true), (0d, 60d, 60d, false) })
        {
            var page = Page("restore");
            var scroll = Get<ScrollView>(page, "_scroll");
            page.CardWall.ScrollView = scroll;
            scroll.HorizontalOffset = x;
            scroll.VerticalOffset = y;
            if (moving) scroll.State = ScrollingInteractionState.Inertia;
            typeof(LibraryPage).GetField("_pendingScroll", Members)!.SetValue(page, target);
            Call(page, "ApplyPendingScroll");
            Check(page.CardWall.LayoutCalls == 1 && scroll.ScrollCalls == 1, "unsettled or nonzero restore lost its measured scroll");
            Check(scroll.HorizontalOffset == 0 && scroll.VerticalOffset == target, "wrong restored position");
        }
    }

    private static void ReusedWall()
    {
        var page = Page("reuse");
        var scroll = Get<ScrollView>(page, "_scroll");
        page.CardWall.ScrollView = scroll;
        typeof(LibraryPage).GetField("_scroll", Members)!.SetValue(page, null);
        typeof(LibraryPage).GetField("_pendingScroll", Members)!.SetValue(page, 0d);
        Call(page, "ApplyPendingScroll");
        Check(page.CardWall.LayoutCalls == 1 && scroll.ScrollCalls == 1, "detached cached scroller is not a settled live origin");
    }

    private static void PagingAtLiveEdge()
    {
        var page = Page("scroll");
        var scroll = Get<ScrollView>(page, "_scroll");
        page.ScrollChanged();
        scroll.VerticalOffset = 950;
        page.ScrollChanged();
        page.ScrollChanged();
        Check(page.DispatcherQueue.Pending.Count == 1 && page.ViewModel.Previous == 0 && page.ViewModel.Next == 0,
            "layout notifications should not mutate the wall or duplicate callbacks");
        page.DispatcherQueue.Drain();
        Check(page.ViewModel.Previous == 0 && page.ViewModel.Next == 1, "must use final viewport direction once");
        scroll.VerticalOffset = 0;
        page.ScrollChanged();
        page.DispatcherQueue.Drain();
        Check(page.ViewModel.Previous == 1, "subsequent scrolling must still load the previous page");
    }

    private static void ShortWindowDirection()
    {
        var page = Page("short");
        var scroll = Get<ScrollView>(page, "_scroll");
        scroll.ViewportHeight = 668;
        scroll.VerticalOffset = 654;
        page.ScrollChanged();
        page.DispatcherQueue.Drain();
        Check(page.ViewModel.Previous == 0 && page.ViewModel.Next == 1,
            "moving down near both edges must extend the bottom, not prepend above the target");
        scroll.VerticalOffset = 630;
        page.ScrollChanged();
        page.DispatcherQueue.Drain();
        Check(page.ViewModel.Previous == 1 && page.ViewModel.Next == 1, "reversing toward the top must prepend");
    }

    private static void StalePaging()
    {
        foreach (var change in new Action<LibraryPage>[]
        {
            page => page.ViewModel.ChangeQuery(),
            page => typeof(LibraryPage).GetField("_navigation", Members)!.SetValue(page, 2),
            page => typeof(LibraryPage).GetField("_scroll", Members)!.SetValue(page, new ScrollView()),
            page => typeof(LibraryPage).GetField("_released", Members)!.SetValue(page, true),
            page => typeof(LibraryPage).GetField("_removingCard", Members)!.SetValue(page, true),
            page => Call(page, "BeforeWindowChange"),
            page => Get<ScrollView>(page, "_scroll").ViewportHeight = 0,
            page => Get<ScrollView>(page, "_scroll").VerticalOffset = 1700
        })
        {
            var page = Page("cancel");
            page.ScrollChanged();
            change(page);
            page.DispatcherQueue.Drain();
            Check(page.ViewModel.Previous + page.ViewModel.Next == 0, "stale or unmeasured viewport requested a page");
        }
    }

    private static void ReplacedPaging()
    {
        var page = Page("new");
        page.ScrollChanged();
        page.ViewModel.ChangeQuery();
        page.ScrollChanged();
        page.DispatcherQueue.Drain();
        Check(page.ViewModel.Previous == 1, "only the current query may load a page");
    }

    private static void ResizeDuringPrepend()
    {
        var page = Page("saved");
        Call(page, "BeforeWindowChange");
        Call(page, "AfterWindowChange");
        var saved = Get<object>(page, "_pendingAnchor");
        var scroll = Get<ScrollView>(page, "_scroll");
        ((PosterCard)page.CardWall.Children[0]).Y = 40;
        Check(ReferenceEquals(saved, Call(page, "AnchorForColumnChange")), "column change discarded the pending item or recaptured its temporary Y");
        Call(page, "ApplyPendingScroll");
        page.DispatcherQueue.Drain();
        Check(scroll.ScrollCalls == 1 && scroll.VerticalOffset == 57 && page.CardWall.BringCalls == 2,
            "only the latest layout may restore the original -17 DIP offset");
        Check(!Get<bool>(page, "_restoringAnchor") && Get<object?>(page, "_pendingAnchor") is null, "resize left paging blocked");
        Check(Call(page, "AnchorForColumnChange") is not null, "settled resize must read the current item");
    }

    private static void WallAnchor()
    {
        var page = Page("old");
        page.ViewModel.WindowStart = 0;
        var first = new Microsoft.UI.Xaml.Controls.ScrollView { VerticalOffset = 120 };
        page.CardWall.ScrollView = first;
        page.LoadWall();
        Check(first.HorizontalAnchorRatio == 0 && first.VerticalOffset == 120, "卡片墙未从行首选锚点或改写了滚动位置");
        Check(Get<double>(page, "_lastPagingOffset") == 120, "挂载时必须同时保留翻页方向的起始位置");
        first.VerticalOffset = 65;
        page.LoadWall();
        page.ViewModel.ChangeQuery();
        page.DispatcherQueue.Drain();
        Check(first.VerticalOffset == 65 && Get<double?>(page, "_pendingScroll") is null, "不能覆盖后续用户滚动");

        var next = new Microsoft.UI.Xaml.Controls.ScrollView();
        page.CardWall.ScrollView = next;
        Check(next.HorizontalAnchorRatio == 0 && next.VerticalOffset == 0, "新模板必须沿用行首锚定并保持页首");
        page.UnloadWall();
        var detached = new Microsoft.UI.Xaml.Controls.ScrollView();
        page.CardWall.ScrollView = detached;
        page.DispatcherQueue.Drain();
        Check(double.IsNaN(detached.HorizontalAnchorRatio), "离页后不得修改新滚动器");
    }

    private static void LayoutUnload()
    {
        var page = Page("old");
        Call(page, "BeforeWindowChange");
        Call(page, "RestorePendingAnchor");
        var scroll = Get<Microsoft.UI.Xaml.Controls.ScrollView>(page, "_scroll");
        scroll.VerticalOffset = 100;
        page.CardWall.LayoutAction = () => typeof(LibraryPage).GetField("_scroll", Members)!.SetValue(page, null);
        page.DispatcherQueue.Drain();
        Check(scroll.VerticalOffset == 100, "layout-unloaded scroller must not receive queued correction");
        Check(Get<object?>(page, "_pendingAnchor") is not null, "new Loaded must retain the requested anchor");
    }

    private static void KeepRequestedAnchor()
    {
        var page = Page("old");
        Call(page, "BeforeWindowChange");
        var y = page.ViewModel.Request.AnchorY;
        Call(page, "RestorePendingAnchor");
        ((PosterCard)page.CardWall.Children[0]).Y = 0;
        page.DispatcherQueue.Drain();
        Check(page.ViewModel.Request.AnchorY == y,
            "a dispatcher callback is not scroll completion and must not overwrite the saved anchor with an intermediate position");
    }

    private static LibraryPage Page(string identity)
    {
        var page = new LibraryPage();
        Add(page, identity);
        return page;
    }
    private static void Add(LibraryPage page, string identity)
    {
        var card = new CardItem(_scope!.Bind(new Momoka.Emby.EmbyItem { Id = identity, Name = identity, Type = Momoka.Emby.EmbyItemType.Movie }), _images!, 170);
        page.ViewModel.Cards.Add(card);
        page.CardWall.Children.Add(new PosterCard { Card = card, Y = -17 });
    }
    private static object? Call(LibraryPage page, string method) => typeof(LibraryPage).GetMethod(method, Members)!.Invoke(page, null);
    private static T Get<T>(LibraryPage page, string name) => (T)typeof(LibraryPage).GetField(name, Members)!.GetValue(page)!;
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
