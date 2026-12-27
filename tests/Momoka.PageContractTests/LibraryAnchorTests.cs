using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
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
            ("queued-layout-leaves-new-visit-intact-before-scroll-attachment", QueuedLayoutNewVisit),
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
            ("layout-clear-cancels-card-return-and-releases-paging", () => ChangeDuringLayout(ClearWall)),
            ("layout-clear-never-brings-an-empty-ordinary-wall", () => ChangeDuringLayout(ClearWall, returning: false)),
            ("layout-remove-opened-tail-brings-nearest-without-focus", () => ChangeDuringLayout(RemoveTail, bring: 0)),
            ("layout-move-follows-opened-identity", () => ChangeDuringLayout(MoveOpened, focus: 0)),
            ("layout-move-brings-current-ordinary-index-once", () => ChangeDuringLayout(MoveOpened, returning: false, bring: 0)),
            ("layout-query-change-discards-focus-and-releases-paging", () => ChangeDuringLayout((page, _) => page.ViewModel.ChangeQuery())),
            ("layout-replacement-keeps-new-render-owner", () => ChangeDuringLayout(ReplaceOwner, focus: 0)),
            ("layout-replacement-keeps-new-navigation-waiting-for-load", () => ChangeDuringLayout(ReplaceNavigation, focus: 0, deferred: true)),
            ("restore-keeps-requested-anchor-until-scrolling-settles", KeepRequestedAnchor),
            ("return-retains-requested-card-during-background-refresh", ReturnDuringRefresh),
            ("return-reconnects-to-new-scroller-in-same-query", () => ReturnAfterDetach(changeQuery: false)),
            ("return-drops-stale-card-after-query-change-while-unloaded", () => ReturnAfterDetach(changeQuery: true)),
            ("return-drops-stale-card-after-query-change-during-template-replacement", () => ReturnAfterDetach(changeQuery: true, template: true)),
            ("return-to-opened-card-after-reflow-and-recycling", ReflowReturn),
            ("return-reissues-lost-bring-after-grid-reflow", ReflowLostBring),
            ("return-coalesces-template-and-cache-requests", ReflowBeforeRender),
            ("return-keeps-the-new-owner-when-replaced-inside-rendering", ReflowDuringRender),
            ("return-realizes-an-entire-row-before-focusing-a-nonleading-card", ReflowEntireRow),
            ("return-ignores-out-of-range-and-stale-render-positions", ReflowOutOfRange),
            ("return-cannot-steal-keyboard-after-pointer-focus-change-or-removal", ReturnFocusGuards),
            ("return-restores-when-focus-stays-empty", () => InitiallyEmptyFocus(move: false)),
            ("return-keeps-user-focus-acquired-after-empty-start", () => InitiallyEmptyFocus(move: true)),
            ("return-keeps-user-focus-across-wall-reload", () => InitiallyEmptyFocus(move: true, reload: true)),
            ("opening-rejects-recycled-container-at-same-index", CaptureRecycledContainer),
            ("return-releases-frame-listener-after-replacement-unload-or-timeout", ReturnLifetime)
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
        TestHarness.Test("媒体库：本次键盘打开的可见卡片向同一条目的详情交接一次焦点", () =>
        {
            var state = new LibraryCardReturn();
            var items = new ItemsRepeater();
            var scroll = new ScrollView();
            var row = new ItemContainer();
            items.Items.Add(3, row);
            foreach (var mode in new[] { "loaded", "deferred", "pointer", "programmatic", "unfocused", "offscreen", "other", "folder" })
            {
                row.FocusState = mode switch
                {
                    "pointer" => FocusState.Pointer,
                    "programmatic" => FocusState.Programmatic,
                    "unfocused" => FocusState.Unfocused,
                    _ => FocusState.Keyboard
                };
                row.Y = mode == "offscreen" ? scroll.ViewportHeight : 110;
                var frame = new Frame();
                var detail = new DetailPage
                {
                    NavigationRequest = new Momoka.Shell.Presentation.DetailRequest(new() { Id = mode == "other" ? "other" : "opened" }),
                    IsLoaded = mode == "loaded"
                };
                var initial = FocusManager.Current = new Button();
                var calls = 0;
                state.Open(frame, LibraryCardReturn.Capture("opened", 3, items, scroll), () =>
                {
                    calls++;
                    frame.Navigate(mode == "folder" ? new object() : detail);
                });
                Assert.Equal(1, calls);
                Assert.Equal(mode == "loaded" ? 1 : 0, detail.FocusCount);
                Assert.Equal(mode == "deferred" ? 1 : 0, detail.Listeners);
                detail.Load();
                detail.Load();
                var shouldFocus = mode is "loaded" or "deferred";
                Assert.Equal(shouldFocus ? 1 : 0, detail.FocusCount);
                Assert.True(ReferenceEquals(FocusManager.Current, shouldFocus ? detail : initial));
                Assert.Equal(0, frame.Listeners + detail.Listeners);
            }
        });
        TestHarness.Test("媒体库：等待详情上树时移焦、切页、复用、换根或卸载，不让晚到的加载抢焦点", () =>
        {
            foreach (var mode in new[] { "moved", "navigate", "reuse", "root", "unload" })
            {
                var frame = new Frame();
                var detail = new DetailPage { NavigationRequest = new Momoka.Shell.Presentation.DetailRequest(new() { Id = "opened" }) };
                FocusManager.Current = new Button();
                new LibraryCardReturn().Open(frame, ("opened", 3, 110, true), () => frame.Navigate(detail));
                Assert.Equal(1, detail.Listeners);
                if (mode == "moved") FocusManager.Current = new Button();
                if (mode == "navigate") frame.Navigate(new object());
                if (mode == "reuse") detail.NavigationRequest = new Momoka.Shell.Presentation.DetailRequest(new() { Id = "opened" });
                if (mode == "root") frame.XamlRoot = new object();
                if (mode == "unload") frame.Unload();
                if (mode is "navigate" or "unload") Assert.Equal(0, frame.Listeners + detail.Listeners);
                var user = FocusManager.Current;
                detail.Load();
                Assert.True(ReferenceEquals(FocusManager.Current, user));
                Assert.Equal(0, detail.FocusCount + frame.Listeners + detail.Listeners);
            }
        });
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

    private static void QueuedLayoutNewVisit()
    {
        var page = Page("old");
        var view = page.ViewModel;
        var scroll = Get<ScrollView>(page, "_scroll");
        page.CardWall.ScrollView = scroll;
        page.LoadWall();
        try
        {
            Call(page, "BeforeWindowChange");
            Call(page, "AfterWindowChange");
            Check(page.DispatcherQueue.Pending.Count == 1, "未进入普通锚点校正队列");
            page.CardWall.LayoutAction = () =>
            {
                page.CardWall.LayoutAction = null;
                page.UnloadWall();
                typeof(LibraryPage).GetField("_navigation", Members)!.SetValue(page, 2);
                view.ChangeQuery();
                Add(page, "next");
                view.CaptureAnchor(1, -37, view.GridColumns);
                typeof(LibraryPage).GetField("_pendingAnchor", Members)!.SetValue(page, Call(page, "SavedScrollAnchor"));
                Call(page, "ApplyPendingScroll");
            };
            page.DispatcherQueue.Drain();
            Check(scroll.ScrollCalls == 0 && Get<object?>(page, "_pendingAnchor") is not null,
                "排队布局清掉了等待挂接的新访问，或改写了旧滚动器");
            var next = page.CardWall.ScrollView = new ScrollView();
            page.LoadWall();
            page.DispatcherQueue.Drain();
            Check(page.CardWall.LastBringIndex == 1 && next.VerticalOffset == 20 && scroll.ScrollCalls == 0,
                "新访问未以新滚动器和新偏移落位");
            next.VerticalOffset = 950;
            page.ScrollChanged();
            page.DispatcherQueue.Drain();
            Check(view.Next == 1, "新访问落位后仍在拦截分页");
        }
        finally { page.UnloadWall(); }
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

    private static void ReturnAfterDetach(bool changeQuery, bool template = false)
    {
        var page = Returning(out var items, out var old);
        var wall = page.CardWall;
        var initial = FocusManager.Current;
        try
        {
            CompositionTarget.Render();
            Check(wall.BringCalls == 1 && CompositionTarget.Listeners == 1, "未等到原卡片定位");
            if (template) wall.ScrollView = null;
            else page.UnloadWall();
            Check(CompositionTarget.Listeners == 0, "断开滚动器后仍在监听帧");
            // 新查询仍含同一条目，索引和身份都能匹配，只有原查询的归属能阻断这次恢复。
            if (changeQuery) page.ViewModel.ChangeQuery();
            var row = new ItemContainer { Y = 111.2, DataContext = page.ViewModel.Cards[1] };
            items.Items.Add(1, row);
            var next = new ScrollView();
            wall.ScrollView = next;
            if (!template) page.LoadWall();
            page.DispatcherQueue.Drain();
            CompositionTarget.Render(6);
            Check(ReferenceEquals(FocusManager.Current, changeQuery ? initial : row)
                && row.FocusState == (changeQuery ? FocusState.Unfocused : FocusState.Keyboard),
                "重挂后沿用失效查询的焦点，或丢失有效返回");
            Check(old.ScrollCalls == 0 && next.ScrollCalls == 0 && wall.BringCalls == 1 && CompositionTarget.Listeners == 0
                && !Get<LibraryCardReturn>(page, "_cardReturn").Pending, "断开或重挂后残留滚动、监听或返回目标");
            next.VerticalOffset = 950;
            next.RaiseViewChanged();
            page.DispatcherQueue.Drain();
            Check(page.ViewModel.Next == 1, "当前滚动器仍不能翻页");
        }
        finally { page.UnloadWall(); }
    }

    private static void ReturnDuringRefresh()
    {
        var page = Page("first");
        Add(page, "opened");
        var view = page.ViewModel;
        view.CaptureAnchor(1, 86, view.GridColumns);
        var opened = view.Cards[1].Item.IdentityKey;
        var saved = Call(page, "SavedScrollAnchor");
        typeof(LibraryPage).GetField("_pendingAnchor", Members)!.SetValue(page, saved);
        Call(page, "ApplyPendingScroll");
        // 缓存先展示首行，后台重读能在定位完成前请求保存并替换窗口。
        typeof(LibraryPage).GetMethod("RememberScrollAnchor", Members)!.Invoke(page, [false]);
        Check(view.Request.AnchorIdentityKey == opened && view.Request.AnchorY == 86,
            "后台读取以临时首行覆盖了尚未落定的原卡片");
        Call(page, "BeforeWindowChange");
        Check(ReferenceEquals(saved, Get<object>(page, "_pendingAnchor")) && view.Request.AnchorIdentityKey == opened,
            "窗口换项覆盖了返回目标");
        Call(page, "AfterWindowChange");
        page.DispatcherQueue.Drain();
        Check(!Get<bool>(page, "_restoringAnchor") && Get<object?>(page, "_pendingAnchor") is null,
            "窗口刷新结束后仍在拦截翻页");
        typeof(LibraryPage).GetMethod("RememberScrollAnchor", Members)!.Invoke(page, [false]);
        Check(view.Request.AnchorIdentityKey == view.Cards[0].Item.IdentityKey, "返回完成后不能再记住新位置");
    }

    private static LibraryPage Returning(out ItemsRepeater items, out ScrollView scroll, bool keyboard = true, bool load = true)
    {
        var page = Page("first");
        Add(page, "opened");
        items = new ItemsRepeater();
        page.CardWall.Children.Add(items);
        scroll = Get<ScrollView>(page, "_scroll");
        page.CardWall.ScrollView = scroll;
        var original = new ItemContainer { Y = 111.2, FocusState = keyboard ? FocusState.Keyboard : FocusState.Pointer };
        items.Items.Add(1, original);
        var request = page.ViewModel.Request;
        var identity = page.ViewModel.Cards[1].Item.IdentityKey;
        var opening = LibraryCardReturn.Capture(identity, 1, items, scroll);
        Get<LibraryCardReturn>(page, "_cardReturn").Open(null, opening, () =>
            typeof(LibraryPage).GetMethod("RememberScrollAnchor", Members)!.Invoke(page, [true]));
        Check(request.OpenedCard == (identity, keyboard) && request.AnchorIdentityKey == identity && request.AnchorY == 111.2,
            "离页错误保存了首行卡片或输入方式");
        items.Items.Clear();
        FocusManager.Current = new Button();
        Get<LibraryCardReturn>(page, "_cardReturn").Begin(request.OpenedCard);
        typeof(LibraryPage).GetField("_pendingAnchor", Members)!.SetValue(page, Call(page, "SavedScrollAnchor"));
        if (load) page.LoadWall();
        return page;
    }

    private static void ClearWall(LibraryPage page, ItemsRepeater items)
    {
        page.ViewModel.Cards.Clear();
        items.Items.Clear();
        page.CardWall.Children.Clear();
    }

    private static void RemoveTail(LibraryPage page, ItemsRepeater items)
    {
        page.ViewModel.Cards.RemoveAt(1);
        items.Items.Remove(1);
        page.CardWall.Children.RemoveAt(1);
    }

    private static void MoveOpened(LibraryPage page, ItemsRepeater items)
    {
        var cards = page.ViewModel.Cards;
        var visuals = page.CardWall.Children;
        (cards[0], cards[1]) = (cards[1], cards[0]);
        (visuals[0], visuals[1]) = (visuals[1], visuals[0]);
        (items.Items[0], items.Items[1]) = (items.Items[1], items.Items[0]);
    }

    private static void SetNewTarget(LibraryPage page)
    {
        var view = page.ViewModel;
        view.ChangeQuery();
        view.CaptureAnchor(0, 111.2, view.GridColumns);
        var state = Get<LibraryCardReturn>(page, "_cardReturn");
        state.Begin((view.Cards[0].Item.IdentityKey, true));
        state.ObserveFocus(page.CardWall);
        typeof(LibraryPage).GetField("_pendingAnchor", Members)!.SetValue(page, Call(page, "SavedScrollAnchor"));
    }

    private static void ReplaceOwner(LibraryPage page, ItemsRepeater _)
    {
        SetNewTarget(page);
        Call(page, "ApplyPendingScroll");
    }

    private static void ReplaceNavigation(LibraryPage page, ItemsRepeater _)
    {
        // 新访问已有目标，但滚动器尚未挂接，因此还没递增定位版本。
        page.UnloadWall();
        typeof(LibraryPage).GetField("_navigation", Members)!.SetValue(page, 2);
        SetNewTarget(page);
    }

    private static void ChangeDuringLayout(Action<LibraryPage, ItemsRepeater> change,
        bool returning = true, int? focus = null, int? bring = null, bool deferred = false)
    {
        var page = Returning(out var items, out var scroll, load: false);
        var state = Get<LibraryCardReturn>(page, "_cardReturn");
        if (!returning) state.Begin(null);
        var wall = page.CardWall;
        var initial = FocusManager.Current;
        for (var i = 0; i < 2; i++) items.Items[i] = new ItemContainer { Y = 111.2, DataContext = page.ViewModel.Cards[i] };
        wall.LayoutAction = () =>
        {
            wall.LayoutAction = null;
            change(page, items);
        };
        try
        {
            page.LoadWall();
            if (deferred)
            {
                Check(state.Pending && Get<object?>(page, "_pendingAnchor") is not null, "旧布局清掉了等待上树的新导航目标");
                page.LoadWall();
            }
            page.DispatcherQueue.Drain();
            CompositionTarget.Render(6);
            Check(wall.BringCalls == (bring.HasValue ? 1 : 0) && wall.LastBringIndex == (bring ?? -1),
                $"布局后定位 {wall.BringCalls} 次，末次下标 {wall.LastBringIndex}");
            Check(focus is int index ? ReferenceEquals(FocusManager.Current, items.Items[index]) && items.Items[index].FocusState == FocusState.Keyboard
                : ReferenceEquals(FocusManager.Current, initial), "布局改动后焦点未遵循当前条目或用户输入");
            Check(!state.Pending && CompositionTarget.Listeners == 0 && !Get<bool>(page, "_restoringAnchor")
                && Get<object?>(page, "_pendingAnchor") is null && Get<int>(page, "_anchorAttempts") == 0,
                "布局变化后仍持有旧焦点、监听或翻页状态");
            if (page.ViewModel.Cards.Count == 0) Add(page, "recovered");
            scroll.VerticalOffset = 950;
            page.ScrollChanged();
            page.DispatcherQueue.Drain();
            Check(page.ViewModel.Next == 1 && page.ViewModel.Previous == 0, "定位结束后无法正常翻一页");
        }
        finally { page.UnloadWall(); }
    }

    private static void ReflowReturn()
    {
        var page = Returning(out var items, out var scroll);
        scroll.VerticalOffset = 650;
        CompositionTarget.Render(3);
        var row = new ItemContainer { Y = 284 };
        items.Items.Add(1, row);
        CompositionTarget.Render();
        Check(scroll.VerticalOffset == 650, "尚未确认容器和滚动器位置一致就提交校正");
        CompositionTarget.Render();
        Check(Math.Abs(scroll.VerticalOffset - 822.8) < 0.1 && row.FocusState == FocusState.Unfocused,
            "未按实际新容器位置校正重排列数后的视口，或在滚动完成前交还焦点");
        row.Y = 111.2;
        CompositionTarget.Render(4);
        Check(ReferenceEquals(FocusManager.Current, row) && row.FocusState == FocusState.Keyboard,
            "键盘焦点未落回同一身份的新容器");
        Check(CompositionTarget.Listeners == 0 && !Get<bool>(page, "_restoringAnchor"), "完成后仍持有渲染事件或拦截翻页");
    }

    private static void ReflowLostBring()
    {
        foreach (var moveFocus in new[] { false, true })
        {
            var page = Returning(out var items, out var scroll);
            var wall = page.CardWall;
            // 详情中缩窄五列到三列，旧布局的定位已被合并丢弃。只有再次定位才能实现目标容器。
            CompositionTarget.Render();
            var initial = wall.BringCalls;
            Check(initial == 1 && scroll.VerticalOffset == 0, "未重现首次请求后仍停留首屏");
            var row = new ItemContainer { Y = 111.2 };
            if (moveFocus) FocusManager.Current = new Button();
            var before = FocusManager.Current;
            for (var frame = 0; frame < 26; frame++)
            {
                CompositionTarget.Render();
                if (wall.BringCalls > initial && !items.Items.ContainsKey(1))
                {
                    items.Items[1] = row;
                    scroll.VerticalOffset = 827;
                }
            }
            Check(CompositionTarget.Listeners == 0 && !Get<bool>(page, "_restoringAnchor"), "三列重新定位后仍处于恢复状态");
            if (moveFocus)
                Check(wall.BringCalls == initial && ReferenceEquals(before, FocusManager.Current), "用户移焦后还在补滚或抢焦");
            else
                Check(wall.BringCalls == initial + 1 && ReferenceEquals(FocusManager.Current, row),
                    "跨列重排丢弃首次定位后，仍停留首屏且焦点未回原卡");
        }
    }

    private static void ReflowEntireRow()
    {
        var page = Page("first");
        for (var i = 1; i <= 79; i++) Add(page, $"item{i}");
        var items = new ItemsRepeater();
        page.CardWall.Children.Add(items);
        var scroll = Get<ScrollView>(page, "_scroll");
        page.CardWall.ScrollView = scroll;
        var vm = page.ViewModel;
        vm.CaptureAnchor(79, 111.2, 5);
        var identity = vm.Cards[79].Item.IdentityKey;
        FocusManager.Current = new Button();
        Get<LibraryCardReturn>(page, "_cardReturn").Begin((identity, true));
        typeof(LibraryPage).GetField("_pendingAnchor", Members)!.SetValue(page, Call(page, "SavedScrollAnchor"));
        page.LoadWall();
        CompositionTarget.Render();
        var bring = page.CardWall.LastBringIndex;
        // 复现非行首虚拟化锚点把上一行末卡单独排成一行的错位。四列下末卡 79 对应行首 76。
        for (var i = 76; i <= 79; i++) items.Items[i] = new ItemContainer { Y = 111.2, DataContext = vm.Cards[i] };
        CompositionTarget.Render(6);
        Check(bring == 76 && ReferenceEquals(FocusManager.Current, items.Items[79]) && CompositionTarget.Listeners == 0,
            $"定位索引 {bring}，应以当前列数对应的行首 76 排版并将焦点交还第 79 项");
    }

    private static void ReflowBeforeRender()
    {
        var page = Returning(out var items, out var scroll);
        var wall = page.CardWall;
        Call(page, "ApplyPendingScroll");
        Call(page, "BeforeWindowChange");
        Call(page, "AfterWindowChange");
        CompositionTarget.Render(3);
        var initial = wall.BringCalls;
        var row = new ItemContainer { Y = 7000 };
        items.Items[1] = row;
        CompositionTarget.Render(3);
        var stale = scroll.ScrollCalls;
        row.Y = 111.2;
        scroll.VerticalOffset = 640;
        CompositionTarget.Render(6);
        Check(initial == 1 && stale == 0, $"同一帧重复定位 {initial} 次，离屏容器校正 {stale} 次");
        Check(ReferenceEquals(FocusManager.Current, row) && CompositionTarget.Listeners == 0, "合并后没有在新容器上完成恢复");
    }

    private static void ReflowDuringRender()
    {
        // 先注册的监听器在同一帧重排，原监听器仍在本轮事件的调用列表里。
        LibraryPage? page = null;
        void Reflow(object? sender, object args)
        {
            CompositionTarget.Rendering -= Reflow;
            Call(page!, "ApplyPendingScroll");
        }
        CompositionTarget.Rendering += Reflow;
        try
        {
            page = Returning(out var items, out var scroll);
            var row = new ItemContainer { Y = 111.2 };
            items.Items.Add(1, row);
            CompositionTarget.Render(6);
            Check(ReferenceEquals(FocusManager.Current, row) && CompositionTarget.Listeners == 0,
                "本帧旧回调取消了新的海报定位或残留渲染监听");
            scroll.ViewportHeight = 100;
            scroll.ExtentHeight = 500;
            scroll.VerticalOffset = 390;
            page.ScrollChanged();
            page.DispatcherQueue.Drain();
            Check(page.ViewModel.Next == 1, "返回定位落定后仍拦截翻页");
        }
        finally
        {
            CompositionTarget.Rendering -= Reflow;
            page?.UnloadWall();
        }
    }

    private static void ReflowOutOfRange()
    {
        var page = Returning(out var items, out var scroll);
        // 重放匿名实屏 1280 宽时合成偏移大于新范围，以及校正后的视觉 Y 晚于滚动器更新。
        scroll.ViewportHeight = 604;
        scroll.ExtentHeight = 8376;
        scroll.VerticalOffset = 15209.5;
        var row = new ItemContainer { Y = 284 };
        items.Items[1] = row;
        CompositionTarget.Render(3);
        var invalid = scroll.ScrollCalls;
        scroll.VerticalOffset = 5138.8;
        CompositionTarget.Render(5);
        var count = scroll.ScrollCalls;
        row.Y = 111.2;
        CompositionTarget.Render(6);
        Check(invalid == 0 && count == 1 && Math.Abs(scroll.VerticalOffset - 5311.6) < 0.1,
            $"越界帧发起滚动 {invalid} 次，迟到 Y 又叠加滚动，共 {count} 次，落点 {scroll.VerticalOffset}");
        Check(ReferenceEquals(FocusManager.Current, row) && CompositionTarget.Listeners == 0, "合法位置恢复后焦点或监听失效");
    }

    private static void InitiallyEmptyFocus(bool move, bool reload = false)
    {
        var page = Returning(out var items, out var scroll, load: false);
        try
        {
            FocusManager.Current = null;
            page.LoadWall();
            CompositionTarget.Render();
            Check(page.CardWall.BringCalls == 1, "未进入等待海报容器的阶段");
            if (reload) page.UnloadWall();
            if (move) FocusManager.Current = new Button { FocusState = FocusState.Keyboard };
            var current = FocusManager.Current;
            if (reload) page.LoadWall();
            var row = new ItemContainer { Y = 111.2, DataContext = page.ViewModel.Cards[1] };
            items.Items.Add(1, row);
            CompositionTarget.Render(6);
            Check(ReferenceEquals(FocusManager.Current, move ? current : row)
                && row.FocusState == (move ? FocusState.Unfocused : FocusState.Keyboard), "初始空焦点被误用为任意焦点");
            Check(page.CardWall.BringCalls == 1 && scroll.ScrollCalls == 0 && CompositionTarget.Listeners == 0,
                "等待期间重复定位或未解绑监听");
            scroll.VerticalOffset = 950;
            page.ScrollChanged();
            page.DispatcherQueue.Drain();
            Check(page.ViewModel.Next == 1, "返回完成或移焦后仍拦截分页");
        }
        finally { page.UnloadWall(); }
    }

    private static void CaptureRecycledContainer()
    {
        var page = Page("first");
        Add(page, "opened");
        var view = page.ViewModel;
        var scroll = Get<ScrollView>(page, "_scroll");
        var items = new ItemsRepeater();
        var row = new ItemContainer { Y = 111.2, FocusState = FocusState.Keyboard, DataContext = view.Cards[1] };
        items.Items.Add(1, row);
        var identity = view.Cards[1].Item.IdentityKey;
        Check(LibraryCardReturn.Capture(identity, 1, items, scroll) is { Keyboard: true }, "同一项未捕获键盘输入");
        row.DataContext = view.Cards[0];
        var opening = LibraryCardReturn.Capture(identity, 1, items, scroll);
        var initial = FocusManager.Current = new Button();
        var frame = new Frame();
        var detail = new DetailPage
        {
            NavigationRequest = new Momoka.Shell.Presentation.DetailRequest(view.Cards[1].Item),
            IsLoaded = true
        };
        Get<LibraryCardReturn>(page, "_cardReturn").Open(frame, opening, () =>
        {
            typeof(LibraryPage).GetMethod("RememberScrollAnchor", Members)!.Invoke(page, [true]);
            frame.Navigate(detail);
        });
        Check(ReferenceEquals(frame.Content, detail) && ReferenceEquals(FocusManager.Current, initial)
            && detail.FocusCount == 0 && view.Request.OpenedCard is null && opening is null,
            "回收容器把其他卡片的位置和键盘状态带进了详情或返回历史");
    }

    private static void ReturnFocusGuards()
    {
        foreach (var mode in new[] { "pointer", "moved", "deleted", "gesture", "recycled", "replacement" })
        {
            var page = Returning(out var items, out var scroll, keyboard: mode != "pointer");
            var row = new ItemContainer { Y = 111.2 };
            items.Items.Add(1, row);
            if (mode == "moved") FocusManager.Current = new Button();
            if (mode == "gesture") scroll.State = ScrollingInteractionState.Interaction;
            if (mode == "recycled") row.DataContext = page.ViewModel.Cards[0];
            if (mode == "replacement") page.ViewModel.Cards.RemoveAt(1);
            if (mode == "deleted")
            {
                Call(page, "BeforeWindowChange");
                page.ViewModel.Cards.RemoveAt(1);
                items.Items.Add(0, new ItemContainer());
                Call(page, "AfterWindowChange");
            }
            var before = FocusManager.Current;
            page.DispatcherQueue.Drain();
            CompositionTarget.Render(6);
            Check(ReferenceEquals(before, FocusManager.Current) && CompositionTarget.Listeners == 0, mode + " 仍发生抢焦或残留渲染回调");
        }
    }

    private static void ReturnLifetime()
    {
        foreach (var mode in new[] { "query", "unload", "timeout" })
        {
            var page = Returning(out var items, out _);
            var before = FocusManager.Current;
            if (mode == "query") page.ViewModel.ChangeQuery();
            if (mode == "unload") page.UnloadWall();
            CompositionTarget.Render(25);
            items.Items.Add(1, new ItemContainer { Y = 111.2 });
            CompositionTarget.Render(5);
            Check(ReferenceEquals(before, FocusManager.Current) && CompositionTarget.Listeners == 0, mode + " 的旧恢复仍能改变焦点");
        }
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
