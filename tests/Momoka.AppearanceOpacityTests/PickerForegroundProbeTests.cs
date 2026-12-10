using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Shell;
using Momoka.Shell.Views;
using Momoka.Theming;

internal static class PickerForegroundProbeTests
{
    internal static void Run(Action<string, Action> check)
    {
        check("详情六颗闭合选择框不声明会随主题重绑的共享背景", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            Require(root is not null, "未找到当前仓库");
            var page = XDocument.Load(Path.Combine(root!.FullName, "src", "Momoka.Shell", "Views", "DetailPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var name in new[] { "ColumnSourcePicker", "ColumnAudioPicker", "ColumnSubtitlePicker",
                "SourcePicker", "AudioPicker", "SubtitlePicker" })
            {
                var picker = page.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
                Require(picker.Attribute("Background") is null, name + " 仍声明共享背景，换主题可覆盖本地副本");
            }
        });
        check("选择框背景探针保留局部三态并拒绝共享画刷与错误底色", () =>
        {
            var picker = new ComboBox();
            var button = new Button();
            var otherPicker = new ComboBox();
            var pickerBrushes = ControlBackgroundBrushes.ForDetail(picker, lightSurface: true);
            var buttonBrushes = ControlBackgroundBrushes.ForDetail(button, lightSurface: true);
            var otherBrushes = ControlBackgroundBrushes.ForDetail(otherPicker, lightSurface: true);
            var original = picker.Background;
            var resource = (SolidColorBrush)Application.Current.Resources["EgDetailActionBrush"];
            var previousColor = resource.Color;
            try
            {
                foreach (Windows.UI.Color color in new Windows.UI.Color[] { 0xFFFFFFFFu, 0xFF123456u, 0xFFFFFFFFu })
                {
                    resource.Color = color with { A = 15 };
                    pickerBrushes.Apply(15d / 255 * 100, tint: color);
                    buttonBrushes.Apply(15d / 255 * 100, tint: color);
                    otherBrushes.Apply(15d / 255 * 100, tint: color);
                    Require(ReferenceEquals(original, picker.Background), "主题重绘替换了闭合背景对象");
                    foreach (var (suffix, alpha) in new[] { ("", 15d / 255), ("PointerOver", 21d / 255), ("Pressed", 8d / 255) })
                    {
                        var actual = (AcrylicBrush)picker.Resources["ComboBoxBackground" + suffix];
                        var reference = (AcrylicBrush)button.Resources["ButtonBackground" + suffix];
                        Brush?[] shared = [(Brush)Application.Current.Resources["ButtonBackground"], actual];
                        Require(ShellNavigationProbe.PickerBackgroundMatches(actual, actual, reference, [], color, alpha), "独立生产画刷被拒绝");
                        Require(!ShellNavigationProbe.PickerBackgroundMatches(actual, actual, reference, shared, color, alpha), "共享画刷污染被放行");
                        Require(!ShellNavigationProbe.PickerBackgroundMatches(reference, actual, reference, [], color, alpha), "按钮画刷污染被放行");
                        Require(!ShellNavigationProbe.PickerBackgroundMatches(otherPicker.Resources["ComboBoxBackground" + suffix] as Brush,
                            actual, reference, [], color, alpha), "其他选择框的同色画刷被放行");
                        Require(!ShellNavigationProbe.PickerBackgroundMatches(new SolidColorBrush { Color = color }, actual, reference, [], color, alpha),
                            "实色背景被放行");
                        actual.FallbackColor = 0xFF00FF00u;
                        Require(!ShellNavigationProbe.PickerBackgroundMatches(actual, actual, reference, [], color, alpha), "错误颜色被放行");
                        actual.FallbackColor = color;
                        actual.Opacity = alpha + 0.1;
                        Require(!ShellNavigationProbe.PickerBackgroundMatches(actual, actual, reference, [], color, alpha), "错误浓度被放行");
                        actual.Opacity = alpha;
                        actual.AlwaysUseFallback = false;
                        Require(!ShellNavigationProbe.PickerBackgroundMatches(actual, actual, reference, [], color, alpha), "实际亚克力被当作叠层");
                        actual.AlwaysUseFallback = true;
                    }
                }
            }
            finally { resource.Color = previousColor; }
        });
        check("选择框背景诊断保留类型浓度与共享归属", () =>
        {
            var actual = new AcrylicBrush { FallbackColor = 0xFF123456u, Opacity = 0.25, AlwaysUseFallback = true };
            var text = ShellNavigationProbe.DescribePickerBackground(actual, actual, new SolidColorBrush(), [actual]);
            foreach (var value in new[] { "actual=Acrylic/#FF123456/opacity=0.25/fallback=True",
                "button=SolidColorBrush", "localReference=True", "buttonReference=False", "sharedReference=True" })
                Require(text.Contains(value, StringComparison.Ordinal), "背景诊断丢失字段：" + value);
            Require(ShellNavigationProbe.DescribePickerBackground(null, null, new Brush(), []).Contains("actual=null", StringComparison.Ordinal),
                "缺少背景被伪装成有效读数");
        });
        foreach (var light in new[] { false, true })
            check("选择框前景探针核对实际" + (light ? "亮" : "暗") + "底并拒绝相反色", () =>
            {
                var background = ThemeColor.Rgb(light ? (byte)255 : (byte)0, light ? (byte)255 : (byte)0, light ? (byte)255 : (byte)0);
                var picker = new ComboBox();
                var brushes = ControlBackgroundBrushes.ForDetail(picker, lightSurface: true);
                brushes.Apply(0);
                brushes.ApplyForeground(background, false);
                var fill = (AcrylicBrush)picker.Resources["ComboBoxBackground"];
                Require(ShellNavigationProbe.PickerForegroundMatches(picker.Foreground, background, fill, false), "实际生产前景被探针拒绝");
                var expected = BackdropReading.Foreground(background);
                var observed = ((SolidColorBrush)picker.Foreground!).Color;
                Require(observed.R == expected.R && observed.G == expected.G && observed.B == expected.B, "生产前景没有按明暗背景选择");
                var wrong = new SolidColorBrush { Color = light ? 0xFFFFFFFFu : 0xFF161616u };
                Require(!ShellNavigationProbe.PickerForegroundMatches(wrong, background, fill, false), "探针放行了相反前景");
            });
        check("选择框前景探针遵守实际材质回退和强制系统色", () =>
        {
            var picker = new ComboBox();
            var brushes = ControlBackgroundBrushes.ForDetail(picker, lightSurface: true);
            var background = ThemeColor.Rgb(255, 255, 255);
            brushes.Apply(25, true, 0xFF000000u);
            foreach (var fallback in new[] { false, true })
            {
                brushes.ApplyForeground(background, fallback);
                Require(ShellNavigationProbe.PickerForegroundMatches(picker.Foreground, background,
                    (AcrylicBrush)picker.Resources["ComboBoxBackground"], fallback), "材质回退的生产前景被拒绝");
            }
            Windows.UI.Color system = 0xFF00FF00u;
            brushes.ApplyForeground(background, true, system);
            var fill = (AcrylicBrush)picker.Resources["ComboBoxBackground"];
            Require(ShellNavigationProbe.PickerForegroundMatches(picker.Foreground, background, fill, true, system), "系统前景被拒绝");
            Require(!ShellNavigationProbe.PickerForegroundMatches(new SolidColorBrush { Color = 0xFFFFFFFFu },
                background, fill, true, system), "强制系统色时仍放行固定白色");
        });
        check("高斯诊断保留实际代次半径与布局变化而不判成通过", () =>
        {
            var before = new GaussianProbeReading(11, 7, true, false, 1100, false, true, true, true);
            var after = before with { Radius = 16, Generation = 8, RequestedGaussian = false, Rendering = true, PageWidth = 760, Compact = true, Showcase = false, Ready = false, Applied = false };
            Require(before != after && before.ToString() != after.ToString(), "诊断丢失了实际变化");
            foreach (var fact in new[] { "radius=16", "generation=8", "requested=False", "rendering=True", "width=760", "compact=True", "showcase=False", "ready=False", "applied=False" })
                Require(after.ToString().Contains(fact, StringComparison.Ordinal), "诊断缺少实际字段：" + fact);
        });
        check("箭头诊断保留实际异色与三份本地资源，不改读数", () =>
        {
            var text = ShellNavigationProbe.DescribePickerForeground("Focused/Opened", new SolidColorBrush { Color = 0xFF161616u },
                new SolidColorBrush { Color = 0xFFFFFFFFu }, null, [0xFF161616u, 0xFF161616u, 0xFFFFFFFFu],
                [false, false, true], ThemeColor.Rgb(255, 255, 255), new AcrylicBrush { FallbackColor = 0xFFFFFFFFu, Opacity = 0.25, TintOpacity = 0.25, AlwaysUseFallback = true });
            foreach (var value in new[] { "state=Focused/Opened", "picker=#FF161616", "glyph=#FFFFFFFF", "fallbackSource=null", "normal=#FF161616", "focused=#FF161616", "focusedPressed=#FFFFFFFF", "glyphReferences=False/False/True", "background=#FFFFFFFF", "fillFallback=#FFFFFFFF" })
                Require(text.Contains(value, StringComparison.Ordinal), "箭头诊断丢失字段：" + value);
        });
        check("箭头诊断资源缺失或类型不符不代替实际失败", () =>
        {
            var text = ShellNavigationProbe.DescribePickerForeground("not-found", null, new Brush(), null, [], [],
                ThemeColor.Rgb(0, 0, 0), new AcrylicBrush());
            Require(text.Contains("picker=null", StringComparison.Ordinal) && text.Contains("glyph=Brush", StringComparison.Ordinal)
                && text.Contains("normal=null", StringComparison.Ordinal), "缺失或非实色读数被伪装");
        });
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
