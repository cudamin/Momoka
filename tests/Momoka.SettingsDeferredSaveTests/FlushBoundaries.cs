using Momoka.Diagnostics;
using Momoka.Services;

namespace Microsoft.Extensions.DependencyInjection
{
    // Only settings can resolve here.
    internal static class FixtureResolution
    {
        internal static T? GetService<T>(this Momoka.Shell.FlushContainer container) where T : class =>
            container.Settings as T;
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
    internal sealed class FlushContainer(ISettingsService settings) : IDisposable
    {
        internal ISettingsService Settings { get; } = settings;
        internal int Disposals { get; private set; }
        internal bool Disposed => Disposals > 0;
        public void Dispose() => Disposals++;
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
    public partial class App
    {
        private const string Category = "app";
        private IDisposable? _mediaCoordinator;
        private IDisposable? _mediaSession;
        private InertActivation? _activation = new();
        private readonly object _options = new();
        private InertShutdown? _shell;
        private FlushContainer? _container;
        internal bool Exited { get; private set; }
        internal bool Remembered { get; private set; }
        internal InertShutdown ShutdownBoundary { get; }
        internal FlushContainer ContainerBoundary { get; }
        internal App(ISettingsService settings)
        {
            _shell = ShutdownBoundary = new();
            _container = ContainerBoundary = new(settings);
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
    internal sealed partial class SettingsWindow
    {
        private bool _open = true;
        // 置顶带只在真实 HWND 上有意义，夹具没有窗口；字段与方法随 Show/Hide 的抽取段一起编过即可，
        // 真实置顶由设置分区探针覆盖。
        private bool _abovePlayer;
        private readonly InertSettingsWindow _window = new();
        private void ApplyBand() { }
        private InertSettingsPage? Page { get; }
        internal event Action? Hidden;
        internal bool IsHidden => _window.AppWindow.Hidden;
        internal SettingsWindow(Action release) => Page = new(release);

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
