using Momoka.Diagnostics;
using Momoka.MoviePilot;
using Momoka.Shell.Views;
using Momoka.Tests;
using static Momoka.Tests.TestHarness;

namespace Momoka.Shell;

// ReplayReturn 直接提取探针的观察、计时、断言和 finally。这里只替换页面和事件来源。
internal sealed partial class ShellNavigationProbe
{
    internal static void RegisterDeleteReturnTests()
    {
        var started = new CardDetailTransitionReceipt("return", true, false, false, ConnectedMotionReason.None, false, 20, 20);
        var done = started with { Completed = true, Terminal = true, ElapsedMs = 230 };
        Test("MP 删除回程完成后才摘卡，只有本次匿名计时进入回执", () =>
        {
            var line = Check(new([started, done]));
            Assert.Contains("DeleteAll prepared=True visible=True loaded=True/True image=True/True removals=0/1 ownClock=True", line);
            Assert.Contains("card-return-prepared@", line);
            Assert.Contains("Completed = True", line);
        });
        Test("MP 仅删源文件不摘主页卡片，删除库文件或全部时回程结束才摘一次", () =>
        {
            foreach (var action in new[] { MoviePilotHistoryAction.DeleteSource, MoviePilotHistoryAction.DeleteDestination, MoviePilotHistoryAction.DeleteAll })
            {
                var keep = action == MoviePilotHistoryAction.DeleteSource;
                var expected = keep ? 0 : 1;
                var line = Check(new([started, done], removals: expected), action: action);
                Assert.Contains($"{action} prepared=True", line);
                Assert.Contains($"removals=0/{expected} ", line);
                Check(new([started, done], removals: 1 - expected), keep ? "却把主页卡片摘掉了" : "没有走主页离场摘卡", action);
                Check(new([started, done], removals: 2), keep ? "却把主页卡片摘掉了" : "没有走主页离场摘卡", action);
            }
        });
        Test("MP 删除回程缺失、重复、失败、未准备或提前摘卡均保留现场并拒绝", () =>
        {
            Check(new([done with { Direction = "forward" }, started]), "回执=");
            Check(new([started, done, done]), "回执=");
            Check(new([started, done with { Completed = false }]), "Completed = False");
            Check(new([started, done with { Started = false }]), "Started = False");
            Check(new([started, done with { TimedOut = true }]), "TimedOut = True");
            Check(new([started, done with { Reason = ConnectedMotionReason.ArtworkChanged }]), "ArtworkChanged");
            Check(new([started, done], prepared: false), "返回准备=False");
            Check(new([started, done], early: true), "终态时/当前摘卡次数=1/1");
            Check(new([started, done], removals: 0), "没有走主页离场摘卡");
        });
        Test("MP 删除回程成功或失败均保留外层计时和原有观察者", () =>
        {
            using var host = new BrowseTimingCapture();
            NavigationTiming.Mark("host-begin");
            Assert.Contains("ownClock=False stages= receipts=", Check(new([started, done])));
            var timeout = started with { TimedOut = true, Terminal = true, Reason = ConnectedMotionReason.CompletionTimeout };
            Assert.Contains("CompletionTimeout", Check(new([started, timeout]), "CompletionTimeout"));
            NavigationTiming.Mark("host-end");
            host.RequireSpan("host", 0);
        });
    }

    private static string Check(DeleteFrame frame, string? failure = null,
        MoviePilotHistoryAction action = MoviePilotHistoryAction.DeleteAll)
    {
        var enabled = NavigationTiming.Enabled;
        var outer = NavigationTiming.Capture();
        var rows = new List<string>();
        var previous = frame.Observed;
        void Run() => ReplayReturn(frame, rows, action);
        if (failure is null) Run();
        else
        {
            var error = Assert.Catch<InvalidOperationException>(Run);
            Assert.Contains(failure, error.Message);
            Assert.DoesNotContain(frame.Marker, error.Message);
        }
        Assert.True(ReferenceEquals(outer, NavigationTiming.Capture()));
        Assert.Equal(enabled, NavigationTiming.Enabled);
        Assert.True(frame.Detached && frame.Observed == previous);
        var line = rows.Single();
        Assert.DoesNotContain(frame.Marker, line);
        return line;
    }

    private sealed class DeleteFrame(CardDetailTransitionReceipt[] receipts, bool early = false, bool prepared = true, int removals = 1)
    {
        internal event Action<object, NavigatingCancelEventArgs>? Navigating;
        internal Action<CardDetailTransitionReceipt>? Observed = _ => { };
        internal bool Detached => Navigating is null;
        internal bool Returning { get; private set; }
        internal string Marker { get; } = Guid.NewGuid().ToString("N")[..16];
        internal object Content { get; private set; } = new DetailPage();
        internal PosterCard Poster { get; } = new();
        internal void OpenDetail() => Navigating?.Invoke(this, new(NavigationMode.New, new DetailRequest()));
        internal HomePage Back()
        {
            NavigationTiming.Mark("card-return-prepared");
            NavigationTiming.Mark(Marker);
            if (NavigationTiming.Capture()?.Scenario == "detail-delete")
                NavigationTiming.Click("unrelated")!.Mark("card-return-" + Marker);
            Returning = prepared;
            Navigating?.Invoke(this, new(NavigationMode.Back, null));
            var home = new HomePage();
            Content = home;
            foreach (var receipt in receipts)
            {
                if (early && receipt.Terminal) home.RemovalMotions = 1;
                Observed?.Invoke(receipt);
            }
            Returning = false;
            home.RemovalMotions = removals;
            return home;
        }
    }

    private enum NavigationMode { New, Back }
    private sealed record NavigatingCancelEventArgs(NavigationMode NavigationMode, object? Parameter);
    private sealed class DetailRequest { }
    private sealed class DetailPage { internal object ConnectedPoster => this; }
    private sealed class HomePage { internal bool IsLoaded => true; internal int RemovalMotions { get; set; } }
    private sealed class PosterCard
    {
        internal bool IsLoaded => true;
        internal PosterCard ConnectedPoster => this;
        internal object Source => this;
        internal PosterCard Card => this;
        internal object LoadedPosterArtwork => this;
    }
    private static class CardDetailTransition
    {
        internal static bool Returning(DeleteFrame frame) => frame.Returning;
        internal static bool VisibleImage(object image) => image is not null;
        internal static Action Observe(DeleteFrame frame, Action<CardDetailTransitionReceipt> observer)
        {
            frame.Observed += observer;
            return () => frame.Observed -= observer;
        }
    }
}
