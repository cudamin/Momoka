using System.Diagnostics;
using System.Text;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>在本树测试进程的独立子进程中执行真运行器，不往外层套件混入预期失败或跳过。</summary>
internal static class TestHarnessTests
{
    public static void Register()
    {
        Test("测试目录：异常退出整目录清理，保留同级文件，重复释放不删重建路径", () =>
        {
            using var parent = new FixtureDirectory();
            var sibling = Path.Combine(parent.FullName, "keep.txt");
            File.WriteAllText(sibling, "keep");
            var child = new FixtureDirectory(parent.FullName);
            Assert.Throws<FormatException>(() =>
            {
                using (child)
                {
                    var nested = Directory.CreateDirectory(Path.Combine(child.FullName, "cache", "shaders"));
                    for (int i = 0; i < 64; i++) File.WriteAllText(Path.Combine(nested.FullName, $"{i}.txt"), "fixture");
                    throw new FormatException("模拟用例中断");
                }
            });
            Assert.False(Directory.Exists(child.FullName));
            Assert.Equal("keep", File.ReadAllText(sibling));
            Directory.CreateDirectory(child.FullName);
            child.Dispose();
            Assert.True(Directory.Exists(child.FullName));
        });

        Test("测试目录：一个目录被替换时仍回收其余目录，恢复身份后可重试", () =>
        {
            using var parent = new FixtureDirectory();
            using var scope = new FixtureDirectoryScope();
            var first = scope.Create(parent.FullName);
            var second = scope.Create(parent.FullName);
            var parked = Path.Combine(parent.FullName, "parked");
            Directory.Move(first.FullName, parked);
            Directory.CreateDirectory(first.FullName);
            Directory.SetCreationTimeUtc(first.FullName, OperatingSystem.IsWindows()
                ? Directory.GetCreationTimeUtc(parked) : DateTime.UtcNow.AddDays(-1));
            var error = Assert.Catch<AggregateException>(scope.Dispose);
            Assert.Equal(1, error.InnerExceptions.Count);
            Assert.True(Directory.Exists(first.FullName));
            Assert.False(Directory.Exists(second.FullName));
            Directory.Move(first.FullName, Path.Combine(parent.FullName, "replacement"));
            Directory.Move(parked, first.FullName);
            scope.Dispose();
            Assert.False(Directory.Exists(first.FullName));
        });

        Test("测试目录：拒绝清理被替换的目录", () =>
        {
            using var parent = new FixtureDirectory();
            var child = new FixtureDirectory(parent.FullName);
            var parked = Path.Combine(parent.FullName, "parked");
            Directory.Move(child.FullName, parked);
            Directory.CreateDirectory(child.FullName);
            Directory.SetCreationTimeUtc(child.FullName, OperatingSystem.IsWindows()
                ? Directory.GetCreationTimeUtc(parked) : DateTime.UtcNow.AddDays(-1));
            var keep = Path.Combine(child.FullName, "keep.txt");
            File.WriteAllText(keep, "replacement");
            Assert.Throws<InvalidOperationException>(child.Dispose);
            Assert.Equal("replacement", File.ReadAllText(keep));
            Directory.Move(child.FullName, Path.Combine(parent.FullName, "replacement"));
            Directory.Move(parked, child.FullName);
            child.Dispose();
        });

        if (OperatingSystem.IsWindows())
        {
            Test("测试目录：拒绝网络路径和联接祖先，不在指向的目录写入", () =>
            {
                Assert.Throws<IOException>(() => new FixtureDirectory(@"\\fixture.invalid\share"));
                using var temp = new FixtureDirectory();
                var target = Directory.CreateDirectory(Path.Combine(temp.FullName, "target"));
                LogProbeArtifactsTests.WithJunction(Path.Combine(temp.FullName, "link"), target.FullName, link =>
                {
                    Assert.Throws<InvalidOperationException>(() => new FixtureDirectory(Path.Combine(link, "child")));
                    Assert.False(target.EnumerateFileSystemInfos().Any());
                });
            });

            Test("测试目录：移出时遇短暂占用，句柄释放后同次清理成功", () =>
            {
                using var temp = new FixtureDirectory();
                var keep = Path.Combine(temp.FullName, "locked.txt");
                File.WriteAllText(keep, "keep");
                using var handle = File.Open(keep, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var retries = 0;
                var staged = 0;
                temp.Cleanup(_ => staged++, () =>
                {
                    retries++;
                    handle.Dispose();
                });
                Assert.True(retries is >= 1 and <= 4);
                Assert.Equal(1, staged);
                Assert.False(Directory.Exists(temp.FullName));
            });

            Test("测试目录：重试间目录被替换时拒绝移走新目录", () =>
            {
                using var parent = new FixtureDirectory();
                using var child = new FixtureDirectory(parent.FullName);
                var parked = Path.Combine(parent.FullName, "parked");
                var held = Path.Combine(child.FullName, "locked.txt");
                using var handle = File.Open(held, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var keep = Path.Combine(child.FullName, "keep.txt");
                Assert.Throws<InvalidOperationException>(() => child.Cleanup(null, () =>
                {
                    handle.Dispose();
                    Directory.Move(child.FullName, parked);
                    Directory.CreateDirectory(child.FullName);
                    File.WriteAllText(keep, "replacement");
                }));
                Assert.Equal("replacement", File.ReadAllText(keep));
                Directory.Move(child.FullName, Path.Combine(parent.FullName, "replacement"));
                Directory.Move(parked, child.FullName);
            });

            Test("测试目录：删除前整目录移出，失败还原且允许重试", () =>
            {
                using var temp = new FixtureDirectory();
                var keep = Path.Combine(temp.FullName, "keep.txt");
                File.WriteAllText(keep, "keep");
                var staged = string.Empty;
                Assert.Throws<IOException>(() => temp.Cleanup(path =>
                {
                    staged = path;
                    throw new IOException("模拟暂存完成后删除失败");
                }));
                Assert.True(Path.GetFileName(staged).StartsWith("$RZZFIX_", StringComparison.Ordinal));
                using var current = System.Security.Principal.WindowsIdentity.GetCurrent();
                Assert.Equal(Path.Combine(Path.GetPathRoot(keep)!, "$Recycle.Bin", current.User!.Value),
                    Path.GetDirectoryName(staged));
                Assert.False(Directory.Exists(staged));
                Assert.Equal("keep", File.ReadAllText(keep));
                var moved = false;
                temp.Cleanup(path => moved = !Directory.Exists(temp.FullName)
                    && Path.GetPathRoot(path) == Path.GetPathRoot(keep)
                    && File.ReadAllText(Path.Combine(path, "keep.txt")) == "keep");
                Assert.True(moved);
                Assert.False(Directory.Exists(temp.FullName));
            });
        }

        Test("测试目录：文件占用时保留剩余内容，释放后可重试", () =>
        {
            using var temp = new FixtureDirectory();
            var keep = Path.Combine(temp.FullName, "locked.txt");
            File.WriteAllText(keep, "locked");
            using (File.Open(keep, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var error = Assert.Catch<Exception>(temp.Dispose);
                Assert.True(error is IOException or UnauthorizedAccessException);
                Assert.True(File.Exists(keep));
            }
            Assert.Equal("locked", File.ReadAllText(keep));
            temp.Dispose();
            Assert.False(Directory.Exists(temp.FullName));
        });

        Test("测试运行器：异步完成后才执行后续用例", () =>
        {
            var result = RunFixture("async-success");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("共 2 项，通过 2，失败 0，跳过 0", result.Output);
        });
        foreach (var scenario in new[] { "async-failure", "async-cancel" })
        {
            Test("测试运行器：" + scenario + "归属失败且后项继续", () =>
            {
                var result = RunFixture(scenario);
                Assert.Equal(1, result.ExitCode);
                Assert.Contains("共 2 项，通过 1，失败 1，跳过 0", result.Output);
                Assert.Contains("通过  normal passes", result.Output);
            });
        }
        Test("测试运行器：运行中跳过不能同时计为通过，后续用例仍执行", () =>
        {
            var result = RunFixture("runtime-skip");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("共 2 项，通过 1，失败 0，跳过 1", result.Output);
            Assert.DoesNotContain("通过  runtime skipped", result.Output);
            Assert.Contains("跳过  runtime skipped", result.Output);
            Assert.Contains("通过  normal passes", result.Output);
        });

        Test("测试运行器：登记前跳过独立计数，总数等于三种结果之和", () =>
        {
            var result = RunFixture("registration-skip");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("共 2 项，通过 1，失败 0，跳过 1", result.Output);
            Assert.Contains("跳过  registered skipped", result.Output);
        });

        Test("测试运行器：正常用例全部通过且返回成功码", () =>
        {
            var result = RunFixture("normal");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("共 2 项，通过 2，失败 0，跳过 0", result.Output);
        });

        Test("测试运行器：抛异常只计失败并返回非零", () =>
        {
            var result = RunFixture("failure");
            Assert.Equal(1, result.ExitCode);
            Assert.Contains("共 2 项，通过 1，失败 1，跳过 0", result.Output);
            Assert.Contains("失败  normal failure", result.Output);
            Assert.Contains("fixture-error", result.Output);
        });

        Test("测试运行器：跳过后又抛异常时失败优先，不掩盖失败", () =>
        {
            var result = RunFixture("skip-then-failure");
            Assert.Equal(1, result.ExitCode);
            Assert.Contains("共 1 项，通过 0，失败 1，跳过 0", result.Output);
            Assert.DoesNotContain("跳过  skipped then failed", result.Output);
            Assert.Contains("失败  skipped then failed", result.Output);
        });

        Test("测试运行器：同一用例多次Skip只计一次，保留不同原因", () =>
        {
            var result = RunFixture("repeated-skip");
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("共 1 项，通过 0，失败 0，跳过 1", result.Output);
            Assert.Contains("missing first fixture", result.Output);
            Assert.Contains("missing second fixture", result.Output);
            Assert.DoesNotContain("通过  repeated skipped", result.Output);
        });

        Test("测试运行器：登记前和运行中跳过不影响后续正常与失败用例", () =>
        {
            var result = RunFixture("mixed");
            Assert.Equal(1, result.ExitCode);
            Assert.Contains("共 4 项，通过 1，失败 1，跳过 2", result.Output);
            Assert.DoesNotContain("通过  runtime skipped", result.Output);
            Assert.Contains("通过  normal passes", result.Output);
            Assert.Contains("失败  normal failure", result.Output);
        });
    }

    internal static int RunChild(string scenario)
    {
        Console.OutputEncoding = Encoding.UTF8;
        switch (scenario)
        {
            case "async-success":
                var completed = false;
                Test("async completes", async () =>
                {
                    await Task.Yield();
                    completed = true;
                });
                Test("observes async completion", () => Assert.True(completed));
                break;
            case "async-failure":
            case "async-cancel":
                Test("async fails", async () =>
                {
                    await Task.Yield();
                    if (scenario == "async-cancel") throw new OperationCanceledException("fixture-cancel");
                    throw new AssertionException("fixture-error");
                });
                RegisterPass();
                break;
            case "runtime-skip":
                RegisterRuntimeSkip();
                RegisterPass();
                break;
            case "registration-skip":
                Skip("registered skipped", "missing registered fixture");
                RegisterPass();
                break;
            case "normal":
                RegisterPass();
                Test("second passes", () => { });
                break;
            case "failure":
                RegisterFailure();
                RegisterPass();
                break;
            case "skip-then-failure":
                Test("skipped then failed", () =>
                {
                    Skip("skipped then failed", "missing fixture");
                    throw new InvalidOperationException("fixture-error");
                });
                break;
            case "repeated-skip":
                Test("repeated skipped", () =>
                {
                    Skip("repeated skipped", "missing first fixture");
                    Skip("repeated skipped", "missing first fixture");
                    Skip("repeated skipped", "missing second fixture");
                });
                break;
            case "mixed":
                Skip("registered skipped", "missing registered fixture");
                RegisterRuntimeSkip();
                RegisterPass();
                RegisterFailure();
                break;
            default:
                return 2;
        }
        return TestHarness.Run();
    }

    private static void RegisterRuntimeSkip() => Test("runtime skipped", () =>
        Skip("fixture substep", "missing local fixture"));

    private static void RegisterPass() => Test("normal passes", () => { });

    private static void RegisterFailure() => Test("normal failure", () =>
        throw new InvalidOperationException("fixture-error"));

    private static (int ExitCode, string Output) RunFixture(string scenario)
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
            info.ArgumentList.Add(typeof(TestHarnessTests).Assembly.Location);
        info.ArgumentList.Add("test-harness-fixture");
        info.ArgumentList.Add(scenario);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("未启动测试运行器夹具");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(15000))
        {
            // 仅关闭本用例刚创建的隔离测试子进程，不涉及应用或用户进程。
            process.Kill();
            throw new AssertionException("测试运行器夹具超时");
        }
        return (process.ExitCode, output.GetAwaiter().GetResult() + errors.GetAwaiter().GetResult());
    }
}
