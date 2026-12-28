using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Windows.UI.Text;

namespace Momoka.Shell;

/// <summary>只跟踪主动加入的文字角色。原始字号使用 DIP，系统字号缩放与 DPI 继续由 XAML 处理。</summary>
public static class InterfaceTypography
{
    private sealed record Baseline(double Size, FontFamily Family, FontWeight Weight, double LineHeight);

    // 模板创建的文字可能只被原生可视树持有。把当前投影的生命周期绑定到 Loaded 至 Unloaded，
    // 免得回收后用户切字号时找不到原始字阶。离树或停用角色时必须同时解开事件和登记。
    private sealed class ActiveText(TextBlock owner, Baseline original)
    {
        internal Baseline Original { get; set; } = original;
        internal void OnUnloaded(object sender, RoutedEventArgs args) => Detach(owner, this);
    }

    private static readonly ConditionalWeakTable<TextBlock, ActiveText> LoadedText = new();
    private static readonly UiAppearanceProfile Default = new();
    private static UiAppearanceProfile _profile = Default;
    private static FontFamily? _family;
    internal static int Revision { get; private set; }

    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(InterfaceTypography), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject target) => (bool)target.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject target, bool value) => target.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not TextBlock text) return;
        if (args.NewValue is true)
        {
            text.Loaded += OnLoaded;
            if (text.IsLoaded) Attach(text);
        }
        else
        {
            text.Loaded -= OnLoaded;
            Detach(text);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs args) => Attach((TextBlock)sender);

    private static Baseline? ReadBaseline(TextBlock text) =>
        // 排除等宽数据、图标及局部指定字体，包括以微软雅黑作末级回退的数据字体。
        text.FontFamily.Source is UiAppearanceProfile.DefaultFamily or "Bahnschrift SemiCondensed, Microsoft YaHei UI"
            ? new(text.FontSize, text.FontFamily, text.FontWeight, text.LineHeight) : null;

    // 离屏测量不会触发 Loaded。为启用界面排版的角色应用一次当前设置，无需跟踪临时控件。
    internal static TextBlock ForMeasurement(Style style, FontFamily? family = null)
    {
        var text = new TextBlock { Style = style };
        if (family is not null) text.FontFamily = family;
        if (ReadBaseline(text) is { } original) Update(text, original, _profile, _family);
        return text;
    }

    // Popup 在首次 Loaded 前即按内容定高。提前登记这些即将上树的真实文字，
    // Loaded 会复用同一份基准，Unloaded 仍负责还原，数据和图标角色继续跳过。
    internal static void PrepareForMeasurement(params ReadOnlySpan<TextBlock> labels)
    {
        foreach (var text in labels)
            if (GetEnabled(text)) Attach(text);
    }

    private static void Attach(TextBlock text)
    {
        if (LoadedText.TryGetValue(text, out _) || ReadBaseline(text) is not { } original) return;
        var active = new ActiveText(text, original);
        text.Unloaded += active.OnUnloaded;
        LoadedText.Add(text, active);
        Update(text, original, _profile, _family);
    }

    private static void Detach(TextBlock text, ActiveText? expected = null)
    {
        if (!LoadedText.TryGetValue(text, out var active) || (expected is not null && active != expected)) return;
        text.Unloaded -= active.OnUnloaded;
        LoadedText.Remove(text);
        if (_profile != Default) Update(text, active.Original, Default, null);
    }

    // 响应式布局传入未缩放的字号和行高。未加载的文字由下一次 Attach 接管。
    internal static void SetBaseSize(TextBlock text, double size, double lineHeight)
    {
        if (!LoadedText.TryGetValue(text, out var active))
        {
            text.FontSize = size;
            text.LineHeight = lineHeight;
            return;
        }
        var original = active.Original;
        if (original.Size == size && original.LineHeight == lineHeight) return;
        var updated = original with { Size = size, LineHeight = lineHeight };
        active.Original = updated;
        Update(text, updated, _profile, _family);
    }

    // 仅用于字号、行高、字体、字重全由样式提供的文字。两种样式可能都启用排版，
    // 此时 Enabled 不变，须移除上一个角色留下的本地值并以新样式重新取基准。
    internal static void ChangeStyle(TextBlock text, Style style)
    {
        if (ReferenceEquals(text.Style, style)) return;
        text.Style = style;
        Detach(text);
        text.ClearValue(TextBlock.FontSizeProperty);
        text.ClearValue(TextBlock.LineHeightProperty);
        text.ClearValue(TextBlock.FontFamilyProperty);
        text.ClearValue(TextBlock.FontWeightProperty);
        if (text.IsLoaded && GetEnabled(text)) Attach(text);
    }

    internal static void Apply(UiAppearanceProfile value)
    {
        if (_profile.FontFamily == value.FontFamily && _profile.FontSize == value.FontSize
            && _profile.FontWeight == value.FontWeight) return;
        _profile = value;
        Revision++;
        _family = value.FontFamily.Length == 0 ? null : new FontFamily($"{value.FontFamily}, Microsoft YaHei UI, Segoe UI");
        foreach (var (text, active) in LoadedText) Update(text, active.Original, value, _family);
    }

    private static void Update(TextBlock text, Baseline original, UiAppearanceProfile profile, FontFamily? family)
    {
        var size = profile.Scale(original.Size);
        var face = family ?? original.Family;
        var weight = profile.FontWeight switch
        {
            UiAppearanceProfile.Medium => Math.Max(original.Weight.Weight, (ushort)500),
            UiAppearanceProfile.SemiBold => Math.Max(original.Weight.Weight, (ushort)600),
            _ => original.Weight.Weight
        };
        if (Math.Abs(text.FontSize - size) > 0.001) text.FontSize = size;
        if (text.FontFamily.Source != face.Source) text.FontFamily = face;
        if (text.FontWeight.Weight != weight) text.FontWeight = new FontWeight { Weight = weight };
        if (original.LineHeight > 0 && Math.Abs(text.LineHeight - profile.Scale(original.LineHeight)) > 0.001)
            text.LineHeight = profile.Scale(original.LineHeight);
    }
}
