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
    private static readonly ConditionalWeakTable<TextBlock, Baseline> LoadedText = new();
    private static readonly UiAppearanceProfile Default = new();
    private static UiAppearanceProfile _profile = Default;
    private static FontFamily? _family;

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
            text.Unloaded += OnUnloaded;
            if (text.IsLoaded) Attach(text);
        }
        else
        {
            text.Loaded -= OnLoaded;
            text.Unloaded -= OnUnloaded;
            Detach(text);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs args) => Attach((TextBlock)sender);
    private static void OnUnloaded(object sender, RoutedEventArgs args) => Detach((TextBlock)sender);

    private static void Attach(TextBlock text)
    {
        if (LoadedText.TryGetValue(text, out _)) return;
        var source = text.FontFamily.Source;
        // 排除等宽数据、图标及局部指定字体，包括以微软雅黑作末级回退的数据字体。
        if (source is not (UiAppearanceProfile.DefaultFamily or "Bahnschrift SemiCondensed, Microsoft YaHei UI")) return;
        var original = new Baseline(text.FontSize, text.FontFamily, text.FontWeight, text.LineHeight);
        LoadedText.Add(text, original);
        Update(text, original, _profile, _family);
    }

    private static void Detach(TextBlock text)
    {
        if (!LoadedText.TryGetValue(text, out var original)) return;
        LoadedText.Remove(text);
        if (_profile != Default) Update(text, original, Default, null);
    }

    // 响应式布局传入未缩放的字号和行高。未加载的文字由下一次 Attach 接管。
    internal static void SetBaseSize(TextBlock text, double size, double lineHeight)
    {
        if (!LoadedText.TryGetValue(text, out var original))
        {
            text.FontSize = size;
            text.LineHeight = lineHeight;
            return;
        }
        if (original.Size == size && original.LineHeight == lineHeight) return;
        var updated = original with { Size = size, LineHeight = lineHeight };
        LoadedText.AddOrUpdate(text, updated);
        Update(text, updated, _profile, _family);
    }

    // 仅用于字号、行高、字体、字重全由样式提供的文字。两种样式可能都启用排版，
    // 此时 Enabled 不变，须移除上一个角色留下的本地值并以新样式重新取基准。
    internal static void ChangeStyle(TextBlock text, Style style)
    {
        if (ReferenceEquals(text.Style, style)) return;
        text.Style = style;
        LoadedText.Remove(text);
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
        _family = value.FontFamily.Length == 0 ? null : new FontFamily($"{value.FontFamily}, Microsoft YaHei UI, Segoe UI");
        foreach (var (text, original) in LoadedText) Update(text, original, value, _family);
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
