using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class FocusWatchTests
{
    internal static void Register()
    {
        Test("视图切换：只在面板内同步换模板时拒绝容器的程序化焦点", () =>
        {
            var wall = new ItemsView();
            var row = new ItemContainer();
            var calls = 0;
            foreach (var visible in new[] { false, true })
            {
                LibraryViewFocus.Apply(wall, visible, () =>
                {
                    calls++;
                    Assert.Equal(visible ? 1 : 0, wall.FocusHandlers);
                    Assert.Equal(visible, wall.FocusCanceled(row, FocusState.Programmatic));
                    Assert.False(wall.FocusCanceled(row, FocusState.Keyboard));
                    Assert.False(wall.FocusCanceled(row, FocusState.Pointer));
                    Assert.False(wall.FocusCanceled(new Button(), FocusState.Programmatic));
                });
                Assert.Equal(0, wall.FocusHandlers);
                Assert.False(wall.FocusCanceled(row, FocusState.Programmatic));
            }
            Assert.Equal(2, calls);
        });

        Test("视图切换：应用模板失败原样抛出，随后卡片仍可接收焦点", () =>
        {
            var wall = new ItemsView();
            var error = new InvalidOperationException("匿名模板");
            InvalidOperationException? caught = null;
            try
            {
                LibraryViewFocus.Apply(wall, true, () =>
                {
                    Assert.Equal(1, wall.FocusHandlers);
                    throw error;
                });
            }
            catch (InvalidOperationException e) { caught = e; }
            Assert.True(ReferenceEquals(error, caught));
            Assert.Equal(0, wall.FocusHandlers);
            Assert.False(wall.FocusCanceled(new ItemContainer(), FocusState.Programmatic));
        });

        foreach (var poster in new[] { true, false })
            foreach (var button in new[] { true, false })
            {
                Test($"焦点宿主：{(poster ? "海报" : "剧集行")}越过自身并订阅{(button ? "按钮" : "项目容器")}", () =>
                {
                    var card = poster ? (UserControl)new PosterCard() : new EpisodeRow();
                    var host = button ? (Control)new Button() : new ItemContainer();
                    var outer = new ItemsView();
                    host.TreeParent = outer;
                    card.TreeParent = new FrameworkElement { TreeParent = host };
                    var inside = new FrameworkElement { TreeParent = new FrameworkElement { TreeParent = card } };
                    var changes = new List<bool>();
                    var watch = new FocusWatch(inside, changes.Add);

                    watch.Attach();
                    watch.Attach();
                    Assert.True(watch.Probe());
                    Assert.True(ReferenceEquals(host, watch.HostControl), "挂载后 HostControl 应指向当前宿主容器");
                    Assert.Equal(1, host.GotHandlers, "重复 Attach 不重复订阅");
                    Assert.Equal(0, card.GotHandlers, "不能接在 UserControl 自身");
                    Assert.Equal(0, outer.GotHandlers, "不能接在整张列表");
                    Assert.True(changes.SequenceEqual([false]));

                    host.RaiseGotFocus();
                    Assert.True(changes.Last(), "真实宿主事件必须到达 paint");
                    host.RaiseLostFocus();
                    Assert.False(changes.Last());
                    watch.Detach();
                    Assert.True(watch.HostControl is null, "释放后 HostControl 必须清空");
                    Assert.Equal(0, host.GotHandlers);
                    Assert.Equal(0, host.LostHandlers);
                    var detachedCount = changes.Count;
                    host.RaiseGotFocus();
                    Assert.Equal(detachedCount, changes.Count, "释放后旧容器不能改变卡片状态");

                    var replacement = new Button { FocusState = FocusState.Keyboard };
                    card.TreeParent = replacement;
                    watch.Attach();
                    Assert.True(ReferenceEquals(replacement, watch.HostControl), "重新挂接后 HostControl 应指向新宿主容器");
                    Assert.True(changes.Last(), "重新挂接应读取新容器当前焦点");
                    Assert.Equal(1, replacement.GotHandlers);
                    Assert.Equal(0, host.GotHandlers);
                    card.TreeParent = host;
                    Assert.False(watch.Probe(), "宿主已移走时不能仅凭非空宣称焦点接线有效");
                    watch.Detach();
                });
            }

        Test("回收时不重复 Loaded 也能更换焦点宿主，不再响应上一格", () =>
        {
            var old = new ItemContainer();
            var next = new Button { FocusState = FocusState.Keyboard };
            var poster = new PosterCard { TreeParent = old };
            var changes = new List<bool>();
            var watch = new FocusWatch(poster, changes.Add);
            watch.Attach();
            var posted = old.LateLostFocus();
            poster.TreeParent = next;
            watch.Attach();
            Assert.Equal(0, old.GotHandlers);
            Assert.Equal(1, next.GotHandlers);
            Assert.True(watch.Probe() && changes.Last());
            old.RaiseLostFocus();
            posted();
            Assert.True(changes.Last());
            watch.Detach();
        });

        Test("移除期间只有当前卡片能恢复命中，原本禁用的容器和键盘焦点保持不变", () =>
        {
            var host = new Button { FocusState = FocusState.Keyboard };
            var row = new EpisodeRow { TreeParent = host };
            var watch = new FocusWatch(row, _ => { });
            watch.Attach();
            var older = watch.HoldForRemoval();
            var newer = watch.HoldForRemoval();
            older.Dispose();
            Assert.False(host.IsHitTestVisible);
            Assert.True(watch.IsRemoving);
            Assert.Equal(FocusState.Keyboard, host.FocusState);
            watch.Detach();
            Assert.True(host.IsHitTestVisible);
            Assert.False(watch.IsRemoving);
            host.IsHitTestVisible = false;
            watch.Attach();
            using (watch.HoldForRemoval())
            {
                newer.Dispose();
                Assert.True(watch.IsRemoving);
                Assert.False(host.IsHitTestVisible);
            }
            Assert.False(host.IsHitTestVisible);
            Assert.False(watch.IsRemoving);
        });

        Test("续播刷新先取消时，等待删除的旧请求仍持有宿主，重入释放无副作用", () =>
        {
            var host = new ItemContainer { FocusState = FocusState.Keyboard };
            var watch = new FocusWatch(new EpisodeRow { TreeParent = host }, _ => { });
            watch.Attach();
            var first = watch.HoldForRemoval();
            var joining = watch.HoldForRemoval();
            joining.Dispose();
            joining.Dispose();
            Assert.False(host.IsHitTestVisible);
            Assert.True(watch.IsRemoving);
            first.Dispose();
            Assert.True(host.IsHitTestVisible);
            Assert.False(watch.IsRemoving);
            Assert.Equal(FocusState.Keyboard, host.FocusState);
        });

        Test("共享离场一次完成，换卡强制结清，迟到回调和取消不释放下一项", () =>
        {
            var host = new Button();
            var watch = new FocusWatch(new PosterCard { TreeParent = host }, _ => { });
            watch.Attach();
            var resets = 0;
            using var first = watch.HoldForRemoval(() => resets++);
            using var second = watch.HoldForRemoval(() => throw new InvalidOperationException());
            Assert.True(first.First && !second.First);
            Assert.True(ReferenceEquals(first.Completion, second.Completion));
            first.Dispose();
            Assert.False(second.Completion.IsCompleted);
            watch.CancelRemoval();
            Assert.True(second.Completion.IsCompletedSuccessfully && host.IsHitTestVisible);
            Assert.Equal(1, resets);
            using var next = watch.HoldForRemoval(() => resets++);
            second.Land();
            second.Dispose();
            Assert.True(next.First && !next.Completion.IsCompleted && !host.IsHitTestVisible);
            next.Land();
            Assert.True(next.Completion.IsCompletedSuccessfully && !host.IsHitTestVisible);
            next.Dispose();
            Assert.True(host.IsHitTestVisible);
            Assert.Equal(2, resets);
        });

        Test("离场收尾被平台拒绝也要释放等待与命中", () =>
        {
            var host = new Button();
            var watch = new FocusWatch(new PosterCard { TreeParent = host }, _ => { });
            watch.Attach();
            var pending = watch.HoldForRemoval(() => throw new InvalidOperationException("关闭中"));
            try { pending.Dispose(); }
            catch (InvalidOperationException error) when (error.Message == "关闭中") { }
            Assert.True(pending.Completion.IsCompletedSuccessfully && host.IsHitTestVisible && !watch.IsRemoving);
        });

        Test("焦点宿主：没有单项容器时不借用列表或滚动器的焦点", () =>
        {
            foreach (var boundary in new Control[] { new ItemsView(), new ScrollView(), new UserControl() })
            {
                var unrelatedButton = new Button();
                boundary.TreeParent = unrelatedButton;
                var card = new PosterCard { TreeParent = boundary };
                var inside = new FrameworkElement { TreeParent = card };
                var changes = new List<bool>();
                var watch = new FocusWatch(inside, changes.Add);
                watch.Attach();
                Assert.False(watch.Probe());
                Assert.Equal(0, card.GotHandlers);
                Assert.Equal(0, boundary.GotHandlers);
                Assert.Equal(0, unrelatedButton.GotHandlers, "不能穿过集合边界误认外层按钮");
                boundary.RaiseGotFocus();
                Assert.Equal(0, changes.Count);
            }
        });

        Test("焦点宿主：未进入卡片或未入树时不误认任意按钮", () =>
        {
            var button = new Button();
            var watch = new FocusWatch(new FrameworkElement { TreeParent = button }, _ =>
                throw new AssertionException("无卡片边界不应订阅或绘制"));
            watch.Attach();
            Assert.False(watch.Probe());
            Assert.Equal(0, button.GotHandlers);
        });
    }
}
