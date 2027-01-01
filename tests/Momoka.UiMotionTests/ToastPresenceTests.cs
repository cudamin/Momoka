using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 外壳顶部提示条的进出与停留（2026-12-01）：原样链接 <c>ToastPresence.cs</c> 与 <c>SurfaceMotion.cs</c>。
/// 关闭动作按 InfoBar 的实际顺序模拟：程序把 IsOpen 设假时同步报 Closed（microsoft-ui-xaml
/// 8463f45162149de0ec3ad7df752596893fe3e13e，controls/dev/InfoBar/InfoBar.cpp 的 RaiseClosingEvent）。
/// </summary>
internal static class ToastPresenceTests
{
    internal static void Register()
    {
        foreach (var animate in new[] { true, false })
            Test($"速查在提示计时到点时立即恢复退出键，重开和关闭各通知一次，动画={animate}", () => With(fixture =>
            {
                HomeMotion.ApplyPreference(animate);
                var shown = new List<bool>();
                var presence = fixture.Presence;
                presence.ShownChanged += () => shown.Add(presence.IsShown);
                presence.Show();
                presence.Show();
                Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
                fixture.Timer.Fire();
                Assert.True(shown.SequenceEqual([true, false]));
                presence.Show();
                presence.HideDuplicate();
                presence.Show();
                presence.Closed();
                Storyboard.Advance(SurfaceMotion.ExitMilliseconds);
                Assert.True(shown.SequenceEqual([true, false, true, false, true, false]));
            }));
        Test("新提示从上方淡入；到点先往上淡出，落定后才关上", () => With(fixture =>
        {
            Assert.False(fixture.Presence.IsShown);
            fixture.Presence.Show();
            Assert.True(fixture.Presence.IsShown, "进场开始就应接受关闭操作");
            Assert.Equal(0d, fixture.Toast.Opacity);
            Assert.Equal(-SurfaceMotion.EnterOffset, Drift(fixture.Toast).Y);
            Assert.True(fixture.Timer.IsEnabled);
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.Equal(1d, fixture.Toast.Opacity);
            Assert.Equal(0d, Drift(fixture.Toast).Y);

            fixture.Timer.Fire();
            Assert.False(fixture.Presence.IsShown, "计时结束应立即交还快捷键");
            Assert.False(fixture.Timer.IsEnabled);
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds / 2);
            Assert.True(fixture.Toast.Opacity > 0 && fixture.Toast.Opacity < 1, $"淡出中途 {fixture.Toast.Opacity}");
            Assert.True(Drift(fixture.Toast).Y < 0, $"退场往上 {Drift(fixture.Toast).Y}");
            Assert.Equal(0, fixture.Closes);
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds);
            Assert.Equal(1, fixture.Closes);
        }));
        foreach (var reopen in new[] { false, true })
            Test($"换精简档时先行回调反向提示条，第一帧就归零位移且只淡变，重开={reopen}", () => With(fixture =>
            {
                if (reopen)
                {
                    fixture.Presence.Show();
                    Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
                }
                // 先注册的画面会先收到换档通知，并在落定时同步触发提示条反向。
                var panel = new StoreTrailerPresence(new FrameworkElement());
                panel.Reveal(() =>
                {
                    if (reopen) fixture.Presence.Show();
                    else fixture.Presence.Hide();
                });
                if (reopen) fixture.Presence.Hide();
                else fixture.Presence.Show();
                Storyboard.Advance(60);
                var midpoint = fixture.Toast.Opacity;
                var drift = Drift(fixture.Toast);
                drift.X = 27;
                Assert.True(midpoint is > 0 and < 1 && drift.Y < 0);
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, false);
                Assert.Equal(midpoint, fixture.Toast.Opacity);
                Assert.Equal(0d, drift.Y);
                Assert.Equal(27d, drift.X);
                Assert.Equal("Opacity", Storyboard.Active.Single().Children.Single().Property);
                Storyboard.Advance(HomeMotion.ShortFadeMilliseconds / 2);
                Assert.True(reopen ? fixture.Toast.Opacity > midpoint : fixture.Toast.Opacity < midpoint);
                Assert.Equal(0d, drift.Y);
                Assert.Equal(0, fixture.Closes);
                Storyboard.Advance(HomeMotion.ShortFadeMilliseconds);
                Assert.Equal(reopen, fixture.Presence.IsShown);
                Assert.Equal(reopen ? 0 : 1, fixture.Closes);
                Assert.Equal(27d, drift.X);
                Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
                Assert.Equal(0, Storyboard.Count);
            }));
        Test("显示中再来一条：不重播进场，倒计时重新给满", () => With(fixture =>
        {
            fixture.Presence.Show();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            fixture.Presence.Show();
            Assert.False(fixture.Toast.Opacity < 1, "已显示的提示不能闪回透明");
            Assert.True(fixture.Timer.IsEnabled);
            Assert.Equal(2, fixture.Timer.Starts);
        }));
        Test("淡出途中来了新提示：从当前一帧接回，旧的落定不会把新提示关掉", () => With(fixture =>
        {
            fixture.Presence.Show();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            fixture.Timer.Fire();
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds / 2);
            var faded = fixture.Toast.Opacity;
            Assert.False(fixture.Presence.IsShown);
            fixture.Presence.Show();
            Assert.True(fixture.Presence.IsShown, "淡出被打断时新提示应立即接管关闭键");
            Assert.True(fixture.Toast.Opacity >= faded - 0.001, "接回不能跳回全透明");
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds + SurfaceMotion.EnterMilliseconds);
            Assert.Equal(0, fixture.Closes);
            Assert.Equal(1d, fixture.Toast.Opacity);
            Assert.Equal(0d, Drift(fixture.Toast).Y);
            Assert.True(fixture.Timer.IsEnabled);
        }));
        foreach (var exiting in new[] { false, true })
            Test($"详情提示去重：在{(exiting ? "退场" : "进场")}中途立即关闭一次，旧回调不误关新提示", () => With(fixture =>
            {
                fixture.Presence.Show();
                Storyboard.Advance(SurfaceMotion.EnterMilliseconds / 2);
                if (exiting)
                {
                    Assert.True(fixture.Presence.Hide());
                    Storyboard.Advance(SurfaceMotion.ExitMilliseconds / 2);
                }
                else Assert.True(fixture.Timer.IsEnabled);
                fixture.Presence.Hover(true);
                fixture.Presence.Focus(true);
                fixture.Presence.HideDuplicate();
                Assert.Equal(1, fixture.Closes);
                Assert.False(fixture.Presence.IsShown);
                Assert.False(fixture.Presence.IsHeld);
                Assert.False(fixture.Timer.IsEnabled);
                fixture.Presence.Show();
                Storyboard.Advance(SurfaceMotion.EnterMilliseconds + SurfaceMotion.ExitMilliseconds);
                Assert.Equal(1, fixture.Closes);
                Assert.True(fixture.Timer.IsEnabled && fixture.Presence.IsShown);
                Assert.Equal(1d, fixture.Toast.Opacity);
            }));
        Test("点关闭钮：退场在播时报真（由调用方取消立刻关），落定后才关上", () => With(fixture =>
        {
            fixture.Presence.Show();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.True(fixture.Presence.Hide());
            Assert.False(fixture.Presence.IsShown, "主动关闭后不能等淡出结束才交还快捷键");
            Assert.Equal(0, fixture.Closes);
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds);
            Assert.Equal(1, fixture.Closes);
            Assert.False(fixture.Presence.IsShown);
        }));
        foreach (var system in new[] { false, true })
            Test($"关掉{(system ? "系统" : "应用")}动画：直接显示，到点当场关上且报假", () => With(fixture =>
            {
                if (system) UISettings.SetAnimationsEnabled(false);
                else HomeMotion.ApplyPreference(false);
                fixture.Presence.Show();
                Assert.True(fixture.Presence.IsShown);
                Assert.Equal(1d, fixture.Toast.Opacity);
                Assert.True(fixture.Timer.IsEnabled);
                Assert.False(fixture.Presence.Hide());
                Assert.False(fixture.Presence.IsShown);
                Assert.Equal(1, fixture.Closes);
                Assert.Equal(1d, fixture.Toast.Opacity);
            }));
        Test("指针停在提示上不倒计时，移开后重新给满一整段", () => With(fixture =>
        {
            fixture.Presence.Show();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            fixture.Presence.Hover(true);
            Assert.False(fixture.Timer.IsEnabled);
            fixture.Timer.Fire();
            Assert.Equal(0, fixture.Closes);
            var starts = fixture.Timer.Starts;
            fixture.Presence.Hover(false);
            Assert.True(fixture.Timer.IsEnabled);
            Assert.Equal(starts + 1, fixture.Timer.Starts);
        }));
        Test("指针和键盘焦点各管各的：两个都离开才重新倒计时", () => With(fixture =>
        {
            fixture.Presence.Show();
            fixture.Presence.Hover(true);
            fixture.Presence.Focus(true);
            fixture.Presence.Hover(false);
            Assert.False(fixture.Timer.IsEnabled);
            Assert.True(fixture.Presence.IsHeld);
            fixture.Presence.Focus(false);
            Assert.True(fixture.Timer.IsEnabled);
        }));
        Test("停留中来了新提示也不倒计时", () => With(fixture =>
        {
            fixture.Presence.Show();
            fixture.Presence.Hover(true);
            fixture.Presence.Show();
            Assert.False(fixture.Timer.IsEnabled);
        }));
        Test("关上之后（不论经哪条路）停计时、清停留；离开提示不会重启倒计时", () => With(fixture =>
        {
            fixture.Presence.Show();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            fixture.Presence.Hover(true);
            fixture.Presence.Closed();
            Assert.False(fixture.Presence.IsHeld);
            Assert.False(fixture.Timer.IsEnabled);
            fixture.Presence.Hover(false);
            fixture.Presence.Focus(false);
            Assert.False(fixture.Timer.IsEnabled);
        }));
        Test("重查或隐藏设置窗口时立即关闭进场中的横幅，下一条从头计时", () => With(fixture =>
        {
            fixture.Presence.Show();
            fixture.Presence.Closed();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.False(fixture.Presence.IsShown);
            Assert.False(fixture.Timer.IsEnabled);
            fixture.Presence.Show();
            Assert.True(fixture.Timer.IsEnabled);
            Assert.Equal(0d, fixture.Toast.Opacity);
        }));
        Test("程序直接关上后下一条照常从上方淡入", () => With(fixture =>
        {
            fixture.Presence.Show();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            fixture.Presence.Closed();
            Assert.Equal(1d, fixture.Toast.Opacity);
            fixture.Presence.Show();
            Assert.Equal(0d, fixture.Toast.Opacity);
            Assert.Equal(-SurfaceMotion.EnterOffset, Drift(fixture.Toast).Y);
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.Equal(1d, fixture.Toast.Opacity);
        }));
        Test("退场落定关上后下一条照常淡入，不停在透明", () => With(fixture =>
        {
            fixture.Presence.Show();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            fixture.Timer.Fire();
            Storyboard.Advance(SurfaceMotion.ExitMilliseconds);
            Assert.Equal(1, fixture.Closes);
            fixture.Presence.Show();
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds);
            Assert.Equal(1d, fixture.Toast.Opacity);
            Assert.Equal(0d, Drift(fixture.Toast).Y);
        }));
    }

    private static TranslateTransform Drift(FrameworkElement element) => (TranslateTransform)element.RenderTransform!;

    private static void With(Action<Fixture> run)
    {
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(true);
        try { run(new Fixture()); }
        finally
        {
            // 用例可能停在进场或退场途中：走完时钟让动效自己落定并退掉系统开关订阅，再清时钟。
            Storyboard.Advance(SurfaceMotion.EnterMilliseconds + SurfaceMotion.ExitMilliseconds);
            Storyboard.Reset();
            HomeMotion.ApplyPreference(true);
        }
    }

    private sealed class Fixture
    {
        internal Fixture()
        {
            // InfoBar 的 IsOpen 设假会同步报 Closed：关闭回调里直接接回 Closed。
            Presence = new ToastPresence(Toast, Timer, () =>
            {
                Closes++;
                Presence!.Closed();
            });
        }

        internal FrameworkElement Toast { get; } = new();
        internal DispatcherTimer Timer { get; } = new() { Interval = TimeSpan.FromSeconds(6) };
        internal ToastPresence Presence { get; }
        internal int Closes { get; private set; }
    }
}
