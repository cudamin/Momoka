using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Theming;

namespace Momoka.Shell.ViewModels;

/// <summary>同一批行随当前模式切换。只有用户提交才写入，预览只刷新缩略图和实际显示色。</summary>
internal sealed class AppearanceSettings
{
    private readonly UiSettings _ui;
    private readonly Action _save;
    private readonly Action<UiSettings> _apply;
    private readonly Func<bool> _systemDark;
    private readonly SettingToggleRow _separate;
    private readonly SettingNumberRow _size;
    private readonly SettingChoiceRow _weight;
    private readonly SettingFontRow _font;
    private readonly IReadOnlyList<SettingChoice> _darkPresets;
    private readonly IReadOnlyList<SettingChoice> _lightPresets;
    private IReadOnlyList<SettingChoice>? _customPresets;
    private (bool Dark, UiPalette Colors)? _customPreview;
    private FontCatalogue? _catalogue;
    private bool _applying;
    private (string Mode, bool Dark, UiAppearance Appearance)? _displayed;
    private bool Dark => AppearancePalette.IsDark(_ui.AppearanceMode, _systemDark());
    private UiAppearanceProfile Active => _ui.Appearance.For(Dark);
    private UiPalette Defaults => AppearancePresets.Resolve(Active.Preset).For(Dark).Colors;
    private static string Family(UiAppearanceProfile profile) => profile.FontFamily.Length > 0
        ? profile.FontFamily : UiAppearanceProfile.DefaultFamily;

    internal SettingThemeRow Mode { get; }
    internal SettingChoiceRow Preset { get; }
    internal IReadOnlyList<SettingColorRow> Colors { get; }
    internal SettingSection Advanced { get; }

    internal AppearanceSettings(UiSettings ui, Action save, Action<UiSettings>? apply = null, Func<bool>? systemDark = null)
    {
        _ui = ui;
        _save = save;
        _apply = apply ?? ThemeHost.Apply;
        _systemDark = systemDark ?? (() => ThemeHost.Current.IsDark);
        Mode = new SettingThemeRow(ui, Commit);
        _darkPresets = Presets(true);
        _lightPresets = Presets(false);
        var presets = Dark ? _darkPresets : _lightPresets;
        Preset = new SettingChoiceRow("主题预设", "先选择一个预设，再调整颜色和字体。预设随浅色和深色模式切换。",
            presets, presets[0], Commit)
        { CanWrite = () => !_applying };
        Colors =
        [
            Color("强调色", "用于选中标记和主要操作。", p => p.Accent, (p, c) => p with { Accent = c }, c => c.Accent),
            Color("应用背景色", "用于应用画布和实色窗口，保留云母效果。", p => p.Background, (p, c) => p with { Background = c }, c => c.Window),
            Color("主要文字颜色", "用于界面标题和正文，辅助文字自动配色。", p => p.Foreground, (p, c) => p with { Foreground = c }, c => c.Text)
        ];
        _separate = new SettingToggleRow("分别设置浅色和深色模式", "", ui.Appearance.SeparateModes,
            value => ui.Appearance = ui.Appearance.WithSeparateModes(value), Commit);
        _size = new SettingNumberRow("界面基础字号", "默认 14，可设为 12 至 20。保留 Windows 文字缩放。",
            UiAppearanceProfile.MinimumSize, UiAppearanceProfile.MaximumSize, Active.FontSize,
            size => Set(Active with { FontSize = (int)Math.Round(size) }), () => Active.FontSize, Commit)
        {
            ResetSize = RestoreSize
        };
        _font = new SettingFontRow("界面字体", "", Family(Active), value => Set(Active with { FontFamily = value }), Commit);
        var choices = new[]
        {
            Weight("标准", UiAppearanceProfile.Regular), Weight("中等", UiAppearanceProfile.Medium),
            Weight("半粗", UiAppearanceProfile.SemiBold)
        };
        _weight = new SettingChoiceRow("界面字重", "调整正文粗细，保留标题层级。", choices, choices[0], Commit);
        Advanced = new SettingSection("界面", "高级", "界面字体、字号、字重与深浅模式偏好。",
        [
            _separate, _size, _font, _weight,
            new SettingFactRow("恢复当前外观", "只重置当前使用的配色和字体，保留颜色模式和透明效果。", "", "恢复默认",
                () => { Set(new()); Commit(); })
        ]);
        Refresh();

        SettingChoice Weight(string label, string weight) => new(label, () => Set(Active with { FontWeight = weight }));
    }

    private IReadOnlyList<SettingChoice> Presets(bool dark) => AppearancePresets.All.Select(preset =>
        new SettingChoice(preset.Name, () => Set(Active with { Preset = preset.Id, Accent = "", Background = "", Foreground = "" }),
            new SettingChoiceSwatch(preset.For(dark).Colors))).ToArray();

    private void Set(UiAppearanceProfile profile) => _ui.Appearance = _ui.Appearance.WithProfile(Dark, profile.Normalize());

    private void RestoreSize()
    {
        if (Active.FontSize == UiAppearanceProfile.DefaultSize) _size.Reseed(UiAppearanceProfile.DefaultSize);
        else _size.Value = UiAppearanceProfile.DefaultSize;
    }

    private void Commit()
    {
        // Apply 会同步通知所有已打开的窗口。发起方等主题完成后只同步一次。
        _applying = true;
        try
        {
            _save();
            _apply(_ui);
        }
        finally
        {
            _applying = false;
            Refresh();
        }
    }

    private SettingColorRow Color(string name, string note, Func<UiAppearanceProfile, string> read,
        Func<UiAppearanceProfile, string, UiAppearanceProfile> replace, Func<UiPalette, ThemeColor> role)
    {
        var row = new SettingColorRow(name, note, "", value => Set(replace(Active, value)), Commit);
        row.ConfigureConfirmation(role(Defaults).ToRgbHex(), value =>
        {
            var draft = _ui.Appearance.WithProfile(Dark, replace(Active, value ?? ""));
            Mode.Update(draft);
            row.EffectiveHex = role(AppearancePalette.Compose(draft.For(Dark), Dark, _ui.Theme).Colors).ToRgbHex();
        }, () =>
        {
            Mode.Update(_ui.Appearance);
            row.RefreshColor?.Invoke();
        });
        row.RefreshColor = () =>
        {
            var fallback = role(Defaults).ToRgbHex();
            var stored = read(Active);
            row.Reseed(stored.Length == 0 ? fallback : stored, fallback);
            row.EffectiveHex = role(AppearancePalette.Resolve(_ui, Dark).Colors).ToRgbHex();
        };
        return row;
    }

    internal void FillFonts(FontCatalogue catalogue)
    {
        _catalogue = catalogue;
        _font.Fill(catalogue);
        UpdateFontNote();
    }

    private void UpdateFontNote()
    {
        var missing = Active.FontFamily.Length > 0 && _catalogue is { Families.Count: > 0 }
            && !_catalogue.Families.Any(family => family.AnswersTo(Active.FontFamily));
        _font.Restate(missing ? "本机未找到已保存的字体，使用后备字体。" : "只调整界面文字，字幕和弹幕单独设置。");
    }

    internal void Refresh()
    {
        if (_applying) return;
        // 相同主题的重复通知不能吃掉正在预览的草稿。换档或载入新偏好时关闭旧浮层，避免跨档提交。
        var current = (_ui.AppearanceMode, Dark, _ui.Appearance);
        if (_displayed == current && Colors.Any(row => row.IsEditing)) return;
        _displayed = current;
        Mode.Update(_ui.Appearance);
        var customized = Active.Accent.Length > 0 || Active.Background.Length > 0 || Active.Foreground.Length > 0;
        var presets = Dark ? _darkPresets : _lightPresets;
        if (customized)
        {
            var preview = (Dark, AppearancePalette.Resolve(_ui, Dark).Colors);
            if (_customPreview != preview)
            {
                _customPreview = preview;
                _customPresets = [.. presets, new SettingChoice("自定义", () => { }, new SettingChoiceSwatch(preview.Colors))];
            }
        }
        var choices = customized ? _customPresets! : presets;
        var selected = customized ? choices[^1]
            : presets.Single(choice => choice.Label == AppearancePresets.Resolve(Active.Preset).Name);
        if (!ReferenceEquals(Preset.Choices, choices) || !ReferenceEquals(Preset.Selected, selected))
            Preset.Fill(choices, selected);
        foreach (var color in Colors) color.RefreshColor?.Invoke();
        _separate.Reseed(_ui.Appearance.SeparateModes);
        _separate.Restate(!_ui.Appearance.SeparateModes ? "当前共用配色和字体。首次开启时复制到两种模式。"
            : Dark ? "正在编辑深色。关闭后使用共用设置，两套偏好都会保留。" : "正在编辑浅色。关闭后使用共用设置，两套偏好都会保留。");
        if (_size.Value != Active.FontSize) _size.Reseed(Active.FontSize);
        _font.Reseed(Family(Active));
        UpdateFontNote();
        _weight.ReseedSelection(Active.FontWeight switch
        {
            UiAppearanceProfile.Medium => "中等",
            UiAppearanceProfile.SemiBold => "半粗",
            _ => "标准"
        });
    }
}
