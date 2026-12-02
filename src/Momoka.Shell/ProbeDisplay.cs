namespace Momoka.Shell;

/// <summary>关屏时 HWND 归属仍正确，但实屏可能是旧合成帧；探针必须在 BitBlt 前拒绝。</summary>
internal static class ProbeDisplay
{
    // MONITOR_DISPLAY_STATE：Off 0、On 1、Dim 2；-1 表示未订阅。
    private static int _state = -1;

    internal static void Observe(uint state) => Volatile.Write(ref _state, state <= 2 ? (int)state : -2);

    internal static void Forget() => Volatile.Write(ref _state, -1);

    internal static string Describe() => Volatile.Read(ref _state) switch
    {
        0 => "关",
        1 => "开",
        2 => "变暗",
        _ => "未知"
    };

    internal static void RequireOn()
    {
        var state = Volatile.Read(ref _state);
        if (state == -2)
            throw new InvalidOperationException("实屏取样时显示器状态未知：未收到有效状态通知，不能作为实屏证据");
        if (state == 0)
            throw new InvalidOperationException("实屏取样时本会话显示器已关闭：不能把旧合成帧当作当前画面；点亮显示器后重跑");
        if (state is not (1 or 2))
            throw new InvalidOperationException("实屏取样时显示器状态未知：未收到有效状态通知，不能作为实屏证据");
    }
}
