namespace Momoka.Shell.Views;

// 主页和库页在 Frame 中各占一个缓存位。普通返回仍需原卡和滚动位置，只有外壳清缓存
// 或页面没有进入缓存时才断开 WinRT 控件的集合。已离树的页不会再次收到 Unloaded。
internal sealed class BrowseCacheWatch
{
    private (Frame Host, long Token, Action Clear)? _watch;

    internal void OnUnloaded(Page page, Action clear)
    {
        Stop();
        if (page.NavigationCacheMode == NavigationCacheMode.Disabled || page.Frame is not { CacheSize: > 0, Content: not null } frame)
        {
            clear();
            return;
        }

        var weak = new WeakReference<BrowseCacheWatch>(this);
        long token = 0;
        token = frame.RegisterPropertyChangedCallback(Frame.CacheSizeProperty, (sender, _) =>
        {
            if (sender is not Frame host) return;
            // 页先被回收时，下一次调整缓存仍要摘掉这一份监听。
            if (!weak.TryGetTarget(out var owner))
            {
                host.UnregisterPropertyChangedCallback(Frame.CacheSizeProperty, token);
                return;
            }
            if (host.CacheSize == 0 && owner._watch is { } watch && watch.Token == token && ReferenceEquals(watch.Host, host))
            {
                owner.Stop();
                watch.Clear();
            }
        });
        _watch = (frame, token, clear);
    }

    internal void Stop()
    {
        if (_watch is not { } watch) return;
        _watch = null;
        watch.Host.UnregisterPropertyChangedCallback(Frame.CacheSizeProperty, watch.Token);
    }
}
