using Momoka.Shell;

namespace Momoka.Tests
{
    internal static partial class Program
    {
        private static void RegisterSettingsOpeningCleanup()
        {
            foreach (var failure in new[] { "none", "first-show", "first-layout" })
                Test("设置开窗探针失败也回收窗口与播放属主 " + failure, async () =>
                {
                    var fixture = new SettingsOpeningCleanupFixture { Presenter = failure == "none" ? new() : null };
                    try
                    {
                        await fixture.RunAsync(() => failure == "none"
                            ? Task.CompletedTask : Task.FromException(new InvalidOperationException(failure)));
                    }
                    catch (InvalidOperationException error) { Equal(failure, error.Message, "保留原始开窗失败"); }
                    Ensure(fixture.Window.Hidden && fixture.Window.Content is null, "首开或首轮布局失败也解除窗口内容");
                    Ensure(fixture.Playback.Stopped, "首开失败仍关闭拒绝播放属主");
                    Equal("fixture-original", ThemeHost.LastApplied as string, "失败后恢复原主题");
                    if (fixture.Presenter is not null) Ensure(!fixture.Presenter.IsAlwaysOnTop, "恢复原置顶状态");
                });
            Test("设置开窗探针首次 Show 和布局已经进入清理保护", () =>
            {
                var source = File.ReadAllText(Path.Combine(Environment.CurrentDirectory, "src", "Momoka.Shell", "ShellNavigationProbe.SettingsOpening.cs"));
                var protectedStart = source.IndexOf("        try\n        {", StringComparison.Ordinal);
                var show = source.IndexOf("window.Show(new SettingsRequest(services, \"界面\"));", StringComparison.Ordinal);
                var layout = source.IndexOf("await LayoutAsync(page);", StringComparison.Ordinal);
                var cleanup = source.IndexOf("        finally\n        {\n            window.Hide();", StringComparison.Ordinal);
                Ensure(protectedStart >= 0 && show > protectedStart && layout > show && cleanup > layout,
                    "不能把首次 Show 或首次布局留在 finally 保护之外");
                return Task.CompletedTask;
            });
        }
    }
}

namespace Momoka.Shell
{
    internal sealed class Window;

    internal sealed partial class SettingsOpeningCleanupFixture
    {
        internal FixtureWindow Window { get; } = new();
        internal FixturePresenter? Presenter { get; init; }
        internal FixturePlayback Playback { get; } = new();
        private static FixtureWindow Get<T>(FixtureWindow window, string name) => window;
        internal sealed class FixtureWindow
        {
            internal bool Hidden;
            internal object? Content { get; set; } = new();
            internal void Hide() => Hidden = true;
        }
        internal sealed class FixturePresenter { internal bool IsAlwaysOnTop { get; set; } = true; }
        internal sealed class FixturePlayback
        {
            internal bool Stopped;
            internal Task ShutdownAsync() { Stopped = true; return Task.CompletedTask; }
        }
    }
}
