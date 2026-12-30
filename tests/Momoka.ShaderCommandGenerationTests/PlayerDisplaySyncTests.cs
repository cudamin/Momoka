using Momoka.Diagnostics;
using Momoka.Mpv;

namespace Momoka.Tests;

internal static class PlayerDisplaySyncTests
{
    internal static void Register()
    {
        Case("播放显示同步：发送串行且出队读取最新三个值", LatestAsync);
        Case("播放显示同步：排队时捕获文件，换片后旧请求零发送", () => ExpiredAsync(playback: false));
        Case("播放显示同步：排队时捕获播放代次，新播放拒绝旧请求", () => ExpiredAsync(playback: true));
        Case("播放显示同步：独占转集成后丢弃排队更新", PipelineAsync);
        Case("播放显示同步：发送拒绝与异常均留日志且后续队列恢复", FailureAsync);
        Case("播放显示同步：集成模式不入队，恢复独占仍可推送", IntegratedAsync);
    }

    private static void Case(string name, Func<Task> run) =>
        TestHarness.Test(name, () => run().GetAwaiter().GetResult());

    private static TaskCompletionSource Completion() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task Done(Task task) => task.WaitAsync(TimeSpan.FromSeconds(5));
    private static string Values(PlayerDisplayBoundary boundary, int index)
    {
        var arguments = boundary.Playback.Calls[index].Arguments;
        Assert.Equal("script-message", arguments[0]);
        Assert.Equal(VideoWindowContract.PlayerDisplay, arguments[1]);
        Assert.Equal(5, arguments.Length);
        return string.Join('|', arguments.Skip(2));
    }

    private static async Task LatestAsync()
    {
        var boundary = new PlayerDisplayBoundary();
        var entered = Completion();
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var maximum = 0;
        boundary.Playback.Send = async _ =>
        {
            maximum = Math.Max(maximum, Interlocked.Increment(ref active));
            try
            {
                if (boundary.Playback.Calls.Count == 1)
                {
                    entered.TrySetResult();
                    return await release.Task;
                }
                return true;
            }
            finally { Interlocked.Decrement(ref active); }
        };
        var first = boundary.PushAsync();
        await Done(entered.Task);
        boundary.ShowFileInfo = boundary.ShowNetworkSpeed = boundary.IsMovieFileInfo = false;
        var second = boundary.PushAsync();
        boundary.ShowNetworkSpeed = true;
        var third = boundary.PushAsync();
        try
        {
            Assert.Equal(1, boundary.Playback.Calls.Count, "首笔完成前不能启动后续发送");
            Assert.False(second.IsCompleted);
            Assert.False(third.IsCompleted);
        }
        finally { release.TrySetResult(true); }
        await Done(Task.WhenAll(first, second, third));
        Assert.Equal(1, maximum);
        Assert.Equal(3, boundary.Playback.Calls.Count);
        Assert.Equal("yes|yes|yes", Values(boundary, 0));
        Assert.Equal("no|yes|no", Values(boundary, 1), "不发送入队时的旧快照");
        Assert.Equal("no|yes|no", Values(boundary, 2));
    }

    private static async Task ExpiredAsync(bool playback)
    {
        var boundary = new PlayerDisplayBoundary();
        var release = Completion();
        var blocker = boundary.HoldAsync(release.Task);
        var expired = boundary.PushAsync();
        if (playback) boundary.Playback.Generation++;
        else boundary.Playback.ActiveFileGeneration++;
        release.TrySetResult();
        await Done(Task.WhenAll(blocker, expired));
        Assert.Equal(0, boundary.Playback.Calls.Count);
        await Done(boundary.PushAsync());
        Assert.Equal(1, boundary.Playback.Calls.Count);
        Assert.Equal(boundary.Playback.Generation, boundary.Playback.Calls[0].Generation);
        Assert.Equal(boundary.Playback.ActiveFileGeneration, boundary.Playback.Calls[0].File);
    }

    private static async Task PipelineAsync()
    {
        var boundary = new PlayerDisplayBoundary();
        var release = Completion();
        var blocker = boundary.HoldAsync(release.Task);
        var expired = boundary.PushAsync();
        boundary.HeadlessPlayback = false;
        release.TrySetResult();
        await Done(Task.WhenAll(blocker, expired));
        Assert.Equal(0, boundary.Playback.Calls.Count);
        boundary.HeadlessPlayback = true;
        await Done(boundary.PushAsync());
        Assert.Equal(1, boundary.Playback.Calls.Count);
    }

    private static async Task FailureAsync()
    {
        var boundary = new PlayerDisplayBoundary();
        var sink = new RingBufferLogSink();
        Log.UseSink(sink);
        try
        {
            boundary.Playback.Send = _ => Task.FromResult(false);
            await Done(boundary.PushAsync());
            Assert.True(sink.Snapshot().Any(entry => entry.Level == LogLevel.Debug
                && entry.Message.Contains("未能送到视频窗", StringComparison.Ordinal)));
            boundary.Playback.Send = _ => throw new InvalidOperationException("display-send-failure");
            await Done(boundary.PushAsync());
            Assert.True(sink.Snapshot().Any(entry => entry.Level == LogLevel.Warn
                && entry.Detail?.Contains("display-send-failure", StringComparison.Ordinal) == true));
            boundary.Playback.Send = _ => Task.FromException<bool>(new IOException("display-async-failure"));
            await Done(boundary.PushAsync());
            Assert.Equal(2, sink.Snapshot().Count(entry => entry.Level == LogLevel.Warn));
            boundary.ShowFileInfo = false;
            boundary.Playback.Send = _ => Task.FromResult(true);
            await Done(boundary.PushAsync());
            Assert.Equal(4, boundary.Playback.Calls.Count);
            Assert.Equal("no|yes|yes", Values(boundary, 3));
        }
        finally { Log.UseSink(NullLogSink.Instance); }
    }

    private static async Task IntegratedAsync()
    {
        var boundary = new PlayerDisplayBoundary { HeadlessPlayback = false };
        await Done(boundary.PushAsync());
        Assert.Equal(0, boundary.Playback.Calls.Count);
        boundary.HeadlessPlayback = true;
        await Done(boundary.PushAsync());
        Assert.Equal(1, boundary.Playback.Calls.Count);
    }
}
