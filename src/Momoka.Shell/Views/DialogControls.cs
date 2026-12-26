using Microsoft.UI.Xaml.Data;
using Momoka.Shell.Localization;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>为代码构造的表单提供和 XAML 弹窗相同的局部资源。每个作用域独立，避免跨窗口共享当前主题。</summary>
public static class DialogControls
{
    // RadioButton 分别请求交互状态和选中状态。ToggleButton 模板需合并两者，
    // 否则最后到达的 Checked 会盖掉此前的 Disabled、PointerOver 和 Pressed。
    public static readonly DependencyProperty RadioChoiceProperty = DependencyProperty.RegisterAttached(
        "RadioChoice", typeof(bool), typeof(DialogControls), new PropertyMetadata(false, OnRadioChoiceChanged));

    public static bool GetRadioChoice(DependencyObject target) => (bool)target.GetValue(RadioChoiceProperty);
    public static void SetRadioChoice(DependencyObject target, bool value) => target.SetValue(RadioChoiceProperty, value);

    private static void OnRadioChoiceChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not RadioButton radio) return;
        radio.Loaded -= SetChoiceStates;
        if (args.NewValue is true) radio.Loaded += SetChoiceStates;
        if (radio.IsLoaded) SetChoiceStates(radio, null);
    }

    private static void SetChoiceStates(object sender, RoutedEventArgs? args)
    {
        var radio = (RadioButton)sender;
        if (TemplatePart(radio, "ContentPresenter") is not ContentPresenter face) return;
        var enabled = GetRadioChoice(radio);
        VisualStateManager.SetCustomVisualStateManager(face, enabled ? new ChoiceStates() : null);
        if (enabled) VisualStateManager.GoToState(radio, ChoiceStates.Current(radio), false);
    }

    private sealed partial class ChoiceStates : VisualStateManager
    {
        internal static string Current(RadioButton radio) =>
            RadioChoiceState.Resolve(radio.IsChecked == true, radio.IsEnabled, radio.IsPressed, radio.IsPointerOver);

        protected override bool GoToStateCore(Control control, FrameworkElement templateRoot, string stateName,
            VisualStateGroup group, VisualState state, bool useTransitions)
        {
            if (control is RadioButton radio && group?.Name == "CommonStates")
            {
                stateName = Current(radio);
                state = group.States.Single(s => s.Name == stateName);
            }
            return base.GoToStateCore(control, templateRoot, stateName, group, state, useTransitions);
        }
    }

    // TimePicker → FlyoutButton → ContentPresenter 的双层 TemplateBinding 会丢失应用样式中的圆角和画刷。
    // 在实际表面直接绑定到选择器，保留原生悬停、按下和禁用动画的优先级。
    public static readonly DependencyProperty AlignTimeButtonProperty = DependencyProperty.RegisterAttached(
        "AlignTimeButton", typeof(bool), typeof(DialogControls), new PropertyMetadata(false, OnAlignTimeButtonChanged));

    public static bool GetAlignTimeButton(DependencyObject target) => (bool)target.GetValue(AlignTimeButtonProperty);
    public static void SetAlignTimeButton(DependencyObject target, bool value) => target.SetValue(AlignTimeButtonProperty, value);

    private static void OnAlignTimeButtonChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not TimePicker picker) return;
        picker.Loaded -= AlignButton;
        if (args.NewValue is not true) return;
        picker.Loaded += AlignButton;
        if (picker.IsLoaded) AlignButton(picker, null);
    }

    private static void AlignButton(object sender, RoutedEventArgs? args)
    {
        var picker = (TimePicker)sender;
        if (TemplatePart(picker, "FlyoutButton") is not Button button) return;
        button.MinHeight = picker.MinHeight;
        button.ApplyTemplate();
        if (TemplatePart(button, "ContentPresenter") is ContentPresenter face)
        {
            // 2.7 的原生按钮还在无圆角的外层 Grid 铺了同一块玻璃，会留下方角并叠深底色。
            if (VisualTreeHelper.GetParent(face) is Grid backdrop) backdrop.Background = null;
            face.CornerRadius = picker.CornerRadius;
            face.BorderThickness = picker.BorderThickness;
            face.SetBinding(ContentPresenter.BackgroundProperty, FromPicker(nameof(picker.Background)));
            face.SetBinding(ContentPresenter.BorderBrushProperty, FromPicker(nameof(picker.BorderBrush)));
        }
        button.CornerRadius = picker.CornerRadius;

        Binding FromPicker(string property) => new() { Source = picker, Path = new PropertyPath(property) };
    }

    // 同一张对话框内切换确认层。清空外层按钮文字会使原生模板进入 NoneVisible，避免出现两个含义不同的“取消”。
    internal sealed class Confirmation(ContentDialog dialog, ContentControl editor, Border cover, Button cancel)
    {
        private string _primary = "";
        private string _close = "";
        private ContentDialogButton _default;

        internal void Show()
        {
            if (cover.Visibility == Visibility.Visible) return;
            _primary = dialog.PrimaryButtonText;
            _close = dialog.CloseButtonText;
            _default = dialog.DefaultButton;
            dialog.DefaultButton = ContentDialogButton.None;
            dialog.PrimaryButtonText = dialog.CloseButtonText = "";
            editor.IsEnabled = false;
            cover.Visibility = Visibility.Visible;
            // 行菜单轻关闭时会尝试把焦点交还给入口，待它收起后再进入确认层。
            cancel.DispatcherQueue.TryEnqueue(() =>
            {
                if (cover.Visibility == Visibility.Visible && cancel.IsLoaded && cancel.IsEnabled)
                    cancel.Focus(FocusState.Programmatic);
            });
        }

        internal void Hide()
        {
            if (cover.Visibility != Visibility.Visible) return;
            dialog.PrimaryButtonText = _primary;
            dialog.CloseButtonText = _close;
            dialog.DefaultButton = _default;
            editor.IsEnabled = true;
            cover.Visibility = Visibility.Collapsed;
        }
    }

    internal static void LabelIcon(Button button, string label)
    {
        var name = UiText.Translate(label);
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
    }

    // 原生默认优先上弹，首行长菜单或异步变宽的预告菜单会伸出客户区。按按钮位置朝可用空间较大的一侧展开，
    // 仍由 MenuFlyout 在工作区边缘翻转，锚点、焦点与点外关闭不变。
    internal static void ShowAtMenuAnchor(this MenuFlyout menu, FrameworkElement anchor)
    {
        var root = anchor.XamlRoot;
        var center = anchor.TransformToVisual(root.Content).TransformPoint(new(anchor.ActualWidth / 2, anchor.ActualHeight / 2));
        var left = center.X < root.Size.Width / 2;
        menu.Placement = center.Y < root.Size.Height / 2
            ? left ? FlyoutPlacementMode.BottomEdgeAlignedLeft : FlyoutPlacementMode.BottomEdgeAlignedRight
            : left ? FlyoutPlacementMode.TopEdgeAlignedLeft : FlyoutPlacementMode.TopEdgeAlignedRight;
        menu.ShowAt(anchor);
    }

    internal static MenuFlyoutSubItem SubMenu(string text, string glyph) => new()
    {
        Style = (Style)Application.Current.Resources["EgPanelSubMenuItemStyle"],
        Text = text,
        Icon = new FontIcon { Glyph = glyph }
    };

    internal static MenuFlyoutItem MenuItem(string text, bool enabled = true, string? glyph = null) => new()
    {
        Style = (Style)Application.Current.Resources["EgPanelMenuItemStyle"],
        Text = text,
        Icon = glyph is null ? null : new FontIcon { Glyph = glyph },
        IsEnabled = enabled
    };

    internal static Thickness ScrollBarLane => (Thickness)Application.Current.Resources["EgScrollBarLane"];

    internal static void Apply(FrameworkElement scope) =>
        scope.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("ms-appx:///Theme/DialogControls.xaml") });

    /// <summary>按名字取模板部件（弹窗的模板命名域在控件外面，只能走可视树）。</summary>
    internal static DependencyObject? TemplatePart(DependencyObject root, string name)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
            {
                var child = VisualTreeHelper.GetChild(node, index);
                if (child is FrameworkElement { Name: var childName } && childName == name) return child;
                queue.Enqueue(child);
            }
        }
        return null;
    }
}
