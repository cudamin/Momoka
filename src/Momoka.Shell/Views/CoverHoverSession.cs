namespace Momoka.Shell.Views;

/// <summary>
/// 封面悬停会话：把指针进入/移动/离开、500ms 连续静止计时、滚动闸门与 180ms 滚动落定窗口、
/// 操作按钮与按压抑制、以及预览面板的 180ms 收起宽限收进一处无 UI 依赖的状态机。
/// <para>
/// 媒体封面卡与订阅封面卡以 <c>supportsPreview: true</c> 使用；音乐封面遮罩以
/// <c>supportsPreview: false</c> 使用，只保留悬停遮罩、滚动同步与物理光标仲裁，不启动静止计时、
/// 不请求预览。所有时间读取、物理命中、定时器与视觉/预览输出都经 <see cref="ICoverHoverHost"/>，
/// 因此同一份状态转换可在测试里用可控时钟与假几何直接驱动。
/// </para>
/// </summary>
internal sealed class CoverHoverSession
{
    internal const int DelayMs = PosterHoverDwell.DelayMs;
    internal const long ScrollSnapWindowMs = 180;
    internal const int CloseGraceMs = 180;

    private readonly ICoverHoverHost _host;
    private readonly bool _supportsPreview;
    private readonly HoverScrollGate _scrollGate;
    private readonly PosterHoverDwell _dwell = new();
    private bool _detached;
    private bool _hovered;
    private CancellationTokenSource? _previewRead;
    private bool _scrollMaskShown;
    private bool _pressed;
    private bool _previewOpen;
    private bool _previewHovered;

    /// <summary>
    /// 构造会话并接入滚动监听。<paramref name="scrollGate"/> 省略时复用窗口级共享闸门；
    /// 测试传入独立实例即可与并行用例隔离。
    /// </summary>
    internal CoverHoverSession(ICoverHoverHost host, bool supportsPreview, HoverScrollGate? scrollGate = null)
    {
        _host = host;
        _supportsPreview = supportsPreview;
        _scrollGate = scrollGate ?? HoverScrollGate.Shared;
        _host.WatchScroll();
    }

    // 侧栏切库探针直接驱动这份计时状态，卡片只保留对同一实例的引用。
    internal PosterHoverDwell Dwell => _dwell;

    internal bool SupportsPreview => _supportsPreview;
    internal bool Hovered => _hovered;
    internal bool IsPressed => _pressed;
    internal bool IsPreviewOpen => _previewOpen;
    internal bool IsPreviewHovered => _previewHovered;
    internal bool IsDwellPending => _dwell.IsPending;
    internal bool IsDwellReady => _dwell.IsReady;
    internal bool IsSuppressed => _dwell.IsSuppressed;
    internal bool IsAttached => !_detached && _host.IsLive;

    /// <summary>首次挂树时才能找到滚动祖先，缓存返回或取消删除后复用原会话。</summary>
    internal void Attach()
    {
        _detached = false;
        _host.WatchScroll();
    }

    /// <summary>外部直接驱动离窗观察器时只展示遮罩，不模拟鼠标静止。</summary>
    internal void OnWatchEnter()
    {
        if (IsAttached && !_hovered) EnterHover();
    }

    /// <summary>指针进入：仅鼠标参与；滚动闸门未放行时按物理光标同步遮罩且不启动静止计时。</summary>
    internal void OnPointerEntered(bool isMouse)
    {
        if (!IsAttached || !isMouse) return;
        if (!ScrollGateAllows())
        {
            SyncBlockedHover();
            return;
        }
        EnterHover();
        if (_supportsPreview) ObserveMove(anyMouseButtonPressed: false);
    }

    /// <summary>指针移动：滚动闸门放行后先露出遮罩，再判断操作按钮、按压、预览与静止计时。</summary>
    internal void OnPointerMoved(bool isMouse, bool anyMouseButtonPressed)
    {
        if (!IsAttached || !isMouse) return;
        if (!ScrollGateAllows())
        {
            SyncBlockedHover();
            return;
        }
        EnterHover();
        if (_supportsPreview) ObserveMove(anyMouseButtonPressed);
    }

    /// <summary>指针离开：事件坐标仍在卡片内（子元素冒泡）时不处理；滚动锁住时以物理光标为准。</summary>
    internal void OnPointerExited(bool eventPositionInsideRoot)
    {
        if (!IsAttached || eventPositionInsideRoot) return;
        if (!ScrollGateAllows() && _host.TryReadOverRoot(out _)) return;
        LeaveHover();
    }

    /// <summary>指针按下：立即取消静止计时、进入抑制态并关闭已打开的预览。</summary>
    internal void OnPointerPressed(bool isPrimaryOrSuppressingPress)
    {
        if (!IsAttached || !_supportsPreview || !isPrimaryOrSuppressingPress) return;
        SuppressAndClosePreview();
        _pressed = true;
    }

    /// <summary>指针松开只结束按压外观；静止抑制仍保留到真正离开封面或换卡复位。</summary>
    internal void OnPointerReleased()
    {
        if (!IsAttached || !_supportsPreview) return;
        _pressed = false;
    }

    /// <summary>
    /// 任一层祖先 ScrollViewer / ScrollView 滚动：先以当前物理光标锁住闸门并刷新滚动时刻，
    /// 关闭预览、取消静止计时，再按卡片根命中立即同步悬停遮罩（落定不做淡入淡出）。
    /// </summary>
    internal void OnSurfaceScrolled()
    {
        if (_detached) return;
        if (_host.TryReadCursor(out var cursor)) _scrollGate.Scrolled(cursor.X, cursor.Y, _host.Now);
        if (_previewOpen) ClosePreview(immediately: true);
        SyncBlockedHover();
    }

    private void SyncBlockedHover()
    {
        CancelDwell();
        var over = IsAttached && _host.TryReadOverRoot(out _);
        if (over)
        {
            if (!_hovered)
            {
                _scrollMaskShown = true;
                EnterHover(forceSnap: true);
                return;
            }
            // 已悬停时只在尚未按滚动落定过的那一拍落定一次，后续连续帧不重复驱动空动画。
            if (_scrollMaskShown) return;
            _scrollMaskShown = true;
            _host.ApplyHoverVisual(true, snapOverlay: true);
            return;
        }
        if (_hovered) LeaveHover(forceSnap: true);
    }

    /// <summary>静止计时到点：按物理光标复核封面、按钮抑制、浮层、按压与滚动闸门后才进入预览待开。</summary>
    internal void OnDwellTimerElapsed()
    {
        if (_detached) return;
        _host.StopDwellTimer();
        if (!_supportsPreview || !_dwell.IsPending) return;
        if (!_hovered || !_host.IsLive || _pressed || _host.IsAnotherPopupOpen
            || !_host.TryReadOverCover(out var position) || !ScrollGateAllows()
            || _host.IsPointerOverActionButton())
        {
            CancelDwell();
            return;
        }

        var now = _host.Now;
        _dwell.Observe(position.X, position.Y, now);
        if (!_dwell.TryComplete(now))
        {
            StartDwell();
            return;
        }
        if (CanCommitPendingPreview()) _host.RequestOpenPreview();
        else _dwell.Cancel();
    }

    /// <summary>预览收起宽限到点：指针既不在卡片上也不在预览面板上时才真正请求关闭。</summary>
    internal void OnCloseGraceTimerElapsed()
    {
        if (_detached) return;
        _host.StopCloseGraceTimer();
        if (!_supportsPreview || !_previewOpen || _hovered || _previewHovered) return;
        ClosePreview(immediately: false);
    }

    /// <summary>10Hz OS 光标观察发现指针已离开卡片/窗口：兜底收起悬停，窗口内直接落定。</summary>
    internal void OnWatchLeave()
    {
        if (_detached) return;
        LeaveHover();
    }

    /// <summary>指针进出预览面板：进入取消宽限收起，离开重新开始 180ms 宽限。</summary>
    internal void OnPreviewHoverChanged(bool hovered)
    {
        if (!IsAttached || !_supportsPreview) return;
        _previewHovered = hovered;
        if (!_previewOpen) return;
        if (hovered) _host.StopCloseGraceTimer();
        else ScheduleCloseGraceIfNeeded();
    }

    /// <summary>预览面板被弹窗轻关闭或退场动画结束时，宿主同步外部关闭结果。</summary>
    internal void OnPreviewClosedExternally()
    {
        if (_detached) return;
        _host.StopCloseGraceTimer();
        _previewOpen = false;
        _previewHovered = false;
    }

    /// <summary>预览面板实际打开后由适配器/视图回调，用于后续宽限收起与重复打开判断。</summary>
    internal void OnPreviewOpened()
    {
        if (!IsAttached || !_supportsPreview) return;
        _host.StopCloseGraceTimer();
        _previewOpen = true;
        _previewHovered = false;
        CancelPreviewRead();
    }

    /// <summary>点击卡片或操作按钮、打开菜单、起播时调用：抑制静止并立即关闭预览。</summary>
    internal void SuppressAndClosePreview()
    {
        if (_detached || !_supportsPreview) return;
        CancelDwell();
        _dwell.Suppress();
        ClosePreview(immediately: true);
    }

    /// <summary>容器换卡：立刻关预览、停计时、清抑制与滚动落定、退悬停，并保持/重接滚动监听。</summary>
    internal void ResetForCardChange()
    {
        if (_detached) return;
        Reset();
        _host.WatchScroll();
    }

    /// <summary>真离树或删除离场后不再接收指针与滚动输入，直到重新挂载。</summary>
    internal void Detach()
    {
        if (_detached) return;
        _detached = true;
        Reset();
        _host.StopScroll();
    }

    private void Reset()
    {
        CancelDwell();
        _dwell.Reset();
        _pressed = false;
        _scrollMaskShown = false;
        ClosePreview(immediately: true);
        _hovered = false;
        _previewHovered = false;
        _host.LeaveWatch();
        _host.ApplyHoverVisual(false, snapOverlay: false);
    }

    /// <summary>补读只属于这一次静止。离开又回到同一张卡，旧回执也不能借用新一轮就绪。</summary>
    internal CancellationToken BeginPreviewRead()
    {
        CancelPreviewRead();
        _previewRead = new CancellationTokenSource();
        return _previewRead.Token;
    }

    /// <summary>只消费当前回执。临时失去资格时释放就绪，下一次移动才能重新计时。</summary>
    internal bool TryCompletePreviewRead(CancellationToken read)
    {
        if (_previewRead?.Token != read) return false;
        var allowed = CanCommitPendingPreview();
        CancelPreviewRead();
        if (!allowed) _dwell.Cancel();
        return allowed;
    }

    private void CancelPreviewRead()
    {
        var read = _previewRead;
        _previewRead = null;
        read?.Cancel();
        read?.Dispose();
    }

    /// <summary>到点与补读返回时均复核物理光标，不能依赖可能迟到的离开事件。</summary>
    internal bool CanCommitPendingPreview() =>
        IsAttached && _hovered && _dwell.IsReady && !_pressed && !_previewOpen
        && _host.CanOpenPreview && !_host.IsAnotherPopupOpen && _host.TryReadOverCover(out _)
        && !_host.IsPointerOverActionButton() && ScrollGateAllows();

    private void ObserveMove(bool anyMouseButtonPressed)
    {
        if (_host.IsPointerOverActionButton())
        {
            // 停在操作按钮上保留遮罩与按钮反馈，取消静止计时且不进入已就绪判断。
            CancelDwell();
            return;
        }
        if (anyMouseButtonPressed)
        {
            SuppressAndClosePreview();
            return;
        }
        if (_pressed || _previewOpen) return;
        if (!_host.TryReadOverCover(out var position))
        {
            CancelDwell();
            _dwell.Reset();
            return;
        }
        if (_dwell.Observe(position.X, position.Y, _host.Now)) StartDwell();
    }

    private void EnterHover(bool forceSnap = false)
    {
        var snap = forceSnap || ScrollingRecently();
        if (_hovered) return;
        _hovered = true;
        _host.StopCloseGraceTimer();
        _host.EnterWatch();
        _host.ApplyHoverVisual(true, snap);
    }

    private void LeaveHover(bool forceSnap = false)
    {
        var snap = forceSnap || ScrollingRecently();
        var wasHovered = _hovered;
        var wasPressed = _pressed;
        _hovered = false;
        _scrollMaskShown = false;
        _pressed = false;
        CancelDwell();
        if (!_host.TryReadOverCover(out _)) _dwell.Reset();
        if (wasHovered) _host.LeaveWatch();
        if (wasHovered || wasPressed) _host.ApplyHoverVisual(false, snap);
        ScheduleCloseGraceIfNeeded();
    }

    private void ScheduleCloseGraceIfNeeded()
    {
        if (!_supportsPreview || !_previewOpen || _hovered || _previewHovered) return;
        _host.StartCloseGraceTimer(CloseGraceMs);
    }

    private void StartDwell() => _host.StartDwellTimer(Math.Max(1, _dwell.RemainingMilliseconds(_host.Now)));

    private void CancelDwell()
    {
        _host.StopDwellTimer();
        _dwell.Cancel();
        CancelPreviewRead();
    }

    private void ClosePreview(bool immediately)
    {
        if (!_supportsPreview) return;
        _host.StopCloseGraceTimer();
        if (!_previewOpen) return;
        _previewOpen = false;
        _previewHovered = false;
        _host.RequestClosePreview(immediately);
    }

    private bool ScrollGateAllows() =>
        !_host.TryReadCursor(out var cursor) || _scrollGate.Allows(cursor.X, cursor.Y);

    private bool ScrollingRecently() => _scrollGate.ScrolledWithin(_host.Now, ScrollSnapWindowMs);
}
