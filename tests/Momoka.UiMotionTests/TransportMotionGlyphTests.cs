using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class TransportMotionGlyphTests
{
    internal static void Register()
    {
        Test("播放暂停形变从两条实心竖栏连续变成右指实心三角", () =>
        {
            var paused = TransportGlyphShape.At(0);
            Assert.Equal(new GlyphPoint(4, 2), paused.Left.A);
            Assert.Equal(new GlyphPoint(8.5, 2), paused.Left.B);
            Assert.Equal(new GlyphPoint(8.5, 18), paused.Left.C);
            Assert.Equal(new GlyphPoint(4, 18), paused.Left.D);
            Assert.Equal(new GlyphPoint(11.5, 2), paused.Right.A);
            Assert.Equal(new GlyphPoint(16, 2), paused.Right.B);
            Assert.Equal(new GlyphPoint(16, 18), paused.Right.C);
            Assert.Equal(new GlyphPoint(11.5, 18), paused.Right.D);

            var playing = TransportGlyphShape.At(1);
            Assert.Equal(new GlyphPoint(4, 2), playing.Left.A);
            Assert.Equal(new GlyphPoint(10.5, 6), playing.Left.B);
            Assert.Equal(new GlyphPoint(10.5, 14), playing.Left.C);
            Assert.Equal(new GlyphPoint(4, 18), playing.Left.D);
            Assert.Equal(new GlyphPoint(17, 10), playing.Right.B);
            Assert.Equal(playing.Right.B, playing.Right.C);
            Assert.Equal(playing.Left.B, playing.Right.A);
            Assert.Equal(playing.Left.C, playing.Right.D);

            var halfway = TransportGlyphShape.At(0.5);
            Assert.Equal(new GlyphPoint(9.5, 4), halfway.Left.B);
            Assert.Equal(new GlyphPoint(9.5, 16), halfway.Left.C);
            Assert.Equal(new GlyphPoint(16.5, 6), halfway.Right.B);
            Assert.Equal(1.5, halfway.Right.A.X - halfway.Left.B.X);
            Assert.Equal(1.5, halfway.Right.D.X - halfway.Left.C.X);

            var areas = new[] { 0d, 0.25, 0.5, 0.75, 1d }
                .Select(progress => Area(TransportGlyphShape.At(progress).Left)
                    + Area(TransportGlyphShape.At(progress).Right)).ToArray();
            Assert.True(areas.Zip(areas.Skip(1), (from, to) => from >= to).All(isMonotonic => isMonotonic),
                $"形变面积应连续收向播放三角：{string.Join(", ", areas)}");
        });

        Test("播放暂停形变进度夹紧并保留完整双路径端点", () =>
        {
            Assert.Equal(TransportGlyphShape.At(0), TransportGlyphShape.At(-4));
            Assert.Equal(TransportGlyphShape.At(1), TransportGlyphShape.At(4));
            Assert.Equal(TransportGlyphShape.At(0), TransportGlyphShape.At(double.NaN));
        });

        Test("静音交叉淡入保持两端透明度互补，取消静音沿原路返回", () =>
        {
            var mute = GlyphTransition.Start(0, 1, false, true);
            var unmute = GlyphTransition.Start(1, 0, false, true);
            Assert.Equal(150d, mute.Milliseconds);
            Assert.Equal((1d, 0d), GlyphTransition.VolumeOpacities(mute.At(0)));
            Assert.Equal((0.84375, 0.15625), GlyphTransition.VolumeOpacities(mute.At(37.5)));
            Assert.Equal((0.5, 0.5), GlyphTransition.VolumeOpacities(mute.At(75)));
            Assert.Equal((0d, 1d), GlyphTransition.VolumeOpacities(mute.At(150)));
            Assert.Equal(mute.At(37.5), unmute.At(112.5));
        });

        Test("播放和静音快速反向从当前帧接续，关闭动画立即到达最新端点", () =>
        {
            foreach (var transport in new[] { true, false })
            {
                var duration = transport ? 180d : 150d;
                var forward = GlyphTransition.Start(0, 1, transport, true);
                Assert.Equal(duration, forward.Milliseconds);
                var current = forward.At(duration / 2);
                var reverse = GlyphTransition.Start(current, 0, transport, true);
                Assert.Equal(current, reverse.At(0));
                Assert.Equal(duration / 2, reverse.Milliseconds);
                Assert.Equal(0d, reverse.At(duration / 2));
                var again = GlyphTransition.Start(reverse.At(duration / 4), 1, transport, true);
                Assert.Equal(0.25, again.At(0));
                Assert.Equal(1d, again.At(duration * 0.75));
                Assert.Equal(0d, GlyphTransition.Start(0, 0, transport, true).At(0));
                foreach (var target in new[] { 0d, 1d })
                {
                    var disabled = GlyphTransition.Start(current, target, transport, false);
                    Assert.Equal(0d, disabled.Milliseconds);
                    Assert.Equal(target, disabled.At(0));
                }
            }
        });
    }

    private static double Area(GlyphQuad quad)
    {
        var points = new[] { quad.A, quad.B, quad.C, quad.D };
        var signed = 0d;
        for (var index = 0; index < points.Length; index++)
        {
            var current = points[index];
            var next = points[(index + 1) % points.Length];
            signed += current.X * next.Y - next.X * current.Y;
        }
        return Math.Abs(signed) / 2;
    }
}
