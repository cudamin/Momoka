using System.Runtime.InteropServices;
using Momoka.Tests;

namespace Momoka.Mpv;

// Managed-only endpoints for the source-linked handle. No DllImport or native library binding.
internal static partial class LibMpvNative
{
    internal static NativeBoundary Boundary { get; set; } = new();

    internal static IntPtr mpv_wait_event(IntPtr context, double timeout) =>
        Boundary.WaitEvent?.Invoke() ?? throw new AssertionException("未配置匿名托管事件端点；禁止加载原生 DLL");

    internal static int mpv_observe_property(IntPtr context, ulong id, string name, int format) =>
        throw new AssertionException("R048 不调用 Start/原生属性订阅");

    // The full handle includes shader batching, but this EOF/lifetime fixture must never load config.
    internal static int mpv_load_config_file(IntPtr context, string filename) =>
        throw new AssertionException("R048 不载入配置或调用原生配置端点");

    internal static int mpv_command(IntPtr context, IntPtr[] args)
    {
        var command = args.TakeWhile(pointer => pointer != IntPtr.Zero)
            .Select(pointer => Marshal.PtrToStringUTF8(pointer) ?? "").ToArray();
        Boundary.Commands.Add(command);
        Boundary.OnCommand?.Invoke(command);
        return Boundary.CommandResult?.Invoke(command) ?? 0;
    }

    internal static int mpv_command_ret(IntPtr context, IntPtr[] args, IntPtr result)
    {
        var command = args.TakeWhile(pointer => pointer != IntPtr.Zero)
            .Select(pointer => Marshal.PtrToStringUTF8(pointer) ?? "").ToArray();
        return Boundary.CaptureResult?.Invoke(command)
            ?? throw new AssertionException("未安排的托管截图端点");
    }

    internal static int mpv_set_property_string(IntPtr context, string name, string data)
    {
        Boundary.Writes.Add(name);
        Boundary.WrittenValues.Add((name, data));
        Boundary.OnWrite?.Invoke(name, data);
        return 0;
    }

    internal static IntPtr mpv_get_property_string(IntPtr context, string name)
    {
        Boundary.Reads.Add(name);
        // The fake standalone file has a video track; profile-list is intentionally unavailable.
        if (Boundary.Text.TryGetValue(name, out var value)) return Marshal.StringToCoTaskMemUTF8(value);
        return name == "vid" ? Marshal.StringToCoTaskMemUTF8("1") : IntPtr.Zero;
    }

    internal static int mpv_get_property(IntPtr context, string name, int format, IntPtr data)
    {
        Boundary.Reads.Add(name);
        if (name is not ("chapter-list" or "track-list" or "demuxer-cache-state"))
            throw new AssertionException("未安排的节点读取：" + name);
        return -10; // MPV_ERROR_PROPERTY_UNAVAILABLE; the real node reader runs its fallback.
    }

    internal static int mpv_get_property_double(IntPtr context, string name, int format, out double data)
    {
        Boundary.Reads.Add(name);
        data = 0;
        return -10;
    }

    internal static int mpv_get_property_flag(IntPtr context, string name, int format, out int data)
    {
        Boundary.Reads.Add(name);
        if (name != "demuxer-via-network" || format != FormatFlag)
            throw new AssertionException("未安排的标志读取：" + name);
        var known = Boundary.Flags.TryGetValue(name, out var flag);
        data = flag ? 1 : 0;
        return known ? 0 : -10;
    }

    internal static int mpv_get_property_int64(IntPtr context, string name, int format, out long data)
    {
        Boundary.Reads.Add(name);
        data = name == "display-swapchain" ? 777 : 0;
        return name == "display-swapchain" ? 0 : -10;
    }

    internal static void mpv_free(IntPtr data) => Marshal.FreeCoTaskMem(data);
    internal static void mpv_free_node_contents(IntPtr node) { }
    internal static IntPtr mpv_error_string(int error) => IntPtr.Zero;
    internal static void mpv_terminate_destroy(IntPtr context)
    {
        Boundary.DestroyCalls++;
        Boundary.OnDestroy?.Invoke();
    }
}
