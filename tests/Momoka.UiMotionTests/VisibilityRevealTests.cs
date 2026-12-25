using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 绑定的 Visibility 面板入场：只响应收起上屏后再次显示的那一次，同一轮里收起又显示不补入场；
/// 收起上屏即复位，关动画、离树和别的 RenderTransform 都不抢元素自己的状态。
/// </summary>
internal static class VisibilityRevealTests
{
    internal static void Register()
    {
        Test("操作提示只推图文，命中框固定，中断后重用按钮不再动旧内容", () =>
        {
            Reset();
            var row = new FrameworkElement();
            var button = new Microsoft.UI.Xaml.Controls.Button { Content = row, Visibility = Visibility.Collapsed };
            VisibilityReveal.SetIsEnabled(button, true);
            VisibilityReveal.SetContentOffset(button, -6);
            button.Visibility = Visibility.Visible;
            var first = (TranslateTransform)row.RenderTransform!;
            Assert.Null(button.RenderTransform);
            Assert.Equal(-6d, first.X);
            Assert.Equal(0d, first.Y);
            Storyboard.Advance(55);
            Assert.True(first.X is > -6 and < 0 && button.Opacity is > 0.66 and < 1);
            HomeMotion.ApplyPreference(false);
            Assert.Equal(0d, first.X);
            Assert.Equal(1d, button.Opacity);
            Hide(button);
            HomeMotion.ApplyPreference(true);
            var next = new FrameworkElement();
            button.Content = next;
            button.Visibility = Visibility.Visible;
            var second = (TranslateTransform)next.RenderTransform!;
            Assert.Equal(-6d, second.X);
            Assert.Equal(0d, first.X);
            Hide(button);
            Assert.Equal(0d, second.X);
            Assert.Equal(1d, button.Opacity);
            Assert.Null(button.RenderTransform);
            Assert.Equal(0, Storyboard.Count);
        });

        Test("面板首次可见不播，收起再显示从下方淡入", () =>
        {
            Reset();
            var element = new FrameworkElement();
            VisibilityReveal.SetIsEnabled(element, true);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0, Storyboard.Count);

            Hide(element);
            Assert.Equal(1d, element.Opacity);

            element.Visibility = Visibility.Visible;
            Assert.Equal(1, Storyboard.Count);
            Assert.Equal(VisibilityReveal.EnterOpacity, element.Opacity);
            var drift = (TranslateTransform)element.RenderTransform!;
            Assert.Equal(VisibilityReveal.EnterOffset, drift.Y);

            Storyboard.Advance(VisibilityReveal.EnterMilliseconds / 2);
            Assert.True(element.Opacity > 0 && element.Opacity < 1, $"中途不透明度 {element.Opacity}");
            Assert.True(drift.Y > 0 && drift.Y < VisibilityReveal.EnterOffset);

            Storyboard.Advance(VisibilityReveal.EnterMilliseconds);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0d, drift.Y);
            Assert.Equal(0, Storyboard.Count);
        });

        Test("第一次上树前从隐藏变为显示只写终值，下一次展开照常入场", () =>
        {
            Reset();
            var element = new FrameworkElement { IsLoaded = false, Visibility = Visibility.Collapsed };
            VisibilityReveal.SetIsEnabled(element, true);
            element.Visibility = Visibility.Visible;
            element.RaiseLoaded();
            var count = Storyboard.Count;
            Storyboard.Advance(300);
            Assert.Equal(0, count);
            Assert.Equal(1d, element.Opacity);
            Hide(element);
            element.Visibility = Visibility.Visible;
            Assert.NotNull(VisibilityReveal.CurrentBoard(element));
            Storyboard.Advance(300);
        });

        foreach (var childFirst in new[] { false, true })
            Test("同层次表单换步只播外层，随后单独出现的提示仍能入场，子面板先显示=" + childFirst, () =>
            {
                Reset();
                var step = new FrameworkElement { Visibility = Visibility.Collapsed };
                var holder = new FrameworkElement();
                var panel = new FrameworkElement { Visibility = Visibility.Collapsed };
                step.AddVisualChild(holder);
                holder.AddVisualChild(panel);
                VisibilityReveal.SetIsEnabled(step, true);
                VisibilityReveal.SetStepOffset(step, 12);
                VisibilityReveal.SetIsEnabled(panel, true);
                if (childFirst) panel.Visibility = Visibility.Visible;
                step.Visibility = Visibility.Visible;
                if (!childFirst) panel.Visibility = Visibility.Visible;
                var count = Storyboard.Count;
                var outer = VisibilityReveal.CurrentBoard(step);
                var inner = VisibilityReveal.CurrentBoard(panel);
                var opacity = panel.Opacity;
                Storyboard.Advance(220);
                Assert.Equal(1, count);
                Assert.NotNull(outer);
                Assert.Null(inner);
                Assert.Equal(1d, opacity);
                Hide(panel);
                panel.Visibility = Visibility.Visible;
                Assert.Equal(VisibilityReveal.EnterOpacity, panel.Opacity);
                Storyboard.Advance(180);
                Assert.Equal(1d, panel.Opacity);
            });

        Test("表单步骤按前进返回方向入场，当前输入清晰，关闭后不残留偏移", () =>
        {
            Reset();
            var element = new FrameworkElement();
            VisibilityReveal.SetIsEnabled(element, true);
            foreach (var distance in new[] { 12d, -12d, 0d })
            {
                Hide(element);
                VisibilityReveal.SetStepOffset(element, distance);
                element.Visibility = Visibility.Visible;
                var drift = (TranslateTransform)element.RenderTransform!;
                Assert.Equal(distance, drift.X);
                Assert.Equal(distance == 0 ? VisibilityReveal.EnterOffset : 0d, drift.Y);
                Assert.True(element.Opacity is >= 0.5 and < 1);
                Storyboard.Advance(64);
                Assert.True(element.Opacity is > VisibilityReveal.EnterOpacity and < 1);
                HomeMotion.ApplyPreference(false);
                Assert.Equal(1d, element.Opacity);
                Assert.Equal((0d, 0d), (drift.X, drift.Y));
                Assert.Equal(0, Storyboard.Count);
                HomeMotion.ApplyPreference(true);
            }
        });

        Test("显式提供的单位矩阵和非单位矩阵都不被入场替换", () =>
        {
            Reset();
            foreach (var identity in new[] { true, false })
            {
                var custom = new MatrixTransform { Matrix = new(identity) };
                var element = new FrameworkElement { RenderTransform = custom };
                Assert.Null(HomeMotion.DriftFor(element));
                Assert.True(ReferenceEquals(custom, element.RenderTransform));
            }
        });

        Test("面板收起上屏后打断入场并复位", () =>
        {
            Reset();
            var element = new FrameworkElement();
            VisibilityReveal.SetIsEnabled(element, true);
            Hide(element);
            element.Visibility = Visibility.Visible;
            Storyboard.Advance(40);
            Assert.True(element.Opacity is > 0 and < 1);

            Hide(element);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0d, ((TranslateTransform)element.RenderTransform!).Y);
            Assert.Equal(0, Storyboard.Count);
        });

        Test("同一轮里收起又显示不补入场", () =>
        {
            Reset();
            var element = new FrameworkElement();
            VisibilityReveal.SetIsEnabled(element, true);

            // 视图模型先清空再填回同一排：两次通知落在同一轮，屏上从没少过这块。
            element.Visibility = Visibility.Collapsed;
            element.Visibility = Visibility.Visible;
            element.Visibility = Visibility.Collapsed;
            element.Visibility = Visibility.Visible;
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(1, element.DispatcherQueue.PendingCount);
            element.DispatcherQueue.Drain();
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0, Storyboard.Count);

            // 真收起过一轮，下一次显示照常从下方淡入。
            Hide(element);
            element.Visibility = Visibility.Visible;
            Assert.Equal(1, Storyboard.Count);
            Assert.Equal(VisibilityReveal.EnterOpacity, element.Opacity);
            Storyboard.Advance(VisibilityReveal.EnterMilliseconds);
            Assert.Equal(1d, element.Opacity);
        });

        Test("入场途中同一轮收起又显示，入场接着播完", () =>
        {
            Reset();
            var element = new FrameworkElement();
            VisibilityReveal.SetIsEnabled(element, true);
            Hide(element);
            element.Visibility = Visibility.Visible;
            Storyboard.Advance(40);
            var opacity = element.Opacity;
            var drift = (TranslateTransform)element.RenderTransform!;
            var y = drift.Y;
            Assert.True(opacity is > 0 and < 1, $"中途不透明度 {opacity}");

            element.Visibility = Visibility.Collapsed;
            element.Visibility = Visibility.Visible;
            element.DispatcherQueue.Drain();
            Assert.Equal(opacity, element.Opacity);
            Assert.Equal(y, drift.Y);
            Assert.Equal(1, Storyboard.Count);

            Storyboard.Advance(VisibilityReveal.EnterMilliseconds);
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0d, drift.Y);
            Assert.Equal(0, Storyboard.Count);
        });

        Test("排不进下一轮时收起立即复位，下一次显示照常淡入", () =>
        {
            Reset();
            var element = new FrameworkElement();
            element.DispatcherQueue.RejectEnqueue = true;
            VisibilityReveal.SetIsEnabled(element, true);

            element.Visibility = Visibility.Collapsed;
            element.Visibility = Visibility.Visible;
            Assert.Equal(1, Storyboard.Count);
            Storyboard.Advance(40);
            Assert.True(element.Opacity is > 0 and < 1);

            element.Visibility = Visibility.Collapsed;
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0d, ((TranslateTransform)element.RenderTransform!).Y);
            Assert.Equal(0, Storyboard.Count);
        });

        Test("动画关闭时面板直接显示，不创建时钟", () =>
        {
            Reset();
            var element = new FrameworkElement();
            VisibilityReveal.SetIsEnabled(element, true);
            HomeMotion.ApplyPreference(false);

            Hide(element);
            element.Visibility = Visibility.Visible;
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0, Storyboard.Count);
        });

        Test("元素没有 XamlRoot 时直接落定", () =>
        {
            Reset();
            var element = new FrameworkElement { XamlRoot = null };
            VisibilityReveal.SetIsEnabled(element, true);

            Hide(element);
            element.Visibility = Visibility.Visible;
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0, Storyboard.Count);
        });

        Test("面板自己的 RenderTransform 不被换成位移", () =>
        {
            Reset();
            var scale = new ScaleTransform();
            var element = new FrameworkElement { RenderTransform = scale };
            VisibilityReveal.SetIsEnabled(element, true);

            Hide(element);
            element.Visibility = Visibility.Visible;
            Assert.True(ReferenceEquals(scale, element.RenderTransform));
            Assert.Equal(VisibilityReveal.EnterOpacity, element.Opacity);
            Storyboard.Advance(VisibilityReveal.EnterMilliseconds);
            Assert.Equal(1d, element.Opacity);
        });

        Test("入场途中撤销附加属性须还原终值并释放时钟和离树订阅", () =>
        {
            Reset();
            var element = new FrameworkElement();
            for (var i = 0; i < 3; i++)
            {
                VisibilityReveal.SetIsEnabled(element, true);
                Hide(element);
                element.Visibility = Visibility.Visible;
                Storyboard.Advance(35);
                Assert.True(element.Opacity is > 0 and < 1);
                element.Visibility = Visibility.Collapsed;
                VisibilityReveal.SetIsEnabled(element, false);
                element.DispatcherQueue.Drain();
                Assert.Equal(1d, element.Opacity);
                Assert.Equal(0d, ((TranslateTransform)element.RenderTransform!).Y);
                Assert.Equal(0, element.UnloadedSubscriptionCount);
                Assert.Equal(0, element.PropertySubscriptionCount);
                Assert.Equal(0, Storyboard.Count);
            }
        });

        Test("关掉附加属性后不再订阅可见性", () =>
        {
            Reset();
            var element = new FrameworkElement();
            VisibilityReveal.SetIsEnabled(element, true);
            Assert.Equal(1, element.PropertySubscriptionCount);
            VisibilityReveal.SetIsEnabled(element, false);
            Assert.Equal(0, element.PropertySubscriptionCount);

            Hide(element);
            element.Visibility = Visibility.Visible;
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0, Storyboard.Count);
        });

        Test("系统动画关闭时面板不再淡入", () =>
        {
            Reset();
            var element = new FrameworkElement();
            VisibilityReveal.SetIsEnabled(element, true);
            UISettings.SetAnimationsEnabled(false);

            Hide(element);
            element.Visibility = Visibility.Visible;
            Assert.Equal(1d, element.Opacity);
            Assert.Equal(0, Storyboard.Count);
        });
    }

    private static void Reset()
    {
        // 前一项断言失败时可能留着没播完的入场：先把时钟走完，让它退掉系统动画订阅，不连累后面各项。
        Storyboard.Advance(1000);
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(true);
    }

    /// <summary>收起并让这一轮结束：收起已经上屏，下一次显示才算重新出现。</summary>
    private static void Hide(FrameworkElement element)
    {
        element.Visibility = Visibility.Collapsed;
        element.DispatcherQueue.Drain();
    }
}
