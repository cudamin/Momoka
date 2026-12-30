using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Momoka.Shell.Interop;
using Momoka.Shell.Windowing;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Momoka.Shell;

internal static partial class CompositionPlaybackProbe
{
    internal sealed record ResizeScreenFrame(int Width, int Height, byte[] Bytes, bool Stable, long At)
    {
        internal int Errors => Bytes.Length == 0 ? 0 : CompositionProbePixels.ResizeErrors(Bytes, Width, Height);
        internal Task SaveAsync(string path) => EncodeAsync(new ScreenPixels(Width, Height, Bytes), path);
    }

    // Motion screen ROI capture; source-linked tests replace only native bounds/BitBlt/encoder endpoints.
    internal sealed record MotionScreenFrame(ResizeScreenFrame Pixels, MotionCaptureBounds Bounds, MotionCaptureRegion? Region)
    {
        internal MotionCaptureDiagnostic? Diagnostic { get; init; }
        internal Task SaveAsync(string path) => Pixels.SaveAsync(path);
    }

    internal sealed record MotionCaptureDiagnostic(int BeforeLeft, int BeforeTop, int BeforeWidth, int BeforeHeight,
        int AfterLeft, int AfterTop, int AfterWidth, int AfterHeight, int OriginX, int OriginY, int Width, int Height,
        double ReadBoundsMs, double GuardMs, double CopyMs, double AfterBoundsMs,
        int Gen0Collections, int Gen1Collections, int Gen2Collections);

    internal static MotionScreenFrame CaptureMotionFrame(IntPtr handle, long at, MotionCaptureRegion? region,
        MotionFrameBuffers? buffers = null)
    {
        var gen0 = GC.CollectionCount(0);
        var gen1 = GC.CollectionCount(1);
        var gen2 = GC.CollectionCount(2);
        var started = Stopwatch.GetTimestamp();
        var before = ReadScreenClientRect(handle);
        var bounds = MotionCaptureBounds.Create(before.Left, before.Top, before.Width, before.Height, region?.Area);
        var readBoundsAt = Stopwatch.GetTimestamp();
        // Retain whole-client ownership and additionally guard the actual sampled ROI.
        GuardVisible(handle, before.Left, before.Top, before.Width, before.Height);
        GuardVisible(handle, bounds.ScreenLeft, bounds.ScreenTop, bounds.Width, bounds.Height);
        var guardedAt = Stopwatch.GetTimestamp();
        ScreenPixels screen;
        try { screen = CopyScreen(bounds.ScreenLeft, bounds.ScreenTop, bounds.Width, bounds.Height, buffers); }
        catch (InvalidOperationException) when (!SameRect(before, ReadScreenClientRect(handle)))
        {
            return new(new(bounds.Width, bounds.Height, [], false, at), bounds, region);
        }
        var copiedAt = Stopwatch.GetTimestamp();
        var after = ReadScreenClientRect(handle);
        var afterBoundsAt = Stopwatch.GetTimestamp();
        var stable = SameRect(before, after) && screen.OriginX == bounds.ScreenLeft && screen.OriginY == bounds.ScreenTop
            && screen.Width == bounds.Width && screen.Height == bounds.Height;
        return new(new(screen.Width, screen.Height, screen.Bytes, stable, at), bounds, region)
        {
            Diagnostic = new(before.Left, before.Top, before.Width, before.Height,
                after.Left, after.Top, after.Width, after.Height, screen.OriginX, screen.OriginY, screen.Width, screen.Height,
                Stopwatch.GetElapsedTime(started, readBoundsAt).TotalMilliseconds,
                Stopwatch.GetElapsedTime(readBoundsAt, guardedAt).TotalMilliseconds,
                Stopwatch.GetElapsedTime(guardedAt, copiedAt).TotalMilliseconds,
                Stopwatch.GetElapsedTime(copiedAt, afterBoundsAt).TotalMilliseconds,
                GC.CollectionCount(0) - gen0, GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2)
        };
    }

    private static NativeRect ReadScreenClientRect(IntPtr handle)
    {
        if (!Native.GetClientRect(handle, out var client) || client.Width <= 0 || client.Height <= 0)
            throw new InvalidOperationException("动效采屏无法读取实际客户区");
        var origin = new NativePoint();
        if (!Native.ClientToScreen(handle, ref origin))
            throw new InvalidOperationException("动效采屏无法定位实际客户区");
        return new NativeRect
        {
            Left = origin.X,
            Top = origin.Y,
            Right = checked(origin.X + client.Width),
            Bottom = checked(origin.Y + client.Height)
        };
    }
    // End motion screen ROI capture.

    internal static ResizeScreenFrame CaptureResizeFrame(IntPtr handle, long at)
    {
        var before = VideoFrameOverlay.ClientRect(handle);
        ScreenPixels screen;
        try { screen = CapturePixels(handle); }
        catch (InvalidOperationException) when (!SameRect(before, VideoFrameOverlay.ClientRect(handle)))
        {
            return new(before.Width, before.Height, [], false, at);
        }
        var after = VideoFrameOverlay.ClientRect(handle);
        var stable = before.Left == after.Left && before.Top == after.Top
            && before.Width == after.Width && before.Height == after.Height
            && screen.OriginX == before.Left && screen.OriginY == before.Top
            && screen.Width == after.Width && screen.Height == after.Height;
        return new(screen.Width, screen.Height, screen.Bytes, stable, at);
    }

    private static bool SameRect(NativeRect left, NativeRect right) => left.Left == right.Left
        && left.Top == right.Top && left.Width == right.Width && left.Height == right.Height;

    internal static async Task SaveScreenAsync(HostWindow window, string file, bool validateEdges = true, bool allowOwnedPopups = false,
        MotionImageWrites? deferred = null)
    {
        // 实屏取样：显示器状态、四个取样点归属和客户区右边／下边露底都在 CapturePixels 里判，判定失败时
        // 一个字节都不写出去，不会留下伪装成有效证据的 PNG。XAML 层的两条（未声明的弹层、XAML 岛尺寸没跟上
        // 客户区）只有拿到 XamlRoot 才判得出，归 ShellNavigationProbe.SaveProbeScreenAsync —— 外壳页面的新
        // 截图走那一个，别直接调这里。
        // 外壳页面的背景就是 EgWindowBrush（= Colors.Window = EraseColorRef），整页纯色时边缘校验分不出
        // 「页面底色」和「露出的窗口底色」，探针会显式传 validateEdges: false，尺寸由 RequireIslandSize 兜底。
        var screen = CapturePixels(window.Handle, window.EraseColorRef, validateEdges, allowOwnedPopups);
        if (deferred is null) await EncodeAsync(screen, file);
        else deferred.Add(() => EncodeAsync(screen, file));
    }

    /// <summary>框架设置窗口与原生播放窗口共用实际客户区、遮挡守卫和屏幕取样。</summary>
    internal static async Task SaveScreenAsync(IntPtr handle, string file, bool allowOwnedPopups = false)
    {
        var screen = CapturePixels(handle, 0x0016110Cu, validateEdges: true, allowOwnedPopups);
        await EncodeAsync(screen, file);
    }

    // Retained-frame edge evidence; compile-linked verbatim with capture/encoding boundary substitutes.
    internal static async Task<string> ReadEdgeEvidenceAsync(HostWindow window, string file, Action<string> write)
    {
        var frame = CapturePixels(window);
        var read = new char[4];
        var owned = true;
        var positions = new[] { 0.08, 0.25, 0.75, 0.92 };
        for (var index = 0; index < positions.Length; index++)
        {
            var column = (int)Math.Round((frame.Width - 1) * positions[index]);
            var row = (int)Math.Round((frame.Height - 1) * 0.4);
            var point = new NativePoint { X = frame.OriginX + column, Y = frame.OriginY + row };
            var under = Native.WindowFromPoint(point);
            var root = Native.GetAncestor(under, Native.GaRoot);
            var thread = Native.GetWindowThreadProcessId(under, out var process);
            var name = new char[256];
            var length = under == IntPtr.Zero ? 0 : Native.GetClassName(under, name, name.Length);
            read[index] = frame.At(positions[index], 0.4);
            owned &= root == window.Handle && process == (uint)Environment.ProcessId;
            write($"保留帧采样：客户区={column},{row}，屏幕={point.X},{point.Y}，RGB={frame.RgbAt(column, row)}"
                + $"，颜色={read[index]}，命中=0x{under:X}，根=0x{root:X}，PID={process}，线程={thread}"
                + $"，类={new string(name, 0, Math.Max(0, length))}，前台=0x{Native.GetForegroundWindow():X}");
        }
        // 失败帧也先保存；颜色、RGB 与 PNG 必须来自同一份捕获，不能重新采一次洗掉遮挡。
        await EncodeAsync(frame, file);
        write($"保留帧证据：{file}，客户区={frame.Width}x{frame.Height}，颜色={new string(read)}，归属={owned}");
        if (!owned) throw new InvalidOperationException("保留帧实际采样点被遮挡或不属于本次窗口；已保留同帧证据");
        return new string(read);
    }

    /// <summary>
    /// 整窗取样（含系统标题栏）。标题栏图标、窗口标题这类只在非客户区画的东西，客户区取样看不到 ——
    /// 「左上角那颗图标没有了」这条只能靠这一张。
    /// <para>
    /// 给独立顶层弹窗（字幕窗这类自己一扇 HWND 的浮层）用。它不走主窗口的客户区边沿检查：那扇窗的底色
    /// 不是本程序的基色，右边／下边本来就可能是它自己的面色。调用方须先核对目标 HWND 属于本进程、且确实是
    /// 要拍的那扇窗（见 <c>SaveFnNasSubtitleDialogScreenAsync</c>）。
    /// </para>
    /// </summary>
    internal static async Task SaveWindowScreenAsync(IntPtr handle, string file)
    {
        var screen = CaptureWindowPixels(handle);
        await EncodeAsync(screen, file);
    }

    private static async Task EncodeAsync(ScreenPixels screen, string file)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            (uint)screen.Width, (uint)screen.Height, 96, 96, screen.Bytes);
        await encoder.FlushAsync();
        stream.Seek(0);
        using var output = File.Create(file);
        await stream.AsStreamForRead().CopyToAsync(output);
    }

    // The settings page intentionally paints the theme's window color in its bottom and right gutters.
    internal static async Task SaveSettingsScreenAsync(IntPtr handle, Microsoft.UI.Xaml.FrameworkElement root, string file,
        bool allowOwnedPopups = false)
    {
        var scale = root.XamlRoot.RasterizationScale;
        var frame = CapturePixels(handle, 0x0016110Cu, validateEdges: false, allowOwnedPopups);
        ProbeCaptureGuard.RequireSettingsFrame(frame.Bytes, frame.Width, frame.Height,
            (int)Math.Round(root.ActualWidth * scale), (int)Math.Round(root.ActualHeight * scale));
        await EncodeAsync(frame, file);
    }

    /// <summary>深色界面中指定文字矩形的亮像素数；只检查实际呈现，不用控件尺寸冒充已画出文字。</summary>
    internal static int BrightPixels(HostWindow window, Windows.Foundation.Rect bounds) => BrightPixels(window.Handle, bounds);

    internal static int BrightPixels(IntPtr handle, Windows.Foundation.Rect bounds)
    {
        var screen = CapturePixels(handle);
        var left = (int)Math.Floor(bounds.Left);
        var top = (int)Math.Floor(bounds.Top);
        var right = (int)Math.Ceiling(bounds.Right);
        var bottom = (int)Math.Ceiling(bounds.Bottom);
        if (left < 0 || top < 0 || right > screen.Width || bottom > screen.Height || left >= right || top >= bottom)
            throw new InvalidOperationException("文字像素检查的矩形不在客户区内");
        var count = 0;
        for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
            {
                var index = (y * screen.Width + x) * 4;
                if (screen.Bytes[index] >= 180 && screen.Bytes[index + 1] >= 180 && screen.Bytes[index + 2] >= 180) count++;
            }
        return count;
    }

    // GetPixel 每问一点都会等待屏幕，连续读点既跨帧又堵住 UI 提交。
    // 一次 BitBlt 取得同一帧，后续颜色判断只读内存。
    private static ScreenPixels CapturePixels(HostWindow window, bool validateEdges = true) => CapturePixels(window.Handle, window.EraseColorRef, validateEdges);

    private static ScreenPixels CapturePixels(IntPtr handle, bool validateEdges = true) => CapturePixels(handle, 0x0016110Cu, validateEdges);

    private static ScreenPixels CapturePixels(IntPtr handle, uint baseColor, bool validateEdges = true, bool allowOwnedPopups = false)
    {
        if (!Native.GetClientRect(handle, out var client) || client.Width <= 0 || client.Height <= 0)
            throw new InvalidOperationException("像素探针无法读取客户区");
        var origin = new NativePoint();
        if (!Native.ClientToScreen(handle, ref origin))
            throw new InvalidOperationException("像素探针无法定位客户区");
        GuardVisible(handle, origin.X, origin.Y, client.Width, client.Height, allowOwnedPopups);
        var screen = CopyScreen(origin.X, origin.Y, client.Width, client.Height);
        if (validateEdges) ValidateCapturedEdges(screen, baseColor);
        return screen;
    }

    private static void ValidateCapturedEdges(ScreenPixels screen, uint baseColor)
        => ProbeCaptureGuard.RequireFreshEdges(screen.Bytes, screen.Width, screen.Height, baseColor);

    private static ScreenPixels CaptureWindowPixels(IntPtr handle)
    {
        if (!Native.GetVisibleFrame(handle, out var frame) || frame.Width <= 0 || frame.Height <= 0)
            throw new InvalidOperationException("像素探针无法读取窗口边框");
        // 圆角四角是透明的：取样点往里缩 4 像素，别把桌面的窗口当成这扇窗。
        GuardVisible(handle, frame.Left + 4, frame.Top + 4, frame.Width - 8, frame.Height - 8);
        return CopyScreen(frame.Left, frame.Top, frame.Width, frame.Height);
    }

    /// <summary>四个取样点须属于本窗；Shell截图可显式包含同进程、同所属主窗的WinUI弹窗。</summary>
    private static void GuardVisible(IntPtr handle, int x, int y, int width, int height, bool allowOwnedPopups = false)
    {
        ProbeDisplay.RequireOn();
        foreach (var (column, row) in new[] { (0.05, 0.2), (0.95, 0.2), (0.05, 0.8), (0.95, 0.8) })
        {
            var point = new NativePoint
            {
                X = x + (int)(width * column),
                Y = y + (int)(height * row)
            };
            var under = Native.WindowFromPoint(point);
            if (Native.GetAncestor(under, Native.GaRoot) != handle)
            {
                Native.GetWindowThreadProcessId(under, out var pid);
                var name = new char[128];
                var length = Native.GetClassName(under, name, name.Length);
                var className = new string(name, 0, Math.Max(length, 0));
                // 弹窗独立成顶层HWND，只有其所属主窗仍为采屏目标时才属于同一幅Shell画面。
                var rootOwner = Native.GetAncestor(under, 3);
                if (allowOwnedPopups && pid == (uint)Environment.ProcessId && rootOwner == handle
                    && className == "Microsoft.UI.Content.PopupWindowSiteBridge") continue;
                throw new InvalidOperationException($"像素探针窗口被遮挡或移到屏外，不能把其他窗口的像素当作视频；"
                    + $"point={point.X},{point.Y} target=0x{handle:X} under=0x{under:X} pid={pid} class={className} rootOwner=0x{rootOwner:X}");
            }
        }
    }

    private static ScreenPixels CopyScreen(int x, int y, int width, int height, MotionFrameBuffers? buffers = null)
    {
        ProbeDisplay.RequireOn();
        var prepared = buffers?.Take(width, height);
        var screen = Native.GetDC(IntPtr.Zero);
        var memory = IntPtr.Zero;
        var bitmap = IntPtr.Zero;
        var previous = IntPtr.Zero;
        try
        {
            if (screen == IntPtr.Zero) throw ScreenCopyFailure("GetDC", null);
            memory = CreateCompatibleDC(screen);
            if (memory == IntPtr.Zero) throw ScreenCopyFailure("CreateCompatibleDC", Marshal.GetLastPInvokeError());
            var info = new ProbeBitmapInfo
            {
                Size = (uint)Marshal.SizeOf<ProbeBitmapInfo>(),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32
            };
            bitmap = CreateDIBSection(memory, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) throw ScreenCopyFailure("CreateDIBSection", Marshal.GetLastPInvokeError());
            previous = SelectObject(memory, bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) throw ScreenCopyFailure("SelectObject", Marshal.GetLastPInvokeError());
            if (!BitBlt(memory, 0, 0, width, height, screen, x, y, 0x00CC0020))
                throw ScreenCopyFailure("BitBlt", Marshal.GetLastPInvokeError());
            if (!GdiFlush()) throw ScreenCopyFailure("GdiFlush", Marshal.GetLastPInvokeError());
            var bytes = prepared ?? new byte[checked(width * height * 4)];
            Marshal.Copy(bits, bytes, 0, bytes.Length);
            ProbeDisplay.RequireOn();
            return new ScreenPixels(width, height, bytes) { OriginX = x, OriginY = y };
        }
        finally
        {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(memory, previous);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memory != IntPtr.Zero) DeleteDC(memory);
            if (screen != IntPtr.Zero) Native.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // observedLastError仅保留失败点的观察值，不能断言每个GDI API都更新它；GetDC无此约定。
    private static Win32Exception ScreenCopyFailure(string stage, int? observedLastError) =>
        new(observedLastError ?? 0, $"实际采屏失败 stage={stage}; NativeErrorCode={observedLastError ?? 0}; "
            + $"observedLastError={observedLastError?.ToString() ?? "unavailable"}（仅作诊断，不作根因判定）");

    private sealed record ScreenPixels(int Width, int Height, byte[] Bytes)
    {
        internal int OriginX { get; init; }
        internal int OriginY { get; init; }
        internal string RgbAt(int column, int row) => CompositionProbePixels.Rgb(Bytes, Width, Height, column, row);

        internal char At(double x, double y)
        {
            var column = (int)Math.Round((Width - 1) * Math.Clamp(x, 0, 1));
            var row = (int)Math.Round((Height - 1) * Math.Clamp(y, 0, 1));
            return ColorLetter(CompositionProbePixels.ColorRef(Bytes, Width, Height, column, row));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProbeBitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, ImageSize;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial IntPtr CreateCompatibleDC(IntPtr device);
    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial IntPtr CreateDIBSection(IntPtr device, ref ProbeBitmapInfo info, uint usage,
        out IntPtr bits, IntPtr section, uint offset);
    [LibraryImport("gdi32.dll", SetLastError = true)]
    private static partial IntPtr SelectObject(IntPtr device, IntPtr item);
    [LibraryImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(IntPtr destination, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, uint operation);
    [LibraryImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GdiFlush();
    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr item);
    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(IntPtr device);
}
