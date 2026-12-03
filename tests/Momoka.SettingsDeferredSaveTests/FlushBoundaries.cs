using Momoka.Diagnostics;
using Momoka.Services;

namespace Microsoft.Extensions.DependencyInjection
{
    // Only settings and the optional inert local-library owner can resolve here.
    internal static class FixtureResolution
    {
        internal static T? GetService<T>(this Momoka.Shell.FlushContainer container) where T : class =>
            container.Settings as T ?? container.Libraries as T;
    }
}

namespace Momoka.Shell.Services
{
    internal sealed class LocalLibraryCoordinator
    {
        internal Exception? StopError { get; init; }
        internal int StopCalls { get; private set; }
        internal Task StartAsync() => throw new InvalidOperationException("本夹具禁止本地目录监控");
        internal Task StopAsync()
        {
            StopCalls++;
            return StopError is { } error ? Task.FromException(error) : Task.CompletedTask;
        }
    }
}

namespace Momoka.Shell
{
    // 系统主题监听属于真实外壳；主窗口关闭时生产代码会停掉它（App.xaml.cs 的 OnWindowClosed）。
    // 这个夹具没有真实监听，只记录调用，供关窗路径核对「关了就停」而不是留下后台观察。
    internal static class ThemeHost
    {
        internal static int StopSystemWatchCalls { get; private set; }
        internal static void StopSystemWatch() => StopSystemWatchCalls++;
    }
    internal sealed class FlushContainer(ISettingsService settings, Services.LocalLibraryCoordinator? libraries) : IDisposable
    {
        internal ISettingsService Settings { get; } = settings;
        internal Services.LocalLibraryCoordinator? Libraries { get; } = libraries;
        internal bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }
    internal sealed class InertActivation : IDisposable
    {
        internal bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }
    internal sealed class InertShutdown
    {
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls { get; private set; }
        internal Task ShutdownAsync()
        {
            Calls++;
            return Completion.Task;
        }
        internal void Shutdown() { }
    }
    internal sealed partial class FlushAppFixture
    {
        private const string Category = "app";
        private InertActivation? _activation = new();
        private readonly object _options = new();
        private InertShutdown? _shell;
        private FlushContainer? _container;
        internal bool Exited { get; private set; }
        internal bool Remembered { get; private set; }
        internal InertShutdown ShutdownBoundary { get; }
        internal FlushContainer ContainerBoundary { get; }
        internal FlushAppFixture(ISettingsService settings, Services.LocalLibraryCoordinator? libraries = null)
        {
            _shell = ShutdownBoundary = new();
            _container = ContainerBoundary = new(settings, libraries);
        }
        internal Task Prepare() => PrepareWindowCloseAsync();
        internal void Close() => OnWindowClosed();
        private void RememberWindow() => Remembered = true;
        private void Exit() => Exited = true;
    }
}

namespace Momoka.Shell.Views
{
    internal sealed class InertSettingsPage(Action release)
    {
        internal void ReleaseHosted() => release();
    }
    internal sealed class InertSettingsWindow
    {
        internal InertAppWindow AppWindow { get; } = new();
    }
    internal sealed class InertAppWindow
    {
        internal bool Hidden { get; private set; }
        internal void Hide() => Hidden = true;
    }
    internal sealed partial class FlushWindowFixture
    {
        private bool _open = true;
        private readonly InertSettingsWindow _window = new();
        private InertSettingsPage? Page { get; }
        internal event Action? Hidden;
        internal bool IsHidden => _window.AppWindow.Hidden;
        internal FlushWindowFixture(Action release) => Page = new(release);

        // 设置窗口拆成三个分部之后，Hide() 收场时要先停掉系统外观观察（SettingsWindow.Appearance.cs）。
        // 这个夹具不订阅系统外观事件，停不停都一样，所以什么也不做。
        private void PauseSystemAppearance() { }

        // Hide() 收尾要把网页控制台那一档的底材要求撤掉（SettingsWindow.SetMicaSuspended）。
        // 这里没有真窗口与 SystemBackdrop，撤不撤都一样，只让抽出来的那段编得过。
        private void SetMicaSuspended(bool suspended) { }
    }
    internal static class ShellSelfCheck
    {
        internal static void ReportCrash(object options, Exception error, string message) => throw new InvalidOperationException("不允许自检");
    }
}
