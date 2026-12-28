using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 匿名播放页不走 EnterPlayer。沿用正式播放的标题栏接管，否则框架三键会叠在画面上。
    private IDisposable UsePlayerProbeTitleBar([System.Runtime.CompilerServices.CallerMemberName] string scenario = "")
    {
        var window = _window ?? throw new InvalidOperationException("播放控件取景缺少窗口");
        var previous = window.PlaybackTitleBar;
        var before = window.TitleBarMetrics;
        var trace = Path.Combine(_options.Paths.LogDirectory, "player-title-frame.txt");
        try
        {
            window.PlaybackTitleBar = true;
            var current = window.TitleBarMetrics;
            File.AppendAllText(trace, $"{scenario} before={previous}/{before} playback={window.PlaybackTitleBar}/{current}\n");
            Require(window.UsesCustomTitleBar && window.PlaybackTitleBar && current is (0, 0),
                $"{scenario} 框架标题栏仍覆盖播放控件，高度/右侧留白 {current}");
            return new ProbePageScope(Restore);
        }
        catch
        {
            window.PlaybackTitleBar = previous;
            throw;
        }

        void Restore()
        {
            window.PlaybackTitleBar = previous;
            var restored = window.TitleBarMetrics;
            File.AppendAllText(trace, $"{scenario} restored={window.PlaybackTitleBar}/{restored}\n");
            Require(window.PlaybackTitleBar == previous && restored == before,
                $"{scenario} 没有还原原标题栏，高度/右侧留白 {before} → {restored}");
        }
    }

    private async Task PlayerTransportAsync()
    {
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = CreateFixture();
        fixture.Settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        fixture.Settings.Danmaku.Enabled = true;
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, "player-transport"));
        paths.EnsureCreated();
        using var client = new DandanPlayClient(fixture.Settings,
            Path.Combine(paths.Root, "cache"), new RejectNetwork());
        var shaders = new ShaderGroupResolver(fixture.Settings.Shaders);
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("控制条检查禁止真实播放"),
            new PlaybackPlanner(fixture.Settings, shaders), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images,
            shaders, fixture.Dispatcher, client);
        var page = new PlayerPage();
        page.Attach(vm, new ShellPage(), _window!);
        _root.Children.Add(page);
        try
        {
            ResizeProbeClient(1100, 760);
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAsync(page);
            var result = page.ProbeTransportLayout();
            Require(result.Ok, result.Detail);
            var fullscreen = Get<Button>(page, "FullscreenButton");
            var width = fullscreen.Width;
            var minimum = fullscreen.MinWidth;
            fullscreen.Width = fullscreen.MinWidth = 1500;
            try { Require(!page.ProbeTransportLayout().Ok, "宽窄检查没有拒绝故意溢出的全屏按钮"); }
            finally { fullscreen.Width = width; fullscreen.MinWidth = minimum; }
            result = page.ProbeTransportLayout();
            Require(result.Ok, "负向夹具还原后布局仍不正常：" + result.Detail);
            _window!.Fullscreen = true;
            page.ApplyChromeScale();
            result = page.ProbeTransportLayout();
            Require(result.Ok, "大档控件在窄窗口溢出：" + result.Detail);
            _window!.Fullscreen = false;
            page.ApplyChromeScale();
        }
        finally
        {
            _window!.Fullscreen = false;
            _root.Children.Remove(page);
            page.Detach();
            page.Shutdown();
            await vm.ShutdownAsync();
        }
    }
}
