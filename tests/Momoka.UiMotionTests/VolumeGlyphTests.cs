using System.Numerics;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Shell.Views;
using Windows.Foundation;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class VolumeGlyphTests
{
    internal static void Register()
    {
        Test("静音首帧前连按两次立即还原，旧帧不能推进第三次切换", () =>
        {
            using var scene = new Scene();
            var glyph = scene.Glyph;
            glyph.IsAlternate = true;
            var stale = CompositionTarget.CapturePostedFrame();
            glyph.IsAlternate = false;
            scene.AssertLanded(false, "Static");
            glyph.IsAlternate = true;
            scene.Clock.Advance(75);
            stale();
            scene.AssertRendering(0, 0);
            CompositionTarget.Render();
            scene.AssertRendering(.5, 1);
            glyph.IsAlternate = false;
            scene.Clock.Advance(37.5);
            CompositionTarget.Render();
            scene.AssertRendering(.25, 1);
            glyph.IsAlternate = true;
            scene.AssertRendering(.25, 0);
            scene.Clock.Advance(56.25);
            CompositionTarget.Render();
            scene.AssertRendering(.625, 1);
            scene.Clock.Advance(56.25);
            CompositionTarget.Render();
            scene.AssertLanded(true, "Rendering");
            stale();
            scene.AssertLanded(true, "Rendering");
        });

        Test("静音系统禁动效时连续切换不留帧和偏好订阅，恢复后从选中端点开始", () =>
        {
            using var scene = new Scene();
            UISettings.SetAnimationsEnabled(false);
            foreach (var level in new[] { UiAnimationLevel.Full, UiAnimationLevel.Reduced, UiAnimationLevel.Off })
            {
                HomeMotion.ApplyPreference(level, false);
                scene.Glyph.IsAlternate = true;
                scene.AssertLanded(true, "Static");
                scene.Glyph.IsAlternate = false;
                scene.AssertLanded(false, "Static");
            }
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
            UISettings.SetAnimationsEnabled(true);
            scene.Glyph.IsAlternate = true;
            scene.AssertRendering(0, 0);
            scene.Unload();
            scene.AssertLanded(true, "Static");
        });

        foreach (var muted in new[] { false, true })
            Test($"静音精简档从静音={muted} 切换再反向，等待首帧期间保持两端当前值", () =>
            {
                using var scene = new Scene();
                var glyph = scene.Glyph;
                HomeMotion.ApplyPreference(UiAnimationLevel.Off, true);
                glyph.IsAlternate = muted;
                HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
                glyph.IsAlternate = !muted;
                var stale = Storyboard.Active.Single().CapturePostedCompletion();
                Storyboard.Advance(18);
                var from = glyph.Progress;
                Assert.True(from is > 0 and < 1);
                Storyboard.DeferFirstTick = true;
                glyph.IsAlternate = muted;
                Assert.Equal(from, glyph.Progress);
                Assert.Equal(1 - from, glyph.Glyphs[0].Opacity);
                Assert.Equal(from, glyph.Glyphs[1].Opacity);
                Assert.Equal(1, Storyboard.Count);
                stale();
                Storyboard.Advance(0);
                Assert.Equal(from, glyph.Progress);
                Storyboard.Advance(90);
                scene.AssertLanded(muted, "Storyboard");
            });

        foreach (var gpu in new[] { false, true })
            Test($"静音完整档旧偏好={gpu}，同档切换不中断，反向沿最后画出的进度回到有声", () =>
            {
                using var scene = new Scene(gpu);
                var glyph = scene.Glyph;
                glyph.IsAlternate = true;
                scene.AssertRendering(0, 0);
                Assert.False(glyph.IsHitTestVisible);
                Assert.Equal(new Vector3(10, 12, 0), glyph.Glyphs[0].CenterPoint);
                Assert.Equal(new Vector3(9, 11, 0), glyph.Glyphs[1].CenterPoint);
                glyph.Glyphs[1].Resize(24, 26);
                Assert.Equal(new Vector3(12, 13, 0), glyph.Glyphs[1].CenterPoint);
                scene.Clock.Advance(37.5);
                CompositionTarget.Render();
                scene.AssertRendering(.15625, 1);
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, !gpu);
                scene.AssertRendering(.15625, 1);
                scene.Clock.Advance(37.5);
                CompositionTarget.Render();
                scene.AssertRendering(.5, 2);
                scene.Clock.Advance(10); // 没有渲染帧，反向应从 .5 开始。
                glyph.IsAlternate = false;
                scene.AssertRendering(.5, 0);
                scene.Clock.Advance(37.5);
                CompositionTarget.Render();
                scene.AssertRendering(.25, 1);
                scene.Clock.Advance(37.5);
                CompositionTarget.Render();
                scene.AssertLanded(false, "Rendering");
                Assert.Equal(2, glyph.LastRenderingCount);
            });

        Test("静音途中精简、关闭后恢复完整档，旧回调不得改动下一次命令前的两端", () =>
        {
            using var scene = new Scene();
            var glyph = scene.Glyph;
            HomeMotion.ApplyPreference(UiAnimationLevel.Off, true);
            glyph.IsAlternate = true;
            foreach (var next in new[] { UiAnimationLevel.Reduced, UiAnimationLevel.Off })
            {
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                var muted = next == UiAnimationLevel.Off;
                glyph.IsAlternate = muted;
                scene.Clock.Advance(75);
                CompositionTarget.Render();
                scene.AssertRendering(.5, 1);
                var stale = CompositionTarget.CapturePostedFrame();
                HomeMotion.ApplyPreference(next, true);
                scene.AssertLanded(muted, "Static");
                var settled = glyph.LastSettledAt;
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                scene.Clock.Advance(160);
                stale();
                Assert.Equal(settled, glyph.LastSettledAt);
                Assert.Equal(1, glyph.LastRenderingCount);
                Assert.Equal(muted ? 0d : 1d, glyph.Glyphs[0].Opacity);
                Assert.Equal(muted ? 1d : 0d, glyph.Glyphs[1].Opacity);
                Assert.True(glyph.Glyphs.All(icon => icon.Scale == Vector3.One));
                Assert.False(glyph.IsAnimating);
            }
        });

        foreach (var reason in new[] { "最小化", "父层收起", "离屏", "卸载", "零尺寸", "系统禁用", "关闭", "精简" })
            Test($"静音途中{reason}即落定，恢复不重播，下一次输入正常渲染", () =>
            {
                using var scene = new Scene();
                var glyph = scene.Glyph;
                glyph.IsAlternate = true;
                scene.Clock.Advance(75);
                CompositionTarget.Render();
                scene.AssertRendering(.5, 1);
                var stale = CompositionTarget.CapturePostedFrame();
                switch (reason)
                {
                    case "最小化": glyph.XamlRoot!.Show(false); break;
                    case "父层收起": scene.Parent.Visibility = Visibility.Collapsed; break;
                    case "离屏": glyph.MoveViewport(default); break;
                    case "卸载": scene.Unload(); break;
                    case "零尺寸": glyph.Resize(0, 0); break;
                    case "系统禁用": UISettings.SetAnimationsEnabled(false); break;
                    case "关闭": HomeMotion.ApplyPreference(UiAnimationLevel.Off, true); break;
                    case "精简": HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true); break;
                }
                scene.AssertLanded(true, "Static");
                stale();
                UISettings.SetAnimationsEnabled(true);
                HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
                scene.Parent.Visibility = Visibility.Visible;
                glyph.XamlRoot ??= new XamlRoot();
                glyph.XamlRoot.Show(true);
                glyph.Resize(20, 24);
                if (!glyph.IsLoaded) glyph.RaiseLoaded();
                glyph.MoveViewport(Scene.Inside);
                scene.AssertLanded(true, "Static");
                glyph.IsAlternate = false;
                stale();
                scene.AssertRendering(1, 0);
                scene.Clock.Advance(150);
                CompositionTarget.Render();
                scene.AssertLanded(false, "Rendering");
            });

        Test("静音逐帧订阅部分失败安全落定，退订失败时隔离旧回调并在后续输入恢复", () =>
        {
            using var scene = new Scene();
            var sink = new RingBufferLogSink();
            Log.UseSink(sink);
            CompositionTarget.ThrowAfterAdd = true;
            scene.Glyph.IsAlternate = true;
            scene.AssertLanded(true, "Static", "RenderingStart");
            CompositionTarget.ThrowAfterAdd = false;
            scene.Glyph.IsAlternate = false;
            CompositionTarget.ThrowOnRemove = true;
            HomeMotion.ApplyPreference(UiAnimationLevel.Off, true);
            var stale = CompositionTarget.CapturePostedFrame();
            Assert.Equal("RenderingStop", scene.Glyph.LastFallbackReason);
            Assert.Equal(1, CompositionTarget.Listeners);
            CompositionTarget.Render();
            Assert.Equal(0, scene.Glyph.LastRenderingCount);
            HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, true);
            scene.Glyph.IsAlternate = true;
            Assert.False(scene.Glyph.IsAnimating);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(1, CompositionTarget.Listeners);
            Assert.Equal("RenderingStop", scene.Glyph.LastFallbackReason);
            var warnings = sink.Snapshot();
            Assert.Equal(2, warnings.Count);
            Assert.True(warnings.All(warning => warning.Detail is null && warning.Message.Contains("RenderingStop")
                && !warning.Message.Contains("Injected unsubscribe failure")));
            CompositionTarget.ThrowOnRemove = false;
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, true);
            scene.Glyph.IsAlternate = false;
            stale();
            scene.AssertRendering(1, 0);
            scene.Clock.Advance(150);
            CompositionTarget.Render();
            scene.AssertLanded(false, "Rendering");
        });
    }

    private sealed class Clock : TimeProvider
    {
        private long _now = TimeSpan.TicksPerSecond;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _now;
        internal void Advance(double milliseconds) => _now += TimeSpan.FromMilliseconds(milliseconds).Ticks;
    }

    private sealed class Scene : IDisposable
    {
        internal static readonly Rect Inside = new(0, 0, 40, 40);
        internal readonly Clock Clock = new();
        internal readonly Grid Parent = new();
        internal readonly MorphingStateGlyph Glyph;

        internal Scene(bool gpu = true)
        {
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, gpu);
            Glyph = new MorphingStateGlyph(Clock) { ActualWidth = 20, NaturalHeight = 24 };
            Glyph.Children.Add(new IconElement { ActualWidth = 20, NaturalHeight = 24 });
            Glyph.Children.Add(new IconElement { ActualWidth = 18, NaturalHeight = 22 });
            Parent.Children.Add(Glyph);
            Glyph.RaiseLoaded();
            Glyph.MoveViewport(Inside);
        }

        internal void AssertRendering(double progress, int count)
        {
            Assert.True(Glyph.IsAnimating);
            Assert.Equal("Rendering", Glyph.LastPath);
            Assert.Equal(count, Glyph.LastRenderingCount);
            Assert.Equal(1, CompositionTarget.Listeners);
            Assert.Equal(0, Storyboard.Count);
            Assert.Null(Glyph.LastFallbackReason);
            Assert.Equal(0L, Glyph.LastSettledAt);
            Assert.Equal(progress, Glyph.Progress);
            Assert.Equal(1 - progress, Glyph.Glyphs[0].Opacity);
            Assert.Equal(progress, Glyph.Glyphs[1].Opacity);
            var audible = (float)(1 - .04 * progress);
            var silent = (float)(.96 + .04 * progress);
            Assert.Equal(new Vector3(audible, audible, 1), Glyph.Glyphs[0].Scale);
            Assert.Equal(new Vector3(silent, silent, 1), Glyph.Glyphs[1].Scale);
        }

        internal void AssertLanded(bool alternate, string path, string? reason = null)
        {
            Assert.False(Glyph.IsAnimating);
            Assert.Equal(path, Glyph.LastPath);
            Assert.Equal(reason, Glyph.LastFallbackReason);
            Assert.Equal(Clock.GetTimestamp(), Glyph.LastSettledAt);
            Assert.Equal(0, CompositionTarget.Listeners);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(0, UISettings.Created.Sum(settings => settings.SubscriptionCount));
            Assert.True(Glyph.Glyphs.All(icon => icon.Scale == Vector3.One));
            Assert.Equal(alternate ? 1d : 0d, Glyph.Progress);
            Assert.Equal(1d, Glyph.CurrentGlyph!.Opacity);
            Assert.Equal(0d, Glyph.Glyphs[alternate ? 0 : 1].Opacity);
        }

        internal void Unload()
        {
            Glyph.IsLoaded = false;
            Glyph.XamlRoot = null;
            Glyph.RaiseUnload();
        }

        public void Dispose()
        {
            CompositionTarget.ThrowAfterAdd = CompositionTarget.ThrowOnRemove = false;
            Unload();
            Log.UseSink(NullLogSink.Instance);
            Storyboard.Reset();
            UISettings.Reset();
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
        }
    }
}
