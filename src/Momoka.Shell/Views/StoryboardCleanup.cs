using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Diagnostics;

namespace Momoka.Shell.Views;

internal static class StoryboardCleanup
{
    // 仅清理已失效的时钟。调用方先解除回调，即使宿主已经断开也须继续写终值和交还状态。
    internal static void StopForCleanup(this Storyboard board, string owner)
    {
        try { board.Stop(); }
        catch (Exception error) when (error is COMException or ObjectDisposedException)
        {
            Log.Warn("动效", $"{owner} 清理时钟时宿主不可用，继续收尾（{error.GetType().Name}）");
        }
    }
}
