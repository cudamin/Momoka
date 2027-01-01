using System.Buffers.Binary;
using System.IO.Compression;

namespace Momoka.Shell;

/// <summary>可逐帧识别的匿名原生 RGBA 片源。六种主色、方向标记及四周同色边都在 APNG 内。</summary>
internal static class PosterMotionFixture
{
    internal const int Width = 160;
    internal const int Height = 240;
    internal const int DelayMs = 50;
    internal static ReadOnlySpan<uint> Colors => [0xC23C5AFF, 0x218863FF, 0x3A65CAFF, 0xD89327FF, 0x8532B1FF, 0x2198B5FF];

    internal static byte[] Create()
    {
        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var header = new byte[13];
        Dimensions(header);
        header[8] = 8;
        header[9] = 6;
        Chunk(png, "IHDR"u8, header);
        var ac = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(ac, Colors.Length);
        Chunk(png, "acTL"u8, ac);
        var sequence = 0;
        for (var index = 0; index < Colors.Length; index++)
        {
            var control = new byte[26];
            BinaryPrimitives.WriteInt32BigEndian(control, sequence++);
            Dimensions(control.AsSpan(4));
            BinaryPrimitives.WriteUInt16BigEndian(control.AsSpan(20), DelayMs);
            BinaryPrimitives.WriteUInt16BigEndian(control.AsSpan(22), 1000);
            Chunk(png, "fcTL"u8, control);
            using var compressed = new MemoryStream();
            if (index != 0)
            {
                var frame = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(frame, sequence++);
                compressed.Write(frame);
            }
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                var row = new byte[1 + Width * 4];
                for (var y = 0; y < Height; y++)
                {
                    for (var x = 0; x < Width; x++)
                    {
                        var rgba = x is >= 24 and < 56 && y is >= 44 and < 76 ? 0xF6F4EDFF
                            : x is >= 104 and < 136 && y is >= 164 and < 196 ? 0x1E2432FF : Colors[index];
                        BinaryPrimitives.WriteUInt32BigEndian(row.AsSpan(1 + x * 4), rgba);
                    }
                    zlib.Write(row);
                }
            }
            Chunk(png, index == 0 ? "IDAT"u8 : "fdAT"u8, compressed.ToArray());
        }
        Chunk(png, "IEND"u8, []);
        return png.ToArray();

        static void Dimensions(Span<byte> target)
        {
            BinaryPrimitives.WriteInt32BigEndian(target, Width);
            BinaryPrimitives.WriteInt32BigEndian(target[4..], Height);
        }
    }

    private static void Chunk(Stream target, ReadOnlySpan<byte> name, byte[] data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        target.Write(word);
        target.Write(name);
        target.Write(data);
        var crc = uint.MaxValue;
        foreach (var value in name) Update(value);
        foreach (var value in data) Update(value);
        BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
        target.Write(word);

        void Update(byte value)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xEDB88320u);
        }
    }

    internal static int FrameIndex(uint rgb)
    {
        for (var i = 0; i < Colors.Length; i++)
            if (Matches(rgb, Colors[i] >> 8)) return i;
        return -1;
    }

    // 聚焦卡的底图有一层遮罩。以两处方向标记回算这种遮罩下的帧色，避免误取中央的播放键。
    internal static int FocusedFrame(uint left, uint right, uint bright, uint dark)
    {
        if (!Matches(left, right)) return -1;
        for (var i = 0; i < Colors.Length; i++)
        {
            var matches = true;
            for (var shift = 0; shift <= 16; shift += 8)
            {
                int Channel(uint rgb) => (int)(rgb >> shift & 255);
                var scale = (double)(Channel(bright) - Channel(dark)) / (Channel(0xF6F4ED) - Channel(0x1E2432));
                var expected = Channel(dark) + (Channel(Colors[i] >> 8) - Channel(0x1E2432)) * scale;
                if (scale is < .31 or > .86 || Math.Abs(Channel(left) - expected) > 8 || Math.Abs(Channel(right) - expected) > 8)
                    matches = false;
            }
            if (matches) return i;
        }
        return -1;
    }

    internal static bool RetainedFrame(int index, int? observed = null, double elapsedMs = 0) =>
        index >= 0 && index < Colors.Length && (observed is null || observed > 0 && observed < Colors.Length - 1
            && elapsedMs is >= 0 and < DelayMs && (index == observed || index == observed + 1));

    // Task.Delay 会丢弃不足一毫秒的尾数。重新读取相对于换档时刻的剩余时间，不提前取样。
    internal static int Remaining(int offsetMs, double elapsedMs) => Math.Max(0, (int)Math.Ceiling(offsetMs - elapsedMs));

    // 两张相邻卡可能差一个物理像素。避开图标和外圈，取圆心左侧 14 DIP 附近的中位数。
    internal static uint ButtonTint(byte[] pixels, int width, int height, double scale)
    {
        if (!double.IsFinite(scale) || scale < 1 || width < 40 * scale || height < 40 * scale
            || pixels.LongLength != (long)width * height * 4) throw new ArgumentException("缺少完整播放键");
        var cx = (width + 1) / 2 - (int)Math.Round(14 * scale);
        var cy = height / 2;
        Span<byte> samples = stackalloc byte[25];
        uint result = 0;
        for (var channel = 0; channel < 3; channel++)
        {
            var n = 0;
            for (var y = cy - 2; y <= cy + 2; y++)
                for (var x = cx - 2; x <= cx + 2; x++)
                    samples[n++] = pixels[4 * (width * y + x) + channel];
            samples.Sort();
            result |= (uint)samples[12] << (8 * channel);
        }
        return result;
    }

    // 48 DIP 圆形播放键的内圈。两次均已回首图时，按键下的底色也应相同。
    internal static (int Pixels, int Peak, int OverTolerance) ButtonDifference(
        byte[] first, byte[] current, int width, int height, double scale)
    {
        var radius = 20 * scale;
        if (!double.IsFinite(radius) || scale < 1 || width < Math.Ceiling(radius) * 2 || height < Math.Ceiling(radius) * 2
            || first.LongLength != (long)width * height * 4 || current.Length != first.Length)
            throw new ArgumentException("聚焦播放键缺少完整画面");
        var cx = (width + 1) / 2;
        var cy = (height + 1) / 2;
        var reach = (int)Math.Ceiling(radius);
        int pixels = 0, peak = 0, over = 0;
        for (var y = cy - reach; y < cy + reach; y++)
        {
            for (var x = cx - reach; x < cx + reach; x++)
            {
                var dx = x + .5 - cx;
                var dy = y + .5 - cy;
                if (dx * dx + dy * dy > radius * radius) continue;
                var offset = 4 * (y * width + x);
                var maximum = 0;
                for (var k = offset; k < offset + 3; k++) maximum = Math.Max(maximum, Math.Abs(first[k] - current[k]));
                pixels++;
                peak = Math.Max(peak, maximum);
                if (maximum > 8) over++;
            }
        }
        return (pixels, peak, over);
    }

    // 两侧各留 35，六列之间五段 16。用预先独立算出的取整结果，不调用被测布局代码。
    internal static bool Resized(int client, double surfaceWidth, double surfaceHeight,
        double imageWidth, double imageHeight, double visible, double scale)
    {
        var (expectedWidth, expectedHeight) = client switch
        {
            1094 => (157, 236),
            1106 => (159, 238),
            _ => (0, 0)
        };
        // UniformToFill 保持片源比例。比较完整的外层裁切框，另验内容填满而无变形。
        var fill = Math.Max(surfaceWidth / Width, surfaceHeight / Height);
        return expectedWidth > 0 && scale > 0 && double.IsFinite(scale)
            && Math.Abs(surfaceWidth - expectedWidth) < 1 && Math.Abs(surfaceHeight - expectedHeight) < 1
            && (scale != 1 || surfaceWidth == expectedWidth && surfaceHeight == expectedHeight)
            && Math.Abs(imageWidth - Width * fill) < .001 && Math.Abs(imageHeight - Height * fill) < .001
            && Math.Abs(surfaceWidth * surfaceHeight - visible) < 1;
    }

    internal static (int Index, uint Rgb, uint Left, uint Right, uint TopLeft, uint BottomRight, uint Corner, bool Valid)
        Sample(byte[] bytes, int width, int height)
    {
        if (width <= 20 || height <= 20 || bytes.LongLength != (long)width * height * 4)
            throw new ArgumentException("海报帧尺寸与像素数不符");
        var rgb = At(.5, .5);
        var index = FrameIndex(rgb);
        var left = At(.04, .5);
        var right = At(.96, .5);
        var topLeft = At(.25, .25);
        var bottomRight = At(.75, .75);
        var corner = At(0, 0);
        var valid = index >= 0 && Matches(left, rgb) && Matches(right, rgb)
            && Matches(topLeft, 0xF6F4ED) && Matches(bottomRight, 0x1E2432) && !Matches(corner, rgb);
        return (index, rgb, left, right, topLeft, bottomRight, corner, valid);

        uint At(double x, double y)
        {
            var offset = ((int)Math.Round(y * (height - 1)) * width + (int)Math.Round(x * (width - 1))) * 4;
            return (uint)(bytes[offset] | bytes[offset + 1] << 8 | bytes[offset + 2] << 16);
        }
    }

    internal static bool Matches(uint rgb, uint expected)
    {
        for (var shift = 0; shift <= 16; shift += 8)
            if (Math.Abs((int)((rgb >> shift) & 255) - (int)((expected >> shift) & 255)) > 8) return false;
        return true;
    }

    internal static bool Ordered(IReadOnlyList<int> frames, bool animated)
    {
        if (frames.Count == 0 || frames.Any(x => x < 0 || x >= Colors.Length)) return false;
        if (!animated) return frames.All(x => x == 0);
        var changes = 0;
        for (var i = 1; i < frames.Count; i++)
        {
            if (frames[i] == frames[i - 1]) continue;
            if (frames[i] != (frames[i - 1] + 1) % Colors.Length) return false;
            changes++;
        }
        return changes >= 2 * Colors.Length;
    }
}

// 主窗口失活时，XAML 可能仍向 FocusManager 报告键盘焦点。用实屏另记遮罩、未遮罩和无法辨认的样本。
internal sealed class PosterFocusSearch
{
    public int[] Masked { get; } = new int[PosterMotionFixture.Colors.Length];
    public int[] Clear { get; } = new int[PosterMotionFixture.Colors.Length];
    public int Unknown { get; private set; }
    public int Inactive { get; private set; }

    internal void Observe(bool foreground, int masked, int clear)
    {
        if (!foreground) Inactive++;
        if ((uint)masked < Masked.Length) Masked[masked]++;
        else if ((uint)clear < Clear.Length) Clear[clear]++;
        else Unknown++;
    }
}

internal sealed record PosterMotionRead(string Id, string ActualPath, string? FallbackReason, int DecodedFrames,
    int PaintedFrames, long FirstPaintedAt, long ReservedBytes, int ReusedFrames = 0)
{
    public int Starts { get; init; }
    public int Stops { get; init; }
    public long LayerAt { get; init; }
    public string? End { get; init; }
    public string? LayerFallback { get; init; }
    public bool Layer { get; init; }
    public int CompositionFrames { get; init; }

    // 合成不造位图帧数。只证明在该窗内由同一次实际启动接管，静止或乱序另由实屏与队列核对。
    internal bool ComposedUntil(PosterMotionRead end, long startQpc)
    {
        var count = PosterMotionFixture.Colors.Length;
        var layerCost = 4 * (54 + 4L * PosterMotionFixture.Width * (PosterMotionFixture.Height + 2) * count);
        return this == (end with { CompositionFrames = CompositionFrames }) && end.CompositionFrames > CompositionFrames
            && CompositionFrames > 0 && Layer && ActualPath == "Composition" && FallbackReason is null && LayerFallback is null
            && Starts > 0 && Stops == Starts - 1 && FirstPaintedAt > 0 && FirstPaintedAt < LayerAt && LayerAt <= startQpc
            && DecodedFrames == count && ReusedFrames >= 0 && PaintedFrames == Ready
            && ReservedBytes == layerCost + (count + 1) * FrameBytes;
    }

    // 旧兼容值切换期间仍会提交合成帧。跨等待比较资源和启动回执，不能要求帧计数静止。
    internal bool AfterCompositionSwitch(string expected, PosterMotionRead immediate, PosterMotionRead end, long readyQpc, bool hot) =>
        Id == expected && immediate.Id == expected && ComposedUntil(end, readyQpc)
        && (!hot || immediate.ComposedUntil(this, readyQpc));

    // 两条路径均允许有一帧已就绪。复用须来自完整的第一轮，不能计为重新解码。
    private const long FrameBytes = 4L * PosterMotionFixture.Width * PosterMotionFixture.Height;
    private long Ready => (long)DecodedFrames + ReusedFrames;
    private bool ValidBitmap => !Layer && Starts == Stops && ActualPath == "WriteableBitmap" && FallbackReason is null && FirstPaintedAt > 0
        && PaintedFrames > 0 && Ready - PaintedFrames is 0 or 1 && DecodedFrames > 0 && ReusedFrames >= 0
        && (ReservedBytes == 4 * FrameBytes && ReusedFrames == 0
            || ReservedBytes == (PosterMotionFixture.Colors.Length + 1) * FrameBytes
                && DecodedFrames == Math.Min(Ready, PosterMotionFixture.Colors.Length));

    internal bool AfterSwitch(string expected, PosterMotionRead immediate, PosterMotionRead end,
        bool animated, bool hasLayer, bool original)
    {
        if (Id != expected || Id != immediate.Id || Id != end.Id || hasLayer || immediate.FallbackReason is not null) return false;
        if (!animated)
            return original && ActualPath == "Static" && ReservedBytes == 0 && this == immediate && this == end;
        if (original || !ValidUntil(end, true, FirstPaintedAt)) return false;
        // 从静图恢复需要异步解码。已有位图不能因切换 GPU 而重新初始化。
        return immediate.ActualPath == "Static" || immediate.ValidBitmap && immediate.FirstPaintedAt == FirstPaintedAt
            && immediate.PaintedFrames <= PaintedFrames && immediate.DecodedFrames <= DecodedFrames
            && immediate.ReusedFrames <= ReusedFrames && immediate.ReservedBytes == ReservedBytes;
    }

    internal bool ValidUntil(PosterMotionRead end, bool animated, long startQpc)
    {
        if (!animated)
            return ActualPath == "Static" && FallbackReason is null && FirstPaintedAt == 0 && ReservedBytes == 0
                && PaintedFrames == 0 && DecodedFrames == 0 && ReusedFrames == 0 && this == end;
        return Id == end.Id && ValidBitmap && end.ValidBitmap && FirstPaintedAt == end.FirstPaintedAt
            && FirstPaintedAt <= startQpc && end.PaintedFrames > PaintedFrames && end.Ready > Ready
            && end.ReservedBytes == ReservedBytes && end.DecodedFrames >= DecodedFrames && end.ReusedFrames >= ReusedFrames;
    }
}
