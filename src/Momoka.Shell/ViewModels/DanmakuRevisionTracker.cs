namespace Momoka.Shell.ViewModels;

/// <summary>
/// 为播放交互上下文分配单调修订号：上下文每次变化都前进，避免哈希碰撞把旧快照误判为当前场。
/// 视图模型存活与否由播放宿主单独的判活回调负责，不混入修订号。
/// </summary>
internal sealed class DanmakuRevisionTracker<T> where T : struct, IEquatable<T>
{
    private readonly Lock _gate = new();
    private T? _context;
    private long _revision;

    internal long Next(T context)
    {
        lock (_gate)
        {
            if (_context is not { } previous || !previous.Equals(context))
            {
                _context = context;
                _revision++;
            }
            return _revision;
        }
    }
}
