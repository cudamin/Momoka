namespace Momoka.Tests.SubtitleTranslation;

/// <summary>实时字幕翻译 Core 的离线用例，名以「字幕翻译/」开头，说明见 README.SubtitleTranslation.md。</summary>
internal static class SubtitleTranslationTests
{
    public static void Register()
    {
        ConfigurationTests.Register();
        RequestTests.Register();
        SafetyTests.Register();
        CueTests.Register();
        Test.Case("harness/failure-reports-only-exception-type", () =>
        {
            var leak = new InvalidOperationException(Fixture.Key + Fixture.BodyMarker);
            var errors = new[]
            {
                Test.Throws<AssertionException>(() => Test.Guard(() => throw leak)),
                Test.Throws<AssertionException>(() => Test.GuardAsync(() => throw leak).GetAwaiter().GetResult()),
                Test.Throws<AssertionException>(() => Test.GuardAsync(async () => { await Task.Yield(); throw leak; }).GetAwaiter().GetResult())
            };
            foreach (var error in errors)
            {
                Test.Safe(error);
                Test.True(error.Message.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
            }
        });
    }
}

internal static class Test
{
    private const string Prefix = "字幕翻译/";
    public static void Case(string name, Action run) => TestHarness.Test(Prefix + name, () => Guard(run));
    public static void Async(string name, Func<Task> run) => TestHarness.Test(Prefix + name, () => GuardAsync(run));
    public static void True(bool condition) { if (!condition) throw new InvalidOperationException("断言失败。"); }
    public static void Equal<T>(T expected, T actual) => True(EqualityComparer<T>.Default.Equals(expected, actual));

    public static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException("未抛预期异常。");
    }

    public static async Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T error) { return error; }
        throw new InvalidOperationException("未抛预期异常。");
    }

    public static void Safe(Exception error)
    {
        True(error.InnerException is null);
        True(!error.ToString().Contains(Fixture.Key, StringComparison.Ordinal));
        True(!error.ToString().Contains(Fixture.BodyMarker, StringComparison.Ordinal));
    }

    // 测试失败也不打印异常正文/请求/响应/密钥。主运行器会打印非断言异常的 ToString()，这里只交出异常类型名。
    public static void Guard(Action run)
    {
        try { run(); }
        catch (Exception error) { throw Failure(error); }
    }

    public static async Task GuardAsync(Func<Task> run)
    {
        try { await run(); }
        catch (Exception error) { throw Failure(error); }
    }

    private static AssertionException Failure(Exception error) => new("抛出 " + error.GetType().Name + "（本组只报异常类型）");
}
