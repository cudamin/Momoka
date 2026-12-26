using CommunityToolkit.Mvvm.ComponentModel;
using Momoka.Configuration;
using Momoka.Shell.Localization;
using Momoka.Theming;

namespace Momoka.Shell.ViewModels;

/// <summary>缩略图独立持有两组画刷。跟随系统显示浅深两半，单色模式两半使用相同配色。</summary>
public sealed class AppearancePreview
{
    // 仅在 XAML 真正显示预览时才创建 WinUI 画刷。无窗口的设置测试也走同一建行和更新路径。
    private UiPalette _colors = UiThemes.Default.Colors;
    private SolidColorBrush? _window, _surface, _accent, _ink;
    public SolidColorBrush Window => _window ??= new(ThemeHost.ToColor(_colors.Window));
    public SolidColorBrush Surface => _surface ??= new(ThemeHost.ToColor(_colors.Surface));
    public SolidColorBrush Accent => _accent ??= new(ThemeHost.ToColor(_colors.Accent));
    public SolidColorBrush Ink => _ink ??= new(ThemeHost.ToColor(_colors.Text));

    internal void Update(UiTheme theme)
    {
        _colors = theme.Colors;
        if (_window is not null) _window.Color = ThemeHost.ToColor(theme.Colors.Window);
        if (_surface is not null) _surface.Color = ThemeHost.ToColor(theme.Colors.Surface);
        if (_accent is not null) _accent.Color = ThemeHost.ToColor(theme.Colors.Accent);
        if (_ink is not null) _ink.Color = ThemeHost.ToColor(theme.Colors.Text);
    }
}

public sealed partial class ThemeSwatch(string id, string label, Action<string> choose) : ObservableObject
{
    public string Id { get; } = id;
    public string DisplayName => UiText.Translate(label);
    public AppearancePreview Left { get; } = new();
    public AppearancePreview Right { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckVisibility), nameof(Checked))]
    public partial bool IsCurrent { get; set; }

    public bool? Checked
    {
        get => IsCurrent;
        set { if (value == true && !IsCurrent) choose(Id); }
    }

    public Visibility CheckVisibility => IsCurrent ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>一个模式只有一张预览卡，切换和预览均保留现有控件、焦点与自动化节点。</summary>
public sealed class SettingThemeRow : SettingRow
{
    private readonly UiSettings _ui;

    internal SettingThemeRow(UiSettings ui, Action changed)
        : base("颜色模式", "跟随系统时，外观随 Windows 应用模式切换。")
    {
        _ui = ui;
        Swatches =
        [
            new(UiThemes.ModeSystem, "跟随系统", Choose),
            new(UiThemes.ModeLight, "浅色", Choose),
            new(UiThemes.ModeDark, "深色", Choose)
        ];
        Update(ui.Appearance);

        void Choose(string mode)
        {
            if (ui.AppearanceMode == mode) return;
            ui.AppearanceMode = mode;
            changed();
        }
    }

    public IReadOnlyList<ThemeSwatch> Swatches { get; }

    public int PreviewColumn => CurrentControlColumnWidth == NarrowControlColumnWidth ? 0 : 1;
    public int PreviewRow => 1 - PreviewColumn;
    public int PreviewSpan => 2 - PreviewColumn;

    internal override void RefreshControlColumnWidth()
    {
        base.RefreshControlColumnWidth();
        OnPropertyChanged(nameof(PreviewColumn));
        OnPropertyChanged(nameof(PreviewRow));
        OnPropertyChanged(nameof(PreviewSpan));
    }

    internal void Update(UiAppearance appearance)
    {
        var dark = AppearancePalette.Compose(appearance.For(true), true, _ui.Theme);
        var light = AppearancePalette.Compose(appearance.For(false), false);
        foreach (var option in Swatches)
        {
            option.Left.Update(option.Id == UiThemes.ModeDark ? dark : light);
            option.Right.Update(option.Id == UiThemes.ModeLight ? light : dark);
            option.IsCurrent = option.Id == UiThemes.NormalizeMode(_ui.AppearanceMode);
        }
    }

    internal (bool Ok, string Detail) Measure()
    {
        var picked = Swatches.Where(swatch => swatch.IsCurrent).ToArray();
        var mode = UiThemes.NormalizeMode(_ui.AppearanceMode);
        var distinct = Swatches.Select(x => (x.Left.Window.Color, x.Right.Window.Color)).Distinct().Count();
        var ok = Swatches.Count == 3 && picked.Length == 1 && picked[0].Id == mode && distinct == 3;
        return (ok, $"{Swatches.Count} 种模式、{distinct} 种预览，选中 {picked.Length} 项，当前模式 {mode}");
    }
}
