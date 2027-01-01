using System.Text.Json;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class GaussianBackdropTests
{
    public static void Register()
    {
        Test("轮播计时：文档区分首次与预热样本，两个入口都拒绝归档外文件", () =>
        {
            var guide = File.ReadAllText(Path.Combine(Root(), "docs/开发与验证.md"));
            Assert.Contains("compare-carousel <旧版Core> <新版Core> [first]", guide);
            Assert.Contains("暖态只统计 `i >= 0`", guide);
            var invalid = Path.Combine(Root(), "Momoka.Core.dll");
            Assert.Equal(2, TestFixtureCommands.TryRun(["compare-carousel", invalid, invalid]));
            Assert.Equal(2, TestFixtureCommands.TryRun(["compare-carousel", invalid, invalid, "first"]));
        });
        Test("轮播计时：限定归档根、普通 Core 文件和两个不同版本，拒绝坏路径与目录联接", () =>
        {
            var scratch = Directory.CreateTempSubdirectory("Momoka-Carousel-");
            var root = scratch.CreateSubdirectory("artifacts").FullName;
            var outside = scratch.CreateSubdirectory("artifacts-copy").FullName;
            const string name = "Momoka.Core.dll";
            var local = Path.Combine(root, name);
            var other = Path.Combine(outside, name);
            try
            {
                File.WriteAllText(local, "test");
                File.WriteAllText(other, "test");
                Assert.Equal(local, CarouselComparison.CorePath(root, local));
                foreach (var path in new[] { "", "\0", other, Path.Combine(root, "bad.dll"), Path.Combine(root, "missing", name),
                    Path.Combine(root, "..", "artifacts-copy", name), @"\\localhost\refuse\Momoka.Core.dll" })
                    Assert.True(CarouselComparison.CorePath(root, path) is null);
                if (OperatingSystem.IsWindows())
                    LogProbeArtifactsTests.WithJunction(Path.Combine(root, "link"), outside, link =>
                        Assert.True(CarouselComparison.CorePath(root, Path.Combine(link, name)) is null));
                Assert.Equal(2, CarouselComparison.Run(local, other));
                Assert.Equal(2, TestFixtureCommands.TryRun(["compare-carousel", other, local, "first"]));
            }
            finally
            {
                File.Delete(local);
                File.Delete(other);
                Directory.Delete(root);
                Directory.Delete(outside);
                scratch.Delete();
            }
        });
        Test("背景亚克力：只保留商店窄窗的剧照材质，详情没有整页高斯模糊和颜色遮罩", () =>
        {
            var root = Root();
            foreach (var key in new[] { "UseGaussianBackdrop", "UseAcrylicBackdrop", "BackdropOpacity" })
                Assert.True(typeof(UiSettings).GetProperty(key) is null, "设置里仍然留着已退役的键：" + key);
            var directory = Path.Combine(root, "src/Momoka.Shell/Views");
            var page = string.Join("\n", Directory.GetFiles(directory, "DetailPage.*.cs").Select(File.ReadAllText));
            Assert.Contains("StoreBackdropStyle.ApplyAcrylic(StoreBackdropAcrylicFill, StoreBackdropAcrylicBottom,", page);
            Assert.Contains("ViewModel.PageWidth is > 0 and < DetailHero.StoreWideFloor", page);
            Assert.DoesNotContain("PaintBackdropFade(", page);
            var store = File.ReadAllText(Path.Combine(directory, "StoreBackdropStyle.cs"));
            Assert.Contains("surface.Background = new AcrylicBrush", store);
            Assert.Contains("TintOpacity = 0.5", store);
            Assert.Contains("TintLuminosityOpacity = 0.65", store);
            Assert.False(page.Contains("SolidColorBrush(ReadingShadeColor)", StringComparison.Ordinal));
            var model = TestHarness.ViewModelSource(root, "DetailViewModel.cs");
            Assert.DoesNotContain("BackdropTintOpacity", model);
            Assert.DoesNotContain("BackdropTintLuminosityOpacity", model);
            Assert.False(model.Contains("UseGaussianBackdrop", StringComparison.Ordinal));
            Assert.False(model.Contains("GaussianBackdrop.SigmaFor", StringComparison.Ordinal));
            // 首页轮播那套高斯扩边仍在，删的只是详情页那一支。
            var carousel = File.ReadAllText(Path.Combine(root, "src/Momoka.Core/Emby/CarouselBackdrop.cs"));
            Assert.Contains("GaussianBackdrop.Apply", carousel);
        });
        Test("背景亚克力：四项染色参数缺键读出各自出厂值，显式值与 JSON 往返原样保留", () =>
        {
            var settings = SettingsMigration.FromJson("{\"SchemaVersion\":28,\"Ui\":{}}", PassthroughSecretProtector.Instance);
            Assert.Equal(UiSettings.DefaultControlTintOpacity, settings.Ui.ControlTintOpacity);
            Assert.Equal(UiSettings.DefaultControlTintLuminosityOpacity, settings.Ui.ControlTintLuminosityOpacity);
            Assert.Equal(UiSettings.DefaultBackdropTintOpacity, settings.Ui.BackdropTintOpacity);
            Assert.Equal(UiSettings.DefaultBackdropTintLuminosityOpacity, settings.Ui.BackdropTintLuminosityOpacity);
            settings.Ui.ControlTintOpacity = 12;
            settings.Ui.ControlTintLuminosityOpacity = 34;
            settings.Ui.BackdropTintOpacity = 56;
            settings.Ui.BackdropTintLuminosityOpacity = 78;
            var restored = SettingsMigration.FromJson(JsonSerializer.Serialize(settings), PassthroughSecretProtector.Instance);
            Assert.Equal(12d, restored.Ui.ControlTintOpacity);
            Assert.Equal(34d, restored.Ui.ControlTintLuminosityOpacity);
            Assert.Equal(56d, restored.Ui.BackdropTintOpacity);
            Assert.Equal(78d, restored.Ui.BackdropTintLuminosityOpacity);
            var live = new AppSettings();
            live.Ui.WindowWidth = 1280;
            SettingsPreferences.Apply(live, SettingsPreferences.ToBackupDocument(restored));
            Assert.Equal(56d, live.Ui.BackdropTintOpacity);
            Assert.Equal(78d, live.Ui.BackdropTintLuminosityOpacity);
            SettingsPreferences.Apply(live, new AppSettings());
            Assert.Equal(UiSettings.DefaultBackdropTintOpacity, live.Ui.BackdropTintOpacity);
            Assert.Equal(UiSettings.DefaultControlTintLuminosityOpacity, live.Ui.ControlTintLuminosityOpacity);
            Assert.Equal(1280d, live.Ui.WindowWidth);
        });
        Test("背景亚克力：旧文件里的退役键被忽略，不再迁移出浓度或效果", () =>
        {
            var settings = SettingsMigration.FromJson(
                "{\"SchemaVersion\":27,\"Ui\":{\"UseGaussianBackdrop\":true,\"UseAcrylicBackdrop\":true,\"BackdropOpacity\":37}}",
                PassthroughSecretProtector.Instance);
            Assert.Equal(UiSettings.DefaultBackdropTintOpacity, settings.Ui.BackdropTintOpacity);
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(settings));
            var ui = document.RootElement.GetProperty("Ui");
            foreach (var key in new[] { "UseGaussianBackdrop", "UseAcrylicBackdrop", "BackdropOpacity" })
                Assert.False(ui.TryGetProperty(key, out _), "保存文档仍在写已退役的键：" + key);
        });
        Test("背景亚克力：非有限值回各自出厂值，0 与 100 两个端点原样保留", () =>
        {
            foreach (var value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                var settings = new AppSettings
                {
                    Ui = new UiSettings
                    {
                        ControlTintOpacity = value,
                        ControlTintLuminosityOpacity = value,
                        BackdropTintOpacity = value,
                        BackdropTintLuminosityOpacity = value
                    }
                };
                SettingsMigration.Normalize(settings);
                Assert.Equal(UiSettings.DefaultControlTintOpacity, settings.Ui.ControlTintOpacity);
                Assert.Equal(UiSettings.DefaultControlTintLuminosityOpacity, settings.Ui.ControlTintLuminosityOpacity);
                Assert.Equal(UiSettings.DefaultBackdropTintOpacity, settings.Ui.BackdropTintOpacity);
                Assert.Equal(UiSettings.DefaultBackdropTintLuminosityOpacity, settings.Ui.BackdropTintLuminosityOpacity);
            }
            foreach (var (input, expected) in new[] { (0d, 0d), (100d, 100d), (-20d, 0d), (180d, 100d), (37.5, 37.5) })
            {
                var settings = new AppSettings { Ui = new UiSettings { BackdropTintOpacity = input } };
                SettingsMigration.Normalize(settings);
                Assert.Equal(expected, settings.Ui.BackdropTintOpacity);
            }
        });
        // 核定义核对 SciPy v1.16.3 `scipy/ndimage/_filters.py` 的 `_gaussian_kernel1d(order=0)`；
        // 本实现明确采用 3σ 截断与 nearest 边界。
        Test("真高斯：单点响应符合归一化指数核而非盒式", () =>
        {
            var pixels = new byte[13 * 4];
            for (var x = 0; x < 13; x++) pixels[x * 4 + 3] = 255;
            pixels[6 * 4] = 255;
            GaussianBackdrop.Apply(pixels, 13, 1, 1);
            var sum = Enumerable.Range(-3, 7).Sum(x => Math.Exp(-0.5 * x * x));
            for (var x = 0; x < 13; x++)
            {
                var distance = x - 6;
                var expected = Math.Abs(distance) > 3 ? 0 : (byte)Math.Round(255 * Math.Exp(-0.5 * distance * distance) / sum);
                Assert.Equal((byte)expected, pixels[x * 4]);
                Assert.Equal((byte)255, pixels[x * 4 + 3]);
            }
        });
        Test("真高斯：纯色与alpha不变，边缘夹取没有黑圈", () =>
        {
            var pixels = new byte[17 * 9 * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 31; pixels[i + 1] = 127; pixels[i + 2] = 213; pixels[i + 3] = (byte)(i % 255);
            }
            var original = pixels.ToArray();
            GaussianBackdrop.Apply(pixels, 17, 9, 12);
            Assert.True(original.AsSpan().SequenceEqual(pixels));
        });
        Test("真高斯：窄图、奇数行宽、并行边界与不同核宽逐字节对照标量参考", () =>
        {
            var random = new Random(56201);
            foreach (var (width, height, sigma) in new[]
            {
                (1, 1, 128d), (1, 127, 12d), (1, 4096, 1d), (13, 1, 24d), (7, 5, 0.1), (19, 37, 1.5),
                (63, 65, 12d), (64, 64, 12d), (65, 97, 24d), (330, 720, 12d)
            })
            {
                var pixels = new byte[width * height * 4];
                random.NextBytes(pixels);
                var expected = Scalar(pixels, width, height, sigma);
                GaussianBackdrop.Apply(pixels, width, height, sigma);
                Assert.True(expected.AsSpan().SequenceEqual(pixels), $"{width}×{height} σ={sigma} 像素不等");
            }
        });
        Test("真高斯：局部输出保留右侧采样，多个相同尺寸调用互不串色且不动源图", () =>
        {
            const int width = 373, height = 57, columns = 294;
            var random = new Random(56202);
            var inputs = Enumerable.Range(0, 5).Select(_ =>
            {
                var source = new byte[width * height * 4];
                random.NextBytes(source);
                return (source, saved: source.ToArray(), expected: Scalar(source, width, height, 12));
            }).ToArray();
            Parallel.ForEach(inputs, input =>
            {
                var result = GaussianBackdrop.ApplyLeft(input.source, width, height, columns, 12, default);
                Assert.Equal(columns * height * 3, result.Length);
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < columns; x++)
                        Assert.True(input.expected.AsSpan((y * width + x) * 4, 3).SequenceEqual(result.AsSpan((y * columns + x) * 3, 3)));
                Assert.True(input.saved.AsSpan().SequenceEqual(input.source));
            });
            var next = inputs[0];
            Assert.Throws<OperationCanceledException>(() => GaussianBackdrop.ApplyLeft(next.source, width, height, columns, 12, new CancellationToken(true)));
            Assert.True(next.saved.AsSpan().SequenceEqual(next.source));
        });
        Test("真高斯：局部计算拒绝坏尺寸、越界列数和无效核，未分配临时图便响应取消", () =>
        {
            var pixels = new byte[8];
            foreach (var columns in new[] { -1, 0, 3 })
                Assert.Throws<ArgumentOutOfRangeException>(() => GaussianBackdrop.ApplyLeft(pixels, 2, 1, columns, 12, default));
            foreach (var sigma in new[] { double.NaN, double.PositiveInfinity, -1, 0, 129 })
                Assert.Throws<ArgumentOutOfRangeException>(() => GaussianBackdrop.ApplyLeft(pixels, 2, 1, 1, sigma, default));
            Assert.Throws<ArgumentException>(() => GaussianBackdrop.ApplyLeft(pixels, 2, 2, 1, 12, default));
            Assert.Throws<OperationCanceledException>(() => GaussianBackdrop.ApplyLeft(pixels, 2, 1, 1, 12, new CancellationToken(true)));
        });
        Test("真高斯：两趟分离卷积对称，零半径与取消不改原图", () =>
        {
            const int size = 15;
            var pixels = new byte[size * size * 4];
            pixels[(7 * size + 7) * 4] = 255;
            GaussianBackdrop.Apply(pixels, size, size, 1.5);
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    Assert.Equal(pixels[(y * size + x) * 4], pixels[(x * size + y) * 4]);
                    Assert.Equal(pixels[(y * size + x) * 4], pixels[(y * size + size - x - 1) * 4]);
                }
            var before = pixels.ToArray();
            GaussianBackdrop.Apply(pixels, size, size, 0);
            Assert.True(before.AsSpan().SequenceEqual(pixels));
            Assert.Throws<OperationCanceledException>(() => GaussianBackdrop.Apply(pixels, size, size, 12, new CancellationToken(true)));
            Assert.True(before.AsSpan().SequenceEqual(pixels));
            Assert.Throws<ArgumentException>(() => GaussianBackdrop.Apply(new byte[4], size, size, 12));
        });
        Test("背景文字：详情页不再挂字形软影，货架标题也只剩读色", () =>
        {
            var root = Root();
            var page = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/Views/DetailPage.xaml"));
            foreach (var name in new[] { "DetailTitleInk", "DetailOverviewInk", "DetailScoreInk", "DetailVideoInk" })
                Assert.False(page.Contains(name, StringComparison.Ordinal), "详情页仍留着高斯专用的字形影子宿主：" + name);
            var shelf = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/Views/ShelfHead.xaml.cs"));
            Assert.False(shelf.Contains("InkProperty", StringComparison.Ordinal));
            Assert.Contains("ApplyBackdropInk", shelf);
        });
    }

    private static byte[] Scalar(byte[] source, int width, int height, double sigma)
    {
        int radius = (int)Math.Ceiling(sigma * 3);
        var weights = Enumerable.Range(-radius, radius * 2 + 1).Select(i => Math.Exp(-0.5 * i * i / (sigma * sigma))).ToArray();
        double sum = weights.Sum();
        for (int i = 0; i < weights.Length; i++) weights[i] /= sum;
        var rows = new float[source.Length];
        var result = source.ToArray();
        for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < source.Length; i++)
            {
                if (i % 4 == 3) continue;
                int x = i / 4 % width, y = i / 4 / width;
                double value = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int offset = pass == 0 ? (Math.Clamp(x + k, 0, width - 1) - x) * 4
                        : (Math.Clamp(y + k, 0, height - 1) - y) * width * 4;
                    value += weights[k + radius] * (pass == 0 ? source[i + offset] : rows[i + offset]);
                }
                if (pass == 0) rows[i] = (float)value;
                else result[i] = (byte)Math.Clamp(Math.Round(value), 0, 255);
            }
        return result;
    }

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("Missing repository root.");
    }
}
