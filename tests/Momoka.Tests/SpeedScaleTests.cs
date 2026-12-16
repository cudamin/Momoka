using Momoka.Playback;

namespace Momoka.Tests;

internal static class SpeedScaleTests
{
    internal static void Register()
    {
        TestHarness.Test("横向倍速尺：滚轮步进、保留小数起点与两端夹紧", () =>
        {
            Assert.Equal(1.1, SpeedScale.Shift(1.0, 1));
            Assert.Equal(0.9, SpeedScale.Shift(1.0, -1));
            Assert.Equal(1.35, SpeedScale.Shift(1.25, 1));
            Assert.Equal(1.15, SpeedScale.Shift(1.25, -1));
            Assert.Equal(SpeedScale.Minimum, SpeedScale.Shift(0.1, -1));
            Assert.Equal(SpeedScale.Minimum, SpeedScale.Shift(0.15, -2));
            Assert.Equal(SpeedScale.Maximum, SpeedScale.Shift(19.95, 1));
            Assert.Equal(SpeedScale.Maximum, SpeedScale.Shift(20.0, 5));
        });

        TestHarness.Test("横向倍速尺：左拖加速右拖减速，半格进档并保留零头", () =>
        {
            const double width = 110; // 每格 10 DIP
            var subLeft = SpeedScale.Drag(1.25, -4, width);
            Assert.Equal(1.25, subLeft.Speed, "不到半格不切档");
            Assert.True(subLeft.Center > 1.25 && subLeft.Center < 1.35, "连续位置跟手移动");

            var halfLeft = SpeedScale.Drag(1.25, -5, width);
            Assert.Equal(1.35, halfLeft.Speed, "向左半格进一档");
            Assert.Equal(1.3, halfLeft.Center);

            var halfRight = SpeedScale.Drag(1.25, 5, width);
            Assert.Equal(1.15, halfRight.Speed, "向右半格降一档");
            Assert.Equal(1.2, halfRight.Center);

            var threeLeft = SpeedScale.Drag(1.0, -30, width);
            Assert.Equal(1.3, threeLeft.Speed);

            var clampedLow = SpeedScale.Drag(1.25, 400, width);
            Assert.Equal(SpeedScale.Minimum, clampedLow.Speed);
            Assert.Equal(SpeedScale.Minimum, clampedLow.Center);

            var clampedHigh = SpeedScale.Drag(19.95, -20, width);
            Assert.Equal(SpeedScale.Maximum, clampedHigh.Speed);
            Assert.Equal(SpeedScale.Maximum, clampedHigh.Center);
        });

        TestHarness.Test("横向倍速尺：非法宽度或位移原样返回起点", () =>
        {
            Assert.Equal((1.25, 1.25), SpeedScale.Drag(1.25, -10, 0));
            Assert.Equal((1.25, 1.25), SpeedScale.Drag(1.25, -10, -50));
            Assert.Equal((1.25, 1.25), SpeedScale.Drag(1.25, -10, double.NaN));
            Assert.Equal((1.25, 1.25), SpeedScale.Drag(1.25, double.PositiveInfinity, 110));
        });

        TestHarness.Test("横向倍速尺：11 根刻度居中对齐与边缘淡化", () =>
        {
            const double width = 110;
            var center = SpeedScale.Tick(1.0, SpeedScale.TickCount / 2, width);
            Assert.Equal(10, center.Notch);
            Assert.True(Math.Abs(center.X - width / 2) < 1e-9);
            Assert.Equal(1.0, center.Opacity);

            var first = SpeedScale.Tick(1.0, 0, width);
            var last = SpeedScale.Tick(1.0, SpeedScale.TickCount - 1, width);
            Assert.Equal(5, first.Notch);
            Assert.Equal(15, last.Notch);
            Assert.True(first.Opacity > 0 && first.Opacity < center.Opacity);
            Assert.True(Math.Abs(first.Opacity - last.Opacity) < 1e-9);
        });

        TestHarness.Test("相邻章节：仅在多章且不越界时返回目标章", () =>
        {
            var empty = TimelineChapterMap.Build([]);
            Assert.Null(empty.Adjacent(10, 1));
            var single = TimelineChapterMap.Build([new(0, "唯一章")]);
            Assert.Null(single.Adjacent(10, 1));
            Assert.Null(single.Adjacent(10, -1));

            var multi = TimelineChapterMap.Build([new(10, "序章"), new(200, "第一章"), new(600, "尾声")]);
            Assert.Null(multi.Adjacent(5, -1));
            Assert.Equal("序章", multi.Adjacent(5, 1)?.Title);
            Assert.Null(multi.Adjacent(15, -1));
            Assert.Equal("第一章", multi.Adjacent(15, 1)?.Title);
            Assert.Equal("序章", multi.Adjacent(201, -1)?.Title);
            Assert.Equal("尾声", multi.Adjacent(201, 1)?.Title);
            Assert.Equal("第一章", multi.Adjacent(650, -1)?.Title);
            Assert.Null(multi.Adjacent(650, 1));
            Assert.Null(multi.Adjacent(201, 0));
            Assert.Null(multi.Adjacent(201, 2));
            Assert.Null(multi.Adjacent(double.NaN, 1));
        });
    }
}
