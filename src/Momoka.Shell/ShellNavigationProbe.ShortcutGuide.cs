using System.Text.Json;
using Momoka.Playback;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.System;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private Task CheckBrowseGuideAsync(ShellPage shell, bool music = false) => CheckShortcutGuideAsync(shell, music);

    private async Task CheckShortcutGuideAsync(FrameworkElement owner, bool music = false)
    {
        var playback = owner is PlayerPage;
        var guideKey = playback ? ShortcutGuideRows.Player : ShortcutGuideRows.Browse;
        var target = playback ? "open-subtitle-menu" : music ? "music-back" : ShortcutCatalog.BrowseSearch;
        var chord = playback ? "Ctrl+J" : music ? "Esc" : "Ctrl+K";
        var host = _window!;
        ShortcutGuidePanel? ActiveGuide() => VisualTreeHelper.GetOpenPopupsForXamlRoot(owner.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<ShortcutGuidePanel>().FirstOrDefault();

        await PressShortcutAsync(host.Handle, VirtualKey.F1);
        await UntilAsync(() => ActiveGuide() is { IsLoaded: true, ActualWidth: > 0 });
        var panel = ActiveGuide()!;
        var search = Get<TextBox>(panel, "ShortcutGuideSearch");
        var list = Get<ListView>(panel, "ShortcutGuideList");
        var empty = Get<TextBlock>(panel, "ShortcutGuideEmpty");
        await UntilAsync(() => search.FocusState != FocusState.Unfocused && list.ActualHeight > 0);
        var rows = list.Items.OfType<ShortcutGuideRow>().ToArray();
        Require(rows.Any(row => row.Id == guideKey && row.Keys == "F1") && rows.Any(row => row.Id == target)
            && rows.All(row => (row.Id == "music-back" && music) || ShortcutCatalog.IsBrowsing(row.Id) != playback),
            "速查列表缺少当前场景的操作，或混入其他场景的按键");
        if (music) Require(rows.Length == 2, "音乐播放页出现不可用的浏览按键");
        if (playback) Require(rows.Any(row => row.Id == "open-episode-menu"), "播放速查缺少当前可用的选集菜单");
        await LayoutAsync(panel);
        var screen = playback ? "player" : music ? "music" : "browse";
        await CompositionPlaybackProbe.SaveScreenAsync(host,
            Path.Combine(_options.Paths.LogDirectory, screen + "-shortcut-guide-screen.png"),
            validateEdges: false, allowOwnedPopups: true);
        search.Text = "no-match-8721";
        await UntilAsync(() => list.Items.Count == 0 && empty.Visibility == Visibility.Visible);
        if (owner is PlayerPage page)
        {
            var shell = Get<ShellPage>(page, "_shell");
            bool ShowsEscape(string id) => list.Items.OfType<ShortcutGuideRow>()
                .Where(row => row.Keys == "Esc").Select(row => row.Id).SequenceEqual([id]);
            search.Text = "Esc";
            await UntilAsync(() => ShowsEscape(ShortcutCatalog.ExitPlayback));
            shell.Notify("离线提示");
            await UntilAsync(() => ShowsEscape(ShortcutCatalog.DismissNotice));
            shell.DismissNotice();
            await UntilAsync(() => ShowsEscape(ShortcutCatalog.ExitPlayback));
            Require(search.Text == "Esc" && search.FocusState != FocusState.Unfocused, "提示显隐打断了快捷键速查搜索");
        }
        search.Text = chord;
        await UntilAsync(() => list.Items.Count == 1 && list.Items[0] is ShortcutGuideRow row && row.Id == target);
        await PressShortcutAsync(host.Handle, VirtualKey.Control, VirtualKey.A);
        Require(search.SelectedText == chord, "速查搜索框没有保留全选快捷键");
        await PressShortcutAsync(host.Handle, VirtualKey.F1);
        await UntilAsync(() => ActiveGuide() is null && !PanelDismissal.HasChildPopup(owner.XamlRoot));
    }

    private static void CheckKeypadGuide(PlayerViewModel player, IDictionary<string, string> bindings)
    {
        const string action = "open-audio-menu";
        var offered = player.SkipOffered;
        var hadBinding = bindings.TryGetValue(action, out var original);
        bool Listed() => ShortcutGuideRows.Playback(player, notice: false).Any(row => row.Id == action);
        try
        {
            bindings[action] = "NumPadEnter";
            player.SkipOffered = true;
            Require(!Listed(), "跳过提示期间速查仍展示被小键盘回车覆盖的动作");
            player.SkipOffered = false;
            Require(Listed(), "跳过提示关闭后速查未恢复小键盘回车动作");
        }
        finally
        {
            if (hadBinding) bindings[action] = original!;
            else bindings.Remove(action);
            player.SkipOffered = offered;
        }
    }

    private static void CheckNativeGuideRows(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        var normal = document.RootElement;
        var prompt = normal.GetProperty("prompt");
        var items = Titles(normal);
        Require(items.Contains(UiText.Translate(ShortcutCatalog.Label(ShortcutGuideRows.Player)) + "  F1")
            && items.Contains(UiText.Translate(ShortcutCatalog.Label("open-subtitle-menu")) + "  " + UiText.Translate("未设置"))
            && !items.Any(title => title.StartsWith(UiText.Translate(ShortcutCatalog.Label("open-episode-menu")), StringComparison.Ordinal)),
            "独占速查未反映解绑、当前 F1 或电影无选集的状态");
        var skip = UiText.Translate(ShortcutCatalog.Label(ShortcutCatalog.TakeSkip)) + "  ";
        var keys = prompt.GetProperty("bindings");
        Require(normal.GetProperty("bindings").GetProperty("F1").GetString() == ShortcutGuideRows.Player
            && keys.GetProperty("ENTER").GetString() == ShortcutCatalog.TakeSkip
            && keys.GetProperty("KP_ENTER").GetString() == ShortcutCatalog.TakeSkip
            && !items.Any(title => title.StartsWith(skip, StringComparison.Ordinal))
            && Titles(prompt).Any(title => title.StartsWith(skip, StringComparison.Ordinal)),
            "独占速查未区分跳过提示显隐时的按键和操作");

        static string[] Titles(JsonElement state) => state.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("title").GetString()!).ToArray();
    }
}
