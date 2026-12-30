using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Momoka.Diagnostics;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Windows.Foundation;

namespace Momoka.Shell.Views;

public sealed partial class PlayerPage
{
    /// <summary>
    /// Any press is activity, including one that lands on a control and stops there — except a press on
    /// the picture itself, which acknowledges pause/resume with the badge instead of waking the chrome.
    /// <para>
    /// 「双击触发全屏或还原时不得呼出任何控件」（用户令 2026-09-18）：双击的第一个按下和单击的第一个
    /// 按下此刻无法区分，宽限一旦当场给出，双击就注定要闪一次控件。所以点在画面上的那一下不再立刻
    /// <see cref="ChromeReveal.WakeFully"/>；<see cref="OnTapHoldElapsed"/> 证实单击后只切换播放，
    /// <see cref="OnDoubleTapped"/> 则用 <see cref="ChromeReveal.Silence"/> 收干净。
    /// 点在控件、统计面板、切换遮罩上的按下照旧立刻算活动 —— 那些不是画面纯净要管的东西。
    /// </para>
    /// </summary>
    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!Attached || _inputSuspended) return;
        var pointer = e.GetCurrentPoint(Root);
        var point = pointer.Position;
        _pictureDragPress = null;
        _pictureDragged = false;
        _pictureMousePress = null;

        // **叫醒窗口的那一下不作数**（用户令 2026-09-23：「先点一下让窗口置顶，然后再点一下触发暂停/播放」）：
        // 判据的主料是**上一拍**问到的严格前台位 _wasForeground —— 按下这一刻窗口已经是前台了（激活在按下
        // 之前只隔 1~5ms），只有上一拍分得出「这一下之前我们在不在前台」。此刻现问一次严格前台位，配上一拍那个
        // 值交给 WakeClick 判（为什么不能拿「刚变前台多久」当主料，见那里）。按下后把 _wasForeground 记成此刻的
        // 真值，于是**紧接着的第二下**（已是前台）自然不算叫醒。
        // 右键菜单「导航」组里的「非前台窗口无法点击画面播放/暂停」（2026-12-11 由旧开关改名并反向，默认打开）
        // 关着时，这条规矩整个让开：第一下点击就把播放/暂停切了 —— 判据本身仍是 WakeClick 那一份，开关只决定
        // 要不要认它。
        var handle = _window?.Handle ?? IntPtr.Zero;
        var foregroundNow = handle != IntPtr.Zero && Native.GetForegroundWindow() == handle;
        var activatesWindow = WakeClick.IsWaking(foregroundNow, _wasForeground, Now - _foregroundSinceAt,
            blockInactiveClickPlayback: true);
        if (!_wasForeground || !foregroundNow) _activationPictureClick = null;
        _wasForeground = foregroundNow;

        _wakingTap = activatesWindow && ViewModel.BlockInactiveClickPlayback;

        if (pointer.Properties.IsLeftButtonPressed && BeginWindowDrag(point, e.Pointer))
        {
            ResetActivationDoubleClick();
            e.Handled = true;
            return;
        }

        // 点在画面上的那一下不唤控件；位移越过阈值才变成拖窗。
        if (TapOnPicture(point, e.OriginalSource))
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse
                && pointer.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed
                && Native.GetCursorPos(out var grab))
            {
                var context = ViewModel.CaptureInteraction();
                if (activatesWindow || _activationPictureClick is not null)
                    _pictureMousePress = (new PictureClick(pointer.Timestamp, grab.X, grab.Y), activatesWindow, context);
                if (_window is { PlaybackTitleBar: true, OccupiesScreen: false })
                    _pictureDragPress = (e.Pointer, grab, context);
            }
            else
            {
                ResetActivationDoubleClick();
            }

            // 点击手势的第一环留一行（另两环见 OnTapHoldElapsed 与 SecondTapOnPicture）。用户报过
            // 「点第一下没反应、要再点一下」，而这几行是唯一能把几种坏法分开的读数：这一下**根本没到过
            // 页面**（没有这一行）、**是叫醒窗口的那一下**（这一行写着「叫醒」）、**到了也下发了**
            // （这一行 + 后面那句「攥够到点」）、**到了但被第二下撤了**（+「双击的第二下」）。
            Log.Debug(LogCategory, _wakingTap
                ? "点击画面：按下（这一下是叫醒窗口的，不作数）"
                : $"点击画面：按下（前台=0x{Native.GetForegroundWindow():X}）");
            return;
        }

        // 按下不在画面上（控件、标题条、浮层）：这一下与「点击画面暂停」无关，别让它把上一拍的账留给后面。
        ResetActivationDoubleClick();
        _wakingTap = false;

        // 点在跳过按钮上的那一下不叫控件（用户令 2026-09-26「点击按钮跳过片头/片尾的时候 进度条会出来闪一下」）：
        // 这一按要的是「跳」，跟提示快捷键同一句话（WakesChrome 返回 false）——控件被这一按
        // 叫出来、跳转后又被空闲钟收走，就是那一眼闪。与 ChromeReveal 的 Skip 支（指针压在按钮上不点亮
        // bar）闭环；offer 不在时按钮 Collapsed，<see cref="Covers"/> 自己答假，其余按下照旧。
        // 置顶只切换窗口层级；标题区的这一按不能顺带唤出进度条，再在宽限结束时收回。
        // 不标记 Handled，让图钉按钮继续完成 Click 与偏好保存。
        if (PressOnSkipButton(point) || Covers(PinButton, point)) return;

        // A press is a hand even when it moves nothing, and the show line should say so: label it before
        // Render writes the line, exactly as the poll labels its own wake before the reseed.
        if (_cursorHidden) _woke = "点击（画面上按下）";
        if (_chrome.WakeFully(Now)) Render();
    }

    /// <summary>
    /// 这一按是不是落在跳过按钮上。单独一个方法只为了让自检能问同一句话 —— <see cref="OnPointerPressed"/>
    /// 拿它决定「叫不叫控件」，探针在摆好的 offer 上核对几何与可见性两问都在位。
    /// </summary>
    internal bool PressOnSkipButton(Point point) => Covers(SkipButton, point);
}
