using System.Diagnostics;
using Momoka.Shell;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MotionScreenSamplerTests
{
    internal static void Register()
    {
        Test("动效截图延后写入：入队不执行，刷新按原顺序保存且成功后不重复", () =>
        {
            var writes = new MotionImageWrites();
            var saved = new List<int>();
            for (var index = 0; index < 3; index++)
            {
                var retained = index;
                writes.Add(() => { saved.Add(retained); return Task.CompletedTask; });
            }
            Assert.Equal(0, saved.Count, "保留截图不能提前开始PNG写入");
            var flush = writes.FlushAsync();
            flush.GetAwaiter().GetResult();
            Assert.Equal("0,1,2", string.Join(',', saved));
            Assert.True(ReferenceEquals(flush, writes.FlushAsync()), "成功刷新也必须返回原任务，不能重新保存截图");
            Assert.Equal(3, saved.Count);
        });
        Test("动效截图延后写入：异步保存逐项等待，前项完成前不开始下一项", () =>
        {
            var writes = new MotionImageWrites();
            var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var saved = new List<string>();
            writes.Add(async () =>
            {
                saved.Add("first-start");
                firstEntered.TrySetResult();
                await firstRelease.Task;
                saved.Add("first-end");
            });
            writes.Add(async () =>
            {
                saved.Add("second-start");
                secondEntered.TrySetResult();
                await secondRelease.Task;
                saved.Add("second-end");
            });
            writes.Add(() => { saved.Add("third"); return Task.CompletedTask; });
            var flush = writes.FlushAsync();
            try
            {
                firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                Assert.False(flush.IsCompleted);
                Assert.False(secondEntered.Task.IsCompleted, "首张截图仍未写完就开始了下一张");
                Assert.Equal("first-start", string.Join(',', saved));
                Assert.True(ReferenceEquals(flush, writes.FlushAsync()), "刷新进行中也必须共享同一任务");
                firstRelease.TrySetResult();
                secondEntered.Task.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                Assert.False(flush.IsCompleted);
                Assert.Equal("first-start,first-end,second-start", string.Join(',', saved));
            }
            finally
            {
                firstRelease.TrySetResult();
                secondRelease.TrySetResult();
            }
            flush.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            Assert.Equal("first-start,first-end,second-start,second-end,third", string.Join(',', saved));
        });
        Test("动效截图延后写入：中途同步抛错仍保存之后的全部截图并报告失败", () =>
        {
            var writes = new MotionImageWrites();
            var saved = new List<int>();
            var failure = new IOException("fixture-middle-image-write");
            writes.Add(() => { saved.Add(1); return Task.CompletedTask; });
            writes.Add(() => { saved.Add(2); throw failure; });
            writes.Add(() => { saved.Add(3); return Task.CompletedTask; });
            var caught = Assert.Catch<Exception>(() => writes.FlushAsync().GetAwaiter().GetResult());
            Assert.Equal("1,2,3", string.Join(',', saved), "单张编码失败不能丢掉后续已捕获像素");
            Assert.True(ReferenceEquals(failure, caught) || caught is AggregateException aggregate
                && aggregate.InnerExceptions.Count == 1 && ReferenceEquals(failure, aggregate.InnerExceptions[0]),
                "保存失败必须保留原异常实例");
        });
        Test("动效截图延后写入：多项失败完整聚合原实例，重复刷新不重试", () =>
        {
            var writes = new MotionImageWrites();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var saved = new List<int>();
            var firstFailure = new IOException("fixture-first-image-write");
            var secondFailure = new InvalidOperationException("fixture-second-image-write");
            writes.Add(async () =>
            {
                saved.Add(1);
                firstEntered.TrySetResult();
                await release.Task;
                throw firstFailure;
            });
            writes.Add(() => { saved.Add(2); return Task.FromException(secondFailure); });
            writes.Add(() => { saved.Add(3); return Task.CompletedTask; });
            var flush = writes.FlushAsync();
            try
            {
                firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                Assert.True(ReferenceEquals(flush, writes.FlushAsync()));
                Assert.False(flush.IsCompleted);
            }
            finally { release.TrySetResult(); }
            var caught = Assert.Catch<AggregateException>(() => flush.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult());
            Assert.Equal(2, caught.InnerExceptions.Count);
            Assert.True(ReferenceEquals(firstFailure, caught.InnerExceptions[0]));
            Assert.True(ReferenceEquals(secondFailure, caught.InnerExceptions[1]));
            Assert.Equal("1,2,3", string.Join(',', saved));
            var repeated = writes.FlushAsync();
            Assert.True(ReferenceEquals(flush, repeated));
            Assert.True(ReferenceEquals(caught, Assert.Catch<AggregateException>(() => repeated.GetAwaiter().GetResult())));
            Assert.Equal("1,2,3", string.Join(',', saved), "失败刷新再次等待时不能重试任何截图");
        });
        Test("动效截图延后写入：空队列也能刷新，刷新开始后及完成后拒绝追加", () =>
        {
            var empty = new MotionImageWrites();
            var completed = empty.FlushAsync();
            completed.GetAwaiter().GetResult();
            Assert.True(ReferenceEquals(completed, empty.FlushAsync()));
            Assert.Throws<InvalidOperationException>(() => empty.Add(() => Task.CompletedTask));
            var writes = new MotionImageWrites();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var lateWrites = 0;
            writes.Add(async () =>
            {
                entered.TrySetResult();
                await release.Task;
            });
            var flush = writes.FlushAsync();
            try
            {
                entered.Task.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                Assert.Throws<InvalidOperationException>(() => writes.Add(() => { lateWrites++; return Task.CompletedTask; }));
                Assert.Equal(0, lateWrites);
            }
            finally { release.TrySetResult(); }
            flush.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            Assert.Throws<InvalidOperationException>(() => writes.Add(() => { lateWrites++; return Task.CompletedTask; }));
            Assert.Equal(0, lateWrites);
        });
        Test("动效采样等待实测布局后仍覆盖整段时长，保留冷启动耗时且缺失标记有界退出", () =>
        {
            foreach (var mode in new[] { "即刻", "晚布局", "无布局" })
            {
                var elapsed = 0d;
                var samples = new List<MotionCaptureTiming>();
                MotionScreenSampler.RunAsync(() => elapsed += 600, (_, timing) => samples.Add(timing),
                    () => elapsed, 1800, 16, CancellationToken.None,
                    regionReadyAt: () => mode == "即刻" ? 0 : mode == "晚布局" && elapsed >= 2400 ? 2400 : null)
                    .GetAwaiter().GetResult();
                Assert.Equal(0d, samples[0].StartMs);
                Assert.Equal(mode == "即刻" ? 1800d : mode == "晚布局" ? 4200d : 7800d, samples[^1].EndMs);
                Assert.Equal(samples.Count * 600d, samples[^1].EndMs);
            }
        });
        Test("动效后台采样：真实链接循环在专用线程运行，捕获开始结束与间隔独立记录", () =>
        {
            using var stop = new CancellationTokenSource();
            var owner = Environment.CurrentManagedThreadId;
            var clock = Stopwatch.StartNew();
            var captures = new List<MotionCaptureTiming>();
            var frames = new List<object>();
            var pixelFrame = new object();
            MotionScreenSampler.RunAsync(() => pixelFrame, (frame, timing) =>
            {
                frames.Add(frame);
                captures.Add(timing);
                if (captures.Count == 3) stop.Cancel();
            }, () => clock.Elapsed.TotalMilliseconds, 1000, 4, stop.Token).GetAwaiter().GetResult();
            Assert.Equal(3, captures.Count);
            Assert.True(captures.All(read => read.ThreadId != owner && read.ThreadId == captures[0].ThreadId));
            Assert.True(frames.All(frame => ReferenceEquals(frame, pixelFrame)));
            Assert.Equal(0, captures[0].Index);
            Assert.Null(captures[0].IntervalMs);
            Assert.True(captures.All(read => read.EndMs >= read.StartMs && read.CaptureMs == read.EndMs - read.StartMs));
            Assert.Equal(captures[1].StartMs - captures[0].StartMs, captures[1].IntervalMs!.Value);
        });
        Test("动效后台采样：期间取消等正在捕获退出，禁止发布迟到帧或继续抓屏", () =>
        {
            using var stop = new CancellationTokenSource();
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var count = 0;
            var observed = 0;
            var clock = Stopwatch.StartNew();
            var run = MotionScreenSampler.RunAsync(() =>
            {
                count++;
                entered.Set();
                if (!release.Wait(2000)) throw new TimeoutException("fixture-capture-release");
                return 1;
            }, (_, _) => observed++, () => clock.Elapsed.TotalMilliseconds, 1000, 16, stop.Token);
            try
            {
                Assert.True(entered.Wait(2000));
                stop.Cancel();
                Assert.False(run.IsCompleted);
            }
            finally { release.Set(); }
            run.GetAwaiter().GetResult();
            Assert.Equal(1, count);
            Assert.Equal(0, observed);
        });
        Test("动效后台采样：开始前取消不抓屏，捕获或读数异常仍拒绝不重试洗绿", () =>
        {
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            var count = 0;
            MotionScreenSampler.RunAsync(() => ++count, (_, _) => count++, () => 0,
                1000, 16, stop.Token).GetAwaiter().GetResult();
            Assert.Equal(0, count);
            var captureFailure = new IOException("fixture-gdi-failed");
            var run = MotionScreenSampler.RunAsync<int>(() => throw captureFailure, (_, _) => count++,
                () => 0, 1000, 16, CancellationToken.None);
            Assert.True(ReferenceEquals(captureFailure, Assert.Catch<IOException>(() => run.GetAwaiter().GetResult())));
            Assert.Equal(0, count);
            var scanFailure = new ArgumentException("fixture-pixels-invalid");
            run = MotionScreenSampler.RunAsync(() => 1, (_, _) => throw scanFailure,
                () => 0, 1000, 16, CancellationToken.None);
            Assert.True(ReferenceEquals(scanFailure, Assert.Catch<ArgumentException>(() => run.GetAwaiter().GetResult())));
        });
        Test("动效关闭调度：入队不是执行，真实动作结束之后才有Applied且不重复", () =>
        {
            Action? pending = null;
            var now = 20d;
            var queued = 0;
            var applied = 0;
            var dispatch = new MotionDisableDispatch(action =>
            {
                pending = action;
                queued++;
                return true;
            }, () => { applied++; now = 50; }, () => now);
            dispatch.Request();
            dispatch.Request();
            Assert.Equal(1, queued);
            Assert.Equal(0, applied);
            Assert.Equal(20d, dispatch.Snapshot.RequestedAtMs!.Value);
            Assert.Null(dispatch.Snapshot.AppliedAtMs);
            Assert.True(dispatch.Snapshot.Accepted);
            pending!();
            Assert.Equal(1, applied);
            Assert.Equal(50d, dispatch.Snapshot.AppliedAtMs!.Value);
            pending();
            Assert.Equal(1, applied);
        });
        Test("动效关闭调度：Stop拒绝旧页迟到回调和新的关闭请求", () =>
        {
            Action? pending = null;
            var applied = 0;
            var dispatch = new MotionDisableDispatch(action => { pending = action; return true; }, () => applied++, () => 20);
            dispatch.Request();
            dispatch.Stop();
            pending!();
            dispatch.Request();
            Assert.Equal(0, applied);
            Assert.Null(dispatch.Snapshot.AppliedAtMs);
            Assert.True(dispatch.Snapshot.Stopped);
        });
        Test("动效关闭调度：队列拒绝、抛错和实际UI动作失败均保留错误，不能假报已关闭", () =>
        {
            foreach (var throwQueue in new[] { false, true })
            {
                var dispatch = new MotionDisableDispatch(_ => throwQueue
                    ? throw new IOException("fixture-queue") : false, () => { }, () => 20);
                Assert.Throws<InvalidOperationException>(dispatch.Request);
                Assert.NotNull(dispatch.Snapshot.FailureMessage);
                Assert.Null(dispatch.Snapshot.AppliedAtMs);
            }
            Action? pending = null;
            var failedApply = new MotionDisableDispatch(action => { pending = action; return true; },
                () => throw new InvalidOperationException("fixture-apply"), () => 20);
            failedApply.Request();
            pending!();
            Assert.Throws<InvalidOperationException>(failedApply.ThrowIfFailed);
            Assert.Null(failedApply.Snapshot.AppliedAtMs);
            Assert.Equal("fixture-apply", failedApply.Snapshot.FailureMessage);
        });
        Test("动效关闭调度：慢UI动作不持读数锁，后台Snapshot仍立即可读且Applied尚空", () =>
        {
            Action? pending = null;
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var dispatch = new MotionDisableDispatch(action => { pending = action; return true; }, () =>
            {
                entered.Set();
                if (!release.Wait(2000)) throw new TimeoutException("fixture-apply-release");
            }, () => 20);
            dispatch.Request();
            var apply = Task.Run(() => pending!());
            try
            {
                Assert.True(entered.Wait(2000));
                var read = Task.Run(() => dispatch.Snapshot);
                Assert.True(read.Wait(500), "后台采样再次被UI动作读数锁卡住");
                Assert.Null(read.Result.AppliedAtMs);
            }
            finally { release.Set(); }
            apply.GetAwaiter().GetResult();
            Assert.NotNull(dispatch.Snapshot.AppliedAtMs);
        });
        Test("动效候选：排队三次捕获仍未执行或迟到执行均retained，及时执行保留原严格判据", () =>
        {
            var baseline = new[] { F(0), F(16), F(32), F(800) };
            var native = new[] { F(0, 20), F(16), F(800) };
            var delayed = new[] { F(0, 20), F(16, 18), F(32, 16), F(48, 14),
                F(64, 10, true), F(80, 10, true), F(96, 10, true), F(800) };
            var result = MotionProbeEvidence.Evaluate(baseline, native, delayed, baseline,
                new(1, 60, true, false, null, null));
            Assert.Equal("retained", result.Outcome);
            Assert.Contains("dispatch-delayed", result.Reason);
            result = MotionProbeEvidence.Evaluate(baseline, native, delayed, baseline,
                new(1, null, true, false, null, null));
            Assert.Equal("retained", result.Outcome);
            var timely = new[] { F(0, 20), F(16, 10, true), F(32, 10, true), F(48, 10, true), F(800) };
            Assert.Equal("candidate-only", MotionProbeEvidence.Evaluate(baseline, native, timely, baseline,
                new(1, 8, true, false, null, null)).Outcome);
            Assert.Equal("inconclusive", MotionProbeEvidence.Evaluate(baseline, baseline, timely, baseline,
                new(1, 8, true, false, null, null)).Outcome);
        });
    }

    private static MotionMarkerFrame F(double ms, int top = 10, bool disabled = false) =>
        new(ms, disabled, true, 10, top, 13, top + 3, 16, 255);
}
