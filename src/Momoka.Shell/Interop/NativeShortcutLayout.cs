using System.Runtime.InteropServices;
using Momoka.Playback;

namespace Momoka.Shell.Interop;

// Match the printable-key path of mpv 270367e8af video/out/w32_common.c (decode_key).
internal static partial class NativeShortcutLayout
{
    private const int Shift = 0x10;
    private const int Control = 0x11;
    private const int Alt = 0x12;
    private const uint PreserveKeyboardState = 4;

    internal static IntPtr ForWindow(IntPtr window)
    {
        if (window == IntPtr.Zero) return IntPtr.Zero;
        var thread = Native.GetWindowThreadProcessId(window, out var process);
        return thread != 0 && process == (uint)Environment.ProcessId
            ? GetKeyboardLayout(thread)
            : IntPtr.Zero;
    }

    internal static IntPtr Current => GetKeyboardLayout(0);

    internal static unsafe int Character(KeyStroke stroke, IntPtr layout)
    {
        var virtualKey = (uint)ShortcutKeyCatalog.KeyCode(stroke.Key);
        if (virtualKey == 0) return 0;

        var scanCode = MapVirtualKeyEx(virtualKey, 0, layout);
        Span<byte> state = stackalloc byte[256];
        state.Clear();
        state[Shift] = stroke.Shift ? (byte)0x80 : (byte)0;
        state[Control] = stroke.Ctrl ? (byte)0x80 : (byte)0;
        state[Alt] = stroke.Alt ? (byte)0x80 : (byte)0;
        fixed (byte* keys = state)
        {
            var character = Translate(virtualKey, scanCode, keys, layout);
            if (character < ' ' && stroke.Alt)
            {
                keys[Alt] = 0;
                character = Translate(virtualKey, scanCode, keys, layout);
            }
            if (character < ' ' && stroke.Ctrl)
            {
                keys[Control] = 0;
                character = Translate(virtualKey, scanCode, keys, layout);
            }
            return character;
        }
    }

    private static unsafe int Translate(uint virtualKey, uint scanCode, byte* keys, IntPtr layout)
    {
        // The buffer is thread-local to the Windows translation call. Preserve its keyboard state
        // when synthesizing a binding, including when the layout reports a dead key.
        var buffer = stackalloc char[10];
        var count = Math.Abs(ToUnicodeEx(virtualKey, scanCode, keys, buffer, 10, PreserveKeyboardState, layout));
        if (count is < 1 or > 10) return 0;
        if (count > 1 && char.IsSurrogatePair(buffer[count - 2], buffer[count - 1]))
            return char.ConvertToUtf32(buffer[count - 2], buffer[count - 1]);
        return buffer[count - 1];
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetKeyboardLayout(uint thread);

    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
    private static partial uint MapVirtualKeyEx(uint code, uint mode, IntPtr layout);

    [LibraryImport("user32.dll")]
    private static unsafe partial int ToUnicodeEx(uint key, uint scanCode, byte* keyState, char* buffer,
        int capacity, uint flags, IntPtr layout);
}
