using Momoka.Playback;

namespace Momoka.Mpv;

/// <summary>Translate the shared shortcut tokens to mpv's key spelling without executing commands.</summary>
public static class VideoWindowShortcuts
{
    public static IReadOnlyDictionary<string, string> Bindings(IReadOnlyDictionary<string, string> bindings,
        bool skipOffered = false, Func<KeyStroke, int>? translate = null)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var action in ShortcutCatalog.Actions)
            if (action.Id != ShortcutCatalog.DismissNotice && !ShortcutCatalog.IsBrowsing(action.Id)
                && Key(action.Default, translate) is { } key) result[key] = "";
        var effective = ShortcutCatalog.Resolve(bindings);
        // Two virtual keys can map to the same mpv character. Give explicit bindings priority.
        foreach (var (id, stroke) in effective.OrderBy(pair => bindings.ContainsKey(pair.Key)))
            if (!ShortcutCatalog.IsPrompt(id) && !ShortcutCatalog.IsBrowsing(id)
                && Key(stroke, translate) is { } key) result[key] = id;
        if (skipOffered)
        {
            // 提示的两颗键允许借用普通快捷键；提示收起后下一份映射立即恢复普通动作。
            foreach (var (id, stroke) in effective.Where(pair => ShortcutCatalog.IsSkipPrompt(pair.Key)))
                if (Key(stroke, translate) is { } key) result[key] = id;
            var keypadEnter = new KeyStroke("NumPadEnter", false, false, false);
            if (ShortcutCatalog.Lookup(bindings, keypadEnter, skipOffered: true) is { } alias && ShortcutCatalog.IsSkipPrompt(alias))
                result[Key(keypadEnter)!] = alias;
        }
        return result;
    }

    /// <summary>Selection menus reuse uosc's existing pickers; the host still owns the action and binding.</summary>
    public static string? SelectionMenuBinding(string action) => action switch
    {
        "open-subtitle-menu" => "uosc/subtitles",
        "open-episode-menu" => "uosc/momoka-ui-episodes",
        "open-audio-menu" => "uosc/audio",
        "open-chapter-menu" => "uosc/chapters",
        "open-version-menu" => "uosc/momoka-ui-versions",
        "open-danmaku-menu" => "uosc/momoka-ui-danmaku",
        _ => null
    };

    public static bool CanTranslate(string token) =>
        token == "Oem8" || ShortcutKeyCatalog.StandaloneMpvKey(token) is not null;

    /// <param name="stroke">The virtual-key binding captured by the Windows settings page.</param>
    /// <param name="translate">The current Windows layout's character, or zero if the key produces none.
    /// Without a translator, the US layout provides a stable default for callers without the video window.</param>
    public static string? Key(KeyStroke stroke, Func<KeyStroke, int>? translate = null)
    {
        if (stroke.IsEmpty) return null;
        var key = ShortcutKeyCatalog.StandaloneMpvKey(stroke.Key);
        var shift = stroke.Shift;
        if (IsPrintableKey(stroke.Key, key))
        {
            var code = translate?.Invoke(stroke) ?? UsCharacter(key, shift);
            key = PrintableMpvKey(code, shift);
            // mpv 270367e8af input/keycodes.c mp_normalize_keycode strips Shift from printable
            // characters. Hence Caps Lock+A and Shift+A can yield the same native key.
            shift = false;
        }
        if (key is null) return null;
        return (stroke.Ctrl ? "Ctrl+" : "") + (stroke.Alt ? "Alt+" : "") + (shift ? "Shift+" : "") + key;
    }

    private static bool IsPrintableKey(string token, string? key) =>
        key is { Length: 1 } || token is "Space" or "Oem8";

    private static int UsCharacter(string? key, bool shift)
    {
        if (key == "SPACE") return ' ';
        if (key is not { Length: 1 }) return 0;
        const string unshifted = "1234567890-=[]\\;',./`";
        const string shifted = "!@#$%^&*()_+{}|:\"<>?~";
        var index = shift ? unshifted.IndexOf(key[0], StringComparison.Ordinal) : -1;
        return index >= 0 ? shifted[index] : key[0];
    }

    private static string? PrintableMpvKey(int code, bool shift) => code switch
    {
        ' ' => "SPACE",
        '#' => "SHARP",
        >= 'a' and <= 'z' when shift => char.ToUpperInvariant((char)code).ToString(),
        >= '!' and <= '~' => ((char)code).ToString(),
        >= 0xA0 and <= 0x10FFFF when code is not (>= 0xD800 and <= 0xDFFF or >= 0xFDD0 and <= 0xFDEF)
            && (code & 0xFFFF) < 0xFFFE => "0x" + code.ToString("X", CultureInfo.InvariantCulture),
        _ => null
    };
}
