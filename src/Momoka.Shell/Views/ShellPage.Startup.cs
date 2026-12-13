using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Momoka.Shell.Views;

public sealed partial class ShellPage
{
    private long _startupDeadline;
    private bool Starting => StartupCover.Visibility == Visibility.Visible;

    // 只在创建主窗口时调用。账号切换、返回主页和再次激活都不再显示。
    internal void ShowStartup(BitmapImage icon)
    {
        StartupCover.Children.Add(new StartupIconView(icon) { IsHitTestVisible = false });
        StartupCover.Visibility = Visibility.Visible;
        // 登录画布是半透明的，只让窗口底材透出。保留外壳布局，让首页能准备首批内容。
        ShellContent.Opacity = 0;
        ShellContent.IsHitTestVisible = false;
        SyncMoviePilotSearchModal();
    }

    private void RevealStartupPage()
    {
        if (!Starting || _closing) return;
        // 目录已返回，主页仍可能只有空布局。等首批条目或空态/错误，不为慢来源一直挡住导航。
        _startupDeadline = Environment.TickCount64 + 3000;
        CompositionTarget.Rendering += OnStartupRendering;
    }

    private void OnStartupRendering(object? sender, object args)
    {
        if (!SignInVisible && ContentFrame.Content is HomePage { IsReady: false, LoadedCount: 0 }
            && Environment.TickCount64 < _startupDeadline) return;
        CompositionTarget.Rendering -= OnStartupRendering;
        // Rendering 在提交之前触发。低优先级回调让本帧和积压的指针事件先走完。
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, StopStartup)) StopStartup();
    }

    private void OnStartupUnloaded(object sender, RoutedEventArgs args) => StopStartup();

    private void StopStartup()
    {
        if (!Starting) return;
        CompositionTarget.Rendering -= OnStartupRendering;
        StartupCover.Visibility = Visibility.Collapsed;
        StartupCover.Children.Clear();
        if (_closing) return;
        ShellContent.Opacity = 1;
        ShellContent.IsHitTestVisible = true;
        SyncMoviePilotSearchModal();
        if (SignInVisible && IsLoaded) SignIn.FocusNextInput();
    }
}
