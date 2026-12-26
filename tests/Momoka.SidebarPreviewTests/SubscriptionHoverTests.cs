using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static partial class Program
{
    private static (MemoryCoverHoverHost Host, CoverHoverSession Session) NewSubscriptionHover(
        int cursorX = 20, int cursorY = 30, (int X, int Y, int Width, int Height)? moreButton = null)
    {
        var (host, session) = NewHoverSession(cursorX, cursorY);
        host.CoverBounds = host.RootBounds;
        host.ActionButtonBounds = moreButton;
        return (host, session);
    }

    private static void RegisterSubscriptionHoverTests()
    {
        Test("订阅封面到点复核真实坐标，漏发移动时重新等足500ms，移出时取消", () =>
        {
            foreach (var outside in new[] { false, true })
            {
                var (host, poster) = NewSubscriptionHover();
                poster.OnPointerEntered(true);
                host.Cursor = (outside ? 500 : 21, 30);
                host.Clock += 500;
                host.FireDwellTimer();
                Assert.Equal(0, host.RequestedOpenPreviews);
                Assert.Equal(!outside, host.DwellRunning);
                if (outside) continue;
                CompleteFreshDwell(host, poster);
                Assert.Equal(1, host.RequestedOpenPreviews);
            }
        });

        Test("订阅滚动补发的离开不熄灭新海报的遮罩，真实离开关闭操作层", () =>
        {
            var (host, poster) = NewSubscriptionHover();
            poster.OnSurfaceScrolled();
            poster.OnPointerExited(false);
            Assert.True(poster.Hovered && host.LastVisualHovered && !host.DwellRunning);
            host.Cursor = (20, -5);
            poster.OnPointerExited(false);
            Assert.False(poster.Hovered || host.LastVisualHovered);
        });

        Test("订阅封面滚动：停留在封面保留遮罩，重新移动静止500ms才弹预览", () =>
        {
            var (host, session) = NewSubscriptionHover();

            // 指针已停在这张封面上（完整悬停），开始滚动：保留遮罩、取消计时、不重复淡入。
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.Hovered && host.LastVisualHovered);
            Assert.True(session.IsDwellPending && host.DwellRunning);
            Assert.Equal(1, host.Visuals.Count);
            Assert.False(host.LastVisualSnap, "普通进入应保留淡入");

            session.OnSurfaceScrolled();
            Assert.True(session.Hovered, "滚动停在封面上时遮罩必须保留");
            Assert.True(host.LastVisualHovered);
            Assert.True(host.LastVisualSnap, "滚动帧把遮罩直接落定");
            Assert.Equal(2, host.Visuals.Count);
            Assert.False(session.IsDwellPending, "滚动开始应取消静止计时");
            Assert.False(host.DwellRunning);

            // 滚动锁住静止指针时，窗口补发的进入/移动只维持遮罩，不开始计时、不重复驱动遮罩。
            session.OnPointerEntered(isMouse: true);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.Hovered && host.LastVisualHovered);
            Assert.False(session.IsDwellPending || host.DwellRunning);
            Assert.Equal(0, host.RequestedOpenPreviews);
            Assert.Equal(2, host.Visuals.Count);

            // 物理指针真的挪了一格：重新开始 500ms 预览计时。
            host.Cursor = (21, 30);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.Hovered, "真实移动后保持遮罩");
            CompleteFreshDwell(host, session);
        });

        Test("订阅封面：真离树中止旧计时，原会话重挂后恢复滚动监听并重新等满500ms", () =>
        {
            var (host, session) = NewSubscriptionHover();
            session.OnPointerEntered(isMouse: true);
            Assert.True(host.DwellRunning);
            var watches = host.ScrollWatches;
            host.Clock = 499;
            host.Live = false;
            session.Detach();
            Assert.Equal(1, host.ScrollStops);
            Assert.False(session.Hovered || host.DwellRunning);

            host.Clock++;
            session.OnDwellTimerElapsed();
            session.OnSurfaceScrolled();
            Assert.Equal(0, host.RequestedOpenPreviews);
            Assert.False(host.Gate.IsBlocked);

            host.Live = true;
            session.Attach();
            Assert.Equal(watches + 1, host.ScrollWatches);
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.Hovered && host.LastVisualHovered);
            CompleteFreshDwell(host, session);
            session.OnPreviewOpened();
            session.OnSurfaceScrolled();
            Assert.True(host.Gate.IsBlocked && host.LastCloseImmediate);
            Assert.False(session.IsPreviewOpen || host.DwellRunning);
        });

        Test("订阅封面滚动：静止指针下方滚来/滚走封面时遮罩立即可见与收回，无需指针事件", () =>
        {
            var (host, session) = NewSubscriptionHover();
            Assert.False(session.Hovered);
            Assert.Equal(0, host.Visuals.Count);

            session.OnSurfaceScrolled();
            Assert.True(session.Hovered && host.LastVisualHovered, "滚到静止指针下方应立即显示遮罩");
            Assert.True(host.LastVisualSnap, "滚动带出的遮罩应跳过淡入立即落定");
            Assert.Equal(1, host.Visuals.Count);
            Assert.False(session.IsDwellPending || host.DwellRunning);
            Assert.Equal(0, host.RequestedOpenPreviews);

            host.Cursor = (500, 500);
            session.OnSurfaceScrolled();
            Assert.False(session.Hovered);
            Assert.False(host.LastVisualHovered);
            Assert.True(host.LastVisualSnap, "滚离指针的遮罩直接收回");
            Assert.Equal(2, host.Visuals.Count);

            host.Cursor = (20, 30);
            session.OnSurfaceScrolled();
            Assert.True(session.Hovered && host.LastVisualHovered);
            Assert.True(host.LastVisualSnap);
            Assert.Equal(3, host.Visuals.Count);
            Assert.False(session.IsDwellPending || host.DwellRunning);
        });

        Test("订阅封面滚动：静止指针上补发离开或定时收起立即落定遮罩，真实移动后恢复淡出", () =>
        {
            var (host, session) = NewSubscriptionHover();
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.Hovered && host.LastVisualHovered);
            Assert.False(host.LastVisualSnap, "普通悬停不应跳过淡入");

            // 滚动后遮罩已经亮着；滚动落定窗口内补发离开（即使手在滚轮上轻微抖动）
            // 必须直接落到 0，不等 180ms 淡出。
            session.OnSurfaceScrolled();
            host.Cursor = (21, 31);
            host.Clock = 100;
            session.OnWatchLeave();
            Assert.False(session.Hovered);
            Assert.Equal(3, host.Visuals.Count);
            Assert.False(host.LastVisualHovered);
            Assert.True(host.LastVisualSnap, "滚动落定窗口内的离开必须立即落定遮罩");

            // 滚动落定窗口过后恢复普通淡入淡出。
            host.Cursor = (60, 60);
            host.Clock = 500;
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.Hovered && host.LastVisualHovered);
            Assert.False(host.LastVisualSnap, "滚动落定后的悬停应恢复淡入");
            session.OnWatchLeave();
            Assert.False(session.Hovered);
            Assert.False(host.LastVisualSnap, "滚动落定后的离开应恢复淡出");
        });

        Test("订阅封面滚动：已展开的预览随滚动立即收起，遮罩保留且不重新计时", () =>
        {
            var (host, session) = NewSubscriptionHover();
            session.OnPointerEntered(isMouse: true);
            CompleteFreshDwell(host, session);
            session.OnPreviewOpened();
            Assert.True(session.IsPreviewOpen);

            session.OnSurfaceScrolled();
            Assert.Equal(1, host.RequestedClosePreviews.Count);
            Assert.True(host.LastCloseImmediate, "滚动开始应立即收起已打开的预览");
            Assert.False(session.IsPreviewOpen);
            Assert.True(session.Hovered && host.LastVisualHovered, "收起预览仍保留遮罩");
            Assert.False(session.IsDwellPending || host.DwellRunning);
        });

        Test("订阅封面更多按钮：指针停在右下角更多按钮上保留遮罩与按钮，不触发静止悬浮", () =>
        {
            var (host, session) = NewSubscriptionHover(moreButton: (60, 110, 32, 32));

            // 指针进入封面空白处：暗罩与更多按钮出现，并开始半秒静止计时。
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.Hovered && host.LastVisualHovered);
            Assert.True(session.IsDwellPending && host.DwellRunning);
            Assert.Equal(1, host.Visuals.Count);

            // 指针移到右下角更多按钮上并停住：取消计时，但暗罩与按钮继续显示。
            host.Cursor = (76, 126);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.Hovered, "停在更多按钮上仍应显示暗罩与按钮");
            Assert.True(host.LastVisualHovered);
            Assert.Equal(1, host.Visuals.Count);
            Assert.False(session.IsDwellPending, "更多按钮上不得启动静止计时");
            Assert.False(host.DwellRunning, "更多按钮上不得运行静止计时");

            // 停在更多按钮上超过 500ms：补发的进入/移动事件与迟到计时都不能触发悬浮预览。
            for (var elapsed = 0; elapsed < 1000; elapsed += 100)
            {
                host.Clock += 100;
                session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
                session.OnPointerEntered(isMouse: true);
                session.OnDwellTimerElapsed();
            }
            Assert.False(session.IsDwellPending || host.DwellRunning);
            Assert.Equal(0, host.RequestedOpenPreviews);
            Assert.True(session.Hovered && host.LastVisualHovered, "暗罩与更多按钮应继续跟随指针");
            Assert.Equal(1, host.Visuals.Count);

            // 指针移回封面其它区域：重新开始半秒计时，到点才进入悬浮态。
            host.Cursor = (20, 30);
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.True(session.Hovered);
            CompleteFreshDwell(host, session);
        });

        Test("订阅封面更多按钮：直接进入与到点命中均拦截，按钮收起后照常计时", () =>
        {
            // 直接停在右下角更多按钮上进入封面的瞬间（悬停后按钮才显示）：不开始计时。
            var (directHost, directSession) = NewSubscriptionHover(76, 126, moreButton: (60, 110, 32, 32));
            directSession.OnPointerEntered(isMouse: true);
            Assert.True(directSession.Hovered && directHost.LastVisualHovered, "直接进入更多按钮仍应显示暗罩与按钮");
            Assert.Equal(1, directHost.Visuals.Count);
            Assert.False(directSession.IsDwellPending);
            Assert.False(directHost.DwellRunning);
            directHost.Clock += 1000;
            directSession.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.Equal(0, directHost.RequestedOpenPreviews);

            // 计时到点那一拍按物理光标复核：事件还没送到但指针已在更多按钮上，取消不弹。
            var (lateHost, lateSession) = NewSubscriptionHover(moreButton: (60, 110, 32, 32));
            lateSession.OnPointerEntered(isMouse: true);
            Assert.True(lateSession.IsDwellPending && lateHost.DwellRunning);
            lateHost.Cursor = (76, 126);
            lateHost.Clock = 500;
            lateHost.FireDwellTimer();
            Assert.False(lateSession.IsDwellPending || lateSession.IsDwellReady, "到点时指针压在更多按钮上不得进入悬浮态");
            Assert.False(lateHost.DwellRunning);
            Assert.Equal(0, lateHost.RequestedOpenPreviews);
            Assert.True(lateSession.Hovered && lateHost.LastVisualHovered);

            // 更多按钮收起时同一位置不拦截普通静止悬浮。
            var (collapsedHost, collapsedSession) = NewSubscriptionHover(moreButton: null);
            collapsedSession.OnPointerEntered(isMouse: true);
            collapsedHost.Cursor = (76, 126);
            collapsedSession.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            CompleteFreshDwell(collapsedHost, collapsedSession);
        });

        Test("订阅封面静止到点复核物理光标：已移至新坐标则按新坐标重新计时", () =>
        {
            var (host, session) = NewSubscriptionHover();
            session.OnPointerEntered(isMouse: true);
            Assert.True(session.IsDwellPending && host.DwellRunning);

            // 事件还没送到，但物理光标已换到新坐标：到点复核必须重新按新坐标观察，不能沿用旧坐标弹预览。
            host.Cursor = (21, 30);
            host.Clock = 500;
            host.FireDwellTimer();
            Assert.False(session.IsDwellReady);
            Assert.Equal(0, host.RequestedOpenPreviews);
            CompleteFreshDwell(host, session);
        });

        Test("订阅封面静止到点复核物理光标：已离开封面则取消计时且不弹预览", () =>
        {
            var (host, session) = NewSubscriptionHover();
            session.OnPointerEntered(isMouse: true);
            host.Cursor = (500, 500);
            host.Clock = 500;
            host.FireDwellTimer();
            Assert.False(session.IsDwellPending || session.IsDwellReady, "到点时物理光标已离开封面不得进入悬浮态");
            Assert.False(host.DwellRunning);
            Assert.Equal(0, host.RequestedOpenPreviews);
            Assert.True(session.Hovered, "离开事件尚未送达时遮罩保持到下一次事件或离窗观察");
        });

        Test("订阅封面静止观察按物理坐标：同坐标重复移动事件不延后 500ms", () =>
        {
            var (host, session) = NewSubscriptionHover();
            host.Clock = 0;
            session.OnPointerEntered(isMouse: true);
            host.Clock = 200;
            session.OnPointerMoved(isMouse: true, anyMouseButtonPressed: false);
            Assert.Equal(1, host.DwellStarts, "物理坐标未变的重复移动不应重新开始计时");
            host.Clock = 500;
            host.FireDwellTimer();
            Assert.True(session.IsDwellReady);
            Assert.Equal(1, host.RequestedOpenPreviews);
        });
    }
}
