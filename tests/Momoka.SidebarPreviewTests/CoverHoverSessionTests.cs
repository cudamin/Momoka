using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static partial class Program
{
    private static (MemoryCoverHoverHost Host, CoverHoverSession Session) NewHoverSession(
        int cursorX = 20, int cursorY = 30, bool supportsPreview = true)
    {
        var host = new MemoryCoverHoverHost { Cursor = (cursorX, cursorY) };
        return (host, host.CreateSession(supportsPreview));
    }

    private static void CompleteFreshDwell(MemoryCoverHoverHost host, CoverHoverSession session)
    {
        var previous = host.RequestedOpenPreviews;
        Assert.True(session.IsDwellPending && host.DwellRunning);
        Assert.Equal(500L, host.DwellDelayMs);
        host.Clock += 499;
        host.FireDwellTimer();
        Assert.True(session.IsDwellPending && host.DwellRunning);
        Assert.False(session.IsDwellReady);
        Assert.Equal(1L, host.DwellDelayMs);
        Assert.Equal(previous, host.RequestedOpenPreviews);
        host.Clock++;
        host.FireDwellTimer();
        Assert.True(session.IsDwellReady);
        Assert.False(session.IsDwellPending || host.DwellRunning);
        Assert.Equal(previous + 1, host.RequestedOpenPreviews);
        session.OnDwellTimerElapsed();
        Assert.Equal(previous + 1, host.RequestedOpenPreviews);
    }

    private static void RegisterCoverHoverSessionTests()
    {
        Test("悬停会话：静止499ms不弹预览，500ms触发一次", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.Hovered);
            Assert.Equal(1, host.Visuals.Count);
            Assert.True(host.LastVisualHovered);
            Assert.False(host.LastVisualSnap, "普通进入应保留淡入");
            CompleteFreshDwell(host, session);
        });

        Test("媒体卡补读：收尾取消时同步按下，不能沿用按下之前的开窗资格", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(true);
            CompleteFreshDwell(host, session);
            var read = session.BeginPreviewRead();
            using var press = read.Register(() => session.OnPointerPressed(true));
            Assert.False(session.TryCompletePreviewRead(read));
            Assert.True(read.IsCancellationRequested && session.IsPressed && session.IsSuppressed);
            session.OnPointerReleased();
            session.OnPointerMoved(true, false);
            Assert.False(host.DwellRunning || session.IsDwellReady);
            Assert.Equal(1, host.RequestedOpenPreviews);
        });

        Test("媒体卡补读：取消回调只改变物理落点，仍要复核可见操作区，移出后能重试", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(true);
            CompleteFreshDwell(host, session);
            host.ActionButtonBounds = (65, 65, 20, 20);
            var read = session.BeginPreviewRead();
            using var move = read.Register(() => host.Cursor = (70, 70));
            Assert.False(session.TryCompletePreviewRead(read));
            Assert.False(session.IsDwellReady);
            host.Cursor = (20, 30);
            session.OnPointerMoved(true, false);
            CompleteFreshDwell(host, session);
            Assert.True(session.TryCompletePreviewRead(session.BeginPreviewRead()));
        });

        foreach (var finishInside in new[] { false, true })
            Test($"媒体卡补读：取消时启动下一轮，旧回执不能借用就绪，新轮同步完成={finishInside}", () =>
            {
                var (host, session) = NewHoverSession();
                session.OnPointerEntered(true);
                CompleteFreshDwell(host, session);
                var first = session.BeginPreviewRead();
                var next = default(CancellationToken);
                var commits = 0;
                using var restart = first.Register(() =>
                {
                    next = session.BeginPreviewRead();
                    if (finishInside && session.TryCompletePreviewRead(next)) commits++;
                });
                Assert.False(session.TryCompletePreviewRead(first));
                Assert.True(first.IsCancellationRequested && next.CanBeCanceled);
                Assert.False(session.TryCompletePreviewRead(first));
                if (!finishInside && session.TryCompletePreviewRead(next)) commits++;
                Assert.Equal(1, commits);
                Assert.True(next.IsCancellationRequested);
                Assert.False(session.TryCompletePreviewRead(next));
            });

        Test("媒体卡补读：替换旧请求时重入 Begin，外层返回已取消回执，不覆盖或误取消最新请求", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(true);
            CompleteFreshDwell(host, session);
            var old = session.BeginPreviewRead();
            var newest = default(CancellationToken);
            using var nested = old.Register(() => newest = session.BeginPreviewRead());
            var superseded = session.BeginPreviewRead();
            Assert.True(old.IsCancellationRequested && superseded.IsCancellationRequested);
            Assert.True(newest.CanBeCanceled && !newest.IsCancellationRequested);
            Assert.False(session.TryCompletePreviewRead(superseded));
            Assert.True(session.TryCompletePreviewRead(newest));
            Assert.True(newest.IsCancellationRequested);
        });

        Test("媒体卡补读：复核落点时被取代，不能取消新请求的静止就绪", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(true);
            CompleteFreshDwell(host, session);
            var old = session.BeginPreviewRead();
            var next = default(CancellationToken);
            host.ActionHit = () =>
            {
                host.ActionHit = null;
                next = session.BeginPreviewRead();
                return true;
            };
            Assert.False(session.TryCompletePreviewRead(old));
            Assert.True(next.CanBeCanceled && !next.IsCancellationRequested && session.IsDwellReady);
            Assert.True(session.TryCompletePreviewRead(next));
        });

        Test("媒体卡补读：正常替换和完成各取消一次，旧回调不能重领，按压取消不重复通知", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(true);
            CompleteFreshDwell(host, session);
            var canceled = 0;
            var first = session.BeginPreviewRead();
            using var a = first.Register(() => canceled++);
            var second = session.BeginPreviewRead();
            Assert.Equal(1, canceled);
            Assert.False(session.TryCompletePreviewRead(first));
            using var b = second.Register(() => canceled++);
            Assert.True(session.TryCompletePreviewRead(second));
            Assert.False(session.TryCompletePreviewRead(second));
            Assert.Equal(2, canceled);
            var last = session.BeginPreviewRead();
            using var c = last.Register(() => canceled++);
            session.OnPointerPressed(true);
            session.Detach();
            Assert.Equal(3, canceled);
            Assert.False(session.TryCompletePreviewRead(last));
        });

        Test("悬停会话：音乐滚动后同窗口媒体卡等真实移动，独立闸门不受影响", () =>
        {
            var (music, mask) = NewHoverSession(supportsPreview: false);
            var card = new MemoryCoverHoverHost(music.Gate) { Cursor = music.Cursor };
            var session = card.CreateSession();
            mask.OnSurfaceScrolled();
            session.OnPointerEntered(true);
            card.Clock = 1000;
            session.OnPointerMoved(true, false);
            Assert.True(card.LastVisualHovered && card.LastVisualSnap);
            Assert.Equal(1, card.WatchEnters);
            Assert.Equal(0, card.DwellStarts);

            var (other, independent) = NewHoverSession();
            independent.OnPointerEntered(true);
            CompleteFreshDwell(other, independent);
            Assert.True(music.Gate.IsBlocked);
            card.Cursor = (21, 30);
            session.OnPointerMoved(true, false);
            Assert.False(music.Gate.IsBlocked);
            CompleteFreshDwell(card, session);
        });

        Test("悬停会话：到点时光标读取失败取消预览，恢复后重新静止半秒", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(true);
            host.Clock = 500;
            host.CursorAvailable = false;
            host.FireDwellTimer();
            Assert.False(host.DwellRunning || session.IsDwellPending || session.IsDwellReady);
            host.CursorAvailable = true;
            session.OnDwellTimerElapsed();
            Assert.Equal(0, host.RequestedOpenPreviews);
            session.OnPointerMoved(true, false);
            CompleteFreshDwell(host, session);
        });

        Test("悬停会话：横纵移动重计500ms，同坐标重复事件不延后", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            Assert.Equal(1, host.DwellStarts);

            host.Clock = 200;
            host.Cursor = (21, 30);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.Equal(2, host.DwellStarts);
            Assert.Equal(500L, host.DwellDelayMs);

            // 同坐标重复移动不重开计时。
            host.Clock = 400;
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.Equal(2, host.DwellStarts);

            host.Clock = 600;
            host.Cursor = (21, 31);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.Equal(3, host.DwellStarts);
            Assert.Equal(500L, host.DwellDelayMs);

            CompleteFreshDwell(host, session);
        });

        Test("悬停会话：超32位长运行时间按64位单调时钟计时不溢出", () =>
        {
            var (host, session) = NewHoverSession();
            host.Clock = 3_000_000_000L;
            session.OnPointerEntered(isMouse: true);
            CompleteFreshDwell(host, session);
        });

        Test("悬停会话：移出封面区到标题区取消并复位，回到封面重新计时", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            host.Clock = 250;

            host.Cursor = (20, 130);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.Hovered, "指针仍在卡片根内应保留遮罩");
            Assert.False(session.IsDwellPending);
            Assert.False(host.DwellRunning);

            host.Clock = 900;
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.False(session.IsDwellPending, "离开封面区后固定不动不得开始计时");
            Assert.Equal(0, host.RequestedOpenPreviews);

            host.Cursor = (20, 30);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            CompleteFreshDwell(host, session);
        });

        Test("悬停会话：触控与触控笔事件不启动悬停与静止计时", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: false);
            Assert.False(session.Hovered);
            Assert.False(session.IsDwellPending);
            Assert.Equal(0, host.Visuals.Count);
            Assert.Equal(0, host.DwellStarts);

            session.OnPointerMoved(isMouse: false, anyMouseButtonPressed: false);
            session.OnPointerEntered(isMouse: true);
            host.Clock = 200;
            session.OnPointerMoved(isMouse: false, anyMouseButtonPressed: false);
            Assert.True(host.DwellRunning, "触控笔移动不应打断鼠标计时");
            Assert.Equal(1, host.DwellStarts);
            host.Clock = 500;
            host.FireDwellTimer();
            Assert.True(session.IsDwellReady);
            Assert.Equal(1, host.RequestedOpenPreviews);
        });

        Test("悬停会话：滚动经过静止指针立即落定遮罩，停止后不自行计时，真实移动后重新500ms", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnSurfaceScrolled();
            Assert.True(session.Hovered, "滚动经过封面应立即可见遮罩");
            Assert.True(host.LastVisualSnap, "滚动露出的遮罩必须跳过淡入直接落定");
            Assert.Equal(1, host.Visuals.Count);
            Assert.True(host.Gate.IsBlocked);

            host.Clock = 100;
            session.OnSurfaceScrolled();
            Assert.Equal(1, host.Visuals.Count, "连续滚动帧遮罩已落定时不空刷动画");
            session.OnPointerEntered(isMouse: true);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.Hovered);
            Assert.False(session.IsDwellPending);
            Assert.False(host.DwellRunning);
            Assert.Equal(1, host.Visuals.Count);

            for (var elapsed = 0; elapsed <= 1000; elapsed += 100)
            {
                host.Clock += 100;
                session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
                session.OnPointerEntered(isMouse: true);
                host.FireDwellTimer();
            }
            Assert.False(session.IsDwellReady);
            Assert.Equal(0, host.RequestedOpenPreviews);
            Assert.Equal(1, host.Visuals.Count);

            host.Clock += 1000;
            host.Cursor = (21, 30);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.Hovered);
            CompleteFreshDwell(host, session);
        });

        Test("悬停会话：滚动中真实移动后下一帧重新上锁并取消计时，再次移动才恢复", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnSurfaceScrolled();
            Assert.True(session.Hovered);
            Assert.Equal(1, host.Visuals.Count);

            host.Clock = 10;
            host.Cursor = (26, 30);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.IsDwellPending);
            Assert.True(host.DwellRunning);
            Assert.Equal(1, host.Visuals.Count);

            session.OnSurfaceScrolled();
            Assert.True(session.Hovered, "滚动中遮罩仍随指针保留");
            Assert.False(session.IsDwellPending);
            Assert.False(host.DwellRunning);
            Assert.Equal(1, host.Visuals.Count);

            host.Clock += 600;
            host.FireDwellTimer();
            Assert.False(session.IsDwellReady);
            Assert.Equal(0, host.RequestedOpenPreviews);

            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.Hovered);
            Assert.False(session.IsDwellPending, "滚动停止后未再移动的指针不得重新计时");
            Assert.Equal(0, host.RequestedOpenPreviews);

            host.Cursor = (27, 30);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.IsDwellPending);
            Assert.True(host.DwellRunning);
            CompleteFreshDwell(host, session);
        });

        Test("悬停会话：已悬停时滚动只取消计时并落定遮罩，停止后需再次移动", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.Hovered && session.IsDwellPending && host.DwellRunning);
            Assert.Equal(1, host.Visuals.Count);
            Assert.False(host.LastVisualSnap);

            host.Clock = 200;
            session.OnSurfaceScrolled();
            Assert.True(session.Hovered, "滚动开始应保留遮罩");
            Assert.False(session.IsDwellPending, "滚动开始应取消静止计时");
            Assert.False(host.DwellRunning);
            Assert.Equal(2, host.Visuals.Count);
            Assert.True(host.LastVisualSnap, "滚动时保留的遮罩应直接落定");

            host.Clock += 400;
            session.OnSurfaceScrolled();
            Assert.Equal(2, host.Visuals.Count, "滚动持续帧不再重复落定");

            host.Clock += 1000;
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.Hovered);
            Assert.False(session.IsDwellPending);
            Assert.False(host.DwellRunning);
            Assert.Equal(0, host.RequestedOpenPreviews);

            host.Cursor = (20, 31);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.IsDwellPending);
            Assert.True(host.DwellRunning);
            CompleteFreshDwell(host, session);
        });

        Test("悬停会话：180ms滚动落定窗口内离卡直接落定，窗口过后恢复普通淡出", () =>
        {
            var (host, session) = NewHoverSession();
            host.Clock = 1000;
            session.OnPointerEntered(isMouse: true);
            Assert.False(host.LastVisualSnap);
            session.OnSurfaceScrolled();
            Assert.Equal(2, host.Visuals.Count);
            Assert.True(host.LastVisualSnap);

            // 窗口内（含指针轻微抖动）的离卡收起必须直接落定。
            host.Cursor = (21, 31);
            host.Clock = 1100;
            session.OnWatchLeave();
            Assert.False(session.Hovered);
            Assert.Equal(3, host.Visuals.Count);
            Assert.False(host.LastVisualHovered);
            Assert.True(host.LastVisualSnap);

            // 窗口边缘 180ms 仍算窗口内，181ms 恢复普通淡出。
            var (edgeHost, edgeSession) = NewHoverSession();
            edgeHost.Clock = 0;
            edgeSession.OnPointerEntered(isMouse: true);
            edgeSession.OnSurfaceScrolled();
            edgeHost.Clock = 180;
            edgeHost.Cursor = (500, 500);
            edgeSession.OnWatchLeave();
            Assert.True(edgeHost.LastVisualSnap, "180ms 边界仍属滚动落定窗口");

            var (afterHost, afterSession) = NewHoverSession();
            afterHost.Clock = 0;
            afterSession.OnPointerEntered(isMouse: true);
            afterSession.OnSurfaceScrolled();
            afterHost.Clock = 181;
            afterHost.Cursor = (500, 500);
            afterSession.OnWatchLeave();
            Assert.False(afterHost.LastVisualSnap, "窗口过后应恢复普通淡出");
        });

        Test("悬停会话：滚动闸门未放行时补发进入/移动维持遮罩，离开事件按物理光标仲裁", () =>
        {
            var (host, session) = NewHoverSession();
            host.Clock = 10;
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.Hovered);
            host.Gate.Scrolled(20, 30, host.Clock);
            Assert.True(host.Gate.IsBlocked);

            session.OnPointerExited(eventPositionInsideRoot: true);
            Assert.True(session.Hovered, "气泡冒出的退出事件坐标仍在封面内时不得收起");

            session.OnPointerExited(eventPositionInsideRoot: false);
            Assert.True(session.Hovered, "滚动锁住且物理光标仍在卡片根上时不得收起");

            host.Gate.Scrolled(500, 500, host.Clock);
            host.Cursor = (500, 500);
            session.OnPointerExited(eventPositionInsideRoot: false);
            Assert.False(session.Hovered, "物理光标已不在卡片上时应正常收起");
            Assert.False(host.LastVisualHovered);

            // 闸门锁在卡外时，补发的离开事件不再被物理光标守卫拦下。
            var (outsideHost, outsideSession) = NewHoverSession();
            outsideSession.OnPointerEntered(isMouse: true);
            outsideHost.Gate.Scrolled(500, 500, outsideHost.Clock);
            outsideHost.Cursor = (500, 500);
            outsideSession.OnPointerExited(eventPositionInsideRoot: false);
            Assert.False(outsideSession.Hovered);
        });

        Test("悬停预览收起重开后旧回调不关闭新预览，也不抢下一轮收尾", () =>
        {
            var (_, session) = NewHoverSession();
            var finishes = 0;
            session.OnPreviewOpened();
            session.OnPreviewClosedExternally();
            var previous = session.DeferPreviewExit(() => finishes++);
            session.OnPreviewOpened();
            previous();
            Assert.True(session.IsPreviewOpen);
            session.OnPreviewClosedExternally();
            var latest = session.DeferPreviewExit(() => finishes += 10);
            previous();
            Assert.Equal(0, finishes);
            latest();
            latest();
            session.Detach();
            Assert.Equal(10, finishes);
        });

        foreach (var action in new[] { "滚动", "换卡", "离树", "操作" })
        {
            Test($"悬停预览退场时{action}，同一帧收走旧面板，重复通知不二次关闭", () =>
            {
                var (host, session) = NewHoverSession();
                session.OnPointerEntered(true);
                session.OnPreviewOpened();
                session.OnPointerExited(false);
                host.FireCloseGraceTimer();
                Assert.False(session.IsPreviewOpen || host.RequestedClosePreviews.Single());
                var finishes = 0;
                var late = session.DeferPreviewExit(() => finishes++);
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    switch (action)
                    {
                        case "滚动": session.OnSurfaceScrolled(); break;
                        case "换卡": session.ResetForCardChange(); break;
                        case "离树": session.Detach(); break;
                        case "操作": session.SuppressAndClosePreview(); break;
                    }
                    Assert.Equal(1, finishes, "旧弹层仍盖住下一张卡片，或同一退场被重复完成");
                    late();
                    Assert.Equal(1, finishes);
                    Assert.False(host.RequestedClosePreviews.Single());
                }
                session.Detach();
            });
        }

        Test("悬停会话：预览打开后离开进入180ms宽限，进面板取消，再离开重新宽限，到点收起", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            CompleteFreshDwell(host, session);
            session.OnPreviewOpened();
            Assert.True(session.IsPreviewOpen);

            host.Cursor = (500, 500);
            session.OnPointerExited(eventPositionInsideRoot: false);
            Assert.False(session.Hovered);
            Assert.True(session.IsPreviewOpen, "离开后先给 180ms 宽限，不立即收起");
            Assert.True(host.CloseGraceRunning);
            Assert.Equal(1, host.CloseGraceStarts);
            Assert.Equal(180L, host.CloseGraceDelayMs);
            Assert.Equal(0, host.RequestedClosePreviews.Count);

            session.OnPreviewHoverChanged(hovered: true);
            Assert.True(session.IsPreviewHovered);
            Assert.False(host.CloseGraceRunning, "指针进入预览面板应取消收起宽限");

            session.OnPreviewHoverChanged(hovered: false);
            Assert.False(session.IsPreviewHovered);
            Assert.True(host.CloseGraceRunning);
            Assert.Equal(2, host.CloseGraceStarts);
            Assert.Equal(180L, host.CloseGraceDelayMs);

            host.FireCloseGraceTimer();
            Assert.False(session.IsPreviewOpen);
            Assert.Equal(1, host.RequestedClosePreviews.Count);
            Assert.False(host.LastCloseImmediate, "宽限到点走普通关闭而非立即关闭");
            Assert.False(host.CloseGraceRunning);
        });

        Test("悬停会话：宽限期间回到封面取消收起，已开预览不被误关", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            CompleteFreshDwell(host, session);
            session.OnPreviewOpened();

            host.Cursor = (500, 500);
            session.OnPointerExited(eventPositionInsideRoot: false);
            Assert.True(host.CloseGraceRunning);
            Assert.True(session.IsPreviewOpen);

            host.Clock += 50;
            host.Cursor = (20, 30);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.Hovered, "回到封面应恢复悬停");
            Assert.False(host.CloseGraceRunning, "回到封面应取消收起宽限");
            Assert.True(session.IsPreviewOpen);
            Assert.Equal(0, host.RequestedClosePreviews.Count);
            Assert.False(session.IsDwellPending, "预览已开时不再启动新的静止计时");
        });

        Test("悬停会话：操作按钮上保留遮罩并取消计时，离开按钮后重新等500ms", () =>
        {
            var (host, session) = NewHoverSession();
            host.ActionButtonBounds = (50, 50, 20, 20);
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.Hovered);
            Assert.True(session.IsDwellPending && host.DwellRunning);
            Assert.Equal(1, host.Visuals.Count);

            host.Cursor = (60, 60);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.Hovered, "停在按钮上仍应保留遮罩与按钮");
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: true);
            Assert.False(session.IsSuppressed, "按钮优先取消计时，经过按钮的拖动不应变成整卡按压");
            Assert.Equal(1, host.Visuals.Count);
            Assert.False(session.IsDwellPending);
            Assert.False(host.DwellRunning);

            for (var elapsed = 0; elapsed <= 1000; elapsed += 100)
            {
                host.Clock += 100;
                session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
                session.OnPointerEntered(isMouse: true);
                host.FireDwellTimer();
            }
            Assert.False(session.IsDwellReady);
            Assert.Equal(0, host.RequestedOpenPreviews);
            Assert.True(session.Hovered);
            Assert.Equal(1, host.Visuals.Count);

            host.Cursor = (20, 30);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.IsDwellPending && host.DwellRunning);
            CompleteFreshDwell(host, session);
        });

        Test("悬停会话：直接停在操作按钮进入不计时，按钮收起或未设置时照常悬浮", () =>
        {
            var (directHost, directSession) = NewHoverSession(60, 60);
            directHost.ActionButtonBounds = (50, 50, 20, 20);
            directSession.OnPointerEntered(isMouse: true);
            Assert.True(directSession.Hovered, "直接进入操作按钮仍应显示遮罩");
            Assert.False(directSession.IsDwellPending);
            Assert.False(directHost.DwellRunning);
            directHost.Clock += 1000;
            directSession.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.Equal(0, directHost.RequestedOpenPreviews);

            var (plainHost, plainSession) = NewHoverSession(60, 60);
            plainSession.OnPointerEntered(isMouse: true);
            Assert.True(plainSession.IsDwellPending && plainHost.DwellRunning);
            plainHost.Clock = 500;
            plainHost.FireDwellTimer();
            Assert.True(plainSession.IsDwellReady);
            Assert.Equal(1, plainHost.RequestedOpenPreviews);
        });

        Test("悬停会话：计时到点按物理光标复核新坐标与按钮/离开", () =>
        {
            // 到点时指针已移到新坐标但事件未到：重新按新坐标计时 500ms。
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            host.Cursor = (21, 30);
            host.Clock = 500;
            host.FireDwellTimer();
            Assert.False(session.IsDwellReady);
            Assert.True(session.IsDwellPending);
            Assert.Equal(500L, host.DwellDelayMs);
            Assert.Equal(0, host.RequestedOpenPreviews);

            host.Clock = 990;
            host.FireDwellTimer();
            Assert.False(session.IsDwellReady);
            Assert.Equal(10L, host.DwellDelayMs);
            host.Clock = 1000;
            host.FireDwellTimer();
            Assert.True(session.IsDwellReady);
            Assert.Equal(1, host.RequestedOpenPreviews);

            // 到点时指针已在操作按钮上：取消并保持遮罩。
            var (buttonHost, buttonSession) = NewHoverSession();
            buttonHost.ActionButtonBounds = (50, 50, 20, 20);
            buttonSession.OnPointerEntered(isMouse: true);
            buttonHost.Cursor = (60, 60);
            buttonHost.Clock = 500;
            buttonHost.FireDwellTimer();
            Assert.False(buttonSession.IsDwellPending);
            Assert.False(buttonSession.IsDwellReady);
            Assert.False(buttonHost.DwellRunning);
            Assert.Equal(0, buttonHost.RequestedOpenPreviews);
            Assert.True(buttonSession.Hovered);

            // 到点时物理光标已不在封面上：取消计时。
            var (leftHost, leftSession) = NewHoverSession();
            leftSession.OnPointerEntered(isMouse: true);
            leftHost.Cursor = (500, 500);
            leftHost.Clock = 500;
            leftHost.FireDwellTimer();
            Assert.False(leftSession.IsDwellPending);
            Assert.False(leftSession.IsDwellReady);
            Assert.Equal(0, leftHost.RequestedOpenPreviews);
        });

        Test("悬停会话：按压抑制取消计时并关闭预览，释放与移动不解除，真离开才复位", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.IsDwellPending);

            session.OnPointerPressed(isPrimaryOrSuppressingPress: true);
            Assert.True(session.IsPressed);
            Assert.True(session.IsSuppressed);
            Assert.False(session.IsDwellPending);
            Assert.False(session.IsDwellReady);
            Assert.False(host.DwellRunning);

            host.Cursor = (21, 30);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.IsPressed);
            Assert.False(session.IsDwellPending);

            host.Clock += 600;
            session.OnPointerReleased();
            Assert.False(session.IsPressed);
            Assert.True(session.IsSuppressed, "释放后抑制仍持续到真正离开封面");

            host.Cursor = (22, 30);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.False(session.IsDwellPending);
            Assert.False(host.DwellRunning);
            Assert.Equal(0, host.RequestedOpenPreviews);

            host.Cursor = (500, 500);
            session.OnPointerExited(eventPositionInsideRoot: false);
            Assert.False(session.Hovered);
            Assert.False(session.IsSuppressed, "真正离开封面后解除抑制");
            Assert.False(session.IsPressed);

            host.Cursor = (20, 30);
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.IsDwellPending);
            CompleteFreshDwell(host, session);
        });

        Test("悬停会话：按压同时立即关闭已打开的预览", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            CompleteFreshDwell(host, session);
            session.OnPreviewOpened();
            Assert.True(session.IsPreviewOpen);

            session.OnPointerPressed(isPrimaryOrSuppressingPress: true);
            Assert.False(session.IsPreviewOpen);
            Assert.Equal(1, host.RequestedClosePreviews.Count);
            Assert.True(host.LastCloseImmediate, "按压应立即关闭预览");
            Assert.True(session.IsPressed && session.IsSuppressed);

            session.OnPointerReleased();
            session.OnPointerPressed(isPrimaryOrSuppressingPress: false);
            Assert.False(session.IsPressed, "非主按键的无效按压不进入抑制");
        });

        Test("悬停会话：按住鼠标移动立即抑制，抑制后移动不再计时", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.IsDwellPending);

            host.Cursor = (21, 30);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: true);
            Assert.True(session.IsSuppressed);
            Assert.False(session.IsPressed, "按住移动不进入按压外观只抑制静止计时");
            Assert.False(session.IsDwellPending);
            Assert.False(host.DwellRunning);

            host.Clock += 600;
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.False(session.IsDwellPending);
            Assert.Equal(0, host.RequestedOpenPreviews);

            host.Cursor = (500, 500);
            session.OnPointerExited(eventPositionInsideRoot: false);
            Assert.False(session.IsSuppressed);
        });

        Test("悬停会话：另一浮层开着时不弹预览，到点复核取消，关闭后照常", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            host.AnotherPopupOpen = true;
            host.Clock = 500;
            host.FireDwellTimer();
            Assert.False(session.IsDwellPending);
            Assert.False(session.IsDwellReady);
            Assert.Equal(0, host.RequestedOpenPreviews);
            Assert.True(session.Hovered);

            host.AnotherPopupOpen = false;
            host.Cursor = (21, 30);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.IsDwellPending);
            CompleteFreshDwell(host, session);
        });

        Test("悬停会话：异步补读返回后CanCommitPendingPreview逐项复核", () =>
        {
            (MemoryCoverHoverHost Host, CoverHoverSession Session) Ready()
            {
                var host = new MemoryCoverHoverHost { Cursor = (20, 30) };
                var session = host.CreateSession();
                session.OnPointerEntered(isMouse: true);
                host.Clock = 500;
                host.FireDwellTimer();
                return (host, session);
            }

            var (baseHost, baseSession) = Ready();
            Assert.True(baseHost.RequestedOpenPreviews == 1);
            Assert.True(baseSession.CanCommitPendingPreview(), "静止就绪且条件齐全应允许提交");

            var (hoveredHost, hoveredSession) = Ready();
            hoveredHost.Cursor = (500, 500);
            hoveredSession.OnPointerExited(eventPositionInsideRoot: false);
            Assert.False(hoveredSession.CanCommitPendingPreview(), "已离开封面不得打开");

            var (_, notReadySession) = NewHoverSession();
            notReadySession.OnPointerEntered(isMouse: true);
            Assert.False(notReadySession.CanCommitPendingPreview(), "尚未静止满500ms不得打开");

            var (_, pressedSession) = Ready();
            pressedSession.OnPointerPressed(isPrimaryOrSuppressingPress: true);
            Assert.False(pressedSession.CanCommitPendingPreview(), "按压抑制期间不得打开");

            var (_, openSession) = Ready();
            openSession.OnPreviewOpened();
            Assert.False(openSession.CanCommitPendingPreview(), "预览已打开不得重复打开");

            var (ineligibleHost, ineligibleSession) = Ready();
            ineligibleHost.PreviewAllowed = false;
            Assert.False(ineligibleSession.CanCommitPendingPreview(), "无预览资格不得打开");

            var (popupHost, popupSession) = Ready();
            popupHost.AnotherPopupOpen = true;
            Assert.False(popupSession.CanCommitPendingPreview(), "另一浮层开着不得打开");
            popupHost.AnotherPopupOpen = false;
            Assert.True(popupSession.CanCommitPendingPreview());

            var (buttonHost, buttonSession) = Ready();
            buttonHost.ActionButtonBounds = (50, 50, 20, 20);
            buttonHost.Cursor = (60, 60);
            Assert.False(buttonSession.CanCommitPendingPreview(), "移上操作按钮不得打开");
            buttonHost.Cursor = (20, 30);
            Assert.True(buttonSession.CanCommitPendingPreview());

            var (scrollHost, scrollSession) = Ready();
            scrollHost.Gate.Scrolled(20, 30, scrollHost.Clock);
            Assert.False(scrollSession.CanCommitPendingPreview(), "滚动闸门锁住时不得打开");
            scrollHost.Cursor = (21, 30);
            Assert.True(scrollSession.CanCommitPendingPreview(), "物理指针移动解除闸门后恢复提交");
        });

        Test("悬停会话：滚动开始立即关闭已开预览并保留遮罩", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            CompleteFreshDwell(host, session);
            session.OnPreviewOpened();
            Assert.True(session.IsPreviewOpen);

            session.OnSurfaceScrolled();
            Assert.False(session.IsPreviewOpen);
            Assert.Equal(1, host.RequestedClosePreviews.Count);
            Assert.True(host.LastCloseImmediate, "滚动时已开预览应立即关闭");
            Assert.True(session.Hovered, "滚动仍保留遮罩");
            Assert.True(host.LastVisualSnap);
            Assert.False(session.IsDwellPending);
            Assert.False(host.DwellRunning);
        });

        Test("悬停会话：换卡ResetForCardChange立即关预览、清抑制并重接滚动监听", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            CompleteFreshDwell(host, session);
            session.OnPreviewOpened();
            Assert.True(session.Hovered && session.IsPreviewOpen);

            var scrolledBefore = host.ScrollWatches;
            var watchesBefore = host.WatchLeaves;
            session.ResetForCardChange();
            Assert.False(session.Hovered);
            Assert.False(session.IsPreviewOpen);
            Assert.False(session.IsPressed);
            Assert.False(session.IsDwellPending);
            Assert.False(session.IsDwellReady);
            Assert.False(session.IsSuppressed);
            Assert.Equal(1, host.RequestedClosePreviews.Count);
            Assert.True(host.LastCloseImmediate);
            Assert.True(host.WatchLeaves > watchesBefore);
            Assert.Equal(scrolledBefore + 1, host.ScrollWatches);
            Assert.False(host.LastVisualHovered);
            Assert.False(host.LastVisualSnap);

            host.Clock += 100;
            host.Cursor = (20, 30);
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.Hovered && session.IsDwellPending);
            host.Clock += 500;
            host.FireDwellTimer();
            Assert.Equal(2, host.RequestedOpenPreviews);

            var (pressHost, pressSession) = NewHoverSession();
            pressSession.OnPointerEntered(isMouse: true);
            pressSession.OnPointerPressed(isPrimaryOrSuppressingPress: true);
            Assert.True(pressSession.IsPressed && pressSession.IsSuppressed);
            pressSession.ResetForCardChange();
            Assert.False(pressSession.IsPressed);
            Assert.False(pressSession.IsSuppressed);
            Assert.False(pressHost.LastVisualHovered);
        });

        Test("悬停会话：离树Detach完整清理，所有后续输入被忽略", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            CompleteFreshDwell(host, session);
            session.OnPreviewOpened();
            Assert.True(session.IsAttached);

            session.Detach();
            Assert.False(session.IsAttached);
            Assert.False(session.Hovered);
            Assert.False(session.IsPreviewOpen);
            Assert.False(session.IsPressed);
            Assert.False(session.IsDwellPending);
            Assert.False(session.IsDwellReady);
            Assert.False(session.IsSuppressed);
            Assert.Equal(1, host.ScrollStops);
            Assert.True(host.WatchLeaves > 0);
            Assert.Equal(1, host.RequestedClosePreviews.Count);
            Assert.True(host.LastCloseImmediate);
            Assert.False(host.LastVisualHovered);
            Assert.False(host.DwellRunning);
            Assert.False(host.CloseGraceRunning);

            var visuals = host.Visuals.Count;
            var opens = host.RequestedOpenPreviews;
            var closes = host.RequestedClosePreviews.Count;
            var timerStarts = host.DwellStarts;
            var scrollStops = host.ScrollStops;
            session.OnPointerEntered(isMouse: true);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: true);
            session.OnPointerExited(eventPositionInsideRoot: false);
            session.OnPointerPressed(isPrimaryOrSuppressingPress: true);
            session.OnPointerReleased();
            session.OnSurfaceScrolled();
            session.OnDwellTimerElapsed();
            session.OnCloseGraceTimerElapsed();
            session.OnWatchLeave();
            session.OnPreviewHoverChanged(hovered: true);
            session.OnPreviewClosedExternally();
            session.OnPreviewOpened();
            session.SuppressAndClosePreview();
            session.ResetForCardChange();
            session.Detach();

            Assert.Equal(visuals, host.Visuals.Count);
            Assert.Equal(opens, host.RequestedOpenPreviews);
            Assert.Equal(closes, host.RequestedClosePreviews.Count);
            Assert.Equal(timerStarts, host.DwellStarts);
            Assert.Equal(scrollStops, host.ScrollStops);
            Assert.False(session.Hovered);
            Assert.False(session.IsAttached);
        });

        Test("悬停会话：离场清空时不重挂，绑定下一张只恢复一次监听", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            session.Detach();
            host.Live = false;
            var watches = host.ScrollWatches;
            session.ResumeAfterRemoval();
            session.ResetForCardChange();
            session.OnWatchEnter();
            Assert.False(session.IsAttached || session.Hovered || host.DwellRunning);
            Assert.Equal(watches, host.ScrollWatches);

            host.Live = true;
            Assert.False(session.IsAttached);
            session.ResetForCardChange();
            session.ResumeAfterRemoval();
            session.ResumeAfterRemoval();
            Assert.True(session.IsAttached && !session.Hovered);
            Assert.Equal(watches + 1, host.ScrollWatches);
            session.OnWatchEnter();
            Assert.True(session.Hovered && host.LastVisualHovered);
            session.OnWatchLeave();
            Assert.False(session.Hovered || host.LastVisualHovered);
            session.Detach();
        });

        Test("悬停会话：仅遮罩模式不启动静止计时、不请求预览，但保留滚动同步", () =>
        {
            var (host, session) = NewHoverSession(supportsPreview: false);
            Assert.False(session.SupportsPreview);
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.Hovered);
            Assert.Equal(1, host.Visuals.Count);
            Assert.False(session.IsDwellPending);
            Assert.Equal(0, host.DwellStarts);

            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: true);
            session.OnPointerPressed(isPrimaryOrSuppressingPress: true);
            session.OnDwellTimerElapsed();
            session.SuppressAndClosePreview();
            Assert.False(session.IsPressed);
            Assert.False(session.IsSuppressed);
            Assert.Equal(0, host.DwellStarts);
            Assert.Equal(0, host.RequestedOpenPreviews);
            Assert.Equal(0, host.RequestedClosePreviews.Count);

            host.Cursor = (500, 500);
            session.OnSurfaceScrolled();
            Assert.False(session.Hovered);
            Assert.False(host.LastVisualHovered);
            Assert.True(host.LastVisualSnap);

            host.Cursor = (20, 30);
            session.OnSurfaceScrolled();
            Assert.True(session.Hovered);
            Assert.True(host.LastVisualSnap);
            Assert.Equal(0, host.DwellStarts);
        });

        Test("悬停会话：预览悬停进出状态与外部关闭清理宽限", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            CompleteFreshDwell(host, session);
            session.OnPreviewOpened();

            session.OnPreviewHoverChanged(hovered: true);
            Assert.True(session.IsPreviewHovered);
            session.OnPreviewHoverChanged(hovered: false);
            Assert.False(session.IsPreviewHovered);
            Assert.False(host.CloseGraceRunning, "指针仍在卡片上时不启动预览收起宽限");

            host.Cursor = (500, 500);
            session.OnPointerExited(eventPositionInsideRoot: false);
            Assert.True(host.CloseGraceRunning, "离开卡片后进入预览收起宽限");
            session.OnPreviewClosedExternally();
            Assert.False(session.IsPreviewOpen);
            Assert.False(session.IsPreviewHovered);
            Assert.False(host.CloseGraceRunning, "外部关闭应清理收起宽限");
            Assert.Equal(0, host.RequestedClosePreviews.Count);
        });
    }
}
