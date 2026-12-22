using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static partial class Program
{
    private static void RegisterHoverScrollTests()
    {
        Test("媒体卡补读：离开事件尚未送达，返回时必须仍在封面图上", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            host.Clock = 500;
            host.FireDwellTimer();
            Assert.True(session.CanCommitPendingPreview());
            host.Cursor = (500, 500);
            Assert.False(session.CanCommitPendingPreview());
        });

        Test("媒体卡补读：移到标题区作废就绪，回到封面重新等半秒", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(isMouse: true);
            host.Clock = 500;
            host.FireDwellTimer();
            Assert.True(session.CanCommitPendingPreview());
            host.Cursor = (20, 130);
            session.OnPointerMoved(true, false);
            Assert.True(session.Hovered);
            Assert.False(session.IsDwellReady);
            host.Cursor = (20, 30);
            session.OnPointerMoved(true, false);
            Assert.True(host.DwellRunning);
            Assert.Equal(500L, host.DwellDelayMs);
        });

        Test("封面滚动悬停：滚过静止指针即落定，重复帧与补发事件不重画，移动1px才重新计时", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnSurfaceScrolled();
            Assert.True(host.LastVisualHovered && host.LastVisualSnap);
            session.OnSurfaceScrolled();
            for (var i = 0; i < 11; i++)
            {
                host.Clock += 100;
                session.OnPointerEntered(true);
                session.OnPointerMoved(true, false);
                session.OnDwellTimerElapsed();
            }
            Assert.True(session.Hovered);
            Assert.False(session.IsDwellPending || host.DwellRunning);
            Assert.Equal(0, host.DwellStarts);
            Assert.Equal(1, host.Visuals.Count);
            Assert.Equal(0, host.RequestedOpenPreviews);
            host.Cursor = (21, 30);
            session.OnPointerMoved(true, false);
            CompleteFreshDwell(host, session);
        });

        Test("封面滚动悬停：悬停中滚轮打断，迟到计时无效，下一帧在移动后重新上锁", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(true);
            Assert.True(host.LastVisualHovered && !host.LastVisualSnap && host.DwellRunning);
            host.Clock = 200;
            session.OnSurfaceScrolled();
            Assert.True(host.LastVisualHovered && host.LastVisualSnap);
            Assert.Equal(2, host.Visuals.Count);
            Assert.False(host.DwellRunning || session.IsDwellPending);
            host.Clock = 600;
            session.OnDwellTimerElapsed();
            Assert.Equal(0, host.RequestedOpenPreviews);
            host.Cursor = (26, 30);
            session.OnPointerMoved(true, false);
            Assert.True(host.DwellRunning);
            session.OnSurfaceScrolled();
            Assert.False(host.DwellRunning);
            host.Clock += 1000;
            session.OnPointerMoved(true, false);
            session.OnDwellTimerElapsed();
            Assert.True(session.Hovered && !session.IsDwellPending);
            Assert.Equal(0, host.RequestedOpenPreviews);
            host.Cursor = (26, 31);
            session.OnPointerMoved(true, false);
            CompleteFreshDwell(host, session);
        });

        foreach (var surface in new[] { "ScrollViewer", "整页 ScrollView", "嵌套货架", "嵌套页面" })
        {
            Test($"封面滚动悬停：{surface} 的 ViewChanged 经生产监听器取消静止，离树停止，再挂树恢复", () =>
            {
                var page = new ScrollView();
                var shelf = new ScrollView { TreeParent = page };
                var viewer = new ScrollViewer();
                var root = new Grid
                {
                    TreeParent = surface switch
                    {
                        "ScrollViewer" => viewer,
                        "整页 ScrollView" => page,
                        _ => shelf
                    }
                };
                Action scroll = surface switch
                {
                    "ScrollViewer" => viewer.RaiseViewChanged,
                    "嵌套货架" => shelf.RaiseViewChanged,
                    _ => page.RaiseViewChanged
                };
                Native.PointerAvailable = true;
                Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
                var visuals = new List<(bool Hovered, bool Snap)>();
                var gate = new HoverScrollGate();
                var host = new WinUiCoverHoverHost(root, supportsPreview: true, cover: new Grid { ActualHeight = 100 },
                    applyHoverVisual: (up, snap) => visuals.Add((up, snap)), canOpenPreview: () => true, scrollGate: gate);
                var session = host.Session;
                try
                {
                    session.OnPointerEntered(true);
                    Assert.True(session.IsDwellPending);
                    scroll();
                    Assert.Equal((true, true), visuals[^1]);
                    Assert.True(gate.IsBlocked);
                    Assert.False(session.IsDwellPending);
                    scroll();
                    session.OnPointerEntered(true);
                    session.OnPointerMoved(true, false);
                    Assert.Equal(2, visuals.Count);
                    Assert.False(session.IsDwellPending);
                    Native.PointerPosition = new NativePoint { X = 21, Y = 30 };
                    session.OnPointerMoved(true, false);
                    Assert.True(session.IsDwellPending);
                    session.OnPreviewOpened();
                    scroll();
                    Assert.False(session.IsPreviewOpen || session.IsDwellPending);
                    session.Detach();
                    gate.Reset();
                    scroll();
                    Assert.False(gate.IsBlocked);
                    session.Attach();
                    scroll();
                    Assert.True(gate.IsBlocked && session.Hovered);
                }
                finally { session.Detach(); }
            });
        }

        Test("封面滚动悬停：原地滚入、滚出、滚回均当帧切换遮罩，无需指针事件", () =>
        {
            var (host, session) = NewHoverSession();
            foreach (var y in new[] { 0, 200, 0 })
            {
                host.RootBounds = (0, y, 100, 150);
                host.CoverBounds = (0, y, 100, 100);
                session.OnSurfaceScrolled();
                Assert.Equal((y == 0, true), host.Visuals[^1]);
                Assert.False(host.DwellRunning);
            }
            Assert.Equal(3, host.Visuals.Count);
        });

        Test("封面滚动悬停：轻微抖动后补发离开与观察器兜底在180ms内瞬收，之后正常淡入淡出", () =>
        {
            foreach (var watch in new[] { false, true })
            {
                var (host, session) = NewHoverSession();
                session.OnSurfaceScrolled();
                host.Clock = watch ? 100 : 180;
                host.Cursor = (21, 31);
                if (watch) session.OnWatchLeave();
                else session.OnPointerExited(eventPositionInsideRoot: false);
                Assert.Equal((false, true), host.Visuals[^1]);
                Assert.Equal(2, host.Visuals.Count);
                host.Clock = 181;
                session.OnPointerEntered(true);
                Assert.Equal((true, false), host.Visuals[^1]);
                session.OnWatchLeave();
                Assert.Equal((false, false), host.Visuals[^1]);
            }
        });

        Test("封面悬停：触控与笔不计时，滚动后补发移动也不计时，普通鼠标进入立即显示操作层", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(false);
            session.OnPointerMoved(false, false);
            Assert.False(host.DwellRunning);
            session.OnSurfaceScrolled();
            host.Clock = 600;
            session.OnPointerMoved(true, false);
            Assert.False(host.DwellRunning);
            Assert.Equal(0, host.RequestedOpenPreviews);
            var (plain, mouse) = NewHoverSession();
            mouse.OnPointerEntered(true);
            Assert.True(plain.LastVisualHovered && !plain.LastVisualSnap);
            CompleteFreshDwell(plain, mouse);
        });

        Test("媒体卡触控：没有鼠标悬停时按压移出，松开前已恢复卡片尺寸", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(false);
            session.OnPointerPressed(true);
            Assert.True(session.IsPressed && !session.Hovered);
            session.OnPointerExited(false);
            Assert.False(session.IsPressed);
            Assert.Equal((false, false), host.Visuals.Single());
            session.OnPointerReleased();
            Assert.False(host.DwellRunning);
        });

        Test("媒体卡预览：指针进入面板后滚动直接关闭，取消宽限且不重复关闭", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(true);
            CompleteFreshDwell(host, session);
            session.OnPreviewOpened();
            host.Cursor = (500, 500);
            session.OnPointerExited(false);
            Assert.True(host.CloseGraceRunning);
            session.OnPreviewHoverChanged(true);
            session.OnSurfaceScrolled();
            Assert.False(session.IsPreviewOpen || host.CloseGraceRunning);
            session.OnCloseGraceTimerElapsed();
            Assert.True(host.RequestedClosePreviews.Single());
        });

        Test("媒体卡预览：计时到点丧失资格，恢复后移动可重新等半秒", () =>
        {
            var (host, session) = NewHoverSession();
            session.OnPointerEntered(true);
            host.PreviewAllowed = false;
            host.Clock += 500;
            host.FireDwellTimer();
            Assert.False(session.IsDwellReady);
            Assert.Equal(0, host.RequestedOpenPreviews);
            host.PreviewAllowed = true;
            session.OnPointerMoved(true, false);
            CompleteFreshDwell(host, session);
        });

        Test("封面生产宿主：静止与宽限各自复用单次计时器，回调只作用于当前会话", () =>
        {
            Native.PointerAvailable = true;
            Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
            var closed = new List<bool>();
            var host = new WinUiCoverHoverHost(new Grid(), supportsPreview: true, canOpenPreview: () => true,
                requestClosePreview: closed.Add, scrollGate: new HoverScrollGate());
            var session = host.Session;
            try
            {
                session.OnPointerEntered(true);
                var dwell = DispatcherQueue.LastCreated!;
                Assert.True(dwell.IsRunning && !dwell.IsRepeating && session.IsDwellPending);
                Native.PointerAvailable = false;
                dwell.Fire();
                Assert.False(dwell.IsRunning || session.IsDwellPending);
                Native.PointerAvailable = true;
                session.OnPointerMoved(true, false);
                Assert.True(dwell.IsRunning && dwell.Starts == 2);
                session.OnPreviewOpened();
                session.OnPointerExited(false);
                var grace = DispatcherQueue.LastCreated!;
                Assert.False(dwell.IsRunning || grace.IsRepeating);
                Assert.Equal(TimeSpan.FromMilliseconds(180), grace.Interval);
                session.OnPreviewHoverChanged(true);
                Assert.False(grace.IsRunning);
                session.OnPreviewHoverChanged(false);
                Assert.True(grace.IsRunning && grace.Starts == 2);
                grace.Fire();
                Assert.False(grace.IsRunning || session.IsPreviewOpen || closed.Single());
            }
            finally
            {
                session.Detach();
                Native.PointerAvailable = true;
                DispatcherQueue.LastCreated = null;
            }
        });

        Test("媒体卡观察器：探针直接进入只显示操作层，离开不残留，静止计时仍归会话", () =>
        {
            var host = new WinUiCoverHoverHost(new Grid(), supportsPreview: true, scrollGate: new HoverScrollGate());
            var session = host.Session;
            host.Watch.Enter();
            Assert.True(session.Hovered && !session.IsDwellPending);
            host.Watch.Leave();
            Assert.False(session.Hovered);
            Assert.True(session.Dwell.Observe(0, 0, 0) && session.Dwell.TryComplete(500));
            Assert.True(session.IsDwellReady);
            session.Detach();
        });

        foreach (var (index, (name, x, y, _)) in MediaButtons.Index())
        {
            Test($"媒体卡{name}：移入保留遮罩与按钮，重复进入一秒不弹，移回空白处重新等500ms", () =>
            {
                var (host, session, _, buttons) = MediaActions();
                session.OnPointerEntered(true);
                Assert.True(host.DwellRunning);
                host.Cursor = (x, y);
                session.OnPointerMoved(true, false);
                for (var i = 0; i < 10; i++)
                {
                    host.Clock += 100;
                    session.OnPointerEntered(true);
                    session.OnPointerMoved(true, false);
                    session.OnDwellTimerElapsed();
                }
                Assert.True(session.Hovered && host.LastVisualHovered);
                Assert.True(buttons.All(button => button.Visibility == Visibility.Visible));
                Assert.Equal(1, host.Visuals.Count);
                Assert.False(session.IsDwellPending || session.IsDwellReady || host.DwellRunning);
                Assert.Equal(0, host.RequestedOpenPreviews);
                host.Cursor = (20, 30);
                session.OnPointerMoved(true, false);
                CompleteFreshDwell(host, session);
            });

            Test($"媒体卡{name}：直接进入不计时，按钮或操作层收起、未加载不误拦", () =>
            {
                foreach (var state in new[] { "显示", "按钮收起", "操作层收起", "未加载" })
                {
                    var (host, session, layer, buttons) = MediaActions(state == "未加载");
                    if (state == "按钮收起") buttons[index].Visibility = Visibility.Collapsed;
                    if (state == "操作层收起") layer.Visibility = Visibility.Collapsed;
                    host.Cursor = (x, y);
                    session.OnPointerEntered(true);
                    Assert.True(host.LastVisualHovered);
                    if (state == "显示")
                    {
                        Assert.False(host.DwellRunning || session.IsDwellPending);
                        host.Clock = 1000;
                        session.OnPointerMoved(true, false);
                        Assert.Equal(0, host.RequestedOpenPreviews);
                    }
                    else CompleteFreshDwell(host, session);
                }
            });

            Test($"媒体卡{name}：500ms到点前移入且移动事件未送达，按物理坐标取消", () =>
            {
                var (host, session, _, _) = MediaActions();
                session.OnPointerEntered(true);
                host.Cursor = (x, y);
                host.Clock = 500;
                host.FireDwellTimer();
                Assert.False(host.DwellRunning || session.IsDwellReady);
                Assert.True(host.LastVisualHovered);
                Assert.Equal(0, host.RequestedOpenPreviews);
            });

            TestAsync($"媒体卡补读：移到{name}按钮，有无移动事件都不能打开", async () =>
            {
                foreach (var moved in new[] { true, false })
                {
                    var (host, session, _, _) = MediaActions();
                    var (reply, commit) = PendingDetails(host, session);
                    host.Cursor = (x, y);
                    if (moved) session.OnPointerMoved(true, false);
                    reply.SetResult();
                    Assert.False(await commit);
                    Assert.True(host.LastVisualHovered && !host.DwellRunning);
                    Assert.False(session.IsDwellReady);
                    host.Cursor = (20, 30);
                    session.OnPointerMoved(true, false);
                    CompleteFreshDwell(host, session);
                }
            });
        }

        foreach (var reason in new[] { "正常", "离开", "按压后松开", "点击动作", "滚动", "其他浮层", "资格改变", "换卡", "真离树", "删除离场" })
        {
            TestAsync($"媒体卡补读：{reason}后返回时重新核对打开条件", async () =>
            {
                var (host, session) = NewHoverSession();
                var (reply, commit) = PendingDetails(host, session);
                switch (reason)
                {
                    case "离开": host.Cursor = (500, 500); session.OnPointerExited(false); break;
                    case "按压后松开": session.OnPointerPressed(true); session.OnPointerReleased(); break;
                    case "点击动作": session.SuppressAndClosePreview(); break;
                    case "滚动": session.OnSurfaceScrolled(); break;
                    case "其他浮层": host.AnotherPopupOpen = true; break;
                    case "资格改变": host.PreviewAllowed = false; break;
                    case "换卡": session.ResetForCardChange(); break;
                    case "真离树": host.Live = false; session.Detach(); break;
                    case "删除离场": session.Detach(); session.OnPointerEntered(true); break;
                }
                reply.SetResult();
                Assert.Equal(reason == "正常", await commit);
                if (reason is "其他浮层" or "资格改变")
                {
                    host.AnotherPopupOpen = false;
                    host.PreviewAllowed = true;
                    session.OnPointerMoved(true, false);
                    CompleteFreshDwell(host, session);
                }
                if (reason == "删除离场")
                {
                    Assert.False(session.Hovered || host.DwellRunning || host.CloseGraceRunning);
                    session.Attach();
                    session.OnPointerEntered(true);
                    Assert.True(host.DwellRunning);
                }
            });
        }

        TestAsync("媒体卡补读：离开再回到同一张卡，旧响应不能借用新一轮就绪", async () =>
        {
            var (host, session) = NewHoverSession();
            var (first, oldCommit) = PendingDetails(host, session);
            host.Cursor = (500, 500);
            session.OnPointerExited(false);
            host.Cursor = (20, 30);
            var (second, newCommit) = PendingDetails(host, session);
            first.SetResult();
            Assert.False(await oldCommit);
            second.SetResult();
            Assert.True(await newCommit);
        });
    }

    // 人工控制资料响应顺序，故意让已取消的请求也返回，验证最终提交时会话仍能拒绝它。
    private static (TaskCompletionSource Reply, Task<bool> Commit) PendingDetails(MemoryCoverHoverHost host, CoverHoverSession session)
    {
        var previous = host.RequestedOpenPreviews;
        session.OnPointerEntered(true);
        host.Clock += 500;
        host.FireDwellTimer();
        Assert.Equal(previous + 1, host.RequestedOpenPreviews);
        var read = session.BeginPreviewRead();
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return (reply, CommitAsync());

        async Task<bool> CommitAsync()
        {
            await reply.Task;
            return session.TryCompletePreviewRead(read);
        }
    }

    private static readonly (string Name, int X, int Y, int Size)[] MediaButtons =
        [("播放", 80, 120, 48), ("已看", 65, 211, 32), ("收藏", 100, 211, 32), ("更多", 135, 211, 32)];

    private static (MemoryCoverHoverHost Host, CoverHoverSession Session, Grid Layer, Button[] Buttons) MediaActions(bool unloaded = false)
    {
        var host = new MemoryCoverHoverHost
        {
            RootBounds = (0, 0, 160, 280),
            CoverBounds = (0, 0, 160, 240),
            Cursor = (20, 30)
        };
        var layer = new Grid();
        var buttons = MediaButtons.Select(slot => At(slot.X, slot.Y, slot.Size)).ToArray();
        host.ActionHit = () =>
        {
            Native.PointerAvailable = true;
            Native.PointerPosition = new NativePoint { X = host.Cursor.X, Y = host.Cursor.Y };
            return WinUiCoverHoverHost.IsOverVisibleAction(unloaded ? null : layer, buttons);
        };
        return (host, host.CreateSession(), layer, buttons);

        static Button At(int x, int y, int size) => new()
        {
            Origin = new Windows.Foundation.Point(x - size / 2, y - size / 2),
            ActualWidth = size,
            ActualHeight = size
        };
    }
}
