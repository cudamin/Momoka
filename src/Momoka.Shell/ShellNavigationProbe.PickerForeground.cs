using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.UI;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    internal static bool PickerBackgroundMatches(Brush? observed, Brush? owned, Brush? reference,
        IReadOnlyList<Brush?> shared, Color expectedColor, double expectedOpacity) =>
        observed is AcrylicBrush { AlwaysUseFallback: true } actual
        && reference is AcrylicBrush { AlwaysUseFallback: true } button
        && ReferenceEquals(actual, owned) && !ReferenceEquals(actual, button)
        && !shared.Any(brush => ReferenceEquals(actual, brush))
        && actual.FallbackColor == expectedColor && button.FallbackColor == expectedColor
        && double.IsFinite(expectedOpacity)
        && Math.Abs(actual.Opacity - expectedOpacity) < 0.001
        && Math.Abs(button.Opacity - expectedOpacity) < 0.001;

    internal static string DescribePickerBackground(Brush? observed, Brush? owned, Brush? reference,
        IReadOnlyList<Brush?> shared) =>
        $"actual={Fill(observed)}, owned={Fill(owned)}, button={Fill(reference)}, "
        + $"localReference={ReferenceEquals(observed, owned)}, buttonReference={ReferenceEquals(observed, reference)}, "
        + $"sharedReference={shared.Any(brush => ReferenceEquals(observed, brush))}";

    private static string Fill(Brush? brush) => brush is AcrylicBrush acrylic
        ? $"Acrylic/#{acrylic.FallbackColor.A:X2}{acrylic.FallbackColor.R:X2}{acrylic.FallbackColor.G:X2}{acrylic.FallbackColor.B:X2}"
            + $"/opacity={acrylic.Opacity:0.######}/fallback={acrylic.AlwaysUseFallback}"
        : brush?.GetType().Name ?? "null";

    // Use the page's production foreground rule with the actual painted fill. The probe does not
    // assume white text: a light image or a fully opaque light surface legitimately needs dark ink.
    internal static bool PickerForegroundMatches(Brush? observed, ThemeColor background, AcrylicBrush fill,
        bool materialFallback, Color? forced = null)
    {
        var reference = new ComboBox();
        var backgrounds = ControlBackgroundBrushes.ForDetail(reference, lightSurface: true);
        foreach (var suffix in new[] { "", "PointerOver", "Pressed" })
        {
            var sample = (AcrylicBrush)reference.Resources["ComboBoxBackground" + suffix];
            sample.FallbackColor = fill.FallbackColor;
            sample.Opacity = fill.Opacity;
            sample.TintOpacity = fill.TintOpacity;
            sample.AlwaysUseFallback = fill.AlwaysUseFallback;
        }
        backgrounds.ApplyForeground(background, materialFallback, forced);
        return observed is SolidColorBrush actual && reference.Foreground is SolidColorBrush expected
            && actual.Color == expected.Color;
    }

    // Raw diagnostics only. Missing or unexpected brushes remain explicit rather than being
    // converted into a passing color, and no control/resource is mutated while formatting.
    internal static string DescribePickerForeground(string state, Brush? picker, Brush? glyph, Brush? fallbackSource,
        Color?[] keys, bool[] references, ThemeColor background, AcrylicBrush fill)
    {
        Color? Key(int index) => index < keys.Length ? keys[index] : null;
        return $"state={state}, picker={Ink(picker)}, glyph={Ink(glyph)}, fallbackSource={Ink(fallbackSource)}, "
            + $"normal={ColorText(Key(0))}, focused={ColorText(Key(1))}, focusedPressed={ColorText(Key(2))}, "
            + $"glyphReferences={string.Join('/', references)}, background={background.ToHex()}, "
            + $"fillFallback={ColorText(fill.FallbackColor)}, opacity={fill.Opacity:0.###}, tint={fill.TintOpacity:0.###}, fallback={fill.AlwaysUseFallback}";

        static string Ink(Brush? brush) => brush is SolidColorBrush solid ? ColorText(solid.Color)
            : brush?.GetType().Name ?? "null";
        static string ColorText(Color? value) => value is { } color
            ? $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}" : "null";
    }
}
