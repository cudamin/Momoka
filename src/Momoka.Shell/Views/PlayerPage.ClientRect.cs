using System.Diagnostics;
using Momoka.Diagnostics;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Windowing;

namespace Momoka.Shell.Views;

public sealed partial class PlayerPage
{
    private WindowChangeRequest? _windowRequest;
    private bool _changingWindow;
    private Task _windowChange = Task.CompletedTask;
    private VideoFrameOverlay? _windowFrame;
    private int _windowChangeGeneration;
    private int _resizeGeneration;
    private VideoFrameOverlay? _resizeFrame;
    private Task? _resizeCapture;
    private NativeRect _resizeTarget;
    private bool _resizeCaptureFailed;
    private Task _resizeChange = Task.CompletedTask;

    /// <summary>
    /// 用户正压在窗口边沿（或标题上）那个模态回环里 —— <c>WM_ENTERSIZEMOVE</c> 到 <c>WM_EXITSIZEMOVE</c>。
    /// <para>
    /// <b>它不是「尺寸正在变」的判据，而是「这会儿的尺寸变化是手拖出来的」那一扇门。</b>
    /// 拖标题移动窗口（<c>WM_ENTERSIZEMOVE</c> 一样会来，可客户区尺寸根本没变）、进全屏／最大化、
    /// 播放开始时按画面比例整形、程序化改窗口尺寸，都会改客户区；只有这一扇门里的那几次才该冻结播放 ——
    /// 冻结那笔账的放行口是拖边收尾，门外的尺寸变化没有人会来放开它（见 <see cref="BeginResizeFreeze"/>）。
    /// </para>
    /// </summary>
    private bool _resizeLoop;

    /// <summary>
    /// 拖边这一趟<b>是我们把播放冻住的</b>（还欠用户一次放开）——「松手之后按设定放开」这笔账就记在这一位上。
    /// 只有 <see cref="BeginResizeFreeze"/> 会立起它，只有 <see cref="ReleaseResizeFreezeAsync"/> 会收掉它。
    /// </summary>
    private bool _resizePaused;
    private PlayerViewModel.InteractionContext _resizePauseContext;
    private PlayerViewModel.FreezeContext _resizeFreezeContext;

    /// <summary>
    /// 那一下 <c>pause=yes</c> 的任务；放开之前先等它落地，免得 <c>pause=no</c> 跑在它前面、
    /// 净结果成了「停着」而没有人再来放开（见 <see cref="ReleaseResizeFreezeAsync"/>）。
    /// </summary>
    private Task _resizeFreeze = Task.CompletedTask;
    private Task<bool> _freezePauseWrite = Task.FromResult(false);
    private bool _freezePauseAccepted;

    internal Task ResizeChange => _resizeChange;
    internal bool ResizeFrameVisible => _resizeFrame is not null;

    /// <summary>拖边这一趟的冻结账立着没有（探针读它，用户看不见）。</summary>
    internal bool ResizeFrozen => _resizePaused;

    /// <summary>
    /// 探针用的出口：把「冻住播放／放开」这一句接到哪儿去。
    /// <para>
    /// 真实那条路是 <see cref="PlayerViewModel.SetPaused"/>（→ <c>PlaybackService</c> → 当前那个 mpv 句柄），
    /// 也就是空格键与「轻点画面」走的那一句。<b>探针那一头绕过 PlaybackService 直接 new 了后端</b>
    /// （<c>PlayerMotionProbe</c> 要的是「不登录、不起真实播放」），于是 <c>PlaybackService._current</c> 是空的 ——
    /// 同一句在探针里会静静落进空气：拖动期间 mpv 照旧在放，`--probe-player-motion` 那几条新判据就什么都验不到
    /// （2026-09-23 实测：位置一路走掉了 24 拍）。接上这个出口，探针把它接到自己那个真实句柄上。
    /// 与 <c>ProbePictureStarted</c>／<c>ProbeSourceAspect</c> 是同一种做法：把真实那条路喂不到的东西递进去。
    /// </para>
    /// <para>
    /// <b>只管拖边那一趟。</b>窗口切换那一趟（<see cref="FreezeForHandoffAsync"/>／<c>ChangeWindowAsync</c>）
    /// 仍旧直连 <see cref="PlayerViewModel.SetPaused"/> —— 探针的窗口切换腿读的是几何与保留帧，不经过这里，
    /// 接上去反而会把那几腿的时序改掉。
    /// </para>
    /// </summary>
    internal Action<bool>? PauseRequested { get; set; }

    /// <summary>拖边这一趟发「暂停／恢复」的唯一出口。没接出口就是真实那条路（见 <see cref="PauseRequested"/>）。</summary>
    private void SetPaused(bool paused)
    {
        if (PauseRequested is { } sink)
        {
            sink(paused);
            return;
        }

        _freezePauseWrite = ViewModel.SetFrozenPausedAsync(_resizeFreezeContext, paused);
    }

    /// <summary>
    /// 缓冲与布局追上客户区后，仍给合成器一小段提交时间；描述符更新不等于新画面已上屏。
    /// </summary>
    private const int HandoffSettleMilliseconds = 120;

    internal Task WindowChange => _windowChange;
    internal bool FullscreenFrameVisible => _windowFrame is not null;

    private readonly record struct WindowChangeOwner(
        HostWindow Window,
        PlayerViewModel ViewModel,
        int Generation,
        PlayerViewModel.InteractionContext Interaction,
        PlayerViewModel.FreezeContext Playback);

    private sealed record WindowChangeRequest(WindowChangeOwner Owner, bool? Fullscreen, bool? Maximize)
    {
        internal bool Growing => Fullscreen == true || Maximize == true;
    }

    private bool? FullscreenWanted => _windowRequest is { } request && IsCurrentWindowChange(request.Owner)
        ? request.Fullscreen : null;

    /// <summary>
    /// 加载遮罩那支底色，折成分层窗口用的不透明 BGRA。起播自动全屏那一趟没有画面帧可抓，
    /// 用它铺一块与 <c>Cover</c> 同色的纯色覆盖层挡住窗口长大那一拍（见 <see cref="ChangeWindowAsync"/>）。
    /// 解析不到就退回黑色 —— 那一拍宁可盖一块黑，也好过露出底下的桌面／窗口色闪一下。
    /// </summary>
    private uint CoverOverlayColor()
    {
        var color = (Resources["PlayerCoverBrush"] as Microsoft.UI.Xaml.Media.SolidColorBrush)?.Color
            ?? Microsoft.UI.Colors.Black;
        return (uint)((0xFFu << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B);
    }

    /// <summary>
    /// 起播那条路上挡窗口长大的层。
    /// <para>
    /// <b>2026-09-25 起优先铺遮罩那张背景图</b>（用户令「不要黑屏，主页和背景图无缝切换」）。从前它一律
    /// 铺 <see cref="CoverOverlayColor"/> 那块近黑，于是那一两拍用户看到的是「全屏黑一片」，紧接着才切到
    /// 遮罩里的背景图 —— 一段本不该存在的黑。铺上同一张图（烘法与遮罩一致，见 <c>CoverArtwork</c>）之后，
    /// 窗口长大那一拍屏上已经是背景图，遮罩接上来时纹丝不动。
    /// </para>
    /// <para>
    /// 图没到手（这一部没有背景图、解码失败、或者取图还没回来）时退回纯色，与这条修复之前一模一样 ——
    /// 少一次变黑是赚的，多一块底色不算赔。
    /// </para>
    /// </summary>
    private VideoFrameOverlay StartupCover(IntPtr window) =>
        ViewModel.CoverBackdropFrame is { } frame
            ? new VideoFrameOverlay(window, frame, cover: true)
            : new VideoFrameOverlay(window, CoverOverlayColor());

    /// <summary>想要全屏／退出全屏；与最大化请求互斥（后一个请求作废前一个）。</summary>
    private void RequestFullscreen(bool on) => RequestWindowChange(fullscreen: on, maximize: null);

    /// <summary>想要最大化／还原；与全屏请求互斥。</summary>
    private void RequestMaximize(bool on) => RequestWindowChange(fullscreen: null, maximize: on);

    private void RequestWindowChange(bool? fullscreen, bool? maximize)
    {
        if (_window is not { } window || !Attached || !_onStage || window.Handle == IntPtr.Zero) return;
        var viewModel = ViewModel;
        var owner = new WindowChangeOwner(window, viewModel, _windowChangeGeneration,
            viewModel.CaptureInteraction(), viewModel.CaptureFreeze());
        var request = new WindowChangeRequest(owner, fullscreen, maximize);
        _windowRequest = request;
        if (Pending(request)) CancelStartupCover();
        if (!_changingWindow) _windowChange = ChangeWindowAsync();
    }

    private bool IsCurrentWindowChange(WindowChangeOwner owner) =>
        owner.Generation == _windowChangeGeneration && _window == owner.Window
        && owner.Window.Handle != IntPtr.Zero && _onStage && Attached && ViewModel == owner.ViewModel
        && owner.ViewModel.IsCurrentInteraction(owner.Interaction) && owner.ViewModel.CaptureFreeze() == owner.Playback;

    /// <summary>此刻还有没有没落地的窗口状态。最大化那一支比的是形态本身（全屏优先，见 WindowForms）。</summary>
    private static bool Pending(WindowChangeRequest request) =>
        (request.Fullscreen is { } fullscreen && request.Owner.Window.Fullscreen != fullscreen)
        || (request.Maximize is { } maximized && request.Owner.Window.Form != WindowForms.Of(false, maximized));

    private WindowChangeRequest? PendingWindowChange(WindowChangeOwner owner) =>
        _windowRequest is { } request && request.Owner == owner && IsCurrentWindowChange(owner) && Pending(request)
            ? request : null;

    private void ApplyPending(WindowChangeRequest request)
    {
        if (request.Fullscreen is { } fullscreen)
        {
            ApplyFullscreen(fullscreen);
            return;
        }

        request.Owner.Window.ToggleMaximize();
    }

    private async Task ChangeWindowAsync()
    {
        _changingWindow = true;
        try
        {
            CancelResizeChange();
            await _resizeChange;
            while (_windowRequest is { } request)
                await ApplyWindowChangesAsync(request.Owner);
        }
        finally
        {
            _changingWindow = false;
        }
    }

    private async Task ApplyWindowChangesAsync(WindowChangeOwner owner)
    {
        var pause = new HandoffPause();
        try
        {
            while (PendingWindowChange(owner) is { } request)
            {
                await ApplyWindowChangeAsync(owner, pause);
                if (ReferenceEquals(_windowRequest, request)) break;
            }
        }
        finally
        {
            // 旧窗口请求到此作废；await 恢复期间来的新请求留给外层继续处理。
            if (_windowRequest?.Owner == owner) _windowRequest = null;

            // 首次 NowPlaying 也会更换交互身份；恢复只看当时被冻住的播放仍是否当前。
            // 快速反向若仍属于同一场交接，以上循环几趟共用一次暂停。
            if (pause.Release(owner.ViewModel.IsCurrentFreeze(owner.Playback)))
            {
                _handoffMutedAt = Now;
                await owner.ViewModel.SetFrozenPausedAsync(owner.Playback, false).ConfigureAwait(true);
            }
        }
    }

    private async Task ApplyWindowChangeAsync(WindowChangeOwner owner, HandoffPause pause)
    {
        var window = owner.Window;
        var viewModel = owner.ViewModel;
        bool Current() => _windowRequest?.Owner == owner && IsCurrentWindowChange(owner);
        var held = false;
        var trayPrepared = false;
        VideoFrameOverlay? growCover = null;
        try
        {
            // 先把播放冻住，再抓帧。
            //
            // 用户 2026-09-22：「可以想办法在切全屏和窗口化的时候暂停播放，和截图无缝衔接嘛」。
            // 实测（`work/probe-pause-resize.py`，无窗口对照：播放中 vs 暂停中，各把 composition 尺寸
            // 从 1280x720 改成 1920x1080）：**暂停之后 mpv 照样在 100ms 内按新尺寸重建了缓冲**
            // （描述符 1280x720 -> 1920x1080，与播放中同速），而押帧计数 `120 -> 121` 之后就静止 ——
            // 播放中那一边是每 100ms 涨三帧。两件事一次拿到：等待判据（`ResizeSettled`）到得了，
            // 且抓到的这一帧与撤掉保留帧时屏上那一帧**同帧**。
            // 「播放中抓帧」给不了后一件：覆盖层每多盖一毫秒，撤掉时就多跳一毫秒的内容 ——
            // 用户看到的那一下「退回」有它一半。
            await FreezeForHandoffAsync(pause, viewModel, owner.Playback);
            if (PendingWindowChange(owner) is not { } request) return;

            if (_videoTarget.HasAttachedVisual && Cover.Visibility != Microsoft.UI.Xaml.Visibility.Visible)
            {
                _videoTarget.HoldGeometry(true);
                held = true;
                // 保留帧会随客户区缩放。弹幕由新画布按物理像素重绘，交接期间只承接视频画面。
                var includeOverlays = !(viewModel.DanmakuAvailable && viewModel.DanmakuShown);
                var frame = await _videoTarget.CaptureFrameAsync(includeOverlays).WaitAsync(TimeSpan.FromMilliseconds(750));
                if (PendingWindowChange(owner) is not { } latest) return;
                request = latest;

                if (frame is not null)
                {
                    _windowFrame = new VideoFrameOverlay(window.Handle, frame);
                    // 变大那一趟（进全屏／最大化）先按<b>目标</b>矩形摆好，再动窗口：合成器若先吐
                    // 一拍「新几何 + 旧内容」，屏上已经是对的样子。变小那一趟缩到哪要等窗口自己算
                    // （还原矩形 + 按比例整形），所以仍旧先按当前矩形摆、改完再摆一次。
                    var bounds = request.Growing
                        ? (request.Fullscreen == true
                            ? VideoFrameOverlay.FullscreenRect(window.Handle)
                            : VideoFrameOverlay.WorkArea(window.Handle))
                        : VideoFrameOverlay.ClientRect(window.Handle);
                    _windowFrame.Show(bounds, window.Fullscreen || window.TopMost || request.Growing);
                    VideoFrameOverlay.Flush();
                }
                else
                {
                    // 取不到帧＝这一趟没有任何东西替画面挡着，合成器那一拍「新几何 + 旧内容」会原样
                    // 露出来。2026-09-22 之前这里是静默的，于是「切换时闪一下」在日志里分不出是
                    // 「抓帧没成」还是「盖得不够久」—— 这两件事的修法完全不同，得先能分开。
                    Log.Warn("播放器", "窗口切换取不到帧，这一趟没有保留帧遮挡");
                }
            }

            // 起播自动全屏那一趟没有画面帧可抓（还在加载、Cover 立着），而窗口马上要长到全屏 ——
            // 手动全屏靠上面抓到的帧盖住长大那一拍，这里没有帧，就用加载遮罩同色的纯色顶层层盖同一拍。
            // 少了它，窗口长到全屏那一下右下角会露一下：SetWindowPos 是瞬时的，岛的合成提交晚它一两拍，
            // 而加载遮罩是岛内 XAML，SynchronizeContentLayout 只同步布局、提交仍滞后（用户 2026-09-25 报
            // 「起播自动全屏时窗口右下角闪一下」，且「先进播放页再手动全屏没有」——那条走的正是上面抓帧的路）。
            if (_windowFrame is null && request.Growing && Cover.Visibility == Microsoft.UI.Xaml.Visibility.Visible)
            {
                var target = request.Fullscreen == true
                    ? VideoFrameOverlay.FullscreenRect(window.Handle)
                    : VideoFrameOverlay.WorkArea(window.Handle);
                // 进全屏的那一档与起播整屏同一条理（见 EnterFullscreenAtOnce）：任务栏先收、覆盖层后上，
                // 收不回来由本趟 finally 的 Cancel 凭记账放回。最大化盖的是工作区，够不着任务栏，不动。
                if (request.Fullscreen == true)
                {
                    trayPrepared = true;
                    window.HideTrayForImminentFullscreen();
                }
                growCover = StartupCover(window.Handle);
                growCover.Show(target, topmost: true);
                VideoFrameOverlay.Flush();
            }

            if (PendingWindowChange(owner) is not { } pending) return;
            ApplyPending(pending);
            if (!Current()) return;

            if (growCover is not null)
            {
                // 窗口已长到位：把纯色层挪到最终客户区，逼一次页面提交把全屏 Cover 排上屏，再撤层 ——
                // 撤早了（全屏 Cover 还没提交）右下角照样露一拍，所以先等这一次提交落地。
                growCover.Show(VideoFrameOverlay.ClientRect(window.Handle), topmost: true);
                VideoFrameOverlay.Flush();
                try
                {
                    await Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(this).Compositor
                        .RequestCommitAsync().AsTask().WaitAsync(TimeSpan.FromMilliseconds(350));
                }
                catch (Exception commit)
                {
                    Log.Debug("播放器", $"起播全屏覆盖层提交未确认，照撤：{commit.Message}");
                }
                if (!Current()) return;
                growCover.Dispose();
                growCover = null;
            }

            if (_windowFrame is { } overlay)
                overlay.Show(VideoFrameOverlay.ClientRect(window.Handle), window.Fullscreen || window.TopMost);
            if (held)
            {
                _videoTarget.HoldGeometry(false);
                held = false;
            }

            if (_windowFrame is not null || Cover.Visibility == Microsoft.UI.Xaml.Visibility.Visible)
            {
                var covered = _windowFrame is not null;
                var clock = Stopwatch.StartNew();
                var settledAt = -1L;
                var content = _videoTarget.AttachedContentSize;
                var layoutWidth = 0;
                var layoutHeight = 0;
                var clientWidth = 0;
                var clientHeight = 0;

                // 缓冲、布局和合成提交各自异步完成，保留帧必须盖住这段交接。
                while (clock.ElapsedMilliseconds < 750 && Current())
                {
                    _videoTarget.RefreshPresentation();
                    var client = window.ClientSize;
                    var layout = _videoTarget.HostSize;
                    var raster = _videoTarget.RasterizationScale;
                    content = _videoTarget.AttachedContentSize;
                    layoutWidth = (int)Math.Round(layout.Width * raster);
                    layoutHeight = (int)Math.Round(layout.Height * raster);
                    clientWidth = client.Width;
                    clientHeight = client.Height;
                    var settled = _windowFrame is null && !_videoTarget.HasAttachedVisual
                        ? VideoPresentation.Matches(layoutWidth, layoutHeight, clientWidth, clientHeight)
                        : VideoPresentation.ResizeSettled(content.Width, content.Height,
                            layoutWidth, layoutHeight, clientWidth, clientHeight);

                    if (!settled) settledAt = -1;
                    else if (settledAt < 0) settledAt = clock.ElapsedMilliseconds;
                    var ready = settled
                        && clock.ElapsedMilliseconds - settledAt >= HandoffSettleMilliseconds;
                    if (ready) break;
                    await Task.Delay(16);
                }
                if (!Current()) return;
                await _videoTarget.CommitPresentationAsync().WaitAsync(TimeSpan.FromMilliseconds(250));
                if (!Current()) return;
                VideoFrameOverlay.Flush();
                if (covered)
                    Log.Debug("播放器", $"窗口切换保留帧：盖了 {clock.ElapsedMilliseconds}ms"
                        + $"（缓冲 {content.Width}x{content.Height}、布局 {layoutWidth}x{layoutHeight}、"
                        + $"客户区 {clientWidth}x{clientHeight}）");
            }
        }
        catch (Exception error)
        {
            Log.Warn("播放器", "窗口切换保留帧不可用，回退直接切换", error);
            if (PendingWindowChange(owner) is { } pending) ApplyPending(pending);
        }
        finally
        {
            _windowFrame?.Dispose();
            _windowFrame = null;
            growCover?.Dispose();
            // 全屏没进成的那几条路（中途失效、异常回退）：前半拍预收的任务栏凭记账放回。
            // 全屏已落地时这是一句空操作。
            if (trayPrepared) window.CancelImminentFullscreenTray();
            if (held && owner.Generation == _windowChangeGeneration) _videoTarget.HoldGeometry(false);
        }
    }

    /// <summary>
    /// 切换窗口前冻结播放，恢复责任由整趟事务持有。
    /// <para>
    /// 用户 2026-09-22 的原话是「可以想办法在切全屏和窗口化的时候暂停播放，和截图无缝衔接嘛」。
    /// 两件事靠它一起成立：抓到的帧是**静止**的那一帧（撤掉保留帧时屏上还是同一帧，中间不跳内容），
    /// 而 mpv 在暂停态下照样会按新的 composition 尺寸重建缓冲（实测 100ms，见
    /// <c>work/probe-pause-resize.py</c>），所以「等画面就绪」那条等待仍然到得了 ——
    /// 这一点是动手前专门量过的，量不下来这个方案就只会把 750ms 保险丝吃满。
    /// </para>
    /// <para>
    /// <b>用户自己暂停着的时候一根手指都不碰</b>：不取得恢复责任，也不改变暂停。
    /// 只有「本来在放、被我们冻住」才记着这一笔要在收尾还回去。
    /// </para>
    /// </summary>
    private async Task FreezeForHandoffAsync(
        HandoffPause pause, PlayerViewModel viewModel, PlayerViewModel.FreezeContext playback)
    {
        if (!viewModel.IsCurrentFreeze(playback) || !pause.Acquire(viewModel.Paused)) return;

        _handoffMutedAt = Now;
        if (!await viewModel.SetFrozenPausedAsync(playback, true).ConfigureAwait(true))
        {
            pause.Release(playbackCurrent: false);
            return;
        }

        // 命令已确认，再等状态观察到暂停后抓帧。
        // 上限只给 12 拍（约 190ms）：真等不到也照走，坏处不过是抓到一帧在动的画面，
        // 不至于把用户按下去的那一下拖住。
        for (var step = 0; step < 12 && viewModel.IsCurrentFreeze(playback) && !viewModel.Paused; step++)
            await Task.Delay(16);
    }

    private void CancelWindowChange()
    {
        _windowChangeGeneration++;
        CancelStartupCover();
        _startupHandoverPending = false;
        _windowRequest = null;
        _windowFrame?.Dispose();
        _windowFrame = null;
        CancelResizeChange();
        _videoTarget.HoldGeometry(false);
    }

    /// <summary>
    /// 客户区跳变（进出全屏、最大化／还原，以及退全屏时按画面比例的那次整形）的那一拍：窗口外框瞬时
    /// 落位，画面<b>当场跟着落位</b> —— 同样没有过渡。
    /// <para>
    /// 用户令 2026-09-20：「去掉集成模式下切换全屏和窗口化的画面动画，参考其他播放器正常切换就好」。
    /// 这里原先交给 <c>CompositionVideoTarget.BeginPresentationMorph</c> 起一趟 240ms 的「画面跑动」：
    /// 旧缓冲按旧客户区矩形起手，一路长到新矩形。窗口是瞬时跳变的、画面却慢慢爬过去，读起来就是
    /// 「切一下慢半拍」；现在是一次落位，摆法（为什么是按画面比例居中，见
    /// <c>CompositionVideoTarget.SnapPresentation</c> 自己的注释）。
    /// </para>
    /// <para>
    /// 控件照旧不参与任何过渡：岛布局在当拍被窗口强制同步（<c>HostWindow.PublishClientRect</c>），
    /// 控件永远以真实尺寸待在真实位置，加载环和按钮不会被旧窗口的长宽比拉扁。
    /// </para>
    /// </summary>
    private void OnClientRectTransition(NativeRect from, NativeRect to)
    {
        // 只用得上 to：落点由窗口自己报的新客户区决定；from（跳变前的矩形）在没有过渡之后就没有用处
        // 了，参数还在只是因为事件的形状是「起止两块」。
        _ = from; // 显式丢掉，免得下一个人以为漏了它。

        // 岛布局同步由 HostWindow.PublishClientRect 在发布事件的同一次调用里做过一遍；这里再做一遍
        // 就是同一拍里两次全树强制布局，白吃跳窗那一拍的时间（60fps 连拍里约一帧的停顿）。
        UpdateMaximizeGlyph();
        _videoTarget.SnapPresentation(to);
    }

    /// <summary>
    /// 先承接下一块客户区，再允许 HWND 改尺寸。仅改 Composition 属性不能保证它与 HWND 同拍提交；
    /// 2026-11-10 独立取屏复现右侧、底部露底。首帧异步取得前保留原窗口，后续每拍复用同一暂停帧。
    /// </summary>
    private bool OnClientSizeChanging(NativeRect client)
    {
        if (!_resizeLoop || !_onStage || !ViewModel.PictureInHostWindow || _window is null) return true;
        _resizeTarget = client;
        BeginResizeFreeze();
        if (_resizeFrame is null && _videoTarget.HasPicture && !_resizeCaptureFailed)
        {
            _resizeCapture ??= PrepareResizeFrameAsync(_window, _resizeGeneration, ViewModel.CaptureInteraction());
            return false;
        }
        try
        {
            if (_resizeFrame is not null)
                _resizeFrame.Show(client, _window.Fullscreen || _window.TopMost);
        }
        catch (Exception error)
        {
            _resizeFrame?.Dispose();
            _resizeFrame = null;
            _resizeCaptureFailed = true;
            Log.Warn("播放器", "拖边帧承接不可用", error);
        }
        return true;
    }

    private async Task PrepareResizeFrameAsync(HostWindow window, int generation, PlayerViewModel.InteractionContext context)
    {
        var playback = ViewModel.CaptureFreeze();
        bool Owned() => _resizeLoop && generation == _resizeGeneration && _window == window
            && window.Handle != IntPtr.Zero;
        bool Current() => Owned() && _onStage && Attached
            && (PauseRequested is not null ? ViewModel.IsCurrentPlayback(context) : ViewModel.IsCurrentFreeze(playback));
        VideoFrameOverlay? overlay = null;
        try
        {
            await Task.Yield(); // HostWindow records this sizing target after the callback returns.
            // Keep the current window until its paused frame is ready; never block the XAML thread
            // on a GPU readback. A pure move never reaches this path or pauses/captures playback.
            await _resizeFreeze;
            if (!Current()) return;
            if (_resizePaused && (!_freezePauseAccepted || (PauseRequested is null && !ViewModel.Paused)))
                throw new InvalidOperationException("拖边暂停未确认，不保留静止帧");
            var frame = await _videoTarget.CaptureFrameAsync().WaitAsync(TimeSpan.FromMilliseconds(350));
            if (!Current()) return;
            if (frame is null) throw new InvalidOperationException("拖边时无法取得当前视频帧");
            overlay = new VideoFrameOverlay(window.Handle, frame);
            _resizeFrame = overlay;
            overlay.Show(_resizeTarget, window.Fullscreen || window.TopMost);
            VideoFrameOverlay.Flush();
            window.ResumeInteractiveResize();
        }
        catch (Exception error)
        {
            if (!Current()) return;
            if (ReferenceEquals(_resizeFrame, overlay)) _resizeFrame = null;
            overlay?.Dispose();
            _resizeCaptureFailed = true;
            Log.Warn("播放器", "拖边帧承接不可用，回退合成缩放", error);
            try { window.ResumeInteractiveResize(); }
            catch (Exception resumeError)
            {
                window.CancelPendingInteractiveResize();
                Log.Warn("播放器", "恢复拖边目标失败，等待下一次尺寸事件", resumeError);
            }
        }
        finally
        {
            if (Owned() && !Current())
            {
                _resizeCapture = null;
                _resizeCaptureFailed = true;
                window.CancelPendingInteractiveResize();
            }
        }
    }

    private void OnClientSizeChanged(NativeRect client)
    {
        if (!_onStage || !ViewModel.PictureInHostWindow || _window is null) return;

        // WM_SIZING 先冻结并承接首帧；这里也守住只收到 WM_SIZE 的调用。
        // WM_ENTERSIZEMOVE 同样用于纯移动，不能在那里暂停或抓帧。
        if (_resizeLoop) BeginResizeFreeze();

        _videoTarget.ResizePresentation(client);
        _resizeFrame?.Show(client, _window.Fullscreen || _window.TopMost);
    }

    /// <summary>
    /// 一次拖动事务的开始与结束（<c>WM_ENTERSIZEMOVE</c> / <c>WM_EXITSIZEMOVE</c>）—— <b>几何那一半</b>。
    /// <para>
    /// 播放那一半（冻结与放开）不在这两个端点上：开始要等客户区真的报出新尺寸
    /// （<see cref="BeginResizeFreeze"/> 挂在 <see cref="OnClientSizeChanged"/> 上），放开的动作要等保留帧
    /// 撤掉之后（<see cref="FinishResizeAsync"/>）。理由都在那两处。
    /// </para>
    /// </summary>
    private void OnInteractiveResizeChanged(bool active)
    {
        if (active)
        {
            _resizeLoop = true;
            if (!_onStage || !ViewModel.PictureInHostWindow) return;
            _resizeGeneration++;
            _resizeCapture = null;
            _resizeCaptureFailed = false;
            _videoTarget.SetInteractiveResize(true);
        }
        else
        {
            _resizeLoop = false;
            _resizeCapture = null;
            // 松手之后有两条路，两条都管住那笔冻结账：有几何收尾的走 FinishResizeAsync（放开排在保留帧
            // 撤掉之后 —— 早一步放开，盖着的那帧还停在旧内容上而声音已经走过去了，撤掉时画面会往前跳），
            // 没有几何收尾的（这一趟没挂链）就当场放开。
            if (_videoTarget.IsInteractiveResize && _window is { } window)
                _resizeChange = FinishResizeAsync(window, ++_resizeGeneration);
            else
                _resizeChange = ReleaseResizeFreezeAsync();
        }
    }

    /// <summary>
    /// ResizeBuffers 与合成提交不是同一事务。松手时保留画面到新缓冲上屏，
    /// 否则会短暂用新尺寸裁旧像素。
    /// <para>
    /// <b>2026-09-23 起这一趟也管着「放开播放」。</b>拖动那一段 mpv 已经被冻住（见 <see cref="BeginResizeFreeze"/>），
    /// 放开的动作排在这里、而且排在保留帧撤掉之后：要是松手就放开，覆盖层盖的是那张静止帧而声音已经走过去了，
    /// 撤掉时画面会往前跳那一段 —— 与切全屏那一趟同一条理由（见 <see cref="FreezeForHandoffAsync"/>）。
    /// </para>
    /// </summary>
    private async Task FinishResizeAsync(HostWindow window, int generation)
    {
        if (_videoTarget.IsContentReady && _resizeFrame is null)
        {
            // 纯移动或没有承接帧时可直接结束；拖回原尺寸虽然缓冲没变，最后一拍的合成变换仍可能在途。
            // 有承接帧必须走下方稳定/提交路径后再撤，不能只凭缓冲尺寸提前露出旧呈现。
            _videoTarget.SetInteractiveResize(false);
            _resizeFrame?.Dispose();
            _resizeFrame = null;
            await ReleaseResizeFreezeAsync();
            return;
        }
        var context = ViewModel.CaptureInteraction();
        VideoFrameOverlay? overlay = _resizeFrame;
        bool Current() => generation == _resizeGeneration && _window == window && window.Handle != IntPtr.Zero
            && _onStage && Attached && ViewModel.IsCurrentInteraction(context);
        try
        {
            if (overlay is null && _videoTarget.HasAttachedVisual && Cover.Visibility != Microsoft.UI.Xaml.Visibility.Visible)
            {
                var frame = await _videoTarget.CaptureFrameAsync().WaitAsync(TimeSpan.FromMilliseconds(350));
                if (!Current()) return;
                if (frame is not null)
                {
                    overlay = new VideoFrameOverlay(window.Handle, frame);
                    _resizeFrame = overlay;
                    overlay.Show(VideoFrameOverlay.ClientRect(window.Handle), window.Fullscreen || window.TopMost);
                    VideoFrameOverlay.Flush();
                }
            }

            _videoTarget.SetInteractiveResize(false);
            var watch = Stopwatch.StartNew();
            var settledAt = -1L;
            while (Current() && watch.ElapsedMilliseconds < 750)
            {
                _videoTarget.RefreshPresentation();
                if (!_videoTarget.IsContentReady) settledAt = -1;
                else if (settledAt < 0) settledAt = watch.ElapsedMilliseconds;
                if (settledAt >= 0 && watch.ElapsedMilliseconds - settledAt >= HandoffSettleMilliseconds) break;
                await Task.Delay(16);
            }
            if (!Current()) return;
            await _videoTarget.CommitPresentationAsync().WaitAsync(TimeSpan.FromMilliseconds(250));
            VideoFrameOverlay.Flush();
        }
        catch (Exception error)
        {
            Log.Warn("播放器", "窗口缩放收尾保留帧不可用，回退直接更新", error);
        }
        finally
        {
            if (Current()) _videoTarget.SetInteractiveResize(false);
            var handedToNextDrag = generation != _resizeGeneration && _window == window && _onStage && Attached
                && ViewModel.IsCurrentPlayback(context) && ReferenceEquals(_resizeFrame, overlay);
            if (!handedToNextDrag)
            {
                if (ReferenceEquals(_resizeFrame, overlay)) _resizeFrame = null;
                overlay?.Dispose();
            }
        }

        // 覆盖层已经撤掉，屏上那一帧就是接下来要接着放的那一帧 —— 这时候才谈放开。
        // `Current()` 为假＝这一趟被下一轮拖动（或取消）接手了：那笔冻结账归接手的那一趟，由它收尾时放开。
        if (generation == _resizeGeneration && _window == window && !_resizeLoop)
            await ReleaseResizeFreezeAsync();
    }

    /// <summary>
    /// 拖边真的开始改尺寸的那一拍：把播放冻住（用户令 2026-09-23，判据在
    /// <see cref="ResizeFreeze.Freezes"/>）。
    /// <para>
    /// <b>为什么冻的是 mpv 而不是别的。</b>集成模式里这扇窗是应用自己的，mpv 在进程内、没有自己的窗口，
    /// 「暂停播放器」就是往它发 <c>pause=yes</c>：画面与声音一起停住，而它照样会按新的 composition 尺寸重建
    /// 缓冲（实测 100ms，见 <c>work/probe-pause-resize.py</c>）—— 收尾那条「等画面就绪」因此仍然到得了，
    /// 覆盖层上那帧与撤掉时屏上那帧也才是同一帧。
    /// </para>
    /// <para>
    /// 一进这个模态回环只冻一次：<see cref="OnClientSizeChanged"/> 在拖动里每几毫秒就被叫一次，
    /// 这道守卫是它不重复发命令的唯一原因。用户自己暂停着的时候<b>一根手指都不碰</b>
    /// （<see cref="ResizeFreeze.Freezes"/> 的第一问），那时这一位也不会立起来，收尾自然也不会替他放开。
    /// </para>
    /// </summary>
    private void BeginResizeFreeze()
    {
        if (_resizePaused) return;
        if (!ResizeFreeze.Freezes(ViewModel.Paused, _onStage, ViewModel.PictureInHostWindow)) return;

        _resizePaused = true;
        _resizePauseContext = ViewModel.CaptureInteraction();
        _resizeFreezeContext = ViewModel.CaptureFreeze();
        _freezePauseAccepted = PauseRequested is not null;
        _resizeFreeze = FreezeForResizeAsync();
    }

    private async Task FreezeForResizeAsync()
    {
        // 与抓帧那一趟同一笔账：暂停徽标不该冒出来（见 PlayerPage.Muted 与 HandoffPulseMuteMilliseconds）。
        _handoffMutedAt = Now;
        SetPaused(true);
        if (PauseRequested is null) _freezePauseAccepted = await _freezePauseWrite.ConfigureAwait(true);

        // 命令已确认，再等状态观察到暂停后抓帧；确认失败不取得恢复责任。
        // 上限只给 12 拍（约 190ms）：真等不到也照走，坏处不过是覆盖层上那帧还在动，
        // 不至于把用户松手那一下拖住。
        for (var step = 0; step < 12 && !ViewModel.Paused; step++)
            await Task.Delay(16);
    }

    /// <summary>
    /// 松手之后替用户放开（2026-11-08 起固定如此：设置里那一格已删，冻过的那一趟收尾就接着放）。
    /// <para>
    /// <b>先等我们那一下 <c>pause=yes</c> 落地再发放开</b>：两条命令要是次序倒了，净结果就是「停着」，
    /// 而此后没有任何人会再来放开它 —— 那正是这条路上唯一一个不可接受的坏法。等错方向不花钱：
    /// 那时它顶多多停几十毫秒，而这段本来就被覆盖层盖着。
    /// </para>
    /// <para>
    /// 放开之后还要等状态真的翻过来才报「收尾完了」，因为读它的人（探针、自检）要的是屏上的事实，
    /// 而 mpv 把 <c>pause</c> 报回来还隔着一次往返。
    /// </para>
    /// </summary>
    private async Task ReleaseResizeFreezeAsync()
    {
        if (!_resizePaused) return;
        var generation = _resizeGeneration;
        var context = _resizePauseContext;
        var window = _window;
        var freeze = _resizeFreeze;
        await freeze;
        if (!_resizePaused || generation != _resizeGeneration || _resizeLoop
            || !ReferenceEquals(freeze, _resizeFreeze)) return;
        if (!Attached || _window != window || window?.Handle == IntPtr.Zero || !_onStage
            || !(PauseRequested is not null ? ViewModel.IsCurrentInteraction(context) : ViewModel.IsCurrentFreeze(_resizeFreezeContext)))
        {
            _resizePaused = false;
            return;
        }
        // 放开只对「真的冻过、而且那一下暂停是我们发的」这一趟：`_resizePaused` 已在上面判过，
        // `_freezePauseAccepted` 是「暂停指令确实落地了」—— 没落地就没有可放开的东西。
        var resume = _freezePauseAccepted;
        _resizePaused = false;
        if (!resume) return;
        _handoffMutedAt = Now;
        SetPaused(false);
        if (PauseRequested is null) await _freezePauseWrite.ConfigureAwait(true);
        for (var step = 0; step < 12 && generation == _resizeGeneration
             && (PauseRequested is not null ? ViewModel.IsCurrentInteraction(context) : ViewModel.IsCurrentFreeze(_resizeFreezeContext)) && ViewModel.Paused; step++)
            await Task.Delay(16);
    }

    private void CancelResizeChange()
    {
        _resizeGeneration++;
        _resizeLoop = false;
        _window?.CancelPendingInteractiveResize();
        _resizeCapture = null;
        _resizeFrame?.Dispose();
        _resizeFrame = null;
        _videoTarget.SetInteractiveResize(false);

        // A pending release remains owned until its pause write completes. Window handoff awaits
        // this task before taking a new pause; newer drags keep the outstanding ownership.
        _resizeChange = ReleaseResizeFreezeAsync();
    }

    private void EnterAutoFullscreen()
    {
        if (_window is null || !ViewModel.PictureInHostWindow) return;

        // 要不要自动全屏归 Core 那一个答主（2026-09-20 归一）：设置 ＋ 这是一场真播放 ＋ 现在还没全屏。
        // 此前这句合取式在四处各写一遍，这一处是「进场淡入落定那一拍的换手」，另三处见
        // WindowForms.WantsAutoFullscreen 自己的注释。PlaybackLifecycleActive 仍然要点名：工具预览
        // （--hide-cursor / --show-osd）也走这条进场路，但它们不该把窗口跳成全屏。
        if (!WindowForms.WantsAutoFullscreen(
            ViewModel.AutoFullscreenOnPlayback, ViewModel.PlaybackLifecycleActive, _window.Form)) return;

        SetFullscreen(true);
    }
}
