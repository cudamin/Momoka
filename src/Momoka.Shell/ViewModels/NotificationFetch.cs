using Momoka.Diagnostics;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// 通知编辑对话框装载筛选名单时共用的容错读取。拆成独立类型，离线夹具可以直接编译真实控制流。
/// </summary>
internal static class NotificationFetch
{
    private const string Category = "通知";

    internal static async Task<List<T>?> Fetch<T>(Func<CancellationToken, Task<List<T>>> fetch,
        string what = "通知", CancellationToken token = default)
    {
        try { return await fetch(token).ConfigureAwait(true); }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            Log.Warn(Category, $"读取{what}名单失败，编辑器保留已有范围限制");
            return null;
        }
    }
}
