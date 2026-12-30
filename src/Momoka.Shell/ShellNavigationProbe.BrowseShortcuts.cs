using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Updates;
using Windows.System;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task BrowseShortcutsAsync()
    {
        using var fixture = CreateFixture();
        fixture.Settings.Ui.AnimationsEnabled = false;
        fixture.Settings.Ui.EmbyRealtimeNotifications = false;
        fixture.Settings.Danmaku.Enabled = false;
        var shell = new ShellPage();
        var actions = new KeyboardJourneyActions(shell);
        var fonts = new FontLibrary();
        Field(fonts, "_scan", Task.FromResult(FontCatalogue.Empty));
        using var updates = new UpdateClient(new RejectNetwork());
        using var offline = new DandanPlayClient(fixture.Settings,
            fixture.Services.GetRequiredService<AppPaths>().Root, new RejectNetwork());
        var shaders = new ShaderGroupResolver(fixture.Settings.Shaders);
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("浏览快捷键夹具禁止起播"),
            new PlaybackPlanner(fixture.Settings, shaders), allowPlayback: false);
        var idle = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images,
            shaders, fixture.Dispatcher, offline, fonts);
        using var supplemental = new ServiceCollection().AddSingleton(new ShaderStaging(fixture.Settings)).AddSingleton(fonts)
            .AddSingleton(new AudioDeviceCatalogue(() => null)).AddSingleton(playback).AddSingleton(updates)
            .AddSingleton(new MoviePilotCredentials(PassthroughSecretProtector.Instance)).BuildServiceProvider();
        shell.Attach(new KeyboardJourneyServices(fixture.Services, supplemental, actions));
        Field(shell, "_window", _window);
        _root.Children.Add(shell);
        using var motion = new ProbeMotionScope();
        var checks = new List<object>();
        var topMost = _window!.TopMost;
        SettingsWindow? settingsWindow = null;
        try
        {
            shell.PlayerRoot.Attach(idle, shell, _window);
            HomeMotion.ApplyPreference(false);
            _window.TopMost = true;
            ResizeProbeClient(1160, 800);
            await FocusShortcutWindowAsync();
            shell.SignInRoot.Prepare();
            await LayoutAsync(shell);
            Require(Get<TextBox>(shell.SignInRoot, "ServerBox").Focus(FocusState.Keyboard), "匿名未登录输入框不能取得焦点");
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.K);
            Require(shell.Pages.Content is null && !shell.SettingsWindowState.Open, "未登录时浏览快捷键穿透");
            Read("signed-out-ignored");

            await fixture.SelectAsync();
            await EnterSidebarAsync(shell);
            await FocusNavigationAsync();
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.K);
            await UntilAsync(() => shell.Pages.Content is LibraryPage { IsReady: true } page && page.SearchInputFocused);
            var search = shell.Pages.Content as LibraryPage
                ?? throw new InvalidOperationException("搜索快捷键没有打开媒体库搜索页");
            var input = Get<AutoSuggestBox>(shell, "TitleSearchBox");
            Require(PanelVisible(input) && search.SearchState.IsSearch && search.SearchInputFocused, "Ctrl+K 没有打开搜索并聚焦");
            Read("default-search-focused");
            await SaveProbeScreenAsync("browse-shortcut-search-screen.png");

            await PressShortcutAsync(_window.Handle, VirtualKey.Number1);
            await UntilAsync(() => input.Text == "1");
            var preservedQuery = input.Text;
            await FocusNavigationAsync();
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.K);
            Require(ReferenceEquals(shell.Pages.Content, search) && input.Text == preservedQuery && search.SearchInputFocused,
                "重复搜索快捷键重建了页面、丢失关键词或没有聚焦");
            Read("search-reused-preserved");

            await PressShortcutAsync(_window.Handle, VirtualKey.Control, (VirtualKey)0xBC);
            Require(!shell.SettingsWindowState.Open && search.SearchInputFocused && input.Text == preservedQuery,
                "设置快捷键抢走编辑框输入");
            Read("editor-owned-key");

            var account = Get<Button>(shell, "AccountButton");
            Require(account.Focus(FocusState.Keyboard), "账号按钮不能取得键盘焦点");
            await PressShortcutAsync(_window.Handle, VirtualKey.Enter);
            var menu = Get<Flyout>(shell, "AccountMenu");
            var body = Get<StackPanel>(shell, "AccountMenuBody");
            await UntilAsync(() => menu.IsOpen && body.IsLoaded && body.ActualWidth > 0 && PanelDismissal.HasChildPopup(shell.XamlRoot));
            await LayoutAsync(body);
            Require(menu.IsOpen && !search.SearchInputFocused, "账号弹层尚未取得键盘焦点");
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.K);
            Require(menu.IsOpen && ReferenceEquals(shell.Pages.Content, search) && !search.SearchInputFocused,
                $"浏览快捷键穿透账号弹层，弹层打开={menu.IsOpen}，搜索焦点={search.SearchInputFocused}，前台={Native.GetForegroundWindow() == _window.Handle}");
            menu.Hide();
            await UntilAsync(() => !menu.IsOpen && !PanelDismissal.HasChildPopup(shell.XamlRoot));
            Read("popup-owned-key");

            fixture.Settings.Shortcuts.Bindings[ShortcutCatalog.BrowseSearch] = "Enter";
            await GoHomeAsync();
            Require(shell.Pages.Content is HomePage { IsReady: true }, "改绑 Enter 抢走侧栏主页原生导航");
            Read("native-navigation-owned-enter");
            fixture.Settings.Shortcuts.Bindings.Remove(ShortcutCatalog.BrowseSearch);

            fixture.Settings.Shortcuts.Bindings[ShortcutCatalog.BrowseSearch] = "Ctrl+Shift+K";
            await GoHomeAsync();
            var home = shell.Pages.Content;
            await FocusNavigationAsync();
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.K);
            Require(ReferenceEquals(shell.Pages.Content, home), "改绑后默认搜索键仍然导航");
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.Shift, VirtualKey.K);
            await UntilAsync(() => shell.Pages.Content is LibraryPage { IsReady: true } page && page.SearchInputFocused);
            Read("rebound-search-focused");

            fixture.Settings.Shortcuts.Bindings[ShortcutCatalog.BrowseSearch] = "";
            await GoHomeAsync();
            home = shell.Pages.Content;
            await FocusNavigationAsync();
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.K);
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.Shift, VirtualKey.K);
            Require(ReferenceEquals(shell.Pages.Content, home), "解绑后仍有搜索快捷入口");
            fixture.Settings.Shortcuts.Bindings.Remove(ShortcutCatalog.BrowseSearch);
            Read("unbound-search-ignored");

            // 让正式设置窗按默认层级显示，防止置顶的匿名主窗遮住它。
            _window.TopMost = false;
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, (VirtualKey)0xBC);
            await UntilAsync(() => shell.SettingsRoot is { IsReady: true });
            settingsWindow = Get<SettingsWindow?>(shell, "_settingsWindow")
                ?? throw new InvalidOperationException("浏览快捷键的独立设置窗路径未建立");
            _openingProbeWindows.Add(settingsWindow);
            Require(settingsWindow.IsOpen && ReferenceEquals(shell.Pages.Content, home), "设置快捷键替换了浏览页面");
            var windowRoot = (FrameworkElement)Get<Window>(settingsWindow, "_window").Content;
            await LayoutSettingsAsync(shell.SettingsRoot!);
            await WaitForDiagnosticsFrameAsync();
            await CompositionPlaybackProbe.SaveSettingsScreenAsync(settingsWindow.Handle, windowRoot,
                Path.Combine(_options.Paths.LogDirectory, "browse-shortcut-settings-screen.png"), allowOwnedPopups: false);
            Read("default-settings-opened");
            await PressShortcutAsync(settingsWindow.Handle, VirtualKey.Menu, VirtualKey.F4);
            await UntilAsync(() => !settingsWindow.IsOpen);
            _window.Activate();
            await FocusNavigationAsync();

            fixture.Settings.Shortcuts.Bindings[ShortcutCatalog.BrowseSettings] = "Ctrl+F10";
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, (VirtualKey)0xBC);
            Require(!settingsWindow.IsOpen, "设置改绑后旧键仍打开窗口");
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.F10);
            await UntilAsync(() => settingsWindow.IsOpen && shell.SettingsRoot is { IsReady: true });
            await LayoutSettingsAsync(shell.SettingsRoot!);
            await WaitForDiagnosticsFrameAsync();
            Read("rebound-settings-opened");
            await PressShortcutAsync(settingsWindow.Handle, VirtualKey.Menu, VirtualKey.F4);
            await UntilAsync(() => !settingsWindow.IsOpen);
            _window.Activate();
            await FocusNavigationAsync();
            fixture.Settings.Shortcuts.Bindings[ShortcutCatalog.BrowseSettings] = "";
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, (VirtualKey)0xBC);
            await PressShortcutAsync(_window.Handle, VirtualKey.Control, VirtualKey.F10);
            Require(!settingsWindow.IsOpen, "设置解绑后仍打开窗口");
            Read("unbound-settings-ignored");
            Require(actions.Plays == 0 && fixture.Transport.Requests.All(request => request.StartsWith("GET ", StringComparison.Ordinal)),
                "浏览快捷键匿名流程触发播放或服务器写入");
        }
        finally
        {
            settingsWindow ??= Get<SettingsWindow?>(shell, "_settingsWindow");
            if (settingsWindow is not null && !_openingProbeWindows.Contains(settingsWindow))
                _openingProbeWindows.Add(settingsWindow);
            settingsWindow?.Hide();
            Call(shell, "StopMoviePilotMonitoring");
            Get<Momoka.Shell.Presentation.BrowsePresentation>(shell, "_browsePresentation").Stop();
            (shell.Pages.Content as IShellContent)?.Release();
            shell.SignInRoot.Detach();
            Field(shell, "_window", null);
            _root.Children.Remove(shell);
            shell.PlayerRoot.Detach();
            shell.PlayerRoot.Shutdown();
            await idle.ShutdownAsync();
            _window.TopMost = topMost;
            _window.PlaybackTitleBar = false;
            _window.SetTitleBarHoles();
            await WritePerformanceEvidenceAsync("browse-shortcuts.json", new
            {
                process = Environment.ProcessId,
                input = "SendInput to the foreground window owned by this probe process",
                checks,
                plays = actions.Plays
            });
        }

        async Task FocusNavigationAsync()
        {
            _window.Activate();
            Require(Get<Button>(shell, "NavToggleButton").Focus(FocusState.Keyboard), "浏览导航无法接收键盘焦点");
            await LayoutAsync(shell);
        }
        async Task GoHomeAsync()
        {
            var home = Get<NavigationViewItem>(shell, "SidebarHome");
            Require(home.IsLoaded && home.Visibility == Visibility.Visible && home.Focus(FocusState.Keyboard),
                "侧栏主页入口不可达");
            await LayoutAsync(shell);
            await PressShortcutAsync(_window.Handle, VirtualKey.Enter);
            await UntilAsync(() => shell.Pages.Content is HomePage { IsReady: true });
        }
        void Read(string stage) => checks.Add(new
        {
            stage,
            page = shell.Pages.Content?.GetType().Name,
            settings = shell.SettingsWindowState.Open,
            searchFocused = shell.Pages.Content is LibraryPage page && page.SearchInputFocused
        });
    }

    private static async Task PressShortcutAsync(IntPtr targetWindow, params VirtualKey[] keys)
    {
        var foreground = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(foreground, out var foregroundProcess);
        Require(targetWindow != IntPtr.Zero && foreground == targetWindow,
            $"快捷键注入目标不是当前探针前台窗口：target={targetWindow:X} actual={foreground:X} actualPid={foregroundProcess} probePid={Environment.ProcessId}");
        Native.GetWindowThreadProcessId(targetWindow, out var process);
        Require(process == Environment.ProcessId && Native.IsWindowEnabled(targetWindow) && Native.IsWindowVisible(targetWindow),
            "快捷键注入目标不是本进程可交互窗口");
        Require(!Native.CtrlHeld && !Native.AltHeld && !Native.ShiftHeld, "用户正按住修饰键，停止快捷键注入");
        Require(ShortcutInput.Press(keys), "Windows 未接受完整快捷键输入");
        await Task.Delay(150);
    }

    private static partial class ShortcutInput
    {
        internal static bool Press(VirtualKey[] keys)
        {
            var inputs = keys.Select(key => Key(key, false)).Concat(keys.Reverse().Select(key => Key(key, true))).ToArray();
            var accepted = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
            if (accepted == inputs.Length) return true;
            var release = keys.Reverse().Select(key => Key(key, true)).ToArray();
            _ = SendInput((uint)release.Length, release, Marshal.SizeOf<Input>());
            return false;
        }
        private static Input Key(VirtualKey key, bool up) => new()
        {
            Type = 1,
            Keyboard = new KeyboardInput { VirtualKey = (ushort)key, Flags = up ? 0x0002u : 0 }
        };
        [LibraryImport("user32.dll", SetLastError = true)]
        private static partial uint SendInput(uint count, [In] Input[] inputs, int size);
        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int Dx;
            public int Dy;
            public uint Data;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct KeyboardInput
        {
            public ushort VirtualKey;
            public ushort ScanCode;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }
        [StructLayout(LayoutKind.Explicit)]
        private struct Input
        {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(8)] public MouseInput Mouse;
            [FieldOffset(8)] public KeyboardInput Keyboard;
        }
    }
}
