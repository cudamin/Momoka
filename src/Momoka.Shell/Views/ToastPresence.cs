using Microsoft.UI.Xaml;

namespace Momoka.Shell.Views;

/// <summary>
/// 外壳顶部那一条提示（<c>Toast</c> InfoBar）的进出与停留时间。
/// <para>
/// 提示停在窗口顶上，所以进场从上方轻落、退场往上淡出；时长与曲线沿用 <see cref="SurfaceMotion"/>，
/// 关着动画时直接显隐。退场落定后才真正关上 InfoBar，淡出途中来了新提示就从当前一帧接回，旧的落定作废。
/// </para>
/// <para>
/// 指针停在提示上或键盘焦点在里面时不倒计时，两个都离开后重新给满一整段：读到一半被收走的提示等于没提示
/// （WCAG 2.2 的 2.2.1「可调时限」）。倒计时的计时器由外壳持有，探针按字段名停它；这里只决定什么时候开、
/// 停、重开。
/// </para>
/// </summary>
internal sealed class ToastPresence
{
    private readonly DispatcherTimer _timer;
    private readonly SurfaceMotion _motion;
    private readonly Action _close;
    private bool _hovered;
    private bool _focused;
    private bool _lastShown;

    internal ToastPresence(FrameworkElement surface, DispatcherTimer timer, Action close)
    {
        _timer = timer;
        _motion = new SurfaceMotion(surface);
        _close = close;
        timer.Tick += (_, _) => Hide();
    }

    /// <summary>指针或键盘焦点在提示上，倒计时暂停。</summary>
    internal bool IsHeld => _hovered || _focused;

    // 退场动画期间 InfoBar.IsOpen 仍为真，下一次按键已经可以交还播放器。
    internal bool IsShown => _motion.IsShown;
    internal event Action? ShownChanged;

    private void NotifyShownChanged()
    {
        if (_lastShown == IsShown) return;
        _lastShown = IsShown;
        ShownChanged?.Invoke();
    }

    /// <summary>新提示（InfoBar 已打开）：显示着就原地换文字、不重播进场；倒计时重新给满。</summary>
    internal void Show()
    {
        _motion.Enter(offset: -SurfaceMotion.EnterOffset);
        NotifyShownChanged();
        Restart();
    }

    /// <summary>
    /// 倒计时到点或点了关闭钮：先往上淡出，落定后才关上 InfoBar。返回真表示退场正在播，InfoBar 要等落定；
    /// 关着动画或不在树上时当场落定（已经调过关闭）并返回假。
    /// </summary>
    internal bool Hide()
    {
        _timer.Stop();
        _motion.Exit(offset: -SurfaceMotion.ExitOffset, landed: _close);
        NotifyShownChanged();
        return _motion.IsAnimating;
    }

    /// <summary>详情已显示同一条提示，立即收回外壳副本，废弃进出动画尚未执行的回调。</summary>
    internal void HideDuplicate()
    {
        _timer.Stop();
        _motion.Exit(milliseconds: 0, landed: _close);
        NotifyShownChanged();
    }

    /// <summary>
    /// InfoBar 已经关上，不论经哪条路（退场落定、关着动画时的关闭钮、程序直接关）：停掉倒计时，复位到收起档，
    /// 下一条照常从上方淡入。停留标记一并清掉，收起时不一定收得到指针移出。
    /// </summary>
    internal void Closed()
    {
        _timer.Stop();
        _hovered = _focused = false;
        _motion.Collapse();
        NotifyShownChanged();
    }

    internal void Hover(bool over)
    {
        _hovered = over;
        Hold();
    }

    internal void Focus(bool within)
    {
        _focused = within;
        Hold();
    }

    private void Hold()
    {
        if (IsHeld) _timer.Stop();
        else if (_motion.IsShown) Restart();
    }

    private void Restart()
    {
        _timer.Stop();
        if (!IsHeld) _timer.Start();
    }
}
