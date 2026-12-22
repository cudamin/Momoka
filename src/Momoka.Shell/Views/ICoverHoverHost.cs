namespace Momoka.Shell.Views;

/// <summary>
/// 封面悬停会话唯一的宿主端口：状态机只通过这里问物理光标、资格与浮层条件，
/// 并接收定时器、观察器、超时与显隐输出的控制结果。媒体封面卡、订阅封面卡与音乐封面遮罩
/// 各自的生产 WinUI 适配器与测试内存适配器实现同一组窄能力。
/// </summary>
internal interface ICoverHoverHost
{
    /// <summary>单调毫秒时钟；生产取 <see cref="Environment.TickCount64"/>，测试可自由推进。</summary>
    long Now { get; }

    /// <summary>控件当前在树上且绑定了可交互的条目。</summary>
    bool IsLive { get; }

    /// <summary>当前卡片是否允许弹出悬停预览（资格检查；音乐遮罩恒为 false）。</summary>
    bool CanOpenPreview { get; }

    /// <summary>除自身预览与工具提示外，是否有别的浮层正开着。</summary>
    bool IsAnotherPopupOpen { get; }

    /// <summary>读取 OS 物理屏幕光标坐标。</summary>
    bool TryReadCursor(out (int X, int Y) position);

    /// <summary>按物理光标判断是否压在卡片根区域上，并返回屏幕坐标。</summary>
    bool TryReadOverRoot(out (int X, int Y) position);

    /// <summary>按物理光标判断是否压在封面区域上，并返回屏幕坐标。</summary>
    bool TryReadOverCover(out (int X, int Y) position);

    /// <summary>物理光标是否停在任一颗可见操作按钮上。</summary>
    bool IsPointerOverActionButton();

    /// <summary>排程一次性静止计时（毫秒）。</summary>
    void StartDwellTimer(long delayMs);

    void StopDwellTimer();

    /// <summary>排程一次性预览收起宽限计时（毫秒）。</summary>
    void StartCloseGraceTimer(long delayMs);

    void StopCloseGraceTimer();

    /// <summary>交给 10Hz OS 光标离窗兜底观察。</summary>
    void EnterWatch();

    void LeaveWatch();

    /// <summary>确保祖先 ScrollViewer / ScrollView 的滚动订阅处于活动状态。</summary>
    void WatchScroll();

    /// <summary>解除祖先滚动订阅。</summary>
    void StopScroll();

    /// <summary>应用悬停遮罩/按钮显隐；<paramref name="snapOverlay"/> 为真时跳过淡入淡出直接落定。</summary>
    void ApplyHoverVisual(bool hovered, bool snapOverlay);

    /// <summary>请求打开预览面板；实际打开后由适配器回调 <see cref="CoverHoverSession.OnPreviewOpened"/>。</summary>
    void RequestOpenPreview();

    /// <summary>请求关闭预览面板；<paramref name="immediately"/> 为真时跳过退场动画。</summary>
    void RequestClosePreview(bool immediately);
}
