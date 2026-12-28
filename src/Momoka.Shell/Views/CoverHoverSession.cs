namespace Momoka.Shell.Views;

/// <summary>
/// 媒体卡和订阅卡共用静止计时、按压抑制和预览宽限。音乐封面只参与滚动和遮罩同步。
/// 物理光标、单调时钟、监听和视图输出由 <see cref="ICoverHoverHost"/> 提供。
/// </summary>
internal sealed class CoverHoverSession
{
    private const int CloseGraceMs = 180;

    private readonly ICoverHoverHost _host;
    private readonly HoverScrollGate _scrollGate;
    private bool _detached;
    private CancellationTokenSource? _previewRead;
    private long _previewReadVersion;
    private bool _scrollMaskShown;
    private Action? _finishExit;

    /// <summary>
    /// 构造会话并接入滚动监听。<paramref name="scrollGate"/> 省略时复用窗口级共享闸门；
    /// 测试传入独立实例即可与并行用例隔离。
    /// </summary>
    internal CoverHoverSession(ICoverHoverHost host, bool supportsPreview, HoverScrollGate? scrollGate = null)
    {
        _host = host;
        SupportsPreview = supportsPreview;
        _scrollGate = scrollGate ?? HoverScrollGate.Shared;
        _host.WatchScroll();
    }

    // 侧栏切库探针直接驱动这份计时状态，卡片只保留对同一实例的引用。
    internal PosterHoverDwell Dwell { get; } = new();

    internal bool SupportsPreview { get; }
    internal bool Hovered { get; private set; }
    internal bool IsPressed { get; private set; }
    internal bool IsPreviewOpen { get; private set; }
    internal bool IsPreviewHovered { get; private set; }
    internal bool IsDwellPending => Dwell.IsPending;
    internal bool IsDwellReady => Dwell.IsReady;
    internal bool IsSuppressed => Dwell.IsSuppressed;
    internal bool IsAttached => !_detached && _host.IsLive;

    /// <summary>首次挂树时才能找到滚动祖先，缓存返回或取消删除后复用原会话。</summary>
    internal void Attach()
    {
        _detached = false;
        _host.WatchScroll();
    }

    /// <summary>离场收尾与换卡都可能先到。只给已挂树、有内容的卡恢复一次监听。</summary>
    internal void ResumeAfterRemoval()
    {
        if (_detached && _host.IsLive) Attach();
    }

    /// <summary>外部直接驱动离窗观察器时只展示遮罩，不模拟鼠标静止。</summary>
    internal void OnWatchEnter()
    {
        if (IsAttached) EnterHover();
    }

    internal void OnPointerEntered(bool isMouse) => OnPointerMoved(isMouse, anyMouseButtonPressed: false);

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
        if (SupportsPreview) ObserveMove(anyMouseButtonPressed);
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
        if (!IsAttached || !SupportsPreview || !isPrimaryOrSuppressingPress) return;
        SuppressAndClosePreview();
        IsPressed = true;
    }

    /// <summary>指针松开只结束按压外观；静止抑制仍保留到真正离开封面或换卡复位。</summary>
    internal void OnPointerReleased()
    {
        if (!IsAttached || !SupportsPreview) return;
        IsPressed = false;
    }

    /// <summary>
    /// 任一层祖先 ScrollViewer / ScrollView 滚动：先以当前物理光标锁住闸门并刷新滚动时刻，
    /// 关闭预览、取消静止计时，再按卡片根命中立即同步悬停遮罩（落定不做淡入淡出）。
    /// </summary>
    internal void OnSurfaceScrolled()
    {
        if (_detached) return;
        if (_host.TryReadCursor(out var cursor)) _scrollGate.Scrolled(cursor.X, cursor.Y, _host.Now);
        ClosePreview(immediately: true);
        SyncBlockedHover();
    }

    private void SyncBlockedHover()
    {
        CancelDwell();
        if (!IsAttached || !_host.TryReadOverRoot(out _))
        {
            if (Hovered) LeaveHover(forceSnap: true);
            return;
        }
        // 首帧落定，后续滚动帧和补发事件不再开启动画。
        if (_scrollMaskShown) return;
        _scrollMaskShown = true;
        if (Hovered) _host.ApplyHoverVisual(true, snapOverlay: true);
        else EnterHover(forceSnap: true);
    }

    /// <summary>静止计时到点：按物理光标复核封面、按钮抑制、浮层、按压与滚动闸门后才进入预览待开。</summary>
    internal void OnDwellTimerElapsed()
    {
        if (_detached) return;
        _host.StopDwellTimer();
        if (!SupportsPreview || !Dwell.IsPending) return;
        if (!Hovered || !_host.IsLive || IsPressed || _host.IsAnotherPopupOpen
            || !_host.TryReadOverCover(out var position) || !ScrollGateAllows()
            || _host.IsPointerOverActionButton())
        {
            CancelDwell();
            return;
        }

        var now = _host.Now;
        Dwell.Observe(position.X, position.Y, now);
        if (!Dwell.TryComplete(now))
        {
            StartDwell();
            return;
        }
        if (CanCommitPendingPreview()) _host.RequestOpenPreview();
        else Dwell.Cancel();
    }

    /// <summary>预览收起宽限到点：指针既不在卡片上也不在预览面板上时才真正请求关闭。</summary>
    internal void OnCloseGraceTimerElapsed()
    {
        if (_detached) return;
        _host.StopCloseGraceTimer();
        if (!Hovered && !IsPreviewHovered) ClosePreview(immediately: false);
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
        if (!IsAttached || !SupportsPreview) return;
        IsPreviewHovered = hovered;
        if (!IsPreviewOpen) return;
        if (hovered) _host.StopCloseGraceTimer();
        else ScheduleCloseGraceIfNeeded();
    }

    /// <summary>预览面板被弹窗轻关闭或退场动画结束时，宿主同步外部关闭结果。</summary>
    internal void OnPreviewClosedExternally()
    {
        if (_detached) return;
        _host.StopCloseGraceTimer();
        IsPreviewOpen = false;
        IsPreviewHovered = false;
    }

    /// <summary>预览面板实际打开后由适配器/视图回调，用于后续宽限收起与重复打开判断。</summary>
    internal void OnPreviewOpened()
    {
        if (!IsAttached || !SupportsPreview) return;
        _host.StopCloseGraceTimer();
        _finishExit = null;
        IsPreviewOpen = true;
        IsPreviewHovered = false;
        CancelPreviewRead();
    }

    /// <summary>点击卡片或操作按钮、打开菜单、起播时调用：抑制静止并立即关闭预览。</summary>
    internal void SuppressAndClosePreview()
    {
        if (_detached || !SupportsPreview) return;
        CancelDwell();
        Dwell.Suppress();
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
        Dwell.Reset();
        IsPressed = false;
        _scrollMaskShown = false;
        ClosePreview(immediately: true);
        Hovered = false;
        IsPreviewHovered = false;
        _host.LeaveWatch();
        _host.ApplyHoverVisual(false, snapOverlay: false);
    }

    /// <summary>补读只属于这一次静止。离开又回到同一张卡，旧回执也不能借用新一轮就绪。</summary>
    internal CancellationToken BeginPreviewRead()
    {
        var version = CancelPreviewRead();
        if (version != _previewReadVersion) return new CancellationToken(canceled: true);
        _previewRead = new CancellationTokenSource();
        return _previewRead.Token;
    }

    /// <summary>只消费当前回执。临时失去资格时释放就绪，下一次移动才能重新计时。</summary>
    internal bool TryCompletePreviewRead(CancellationToken read)
    {
        if (_previewRead?.Token != read) return false;
        var version = CancelPreviewRead();
        if (version != _previewReadVersion) return false;
        var allowed = CanCommitPendingPreview();
        if (version != _previewReadVersion) return false; // 宿主复核命中期间也可能换卡或启动下一轮。
        if (!allowed) Dwell.Cancel();
        return allowed;
    }

    // Cancel 会同步运行注册回调。先摘掉旧请求，再用取消前的代次识别重入的按压、换卡或新补读。
    // 即使重入的新请求已经完成、字段又为空，外层也不能再开窗或清掉下一轮就绪。
    private long CancelPreviewRead()
    {
        var version = ++_previewReadVersion;
        var read = _previewRead;
        _previewRead = null;
        try { read?.Cancel(); }
        finally { read?.Dispose(); }
        return version;
    }

    /// <summary>到点与补读返回时均复核物理光标，不能依赖可能迟到的离开事件。</summary>
    internal bool CanCommitPendingPreview() =>
        IsAttached && Hovered && Dwell.IsReady && !IsPressed && !IsPreviewOpen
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
        if (IsPressed || IsPreviewOpen) return;
        if (!_host.TryReadOverCover(out var position))
        {
            CancelDwell();
            Dwell.Reset();
            return;
        }
        if (Dwell.Observe(position.X, position.Y, _host.Now)) StartDwell();
    }

    private void EnterHover(bool forceSnap = false)
    {
        if (Hovered) return;
        var snap = forceSnap || ScrollingRecently();
        Hovered = true;
        _host.StopCloseGraceTimer();
        _host.EnterWatch();
        _host.ApplyHoverVisual(true, snap);
    }

    private void LeaveHover(bool forceSnap = false)
    {
        var snap = forceSnap || ScrollingRecently();
        var wasHovered = Hovered;
        var wasPressed = IsPressed;
        Hovered = false;
        _scrollMaskShown = false;
        IsPressed = false;
        CancelDwell();
        if (!_host.TryReadOverCover(out _)) Dwell.Reset();
        if (wasHovered) _host.LeaveWatch();
        if (wasHovered || wasPressed) _host.ApplyHoverVisual(false, snap);
        ScheduleCloseGraceIfNeeded();
    }

    private void ScheduleCloseGraceIfNeeded()
    {
        if (!IsPreviewOpen || Hovered || IsPreviewHovered) return;
        _host.StartCloseGraceTimer(CloseGraceMs);
    }

    private void StartDwell() => _host.StartDwellTimer(Math.Max(1, Dwell.RemainingMilliseconds(_host.Now)));

    private void CancelDwell()
    {
        _host.StopDwellTimer();
        Dwell.Cancel();
        CancelPreviewRead();
    }

    // 仅在实际退场时登记。快速重开撤销上一次收尾，滚动或回收则同帧完成。
    internal Action DeferPreviewExit(Action finish)
    {
        _finishExit = finish;
        return () => { if (ReferenceEquals(_finishExit, finish)) FinishPreviewExit(); };
    }

    internal void FinishPreviewExit()
    {
        var finish = _finishExit;
        _finishExit = null;
        finish?.Invoke();
    }

    private void ClosePreview(bool immediately)
    {
        if (!IsPreviewOpen)
        {
            if (immediately && _finishExit is not null) FinishPreviewExit();
            return;
        }
        _host.StopCloseGraceTimer();
        IsPreviewOpen = false;
        IsPreviewHovered = false;
        _host.RequestClosePreview(immediately);
    }

    private bool ScrollGateAllows() =>
        !_scrollGate.IsBlocked || !_host.TryReadCursor(out var cursor) || _scrollGate.Allows(cursor.X, cursor.Y);

    private bool ScrollingRecently() => _scrollGate.ScrolledWithin(_host.Now, HoverScrollGate.ScrollSnapWindowMs);
}
