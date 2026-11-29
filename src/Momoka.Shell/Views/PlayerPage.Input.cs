using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Diagnostics;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Windowing;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;

namespace Momoka.Shell.Views;

/// <summary>
/// The player's input half: the pointer, the two overlapping tap gestures, the keys, and the four
/// window commands the title strip carries.
/// <para>
/// Every handler here ends in one of two places — <see cref="ChromeReveal"/>, which decides what is on
/// screen, or one call on <see cref="PlayerViewModel"/>, which decides what mpv is told. Nothing in
/// this file knows what is playing: a gesture is a gesture until the view model gives it a meaning.
/// </para>
/// </summary>
public sealed partial class PlayerPage : IWin32KeySink
{
    /// <summary>How far one wheel notch moves 音量. mpv's own step, and the reason is in <see cref="OnPointerWheel"/>.</summary>
    private const int WheelStep = 2;

    /// <summary>How far one press of ↑/↓ moves 音量 — coarser than the wheel on purpose.</summary>
    private const int KeyStep = 5;

    /// <summary>本页日志的门类，与 <c>PlayerPage.ClientRect.cs</c> 那几行同款。</summary>
    private const string LogCategory = "播放器";

    /// <summary>
    /// 这一拍按下是不是「叫醒窗口的那一下」（判定见 <see cref="PlayerPage.OnPointerPressed"/>）：按下那一刻
    /// 记下来，给同一拍的 Tapped 用，Tapped 里用完就清。
    /// </summary>
    private bool _wakingTap;

    private (PictureClick Click, bool ActivatesWindow, PlayerViewModel.InteractionContext Context)? _pictureMousePress;
    private (PictureClick Click, PlayerViewModel.InteractionContext Context)? _activationPictureClick;

    private (Pointer Pointer, NativePoint Grab, PlayerViewModel.InteractionContext Context)? _pictureDragPress;
    private bool _pictureDragged;
    private const int PictureDragPixels = 6;

    /// <summary>
    /// 严格前台位的两个派生量，每拍在 <c>PlayerPage.Chrome.cs</c> 的轮询里更新：<c>_wasForeground</c> 是
    /// <b>上一拍</b>问到的严格前台位（叫醒判据的主料），<c>_foregroundSinceAt</c> 是轮询看到「窗口变成前台」
    /// 那一刻（只作兜底）。判据用哪个、为什么，见 <see cref="WakeClick"/>。
    /// </summary>
    private bool _wasForeground;

    private long _foregroundSinceAt;

    /// <summary>
    /// 未置顶那一档图钉的倾角（度）。用户令 2026-09-29「置顶不要长亮，改为非置顶的时候图标是斜的，置顶的时候
    /// 恢复原样」：状态不再画在底色上（那一档整颗常亮的画法同日撤下），改画在**图钉自己的姿势**上 —— 未置顶
    /// 斜着、置顶立正。方向取顺时针（WinUI RotateTransform 正角＝顺时针，钉头向右倒），独占那头 libass 的
    /// <c>\frz</c> 正角是逆时针，所以那边取负号 —— 两头同一个姿势（见 <c>TopBar.lua</c> 的
    /// MOMOKA[topbar-pin-tilt]）。35° 与悬停白底那一格（35 见方）相安：斜过来后墨迹的外接框约 16×17，
    /// 离格缘还有余量。
    /// </summary>
    internal const double PinTiltDegrees = 35;

    /// <summary>
    /// 指针此刻压在这一栏的哪一颗上（<see cref="SetStripGlyphInk"/> 的上一拍结论）。
    /// <see cref="SetPinned"/> 改完状态要把图标色重算一遍，重算时得知道指针压着谁 —— 否则拨一下置顶就会把
    /// 指针正压着的那颗的深色抹回白。
    /// </summary>
    private Button? _stripHot;

    // ---- the pointer ------------------------------------------------------------

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        TryBeginPictureDrag();
        // A drag in progress is the only thing the pointer can be saying: the strip is under the cursor
        // and staying there, which is the one case where the reveal rule has nothing to decide.
        if (_window?.Dragging == true)
        {
            DragWindow();
            return;
        }

        var point = e.GetCurrentPoint(Root).Position;
        var part = PartAt(point);

        // 单传感器（2026-09-15 重构）：这个事件不再参与「光标该不该藏」的判断——那条判断整个交给了
        // PollPointer 对 GetCursorPos 的读数。原因是 WinUI 会为**没动过的指针**抬这个事件（树在它底下变
        // 一次抬一次，chrome 650ms 收起就是一次），而事件的坐标来自框架重推的基准，真手与合成事件在坐标上
        // 无法可靠区分。它在这里只剩一件事：控件浮层的显隐（鼠标进了上/下边缘带就该亮出来），那是位置问题，
        // 不是「有没有动」的问题，事件带的位置正合适。
        if (!Moved(point, part)) return;

        // 真手这一记也解双击纯净闸（2026-10-22）。上面那道判据与轮询同一把尺（ChromeReveal.Travelled），
        // 所以它够格回答「手动了没有」；而它**不解藏匿、不重盖空闲钟** —— 那两笔仍旧只归轮询，见
        // ChromeReveal.Unsilence 的注释。这条路的用处只有一个：心跳停掉时，双击之后控件还能被手叫回来。
        if (_chrome.Silenced)
        {
            if (_cursorHidden) _woke = "真手移动（解纯净闸）";
            if (_chrome.Unsilence(Now)) Render();
        }

        // 第十一报续（2026-09-15，重构后的最后一个洞）：藏匿期这条路**不算移动**。
        //
        // 单传感器重构把「该不该藏」整个交给了 PollPointer 对 GetCursorPos 的读数，但这一条留了下来，
        // 它照样调 _chrome.Pointer(moved: true) —— 而那一下会重盖 _lastActivity（ChromeReveal:500），
        // 于是 Settle 的 hide 变回 false、CursorHidden 翻成显、Render 打出显示行。也就是说：这条路
        // 仍然能**独自**结束一次藏匿。这正是第八报定罪过的东西——WinUI 会为**没动过的指针**抬这个
        // 事件（树在它底下变一次就抬一次），而外屏 AyuGram 的活动恰恰会让我们的树/焦点变一下。
        //
        // 更糟的是它不挂名（用户第三次报「还是一样的毛病」那次的显示行就是「未标注的显示路径」＋
        // 移动=17＋挡下=0），也不经过藏匿期那道关——绕过了第十一报以来的整条防线。
        //
        // 修法是位置与移动照旧分开：藏匿期仍把位置交给规则（chrome 的命中判定要它），但不是以
        // 「移动」的名义——「位置是位置、动是动」。要真唤醒就走 PollPointer 那条路，那里有过
        // 阈值的那一问（mpv.net 的 HandStep，2026-09-16 起）、有名字。第八报的教训不随判据改朝代
        // 而失效：这一条事件路依旧无权独自结束一次藏匿。
        if (_cursorHidden)
        {
            ReseedPointer(moved: false);
            return;
        }

        if (_chrome.Pointer(point.Y, Root.ActualHeight, part, RailNear(point), Now)) Render();
    }

    /// <summary>
    /// Whether a <c>PointerMoved</c> is a pointer that actually went somewhere, for the purpose of the
    /// <em>chrome's</em> reveal rule. Two answers, because the cost of each mistake is different:
    /// <list type="bullet">
    /// <item>The same pixel as last time is not a movement. WinUI raises the event when what is under a
    /// stationary pointer changes, and the chrome collapsing at 650 ms is exactly that.</item>
    /// <item>A hop under <see cref="ChromeReveal.MovePixels"/> is not a movement, and the anchor is deliberately
    /// not advanced, so a mouse rattling one pixel on a desk never accumulates into a movement while a hand that
    /// really is moving crosses the threshold within a frame or two.</item>
    /// <item>A control arriving under a pointer that has not moved counts as movement of its own — 「停在进度条
    /// 上」 and 「停在画面上」 are different states with the same position — but only while the cursor is showing,
    /// which is the only time the chrome is up to be revealed in the first place.</item>
    /// </list>
    /// <para>
    /// <b>What this method is not, as of the 2026-09-15 refactor.</b> It used to be the hide's second sensor and
    /// carried the whole defence against synthetic events: a claimed step was parked while the cursor was hidden
    /// and judged by the next poll, and a showing cursor's event was checked against the OS's live position. All
    /// of that is gone with the second sensor — see <c>PollPointer</c> for why one source is enough and why the
    /// XAML channel was the wrong one to trust. What is left is a position filter for a reveal rule that only
    /// asks 「is the pointer over the picture, and is it moving enough to be a hand」, and a false positive here
    /// costs a chrome panel that stays up for another second rather than a cursor that appears over the film.
    /// </para>
    /// <para>
    /// This path only ever sees a report this filter has accepted, so what arrives at <see cref="ChromeReveal.Pointer"/>
    /// is a movement by construction and it reaches the rule as one.
    /// </para>
    /// </summary>
    private bool Moved(Point point, ChromePart part)
    {
        var first = double.IsNaN(_pointerAt.X);
        var dx = first ? double.PositiveInfinity : Math.Abs(point.X - _pointerAt.X);
        var dy = first ? double.PositiveInfinity : Math.Abs(point.Y - _pointerAt.Y);

        // 控件到达算一次移动，控件离开不算：chrome 收起时控件从指针下走掉，part 变成 None——位置一个像素
        // 没动，旧代码却把「控件走了」读成「控件到了」。None→控件的真到达照旧放行。
        var arrived = part != _pointerOn && !_cursorHidden && part != ChromePart.None;
        var real = arrived || ChromeReveal.Travelled(dx, dy);

        if (!real)
        {
            _stillMoves++;
            return false;
        }

        NotePointer(point, part);
        _pointerMovedAt = Now;
        _pointerMoves++;
        _stillMoves = 0;

        return true;
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        // Only the pointer actually leaving the picture. Crossing onto one of our own controls raises
        // Exited on the way past too, and treating that as 「gone」 would blink the chrome off under the
        // hand that was reaching for it.
        //
        // Asked of the OS rather than of the event, which cannot answer it: this handler is on Root with
        // handledEventsToo, so an Exited raised on a child bubbles here reporting a position that is
        // still inside Root — identical, by geometry, whether the pointer stepped off that child onto the
        // picture or left the window from over it. Reading the event's position is what left the volume
        // rail pinned up after 「鼠标移到窗口右边显示音量条之后，再移出窗口」.
        if (PointerInside()) return;

        // A departure that ends a hide gets a name like every other wake: the show line prints whatever
        // _woke holds, and 「指针走了」 is a different fact from a press or a key.
        if (_cursorHidden) _woke = "指针离开了画面";
        if (_chrome.PointerLeft(Now)) Render();
    }

    /// <summary>
    /// 鼠标滚轮调整音量, anywhere over the picture — and the rail comes up to show where the level now sits,
    /// which is the other half of the same request.
    /// <para>
    /// Two per notch rather than five: 「滚轮调音量的时候不是很顺滑，音量条一顿一顿的」 (2026-09-04). On a rail
    /// this tall a step of five moves the thumb about eleven pixels at a time, and a wheel is turned in a
    /// continuous motion — so the readout arrives as a row of jumps. Two is also mpv's own wheel step, which
    /// is the number a viewer's hand is already calibrated to from every other player. The arrow keys keep
    /// five (see <see cref="KeyStep"/>): a keypress is a discrete act, and the complaint was about the wheel.
    /// </para>
    /// </summary>
    private void OnPointerWheel(object sender, PointerRoutedEventArgs e)
    {
        if (!Attached || e.Handled || _inputSuspended || DanmakuInputFocused) return;
        var point = e.GetCurrentPoint(Root);
        var delta = point.Properties.MouseWheelDelta;
        if (delta == 0) return;

        // 顺带补牌——FlashRail 会重盖空闲时钟把藏匿翻成显示，而这一路过去不挂牌
        // （「未标注的显示路径」的最后一个漏网生产路径）。
        if (_cursorHidden) _woke = "滚轮调音量";

        var region = WheelRegion(point.Position);
        if (region == WheelArea.Speed)
            ViewModel.NudgeSpeed(delta > 0 ? 0.1 : -0.1);
        else if (region == WheelArea.Timeline)
            ViewModel.SeekTimelineBy(delta > 0 ? 5 : -5);
        else
            RollVolume((delta > 0 ? 1 : -1) * (region == WheelArea.Volume ? 1 : WheelStep));
        e.Handled = true;
    }

    private enum WheelArea { Picture, Volume, Speed, Timeline }

    private WheelArea WheelRegion(Point point) => Covers(SpeedStrip, point) ? WheelArea.Speed
        : Covers(SeekTrack, point) ? WheelArea.Timeline
        : Covers(Rail, point) ? WheelArea.Volume : WheelArea.Picture;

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
        // 右键菜单「导航」组里的「窗口不在前台时单击画面播放/暂停」（2026-11-20，默认关）开着时，这条规矩整个让开：
        // 第一下点击就把播放/暂停切了 —— 判据本身仍是 WakeClick 那一份，开关只决定要不要认它。
        var handle = _window?.Handle ?? IntPtr.Zero;
        var foregroundNow = handle != IntPtr.Zero && Native.GetForegroundWindow() == handle;
        var activatesWindow = WakeClick.IsWaking(foregroundNow, _wasForeground, Now - _foregroundSinceAt,
            activationClickTogglesPlayback: false);
        if (!_wasForeground || !foregroundNow) _activationPictureClick = null;
        _wasForeground = foregroundNow;

        _wakingTap = activatesWindow && !ViewModel.ActivationClickTogglesPlayback;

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
        if (PressOnSkipButton(point)) return;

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

    // ---- 拖动标题栏移动窗口 -------------------------------------------------------
    //
    // Playback's title strip is client area, so moving the window by it is this page's own job. Done by
    // hand — press, moves, release — rather than by handing the press to the OS move loop, which from
    // inside a XAML island starts too late to see the button still held and leaves the window stuck to the
    // cursor afterwards: 「点击标题后窗口会固定在鼠标上」. <see cref="HostWindow.BeginDrag"/> has the why.

    /// <summary>
    /// Starts a drag when the press landed on the strip's blank space — not on any of the controls it
    /// carries, each of which has a click of its own — and the window is in a shape the user may move.
    /// </summary>
    private bool BeginWindowDrag(Point point, Pointer pointer)
    {
        if (_window?.PlaybackTitleBar != true) return false;

        if (!Covers(TitleStrip, point) || OnStripControl(point)) return false;

        if (!Native.GetCursorPos(out var grab) || !_window.BeginDrag(grab)) return false;

        // The capture keeps the moves arriving after the strip has slid out from under the point of the
        // window the cursor started on; the hold stops the reveal rule taking that strip away mid-drag,
        // since a drag reports nothing at all for as long as the hand holds still.
        _dragPointer = Root.CapturePointer(pointer) ? pointer : null;
        Hold(true, ChromeHold.Drag);
        return true;
    }

    /// <summary>画面按下先保留单击/双击；按住移动超过阈值才接管为拖窗。用屏幕坐标，窗口跟手时局部坐标不会变。</summary>
    private void TryBeginPictureDrag()
    {
        if (_pictureDragPress is not { } press) return;
        if (_inputSuspended || !Native.LeftButtonDown() || !ViewModel.IsCurrentInteraction(press.Context))
        {
            _pictureDragPress = null;
            return;
        }
        if (!Native.GetCursorPos(out var cursor)
            || Math.Abs(cursor.X - press.Grab.X) + Math.Abs(cursor.Y - press.Grab.Y) <= PictureDragPixels) return;

        _pictureDragPress = null;
        if (_window?.BeginDrag(press.Grab) != true) return;

        // 松手后 WinUI 仍可能递来 Tapped/DoubleTapped；这笔消费记录留到下一次按下，不能随 EndWindowDrag 清掉。
        _pictureDragged = true;
        _wakingTap = false;
        ResetActivationDoubleClick();
        DropTapHold();
        _dragPointer = Root.CapturePointer(press.Pointer) ? press.Pointer : null;
        Hold(true, ChromeHold.Drag);
        _window.DragTo(cursor);
    }

    /// <summary>
    /// Whether a point in the title strip is on one of the controls it carries. Its own method because the
    /// self-check reads it: a control left off this list is a control whose press starts a window drag
    /// instead.
    /// </summary>
    private bool OnStripControl(Point point) =>
        Covers(BackButton, point)
        || Covers(WindowButtons, point)
        || Covers(DanmakuInputBar, point);

    /// <summary>
    /// One step of the drag, from wherever the OS says the cursor is. Asked of the OS rather than read off
    /// the event because the window is moving with the pointer: what stays the same is its position
    /// <em>within</em> the window, and that is the only thing a pointer event can report.
    /// </summary>
    private void DragWindow()
    {
        if (_window is null) return;

        // The release the events can miss — over another monitor, over a window that opened on top, over
        // nothing of ours at all. The button's own state is the one thing that cannot get stuck.
        if (!Native.LeftButtonDown())
        {
            EndWindowDrag();
            return;
        }

        if (CursorScreen(out var cursor)) _window.DragTo(cursor);
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _pictureDragPress = null;
        if (_window?.Dragging != true) return;

        EndWindowDrag();
        e.Handled = true;
    }

    /// <summary>The capture going elsewhere — a flyout, another window taking the pointer — ends the drag.</summary>
    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e) => EndWindowDrag();

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        ResetActivationDoubleClick();
        EndWindowDrag();
    }

    private void EndWindowDrag()
    {
        _pictureDragPress = null;
        if (_window is null) return;

        // Cleared before the capture is given back, because releasing it raises CaptureLost straight back
        // into this method: what stops that being a loop is that there is nothing left to undo by then.
        var dragged = _window.Dragging;
        _window.EndDrag();

        if (_dragPointer is { } pointer)
        {
            _dragPointer = null;
            Root.ReleasePointerCapture(pointer);
        }

        // Only the drag's own hold. Releasing one nobody took would restart the idle countdown from here
        // and leave the chrome standing over the picture for another window's worth of it.
        if (dragged) Hold(false, ChromeHold.Drag);
    }

    /// <summary>
    /// 双击画面全屏. The pause half is <see cref="SecondTapOnPicture"/>, kept separate so the self-check can
    /// drive it without taking the window fullscreen.
    /// </summary>
    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        ResetActivationDoubleClick();
        if (!Attached || _inputSuspended) return;
        if (_pictureDragged)
        {
            DropTapHold();
            e.Handled = true;
            return;
        }
        if (!DoubleTapOnPicture(e.GetPosition(Root), e.OriginalSource))
        {
            DropTapHold();
            e.Handled = true;
            return;
        }
        ApplyPictureDoubleTap();
        e.Handled = true;
    }

    private void ApplyPictureDoubleTap()
    {
        SecondTapOnPicture();

        // 「双击触发全屏或还原操作时，不得呼出或显示任何 UI 控件」（用户令 2026-09-18）：把点画面
        // 那一路给的宽限当场收掉 —— 控件全部离屏、位置不再是显示理由，直到真手再动（轮询 HandStep
        // 过线才解锁，resize 的重报不解）。全屏切换自己的 Render 会把这一拍画上去；原生全屏那条路
        // 不经过 Render，这里得自己来一遍。
        if (_chrome.Silence(Now)) Render();

        ToggleFullscreen();
    }

    private bool DoubleTapOnPicture(Point point, object? origin) => TapOnPicture(point, origin)
        || (Covers(TitleStrip, point) && !OnStripControl(point) && !Covers(Cover, point));

    /// <summary>
    /// 点击画面暂停. Only over the picture: the chrome is full of controls, and the strips they sit on are
    /// hit-testable in their own right, so a click on the bar's empty half would otherwise pause the film
    /// the user was reaching past it to see.
    /// <para>
    /// Both halves of 「where did this land」 are handed over — the point and the element the framework hit.
    /// The second one is what keeps 「跳过片头后会自动暂停」 fixed: see <see cref="TapOnPicture"/>.
    /// </para>
    /// <para>
    /// A tap that did not land on the picture still has to say so. Without that, a later double click on the
    /// transport bar would find the pause value this tap recorded and 「undo」 it — stopping a film that was
    /// playing perfectly well.
    /// </para>
    /// </summary>
    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_pictureDragged)
        {
            ResetActivationDoubleClick();
            DropTapHold();
            e.Handled = true;
            return;
        }
        if (!Attached || _inputSuspended || !TapOnPicture(e.GetPosition(Root), e.OriginalSource))
        {
            ResetActivationDoubleClick();
            DropTapHold();
            return;
        }

        // WinUI 正常识别到双击时，第二下只发 DoubleTapped。若激活窗口后两下都被识别为 Tapped，
        // 在处理单击播放/暂停前补做双击。首击能否暂停仍由开关决定。
        if (CompleteActivationDoubleClick(e.PointerDeviceType))
        {
            _wakingTap = false;
            RestoreKeyboardFocus();
            ApplyPictureDoubleTap();
            e.Handled = true;
            return;
        }

        if (_wakingTap)
        {
            _wakingTap = false;
            // 「叫醒窗口的那一下不作数」指的是不暂停/不收提示，键盘却得跟着活过来：这一下把 Win32 焦点
            // 带进了岛，而 XAML 那头多半没人接（见 RestoreKeyboardFocus）——不接住，下一颗回车/Esc 就死在
            // 岛里（2026-10-02 用户报「点击第二屏的窗口之后回车/Esc 失灵」的正是这一拍）。
            RestoreKeyboardFocus();
            DropTapHold();
            e.Handled = true;
            return;
        }

        // 有跳过片头/片尾浮层时，点画面先把它收掉，且这一下**不暂停**（用户令 2026-09-25：「点击视频画面
        // 自动隐藏跳过按钮，不要触发暂停/开始」）。等同配置的关闭提示键（见 ShortcutCatalog.DismissSkip），
        // 点画面的意思是「别挡着，也别停」。收掉走 DismissSkip（内部 _skips.Decline），不是光把 SkipOffered 抹掉：
        // 10Hz 那拍 ApplySkipOffer 会照 SkipCoordinator 的状态把浮层再挂回来，只有 Decline 记下「这一段
        // 谢绝了」才压得住。攥着的那一下也一并作废，免得被紧接着的双击当成第一拍去撤。
        if (ViewModel.SkipOffered)
        {
            ViewModel.DismissSkip();
            RestoreKeyboardFocus();
            DropTapHold();
            e.Handled = true;
            return;
        }

        TapPicture();
        RestoreKeyboardFocus();
        e.Handled = true;
    }

    private bool CompleteActivationDoubleClick(PointerDeviceType device)
    {
        var first = _activationPictureClick;
        var press = _pictureMousePress;
        ResetActivationDoubleClick();
        if (device != PointerDeviceType.Mouse || press is not { } current || !ViewModel.IsCurrentInteraction(current.Context))
            return false;

        if (first is { } previous && previous.Context == current.Context)
        {
            var (milliseconds, width, height) = Native.DoubleClickSettings();
            if (previous.Click.Matches(current.Click, milliseconds, width, height)) return true;
        }

        if (current.ActivatesWindow) _activationPictureClick = (current.Click, current.Context);
        return false;
    }

    private void ResetActivationDoubleClick()
    {
        _activationPictureClick = null;
        _pictureMousePress = null;
    }

    /// <summary>
    /// The tap itself: recorded and held rather than issued, because the first click of a double click raises
    /// a <c>Tapped</c> too. The wait is <see cref="PictureTap.ClickDelayMilliseconds"/> — the same ruler
    /// mpv's own double-click window uses, and the same one the bundled uosc presses on
    /// (<c>momoka_click_pause_window</c> reads <c>input-doubleclick-time</c>, which <c>MpvUi.Build</c> now
    /// writes from that same constant): 两种模式、以及用户的参考 mpv 配置，一次点击的押后都是一把尺。
    /// <para>
    /// Its own method rather than only a handler body: <c>TappedRoutedEventArgs</c> cannot be constructed, so
    /// this is the only shape the self-check can reach.
    /// </para>
    /// </summary>
    private PlayerViewModel.InteractionContext _tapContext;

    private void TapPicture()
    {
        _tapContext = ViewModel.CaptureInteraction();
        _tap.First(ViewModel.Paused);
        _tapHold.Interval = TimeSpan.FromMilliseconds(PictureTap.ClickDelayMilliseconds);
        _tapHold.Start();
    }

    /// <summary>
    /// The hold expired with no second click: toggle playback and let the pause badge acknowledge it.
    /// Picture clicks do not reveal the controls, whether pausing or resuming.
    /// </summary>
    private void OnTapHoldElapsed(object? sender, object e)
    {
        _tapHold.Stop();

        if (_tap.Elapsed() && Attached && !_inputSuspended && ViewModel.IsCurrentInteraction(_tapContext))
        {
            // 点击手势的第二环（另两环见 OnPointerPressed 与 SecondTapOnPicture）。
            Log.Debug(LogCategory, "点击画面：攥够到点，下发暂停/播放");

            // 暂停与恢复都只反馈徽标；控件显隐继续由指针位置决定（用户令 2026-10-08）。
            ViewModel.TogglePause();
        }
    }

    /// <summary>
    /// The second click of a double click, playback side only — fullscreen is the caller's, which is what lets
    /// the self-check walk this path without moving the window.
    /// <para>
    /// Caught inside the hold there is nothing to undo, which is the whole point. Missed it — a double click
    /// slower than the hold — and the pause is put back to the value read before it, exactly as it used to be;
    /// what is new is that the badge is silenced either way, so the gesture no longer flashes 暂停 and then
    /// 播放 across the middle of the picture.
    /// </para>
    /// </summary>
    private void SecondTapOnPicture()
    {
        _tapHold.Stop();

        var undo = _tap.Second();

        // 点击手势的第三环（另两环见 OnPointerPressed 与 OnTapHoldElapsed）：没有值＝那一次暂停从来
        // 没下发过（快双击，干净），有值＝刚下发就撤回（慢双击，画面卡了一下）。
        Log.Debug(LogCategory, $"点击画面：双击的第二下（要撤回的暂停＝{(undo is { } value ? value : "无")}）");

        if (undo is { } before && Attached && ViewModel.IsCurrentInteraction(_tapContext)) ViewModel.SetPaused(before);

        _pulseMutedAt = Now;
        HidePulse();
    }

    /// <summary>This tap is off: it landed on a control, or the player is going away.</summary>
    private void DropTapHold()
    {
        _tapHold.Stop();
        _tap.Forget();
    }

    // ---- the keyboard -----------------------------------------------------------

    /// <summary>
    /// The player's own keys. On the control's own <c>KeyDown</c> rather than added with
    /// <c>handledEventsToo</c>, deliberately: a focused button has already handled Space by the time the
    /// event reaches here, and stealing it back would mean the button under the pointer could never be
    /// pressed with the keyboard.
    /// <para>
    /// 键位现在是可重绑的（「参考上图在设置中新增快捷键功能」，2026-09-08）：按下的键 ＋ 此刻的修饰键拼成一次
    /// <see cref="KeyStroke"/>，<see cref="ShortcutCatalog.Lookup"/> 查它绑到哪个动作，再由 <see cref="ShortcutHandlers"/>
    /// 那张 动作→处理器 表执行。这一头每个处理器仍是一句话 —— 一个窗口操作或一次视图模型调用；「键→动作」在
    /// Core 那张表、单测钉着，两张表靠动作 Id 对上。退出与跳过提示也使用同一套可重绑动作。
    /// 快退多少秒、倍速夹到哪、有没有下一集 —— 都不是键盘该回答的，这里一样不管。
    /// </para>
    /// </summary>
    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (ReferenceEquals(_lastDispatchedKeyEvent, e) || !Attached || _window is null || _inputSuspended || DanmakuInputFocused) return;

        if (!Dispatch(e.Key, out var wake, e.KeyStatus.IsExtendedKey, e.KeyStatus.WasKeyDown)) return;

        e.Handled = true;
        _lastDispatchedKeyEvent = e;

        // A keyboard command has no pointer behind it, so the chrome is shown wherever the pointer
        // happens to be resting — otherwise pressing Space over the middle of the picture changes the
        // playback state with nothing on screen to say so. 例外的几样不叫控件（wake=false），它们的回执
        // 都在画面上：收提示的两颗（回车确认 / Delete 关闭，用户令 2026-09-26 / 2026-11-02）、快退／快进、播放／暂停、全屏切换
        // （2026-10-07 / 2026-10-10）—— 判据在 <see cref="WakesChrome"/> 那张表里，Dispatch 与
        // ShortcutCommand 各取一次。姓名牌跟着 wake 走，wake 为假时鼠标根本没醒，不挂名。
        if (wake && _cursorHidden) _woke = $"按键 {e.Key}";
        if (wake && _chrome.WakeFully(Now)) Render();
    }

    /// <summary>提示键先于焦点按钮/滑条处理；提示收起后，同一次长按仍只属于提示。</summary>
    private void OnPreviewSkipShortcut(object sender, KeyRoutedEventArgs e)
    {
        if (ReferenceEquals(_lastDispatchedKeyEvent, e) || !Attached || _window is null || _inputSuspended || DanmakuInputFocused
            || _holds.HasFlag(ChromeHold.Menu) || _chrome.PictureMenuOpen
            || !SkipPromptShortcut(e.Key, e.KeyStatus.IsExtendedKey, e.KeyStatus.WasKeyDown)) return;
        e.Handled = true;
        _lastDispatchedKeyEvent = e;
    }

    private void OnPreviewSkipKeyUp(object sender, KeyRoutedEventArgs e)
    {
        // Space 的 Button.Click 在 KeyUp 发生：按下已交给提示，抬起也不能再点焦点按钮。
        if (ReleaseSkipPromptKey(e.Key, e.KeyStatus.IsExtendedKey)) e.Handled = true;
    }

    /// <summary>处理被按钮等焦点控件标记为 handled 的播放器快捷键，并避免与页面冒泡路重复派发。</summary>
    private void OnRootShortcut(object sender, KeyRoutedEventArgs e)
    {
        if (ReferenceEquals(_lastDispatchedKeyEvent, e) || !Attached || _window is null || _inputSuspended || DanmakuInputFocused
            || _holds.HasFlag(ChromeHold.Menu) || _chrome.PictureMenuOpen
            || !CanDispatchVirtualKey(e.Key, e.KeyStatus.IsExtendedKey)) return;
        var skipPrompt = KeyStrokeInterop.Token(e.Key, e.KeyStatus.IsExtendedKey) is { } token
            && ShortcutCatalog.Lookup(ViewModel.ShortcutBindings,
                ShortcutKeyCatalog.Stroke(token, Native.CtrlHeld, Native.AltHeld, Native.ShiftHeld), ViewModel.SkipOffered) is { } action
            && ShortcutCatalog.IsSkipPrompt(action);
        if (e.Handled && FocusedElement is ButtonBase or Slider
            && !HasExplicitShortcutBinding(e.Key, e.KeyStatus.IsExtendedKey) && !skipPrompt) return;

        if (!Dispatch(e.Key, out var wake, e.KeyStatus.IsExtendedKey, e.KeyStatus.WasKeyDown)) return;
        e.Handled = true;
        _lastDispatchedKeyEvent = e;
        if (wake && _cursorHidden) _woke = $"按键 {e.Key}";
        if (wake && _chrome.WakeFully(Now)) Render();
    }

    /// <summary>
    /// 集成模式的松开一路（2026-11-24 长按 ← / →）：按下开始等长按，松开立刻收尾。Root 用
    /// handledEventsToo 接，是因为方向键可能先被滑杆之类的控件标记 handled；我们要的是「这颗键不在了」
    /// 这一件事实，不是那一下该归谁执行。
    /// </summary>
    private void OnRootKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (!Attached || _window is null || _inputSuspended) return;
        ViewModel.ReleaseSeekKey((int)e.Key);
    }

    private KeyRoutedEventArgs? _lastDispatchedKeyEvent;

    private bool HasExplicitShortcutBinding(VirtualKey key, bool extended)
    {
        if (KeyStrokeInterop.Token(key, extended) is not { } token) return false;
        var stroke = ShortcutKeyCatalog.Stroke(token, Native.CtrlHeld, Native.AltHeld, Native.ShiftHeld);
        return ViewModel.ShortcutBindings.Values.Any(value => ShortcutCatalog.TryParse(value, out var stored) && stored == stroke);
    }

    /// <summary>
    /// 这一下有没有当成播放器键位处理掉。出现跳过提示时先匹配提示的确认/关闭动作，
    /// 提示收起后同一个键继续派发普通动作；退出全屏/停止也从同一份绑定表读取。
    /// <para>
    /// <paramref name="wakeChrome"/> 答的是「这一下要不要把整套控件叫出来」。跳过提示的那两颗不要 ——
    /// 「按回车/ESC 后会唤出进度条」（用户令 2026-09-26，关闭键 2026-11-02 换成 Delete 后同样适用）说的就是它们；收提示是「别挡着」，不是「要看控件」，
    /// 与点画面收提示（OnTapped 那一支，从来不给宽限）同一句话。退全屏那一支也不要（用户令 2026-10-10
    /// 「退出全屏的时候也不要自动显示播放控件」），判据与 F 键那一半同一句 <see cref="WakesChrome"/>。
    /// 其余键照旧给宽限 —— 键盘命令没有指针在场时，控件是唯一的回执；自己的回执在画面上的那几样见
    /// <see cref="WakesChrome"/>。
    /// </para>
    /// <para>
    /// 其余键走可重绑那张表：认不出的键、查不到动作、或没有处理器的，返回 false，那一下照旧不被吃掉。
    /// </para>
    /// </summary>
    private bool Dispatch(VirtualKey key, out bool wakeChrome, bool extended = false, bool repeated = false) =>
        ShortcutCommand(key, out wakeChrome, extended, repeated);

    private void ExitFullscreenOrStop()
    {
        if (ViewModel.NativeWindowPlayback) ViewModel.ExitNativeFullscreenOrStop();
        else if (_window!.Fullscreen || FullscreenWanted == true) SetFullscreen(false);
        else ViewModel.Stop();
    }

    private readonly HashSet<(VirtualKey Key, bool Extended)> _skipPromptKeys = [];

    private bool SkipPromptShortcut(VirtualKey key, bool extended, bool repeated)
    {
        if (_skipPromptKeys.Contains((key, extended)) && repeated) return true;
        if (!ViewModel.SkipOffered || KeyStrokeInterop.Token(key, extended) is not { } token) return false;
        var stroke = ShortcutKeyCatalog.Stroke(token, Native.CtrlHeld, Native.AltHeld, Native.ShiftHeld);
        return ShortcutCatalog.Lookup(ViewModel.ShortcutBindings, stroke, skipOffered: true) is { } action
            && ShortcutCatalog.IsSkipPrompt(action) && ShortcutCommand(key, out _, extended, repeated);
    }

    private bool ReleaseSkipPromptKey(VirtualKey key, bool extended) => _skipPromptKeys.Remove((key, extended));

    /// <summary>读取当前提示上下文与可重绑目录，再执行动作。</summary>
    private bool ShortcutCommand(VirtualKey key, out bool wakeChrome, bool extended = false, bool repeated = false)
    {
        wakeChrome = false;
        if (_skipPromptKeys.Contains((key, extended)))
        {
            if (repeated) return true;
            // 焦点转移可能漏掉 KeyUp；新的物理按下解除上一按的占用。
            _skipPromptKeys.Remove((key, extended));
        }
        wakeChrome = true;

        // 修饰键 KeyRoutedEventArgs 不带，从 Native 读（同改造前 Z/X 那套）。认不出的键当没有快捷键。
        if (KeyStrokeInterop.Token(key, extended) is not { } token) return false;

        var stroke = ShortcutKeyCatalog.Stroke(token, Native.CtrlHeld, Native.AltHeld, Native.ShiftHeld);
        var action = ShortcutCatalog.Lookup(ViewModel.ShortcutBindings, stroke, ViewModel.SkipOffered);
        if ((action is null || !ShortcutCatalog.IsSkipPrompt(action))
            && ViewModel.PictureInHostWindow && !stroke.Ctrl && !stroke.Alt && !stroke.Shift
            && (token is "Up" or "Down" or "PageUp" or "PageDown"))
        {
            var context = ViewModel.CaptureInteraction();
            var file = ViewModel.CaptureFreeze().FileGeneration;
            var previous = _statsKeyTail;
            _statsKeyTail = StatsKeyAsync(previous, context, file, token is "Up" or "PageUp", action);
            wakeChrome = false;
            return true;
        }
        if (action is null) return false;
        if (ShortcutCatalog.IsSkipPrompt(action)) _skipPromptKeys.Add((key, extended));

        // 长按 ← / →（2026-11-24）：单击照旧跳秒，按住半秒后 → 倍速、← 连续快退。视图模型拿着这一按
        // 的物理键去问 OS「还按着没有」，所以两条管线（这里的 KeyDown 与独占窗口的 momoka-shortcut）
        // 走的是同一段判据；自动重复就到这儿为止，不再每一条都跳一次。
        if (SeekHold.IsSeek(action))
        {
            wakeChrome = WakesChrome(action);
            ViewModel.NoteSeekKeyPress(action, (int)key, repeated);
            return true;
        }

        // 别的快捷键按下来时，先把还按着的方向键收尾：→ 的临时倍速要还原，← 的连续快退要停。
        ViewModel.CancelSeekHold();

        if (!ShortcutHandlers.TryGetValue(action, out var run))
        {
            wakeChrome = WakesChrome(action);
            return ViewModel.RunAdditionalShortcut(action);
        }

        // 这一下要不要把整套控件叫出来，由 <see cref="WakesChrome"/> 一处答。三条键路（岛内 OnKeyDown、
        // Win32 兜底、seek 滑杆自己的 KeyCommand）都从这一处过，所以判据只有一个。
        wakeChrome = WakesChrome(action);

        run();
        return true;
    }

    private bool CanDispatchVirtualKey(VirtualKey key, bool extended = false)
    {
        if (KeyStrokeInterop.Token(key, extended) is not { } token) return false;
        return CanDispatchStroke(ShortcutKeyCatalog.Stroke(token, Native.CtrlHeld, Native.AltHeld, Native.ShiftHeld));
    }

    private Task _statsKeyTail = Task.CompletedTask;

    private async Task StatsKeyAsync(Task previous, PlayerViewModel.InteractionContext context, long? file, bool up, string? action)
    {
        try
        {
            await previous.ConfigureAwait(true);
            var handled = await ViewModel.ScrollStatsAsync(context, file, up).ConfigureAwait(true);
            if (handled != false || !ViewModel.IsCurrentInteraction(context) || action is null) return;
            if (ShortcutHandlers.TryGetValue(action, out var run)) run();
            else ViewModel.RunAdditionalShortcut(action);
            if (WakesChrome(action) && _chrome.WakeFully(Now)) Render();
        }
        catch (Exception error) { Log.Debug("播放器", $"统计按键未执行：{error.Message}"); }
    }

    /// <summary>
    /// 这一下可重绑键要不要把整套控件叫出来（<see cref="ChromeReveal.WakeFully"/> 那条一秒二的宽限）。
    /// <para>
    /// 默认要：键盘命令没有指针在场，屏上什么都不动的话，按下去像没按。下面这几样例外，因为它们的回执在
    /// 画面上看得见，再压一屏控件上去只是挡着 ——
    /// <list type="bullet">
    /// <item><b>快退／快进</b>（用户令 2026-10-10「集成模式下快进或者快退的时候不要自动显示播放控件」）：
    /// 回执是画面当场跳到新位置。</item>
    /// <item><b>播放／暂停</b>（2026-10-07「暂停时不要自动显示播放控件」，2026-10-10 补上恢复那一半）：
    /// 回执是那枚一秒的暂停／播放徽标。两个方向都不给 —— 只给一边，同一颗键的两个方向就会有两种行为。</item>
    /// <item><b>全屏切换</b>（2026-10-10「退出全屏的时候也不要自动显示播放控件」；问实了进全屏同样不给）：
    /// 回执是窗口形状本身变了。Esc 退全屏那一支取的是本表的同一个答案。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>去掉的只是那条强制宽限，不是位置判据。</b>指针本来就停在唤出带里（或压在控件本体上）的时候，
    /// 控件照旧按位置留着 —— 这几条令说的是「别主动弹出来」，不是「把这些控件收走」。方向键改绑到别的
    /// 动作上时也照改后的来：判据认的是动作，不是键。
    /// </para>
    /// </summary>
    private static bool WakesChrome(string action) => action switch
    {
        "seek-backward" or "seek-forward" or "seek-backward-long" or "seek-forward-long"
            or "seek-backward-fine" or "seek-forward-fine" or "subtitle-seek-previous" or "subtitle-seek-next" => false,
        "toggle-pause" => false,
        "toggle-fullscreen" or "volume-up" or "volume-down" or "toggle-mute" => false,
        ShortcutCatalog.ExitPlayback or ShortcutCatalog.DismissSkip or ShortcutCatalog.TakeSkip => false,
        _ => true
    };

    private Dictionary<string, Action>? _shortcutHandlers;

    /// <summary>
    /// 动作 Id → 原有窗口相关动作怎么执行；新增窗口无关动作由驻留 view model 接手。Core 那张表（<see cref="ShortcutCatalog"/>）定
    /// 「键→动作」，这张表定「动作→干什么」，靠动作 Id 对上。这一头必须留在页面：音量增减和静音要顺带闪一下
    /// 音量条（走会闪条的页面包装 <see cref="NudgeVolume"/> / <see cref="ToggleMute"/>，不是直接调视图模型），
    /// 全屏和置顶是窗口的事、mpv 一无所知。<b>少一个动作没有处理器 = 那颗键按下去没反应</b>，自检
    /// <c>ProbeShortcuts</c> 拿这张表的键和 <see cref="ShortcutCatalog.Actions"/> 逐一对比，正是防这种静默死键。
    /// 懒建一次；只读键、不执行 —— 建这张表不会真去动 mpv，所以自检在没真播的时候读它也安全。
    /// </summary>
    private Dictionary<string, Action> ShortcutHandlers => _shortcutHandlers ??= new(StringComparer.Ordinal)
    {
        [ShortcutCatalog.ExitPlayback] = ExitFullscreenOrStop,
        [ShortcutCatalog.DismissSkip] = () => ViewModel.DismissSkip(),
        [ShortcutCatalog.TakeSkip] = () => ViewModel.TakeSkip(),
        ["toggle-pause"] = () => ViewModel.TogglePause(),
        ["seek-backward"] = () => ViewModel.SeekBackward(),
        ["seek-forward"] = () => ViewModel.SeekForward(),
        ["seek-backward-long"] = () => ViewModel.SeekBackwardLong(),
        ["seek-forward-long"] = () => ViewModel.SeekForwardLong(),
        ["volume-up"] = () => NudgeVolume(KeyStep),
        ["volume-down"] = () => NudgeVolume(-KeyStep),
        ["toggle-fullscreen"] = ToggleFullscreen,
        ["toggle-mute"] = ToggleMute,
        ["previous-episode"] = () => ViewModel.PreviousEpisode(),
        ["next-episode"] = () => ViewModel.NextEpisode(),
        ["toggle-pin"] = TogglePinByHand,
        [PlayerMenuCatalog.BackgroundClickShortcut] = () => ViewModel.ToggleActivationClickPlayback(),
        ["chapter-previous"] = () => ViewModel.StepChapter(-1),
        ["chapter-next"] = () => ViewModel.StepChapter(1),
        ["speed-down"] = () => ViewModel.NudgeSpeed(-0.1),
        ["speed-up"] = () => ViewModel.NudgeSpeed(0.1),
        ["speed-reset"] = () => ViewModel.SetSpeed(1.0),
        ["subtitle-delay-decrease"] = () => ViewModel.NudgeDelay(subtitle: true, -0.1),
        ["subtitle-delay-increase"] = () => ViewModel.NudgeDelay(subtitle: true, 0.1),
        ["audio-delay-decrease"] = () => ViewModel.NudgeDelay(subtitle: false, -0.1),
        ["audio-delay-increase"] = () => ViewModel.NudgeDelay(subtitle: false, 0.1)
    };

    /// <summary>
    /// 空格总归「播放/暂停」——包括落点不在页面上的那几下。挂在 <see cref="Root"/> 上、带着
    /// <c>handledEventsToo</c>（构造函数里注册），因为键盘到不了 <see cref="OnKeyDown"/> 的情形有三种，
    /// 页面那路一个都救不了：
    /// <list type="bullet">
    /// <item>焦点被 chrome 的滑条一类拿走：值被标了已处理，页面（特意不带 handledEventsToo）收不到。</item>
    /// <item>焦点停在控件上、控件又没处理空格：能到，但这一路先把已处理的和没处理的一并收齐，行为才齐。</item>
    /// <item>焦点被 <see cref="OnChromeClick"/> 送回页面之前的那一瞬。</item>
    /// </list>
    /// <para>
    /// 两条让路。其一，重绑：空格若已不归 <c>toggle-pause</c>（设置里被让给了别的动作），这里直接返回、
    /// 不标已处理，那一下照旧走 <see cref="OnKeyDown"/> 的表 —— 这边只认「空格＝播放/暂停」这一种世界。
    /// 其二，焦点正停在 <see cref="ButtonBase"/> 上时不接：那是键盘 Tab 走到的按钮，空格按按钮的规矩按下
    /// 它才是对的；缺了这条豁免，停在播放键上的空格会被这里暂停一次、又被按钮 KeyUp 的 Click 播放一次，
    /// 按了个寂寞。点出来的焦点不成气候 —— <see cref="OnChromeClick"/> 当场把它还给页面。
    /// </para>
    /// <para>
    /// 处理完标已处理，<see cref="OnKeyDown"/> 那路（在树上更靠外、这次冒泡到不了）和它自己都不会再来
    /// 第二遍：焦点在页面上时空格从 <see cref="OnKeyDown"/> 走，根本不经过 Root；焦点在别处时只经过这里。
    /// 一颗键永远只走一条路。
    /// </para>
    /// </summary>
    private void OnSpaceShortcut(object sender, KeyRoutedEventArgs e)
    {
        if (ReferenceEquals(_lastDispatchedKeyEvent, e) || e.Key != VirtualKey.Space || !Attached || _window is null || _inputSuspended || DanmakuInputFocused) return;

        var stroke = new KeyStroke("Space", Native.CtrlHeld, Native.AltHeld, Native.ShiftHeld);
        if (ShortcutCatalog.Lookup(ViewModel.ShortcutBindings, stroke, ViewModel.SkipOffered) != "toggle-pause") return;
        if (FocusedElement is ButtonBase) return;

        // 这一下不唤控件，**两个方向都不唤**（用户令 2026-10-07「暂停时不要自动显示播放控件」，2026-10-10
        // 补上恢复那一半）：回执是那枚一秒的暂停／播放徽标，控件显隐继续由指针位置决定。这条专路没经过
        // <see cref="ShortcutCommand"/>，所以那一处的 <see cref="WakesChrome"/> 在它这儿不生效 —— 整段宽限
        // 一并去掉，两半自然一致；从前这里只放过暂停那一半，恢复照旧给宽限，同一颗空格于是按出两种行为。
        ViewModel.TogglePause();
        e.Handled = true;
        _lastDispatchedKeyEvent = e;
    }

    /// <summary>
    /// 点过的 chrome 按钮把焦点还给页面。WinUI 的规矩是点一颗按钮、焦点就停在它身上，而从那一下起空格是
    /// 那颗按钮的、↑↓ 是它邻居的 —— 用户的手在控制条上点完，打算的却仍是「按空格暂停」。Click 冒泡到
    /// <see cref="Root"/> 时按钮自己的事已经做完（命令执行、菜单张开），此刻把焦点收回页面，谁也不少什么。
    /// <para>
    /// 带 Flyout 的按钮不收：菜单条要靠焦点接管上下键，而且它们本来就不吃空格。真正用 Tab 走到按钮上的
    /// 焦点不经过 Click，不受影响 —— 那一路空格按按钮的规矩来（<see cref="OnSpaceShortcut"/> 的豁免）。
    /// </para>
    /// </summary>
    private void OnChromeClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ButtonBase || !Attached || Visibility != Visibility.Visible) return;

        // 带 Flyout 的按钮例外（这套投影里 Flyout 挂在 Button 上）：菜单要靠焦点接管上下键。
        if (sender is Button { Flyout: not null }) return;

        Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// 把键盘焦点收回页面 —— 仅当此刻没有任何元素持有焦点。WinUI 的规矩是点击非控件区域不移动 XAML 焦点，
    /// 而播放页自己从不抢焦点：进场、点画面叫醒窗口之后，Win32 焦点都在岛里、XAML 那头却没有人接 ——
    /// 没有焦点元素就没有路由事件，页面两条键路（<see cref="OnKeyDown"/>、<see cref="OnSkipKeyFallback"/>）
    /// 一次都听不见，键死在岛里；钩子那一问（焦点在岛里＝XAML 自己收）也照旧放行，三条路全哑
    /// （2026-10-02 用户报「点击第二屏的窗口之后回车/Esc 失灵」）。点过画面就是「键盘归播放器」的意思，
    /// 焦点跟着点走。已有元素持有焦点（控件、弹层）时一概不动 —— 不抢按钮的空格，同 OnKeyDown 的规矩。
    /// </summary>
    private void RestoreKeyboardFocus()
    {
        if (!Attached || _window is null || _inputSuspended || DanmakuInputFocused) return;
        if (FocusedElement is not null) return;
        Focus(FocusState.Programmatic);
    }

    // ---- Win32 键盘兜底 ----------------------------------------------------------
    //
    // 「新增esc退出全屏 按空格开始播放」（2026-09-15）。OnKeyDown 和 OnSpaceShortcut 都只在 Win32
    // 键盘焦点落进 XAML 岛里时才响；全屏播放期间前台被 Edge、AyuGram 这类抢走过再回来，或焦点落在
    // 宿主窗口和视频子窗口上时，键被 DefWindowProc 吞掉 —— 用户日志里十三天「按键/空格」唤醒一次都
    // 没有，全是这条。窗口的线程级 WH_KEYBOARD 钩子在焦点不在岛里时把空格、Esc、回车和 Delete 送到这里；焦点在
    // 岛里时它一概放行，两条路永远只有一条出键。

    /// <summary>
    /// 接不接这一下。菜单/弹层开着让路，其余只认空格、Esc、回车和 Delete 四颗。
    /// <para>
    /// 回车是 2026-09-30 补进来的（用户报「按回车和 esc 确认跳过不生效」）：跳过提示立着时回车＝确认跳过
    /// （原 Y，用户令 2026-09-26），而这一颗过去在这条兜底路上被整个丢掉了 —— <c>HostWindow</c> 的钩子
    /// 根本不往上送。焦点掉出 XAML 岛（全屏期间前台被别的应用抢过、焦点落在宿主窗或视频子窗上）时，
    /// 岛内那两条键路一条都听不见，于是提示立着、回车按下去没反应。Delete 2026-11-02 接替 Esc 当关闭键，
    /// 同样补进这条兜底路 —— 否则焦点一掉出岛，新键又只在岛内有效。接进来之后由
    /// <see cref="Dispatch"/> 决定它们有没有事可做 —— 提示不在时回车/Delete 会落到可重绑那张表，查不到
    /// 动作就返回 false、钩子照旧放行，不抢别人（比如焦点停在按钮上按回车＝按那颗按钮）的键。
    /// </para>
    /// </summary>
    /// <summary>
    /// 岛内此刻有没有元素真接着键盘。钩子问的：焦点 HWND 在岛里通常等于「XAML 自己收、兜底路放行」，
    /// 但有一段「焦点进了岛、XAML 没人接」的状态（点击叫醒窗口那一拍、进场那一拍；见
    /// <see cref="RestoreKeyboardFocus"/>）—— 那时键掉进岛里就死，兜底路要替 XAML 收下。回答由页面给，
    /// 钩子在线程上、与本页同一线程（线程钩子），读 FocusManager 无跨线之忧。
    /// </summary>
    public bool IslandKeyboardFocusAlive => FocusedElement is not null;

    /// <summary>
    /// 此刻持有键盘焦点的元素。WinUI 3 里无参 <see cref="FocusManager.GetFocusedElement()"/> 恒返回 null
    /// （它靠 CoreWindow，桌面岛没有），必须走 <see cref="FocusManager.GetFocusedElement(XamlRoot)"/>。
    /// 用错的话「岛内有人接键」永远判成假，窗口钩子会把播放器快捷键从所有输入框手里抢走 ——
    /// 搜索框里按不出字母正是这一条（2026-11-25 用户报）。
    /// </summary>
    private object? FocusedElement =>
        XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null;

    /// <summary>
    /// 接。与岛内两条键路同一句话（<see cref="Dispatch"/>）：Esc 全屏则退全屏、非全屏则停止播放；Delete
    /// 只在提示立着时关闭提示、回车只在提示立着时确认跳过；空格走可重绑表 —— 表里默认绑在 toggle-pause 上，
    /// 重绑走了兜底路跟着走，岛内岛外永远做同一件事。
    /// <para>
    /// 播放层不在屏上（收起、退场已落定）时一概不接：这时按键属于浏览页的输入框，兜底路只服务正在播放的画面。
    /// </para>
    /// </summary>
    bool IWin32KeySink.WantsKey(int virtualKey, bool extended)
    {
        if (!Attached || Visibility != Visibility.Visible || _inputSuspended || DanmakuInputFocused
            || _holds.HasFlag(ChromeHold.Menu) || _chrome.PictureMenuOpen)
            return false;
        return KeyStrokeInterop.Token((VirtualKey)virtualKey, extended) is { } token
            && CanDispatchStroke(ShortcutKeyCatalog.Stroke(token, Native.CtrlHeld, Native.AltHeld, Native.ShiftHeld));
    }

    private bool CanDispatchStroke(KeyStroke stroke) =>
        ShortcutCatalog.Lookup(ViewModel.ShortcutBindings, stroke, ViewModel.SkipOffered) is not null;

    void IWin32KeySink.Handle(int virtualKey, bool extended)
    {
        var key = (VirtualKey)virtualKey;
        if (KeyStrokeInterop.Token(key, extended) is not { } token) return;
        var stroke = ShortcutKeyCatalog.Stroke(token, Native.CtrlHeld, Native.AltHeld, Native.ShiftHeld);
        if (!CanDispatchStroke(stroke)) return;
        if (!Attached || _inputSuspended || !Dispatch(key, out var wake, extended)) return;

        // 姓名牌：兜底路自己的名字，和 XAML 那两路（「按键 X」「空格（播放/暂停）」）分得开 ——
        // 以后日志里见到「（Win32 兜底）」就是焦点掉出岛的那一阵。收提示那两颗与落在暂停上的
        // toggle-pause 都不给控件宽限（wake=false，用户令 2026-09-26 / 2026-10-07），鼠标没醒不挂名。
        if (wake && _cursorHidden) _woke = key == VirtualKey.Space ? "空格（播放/暂停，Win32 兜底）" : $"按键 {key}（Win32 兜底）";
        if (wake && _chrome.WakeFully(Now)) Render();
    }

    /// <summary>
    /// <summary>
    /// 自检：上面两条 Root 接线（空格拦截、chrome 焦点归还）都真的挂上了。注册被拆掉是「按空格没反应」
    /// 最静默的死法 —— 键盘到不了页面那一路，屏上什么都看不见，编译也看不出，只有这里能问。
    /// </summary>
    internal bool SpaceAndFocusWiringArmed => _spaceShortcutArmed && _chromeBlurArmed && _skipKeyArmed && _skipPreviewArmed;

    private bool _spaceShortcutArmed;
    private bool _chromeBlurArmed;

    /// <summary>全局快捷键的 handledEventsToo 接线是否挂上。</summary>
    private bool _skipKeyArmed;
    private bool _skipPreviewArmed;

    // ---- the window -------------------------------------------------------------

    private void OnToggleFullscreen(object sender, RoutedEventArgs e) => ToggleFullscreen();

    /// <summary>Fullscreen belongs to the video owner, never to an empty control window.</summary>
    private void ToggleFullscreen()
    {
        if (!ViewModel.PictureInHostWindow)
        {
            ViewModel.ToggleNativeFullscreen();
            return;
        }
        if (_window is null) return;

        SetFullscreen(!(FullscreenWanted ?? _window.Fullscreen));
    }

    /// <summary>
    /// 进／退全屏, said as a state rather than a flip. Two callers want it this way: the button and the F key
    /// want the flip (<see cref="ToggleFullscreen"/>), and 开始播放后自动全屏 wants a plain 「进全屏」 that a
    /// second call cannot undo — 「开播那一下按一次 toggle」 would be right only while the window happened not
    /// to be fullscreen already, which is exactly the case a user in fullscreen for the last film is in.
    /// <para>
    /// Setting it to what it already is is nothing at all: <see cref="HostWindow.Fullscreen"/> returns early
    /// on an unchanged value, and the glyph is written the same either way.
    /// </para>
    /// </summary>
    internal void SetFullscreen(bool on)
    {
        if (!ViewModel.PictureInHostWindow)
        {
            ViewModel.SetNativeFullscreen(on);
            // 画面不在宿主窗里时全屏归 mpv 管，但浮层是同一棵 XAML —— 两档尺寸照走。判据与别处同一个：
            // 全屏**或最大化**都是大档（宿主窗这一刻的形态照样读得到）。
            ApplyTitleScale(on || _window?.IsMaximized == true);
            return;
        }
        if (_window is null) return;

        // 进退全屏之前先收掉标题条拖动（2026-09-18）：双击标题那一路，第二下按下可能已经拿了拖动
        // （Hold(Drag) on、窗口记着拖动起点），DoubleTapped 的全屏切换随后就到 —— 拖着的状态进全屏，
        // DragTo 的 Fullscreen 分支会把起点丢掉，而 Hold 没人放，控件从此被钉在屏上
        // （实机日志 11:36:57-11:37:16：hold=True 挂了 9~18 秒，按住鼠标=False，控件永不隐藏）。
        EndWindowDrag();

        RequestFullscreen(on);
    }

    /// <summary>立即改窗口状态；保留帧那一段由 <c>ChangeWindowAsync</c> 负责。</summary>
    private void ApplyFullscreen(bool on)
    {
        if (_window is not { } window) return;
        window.Fullscreen = on;
        // 两档尺寸跟着窗口形态走（用户令 2026-09-28「参考独占模式为集成模式的窗口和全屏设置
        // 不一样的标题尺寸」，见 ApplyTitleScale）。判据是「全屏**或最大化**」——退全屏时若回到的是
        // 最大化那一档，大档要留着（`IsMaximized` 在退全屏那一拍还读不到，随后那次 WM_SIZE 会由
        // `SyncChromeScale` 补上，两边都是同一个判据）。
        ApplyTitleScale(on || window.IsMaximized);
        FullscreenGlyph.Glyph = Glyph(window.Fullscreen ? FullscreenExitCode : FullscreenEnterCode);

        // 右上角那一颗的图标也跟着走（全屏时它是「窗口化」）。Render 只在标题条露着的时候才更新它，
        // 而按 F 或 Esc 进出全屏之后，人往往是**把鼠标移到右上角去看**的 —— 那时候才更新就已经晚了。
        UpdateMaximizeGlyph();

        // 挂名（第二十一报补上的最后一条漏牌的显示路）。进出全屏会让 Render 重排控件，藏着的光标可能
        // 因此回到屏上；不挂名的话下一份日志里那一行读到的是「未标注的显示路径」，而这条路其实一直
        // 有出处 —— 全屏只能由按钮、F 键、Esc 或开播自动全屏触发，全是人的动作。
        if (_cursorHidden) _woke = on ? "进全屏" : "退全屏";

        Render();
    }

    private void OnTogglePin(object sender, RoutedEventArgs e) => TogglePinByHand();

    /// <summary>
    /// 用户亲手拨置顶开关的那一下 —— 按钮和 T 键（toggle-pin）都从这儿走。除了立起/放下窗口的置顶，
    /// 还要把选择记进设置（「对播放页面"是否置顶"的设置进行持久化保存，程序重启后仍保留上次选择」，
    /// 2026-09-15）：恢复进场那一档是 <c>EnterPlayer</c> 的事，探针与退出播放的放下不记账，只有用户
    /// 亲手拨的这一下才算数。
    /// <para>
    /// **2026-09-29～2026-11-20 那套「播放时自动置顶，暂停时自动取消置顶」已撤**（用户令「持久化保存
    /// 播放页面右上角的置顶状态，不再固定设置为置顶」）：这一下从此一直撑到用户下一次动手，播放、暂停、
    /// 换片都不再把它按回去。独占模式那颗图钉改的是 mpv 窗口的 <c>ontop</c>，同样只认人拨，观察路把
    /// 它写回这份设置。
    /// </para>
    /// </summary>
    private void TogglePinByHand()
    {
        if (_window is null) return;

        SetPinned(!_window.TopMost);
        ViewModel.SavePinTopmost(_window.TopMost);
    }

    /// <summary>
    /// 置顶 on or off, in one place: the window, the button's own two looks, and the two sentences that tell
    /// somebody without a pointer which way the switch is thrown.
    /// <para>
    /// There is one piece of state now — <see cref="HostWindow.TopMost"/> — and this is the only thing that
    /// reads or writes it on this page. It used to live in two places at once, the window's flag and a
    /// <c>ToggleButton.IsChecked</c>, kept in step by three separate pairs of assignments: the T key, the
    /// button's own click, and the reset on the way out of the player. The fullscreen button next to it has
    /// been the right shape all along — one real piece of state on the window, one glyph swapped on screen.
    /// </para>
    /// <para>
    /// <b>已置顶那一档 2026-09-29 又改过一次</b>（用户令「置顶不要长亮，改为非置顶的时候图标是斜的，置顶的
    /// 时候恢复原样」）：上一版（2026-09-28 深夜第五批）状态由「整颗常亮」表示 —— 底换成悬停那一档的白、
    /// 图标转深色；用户不要那层长亮的底了，状态改画在**图钉的姿势**上：未置顶斜着（<see cref="PinTiltDegrees"/>）、
    /// 置顶立正，底与墨色从此与其余几颗同一套（只有悬停那一句）。独占那头同一批换（<c>TopBar.lua</c> 的
    /// MOMOKA[topbar-pin-tilt]），两边的姿势同一个方向。
    /// </para>
    /// <para>
    /// The window is checked for null separately because the page's constructor calls this before
    /// <see cref="Attach"/> has run: the button's look and both sentences have to start out agreeing with each
    /// other, and the alternative is a second copy of the starting state written into the markup.
    /// </para>
    /// </summary>
    private void SetPinned(bool pinned)
    {
        if (_window is not null) _window.TopMost = pinned;

        // 状态画在图钉的姿势上（用户令 2026-09-29）：未置顶斜着、置顶立正。转的是外面的 Viewbox（两档尺寸
        // 的落点），RenderTransform 不进布局，两档的实框读数不受它搅动；原点写死在 XAML 的
        // RenderTransformOrigin（0.5,0.5），这里只动角度。常亮那一层底同日撤下 —— 底从此只有悬停/按下
        // 模板那两档，与其余几颗同一套。
        if (PinGlyphBox.RenderTransform is Microsoft.UI.Xaml.Media.RotateTransform tilt)
            tilt.Angle = pinned ? 0 : PinTiltDegrees;

        SetStripGlyphInk(_stripHot);

        AutomationProperties.SetName(PinButton, PinIndicator.Name(pinned));
        ToolTipService.SetToolTip(PinButton, PinIndicator.Tip(pinned));
    }

    // ---- 最小化 / 最大化 / 关闭 ---------------------------------------------------
    //
    // The player's, not the shell's, since the strip they sit in is the player's: playback takes the
    // caption off the window so the picture can reach the top edge, and these three are what is left of
    // it. Owning them here is also what lets them hide with the reveal rule instead of standing over the
    // picture for the whole film.

    /// <summary>
    /// 指针在这一栏里动一下：把**压着的那一颗**（统计／置顶／最小化／最大化）的图标换成深色，其余几颗回白。
    /// <para>
    /// 用户令 2026-09-27 傍晚第五批：「这四个按钮鼠标移到上面的时候要用白色亚克力背景」，问实了＝白底上的
    /// 图标要转深色。**底色那半归框架的 Button 模板**（那四颗各自把 `ButtonBackgroundPointerOver` 按到了
    /// 调色板上，模板进那一态就换，自检读得到）；**图标这半只能走这里** —— 模板换的是
    /// `ContentPresenter.Foreground`，而 `FontIcon`／`PathIcon` 的 `Foreground` 不从那里继承下来
    /// （2026-09-27 实测：模板那一层换了、图标还是白的）。
    /// </para>
    /// <para>
    /// **一格一格地判**（2026-09-27 傍晚第五批的第二趟）：第一版写成「指针在这一栏里＝四颗一起转深色」，
    /// 用户当场问「怎么是四个按钮一起变色」—— 反馈本来就该只落在被压着的那一颗上，其余几颗是白的才对。
    /// </para>
    /// <para>
    /// 判据取自事件源往上的祖先链，而不是每颗自己的 <c>PointerEntered</c>／<c>PointerExited</c>：指针从一颗
    /// 挪到隔壁时那两个事件的先后没有保证，按先后判会留下「压着 B、图标却是白的」那一帧；问「源在哪颗底下」
    /// 与先后无关。出口另有一条：<see cref="OnWindowButtonsPointerExited"/> —— 指针离开这一栏时不再有移动事件。
    /// </para>
    /// </summary>
    private void OnWindowButtonsPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        Button? under = null;

        for (var node = e.OriginalSource as DependencyObject;
             node is not null && !ReferenceEquals(node, WindowButtons);
             node = VisualTreeHelper.GetParent(node))
        {
            if (node is not Button button || !StripInks(button)) continue;

            under = button;
            break;
        }

        SetStripGlyphInk(under);
    }

    /// <summary>指针离开这一栏（或落在栏里的空处）—— 余下的几颗一起抬回白。</summary>
    private void OnWindowButtonsPointerExited(object sender, PointerRoutedEventArgs e) => SetStripGlyphInk(null);

    /// <summary>这一颗的图标归 <see cref="SetStripGlyphInk"/> 管吗（关闭那颗不管：它悬停时是红的）。</summary>
    private bool StripInks(Button button) =>
        ReferenceEquals(button, PinButton)
        || ReferenceEquals(button, MinimizeButton) || ReferenceEquals(button, MaximizeButton);

    /// <summary>
    /// 这几颗的图标此刻各是什么色：<paramref name="hot"/> 那一颗（指针压着的）用深色，其余几颗回白；
    /// 传 null 就是全白（指针不在这几颗上）。
    /// <para>
    /// 关闭那颗**不在名单里**：它悬停时是红的，红底上的白叉本来就是对的（用户令只说「这四个按钮」）。
    /// </para>
    /// <para>
    /// 置顶那颗 2026-09-29 起与其余两颗同一句：状态改画在图钉的姿势上（<see cref="SetPinned"/>），不再有
    /// 「已置顶时常亮、墨色跟着钉死在深色」那一档 —— 独占 <c>TopBar.lua</c> 里
    /// <c>lit = is_hover or (button.is_pin and state.ontop)</c> 那半句同日一起撤。
    /// </para>
    /// </summary>
    internal void SetStripGlyphInk(Button? hot)
    {
        _stripHot = hot;

        if (Resources["PlayerStripHoverInkBrush"] is not Brush ink) return;
        if (Resources["PlayerInkBrush"] is not Brush rest) return;

        PinGlyph.Foreground = ReferenceEquals(hot, PinButton) ? ink : rest;
        MinimizeGlyph.Foreground = ReferenceEquals(hot, MinimizeButton) ? ink : rest;
        MaximizeGlyph.Foreground = ReferenceEquals(hot, MaximizeButton) ? ink : rest;
    }

    // ---- 底部那一排按钮（进度条上方）------------------------------------------------
    //
    // 悬停/按下两档与右上那几颗同一套（用户令 2026-09-29「集成模式进度条上方的按钮，鼠标移动到按钮上时
    // 背景过于透明，请参考右上角的按钮进行修改」）。底与前景那半归框架的 Button 模板：那四个键按在这一行
    // 的行字典里（见 PlayerPage.xaml 的 TransportRow），模板进两态就取用。图标墨色这半只能走这里 ——
    // 理由与右上那句相同：模板换的是 ContentPresenter.Foreground，FontIcon 的 Foreground 不从那里继承下来
    // （2026-09-27 实测）。

    /// <summary>
    /// 指针在这一排里动一下：把**压着的那一颗**的图标换成深色，其余几颗回白。
    /// <para>
    /// 判据与右上那一条同一句：取自事件源往上的祖先链（到 TransportRow 为止），不按 PointerEntered／
    /// PointerExited 的先后判 —— 那两个事件的先后没有保证。一排里**每一颗都入名单**（没有右上那颗
    /// 「关闭」那样的例外：这一排悬停一律是白底）。
    /// </para>
    /// </summary>
    private void OnTransportPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        Button? under = null;

        for (var node = e.OriginalSource as DependencyObject;
             node is not null && !ReferenceEquals(node, TransportRow);
             node = VisualTreeHelper.GetParent(node))
        {
            if (node is Button button) { under = button; break; }
        }

        SetTransportGlyphInk(under);
    }

    /// <summary>指针离开这一排（或落在排里的空处）—— 余下的几颗一起抬回白。</summary>
    private void OnTransportPointerExited(object sender, PointerRoutedEventArgs e) => SetTransportGlyphInk(null);

    /// <summary>
    /// 这一排的按钮与各自内容里那颗 FontIcon，按行序排（倍速键的内容是文字，进不了这份名单）。
    /// 取图标走 <see cref="GlyphOf"/>：2026-11-03 起按钮内容外面包了一格影子宿主（见 PlayerPage.Ink.cs），
    /// 直接 <c>Content is FontIcon</c> 会一颗都找不到 —— 那时整排的悬停变色会静默失灵。
    /// </summary>
    private IEnumerable<(Button Button, FontIcon Glyph)> TransportGlyphs()
    {
        foreach (var group in new[] { TransportLeft, TransportMiddle, TransportRight })
            foreach (var child in group.Children)
                if (child is Button button && GlyphOf(button) is { } glyph)
                    yield return (button, glyph);
    }

    /// <summary>
    /// 底部一排的图标此刻各是什么色：<paramref name="hot"/> 那一颗（指针压着的）用深色，其余几颗回白。
    /// 弹幕显示开关开启时也有常驻浅底，图标保持深色；刷新开关时保留当前指针所在的那颗。
    /// </summary>
    private Button? _transportHotButton;

    internal void SetTransportGlyphInk(Button? hot)
    {
        _transportHotButton = hot;
        if (Resources["PlayerStripHoverInkBrush"] is not Brush ink) return;
        if (Resources["PlayerInkBrush"] is not Brush rest) return;

        foreach (var (button, glyph) in TransportGlyphs())
            glyph.Foreground = ReferenceEquals(hot, button)
                || ReferenceEquals(button, DanmakuToggleButton) && Attached && ViewModel.DanmakuShown ? ink : rest;
    }

    private void OnMinimizeWindow(object sender, RoutedEventArgs e) => _window?.Minimize();

    private void OnToggleMaximizeWindow(object sender, RoutedEventArgs e) => ToggleMaximizeRequested();

    /// <summary>
    /// 右上角那一颗的真实语义：全屏时它是「窗口化」，其余时候才是最大化／还原。
    /// <c>ToggleMaximize</c> 在全屏下会站着不动（窗口的边归显示器），所以这里必须分成两支。
    /// 探针也走这一条，抓的画面才是用户按下去的那条路。
    /// </summary>
    internal void ToggleMaximizeRequested()
    {
        if (_window?.Fullscreen == true) SetFullscreen(false);
        else if (_window is { } window) RequestMaximize(!window.IsMaximized);

        UpdateMaximizeGlyph();
    }

    /// <summary>
    /// 右上角那颗「关闭」（2026-09-15 的拍板）：播放中点它不再把窗口关掉 —— 主窗口播放时那一下等于退出
    /// 整个程序 —— 而是停止播放、外壳回主页。没有外壳（页面还没挂上）时退回原样关窗口，那条路只有程序
    /// 自身收尾才会走到。
    /// </summary>
    private void OnCloseWindow(object sender, RoutedEventArgs e)
    {
        if (_shell is null)
        {
            _window?.Close();
            return;
        }

        _shell.ClosePlayerToHome();
    }

    /// <summary>
    /// 最大化 or 还原, whichever the button would do next —— 全屏时它说的也是这件事，只是那一档的「还原」
    /// 落成「退出全屏」（用户 2026-09-14 的拍板：「全屏时最大化的图标换成还原图标，点击后还原窗口大小」）。
    /// <para>
    /// 从前这一档是收起来不给看，理由是「全屏时窗口边就是显示器的边，最大化什么也做不了」—— 理由本身没错，
    /// 错在**那个位置缺了一颗按钮看着就像少了东西**：一个人从全屏里想把窗口变回窗口，鼠标移上去找的正是
    /// 这一颗的位置。所以它现在一直在，只是换了图标、也换了点下去做的事。
    /// </para>
    /// </summary>
    private void UpdateMaximizeGlyph()
    {
        MaximizeButton.Visibility = Visibility.Visible;

        // 「占满屏幕」问一次归一那个答主（全屏或最大化都要画成还原）—— 别再在这里拼一遍两个属性。
        MaximizeGlyph.Glyph = Glyph(_window?.OccupiesScreen == true ? RestoreGlyphCode : MaximizeGlyphCode);
    }

    // ---- 音量 --------------------------------------------------------------------
    //
    // The slider itself is a two-way binding onto the view model, so the thumb and mpv keep up with each
    // other without passing through here. What is left is the half that is not about volume at all: the
    // rail has to be on screen to be read, and a wheel turn or an arrow key arrives with no pointer over
    // it to reveal it the usual way.

    /// <summary>
    /// Moves the volume and shows the rail, from ↑/↓. The readout the wheel and the keys bring up is the same
    /// for either; how far each one moves is the caller's (<see cref="WheelStep"/> against <see cref="KeyStep"/>).
    /// </summary>
    private void NudgeVolume(double delta)
    {
        if (!Attached) return;

        ViewModel.NudgeVolume(delta);
        if (_chrome.FlashRail(Now, preserveSilence: true)) Render();
    }

    /// <summary>
    /// 滚轮按线性音量变化；画面每格两档，音量条每格一档
    /// （2026-09-22 用户令）。与上面分开写，是因为两者在 100 附近的步长语义已经不同 —— 方向键一步 5 个音量
    /// 本来就跨得过那一格，滚轮一格 2 个单位跨不过，得把没走完的半格留下来接着累积。
    /// </summary>
    private void RollVolume(double delta)
    {
        if (!Attached) return;

        ViewModel.RollVolume(delta);
        if (_chrome.FlashRail(Now)) Render();
    }

    private void OnToggleMute(object sender, RoutedEventArgs e) => ToggleMute();

    private void ToggleMute()
    {
        if (!Attached) return;

        ViewModel.ToggleMute();
        // 与音量增减同一句话：快捷键调音量只亮音量条，不把整套控件叫出来，也不解开双击全屏的纯净闸。
        if (_chrome.FlashRail(Now, preserveSilence: true)) Render();
    }

    // ---- 拖字幕进画面 ------------------------------------------------------------
    //
    // 只有集成管线走这里：画面嵌在本窗口的视觉树里、VideoHost 又 IsHitTestVisible=False，拖到画面上的
    // 文件落在 Root 上。独占窗口与外部 mpv.exe 另起顶层窗口，拖拽由 mpv 原生 --drag-and-drop 接住，到不了
    // 这。认后缀、挂字幕都在视图模型那头（AddExternalSubtitlesAsync），这里只把拖进来的文件路径捞出来递过去。

    /// <summary>
    /// 拖着文件悬在画面上时表个态：只认「文件」这一类拖拽（<see cref="StandardDataFormats.StorageItems"/>），
    /// 接住并把鼠标旁的字样改成「加载字幕」，让用户松手前就知道松下去会发生什么。不接的话光标是「禁止」，
    /// 松手也不会触发 <see cref="OnPictureDrop"/>。
    /// </summary>
    private void OnPictureDragOver(object sender, DragEventArgs e)
    {
        if (!Attached || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "加载字幕";
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = true;
        e.Handled = true;
    }

    /// <summary>
    /// 松手：把拖进来的每一份文件的本地路径捞出来，交给视图模型去筛字幕、挂进 mpv。
    /// <para>
    /// <c>GetStorageItemsAsync</c> 要 await，所以先取一张 <c>Deferral</c> 把这一拍的拖拽事务按住，捞完再放 ——
    /// 不然事件一返回拖拽就算结束，异步那半截拿到的是已经作废的数据。只收得到本地路径的
    /// <see cref="StorageFile"/>（文件夹和非文件项没有能喂给 <c>sub-add</c> 的路径），空路径顺手滤掉。
    /// </para>
    /// </summary>
    private async void OnPictureDrop(object sender, DragEventArgs e)
    {
        if (!Attached || !ViewModel.PictureInHostWindow || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        // WinRT may yield until another page, view model or file owns the picture. Keep this drop's
        // existing page visit and interaction, including while the VM awaits each subtitle command.
        var viewModel = ViewModel;
        var presentation = _presentationGeneration;
        var context = viewModel.CaptureInteraction();
        bool Current() => Attached && presentation == _presentationGeneration && ReferenceEquals(ViewModel, viewModel)
            && viewModel.PictureInHostWindow && viewModel.IsCurrentInteraction(context);
        if (!Current()) return;

        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            if (!Current()) return;

            var paths = items.OfType<StorageFile>()
                .Select(file => file.Path)
                .Where(path => !string.IsNullOrEmpty(path))
                .ToList();

            if (paths.Count > 0 && Current()) await viewModel.AddExternalSubtitlesAsync(paths, context, Current);
        }
        catch (Exception error)
        {
            Log.Debug(LogCategory, $"拖拽字幕失败：{error.Message}");
        }
        finally
        {
            deferral.Complete();
        }
    }
}
