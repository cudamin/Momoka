using Momoka.Configuration;
using Momoka.Mpv;
using System.Text.Json;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class DanmakuCadenceTests
{
    internal static void Register()
    {
        Case("弹幕时序：临时显示节拍在真实Swap逐片设置之前交接且仍复用窗口", ActiveCadenceHandsOffSwapAsync);
        Case("弹幕时序：释放节拍后真实Swap仍可复用", ReleasedCadenceAllowsSwapAsync);
        Case("弹幕时序：交接标记被拒绝时不写新票也不执行用户时序命令", RejectedHandoffAsync);
        Case("弹幕时序：显式同值属性写在native写入之前阻断Lua恢复", SameValuePropertyAsync);
        Case("弹幕时序：同值set及相对命令在native执行之前标记用户所有权", TimingCommandsAsync);
        Case("弹幕时序：旧片排队属性与命令不能给下一片写阻断标记", QueuedCommandsRejectStaleFileAsync);
        Case("弹幕时序：取消命令不写阻断标记", CanceledCommandAsync);
        Case("弹幕时序：用户时序命令失败归还恢复权且后续有效选择不回滚", FailedUserCommandAsync);
        Case("弹幕时序：用户时序属性写败归还恢复权", FailedUserPropertyAsync);
        Case("弹幕时序：命令异常退出归还恢复权并保留既有接管", FailedUserCommandExceptionAsync);
        Case("弹幕时序：事务标记被拒绝不得执行用户时序选择", RejectedPendingAsync);
        Case("弹幕时序：旧命令失败收尾先于排队换片且不覆盖新票接管", FailedCommandBeforeSwapAsync);
        Case("弹幕时序：SVP消息读取当前会话，后改设置不撤销其保护", SvpSessionMessageAsync);
    }

    private static void Case(string name, Func<Task> run) => Test(name, () => run().GetAwaiter().GetResult());

    private static async Task ActiveCadenceHandsOffSwapAsync()
    {
        foreach (var nextMode in new[] { "audio", "display-vdrop" })
        {
            await using var fixture = new HandleFixture();
            fixture.Native.Values[MpvDanmaku.CadenceActiveProperty] = "yes";
            fixture.Native.Values["video-sync"] = "display-vdrop";
            var request = HandleFixture.Request("B") with
            {
                PlayerOptions = [new("video-sync", nextMode)]
            };
            fixture.Native.AfterWrite = (name, _) =>
            {
                if (name != "video-sync") return;
                Assert.Equal("yes", fixture.Native.Values.GetValueOrDefault(MpvDanmaku.CadenceBlockedProperty));
            };
            fixture.Handle.HandOver();
            Assert.True(await fixture.Handle.SwapToAsync(request, default));
            Assert.Equal(MpvDanmaku.CadenceBlockedProperty, fixture.Native.PropertyWrites[0]);
            Assert.Equal(nextMode, fixture.Native.Values["video-sync"]);
            Assert.Equal("B", fixture.Native.File);
        }
    }

    private static async Task ReleasedCadenceAllowsSwapAsync()
    {
        await using var fixture = new HandleFixture();
        fixture.Native.Values[MpvDanmaku.CadenceActiveProperty] = "no";
        await fixture.SwapAsync();
        Assert.Equal("B", fixture.Native.File);
    }

    private static async Task RejectedHandoffAsync()
    {
        await using var fixture = new HandleFixture();
        fixture.Native.RejectProperty = MpvDanmaku.CadenceBlockedProperty;
        await fixture.Handle.SetPropertyAsync("video-sync", "display-vdrop", default);
        Assert.False(await fixture.Handle.CommandAsync(["set", "video-sync", "display-vdrop"], default));
        fixture.Handle.HandOver();
        Assert.False(await fixture.Handle.SwapToAsync(HandleFixture.Request("B"), default));
        Assert.True(fixture.Native.PropertyWrites.All(name => name == MpvDanmaku.CadencePendingProperty),
            "接管标记失败时仅允许收尾本次pending，不写新票属性");
        Assert.False(MpvAnalysis.IsTrue(fixture.Native.Values.GetValueOrDefault(MpvDanmaku.CadencePendingProperty)));
        Assert.Equal(0, fixture.Native.Commands.Count);
        Assert.Equal("A", fixture.Native.File);
    }

    private static async Task SameValuePropertyAsync()
    {
        await using var fixture = new HandleFixture();
        fixture.Native.Values["video-sync"] = "display-vdrop";
        fixture.Native.Values[MpvDanmaku.CadenceActiveProperty] = "yes";
        fixture.Native.AfterWrite = (name, _) =>
        {
            if (name != "video-sync") return;
            Assert.Equal("yes", fixture.Native.Values.GetValueOrDefault(MpvDanmaku.CadenceBlockedProperty),
                "同值写也必须先把Lua恢复权交还用户");
            Assert.Equal("yes", fixture.Native.Values.GetValueOrDefault(MpvDanmaku.CadencePendingProperty));
        };
        await fixture.Handle.SetPropertyAsync("video-sync", "display-vdrop", default);
        Assert.Equal(MpvDanmaku.CadencePendingProperty, fixture.Native.PropertyWrites[0]);
        Assert.Equal(MpvDanmaku.CadenceBlockedProperty, fixture.Native.PropertyWrites[1]);
        Assert.Equal("video-sync", fixture.Native.PropertyWrites[2]);
        Assert.Equal("no", fixture.Native.Values[MpvDanmaku.CadencePendingProperty]);
        Assert.Equal("display-vdrop", fixture.Native.Values["video-sync"]);
    }

    private static async Task TimingCommandsAsync()
    {
        foreach (var command in new[]
        {
            new[] { "set", "video-sync", "display-vdrop" },
            new[] { "cycle", "video-sync" },
            new[] { "cycle-values", "video-sync", "audio", "display-vdrop" },
            new[] { "add", "video-sync", "1" },
            new[] { "multiply", "video-sync", "1" }
        })
        {
            await using var fixture = new HandleFixture();
            fixture.Native.Values["video-sync"] = "display-vdrop";
            fixture.Native.Result = _ =>
            {
                Assert.Equal("yes", fixture.Native.Values.GetValueOrDefault(MpvDanmaku.CadenceBlockedProperty),
                    "标记必须位于实际native命令之前");
                Assert.Equal("yes", fixture.Native.Values.GetValueOrDefault(MpvDanmaku.CadencePendingProperty));
                return 0;
            };
            Assert.True(await fixture.Handle.CommandForFileAsync(fixture.NativeGeneration, command, default));
            Assert.Equal(1, fixture.Native.PropertyWrites.Count(name => name == MpvDanmaku.CadenceBlockedProperty));
            Assert.Equal(2, fixture.Native.PropertyWrites.Count(name => name == MpvDanmaku.CadencePendingProperty));
            Assert.Equal("no", fixture.Native.Values[MpvDanmaku.CadencePendingProperty]);
            Assert.Equal(string.Join('|', command), string.Join('|', fixture.Native.Commands.Single().Arguments));
        }
        await using var unrelated = new HandleFixture();
        Assert.True(await unrelated.Handle.CommandAsync(["set", "scale", "lanczos"], default));
        Assert.False(unrelated.Native.PropertyWrites.Contains(MpvDanmaku.CadenceBlockedProperty));
    }

    private static async Task QueuedCommandsRejectStaleFileAsync()
    {
        await using var fixture = new HandleFixture();
        Task<bool>? command = null;
        Task? property = null;
        Task<bool>? swap = null;
        fixture.Gate.Run(() =>
        {
            command = fixture.Handle.CommandForFileAsync(fixture.NativeGeneration, ["set", "video-sync", "display-vdrop"], default);
            property = fixture.Handle.SetPropertyAsync("video-sync", "display-vdrop", default);
            fixture.Handle.HandOver();
            swap = fixture.Handle.SwapToAsync(HandleFixture.Request("B"), default);
            Assert.True(swap.IsCompletedSuccessfully);
            return true;
        });
        Assert.True(await swap!);
        Assert.False(await command!);
        await property!;
        Assert.Equal(1, fixture.Native.PropertyWrites.Count(name => name == MpvDanmaku.CadenceBlockedProperty),
            "只有换片本身的交接可以写标记，旧代次不能追加");
        Assert.Equal(0, fixture.Native.Commands.Count(entry => entry.Arguments.ElementAtOrDefault(1) == "video-sync"));
    }

    private static async Task CanceledCommandAsync()
    {
        await using var fixture = new HandleFixture();
        using var cancellation = new CancellationTokenSource();
        Task<bool>? command = null;
        fixture.Gate.Run(() =>
        {
            command = fixture.Handle.CommandAsync(["set", "video-sync", "display-vdrop"], cancellation.Token);
            cancellation.Cancel();
            return true;
        });
        try { await command!; throw new AssertionException("执行前取消应传播"); }
        catch (OperationCanceledException) { }
        Assert.False(fixture.Native.PropertyWrites.Contains(MpvDanmaku.CadenceBlockedProperty));
        Assert.False(fixture.Native.PropertyWrites.Contains(MpvDanmaku.CadencePendingProperty));
    }

    private static async Task SvpSessionMessageAsync()
    {
        await using var fixture = new ServiceFixture();
        fixture.Settings.Mpv.SvpEnabled = true;
        fixture.Settings.Mpv.SvpVapourSynthPath = "anonymous-local-component";
        await fixture.StartAsync();
        fixture.Settings.Mpv.SvpEnabled = false;
        using var options = JsonDocument.Parse(MpvDanmaku.RenderOptions(new DanmakuSettings(), 0, fixture.Service.PlayingWithSvp));
        Assert.True(options.RootElement.GetProperty("preserveVideoSync").GetBoolean());
        Assert.True(fixture.Service.PlayingWithSvp);
    }

    private static async Task FailedUserCommandAsync()
    {
        await using var fixture = new HandleFixture();
        fixture.Native.Values["video-sync"] = "display-vdrop";
        fixture.Native.Values[MpvDanmaku.CadenceActiveProperty] = "yes";
        fixture.Native.Result = _ => -12;
        Assert.False(await fixture.Handle.CommandAsync(["set", "video-sync", "invalid-anonymous-mode"], default));
        Assert.False(MpvAnalysis.IsTrue(fixture.Native.Values.GetValueOrDefault(MpvDanmaku.CadenceBlockedProperty)),
            "失败选择不得撤销Lua原有恢复权");
        Assert.False(MpvAnalysis.IsTrue(fixture.Native.Values.GetValueOrDefault(MpvDanmaku.CadencePendingProperty)));
        Assert.Equal("display-vdrop", fixture.Native.Values["video-sync"]);
        fixture.Native.Result = _ => 0;
        Assert.True(await fixture.Handle.CommandAsync(["set", "video-sync", "display-resample"], default));
        Assert.True(MpvAnalysis.IsTrue(fixture.Native.Values.GetValueOrDefault(MpvDanmaku.CadenceBlockedProperty)));
        Assert.Equal("display-resample", fixture.Native.Values["video-sync"]);
    }

    private static async Task FailedUserPropertyAsync()
    {
        await using var fixture = new HandleFixture();
        fixture.Native.Values["video-sync"] = "display-vdrop";
        fixture.Native.Values[MpvDanmaku.CadenceActiveProperty] = "yes";
        fixture.Native.RejectProperty = "video-sync";
        await fixture.Handle.SetPropertyAsync("video-sync", "display-resample", default);
        Assert.False(MpvAnalysis.IsTrue(fixture.Native.Values.GetValueOrDefault(MpvDanmaku.CadenceBlockedProperty)),
            "被拒绝的属性写不得留下接管标记");
        Assert.False(MpvAnalysis.IsTrue(fixture.Native.Values.GetValueOrDefault(MpvDanmaku.CadencePendingProperty)));
        Assert.Equal("display-vdrop", fixture.Native.Values["video-sync"]);
    }

    private static async Task FailedUserCommandExceptionAsync()
    {
        foreach (var alreadyBlocked in new[] { false, true })
        {
            await using var fixture = new HandleFixture();
            fixture.Native.Values["video-sync"] = "display-vdrop";
            fixture.Native.Values[MpvDanmaku.CadenceBlockedProperty] = alreadyBlocked ? "yes" : "no";
            fixture.Native.Result = _ => throw new InvalidOperationException("anonymous native boundary failure");
            try
            {
                await fixture.Handle.CommandAsync(["set", "video-sync", "audio"], default);
                throw new AssertionException("实际命令异常应传播");
            }
            catch (InvalidOperationException) { }
            Assert.Equal(alreadyBlocked, MpvAnalysis.IsTrue(fixture.Native.Values.GetValueOrDefault(MpvDanmaku.CadenceBlockedProperty)),
                "失败不得丢失或伪造之前的接管");
            Assert.False(MpvAnalysis.IsTrue(fixture.Native.Values.GetValueOrDefault(MpvDanmaku.CadencePendingProperty)));
            Assert.Equal("display-vdrop", fixture.Native.Values["video-sync"]);
        }
    }

    private static async Task RejectedPendingAsync()
    {
        await using var fixture = new HandleFixture();
        fixture.Native.RejectProperty = MpvDanmaku.CadencePendingProperty;
        await fixture.Handle.SetPropertyAsync("video-sync", "display-vdrop", default);
        Assert.False(await fixture.Handle.CommandAsync(["set", "video-sync", "display-vdrop"], default));
        Assert.Equal(0, fixture.Native.Commands.Count);
        Assert.Equal(0, fixture.Native.PropertyWrites.Count);
    }

    private static async Task FailedCommandBeforeSwapAsync()
    {
        await using var fixture = new HandleFixture();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Native.Values["video-sync"] = "display-vdrop";
        fixture.Native.Result = _ =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new AssertionException("未释放匿名时序命令");
            return -12;
        };
        var command = fixture.Handle.CommandAsync(["set", "video-sync", "invalid-anonymous-mode"], default);
        Task<bool>? swap = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Handle.HandOver();
            swap = Task.Run(async () => await fixture.Handle.SwapToAsync(HandleFixture.Request("B") with
            {
                PlayerOptions = [new("video-sync", "audio")]
            }, default));
        }
        finally { release.Set(); }
        Assert.False(await command);
        Assert.True(await swap!);
        Assert.Equal("B", fixture.Native.File);
        Assert.Equal("audio", fixture.Native.Values["video-sync"]);
        Assert.Equal("yes", fixture.Native.Values[MpvDanmaku.CadenceBlockedProperty],
            "旧命令失败收尾不得取消新票交接");
        Assert.Equal("no", fixture.Native.Values[MpvDanmaku.CadencePendingProperty]);
    }
}
