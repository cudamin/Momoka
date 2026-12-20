using Microsoft.Extensions.DependencyInjection;
using Momoka.Diagnostics;
using Momoka.Services;

namespace Momoka.Shell;

public partial class App
{
    private async Task PrepareWindowCloseAsync()
    {
        _activation?.Dispose();
        _activation = null;
        try
        {
            if (_shell is not null) await _shell.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(25)).ConfigureAwait(true);
        }
        catch (TimeoutException) { Log.Warn(Category, "播放收尾超时，最终上报可能未完成"); }
        finally
        {
            // 设置收尾不受播放超时/异常影响，也不只取消 debounce。此时 UI 队列仍可捕获最后值。
            if (_container?.GetService<ISettingsService>() is { } settings
                && !await settings.FlushAsync().ConfigureAwait(true))
                Log.Warn(Category, "退出前设置排空失败，内存修改尚未全部保存");
        }
    }

    private void OnWindowClosed()
    {
        // Before the shell and the container: the coordinator unsubscribes from both view models,
        // and the session clears its card while the controls object is still usable.
        _mediaCoordinator?.Dispose();
        _mediaCoordinator = null;
        _mediaSession?.Dispose();
        _mediaSession = null;

        ThemeHost.StopSystemWatch();
        _activation?.Dispose();
        _activation = null;

        // 窗口关了就忘了自己多大、在哪块屏：这一句是把它记住的地方。趁 _shell 和容器都还在，而窗口那一头已经在
        // WM_CLOSE 上把几何量下来了（发出这个事件的 WM_DESTROY 里 Handle 已经是 0，那时候什么都问不出来）。
        // 写进那份就地编辑的设置对象，底下那句 Save 一并落盘 —— 单独写一次盘就是同一个文件在一次退出里写两遍。
        RememberWindow();

        // Before the container: the player holds a cancellation source tied to the session, and a poll still
        // waiting on a half-second delay would otherwise come back to a session that had been disposed.
        _shell?.Shutdown();
        _shell = null;

        // The settings document is edited in place by the settings page and written on the way out, which is
        // what makes an edit survive an exit. Done here rather than by anything in the container: no
        // registration writes it on dispose. BeforeClose 已排空滑块；这里的同步保存再包含最终窗口几何量。
        _container?.GetService<ISettingsService>()?.Save();

        // The single owner of final disposal for every singleton registration that implements
        // IDisposable — EmbySession, MusicPlaybackViewModel, ScrobblingService, DandanPlayClient and the
        // other long-lived services, not only the session. Normal close already awaited Shell
        // shutdown, which stopped music and scrobbling and awaited PlayerViewModel.ShutdownAsync (that
        // awaits DandanPlayClient.ShutdownAsync before the playback service); container dispose is the
        // idempotent last step. DandanPlayClient's synchronous Dispose only starts its already-owned
        // ShutdownAsync without blocking, so a close timeout that skipped that await still leaves the
        // async cleanup to the process exit rather than blocking the UI thread here.
        _container?.Dispose();
        _container = null;

        Log.Info(Category, "主窗口已关闭");
        Exit();
    }
}
