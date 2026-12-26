using Microsoft.UI.Dispatching;

namespace Momoka.Shell.Views;

/// <summary>原生计时器停止后仍可能持有 Tick。单次回调只弱引用所有者，调用方传入不捕获它的静态委托。</summary>
internal static class WeakDispatcherTimer
{
    internal static DispatcherQueueTimer Create<T>(DispatcherQueue queue, T owner, Action<T> tick) where T : class
    {
        var timer = queue.CreateTimer();
        timer.IsRepeating = false;
        var weak = new WeakReference<T>(owner);
        timer.Tick += (_, _) =>
        {
            if (weak.TryGetTarget(out var target)) tick(target);
        };
        return timer;
    }
}
