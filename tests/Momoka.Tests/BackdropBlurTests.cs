using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 集页头图的模糊（「增加集页面背景图的模糊程度」），不开窗就答得了的那几问：尺寸一个像素不动、纯色
/// 原样、尖峰被摊开而且摊开的总量不变。算法本身见 <see cref="BackdropBlur"/>。
/// </summary>
internal static class BackdropBlurTests
{
    public static void Register()
    {
        Test("模糊：不再由窗口裁切比例选档，零半径原样返回，非零仍能处理同一份像素", () =>
        {
            Assert.Null(typeof(BackdropBlur).GetMethod("CropRadius"));
            var pixels = new byte[7 * 7 * 4];
            new Random(610).NextBytes(pixels);
            var original = pixels.ToArray();
            BackdropBlur.BoxBlur(pixels, 7, 7, 0);
            Assert.True(pixels.SequenceEqual(original));
            BackdropBlur.BoxBlur(pixels, 7, 7, 6);
            Assert.False(pixels.SequenceEqual(original));
        });

        Test("模糊：纯色图原样，尺寸不变", () =>
        {
            const int width = 24;
            const int height = 12;
            var pixels = new byte[width * height * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 30;
                pixels[i + 1] = 120;
                pixels[i + 2] = 210;
                pixels[i + 3] = 255;
            }

            var before = pixels.ToArray();
            BackdropBlur.BoxBlur(pixels, width, height, 24);

            Assert.Equal(before.Length, pixels.Length);
            Assert.True(before.AsSpan().SequenceEqual(pixels), "纯色图过一遍模糊不该有任何变化");
        });

        Test("模糊：尖峰被摊开，中心降下来、四邻升上去", () =>
        {
            const int width = 31;
            const int height = 31;
            var pixels = new byte[width * height * 4];
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

            // 正中间一个白点，其余全黑。
            var center = (height / 2 * width + width / 2) * 4;
            pixels[center] = pixels[center + 1] = pixels[center + 2] = 255;

            BackdropBlur.BoxBlur(pixels, width, height, 6);

            var middle = pixels[center];
            var near = pixels[center + 4];
            Assert.True(middle < 255, $"中心该被摊薄，还是 {middle}");
            Assert.True(near > 0, "紧挨着的像素该分到光");

            // 能量守恒：全图的亮度总和大体不变（取整误差每像素最多半个）。
            var total = 0L;
            for (var i = 0; i < pixels.Length; i += 4) total += pixels[i];
            Assert.True(Math.Abs(total - 255d) <= width * height * 0.5, $"总亮度 {total} 离 255 太远");
        });

        Test("模糊：边沿不外延黑色，角上还是原来的色", () =>
        {
            const int width = 16;
            const int height = 16;
            var pixels = new byte[width * height * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 200;
                pixels[i + 1] = 200;
                pixels[i + 2] = 200;
                pixels[i + 3] = 255;
            }

            BackdropBlur.BoxBlur(pixels, width, height, 6);

            // 四角和四边中点都不该被「图外的黑」拉暗 —— 夹取边沿的意思是边上是 200 就一直是 200。
            foreach (var at in new[] { 0, (width - 1) * 4, (height - 1) * width * 4, pixels.Length - 4 })
                Assert.Equal((byte)200, pixels[at]);
        });

        Test("模糊：半径为零原样不动，尺寸对不上要喊", () =>
        {
            var pixels = new byte[8 * 2 * 4];
            var before = pixels.ToArray();
            BackdropBlur.BoxBlur(pixels, 8, 2, 0);
            Assert.True(before.AsSpan().SequenceEqual(pixels));

            Assert.Throws<ArgumentException>(() => BackdropBlur.BoxBlur(new byte[10], 8, 2, 1));
        });
    }
}
