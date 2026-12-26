using Momoka.Infrastructure;

namespace Momoka.Shell;

// 只替换窗口生命周期。真实接单、子进程配对、首帧校验和作业回收均走生产代码，不占用桌面互斥。
internal sealed partial class DualScreenProbe
{
    internal static async Task<int> RunDispatchFixtureAsync()
    {
        var name = $@"Local\Momoka.DispatchFixture.{Environment.ProcessId}.";
        using var close = new EventWaitHandle(false, EventResetMode.ManualReset, name + "close");
        using var closed = new EventWaitHandle(false, EventResetMode.ManualReset, name + "closed");
        using var ran = new EventWaitHandle(false, EventResetMode.ManualReset, name + "ran");
        _dispatch = Dispatch.Open(["accounts"], "fixture");
        await WindowReadyAsync("fixture", 101);
        if (!close.WaitOne(5000)) return 2;
        WindowClosed();
        closed.Set();
        _dispatch.Finish();
        // 让外层同时核对用例确实开始过，且主进程给出正确的回执。
        return ran.WaitOne(0) ? 23 : 0;
    }

    internal static async Task<int> RunDispatchChildFixtureAsync(ProbePartner parent, string section)
    {
        var name = $@"Local\Momoka.DispatchFixture.{parent.ProcessId}.";
        using var close = EventWaitHandle.OpenExisting(name + "close");
        using var closed = EventWaitHandle.OpenExisting(name + "closed");
        using var ran = EventWaitHandle.OpenExisting(name + "ran");
        if (section == "person-layout") CloseParentWindow();
        try { await new DualScreenProbe(parent).ExchangeAsync(102); }
        catch (IOException) when (section == "person-layout") { return 1; } // 主屏拒绝许可，断开配对管道。
        ran.Set();
        if (section == "search-state") CloseParentWindow();
        await parent.Pipe.WriteAsync(BitConverter.GetBytes(System.Diagnostics.Stopwatch.GetTimestamp()));
        return 23;

        void CloseParentWindow()
        {
            close.Set();
            if (!closed.WaitOne(5000)) throw new TimeoutException("fixture did not close its window");
        }
    }

    private static class Program
    {
        internal static int Run(string[] args, AppPaths paths, string? migratedFrom, bool selfCheck) =>
            throw new InvalidOperationException("fixture must not start WinUI");
    }
}
