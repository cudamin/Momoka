using Microsoft.UI.Xaml.Controls;
using Momoka.Shell;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PerformanceCompletionTests
{
    internal static void Register()
    {
        Test("性能分页触发等待关联完成与新页，不把追加后的位移当滚动失败", () => SingleThreadPump.Run(async () =>
        {
            var scroll = new ScrollView();
            var probe = new ShellNavigationProbe();
            await probe.PageCompletionForFixture(scroll, () => scroll.PageArrived);
            Assert.Equal(1, probe.DiagnosticWaits);
            Assert.True(scroll.PageArrived);
            Assert.True(scroll.HorizontalOffset > 0, "the completed request may be followed by append anchoring");
        }));
        Test("性能分页缺新页仍拒绝，不放宽原分页事实", () => SingleThreadPump.Run(async () =>
        {
            var probe = new ShellNavigationProbe();
            await AssertFailure(() => probe.PageCompletionForFixture(new ScrollView(), () => false));
        }));
        Test("视图切换在静止窗口中按分页回执推进，仍拒绝未到达的新页", () => SingleThreadPump.Run(async () =>
        {
            var probe = new ShellNavigationProbe();
            var scroll = new ScrollView();
            await probe.ViewSwitchPageForFixture(scroll, () => scroll.PageArrived);
            Assert.True(scroll.PageArrived);
            await AssertFailure(() => probe.ViewSwitchPageForFixture(new ScrollView(), () => false));
            Assert.Equal(0, probe.DiagnosticWaits);
        }));
        Test("深返回先追加一页，范围增长且滚动落定后才定位", () => SingleThreadPump.Run(async () =>
        {
            var scroll = new ScrollView { State = ScrollingInteractionState.Animation };
            var reads = 0;
            var checks = 0;
            await ShellNavigationProbe.DeepTailForFixture(scroll, () => reads++, () =>
            {
                checks++;
                if (checks == 2) scroll.ScrollableHeight += 800;
                if (checks == 3) scroll.State = ScrollingInteractionState.Idle;
                return reads == 1;
            });
            Assert.Equal(1, reads);
            Assert.Equal(3, checks);
        }));
        Test("深返回拒绝缺失下页或未长高的视口", () => SingleThreadPump.Run(async () =>
        {
            var scroll = new ScrollView();
            await AssertFailure(() => ShellNavigationProbe.DeepTailForFixture(scroll, () => scroll.ScrollableHeight += 800, () => false));
            await AssertFailure(() => ShellNavigationProbe.DeepTailForFixture(scroll, () => { }, () => true));
        }));
        Test("深返回准备定位期间连续前插两页，按新下标找回同一影片", () => SingleThreadPump.Run(async () =>
        {
            var indexes = new Queue<int>([37, -1, 65, 65, -1, 93, 93]);
            var requests = new List<int>();
            await ShellNavigationProbe.DeepRowForFixture(indexes.Dequeue, requests.Add, () => requests[^1] == 93);
            Assert.True(requests.SequenceEqual([37, 65, 93]));
        }));
        Test("深返回准备定位拒绝错片和未到顶的行，不反复请求固定下标", () => SingleThreadPump.Run(async () =>
        {
            var requests = new List<int>();
            await AssertFailure(() => ShellNavigationProbe.DeepRowForFixture(() => -1, requests.Add, () => true));
            Assert.Equal(0, requests.Count);
            await AssertFailure(() => ShellNavigationProbe.DeepRowForFixture(() => 37, requests.Add, () => false));
            Assert.True(requests.SequenceEqual([37]));
        }));
        Test("性能季跳等待实际落点后才判选中季", () => SingleThreadPump.Run(async () =>
        {
            var page = new DetailPage();
            var season = new Momoka.Emby.EmbyItem { Id = "season19" };
            await new ShellNavigationProbe().SeasonCompletionForFixture(page, season);
            Assert.Equal(season.Id, page.ViewModel.SelectedSeason?.Id);
            Assert.Equal(page.Strip.Requested, page.Strip.Scroll.HorizontalOffset);
        }));
        Test("性能季跳完成后旧季仍拒绝", () => SingleThreadPump.Run(async () =>
        {
            var page = new DetailPage { WrongSeason = true };
            await AssertFailure(() => new ShellNavigationProbe().SeasonCompletionForFixture(page, new() { Id = "season19" }));
        }));

        static async Task AssertFailure(Func<Task> run)
        {
            Exception? failure = null;
            try { await run(); } catch (Exception error) { failure = error; }
            Assert.True(failure is InvalidOperationException);
        }
    }
}
