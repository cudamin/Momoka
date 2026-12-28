using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Diagnostics;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PriorityCleanupTests
{
    internal static void Register()
    {
        foreach (var path in new[] { "完成", "精简", "后台关开", "隐藏", "再次拖拽" })
            foreach (var disposing in new[] { false, true })
                Test($"排序回弹停止时宿主报错，三行均归位并允许下一次排序，{path}，释放中={disposing}", () =>
                {
                    using var fixture = new PriorityFixture();
                    var sink = new RingBufferLogSink();
                    Log.UseSink(sink);
                    var first = fixture.Row.Rules[0];
                    Drag(fixture);
                    var boards = Storyboard.Active.ToArray();
                    var posted = boards.Select(b => b.CapturePostedCompletion()).ToArray();
                    try
                    {
                        Assert.Equal(3, boards.Length);
                        Storyboard.Advance(120);
                        boards[0].StopFailure = disposing ? new ObjectDisposedException("fixture-detail") : new COMException("fixture-detail");
                        HomeMotion.ToggleGpu();
                        Assert.True(boards.SequenceEqual(Storyboard.Active));
                        switch (path)
                        {
                            case "完成": Storyboard.Advance(SettingsPriorityMotion.DurationMs - 120); break;
                            case "精简": HomeMotion.SetReduced(true); break;
                            case "后台关开":
                                fixture.List.DispatcherQueue.HasThreadAccess = false;
                                UISettings.SetAnimationsEnabled(false);
                                UISettings.SetAnimationsEnabled(true);
                                fixture.List.DispatcherQueue.HasThreadAccess = true;
                                fixture.Start();
                                break;
                            case "隐藏": fixture.Motion.Suspend(); break;
                            case "再次拖拽": fixture.Motion.BeginDrag(); break;
                        }
                        Assert.True(ReferenceEquals(first, fixture.Row.Rules[2]));
                        Assert.Equal(1, fixture.Row.EndCalls);
                        fixture.AssertClean();
                        Assert.True(boards.All(b => b.CompletionSubscriberCount == 0));
                        var warning = sink.Snapshot().Single();
                        Assert.Equal(LogLevel.Warn, warning.Level);
                        Assert.Contains(nameof(SettingsPriorityMotion), warning.Message);
                        Assert.Contains(disposing ? nameof(ObjectDisposedException) : nameof(COMException), warning.Message);
                        Assert.True(warning.Detail is null && !warning.Message.Contains("fixture-detail"));
                        if (path == "隐藏") fixture.Motion.Resume();
                        if (path == "精简") HomeMotion.SetReduced(false);
                        if (path != "再次拖拽") fixture.Motion.BeginDrag();
                        fixture.Move();
                        fixture.Motion.EndDrag();
                        fixture.Start();
                        foreach (var complete in posted) complete();
                        Assert.Equal(2, Storyboard.Active.Count);
                        Assert.Equal(2, fixture.Row.BeginCalls);
                        Assert.Equal(2, fixture.Row.EndCalls);
                        Storyboard.Advance(SettingsPriorityMotion.DurationMs);
                        fixture.AssertClean();
                    }
                    finally
                    {
                        foreach (var board in boards) board.StopFailure = null;
                        Log.UseSink(NullLogSink.Instance);
                    }
                });

        foreach (var partial in new[] { false, true })
            Test($"第二行启动失败撤销整轮回弹，已提交顺序不回滚，部分启动={partial}", () =>
            {
                using var fixture = new PriorityFixture();
                var first = fixture.Row.Rules[0];
                var attempted = new List<Storyboard>();
                var sink = new RingBufferLogSink();
                Log.UseSink(sink);
                try
                {
                    Storyboard.OnBegin = (board, started) =>
                    {
                        if (!started) attempted.Add(board);
                        if (attempted.Count == 2 && started == partial)
                            throw partial ? new ObjectDisposedException("fixture-detail") : new COMException("fixture-detail");
                    };
                    Drag(fixture);
                    Assert.Equal(2, attempted.Count);
                    Assert.True(attempted.All(b => b.CompletionSubscriberCount == 0));
                    Assert.True(ReferenceEquals(first, fixture.Row.Rules[2]));
                    Assert.Equal(1, fixture.Row.EndCalls);
                    fixture.AssertClean();
                    var warning = sink.Snapshot().Single();
                    Assert.Equal(LogLevel.Warn, warning.Level);
                    Assert.Contains(nameof(SettingsPriorityMotion), warning.Message);
                    Assert.True(warning.Detail is null && !warning.Message.Contains("fixture-detail"));
                }
                finally
                {
                    Storyboard.OnBegin = null;
                    Log.UseSink(NullLogSink.Instance);
                }
                Drag(fixture);
                Assert.Equal(3, Storyboard.Active.Count);
                Assert.Equal(2, fixture.Row.EndCalls);
                Storyboard.Advance(SettingsPriorityMotion.DurationMs);
                fixture.AssertClean();
            });

        foreach (var path in new[] { "隐藏", "关闭", "新拖拽" })
            Test($"第一行启动中途取消本轮，其余行不再回弹，{path}", () =>
            {
                using var fixture = new PriorityFixture();
                try
                {
                    Storyboard.OnBegin = (_, started) =>
                    {
                        if (!started) return;
                        Storyboard.OnBegin = null;
                        if (path == "隐藏") fixture.Motion.Suspend();
                        else if (path == "新拖拽") fixture.Motion.BeginDrag();
                        else HomeMotion.ApplyPreference(false);
                    };
                    Drag(fixture);
                    Assert.Equal(1, fixture.Row.EndCalls);
                    Assert.Equal(1, Storyboard.Begun.Count);
                    fixture.AssertClean();
                }
                finally { Storyboard.OnBegin = null; }
            });

        Test("回弹期间模板换了变换，只归零原时钟并退订完成回调", () =>
        {
            using var fixture = new PriorityFixture();
            var root = fixture.Roots[fixture.Row.Rules[0]];
            var drift = root.RenderTransform!;
            Drag(fixture);
            root.RenderTransform = new TranslateTransform { Y = 17 };
            fixture.Motion.Stop();
            Assert.Equal(17d, root.RenderTransform.Y);
            Assert.Equal(0d, drift.Y);
            Assert.True(Storyboard.Begun.All(b => b.CompletionSubscriberCount == 0));
        });

        Test("正常回弹完成后释放每行时钟的完成回调", () =>
        {
            using var fixture = new PriorityFixture();
            Drag(fixture);
            Storyboard.Advance(SettingsPriorityMotion.DurationMs);
            fixture.AssertClean();
            Assert.Equal(3, Storyboard.Begun.Count);
            Assert.True(Storyboard.Begun.All(b => b.CompletionSubscriberCount == 0));
        });
    }

    private static void Drag(PriorityFixture fixture)
    {
        fixture.Motion.BeginDrag();
        fixture.Row.Rules.Move(0, 2);
        fixture.Motion.EndDrag();
        fixture.Start();
    }
}
