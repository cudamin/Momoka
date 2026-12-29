using System.Runtime.CompilerServices;
using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static class BrowseCacheTests
{
    internal static void Register(Action<string, Action> test)
    {
        test("cache/active-unload-and-cached-home-keep-both-templates-until-eviction", () =>
        {
            var frame = new Frame { Content = new Page(), CacheSize = 2 };
            var home = new HomePage { Frame = frame };
            var shelves = home.ShelfRepeater;
            var templates = new HomeRowTemplates { Library = new(), Subscription = new() };
            shelves.ItemTemplate = templates;
            shelves.ItemsSource = home.HomeRows;
            home.RaiseUnloaded();
            Check(frame.Watchers == 0 && shelves.ItemsSource == home.HomeRows, "active reparenting cleared the page");
            home.UseEmbyRealtimePreferences();
            home.UseCarouselDwellPreferences();
            Check(ShellPrefs.CarouselDwellSubscribers == 1, "missing carousel timer subscription");
            ShellPrefs.NotifyDwell(new() { CarouselSeconds = 12 });
            Check(home.Banner.Dwell == 12, "live banner timer did not change");
            Check(ShellPrefs.EmbyRealtimeSubscribers == 1, "missing realtime settings subscription");
            home.Release();
            Check(ShellPrefs.CarouselDwellSubscribers == 0, "carousel timer retained a released page");
            ShellPrefs.NotifyDwell(new() { CarouselSeconds = 7 });
            Check(home.Banner.Dwell == 12, "released banner timer changed");
            Check(ShellPrefs.EmbyRealtimeSubscribers == 0, "realtime settings retained a released page");
            home.RaiseUnloaded();
            home.RaiseUnloaded();
            frame.CacheSize = 3;
            Check(frame.Watchers == 1 && shelves.ItemsSource == home.HomeRows, "ordinary navigation lost the shelf source");
            Check(ReferenceEquals(shelves.ItemTemplate, templates), "cached page lost its selector");
            Check(templates.SelectTemplate(new CardShelf()) is not null && templates.SelectTemplate(new MoviePilotHomeRow()) is not null,
                "a template disappeared before eviction");
            frame.CacheSize = 0;
            frame.CacheSize = 2;
            Check(frame.Watchers == 0 && shelves.ItemsSource is null, "the evicted page still owns the collection");
            Check(shelves.ItemTemplate is DataTemplate, "the evicted repeater still owns the selector");
            Check(templates.Library is null && templates.Subscription is null, "the evicted selector still owns a template");
        });
        test("cache/disabled-detached-empty-frame-clear-immediately", () =>
        {
            var frame = new Frame { Content = new Page(), CacheSize = 2 };
            foreach (var page in new Page[] { new(), new() { Frame = frame, NavigationCacheMode = NavigationCacheMode.Disabled },
                new() { Frame = new Frame { Content = new Page() } }, new() { Frame = new Frame { CacheSize = 2 } } })
            {
                var clears = 0;
                new BrowseCacheWatch().OnUnloaded(page, () => clears++);
                Check(clears == 1 && (page.Frame?.Watchers ?? 0) == 0, "uncached page retained a watch");
            }
        });
        test("cache/return-and-host-change-cancel-previous-clear", () =>
        {
            var oldHost = new Frame { Content = new Page(), CacheSize = 2 };
            var current = new Frame { Content = new Page(), CacheSize = 2 };
            var page = new Page { Frame = oldHost };
            var watch = new BrowseCacheWatch();
            var clears = 0;
            watch.OnUnloaded(page, () => clears++);
            watch.Stop();
            watch.Stop();
            oldHost.CacheSize = 0;
            Check(clears == 0 && oldHost.Watchers == 0, "a stale callback cleared a returning page");
            oldHost.CacheSize = 2;
            watch.OnUnloaded(page, () => clears++);
            page.Frame = current;
            watch.OnUnloaded(page, () => clears++);
            oldHost.CacheSize = 0;
            Check(clears == 0 && oldHost.Watchers == 0 && current.Watchers == 1, "former host still owns a watch");
            current.CacheSize = 0;
            current.CacheSize = 2;
            current.CacheSize = 0;
            Check(clears == 1 && current.Watchers == 0, "eviction callback must be one-shot");
        });
        test("cache/late-callback-cannot-evict-a-new-watch-on-the-same-frame", () =>
        {
            var frame = new Frame { Content = new Page(), CacheSize = 2 };
            var page = new Page { Frame = frame };
            var watch = new BrowseCacheWatch();
            var oldClears = 0;
            var newClears = 0;
            // Frame 按快照分派回调。前一个监听重入并更换观察目标后，旧回调仍会到达。
            var replacing = false;
            var first = frame.RegisterPropertyChangedCallback(Frame.CacheSizeProperty, (_, _) =>
            {
                if (replacing) return;
                replacing = true;
                watch.Stop();
                frame.CacheSize = 2;
                watch.OnUnloaded(page, () => newClears++);
                frame.SetCacheSizeWithoutNotification(0);
            });
            watch.OnUnloaded(page, () => oldClears++);
            frame.CacheSize = 0;
            frame.UnregisterPropertyChangedCallback(Frame.CacheSizeProperty, first);
            Check(oldClears == 0 && newClears == 0 && frame.Watchers == 1, "stale callback detached the replacement");
            frame.CacheSize = 2;
            frame.CacheSize = 0;
            Check(newClears == 1 && frame.Watchers == 0, "replacement failed to observe its own eviction");
        });
        test("cache/frame-callback-does-not-root-former-owner", () =>
        {
            var frame = new Frame { Content = new Page(), CacheSize = 2 };
            var owner = Abandon(frame);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Check(!owner.IsAlive, "the callback rooted the owner");
            frame.CacheSize = 3;
            Check(frame.Watchers == 0, "the frame retained a callback for a collected owner");
            frame.CacheSize = 0;
            GC.KeepAlive(frame);
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Abandon(Frame frame)
    {
        var home = new HomePage { Frame = frame };
        home.Release();
        home.RaiseUnloaded();
        Check(frame.Watchers == 1, "missing weak watch");
        return new WeakReference(home);
    }

    private static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }
}
