namespace Momoka.Playback;

/// <summary>Windows virtual-key value to persisted shortcut token, without a WinUI dependency.</summary>
public static class ShortcutKeyCatalog
{
    /// <summary>
    /// The reverse of <see cref="Token"/>: the Windows virtual-key code behind a persisted token.
    /// <para>
    /// Long-press seek also polls this key to recover if focus changes before a release event arrives.
    /// Tokens that <see cref="Token"/> preserves as <c>VkXX</c> resolve back to the same code; a token this
    /// catalog did not produce (or an empty binding) returns 0, which the caller treats as「这把键判不了
    /// 长按」 and falls back to the old one-press-one-jump behavior.
    /// </para>
    /// </summary>
    public static int KeyCode(string token) => Keys.TryGetValue(token, out var key) ? key.Code : 0;

    private sealed record KeyInfo(int Code, string? Mpv, string? Label, string? Literal, string Aliases);
    private static readonly Dictionary<string, KeyInfo> Keys = new(StringComparer.Ordinal);
    private static readonly string?[,] Tokens = new string?[256, 2];

    static ShortcutKeyCatalog()
    {
        // Label 交给翻译器，方向箭头等 Literal 直接显示。扩展键只覆盖同键码的第二个位置。
        static void Add(int code, string token, string? mpv = null, string? label = null,
            string? literal = null, string aliases = "", bool extended = false)
        {
            Keys.Add(token, new(code, mpv, label, literal, aliases));
            Tokens[code, extended ? 1 : 0] = token;
        }

        Add(0x08, "Back", "BS", literal: "Backspace", aliases: "Backspace 退格");
        Add(0x09, "Tab", "TAB", label: "Tab");
        Add(0x0C, "NumPadBegin", "KP_BEGIN");
        Add(0x0C, "Clear", extended: true);
        Add(0x0D, "Enter", "ENTER", label: "回车", aliases: "Enter 回车");
        Add(0x0D, "NumPadEnter", "KP_ENTER", label: "小键盘回车", extended: true);
        Add(0x10, "ShiftKey", literal: "Shift");
        Add(0x11, "Control");
        Add(0x12, "Menu");
        Add(0x13, "Pause", "PAUSE", label: "Pause");
        Add(0x14, "CapsLock", label: "Caps Lock");
        Add(0x15, "Kana");
        Add(0x16, "ImeOn");
        Add(0x17, "Junja");
        Add(0x18, "Final");
        Add(0x19, "Hanja");
        Add(0x1B, "Escape", "ESC", literal: "Esc", aliases: "Escape Esc");
        Add(0x1C, "Convert");
        Add(0x1D, "NonConvert");
        Add(0x1E, "Accept");
        Add(0x1F, "ModeChange");
        Add(0x20, "Space", "SPACE", label: "空格", aliases: "Spacebar 空格");
        Add(0x21, "NumPadPageUp", "KP_PGUP");
        Add(0x21, "PageUp", "PGUP", extended: true);
        Add(0x22, "NumPadPageDown", "KP_PGDWN");
        Add(0x22, "PageDown", "PGDWN", extended: true);
        Add(0x23, "NumPadEnd", "KP_END");
        Add(0x23, "End", "END", extended: true);
        Add(0x24, "NumPadHome", "KP_HOME");
        Add(0x24, "Home", "HOME", extended: true);
        Add(0x25, "NumPadLeft", "KP_LEFT");
        Add(0x25, "Left", "LEFT", literal: "←", aliases: "Left 左方向键", extended: true);
        Add(0x26, "NumPadUp", "KP_UP");
        Add(0x26, "Up", "UP", literal: "↑", aliases: "Up 上方向键", extended: true);
        Add(0x27, "NumPadRight", "KP_RIGHT");
        Add(0x27, "Right", "RIGHT", literal: "→", aliases: "Right 右方向键", extended: true);
        Add(0x28, "NumPadDown", "KP_DOWN");
        Add(0x28, "Down", "DOWN", literal: "↓", aliases: "Down 下方向键", extended: true);
        Add(0x29, "Select");
        Add(0x2A, "Print");
        Add(0x2B, "Execute");
        Add(0x2C, "PrintScreen", "PRINT", label: "Print Screen");
        Add(0x2D, "NumPadInsert", "KP_INS");
        Add(0x2D, "Insert", "INS", extended: true);
        Add(0x2E, "NumPadDelete", "KP_DEL");
        Add(0x2E, "Delete", "DEL", literal: "Del", aliases: "Delete Del 删除", extended: true);
        Add(0x2F, "Help");
        Add(0x5B, "LeftWindows", label: "左 Win");
        Add(0x5C, "RightWindows", label: "右 Win");
        Add(0x5D, "Application", "MENU", label: "菜单键");
        Add(0x5F, "Sleep", "SLEEP");
        Add(0x6A, "NumPadMultiply", "KP_MULTIPLY", label: "小键盘 *");
        Add(0x6B, "NumPadAdd", "KP_ADD", label: "小键盘 +");
        Add(0x6C, "NumPadSeparator");
        Add(0x6D, "NumPadSubtract", "KP_SUBTRACT", label: "小键盘 -");
        Add(0x6E, "NumPadDecimal", "KP_DEC", label: "小键盘 .");
        Add(0x6F, "NumPadDivide", "KP_DIVIDE", label: "小键盘 /");
        Add(0x90, "NumLock", label: "Num Lock");
        Add(0x91, "ScrollLock", label: "Scroll Lock");
        Add(0xA0, "LeftShift");
        Add(0xA1, "RightShift");
        Add(0xA2, "LeftControl");
        Add(0xA3, "RightControl");
        Add(0xA4, "LeftMenu");
        Add(0xA5, "RightMenu");
        Add(0xA6, "BrowserBack", "GO_BACK", label: "浏览器后退键");
        Add(0xA7, "BrowserForward", "GO_FORWARD", label: "浏览器前进键");
        Add(0xA8, "BrowserRefresh", label: "浏览器刷新键");
        Add(0xA9, "BrowserStop", label: "浏览器停止键");
        Add(0xAA, "BrowserSearch", "SEARCH", label: "浏览器搜索键");
        Add(0xAB, "BrowserFavorites", "FAVORITES", label: "浏览器收藏键");
        Add(0xAC, "BrowserHome", "HOMEPAGE", label: "浏览器主页键");
        Add(0xAD, "VolumeMute", "MUTE", label: "静音键");
        Add(0xAE, "VolumeDown", "VOLUME_DOWN", label: "音量减小键");
        Add(0xAF, "VolumeUp", "VOLUME_UP", label: "音量增大键");
        Add(0xB0, "MediaNextTrack", "NEXT", label: "下一曲键");
        Add(0xB1, "MediaPreviousTrack", "PREV", label: "上一曲键");
        Add(0xB2, "MediaStop", "STOP", label: "媒体停止键");
        Add(0xB3, "MediaPlayPause", "PLAYPAUSE", label: "播放/暂停媒体键");
        Add(0xB4, "LaunchMail", "MAIL");
        Add(0xB5, "LaunchMediaSelect");
        Add(0xB6, "LaunchApp1");
        Add(0xB7, "LaunchApp2");
        Add(0xBA, "Semicolon", ";", label: ";");
        Add(0xBB, "Equal", "=", literal: "=");
        Add(0xBC, "Comma", ",", literal: ",");
        Add(0xBD, "Minus", "-", literal: "-");
        Add(0xBE, "Period", ".", literal: ".");
        Add(0xBF, "Slash", "/", label: "/");
        Add(0xC0, "Backquote", "`", literal: "`");
        Add(0xDB, "BracketLeft", "[", literal: "[", aliases: "[ 左方括号");
        Add(0xDC, "Backslash", "\\", label: "\\");
        Add(0xDD, "BracketRight", "]", literal: "]", aliases: "] 右方括号");
        Add(0xDE, "Quote", "'", label: "'");
        Add(0xDF, "Oem8");
        Add(0xE2, "Oem102", "\\", label: "\\\\");
        Add(0xE5, "ImeProcess");
        Add(0xE7, "Packet");
        Add(0xF6, "Attn");
        Add(0xF7, "CrSel");
        Add(0xF8, "ExSel");
        Add(0xF9, "EraseEof");
        Add(0xFA, "Play");
        Add(0xFB, "Zoom");
        Add(0xFC, "NoName");
        Add(0xFD, "Pa1");
        Add(0xFE, "OemClear");

        // Preserve every remaining virtual-key code as an editable shortcut. Some OEM,
        // IME and vendor keys have no stable display name, but must not vanish at capture time.
        for (var key = 1; key <= 0xFF; key++)
        {
            if (Tokens[key, 0] is null)
            {
                var token = key switch
                {
                    >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39 => ((char)key).ToString(),
                    >= 0x70 and <= 0x87 => $"F{key - 0x6F}",
                    >= 0x60 and <= 0x69 => $"NumPad{key - 0x60}",
                    _ => $"Vk{key:X2}"
                };
                Add(key, token);
            }
            Tokens[key, 1] ??= Tokens[key, 0];
        }
    }

    public static string? Token(int key, bool extended = false) =>
        key is > 0 and <= 0xFF ? Tokens[key, extended ? 1 : 0] : null;

    public static bool IsKnownToken(string token) => token is not null && Keys.ContainsKey(token);

    internal static string SearchAliases(string token) =>
        token is not null && Keys.TryGetValue(token, out var key) ? key.Aliases : "";

    internal static string Display(string key, Func<string, string>? translate)
    {
        string Label(string source) => translate?.Invoke(source) ?? source;

        if (Keys.TryGetValue(key, out var info))
        {
            if (info.Label is { } label) return Label(label);
            if (info.Literal is { } literal) return literal;
        }
        if (key.StartsWith("NumPad", StringComparison.Ordinal) && key.Length == 7)
            return Label("小键盘 {0}").Replace("{0}", key[^1..], StringComparison.Ordinal);
        if (key.Length == 4 && key.StartsWith("Vk", StringComparison.Ordinal))
            return Label("按键 {0}").Replace("{0}", key[2..], StringComparison.Ordinal);
        return key;
    }

    /// <summary>Builds a key chord while treating the pressed modifier itself as the key, not as a chord flag.</summary>
    public static KeyStroke Stroke(string token, bool ctrl, bool alt, bool shift)
    {
        if (token is "Control" or "LeftControl" or "RightControl") ctrl = false;
        if (token is "Menu" or "LeftMenu" or "RightMenu") alt = false;
        if (token is "ShiftKey" or "LeftShift" or "RightShift") shift = false;
        return new(token, ctrl, alt, shift);
    }

    public static string? StandaloneMpvKey(string token) => token switch
    {
        _ when Keys.TryGetValue(token, out var info) && info.Mpv is not null => info.Mpv,
        { Length: 7 } key when key.StartsWith("NumPad", StringComparison.Ordinal) && char.IsAsciiDigit(key[6]) => $"KP{key[6]}",
        // 这些播放器专用名称没有 Windows 键码，不能通过设置页的按键校验。
        "MediaPlay" => "PLAYONLY",
        "MediaPause" => "PAUSEONLY",
        "MediaRecord" => "RECORD",
        "MediaFastForward" => "FORWARD",
        "MediaRewind" => "REWIND",
        "MediaChannelUp" => "CHANNEL_UP",
        "MediaChannelDown" => "CHANNEL_DOWN",
        { Length: 1 } value when char.IsAsciiLetterOrDigit(value[0]) => value.ToLowerInvariant(),
        { Length: 2 or 3 } value when value[0] == 'F' && int.TryParse(value.AsSpan(1), out var number)
            && number is >= 1 and <= 24 => value,
        _ => token.Length == 1 && char.IsAscii(token[0]) ? token : null
    };
}
