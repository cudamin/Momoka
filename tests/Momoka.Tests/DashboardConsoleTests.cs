using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 内嵌控制台的启动兜底（2026-12-10）。这一组钉住的是「浏览器不给结果时页面还能不能说话」——
/// 编译器看不见、跑起来也不报错的那几条接线。
/// <para>
/// 现场：Chromium 渲染进程以 <c>exit=5</c>（<c>RESULT_CODE_INVALID_SANDBOX_STATE</c>）退出之后，
/// <c>AddScriptToExecuteOnDocumentCreatedAsync</c>、<c>ExecuteScriptAsync</c> 和导航全都永远不返回，
/// 页面停在加载态，15 秒看门狗也轮不上（它要到导航发起之后才启动）。于是有两件事必须成立：
/// 浏览器进程失败要有人接住并落定，启动与登记两条路要各自有上限。
/// </para>
/// </summary>
internal static class DashboardConsoleTests
{
    public static void Register()
    {
        Test("控制台接住浏览器进程失败并落定", () =>
        {
            var page = DashboardSource();
            // 订阅与退订成对，否则页面实例被死掉的 CoreWebView2 钉住。
            Assert.Contains("core.ProcessFailed += OnCoreProcessFailed;", page);
            Assert.Contains("core.ProcessFailed -= OnCoreProcessFailed;", page);

            var handler = Section(page, "private void OnCoreProcessFailed(");
            Assert.Contains("CoreWebView2ProcessFailedKind.RenderProcessExited => \"内嵌浏览器的渲染进程崩溃了\"", handler);
            Assert.Contains("CoreWebView2ProcessFailedKind.BrowserProcessExited => \"内嵌浏览器进程退出了\"", handler);
            // 落定 + 给出两条出路：崩了不能继续转圈。
            Assert.Contains("_settled = true;", handler);
            Assert.Contains("Show($\"{_error}。", handler);
            Assert.Contains("用浏览器打开", handler);
            // 已释放或已落定时不重复收尾。
            Assert.Contains("if (_released || _settled) return;", handler);
        });

        Test("免登录种子只有真登记上才算数", () =>
        {
            var page = DashboardSource();
            var seed = Section(page, "private async Task<bool> EnsureSignInSeedAsync(");
            // 超时与「该走网页自己登录」都返回 false，读数才能照实说「没注入」。
            Assert.Contains("catch (TimeoutException)", seed);
            Assert.Contains("这一趟按未注入继续", seed);
            Assert.Contains("return false;", seed);
            Assert.Contains("_seedConnection = connection;", seed);
            Assert.Contains("return true;", seed);

            // 调用处不得再无条件置真（原先那版超时返回后仍写「已注入」，报告在撒谎）。
            Assert.Contains("if (seeded) _seeded = true;", page);
            Assert.DoesNotContain("await EnsureSignInSeedAsync(core);\n                if (!Live) return;\n                _seeded = true;", page);
        });

        Test("启动与登记各有上限，超时不等于打不开", () =>
        {
            var page = DashboardSource();
            Assert.Contains("private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(8);", page);
            // 拉起浏览器与登记脚本两条都套同一个上限，且共用「超时后接住还挂着的那次调用」的包装。
            Assert.Contains("await AwaitBrowserAsync(Web.EnsureCoreWebView2Async(environment).AsTask(), _lifetime.Token);", page);
            Assert.Contains("core.AddScriptToExecuteOnDocumentCreatedAsync(EmbyWebConsole.SignInScript(connection)).AsTask(),", page);
            Assert.Contains("private static async Task<T> AwaitBrowserAsync<T>(Task<T> call, CancellationToken token)", page);
            Assert.Contains("private static async Task AwaitBrowserAsync(Task call, CancellationToken token)", page);
            Assert.Contains("_ = call.ContinueWith(static task => _ = task.Exception, TaskScheduler.Default);", page);
            // 超时走自己的分支，给的是「重开一次」而不是 WebView2 的英文异常文案。
            Assert.Contains("catch (TimeoutException)", page);
            Assert.Contains("内嵌浏览器 {StartupTimeout.TotalSeconds:0} 秒没有回应", page);
            Assert.Contains("关掉设置窗口重开一次", page);
        });
    }

    private static string DashboardSource()
    {
        var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
        return File.ReadAllText(Path.Combine(views, "DashboardPage.xaml.cs"))
            + "\n" + File.ReadAllText(Path.Combine(views, "DashboardPage.Navigation.cs"));
    }

    /// <summary>从一个方法签名截到下一个方法签名之前；只用于读源码契约。</summary>
    private static string Section(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"源码里找不到 {signature}");
        var rest = source[(start + signature.Length)..];
        var end = rest.IndexOf("\n    private ", StringComparison.Ordinal);
        return end < 0 ? rest : rest[..end];
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return directory!.FullName;
    }
}
