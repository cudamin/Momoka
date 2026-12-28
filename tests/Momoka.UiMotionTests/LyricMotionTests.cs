using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Music;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 歌词跟唱：换句时两行明暗交接、当前行居中。终值始终是绑定写的本地值，
/// 关动画、离树、拿不到行与平台拒绝时各自退到静态那一档。
/// </summary>
internal static class LyricMotionTests
{
    private const double Lit = MusicLyricLine.LitOpacity;
    private const double Dim = MusicLyricLine.DimOpacity;

    internal static void Register()
    {
        Test("换句两行明暗交接：新句由暗转亮、旧句由亮转暗，播完露出绑定值", () =>
        {
            Reset();
            var lit = Line(Lit);
            var dim = Line(Dim);
            LyricMotion.Fade(dim, Lit, Dim);
            LyricMotion.Fade(lit, Dim, Lit);
            Assert.Equal(2, Storyboard.Count);
            Assert.Equal(Lit, dim.Opacity);
            Assert.Equal(Dim, lit.Opacity);

            Storyboard.Advance(LyricMotion.FadeMilliseconds / 2);
            Assert.True(lit.Opacity is > Dim and < Lit, $"新句中途 {lit.Opacity}");
            Assert.True(dim.Opacity is > Dim and < Lit, $"旧句中途 {dim.Opacity}");
            Assert.True(lit.Opacity > (Dim + Lit) / 2, "缓出：前半段应走过一半以上");

            Storyboard.Advance(LyricMotion.FadeMilliseconds);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(Lit, lit.Opacity);
            Assert.Equal(Dim, dim.Opacity);
            Assert.Equal(1, lit.SetValueCalls, "过渡不该写本地值，本地值只归绑定");
            Assert.Equal(1, dim.SetValueCalls, "过渡不该写本地值，本地值只归绑定");
        });

        Test("回收队列在离树前停止换句，复用后不读旧行的动画值", () =>
        {
            Reset();
            var line = Line(Lit);
            LyricMotion.Fade(line, Dim, Lit);
            var late = LyricMotion.CurrentBoard(line)!.CapturePostedCompletion();
            Storyboard.Advance(55);
            LyricMotion.Stop(line);
            line.Opacity = Dim;
            LyricMotion.Fade(line, Lit, Dim);
            late();
            Assert.Equal(1, Storyboard.Count);
            Assert.Equal(Lit, line.Opacity);
            Storyboard.Advance(LyricMotion.FadeMilliseconds);
            Assert.Equal(Dim, line.Opacity);
            Assert.Null(LyricMotion.CurrentBoard(line));
        });

        Test("离树先行处理器复用同一歌词行，旧离树和完成通知不能让新一句跳到终值", () =>
        {
            Reset();
            var line = Line(Lit);
            void Reload(object sender, RoutedEventArgs args)
            {
                line.Unloaded -= Reload;
                LyricMotion.Stop(line);
                line.XamlRoot = new();
                line.RaiseLoaded();
                line.Opacity = Dim;
                LyricMotion.Fade(line, Lit, Dim);
            }
            line.Unloaded += Reload;
            LyricMotion.Fade(line, Dim, Lit);
            var old = LyricMotion.CurrentBoard(line)!;
            var stale = old.CapturePostedCompletion();
            Storyboard.Advance(55);
            line.IsLoaded = false;
            line.XamlRoot = null;
            line.RaiseUnload();
            stale();
            Assert.Equal(0, old.CompletionSubscriptionCount);
            Assert.Equal(1, line.UnloadedSubscriptionCount);
            Assert.Equal(1, Storyboard.Count);
            Assert.Equal(Lit, line.Opacity);
            Storyboard.Advance(LyricMotion.FadeMilliseconds / 2);
            Assert.True(line.Opacity is > Dim and < Lit);
            Storyboard.Advance(LyricMotion.FadeMilliseconds);
            Assert.Equal(Dim, line.Opacity);
            Assert.Equal(0, line.UnloadedSubscriptionCount);
            Assert.Equal(0, UISettings.Created.Sum(s => s.SubscriptionCount));
            Assert.Equal(0, Storyboard.Count);
        });

        Test("过渡途中再换句，从屏上此刻的值接上", () =>
        {
            Reset();
            var line = Line(Lit);
            LyricMotion.Fade(line, Dim, Lit);
            Storyboard.Advance(LyricMotion.FadeMilliseconds / 2);
            var midway = line.Opacity;

            line.Opacity = Dim;
            LyricMotion.Fade(line, Lit, Dim);
            Assert.Equal(1, Storyboard.Count);
            Assert.Equal(midway, line.Opacity);

            Storyboard.Advance(LyricMotion.FadeMilliseconds);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(Dim, line.Opacity);
        });

        Test("绑定先于换句写回终值也能从前一帧反向，连续两次不跳亮", () =>
        {
            Reset();
            var line = Line(Lit);
            LyricMotion.Fade(line, Dim, Lit);
            foreach (var (from, to) in new[] { (Lit, Dim), (Dim, Lit) })
            {
                Storyboard.Advance(80);
                var visible = line.Opacity;
                var prior = LyricMotion.CurrentBoard(line)!;
                // 模拟 x:Bind 对 Opacity 的新写入抢在 ActiveLyric 的通知之前。
                line.ClearAnimation(nameof(line.Opacity), prior);
                line.Opacity = to;
                LyricMotion.Fade(line, from, to);
                Assert.Equal(1, Storyboard.Count);
                Assert.True(Math.Abs(visible - line.Opacity) < 0.001, $"反向跳变 {visible} → {line.Opacity}");
            }
            Storyboard.Advance(350);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(Lit, line.Opacity);
        });

        foreach (var reason in new[] { "关应用动画", "关系统动画", "离树复用" })
            Test("换句中途" + reason + "立即回到绑定值，不让旧完成污染下一句", () =>
            {
                Reset();
                var line = Line(Lit);
                LyricMotion.Fade(line, Dim, Lit);
                var old = Storyboard.Active.Single().CapturePostedCompletion();
                Storyboard.Advance(55);
                Assert.True(line.Opacity is > Dim and < Lit);
                if (reason == "关应用动画") HomeMotion.ApplyPreference(false);
                else if (reason == "关系统动画") UISettings.SetAnimationsEnabled(false);
                else line.RaiseUnload();
                Assert.Equal(0, Storyboard.Count);
                Assert.Equal(0, line.UnloadedSubscriptionCount);
                Assert.Equal(Lit, line.Opacity);
                line.Opacity = Dim;
                old();
                Storyboard.Advance(400);
                Assert.Equal(Dim, line.Opacity);
                Assert.Equal(2, line.SetValueCalls);
            });

        Test("关掉应用或系统动画时不播，停在绑定值", () =>
        {
            Reset();
            HomeMotion.ApplyPreference(false);
            var app = Line(Lit);
            LyricMotion.Fade(app, Dim, Lit);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(Lit, app.Opacity);

            Reset();
            UISettings.SetAnimationsEnabled(false);
            var system = Line(Lit);
            LyricMotion.Fade(system, Dim, Lit);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(Lit, system.Opacity);
        });

        Test("还没上树、拿不到这一行或两档相同时不播", () =>
        {
            Reset();
            var detached = Line(Lit);
            detached.XamlRoot = null;
            LyricMotion.Fade(detached, Dim, Lit);
            LyricMotion.Fade(null, Dim, Lit);
            LyricMotion.Fade(Line(Lit), Lit, Lit);
            Assert.Equal(0, Storyboard.Count);
            Assert.Equal(Lit, detached.Opacity);
        });

        Test("平台拒绝启动过渡时停在绑定值，下一次换句照常播", () =>
        {
            Reset();
            var line = Line(Lit);
            Storyboard.ThrowOnBegin = true;
            LyricMotion.Fade(line, Dim, Lit);
            Assert.Equal(Lit, line.Opacity);
            Assert.Equal(0, Storyboard.Count);

            Storyboard.ThrowOnBegin = false;
            line.Opacity = Dim;
            LyricMotion.Fade(line, Lit, Dim);
            Assert.Equal(1, Storyboard.Count);
            Assert.Equal(Lit, line.Opacity);
            Storyboard.Advance(LyricMotion.FadeMilliseconds);
            Assert.Equal(Dim, line.Opacity);
        });

        Test("歌词换句按视口和实际行高居中，开着动画时平滑", () =>
        {
            Reset();
            var (viewer, row) = Rows(offset: 120, scrollable: 2000, top: 260);
            viewer.Height = 460;
            row.Height = 80;
            Assert.True(LyricMotion.Glide(viewer, row));
            var call = viewer.ChangeViewCalls.Single();
            Assert.Equal((double?)null, call.Horizontal);
            Assert.Equal((double?)190, call.Vertical);
            Assert.Equal((float?)null, call.Zoom);
            Assert.False(call.DisableAnimation, "开着动画应平滑滚动");
        });

        Test("歌词长于一屏时从头显示，首次定位忽略动画偏好", () =>
        {
            Reset();
            var (viewer, row) = Rows(offset: 120, scrollable: 2000, top: 260);
            viewer.Height = 200;
            row.Height = 240;
            Assert.True(LyricMotion.Glide(viewer, row, immediate: true));
            Assert.Equal((double?)380, viewer.ChangeViewCalls.Single().Vertical);
            Assert.True(viewer.ChangeViewCalls.Single().DisableAnimation);
        });

        Test("关掉应用或系统动画时一步跳到位", () =>
        {
            Reset();
            HomeMotion.ApplyPreference(false);
            var (app, appRow) = Rows(offset: 120, scrollable: 2000, top: 260);
            Assert.True(LyricMotion.Glide(app, appRow));
            Assert.True(app.ChangeViewCalls.Single().DisableAnimation, "应用关动画后仍在平滑滚动");

            Reset();
            UISettings.SetAnimationsEnabled(false);
            var (system, systemRow) = Rows(offset: 120, scrollable: 2000, top: 260);
            Assert.True(LyricMotion.Glide(system, systemRow));
            Assert.True(system.ChangeViewCalls.Single().DisableAnimation, "系统关动画后仍在平滑滚动");
        });

        Test("落点夹在可滚范围内，已经在位不再滚", () =>
        {
            Reset();
            var (bottom, bottomRow) = Rows(offset: 1900, scrollable: 2000, top: 400);
            Assert.True(LyricMotion.Glide(bottom, bottomRow));
            Assert.Equal((double?)2000, bottom.ChangeViewCalls.Single().Vertical);

            var (head, headRow) = Rows(offset: 100, scrollable: 2000, top: -300);
            Assert.True(LyricMotion.Glide(head, headRow));
            Assert.Equal((double?)0, head.ChangeViewCalls.Single().Vertical);

            var (settled, settledRow) = Rows(offset: 640, scrollable: 2000, top: 0);
            Assert.True(LyricMotion.Glide(settled, settledRow));
            Assert.Equal(0, settled.ChangeViewCalls.Count);
        });

        Test("拿不到滚动容器、这一行还没实现或平台不接时交还 ScrollIntoView", () =>
        {
            Reset();
            var (viewer, row) = Rows(offset: 120, scrollable: 2000, top: 260);
            Assert.False(LyricMotion.Glide(null, row));
            Assert.False(LyricMotion.Glide(viewer, null));
            Assert.Equal(0, viewer.ChangeViewCalls.Count);

            viewer.AcceptChangeView = false;
            Assert.False(LyricMotion.Glide(viewer, row));
            Assert.Equal(1, viewer.ChangeViewCalls.Count);
        });
    }

    /// <summary>绑定已经写好这一档的一行歌词文字。</summary>
    private static FrameworkElement Line(double bound)
    {
        var line = new FrameworkElement();
        line.Opacity = bound;
        return line;
    }

    /// <summary>滚在 <paramref name="offset"/> 的歌词列表，和离视口顶 <paramref name="top"/> 的一行。</summary>
    private static (ScrollViewer Viewer, FrameworkElement Row) Rows(double offset, double scrollable, double top)
    {
        var viewer = new ScrollViewer { VerticalOffset = offset, ScrollableHeight = scrollable };
        var row = new FrameworkElement { LayoutY = top };
        viewer.AddVisualChild(row);
        return (viewer, row);
    }

    private static void Reset()
    {
        // 前一项断言失败时可能留着没播完的过渡：先把时钟走完，再清理。
        Storyboard.Advance(1000);
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(true);
    }
}
