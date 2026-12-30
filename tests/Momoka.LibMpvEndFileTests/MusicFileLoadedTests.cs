using Momoka.Mpv;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MusicFileLoadedTests
{
    internal static void Register(Action<string, Func<Task>> test)
    {
        test("音乐原生事件：有效纯音频加载发布状态，不启动视频窗口", async () =>
        {
            await using var f = new HandleFixture(audioOnly: true);
            f.Native.Text["vid"] = "no";
            f.Native.Flags["demuxer-via-network"] = true;

            Assert.False(f.Handle.Status.Loaded);
            Assert.False(f.Dispatch(LibMpvNative.EventFileLoaded));

            Assert.True(f.Handle.Status.Loaded);
            Assert.True(f.Handle.Status.NetworkSource);
            Assert.Equal(0, f.Handle.Status.Chapters!.Count);
            Assert.False(f.Field<bool>("_windowHeld"));
            Assert.Null(f.Handle.PictureInHostWindow);
            Assert.Equal(1, f.Published.Count);
            Assert.True(f.Published.Single().Loaded);
            Assert.True(f.Native.Reads.SequenceEqual(["demuxer-via-network"]), "纯音频仍读取网络身份，不读取视频轨或章节");
            Assert.Equal(0, f.Native.Writes.Count, "纯音频不写 force-window 或其他视频属性");
            Assert.Equal(0, f.Native.Commands.Count);
        });

        foreach (var loadedBeforeDestroy in new[] { false, true })
        {
            var state = loadedBeforeDestroy ? "加载后" : "首次加载前";
            test($"音乐原生事件：{state}销毁后拒绝迟到 FileLoaded，不读取或发布", async () =>
            {
                await using var f = new HandleFixture(audioOnly: true);
                f.Native.Flags["demuxer-via-network"] = true;
                if (loadedBeforeDestroy) f.Dispatch(LibMpvNative.EventFileLoaded);
                await f.DisposeAsync();
                var status = f.Handle.Status;
                var published = f.Published.Count;
                var reads = f.Native.Reads.Count;
                var writes = f.Native.Writes.Count;
                var commands = f.Native.Commands.Count;

                Assert.True(f.Field<LibMpvLifetimeGate>("_apiGate").IsDestroyed);
                Assert.False(f.Dispatch(LibMpvNative.EventFileLoaded));

                Assert.Equal(loadedBeforeDestroy, f.Handle.Status.Loaded);
                Assert.Equal(status, f.Handle.Status);
                Assert.False(f.Handle.Status.NetworkSource);
                Assert.False(f.Field<bool>("_windowHeld"));
                Assert.Equal(published, f.Published.Count);
                Assert.Equal(reads, f.Native.Reads.Count);
                Assert.Equal(writes, f.Native.Writes.Count);
                Assert.Equal(commands, f.Native.Commands.Count);
                Assert.Equal(1, f.Native.DestroyCalls);
                Assert.False(f.Native.Writes.Contains("force-window"));
            });
        }
    }
}
