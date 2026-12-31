using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main(string[] args)
    {
#if !R042_LEGACY
        if (args is ["shell-probe"])
        {
            ShellProbeContractTests.Register();
            return Run();
        }
#endif
        Test("AniBT 匿名设置通过生产服务读取暂停原因，不访问本机文件", () =>
        {
            var store = new Momoka.Configuration.SettingsStore(new Momoka.Infrastructure.AppPaths(AppContext.BaseDirectory), null!);
            using var service = new Momoka.Services.SettingsService(store, new Momoka.Configuration.AppSettings());
            Momoka.Services.ISettingsService reader = service;
            foreach (var reason in Enum.GetValues<Momoka.Configuration.SettingsSavePause>())
            {
                store.SavePause = reason;
                Assert.Equal(reason, reader.SavePause);
            }
            Assert.Equal(0, store.SaveCalls);
            Assert.Equal(0, store.ForbiddenAccesses);
        });
        Test("PERF 集成：AniBT 设置IO端点拒绝全部延迟保存API，不借新队列触碰文件", () =>
        {
            var store = new Momoka.Configuration.SettingsStore(new Momoka.Infrastructure.AppPaths(System.AppContext.BaseDirectory), null!);
            Assert.Throws<InvalidOperationException>(() => store.RegisterDeferredChange());
            Assert.Throws<InvalidOperationException>(() => _ = store.PendingVersion);
            Assert.Throws<InvalidOperationException>(() => store.CapturePendingSave(new Momoka.Configuration.AppSettings()));
            Assert.Throws<InvalidOperationException>(() => store.TrySaveSnapshot(null!));
            Assert.Throws<InvalidOperationException>(() => store.ReportPendingSaveFailure(new InvalidOperationException("fixture")));
            Assert.Equal(0, store.SaveCalls);
            Assert.Equal(5, store.ForbiddenAccesses);
        });
        CoreSourceContractTests.Register();
#if !R042_LEGACY
        CallerSourceContractTests.Register();
        ShellProbeContractTests.Register();
#endif
        return Run();
    }

    internal static void AsyncCase(string name, Func<UiQueue, Task> run) => Test(name, () =>
    {
        using var queue = new UiQueue();
        queue.Run(() => run(queue));
    });
}
