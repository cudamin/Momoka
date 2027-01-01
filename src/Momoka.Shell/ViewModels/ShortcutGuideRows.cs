using System.Text.Json;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Interop;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

/// <summary>只读速查。两个播放窗口都从当前可用动作与实际生效的按键构造，不复制默认键表。</summary>
public sealed record ShortcutGuideRow(string Id, string Label, KeyStroke Stroke)
{
    public string Text => UiText.Translate(Label);
    public string Keys => ShortcutCatalog.Format(Stroke, UiText.Translate);
    public string AccessibleName => $"{Text}  {Keys}";

    internal bool Matches(string query) => ShortcutCatalog.MatchesSearch(query, Label, Stroke, UiText.Translate);
}

internal static class ShortcutGuideRows
{
    internal const string Browse = "browse-shortcuts";
    internal const string Player = "open-shortcuts";

    internal static List<ShortcutGuideRow> Browsing(IReadOnlyDictionary<string, string> bindings,
        Func<string, bool> available, bool music)
    {
        var keys = ShortcutCatalog.Resolve(bindings);
        var rows = ShortcutCatalog.Actions.Where(action => ShortcutCatalog.IsBrowsing(action.Id) && available(action.Id))
            .Select(action => new ShortcutGuideRow(action.Id, action.Label, keys[action.Id])).ToList();
        if (music)
        {
            var escape = new KeyStroke("Escape", false, false, false);
            rows.RemoveAll(row => row.Stroke == escape);
            rows.Insert(0, new("music-back", "收起音乐播放页", escape));
        }
        return rows;
    }

    internal static List<ShortcutGuideRow> Playback(PlayerViewModel player, bool notice) =>
        Playback(player, notice, player.SkipOffered);

    private static List<ShortcutGuideRow> Playback(PlayerViewModel player, bool notice, bool skipOffered)
    {
        var keys = ShortcutCatalog.Resolve(player.ShortcutBindings);
        var prompts = keys.Where(pair => ShortcutCatalog.IsSkipPrompt(pair.Key) && skipOffered
            || pair.Key == ShortcutCatalog.DismissNotice && notice).Select(pair => pair.Value).ToHashSet();
        if (skipOffered)
        {
            var keypad = new KeyStroke("NumPadEnter", false, false, false);
            if (ShortcutCatalog.Lookup(player.ShortcutBindings, keypad, skipOffered: true) == ShortcutCatalog.TakeSkip)
                prompts.Add(keypad);
        }
        return ShortcutCatalog.Available(player.DanmakuAvailable)
            .Where(action => !ShortcutCatalog.IsBrowsing(action.Id) && Available(action.Id))
            .Select(action => new ShortcutGuideRow(action.Id, action.Label, keys[action.Id]))
            .Where(row => row.Stroke.IsEmpty || ShortcutCatalog.IsPrompt(row.Id) || !prompts.Contains(row.Stroke))
            .OrderByDescending(row => row.Id.StartsWith("open-", StringComparison.Ordinal))
            .ToList();

        bool Available(string id) => id switch
        {
            ShortcutCatalog.DismissNotice => notice,
            ShortcutCatalog.TakeSkip or ShortcutCatalog.DismissSkip => skipOffered
                && (!notice || keys[ShortcutCatalog.DismissNotice] != keys[id]),
            "previous-episode" or "next-episode" => player.EpisodeControlsVisible,
            "chapter-next" or "chapter-previous" => player.TimelineChapters.Chapters.Count > 1,
            "chapter-rename" or "chapter-remove" or "chapter-export-chp" or "chapter-export-ogm"
                => player.TimelineChapters.Chapters.Count > 0,
            "audio-next" or "audio-previous" => player.SelectionMenus.CanOpen("open-audio-menu"),
            _ => player.SelectionMenus.CanOpen(id)
        };
    }

    internal static string NativeMenu(PlayerViewModel player, IntPtr layout)
    {
        if (layout == IntPtr.Zero) layout = NativeShortcutLayout.Current;
        // 只在打开时生成两种状态。提示出现或消失时，uosc 按实际收到的映射原地替换搜索结果。
        var normal = Bindings(false);
        var prompt = Bindings(true);
        return JsonSerializer.Serialize(new
        {
            title = UiText.Translate(ShortcutCatalog.Label(Player)),
            bindings = normal,
            items = Items(normal, false),
            prompt = new { bindings = prompt, items = Items(prompt, true) }
        });

        IReadOnlyDictionary<string, string> Bindings(bool skipOffered) => VideoWindowShortcuts.Bindings(
            player.ShortcutBindings, skipOffered, layout == IntPtr.Zero ? null : stroke => NativeShortcutLayout.Character(stroke, layout));

        object[] Items(IReadOnlyDictionary<string, string> bindings, bool skipOffered)
        {
            // 排除键盘布局映射后被覆盖、独占窗口不能接收的按键。
            var ids = bindings.Values.ToHashSet(StringComparer.Ordinal);
            return Playback(player, notice: false, skipOffered).Where(row => row.Stroke.IsEmpty || ids.Contains(row.Id))
                .Select(row => new { title = row.AccessibleName }).ToArray();
        }
    }
}
