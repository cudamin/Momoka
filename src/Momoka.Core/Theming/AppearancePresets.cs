namespace Momoka.Theming;

/// <summary>预设同时定义深浅配色，颜色模式只决定本次使用哪一套。</summary>
public sealed class AppearancePreset
{
    private readonly UiTheme _dark;
    private readonly UiTheme _light;

    internal AppearancePreset(string id, string name, UiTheme dark, UiTheme light)
    {
        Id = id;
        Name = name;
        _dark = dark;
        _light = light;
    }

    public string Id { get; }
    public string Name { get; }
    public UiTheme For(bool dark) => dark ? _dark : _light;
}

/// <summary>供设置、预览与运行时共用的主题预设目录；空标识保留 Momoka 出厂配色。</summary>
public static class AppearancePresets
{
    public static IReadOnlyList<AppearancePreset> All { get; } =
    [
        new("", "默认", UiThemes.Default, UiThemes.System(false)),
        Pair("terracotta", "赤陶",
            ("#2B2421", "#352E2A", "#413731", "#F6EDE4", "#F29A71"),
            ("#F9F1EB", "#FFFDF9", "#F1E4D9", "#382D29", "#9B4321")),
        Pair("ayu", "暖砂",
            ("#10151D", "#18202A", "#202B37", "#E6EAF0", "#F0B35D"),
            ("#F7F7F3", "#FFFFFF", "#EBEDE8", "#313A46", "#8A5200")),
        Pair("catppuccin", "奶油猫",
            ("#1E1E2E", "#272738", "#303043", "#E1E1F2", "#C8A6F7"),
            ("#F3F1F7", "#FCFAFF", "#E8E4EF", "#363347", "#7133B4")),
        Pair("dracula", "莓果粉",
            ("#24252F", "#2D2F3B", "#363947", "#F8F8F2", "#F48BC6"),
            ("#F7F2F7", "#FFF9FF", "#EDE4EE", "#3A2C42", "#9B286C")),
        Pair("everforest", "常绿森林",
            ("#222C28", "#2B3630", "#303B33", "#E5E7D8", "#AFCD92"),
            ("#F4F5E9", "#FCFDF3", "#E7EBDC", "#303E32", "#456B35")),
        Pair("github", "晴空蓝",
            ("#10151C", "#18202A", "#222C38", "#E9EEF4", "#78B7FF"),
            ("#F3F5F7", "#FFFFFF", "#E6EBF0", "#202832", "#1458AE")),
        Pair("gruvbox", "复古暖棕",
            ("#272522", "#312E28", "#38342D", "#F1E5CA", "#D8AE62"),
            ("#F8F1DC", "#FFFAE9", "#EDE3CA", "#40382C", "#80551F")),
        Pair("indigo", "靛蓝",
            ("#141421", "#1D1E30", "#282B41", "#E6E7FA", "#9296FF"),
            ("#F2F2FD", "#FBFBFF", "#E6E6F8", "#2B2C48", "#4B46AF")),
        Pair("coral", "珊瑚红",
            ("#101A2B", "#1B2435", "#252F42", "#F2F3F9", "#FF7979"),
            ("#F5F6FA", "#FFFFFF", "#E6ECF4", "#252D43", "#B42B3A")),
        Pair("material", "青瓷",
            ("#19252B", "#223139", "#2C3C45", "#ECF2F3", "#7AD7CA"),
            ("#F0F7F6", "#FAFFFE", "#E0EEEB", "#263B3B", "#21685E")),
        Pair("matrix", "矩阵",
            ("#020A05", "#0D1D14", "#152A1B", "#E3F7E5", "#48F87B"),
            ("#F0F8EE", "#FAFFF7", "#E0EDDE", "#203D27", "#286337")),
        Pair("monokai", "青柠",
            ("#25261F", "#2D3027", "#373C2E", "#F5F5E8", "#C4DB72"),
            ("#F7F8ED", "#FDFFF5", "#E8EDD9", "#343C24", "#52631F")),
        Pair("night-owl", "夜枭",
            ("#071C2D", "#102A3D", "#19364A", "#E6F0F5", "#8BB4D2"),
            ("#F0F7F8", "#FAFEFF", "#E0EBED", "#243E49", "#345D7A")),
        Pair("nord", "北境",
            ("#272E3B", "#303A49", "#353E4C", "#EDF2F8", "#91CAD4"),
            ("#F0F4F8", "#FAFCFF", "#E2E9F0", "#2C394B", "#306C7A")),
        Pair("notion", "暖灰",
            ("#1B1B1A", "#252523", "#30302D", "#F0EFE9", "#BDBDB0"),
            ("#F8F7F3", "#FFFEFA", "#EBE9E2", "#33332F", "#55564F")),
        Pair("og", "松石绿",
            ("#151918", "#1F2824", "#2A352F", "#F0F5EF", "#76CFA7"),
            ("#F2F7F3", "#FCFFFC", "#E2EBE4", "#273A2D", "#2C6848")),
        Pair("one", "暮蓝",
            ("#242932", "#2C333F", "#343D4B", "#EDF1F7", "#89B8F5"),
            ("#F3F5FA", "#FCFDFF", "#E5EAF4", "#2E3A50", "#315A9E")),
        Pair("oscurange", "暮橙",
            ("#211B18", "#2D2520", "#3B2F27", "#F7EADF", "#F0A167"),
            ("#FCF3EA", "#FFF9F2", "#F0E3D5", "#453025", "#90451F")),
        Pair("raycast", "流光",
            ("#100E11", "#201B22", "#2B232D", "#F7EAF3", "#FF7B89"),
            ("#FCF1F5", "#FFF9FC", "#F0E1E9", "#462B3B", "#98334E")),
        Pair("rose-pine", "玫瑰松",
            ("#201C2C", "#2A2538", "#352E44", "#EEE8F5", "#E7B6BF"),
            ("#FAF3F1", "#FFFAF8", "#EEE2E0", "#443341", "#8F4B67")),
        Pair("sentry", "紫水晶",
            ("#231B30", "#2E2540", "#3A3050", "#F2EAFB", "#C3A4F5"),
            ("#F6F1FC", "#FEFAFF", "#EAE1F4", "#3A2A50", "#6D3FA1")),
        Pair("solarized", "日光",
            ("#002B36", "#073642", "#123E48", "#E4F0E9", "#FF796A"),
            ("#FCF7E6", "#FFFBEE", "#EEE8D2", "#3A493E", "#AA3426")),
        Pair("temple", "古寺",
            ("#071B13", "#10281E", "#1C3426", "#EFF4DA", "#D6EE46"),
            ("#F7F8E8", "#FEFFF5", "#E9EED4", "#323D26", "#586618")),
        Pair("tokyo-night", "东京之夜",
            ("#171B2C", "#20273B", "#2A3248", "#E8ECFF", "#A6ADF7"),
            ("#F2F3FC", "#FBFCFF", "#E3E6F6", "#303657", "#515DA8")),
        Pair("vercel", "极简黑白",
            ("#0A0A0A", "#171717", "#252525", "#F5F5F5", "#E0E0E0"),
            ("#FAFAFA", "#FFFFFF", "#EDEDED", "#171717", "#424242")),
        Pair("vscode-plus", "深海蓝",
            ("#111E2B", "#1B2A3B", "#25374A", "#E6F0FB", "#6CC8F3"),
            ("#EFF7FC", "#F9FDFF", "#E0ECF5", "#243B50", "#17698B")),
        Pair("xcode", "雾蓝",
            ("#202126", "#2A2C33", "#353843", "#EFF0F8", "#A9B9FA"),
            ("#F5F5FA", "#FDFDFF", "#E7E8F0", "#303346", "#4E5AA7"))
    ];

    public static AppearancePreset? Find(string? id) => id is null ? null
        : All.FirstOrDefault(preset => string.Equals(preset.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));

    public static AppearancePreset Resolve(string? id) => Find(id) ?? All[0];
    public static string Normalize(string? id) => Resolve(id).Id;

    private static AppearancePreset Pair(string id, string name,
        (string Window, string Surface, string Alt, string Text, string Accent) dark,
        (string Window, string Surface, string Alt, string Text, string Accent) light) => new(id, name,
            Make(id, name, true, dark), Make(id, name, false, light));

    private static UiTheme Make(string id, string name, bool dark,
        (string Window, string Surface, string Alt, string Text, string Accent) colors)
    {
        var theme = UiThemes.Make(id, name, "", dark, colors.Window, colors.Surface, colors.Alt, colors.Text, colors.Accent);
        var palette = theme.Colors;
        var ink = dark ? ThemeColor.Rgb(255, 255, 255) : ThemeColor.Rgb(0, 0, 0);
        var background = dark ? ThemeColor.Rgb(0, 0, 0) : ThemeColor.Rgb(255, 255, 255);
        var softAmount = dark ? 0.16 : 0.12;
        var info = Readable(palette.Info, 3);
        var warning = Readable(palette.Warning, 3);
        return theme with
        {
            Colors = palette with
            {
                TextDim = Readable(palette.TextDim, 4.5),
                TextFaint = Readable(palette.TextFaint, 3),
                AccentSoft = AppearancePalette.Adjust(palette.AccentSoft, background,
                    color => ThemeColor.Contrast(palette.Accent, color) >= 4.5),
                Danger = Readable(palette.Danger, 3),
                Info = info,
                Warning = warning,
                InfoSoft = palette.Window.Mix(info, softAmount),
                WarningSoft = palette.Window.Mix(warning, softAmount)
            }
        };

        ThemeColor Readable(ThemeColor color, double ratio) => AppearancePalette.Adjust(color, ink,
            value => ThemeColor.Contrast(value, palette.Window) >= ratio
                && ThemeColor.Contrast(value, palette.Surface) >= ratio && ThemeColor.Contrast(value, palette.SurfaceAlt) >= ratio);
    }
}
