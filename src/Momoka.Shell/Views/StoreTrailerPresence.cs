using Microsoft.UI.Xaml;

namespace Momoka.Shell.Views;

/// <summary>
/// 商店档右上角那支预告片画面的进出（媒体详情页与订阅详情页共用，2026-12-01 动效审查）：起播时画面在剧照
/// 上面淡入，整片盖满之后才报给页面去收底下的剧照；用户关掉时页面先把剧照摆回底下，画面淡出之后才报给页面
/// 去拆播放器。淡入与悬停预览卡里的预告同档（<c>CardPreview</c> 的 200 毫秒），淡出短一些。
/// <para>
/// 只动画面那一层的 Opacity，不位移；剧照、控制排与播放器的显隐仍由页面决定。关应用或系统动画、画面不在树上时
/// 当场显示或收起并当场报，与原来的硬切一样。
/// </para>
/// </summary>
internal sealed class StoreTrailerPresence
{
    internal const int RevealMilliseconds = 200;
    internal const int DismissMilliseconds = 150;

    private readonly SurfaceMotion _motion;

    internal StoreTrailerPresence(FrameworkElement host) => _motion = new SurfaceMotion(host);

    /// <summary>画面正在淡入、还没盖满：这时剧照要留在底下，等 <see cref="Reveal"/> 报了再收。</summary>
    internal bool Revealing => _motion.IsShown && _motion.IsAnimating;

    /// <summary>
    /// 画面从当前不透明度淡入（网页预告加载时停在 0，本地预告刚从收起变回可见时先压到 0），整片盖满时调
    /// <paramref name="covered"/>。已经显示着或正在淡入时不重播，回调跟着手上这一次落定。
    /// </summary>
    internal void Reveal(Action covered) => _motion.Enter(RevealMilliseconds, 0, covered);

    /// <summary>画面从当前不透明度淡出，淡完调 <paramref name="gone"/>；淡入途中关掉也从当前一帧接着淡，盖满的回调作废。</summary>
    internal void Dismiss(Action gone) => _motion.Exit(DismissMilliseconds, 0, gone);

    /// <summary>页面当场收（换条目、离页、加载失败、窄窗）：停掉进出，待报的回调作废，不透明度回到 1，显隐由页面收。</summary>
    internal void Reset() => _motion.Collapse();
}
