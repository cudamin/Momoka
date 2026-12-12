using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Localization;
using Momoka.Shell.Security;
using Momoka.Theming;
using Momoka.Updates;

namespace Momoka.Shell.ViewModels;

// 设置行的构造工厂：下拉、开关、数字、滑杆、文本、字体、路径与关键词规则。

public sealed partial class SettingsViewModel : PageViewModel
{
    /// <summary>
    /// 主题色板。点中就立刻换，不等保存 —— 一套配色是看着挑的，不是填完表格再确认的。
    /// <para>
    /// 这里原先是个下拉框。一套主题该让人看见它的颜色，而不是读它的名字，所以现在是几块各自画着自己那套
    /// 配色的方块，点哪块是哪块（见 <see cref="SettingThemeRow"/>）。
    /// </para>
    /// <para>
    /// 直接调 <see cref="ThemeHost.Apply(UiTheme)"/>：它是这次换肤的那一个执行点，同一个程序集里的静态类，
    /// 再包一层接口注进来只是为了好看。写进设置文档的仍然只有 id，落盘由行自己的 <c>Save</c> 负责。
    /// </para>
    /// <para>
    /// 认不出来的 id 走不到这里 —— <c>SettingsMigration.Normalize</c> 已经在读盘时拨回默认那套了 —— 但真漏
    /// 过来一个，角标会落在实际生效的那一套上（见 <c>SettingThemeRow.Sync</c>），而不是几块全不带角标。
    /// </para>
    /// </summary>
    private SettingThemeRow ThemeSwatches(UiSettings ui) =>
        new(
            "主题",
            "点中即生效。浅色模式下改用系统浅色配色，色板供深色模式使用；「跟随系统」随 Windows 的浅色或深色应用模式自动切换。强调色跟着所选色板走。",
            UiThemes.All,
            () => ui.Theme,
            value =>
            {
                ui.Theme = value;

                // 色板只覆盖深色档：点一块固定色板时把模式拨回深色，否则浅色档下选完屏上不会有变化。
                // 点「跟随系统」则把模式一起拨到跟随系统，那一格承诺的就是这件事。
                var mode = UiThemes.Resolve(value).FollowsSystem ? UiThemes.ModeSystem : UiThemes.ModeDark;
                if (!string.Equals(UiThemes.NormalizeMode(ui.AppearanceMode), mode, StringComparison.Ordinal))
                {
                    ui.AppearanceMode = mode;
                    _appearanceMode?.ReseedSelection(ModeLabel(mode));
                }

                ThemeHost.Apply(ui);
            },
            Save);

    private static string ModeLabel(string mode) => UiThemes.NormalizeMode(mode) switch
    {
        UiThemes.ModeLight => "浅色",
        UiThemes.ModeSystem => "跟随系统",
        _ => "深色"
    };

    // ── Row factories ────────────────────────────────────────────────────────────────────────────────

    private SettingChoiceRow Pick<T>(string label, string? note, IEnumerable<(string Label, T Value)> options, Func<T> read, Action<T> write, IEqualityComparer<T> comparer, Func<T, string>? describe = null, Action? after = null)
    {
        var (choices, selected) = Options(options, read, write, comparer, describe);
        return new SettingChoiceRow(label, note, choices, selected, Save, after);
    }

    /// <summary>
    /// The entries of one drop-down and which of them is current. Split out of <see cref="Pick"/> for the one
    /// row whose list arrives after the page does — 音频输出设备, whose devices have to be read out of a
    /// throwaway libmpv context — so that refilling it goes through exactly the same arithmetic, the fallback
    /// entry below included, rather than a second copy of it.
    /// </summary>
    private static (List<SettingChoice> Choices, SettingChoice? Selected) Options<T>(
        IEnumerable<(string Label, T Value)> options,
        Func<T> read,
        Action<T> write,
        IEqualityComparer<T> comparer,
        Func<T, string>? describe)
    {
        var current = read();
        var choices = new List<SettingChoice>();
        SettingChoice? selected = null;

        foreach (var (text, value) in options)
        {
            var captured = value;
            var choice = new SettingChoice(text, () => write(captured));
            choices.Add(choice);
            if (selected is null && comparer.Equals(captured, current)) selected = choice;
        }

        // What is stored is none of the offered values — a language code this catalogue has no name for, a
        // shader group removed since it was picked, a pair of headphones that has been unplugged. Leaving the
        // box empty hides the setting, and worse, arms it: an unselected ComboBox takes whatever the next click
        // lands on, and the stored value is never written back, so opening the list to see what it says is
        // enough to lose it. It gets an entry of its own instead, marked as having come from the file, and
        // choosing it writes the same value again.
        if (selected is null && current?.ToString() is { Length: > 0 } stored)
        {
            selected = new SettingChoice(describe?.Invoke(current) ?? UiText.Format("{0}（设置文件中的值）", stored), () => write(current));
            choices.Add(selected);
        }

        return (choices, selected);
    }

    private SettingChoiceRow Choice<T>(string label, IEnumerable<(string Label, T Value)> options, Func<T> read, Action<T> write,
        string? note = null, Func<T, string>? describe = null, Action? after = null) =>
        Pick(label, note, options, read, write, EqualityComparer<T>.Default, describe, after);

    /// <summary>
    /// A drop-down over one of the mpv option catalogues. Matched case-insensitively, because these values
    /// go into a settings file a person may well have edited by hand, and mpv itself does not care.
    /// <para>
    /// <paramref name="mpvOption"/> is required rather than optional: every row built by this helper exists to
    /// set one named mpv option, so the one that forgets to say which is a compile error rather than a row the
    /// reader has to guess at. See <see cref="Annotate"/>.
    /// </para>
    /// </summary>
    private SettingChoiceRow Mpv(string label, IReadOnlyList<MpvChoice> options, Func<string> read, Action<string> write, string mpvOption, string? note = null, Action? after = null) =>
        Pick(label, Annotate(note, mpvOption), options.Select(option => (Label: option.Label, Value: option.Value)), read, write, StringComparer.OrdinalIgnoreCase, after: after);

    /// <summary>
    /// One of the three 字幕颜色 rows: <c>#RRGGBB</c> through the HTML 颜色选择器 the swatch opens, or the
    /// empty string for 「不设置，跟随 mpv 自己的默认」. The picker is the row's own business through the
    /// two-way binding on <see cref="SettingColorRow.Color"/> — this factory only builds the row.
    /// </summary>
    private SettingColorRow ColorRow(string label, Func<string> read, Action<string> write, string mpvOption, string? note = null) =>
        new(label, Annotate(note, mpvOption), read(), write, Save);

    /// <summary>
    /// 一行开关。The optional <c>after</c> hook mirrors the Choice row's: fired after the save, for the one
    /// switch whose flip means more than the document — 精简模式，整页的说明跟着它收放（2026-09-25）。
    /// </summary>
    private SettingToggleRow Toggle(string label, string note, Func<bool> read, Action<bool> write, string mpvOption = "", Action? after = null) =>
        new(label, Annotate(note, mpvOption) ?? "", read(), write, Save, after);

    private SettingNumberRow Number(string label, double minimum, double maximum, Func<int> read, Action<int> write, string? note = null, Action? after = null, string mpvOption = "") =>
        new(label, Annotate(note, mpvOption), minimum, maximum, read(), value => write((int)value), () => read(), Save, after);

    /// <summary>
    /// 一行滑块。<paramref name="after"/> 与 Toggle 行的同名钩子同一形状（更新内存之后、有文档之外的后果的那一行
    /// 专用，2026-10-11 截图画质行加入）：截图质量/压缩拖一下就把整组实时推给正在播的那部。
    /// </summary>
    private SettingSliderRow Slider(string label, double minimum, double maximum, double step, Func<double> read, Action<double> write, string? note = null, string mpvOption = "", Action? after = null) =>
        new(label, Annotate(note, mpvOption), minimum, maximum, step, read(), write, SaveDeferred, after);

    /// <summary>
    /// mpv 单位的滑块（描边大小、阴影共用，2026-09-06「把字号、描边大小，阴影也改成滑块」，取代上一批的
    /// 自由数字输入行）。设置文件里存的是字符串、空串是「不设置，mpv 自己说了算」，而滑块没有「不填」这个
    /// 状态，所以装值时把「不设置」落到 mpv 自己的默认上 —— 那是同一个样子换了个写法；拖一下就写实了。
    /// 写回去的是规范数字（和 <see cref="MpvOutputOptions.ClampSubtitleUnit"/> 落盘的格式一致），范围仍是
    /// mpv 自己的 0–10，手改设置文件越界的照样在每次读盘时被它拦回来。
    /// </summary>
    private SettingSliderRow UnitSlider(string label, double whenUnset, Func<string> read, Action<string> write, string? note = null, string mpvOption = "", Action? after = null) =>
        new(label, Annotate(note, mpvOption),
            MpvOutputOptions.SubtitleUnitMinimum, MpvOutputOptions.SubtitleUnitMaximum, 0.05,
            ParseUnit(read()) ?? whenUnset,
            value => write(value.ToString("0.###", CultureInfo.InvariantCulture)),
            SaveDeferred, after);

    private static double? ParseUnit(string? value) =>
        double.TryParse((value ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;

    /// <summary>
    /// A row's note with the mpv option it writes named at the end — 「补偿刷新率不匹配造成的抖动（mpv：
    /// interpolation）」, or just 「mpv：gpu-api」 on a row that had no note of its own.
    /// <para>
    /// Composed here rather than typed into two dozen note strings, so the shape cannot drift row to row. It
    /// exists because the page could not answer 「哪一行是 interpolation」 — the notes said what each row does
    /// and never what mpv calls it, which is the name every piece of mpv documentation is indexed by. Rows whose
    /// setting is this client's own behaviour rather than an mpv option pass nothing and read as before.
    /// </para>
    /// </summary>
    private static string? Annotate(string? note, string mpvOption)
    {
        var option = mpvOption.Trim();
        if (option.Length == 0) return note;

        return string.IsNullOrWhiteSpace(note) ? $"mpv：{option}" : $"{note}（mpv：{option}）";
    }

    /// <summary>
    /// A searchable list of the machine's font families. Kept in a field as well as returned: the scan
    /// finishes after the card is built, and this is the row it has to be handed to.
    /// <para>
    /// Whatever has already been scanned goes in immediately, which is what a second visit to the page
    /// gets — the library reads the font files once per session, so only the first visit ever sees the
    /// row hold nothing but the stored value.
    /// </para>
    /// </summary>
    private SettingFontRow Font(string label, string? note, Func<string> read, Action<string> write, string mpvOption = "")
    {
        var row = new SettingFontRow(label, Annotate(note, mpvOption), read(), write, Save);

        if (_fonts is { Ready.Families.Count: > 0 } library) row.Fill(library.Ready);

        _subtitleFont = row;
        return row;
    }

    private SettingTextRow Text(string label, string placeholder, Func<string> read, Action<string> write,
        string? note = null, Action? after = null) =>
        new(label, note, placeholder, read(), typed =>
        {
            var value = typed.Trim();
            write(value);
            return value;
        }, Save, after);

    /// <summary>
    /// 一行读数，见 <see cref="SettingFactRow"/>。不接设置，所以不带 <see cref="Save"/> —— 它只是把一件事
    /// 说出来，顺带给一个去处。
    /// </summary>
    private static SettingFactRow Fact(string label, string? note, string value, string? actionLabel = null, Action? act = null) =>
        new(label, note, value, actionLabel, act);

    /// <summary>
    /// A text box holding a filesystem path. <see cref="Text"/> with one pair of surrounding double quotes
    /// taken off as well as the whitespace: Explorer's 「复制为路径」 puts them on the clipboard, pasting one in
    /// is the ordinary way to fill such a box, and a double quote cannot occur in a Windows path — so a value
    /// wearing them is always a paste and never a filename. See <see cref="TypedPath.Clean"/>.
    /// </summary>
    private SettingTextRow PathBox(string label, string placeholder, Func<string> read, Action<string> write, string? note = null) =>
        new(label, note, placeholder, TypedPath.Clean(read()), typed =>
        {
            var value = TypedPath.Clean(typed);
            write(value);
            return value;
        }, Save);

    /// <summary>
    /// A comma-separated list in a text box. The box is redisplayed from the parsed list, so what is on
    /// screen once the box loses focus is what was actually stored — separators tidied, blanks and
    /// duplicates gone — rather than the raw typing.
    /// </summary>
    private SettingTextRow List(string label, string placeholder, Func<List<string>> read, Action<List<string>> write) =>
        new(label, null, placeholder, string.Join(", ", read()), typed =>
        {
            var items = Split(typed);
            write(items);
            return string.Join(", ", items);
        }, Save);

    /// <summary>
    /// A priority list picked from a drop-down of check-boxes rather than typed out — 字幕语言优先级 became this
    /// on 2026-09-22（「参考上图改成复选下拉」）. The list arrives ordered by <see cref="TrackLanguagePriority.OrderedChoices"/>
    /// (chosen first, in stored order, then the rest of the catalogue, then 其他语言); ticking a language adds it,
    /// dragging or the arrows set its priority, and what is stored is the ticked names in that order. See
    /// <see cref="SettingLanguagesRow"/> — it and <see cref="Languages"/> reach the same
    /// <see cref="PlaybackSettings.SubtitleLanguages"/>, so a settings file written by either still reads back.
    /// <paramref name="placeholder"/> is what the drop-down button shows while nothing is ticked.
    /// </summary>
    private SettingLanguagesRow LanguagePriority(string label, string placeholder, Func<List<string>> read, Action<List<string>> write, string? note = null, IReadOnlyCollection<string>? exclude = null) =>
        new(label, note, placeholder, read, write, Save, exclude);

    /// <summary>
    /// 一张关键词规则表：一行一个词加 优先／默认／候补，可自定义添加。字幕标题、音轨格式与视频文件名三处共用同一套
    /// <see cref="KeywordRule"/>／<see cref="KeywordFilter"/>／<see cref="SettingTitleRulesRow"/>。
    /// </summary>
    private SettingTitleRulesRow KeywordRules(string label, Func<List<KeywordRule>> read, Action<List<KeywordRule>> write, string? note = null) =>
        new(label, note, read, write, Save);

    /// <summary>
    /// Splits a typed list of plain words. Both widths of comma and semicolon, plus the ideographic comma —
    /// 「动画、动漫」 is how the list this serves gets written on a Chinese keyboard, and it used to come out
    /// as one keyword. The priority marks <c>&gt;</c> and <c>→</c> are deliberately not separators here:
    /// these lists are unordered, and a word is a likelier thing to find around an arrow than a boundary.
    /// </summary>
    private static List<string> Split(string value) =>
        value.Split([',', '，', ';', '；', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
