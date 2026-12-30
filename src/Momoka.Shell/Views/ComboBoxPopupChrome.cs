using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using Momoka.Diagnostics;
using Momoka.Theming;
using Windows.UI.ViewManagement;

namespace Momoka.Shell.Views;

/// <summary>
/// 设置卡片内下拉的展开材质。Popup 是独立浮层，不能把卡片的半透明色直接再叠一次（那会变成两层提亮）。
/// 在原生 PopupBorder 内使用 SystemBackdropElement，先画宿主同档 Mica，再画实际卡片与画布的合并叠层；
/// 底材限定在列表内，既遮住后方控件，也保留 PopupBorder 的原生投影。
/// 关闭透明效果、Mica 不可用或高对比度时回到对应的实色或系统色。圆角、主题阴影和 Z 轴抬升仍由原生模板负责。
/// </summary>
public static class ComboBoxPopupChrome
{
    // WinUI 2.7.0 generic.xaml: DefaultComboBoxStyle 的 PopupBorder 从主题资源取圆角。
    // 局部覆盖保留原生模板，其他浮层仍从应用主题取值。
    private const string OverlayCornerRadiusKey = "OverlayCornerRadius";

    public static readonly DependencyProperty MatchControlCornerRadiusProperty = DependencyProperty.RegisterAttached(
        "MatchControlCornerRadius", typeof(bool), typeof(ComboBoxPopupChrome), new PropertyMetadata(false, OnMatchChanged));

    public static readonly DependencyProperty SettingsCardMaterialProperty = DependencyProperty.RegisterAttached(
        "SettingsCardMaterial", typeof(bool), typeof(ComboBoxPopupChrome), new PropertyMetadata(false, OnSettingsCardMaterialChanged));

    private static readonly DependencyProperty CallbackTokenProperty = DependencyProperty.RegisterAttached(
        "CallbackToken", typeof(long), typeof(ComboBoxPopupChrome), new PropertyMetadata(0L));

    private static readonly DependencyProperty MaterialStateProperty = DependencyProperty.RegisterAttached(
        "MaterialState", typeof(SettingsCardMaterialState), typeof(ComboBoxPopupChrome), new PropertyMetadata(null));

    public static bool GetMatchControlCornerRadius(DependencyObject target) =>
        (bool)target.GetValue(MatchControlCornerRadiusProperty);

    public static void SetMatchControlCornerRadius(DependencyObject target, bool value) =>
        target.SetValue(MatchControlCornerRadiusProperty, value);

    public static bool GetSettingsCardMaterial(DependencyObject target) =>
        (bool)target.GetValue(SettingsCardMaterialProperty);

    public static void SetSettingsCardMaterial(DependencyObject target, bool value) =>
        target.SetValue(SettingsCardMaterialProperty, value);

    private static void OnMatchChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not ComboBox combo) return;
        if (args.NewValue is true)
        {
            var token = combo.RegisterPropertyChangedCallback(Control.CornerRadiusProperty, OnCornerRadiusChanged);
            combo.SetValue(CallbackTokenProperty, token);
            ApplyCornerRadius(combo);
        }
        else if (combo.ReadLocalValue(CallbackTokenProperty) is long token)
        {
            combo.UnregisterPropertyChangedCallback(Control.CornerRadiusProperty, token);
            combo.ClearValue(CallbackTokenProperty);
            combo.Resources.Remove(OverlayCornerRadiusKey);
        }
    }

    private static void OnCornerRadiusChanged(DependencyObject target, DependencyProperty property) =>
        ApplyCornerRadius((ComboBox)target);

    private static void ApplyCornerRadius(ComboBox combo) =>
        combo.Resources[OverlayCornerRadiusKey] = combo.CornerRadius;

    private static void OnSettingsCardMaterialChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not ComboBox combo) return;
        if (args.NewValue is true)
        {
            var state = new SettingsCardMaterialState(combo);
            combo.SetValue(MaterialStateProperty, state);
            state.Attach();
        }
        else if (combo.ReadLocalValue(MaterialStateProperty) is SettingsCardMaterialState state)
        {
            combo.ClearValue(MaterialStateProperty);
            state.Detach();
        }
    }

    private sealed class SettingsCardMaterialState
    {
        private readonly ComboBox _combo;
        private Popup? _popup;
        private Border? _frame;
        private Grid? _surface;
        private UIElement? _content;
        private SystemBackdropElement? _backdropElement;
        private readonly SolidColorBrush _veil = new();
        private readonly ResourceDictionary _material = new() { Source = new Uri("ms-appx:///Theme/SettingsCardPopup.xaml") };
        private long _templateToken;
        private long _backgroundToken;
        private bool _attached;
        private bool _watching;

        internal SettingsCardMaterialState(ComboBox combo) => _combo = combo;

        internal void Attach()
        {
            if (_attached) return;
            _attached = true;
            _templateToken = _combo.RegisterPropertyChangedCallback(Control.TemplateProperty, OnTemplateChanged);
            _combo.Loaded += OnLoaded;
            _combo.Unloaded += OnUnloaded;
            _combo.ActualThemeChanged += OnActualThemeChanged;
            _combo.DropDownOpened += OnDropDownOpening;
            _combo.Resources.MergedDictionaries.Add(_material);
            if (_combo.IsLoaded) OnLoaded(_combo, new RoutedEventArgs());
        }

        internal void Detach()
        {
            if (!_attached) return;
            _attached = false;
            _combo.UnregisterPropertyChangedCallback(Control.TemplateProperty, _templateToken);
            _combo.Loaded -= OnLoaded;
            _combo.Unloaded -= OnUnloaded;
            _combo.ActualThemeChanged -= OnActualThemeChanged;
            _combo.DropDownOpened -= OnDropDownOpening;
            OnUnloaded(_combo, new RoutedEventArgs());
            _combo.Resources.MergedDictionaries.Remove(_material);
        }

        private void OnTemplateChanged(DependencyObject sender, DependencyProperty property) => BindTemplate();
        private void OnLoaded(object sender, RoutedEventArgs args)
        {
            if (!_watching)
            {
                _watching = true;
                ThemeHost.Changed += OnThemeChanged;
            }
            BindTemplate();
        }
        private void OnUnloaded(object sender, RoutedEventArgs args)
        {
            if (_watching) ThemeHost.Changed -= OnThemeChanged;
            _watching = false;
            ReleasePopup();
        }
        private void OnActualThemeChanged(FrameworkElement sender, object args) => BindTemplate();
        private void OnDropDownOpening(object? sender, object args) => BindTemplate();
        private void OnThemeChanged(UiTheme theme) => Apply();

        private void BindTemplate()
        {
            if (!_attached || !_combo.IsLoaded) return;
            // Popup 是独立 HWND；保留原生 PopupBorder / ThemeShadow，只接管展开底材和卡片叠层。
            var popup = TemplatePart("Popup") as Popup;
            var frame = TemplatePart("PopupBorder") as Border;
            if (!ReferenceEquals(popup, _popup) || !ReferenceEquals(frame, _frame))
            {
                ReleasePopup();
                _popup = popup;
            }
            if (_surface is null && frame?.Child is { } content)
            {
                _frame = frame;
                // 高对比度可能只替换 ThemeResource 而不改变 ActualTheme；跟随原生边框的真实资源切换。
                _backgroundToken = frame.RegisterPropertyChangedCallback(Border.BackgroundProperty, OnFrameBackgroundChanged);
                _content = content;
                var padding = frame.Padding;
                var thickness = frame.BorderThickness;
                var radius = frame.CornerRadius;
                var innerRadius = new CornerRadius(Math.Max(0, radius.TopLeft - thickness.Left),
                    Math.Max(0, radius.TopRight - thickness.Right), Math.Max(0, radius.BottomRight - thickness.Right),
                    Math.Max(0, radius.BottomLeft - thickness.Left));
                var margin = new Thickness(-padding.Left, -padding.Top, -padding.Right, -padding.Bottom);
                _backdropElement = new SystemBackdropElement { CornerRadius = innerRadius, Margin = margin, IsHitTestVisible = false };
                var veil = new Border { Background = _veil, CornerRadius = innerRadius, Margin = margin, IsHitTestVisible = false };
                _surface = new Grid();
                frame.Child = null;
                _surface.Children.Add(_backdropElement);
                _surface.Children.Add(veil);
                _surface.Children.Add(content);
                frame.Child = _surface;
            }
            Apply();
        }

        private object? TemplatePart(string name) => typeof(Control)
            .GetMethod("GetTemplateChild", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(_combo, [name]);

        private void OnFrameBackgroundChanged(DependencyObject sender, DependencyProperty property) => Apply();

        private void ReleasePopup()
        {
            ClearBackdrop();
            if (_frame is not null) _frame.UnregisterPropertyChangedCallback(Border.BackgroundProperty, _backgroundToken);
            if (_frame is not null && ReferenceEquals(_frame.Child, _surface))
            {
                if (_content is not null) _surface!.Children.Remove(_content);
                _frame.Child = _content;
            }
            _frame = null;
            _surface = null;
            _content = null;
            _backdropElement = null;
            _popup = null;
        }

        private void ClearBackdrop()
        {
            try { if (_backdropElement?.SystemBackdrop is not null) _backdropElement.SystemBackdrop = null; }
            catch (Exception error) when (error is COMException or InvalidOperationException or NotSupportedException)
            {
                Log.Warn("设置下拉材质", "释放设置下拉底材失败", error);
            }
        }

        private void Apply()
        {
            if (!_attached || !_combo.IsLoaded || _popup is null || _backdropElement is null) return;
            // 宿主公布自己实际挂接的底材；页内回退使用 BaseAlt，独立设置窗使用 Base。
            MicaKind? kind = null;
            for (DependencyObject? node = _combo; node is not null; node = VisualTreeHelper.GetParent(node))
                if (node is FrameworkElement element && element.Resources.TryGetValue(SettingsCardPopupMaterial.WindowMicaKey, out var source))
                {
                    kind = source is MicaKind value ? value : null;
                    break;
                }
            var mode = SettingsCardPopupMaterialMode.CompositeFallback;
            try
            {
                var highContrast = new AccessibilitySettings().HighContrast;
                mode = SettingsCardPopupMaterial.Resolve(highContrast, ThemeHost.TransparencyEnabled, kind.HasValue && MicaController.IsSupported());
                if (mode == SettingsCardPopupMaterialMode.Native)
                {
                    // 不覆写模板的 ThemeResource，高对比度切换与系统色由字典即时处理。
                    ClearBackdrop();
                    SetFill(default);
                    return;
                }
                SetFill(ComposeCard(mode == SettingsCardPopupMaterialMode.MicaCardVeil));
                if (mode == SettingsCardPopupMaterialMode.MicaCardVeil)
                {
                    // MicaBackdrop 自己管理每个目标的生命周期、主题与高对比度；同一实例在重复展开时复用。
                    if (_backdropElement.SystemBackdrop is not MicaBackdrop backdrop || backdrop.Kind != kind!.Value)
                        _backdropElement.SystemBackdrop = new MicaBackdrop { Kind = kind!.Value };
                }
                else ClearBackdrop();
            }
            catch (Exception error) when (error is COMException or InvalidOperationException or NotSupportedException)
            {
                Log.Warn("设置下拉材质", "无法挂接系统底材，退回与卡片一致的实色弹层", error);
                SetFill(ComposeCard(mica: false));
                ClearBackdrop();
            }
        }

        private ThemeColor ComposeCard(bool mica)
        {
            var layers = new List<ThemeColor>();
            for (DependencyObject? node = _combo; node is not null; node = VisualTreeHelper.GetParent(node))
            {
                // 只取卡片到根画布的底色，不带入选择框/行自己的状态底。
                if (node is Border { Name: "SettingsSectionCard" }) layers.Clear();
                if (layers.Count == 0 && node is not Border { Name: "SettingsSectionCard" }) continue;
                var brush = node switch
                {
                    Border border => border.Background,
                    Panel panel => panel.Background,
                    Control control => control.Background,
                    _ => null
                };
                if (brush is SolidColorBrush { Color: var c } solid)
                    layers.Add(ThemeColor.Rgb(c.R, c.G, c.B).WithAlpha((byte)Math.Round(c.A * solid.Opacity)));
            }
            var fill = mica ? default : ThemeHost.Current.Colors.Window.WithAlpha(255);
            for (var i = layers.Count - 1; i >= 0; i--) fill = SettingsCardPopupMaterial.Over(fill, layers[i]);
            if (layers.Count == 0) return ThemeHost.Current.Colors.SurfaceAlt.WithAlpha(255);
            return fill;
        }

        private void SetFill(ThemeColor fill)
        {
            _veil.Color = ThemeHost.ToColor(fill);
        }
    }
}
