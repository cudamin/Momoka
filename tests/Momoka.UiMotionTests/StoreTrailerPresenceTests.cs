using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 商店档预告片画面的进出（2026-12-01 动效审查）：原样链接 <c>StoreTrailerPresence.cs</c> 与 <c>SurfaceMotion.cs</c>。
/// 「盖满」回调是页面收剧照的时刻，「淡完」回调是页面拆播放器的时刻；两页的接线由 PageContract 源契约检查。
/// </summary>
internal static class StoreTrailerPresenceTests
{
    internal static void Register()
    {
        Test("预告起播：网页预告从加载时的 0 不透明度淡入，盖满才报一次，全程不位移", () => With(fixture =>
        {
            fixture.Host.Opacity = 0;
            fixture.Presence.Reveal(() => fixture.Covered++);
            Assert.True(fixture.Presence.Revealing);
            Assert.Equal(0d, fixture.Host.Opacity);
            Storyboard.Advance(StoreTrailerPresence.RevealMilliseconds / 2);
            Assert.True(fixture.Host.Opacity is > 0 and < 1, $"淡入中途 {fixture.Host.Opacity}");
            Assert.Equal(0, fixture.Covered);
            Assert.Equal(0d, Drift(fixture.Host).Y);
            Storyboard.Advance(StoreTrailerPresence.RevealMilliseconds);
            Assert.Equal(1d, fixture.Host.Opacity);
            Assert.Equal(1, fixture.Covered);
            Assert.False(fixture.Presence.Revealing);
            Assert.Equal(0d, Drift(fixture.Host).Y);
        }));
        Test("本地预告此前收着（不透明度 1）：起播先压到 0 再淡入，不先亮一帧整片", () => With(fixture =>
        {
            fixture.Presence.Reveal(() => fixture.Covered++);
            Assert.Equal(0d, fixture.Host.Opacity);
            Assert.Equal(0, fixture.Covered);
            Storyboard.Advance(StoreTrailerPresence.RevealMilliseconds);
            Assert.Equal(1d, fixture.Host.Opacity);
            Assert.Equal(1, fixture.Covered);
        }));
        Test("用户关掉：从当前不透明度淡出，淡完才报；淡入途中关掉，盖满的回调作废", () => With(fixture =>
        {
            fixture.Presence.Reveal(() => fixture.Covered++);
            Storyboard.Advance(StoreTrailerPresence.RevealMilliseconds / 2);
            var shown = fixture.Host.Opacity;
            fixture.Presence.Dismiss(() => fixture.Gone++);
            Assert.False(fixture.Presence.Revealing);
            Assert.True(Math.Abs(fixture.Host.Opacity - shown) < 0.001, $"淡出要从当前一帧接着走：{shown} → {fixture.Host.Opacity}");
            Storyboard.Advance(StoreTrailerPresence.DismissMilliseconds / 2);
            Assert.True(fixture.Host.Opacity is > 0 && fixture.Host.Opacity < shown, $"淡出中途 {fixture.Host.Opacity}");
            Assert.Equal(0, fixture.Gone);
            Storyboard.Advance(StoreTrailerPresence.DismissMilliseconds);
            Assert.Equal(0d, fixture.Host.Opacity);
            Assert.Equal(1, fixture.Gone);
            Storyboard.Advance(StoreTrailerPresence.RevealMilliseconds);
            Assert.Equal(0, fixture.Covered);
        }));
        Test("页面当场收（换条目、离页、失败）：待报的回调全部作废，不透明度回到 1", () => With(fixture =>
        {
            fixture.Presence.Reveal(() => fixture.Covered++);
            Storyboard.Advance(StoreTrailerPresence.RevealMilliseconds / 2);
            fixture.Presence.Reset();
            Assert.Equal(1d, fixture.Host.Opacity);
            Assert.False(fixture.Presence.Revealing);

            fixture.Presence.Reveal(() => fixture.Covered++);
            Storyboard.Advance(StoreTrailerPresence.RevealMilliseconds);
            Assert.Equal(1, fixture.Covered);
            fixture.Presence.Dismiss(() => fixture.Gone++);
            Storyboard.Advance(StoreTrailerPresence.DismissMilliseconds / 2);
            fixture.Presence.Reset();
            Assert.Equal(1d, fixture.Host.Opacity);
            Storyboard.Advance(StoreTrailerPresence.DismissMilliseconds + StoreTrailerPresence.RevealMilliseconds);
            Assert.Equal(1, fixture.Covered);
            Assert.Equal(0, fixture.Gone);
            Assert.Equal(0, Storyboard.Count);
        }));
        Test("离树先行处理器重新挂载预告，旧通知不能提前收剧照或跳过新画面的淡入", () => With(fixture =>
        {
            var host = fixture.Host;
            void Reload(object sender, RoutedEventArgs args)
            {
                host.Unloaded -= Reload;
                fixture.Presence.Reset();
                host.XamlRoot = new();
                host.RaiseLoaded();
                fixture.Presence.Reveal(() => fixture.Covered++);
            }
            host.Unloaded += Reload;
            fixture.Presence.Reveal(() => fixture.Covered += 10);
            var stale = Storyboard.Active.Single().CapturePostedCompletion();
            Storyboard.Advance(55);
            host.IsLoaded = false;
            host.XamlRoot = null;
            host.RaiseUnload();
            stale();
            Assert.True(fixture.Presence.Revealing);
            Assert.Equal(1, host.UnloadedSubscriptionCount);
            Storyboard.Advance(StoreTrailerPresence.RevealMilliseconds / 2);
            Assert.True(host.Opacity is > 0 and < 1);
            Assert.Equal(0, fixture.Covered);
            Storyboard.Advance(StoreTrailerPresence.RevealMilliseconds);
            Assert.Equal(1, fixture.Covered);
            Assert.Equal(1d, host.Opacity);
            Assert.Equal(0, host.UnloadedSubscriptionCount);
            Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
            Assert.Equal(0, Storyboard.Count);
        }));
        Test("重复的起播通知：淡入途中不重播，盖满时两次都报；已经盖满再来一次当场报", () => With(fixture =>
        {
            fixture.Presence.Reveal(() => fixture.Covered++);
            Storyboard.Advance(StoreTrailerPresence.RevealMilliseconds / 2);
            var midway = fixture.Host.Opacity;
            fixture.Presence.Reveal(() => fixture.Covered++);
            Assert.True(fixture.Host.Opacity >= midway - 0.001, "重复起播不能闪回透明");
            Assert.Equal(1, Storyboard.Count);
            Storyboard.Advance(StoreTrailerPresence.RevealMilliseconds);
            Assert.Equal(2, fixture.Covered);
            fixture.Presence.Reveal(() => fixture.Covered++);
            Assert.Equal(3, fixture.Covered);
            Assert.Equal(1d, fixture.Host.Opacity);
        }));
        foreach (var off in new[] { "关掉应用动画", "关掉系统动画", "画面不在树上" })
            Test($"{off}：起播当场显示并报，关掉当场报", () => With(fixture =>
            {
                if (off == "关掉应用动画") HomeMotion.ApplyPreference(false);
                else if (off == "关掉系统动画") UISettings.SetAnimationsEnabled(false);
                else fixture.Host.XamlRoot = null;
                fixture.Host.Opacity = 0;
                fixture.Presence.Reveal(() => fixture.Covered++);
                Assert.Equal(1d, fixture.Host.Opacity);
                Assert.Equal(1, fixture.Covered);
                Assert.False(fixture.Presence.Revealing);
                fixture.Presence.Dismiss(() => fixture.Gone++);
                Assert.Equal(1, fixture.Gone);
                Assert.Equal(0, Storyboard.Count);
            }));
        Test("淡入途中关掉应用动画：当场盖满并报，剧照不会一直留在底下", () => With(fixture =>
        {
            fixture.Presence.Reveal(() => fixture.Covered++);
            Storyboard.Advance(StoreTrailerPresence.RevealMilliseconds / 2);
            HomeMotion.ApplyPreference(false);
            Assert.Equal(1d, fixture.Host.Opacity);
            Assert.Equal(1, fixture.Covered);
            Assert.False(fixture.Presence.Revealing);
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
            // 用例可能停在淡入或淡出途中：走完时钟让动效自己落定并退掉系统开关订阅，再清时钟。
            Storyboard.Advance(StoreTrailerPresence.RevealMilliseconds + StoreTrailerPresence.DismissMilliseconds);
            Storyboard.Reset();
            UISettings.Reset();
            HomeMotion.ApplyPreference(true);
        }
    }

    private sealed class Fixture
    {
        internal Fixture() => Presence = new StoreTrailerPresence(Host);

        internal FrameworkElement Host { get; } = new();
        internal StoreTrailerPresence Presence { get; }
        internal int Covered { get; set; }
        internal int Gone { get; set; }
    }
}
