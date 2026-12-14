using System.Diagnostics;
using System.Text;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>执行实际入口；旧代码误进默认套件时只停止本用例刚启动的子进程。</summary>
internal static class TestEntryPointTests
{
    internal static void Register()
    {
        string[][] invalid =
        [
            ["unknown-fixture"],
            [""],
            ["verification-harness-fixture", "extra"],
            ["startup-state-contract-fixture"],
            ["startup-state-contract-fixture", "missing.dll"],
            ["startup-state-contract-fixture", "missing.dll", "missing-root", "wrong-tail"],
            ["verification-harness-fixture", "desired-invariants"],
            ["startup-state-contract-fixture", "missing.dll", "missing-root", "desired-invariants", "extra"],
            ["--list-groups", "extra"],
            ["--group"],
            ["--group", ""],
            ["--group", "budgetcachetests"],
            ["--group", "BudgetCacheTests", "MissingGroup"],
            ["--group", "BudgetCacheTests", "BudgetCacheTests"],
            ["--group", "budget-cache-fixture"]
        ];
        foreach (var arguments in invalid)
        {
            Test("测试入口：错误参数拒绝且不执行默认套件 " + string.Join('|', arguments), async () =>
            {
                var result = await RunChildAsync(arguments);
                Assert.False(result.DefaultStarted, "非空错误参数启动了默认套件");
                Assert.Equal(2, result.ExitCode);
                Assert.DoesNotContain("Momoka Core 测试", result.Output);
                Assert.False(result.Output.Split('\n').Any(line => line.TrimStart().StartsWith("共 ", StringComparison.Ordinal)),
                    "错误参数输出不能包含默认套件汇总行");
            });
        }
        foreach (var name in new[] { "startup-state-contract-fixture", "startup-reapply-notice-fixture", "settings-screenshot-restore-fixture" })
        {
            Test("测试入口：兼容尾参仍进入原契约并拒绝缺失程序集 " + name, async () =>
            {
                var result = await RunChildAsync([name, "missing.dll", "missing-root", "desired-invariants"]);
                Assert.False(result.DefaultStarted, "文档兼容尾参退回了默认套件");
                Assert.Equal(1, result.ExitCode, "入口必须执行原夹具的输入拒绝，不将缺失程序集当通过");
                Assert.DoesNotContain("Momoka Core 测试", result.Output);
                Assert.False(result.Output.Split('\n').Any(line => line.TrimStart().StartsWith("共 ", StringComparison.Ordinal)),
                    "兼容尾参输出不能包含默认套件汇总行");
                Assert.True(result.Output.Length > 0);
            });
        }

        Test("测试入口：只列普通组的名称，保留全量登记顺序", async () =>
        {
            var result = await RunChildAsync(["--list-groups"]);
            Assert.Equal(0, result.ExitCode);
            Assert.False(result.DefaultStarted);
            var groups = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(groups.Length, groups.Distinct(StringComparer.Ordinal).Count());
            int budget = Array.IndexOf(groups, nameof(BudgetCacheTests));
            int prefix = Array.IndexOf(groups, nameof(AlphaPrefixTests));
            Assert.True(budget >= 0 && prefix > budget);
            Assert.True(groups.Contains(nameof(ReviewFoundationTests), StringComparer.Ordinal));
            Assert.False(groups.Contains(nameof(SignInServerBindingTests), StringComparer.Ordinal));
            Assert.DoesNotContain("budget-cache-fixture", result.Output);
            Assert.DoesNotContain("共 ", result.Output);
        });

        Test("测试入口：单组和旧专项执行同一批版本体积用例", async () =>
        {
            var selected = await RunChildAsync(["--group", nameof(MediaSourceSizeTests)]);
            var legacy = await RunChildAsync(["media-source-size-fixture"]);
            Assert.Equal(0, selected.ExitCode);
            Assert.Equal(0, legacy.ExitCode);
            Assert.False(selected.DefaultStarted);
            Assert.False(legacy.DefaultStarted);
            Assert.Contains("通过  版本体积：飞牛保留超过 double 精确范围的整数，不截断字节", selected.Output);
            Assert.Equal(legacy.Output.Split("，用时 ", StringSplitOptions.None)[0],
                selected.Output.Split("，用时 ", StringSplitOptions.None)[0]);
        });

        Test("测试入口：多组只执行选中的用例并遵照传入顺序", async () =>
        {
            static async Task<string[]> RunGroupsAsync(params string[] groups)
            {
                var result = await RunChildAsync(["--group", .. groups]);
                Assert.False(result.DefaultStarted);
                Assert.Equal(0, result.ExitCode);
                var passed = result.Output.Split('\n').Where(line => line.StartsWith("  通过  ", StringComparison.Ordinal)).ToArray();
                Assert.True(passed.Length > 0);
                Assert.Contains($"共 {passed.Length} 项，通过 {passed.Length}，失败 0，跳过 0", result.Output);
                return passed;
            }

            // 单组结果决定完整顺序，另核对两端的预期用例。
            const string alpha = nameof(AlphaPrefixTests);
            const string budget = nameof(BudgetCacheTests);
            var alphaOnly = await RunGroupsAsync(alpha);
            var budgetOnly = await RunGroupsAsync(budget);
            Assert.False(alphaOnly.Intersect(budgetOnly, StringComparer.Ordinal).Any(), "两个测试组应有独立的用例名单");
            var forward = await RunGroupsAsync(alpha, budget);
            Assert.Contains("通过  字母条首字：", forward[0]);
            Assert.Contains("通过  预算缓存：", forward[^1]);
            var reverse = await RunGroupsAsync(budget, alpha);
            Assert.True(forward.SequenceEqual(alphaOnly.Concat(budgetOnly), StringComparer.Ordinal), "先执行字母组，再执行预算缓存组");
            Assert.True(reverse.SequenceEqual(budgetOnly.Concat(alphaOnly), StringComparer.Ordinal), "反向传入两组时必须反过来执行");
        });
    }

    private static async Task<(int ExitCode, string Output, bool DefaultStarted)> RunChildAsync(string[] arguments)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("缺少测试宿主路径");
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = AppContext.BaseDirectory
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(TestEntryPointTests).Assembly.Location);
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("未启动测试入口子进程");
        var defaultStarted = false;
        async Task<string> ReadOutputAsync()
        {
            var output = new StringBuilder();
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                output.AppendLine(line);
                if (line == "Momoka Core 测试")
                {
                    defaultStarted = true;
                    if (!process.HasExited) process.Kill();
                }
            }
            return output.ToString();
        }
        var outputTask = ReadOutputAsync();
        var errorsTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
            throw new AssertionException("本用例测试入口子进程超时");
        }
        return (process.ExitCode, await outputTask + await errorsTask, defaultStarted);
    }
}
