using Momoka.Shell;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class CompositionProbePixelsTests
{
    public static void Register()
    {
        Test("库确认只有取屏和关闭都完成后才可接受取消，未走回调或意外确认均失败", () =>
        {
            var capture = new ProbeCaptureGuard.LibraryConfirmation("system");
            Assert.Throws<InvalidOperationException>(() => capture.RequireCancelledAfterCapture(false));
            var order = new List<string>();
            capture.ObserveAsync(() => { order.Add("实屏"); return Task.CompletedTask; },
                () => { order.Add("关闭"); return Task.CompletedTask; }).GetAwaiter().GetResult();
            Assert.True(order.SequenceEqual(new[] { "实屏", "关闭" }));
            capture.RequireCancelledAfterCapture(false);
            Assert.Throws<InvalidOperationException>(() => capture.RequireCancelledAfterCapture(true));
        });
        Test("库确认安全取消后仍保留失败原件，能区分控件、表面、遮挡与关闭", () =>
        {
            foreach (var stage in new[] { "显示", "布局", "控件", "表面", "实屏", "关闭", "双失败" })
            {
                var capture = new ProbeCaptureGuard.LibraryConfirmation("system") { Stage = stage == "双失败" ? "实屏" : stage };
                var first = new InvalidOperationException("匿名边界失败");
                var second = new InvalidOperationException("关闭失败");
                var closes = 0;
                Assert.Throws<InvalidOperationException>(() => capture.ObserveAsync(
                    () => stage == "关闭" ? Task.CompletedTask : Task.FromException(first),
                    () => { closes++; return stage is "关闭" or "双失败" ? Task.FromException(second) : Task.CompletedTask; })
                    .GetAwaiter().GetResult());
                Assert.Equal(1, closes);
                // 产品入口把异常视为取消。外层仍须从同一个观察对象取回具体阶段和原异常。
                Exception? observed = null;
                try { capture.RequireCancelledAfterCapture(false); }
                catch (Exception error) { observed = error; }
                if (stage == "双失败")
                {
                    var errors = (observed as AggregateException)?.InnerExceptions;
                    Assert.True(errors is { Count: 2 } && ReferenceEquals(first, errors[0].InnerException)
                        && ReferenceEquals(second, errors[1].InnerException));
                }
                else
                {
                    Assert.True(observed is InvalidOperationException && observed.Message.Contains("system/" + stage, StringComparison.Ordinal)
                        && ReferenceEquals(observed.InnerException, stage == "关闭" ? second : first));
                }
            }
        });
        Test("设计参数采样只在窗口和指针都成功读取后区分窗内外", () =>
        {
            var bounds = (-5, 2, 10, 20);
            Assert.True(ProbeCaptureGuard.PointerInsideWindow(true, bounds, true, (-5, 2)));
            Assert.True(ProbeCaptureGuard.PointerInsideWindow(true, bounds, true, (9, 19)));
            foreach (var outside in new[] { (-6, 2), (-5, 1), (10, 2), (-5, 20) })
                Assert.False(ProbeCaptureGuard.PointerInsideWindow(true, bounds, true, outside));
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.PointerInsideWindow(false, bounds, true, (11, 0)));
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.PointerInsideWindow(true, bounds, false, (11, 0)));
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.PointerInsideWindow(true, (5, 2, 5, 20), true, (11, 0)));
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.PointerInsideWindow(true, (-5, 3, 10, 2), true, (11, 0)));
        });
        Test("海报墙退出只允许唯一预览的轻关闭层，任意 Canvas、空父级和其他弹层都不能替代", () =>
        {
            var popup = new object();
            var parent = new object();
            var other = new object();
            var layer = new object();
            var preview = new object();
            bool Owned(object[] open, object? logical, object? visual, object? previewParent, bool page = false, bool child = false,
                object[]? children = null) => ProbeCaptureGuard.OwnsWallOverlay(popup, open, logical, visual, previewParent,
                    page, child, layer, preview, children ?? []);
            Assert.True(Owned([popup], null, null, layer, children: [preview]));
            Assert.False(Owned([popup], null, null, layer, children: [other]));
            Assert.False(Owned([popup], null, null, layer, children: [preview, other]));
            Assert.False(Owned([popup], null, parent, parent, children: [other]));
            Assert.True(Owned([popup], popup, null, null));
            Assert.True(Owned([popup], null, popup, null));
            Assert.True(Owned([popup], null, parent, parent));
            Assert.False(Owned([popup], null, null, null));
            Assert.False(Owned([popup], null, other, parent));
            Assert.False(Owned([other], popup, parent, parent));
            Assert.False(Owned([popup, other], popup, parent, parent));
            Assert.False(Owned([], popup, parent, parent));
            Assert.False(Owned([popup], popup, parent, parent, page: true));
            Assert.False(Owned([popup], popup, parent, parent, child: true));
        });
        Test("海报墙文字命中必须保持完整对象顺序，关闭后不能再有轻关闭层", () =>
        {
            var text = new object();
            var page = new object();
            var overlay = new object();
            var other = new object();
            object[] original = [text, page];
            bool Matches(object[] hits, object? layer = null) => ProbeCaptureGuard.WallExitHits(original, hits, text, layer);
            Assert.True(Matches([text, page]));
            Assert.True(Matches([overlay, text, page], overlay));
            Assert.False(Matches([overlay, text, page]));
            Assert.False(Matches([other, text, page], overlay));
            Assert.False(Matches([overlay, text, other], overlay));
            Assert.False(Matches([overlay, other, text, page], overlay));
            Assert.False(Matches([text, page], overlay));
            Assert.False(ProbeCaptureGuard.WallExitHits([], [], text, null));
            Assert.False(ProbeCaptureGuard.WallExitHits([other, page], [other, page], text, null));
        });
        Test("流光按各自的候选位置取实屏像素，弹窗偏移和 125% 缩放只换算一次", () =>
        {
            ProbeCaptureGuard.ShimmerRegion[] cards = [new(4, 8, 40, 24), new(48, 8, 40, 24)];
            var bytes = new byte[120 * 40 * 4];
            int[] left = [15, 20, 25, 30, 35, 40, 45, 50, 55];
            int[] right = [70, 75, 80, 85, 90, 95, 100, 105, 110];
            for (var i = 0; i < left.Length; i++)
            {
                SetColor(bytes, 120, left[i], 12, 0x010203u + (uint)i);
                SetColor(bytes, 120, right[i], 12, 0x204080u + (uint)i);
            }
            var before = ProbeCaptureGuard.ReadShimmerLines(bytes, 120, 40, 1.25, 4, -4, cards);
            Assert.Equal(2, before.Length);
            Assert.True(before[0].Columns.SequenceEqual(left) && before[1].Columns.SequenceEqual(right));
            Assert.True(before.All(line => line.Y == 12));
            Assert.True(before[0].Sums.SequenceEqual(Enumerable.Range(6, 9)));
            Assert.True(before[1].Sums.SequenceEqual(Enumerable.Range(224, 9)));
            // 只让第一格扫动。若第二格误读第一格，静止对照也会被计为变化。
            foreach (var x in left) SetColor(bytes, 120, x, 12, 0xFFFFFFu);
            var after = ProbeCaptureGuard.ReadShimmerLines(bytes, 120, 40, 1.25, 4, -4, cards);
            Assert.True(after[0].Sums.All(sum => sum == 765));
            Assert.True(after[1].Sums.SequenceEqual(before[1].Sums));
        });
        Test("流光允许相邻与换行，拒绝重复、交叠、裁切、非有限位置和不完整帧", () =>
        {
            var bytes = new byte[120 * 80 * 4];
            var card = new ProbeCaptureGuard.ShimmerRegion(0, 0, 60, 40);
            var valid = ProbeCaptureGuard.ReadShimmerLines(bytes, 120, 80, 1, 0, 0,
                [card, card with { Left = 60 }, card with { Top = 40 }]);
            Assert.True(valid[0].Columns.SequenceEqual(valid[2].Columns) && valid[0].Y == 10 && valid[2].Y == 50);
            foreach (var invalid in new[]
            {
                card, card with { Left = 59 }, card with { Top = 39 }, card with { Left = 61 },
                card with { Top = 41 }, card with { Left = -1, Top = 40 }, card with { Top = -1, Left = 60 },
                card with { Left = 60, Width = 9 }, card with { Left = 60, Height = 3 },
                card with { Left = double.NaN }, card with { Top = double.PositiveInfinity }
            })
                Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.ReadShimmerLines(bytes, 120, 80, 1, 0, 0, [card, invalid]));
            foreach (var scale in new[] { double.NaN, double.PositiveInfinity, 0, -1 })
                Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.ReadShimmerLines(bytes, 120, 80, scale, 0, 0, [card]));
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.ReadShimmerLines(bytes, 120, 80, 1, 0, 0, []));
            Assert.Throws<ArgumentException>(() => ProbeCaptureGuard.ReadShimmerLines(bytes[..^1], 120, 80, 1, 0, 0, [card]));
        });
        Test("标题失焦后不能把仍是编辑底色的帧存作静止样本", () =>
        {
            foreach (var (editor, glass) in new[] { (0x16110Cu, 0x332B24u), (0xF6F3F1u, 0xECEAE8u) })
            {
                Assert.True(ProbeCaptureGuard.TitleFillMatches(editor, glass, true));
                Assert.False(ProbeCaptureGuard.TitleFillMatches(editor, glass, false));
                Assert.True(ProbeCaptureGuard.TitleFillMatches(glass + 0x020001u, glass, false));
                Assert.False(ProbeCaptureGuard.TitleFillMatches(glass, glass, true));
                foreach (var transition in new[] { 3u, 0x0300u, 0x040000u })
                    foreach (var focused in new[] { false, true })
                        Assert.False(ProbeCaptureGuard.TitleFillMatches(glass + transition, glass, focused));
            }
        });

        Test("预告表面以完整客户区居中，底栏和遮罩不随局部最大宽度偏移", () =>
        {
            ProbeCaptureGuard.RequireDialogWidth(1312, 145, 1022, 146, 1166, 1312);
            ProbeCaptureGuard.RequireDialogWidth(600, 0.5, 600, 1, 599, 600);
            // 1312 的主屏实测中，若设根层最大宽度 1080，表面会从 29 开始，左偏 116。
            foreach (var (left, width, start, end, mask) in new[]
            {
                (29d, 1022d, 30d, 1050d, 1312d), (145, 1022, 146, 1166, 1080), (145, 1022, 146, 1180, 1312),
                (145, 1022, 140, 1166, 1312), (-2, 1316, 10, 1302, 1312), (656, 0, 656, 656, 1312),
                (145, 1022, 300, 300, 1312), (double.NaN, 1022, 146, 1166, 1312)
            })
                Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireDialogWidth(1312, left, width, start, end, mask));
        });

        Test("海报主屏边界只接收完整遮罩且居中或让出标题栏的弹窗", () =>
        {
            ProbeCaptureGuard.RequireDialogHeight(980, 48, 12, 112, 756, 786, 867, 980);
            ProbeCaptureGuard.RequireDialogHeight(680, 48, 12, 60, 608, 580, 667, 680);
            ProbeCaptureGuard.RequireDialogHeight(560, 48, 12, 60, 480, 460, 539, 560);
            // 改前预告和编辑窗的顶边分别落在 21 和 0。还要拒绝底栏被裁、零高度、缺遮罩或放大后仍贴顶。
            foreach (var (window, top, height, start, end, mask) in new[]
            {
                (560d, 21d, 518d, 450d, 538d, 560d), (680, 0, 680, 598, 679, 680),
                (680, 60, 608, 580, 675, 680), (680, 60, 608, 580, 580, 680),
                (680, 60, 608, 580, 667, 608), (980, 60, 756, 730, 815, 980),
                (560, 60, 500, 470, 559, 560), (680, 60, double.NaN, 580, 667, 680)
            })
                Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireDialogHeight(window, 48, 12, top, height, start, end, mask));
        });

        Test("菜单截图不接收窗口以外、空或无效的菜单边界", () =>
        {
            ProbeCaptureGuard.RequireMenuBounds(0, 0, 1120, 900, 1120, 900);
            ProbeCaptureGuard.RequireMenuBounds(485.25, 43, 634.5, 440, 1120, 900);
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireMenuBounds(1001, 189, 124, 78, 1100, 900));
            foreach (var (x, y, w, h) in new[] { (485d, -290d, 130d, 348d), (-2, 0, 130, 348), (300, 800, 130, 348),
                (1000, 100, 130, 348), (10, 10, 0, 348), (10, 20, 180, 0), (double.NaN, 0, 10, 10) })
                Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireMenuBounds(x, y, w, h, 1120, 900));
        });

        Test("缩放连续帧：完整彩条通过，右边和底边一帧露底必须失败", () =>
        {
            var bytes = Bars();
            Assert.Equal(0, CompositionProbePixels.ResizeErrors(bytes, 120, 80));
            for (var y = 0; y < 80; y++)
                Array.Clear(bytes, (y * 120 + 115) * 4, 5 * 4);
            Assert.True(CompositionProbePixels.ResizeErrors(bytes, 120, 80) > 0);
            bytes = Bars();
            Array.Clear(bytes, 76 * 120 * 4, 4 * 120 * 4);
            Assert.True(CompositionProbePixels.ResizeErrors(bytes, 120, 80) > 0);
        });
        Test("缩放连续帧：裁切和无效采样不能冒充完整画面", () =>
        {
            var bytes = Bars();
            var original = (byte[])bytes.Clone();
            for (var y = 0; y < 80; y++)
                for (var x = 0; x < 120; x++)
                    Array.Copy(original, (y * 120 + x / 2) * 4, bytes, (y * 120 + x) * 4, 4);
            Assert.True(CompositionProbePixels.ResizeErrors(bytes, 120, 80) > 0);
            Assert.Throws<ArgumentException>(() => CompositionProbePixels.ResizeErrors([], 120, 80));
        });
        Test("缩放连续帧：客户区右边或下边露出窗口底色必须失败", () =>
        {
            foreach (var (background, staleStrip) in new[]
            {
                (0x0016110Cu, 0x00332211u),
                (0x00FFFFFFu, 0x00CCBB99u)
            })
            {
                var bytes = Bars();
                for (var y = 0; y < 80; y++)
                    for (var x = 116; x < 120; x++)
                        SetColor(bytes, 120, x, y, background);
                Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireFreshEdges(bytes, 120, 80, background));
                bytes = Bars();
                for (var y = 76; y < 80; y++)
                    for (var x = 0; x < 120; x++)
                        SetColor(bytes, 120, x, y, background);
                Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireFreshEdges(bytes, 120, 80, background));
                var current = Bars();
                for (var y = 0; y < 80; y++)
                    for (var x = 116; x < 120; x++)
                        SetColor(current, 120, x, y, staleStrip);
                ProbeCaptureGuard.RequireFreshEdges(current, 120, 80, background);
            }
        });
        Test("缩放实验：仅局部摆放允许露底，整帧、全空和尺寸错误拒绝", () =>
        {
            const uint background = 0x0016110Cu;
            var bytes = Bars();
            ProbeCaptureGuard.RequireScalingSample(bytes, 120, 80, background, true);
            for (var y = 0; y < 80; y++)
                for (var x = 0; x < 120; x++)
                    if (x >= 60 || y >= 40) SetColor(bytes, 120, x, y, background);
            ProbeCaptureGuard.RequireScalingSample(bytes, 120, 80, background, false);
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireScalingSample(bytes, 120, 80, background, true));
            for (var y = 0; y < 40; y++)
                for (var x = 0; x < 60; x++) SetColor(bytes, 120, x, y, background);
            foreach (var full in new[] { false, true })
                Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireScalingSample(bytes, 120, 80, background, full));
            ProbeCaptureGuard.RequireIslandSize(1100, 900, 1100, 900);
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireIslandSize(1100, 900, 1084, 900));
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireIslandSize(1100, 900, 1100, 892));
        });
        Test("设置实窗：标题栏可占一行，不能接受错宽、错高、空白或截断的画面", () =>
        {
            var bytes = Bars();
            ProbeCaptureGuard.RequireSettingsFrame(bytes, 120, 80, 120, 80);
            ProbeCaptureGuard.RequireSettingsFrame(bytes, 120, 80, 120, 79);
            // 非透明设置窗的右侧和底部本身就是窗口色。内容完整时用根尺寸与中心像素区分空白。
            const uint window = 0x16110C;
            for (var y = 0; y < 80; y++)
                for (var x = 0; x < 120; x++)
                    if (x >= 100 || y >= 68) SetColor(bytes, 120, x, y, window);
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireFreshEdges(bytes, 120, 80, window));
            ProbeCaptureGuard.RequireSettingsFrame(bytes, 120, 80, 120, 79);
            foreach (var (width, height) in new[] { (119, 80), (120, 78), (120, 81) })
                Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireSettingsFrame(bytes, 120, 80, width, height));
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireSettingsFrame(new byte[bytes.Length], 120, 80, 120, 79));
            Assert.Throws<ArgumentException>(() => ProbeCaptureGuard.RequireSettingsFrame([], 120, 80, 120, 80));
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireIslandSize(120, 80, 120, 79));
        });
        Test("缩放连续帧：整页纯色时边缘同色不算露底", () =>
        {
            // 详情页背景就是窗口色：边缘和内侧都是同一种深色时，分不出「露底」和「页面纯色」，
            // 交给 RequireIslandSize 兜底，不能误杀正常页面的截图。
            var bytes = new byte[120 * 80 * 4];
            for (var y = 0; y < 80; y++)
                for (var x = 0; x < 120; x++)
                    SetColor(bytes, 120, x, y, 0x0016110Cu);
            ProbeCaptureGuard.RequireFreshEdges(bytes, 120, 80, 0x0016110Cu);
        });
        Test("独占预览扣掉底排隐藏与片尾按钮后仍须新增亮字", () =>
        {
            // 实屏取样：none/short 悬停时底排按钮和倍速尺收起，总亮像素会下降；
            // 扣掉片尾按钮净增量后，三场都保留 ≥24 个预览亮像素。
            Assert.True(ProbeCaptureGuard.PreviewInkVisible(746, 1428, 722));
            Assert.True(ProbeCaptureGuard.PreviewInkVisible(1004, 1686, 755));
            Assert.True(ProbeCaptureGuard.PreviewInkVisible(918, 1600, 2916));
            // 预览缺失、悬停无变化或按钮随悬停消失都不能通过。
            Assert.False(ProbeCaptureGuard.PreviewInkVisible(746, 1428, 682));
            Assert.False(ProbeCaptureGuard.PreviewInkVisible(1004, 1686, 682));
            Assert.False(ProbeCaptureGuard.PreviewInkVisible(746, 1428, 1428));
            Assert.False(ProbeCaptureGuard.PreviewInkVisible(746, 1428, 40));
        });
        Test("合成像素：BGRA转换保持RGB和COLORREF顺序", () =>
        {
            byte[] bytes = [0x33, 0x22, 0x11, 0x00, 0x66, 0x55, 0x44, 0xFF];
            Assert.Equal(0x332211u, CompositionProbePixels.ColorRef(bytes, 2, 1, 0, 0));
            Assert.Equal("#112233", CompositionProbePixels.Rgb(bytes, 2, 1, 0, 0));
            Assert.Equal("#445566", CompositionProbePixels.Rgb(bytes, 2, 1, 1, 0));
        });
        Test("合成像素：顶部向下布局和末行末列正确", () =>
        {
            byte[] bytes = [0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0];
            Assert.Equal("#FF0000", CompositionProbePixels.Rgb(bytes, 2, 2, 0, 0));
            Assert.Equal("#00FF00", CompositionProbePixels.Rgb(bytes, 2, 2, 1, 0));
            Assert.Equal("#0000FF", CompositionProbePixels.Rgb(bytes, 2, 2, 0, 1));
            Assert.Equal("#FFFFFF", CompositionProbePixels.Rgb(bytes, 2, 2, 1, 1));
        });
        Test("合成像素：完整数据尺寸必须准确，不接受截断或多余像素", () =>
        {
            Assert.Throws<ArgumentException>(() => CompositionProbePixels.ColorRef(new byte[3], 1, 1, 0, 0));
            Assert.Throws<ArgumentException>(() => CompositionProbePixels.ColorRef(new byte[8], 1, 1, 0, 0));
            Assert.Throws<ArgumentException>(() => CompositionProbePixels.ColorRef([], 0, 1, 0, 0));
        });
        Test("合成像素：采样点越界和尺寸溢出明确失败", () =>
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => CompositionProbePixels.ColorRef(new byte[4], 1, 1, -1, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => CompositionProbePixels.ColorRef(new byte[4], 1, 1, 0, 1));
            Assert.Throws<OverflowException>(() => CompositionProbePixels.ColorRef([], int.MaxValue, 2, 0, 0));
        });
        Test("合成像素：真实采样只捕一次且保防遮挡和原超时", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            Assert.NotNull(root);
            var source = File.ReadAllText(Path.Combine(root!.FullName, "src/Momoka.Shell/CompositionPlaybackProbe.cs"));
            var start = source.IndexOf("    private static string SampleFrame(", StringComparison.Ordinal);
            var end = source.IndexOf("    /// <summary>", start + 10, StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start);
            var method = source[start..end];
            Assert.Equal(1, method.Split("CapturePixels(window)", StringSplitOptions.None).Length - 1);
            Assert.False(method.Contains("Native.GetPixel", StringComparison.Ordinal));
            Assert.Contains("frame.RgbAt(spot.X, spot.Y)", method);
            Assert.Contains("CancellationTokenSource(TimeSpan.FromSeconds(120))", source);
            var pixels = File.ReadAllText(Path.Combine(root.FullName, "src/Momoka.Shell/CompositionPlaybackProbe.Pixels.cs"));
            // 默认仍拒绝其他顶层窗口，Shell截图的WinUI弹窗例外由真实守卫反例覆盖。
            Assert.Contains("Native.GetAncestor(under, Native.GaRoot) != handle", pixels);
            Assert.Contains("bool allowOwnedPopups = false", pixels);
            var settings = pixels[pixels.IndexOf("Task SaveSettingsScreenAsync(", StringComparison.Ordinal)..];
            settings = settings[..settings.IndexOf("await EncodeAsync(", StringComparison.Ordinal)];
            Assert.Contains("bool allowOwnedPopups = false", settings);
            Assert.Contains("ProbeCaptureGuard.RequireSettingsFrame(", settings);
            Assert.Contains("validateEdges: false, allowOwnedPopups", settings);
            foreach (var view in new[] { "SettingsOpening", "SettingsAppearance" })
            {
                var route = File.ReadAllText(Path.Combine(root.FullName, $"src/Momoka.Shell/ShellNavigationProbe.{view}.cs"));
                Assert.Contains("CompositionPlaybackProbe.SaveSettingsScreenAsync(window.Handle,", route);
                Assert.DoesNotContain("CompositionPlaybackProbe.SaveScreenAsync(window.Handle,", route);
            }
            Assert.Contains("像素探针窗口被遮挡或移到屏外", pixels);
        });
    }

    private static byte[] Bars()
    {
        uint[] colors = [0xFF0000, 0x00FF00, 0xFFFF00, 0x0000FF, 0xFF00FF, 0x00FFFF];
        var bytes = new byte[120 * 80 * 4];
        for (var y = 0; y < 80; y++)
            for (var x = 0; x < 120; x++)
            {
                var color = colors[x / 20];
                var offset = (y * 120 + x) * 4;
                bytes[offset] = (byte)color;
                bytes[offset + 1] = (byte)(color >> 8);
                bytes[offset + 2] = (byte)(color >> 16);
            }
        return bytes;
    }

    private static void SetColor(byte[] bytes, int width, int column, int row, uint color)
    {
        var index = (row * width + column) * 4;
        bytes[index] = (byte)(color >> 16);
        bytes[index + 1] = (byte)(color >> 8);
        bytes[index + 2] = (byte)color;
    }
}
