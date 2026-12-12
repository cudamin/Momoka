using System.Diagnostics;

namespace Momoka.Tests;

/// <summary>
/// A hand-rolled runner. The NuGet cache on this machine was empty when the suite started, so xUnit was
/// not an option; it has stayed this way because the project still needs no package references at all —
/// <c>dotnet run</c> is the runner, and the SDK pinned in <c>global.json</c> is the only requirement.
/// </summary>
internal static partial class TestHarness
{
    private static readonly List<(string Name, Action Run)> Cases = [];
    private static readonly List<string> Skips = [];
    private static List<string>? _currentSkipReasons;

    public static void Test(string name, Action run) => Cases.Add((name, run));

    /// <summary>把本机临时目录映射到回环管理共享；没有可用共享时返回 null，由调用方登记跳过。</summary>
    public static string? LoopbackShare(string localPath)
    {
        var root = Path.GetPathRoot(localPath);
        if (root is not { Length: 3 } || !char.IsAsciiLetter(root[0]) || root[1] != ':') return null;
        var unc = @"\\localhost\" + char.ToUpperInvariant(root[0]) + "$" + localPath[2..];
        try { return Directory.Exists(unc) ? unc : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>登记前记录独立跳过项；运行中归属当前用例，不把一次用例同时算作通过和跳过。</summary>
    public static void Skip(string name, string reason)
    {
        if (_currentSkipReasons is { } reasons)
        {
            if (!reasons.Contains(reason, StringComparer.Ordinal)) reasons.Add(reason);
            return;
        }
        Skips.Add($"{name} —— {reason}");
    }

    public static int Run()
    {
        var failures = new List<(string Name, Exception Error)>();
        var skipped = new List<string>(Skips);
        var passed = 0;
        var stopwatch = Stopwatch.StartNew();

        foreach (var (name, run) in Cases)
        {
            _currentSkipReasons = [];
            try
            {
                run();
                if (_currentSkipReasons.Count > 0)
                    skipped.Add($"{name} —— {string.Join("；", _currentSkipReasons)}");
                else
                {
                    passed++;
                    Console.WriteLine($"  通过  {name}");
                }
            }
            catch (Exception error)
            {
                failures.Add((name, error));
                Console.WriteLine($"  失败  {name}");
            }
            finally
            {
                // 失败优先：即使该用例先登记过跳过，也不能把随后的异常降级为跳过。
                _currentSkipReasons = null;
            }
        }

        foreach (var skip in skipped) Console.WriteLine($"  跳过  {skip}");

        Console.WriteLine();
        foreach (var (name, error) in failures)
        {
            Console.WriteLine($"── {name}");
            Console.WriteLine(error is AssertionException ? error.Message : error.ToString());
            Console.WriteLine();
        }

        var total = passed + failures.Count + skipped.Count;
        Console.WriteLine($"共 {total} 项，通过 {passed}，失败 {failures.Count}，跳过 {skipped.Count}，用时 {stopwatch.ElapsedMilliseconds} ms");
        // 保留可选夹具缺失时退出 0 的既有契约；跳过仍必须单列，不能称为必需检查通过。
        return failures.Count == 0 ? 0 : 1;
    }

    /// <summary>读取 ViewModel 主文件与同族 partial：主文件在前、partial 按文件名排序；源码文本检查用。</summary>
    public static string ViewModelSource(string root, string fileName)
    {
        var directory = Path.Combine(root, "src", "Momoka.Shell", "ViewModels");
        var partials = Directory.GetFiles(directory, Path.GetFileNameWithoutExtension(fileName) + ".*.cs")
            .OrderBy(path => path, StringComparer.Ordinal);
        var files = new[] { Path.Combine(directory, fileName) }.Concat(partials);
        return string.Join("\n", files.Select(path => File.ReadAllText(path).Replace("\r\n", "\n")));
    }
}

internal sealed class AssertionException(string message) : Exception(message);

internal static class Assert
{
    public static void True(bool condition, string message = "")
    {
        if (!condition) throw new AssertionException($"期望为真：{message}");
    }

    public static void False(bool condition, string message = "") => True(!condition, message);

    public static void Equal<T>(T expected, T actual, string message = "")
    {
        if (EqualityComparer<T>.Default.Equals(expected, actual)) return;
        throw new AssertionException($"期望 <{Describe(expected)}>，实际 <{Describe(actual)}>{(message.Length > 0 ? $"（{message}）" : "")}");
    }

    public static void Null(object? value, string message = "")
    {
        if (value is not null) throw new AssertionException($"期望为 null，实际 <{Describe(value)}> {message}");
    }

    public static void NotNull(object? value, string message = "")
    {
        if (value is null) throw new AssertionException($"期望非 null：{message}");
    }

    public static void Contains(string expectedSubstring, string? actual, string message = "")
    {
        if (actual is null) throw new AssertionException($"期望包含 <{expectedSubstring}>，实际 null {message}");
        if (actual.Contains(expectedSubstring, StringComparison.Ordinal)) return;
        throw new AssertionException($"期望包含 <{expectedSubstring}>，实际 <{Truncate(actual)}> {message}");
    }

    public static void DoesNotContain(string unexpected, string? actual, string message = "")
    {
        if (actual is null) throw new AssertionException($"期望不包含 <{unexpected}>，实际 null {message}");
        if (!actual.Contains(unexpected, StringComparison.Ordinal)) return;
        throw new AssertionException($"期望不包含 <{unexpected}>，实际 <{Truncate(actual)}> {message}");
    }

    public static void Throws<TException>(Action action, string message = "") where TException : Exception =>
        Catch<TException>(action, message);

    /// <summary>
    /// 同 <see cref="Throws{TException}"/>，但把抓到的那个异常交回来 —— 有些断言要看它里面那句话，而那句话正是
    /// 用户唯一看得见的东西（见 <c>Failure.Describe</c>）。
    /// </summary>
    public static TException Catch<TException>(Action action, string message = "") where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException expected)
        {
            return expected;
        }
        catch (Exception error)
        {
            throw new AssertionException($"期望抛出 {typeof(TException).Name}，实际抛出 {error.GetType().Name} {message}");
        }

        throw new AssertionException($"期望抛出 {typeof(TException).Name}，但没有抛出 {message}");
    }

    private static string Describe<T>(T value) => value switch
    {
        null => "null",
        string text => Truncate(text),
        _ => value.ToString() ?? "?"
    };

    private static string Truncate(string text) =>
        text.Length <= 160 ? text : text[..160] + $"…（共 {text.Length} 字）";
}
