using Momoka.Playback;
using Momoka.Tests.PinPressFixture;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PinPointerPressTests
{
    internal static void Register()
    {
        foreach (var pinned in new[] { false, true })
            Test($"集成置顶按下：{(pinned ? "取消置顶" : "置顶")}不唤出进度条或音量条", () =>
            {
                var page = new PinPressFixture.PlayerPage();
                page.PrepareTitle(pinned);
                Assert.Equal(new ChromeState(false, true, false), page.State);
                page.Press(page.PinCenter);
                Assert.Equal(new ChromeState(false, true, false), page.State);
                Assert.Equal(0, page.RenderCount);
                Assert.False(page.PressHandled, "按下必须继续交给图钉按钮完成 Click");
                page.TickPastGrace();
                Assert.Equal(new ChromeState(false, true, false), page.State);
            });

        Test("集成置顶按下：普通标题控件仍提供完整操作反馈", () =>
        {
            var page = new PinPressFixture.PlayerPage();
            page.PrepareTitle(false);
            page.Press(new Point(90, 20));
            Assert.Equal(new ChromeState(true, true, true), page.State);
            Assert.Equal(1, page.RenderCount);
        });

        Test("集成置顶按下：跳过按钮和画面点击继续保持时间轴收起", () =>
        {
            foreach (var point in new[] { new Point(60, 850), new Point(500, 500) })
            {
                var page = new PinPressFixture.PlayerPage();
                page.PrepareAt(point);
                Assert.False(page.State.Bar);
                page.Press(point);
                Assert.False(page.State.Bar);
                Assert.Equal(0, page.RenderCount);
            }
        });
    }
}
