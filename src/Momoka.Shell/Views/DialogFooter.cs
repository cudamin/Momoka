using Microsoft.UI.Text;

namespace Momoka.Shell.Views;

/// <summary>
/// 把弹窗底栏那三颗键（主、次、关闭）的几何钉回共享样式声明的值，由 Theme/Styles.xaml 的弹窗基础样式启用。
/// <para>
/// 框架的 DefaultContentDialogStyle 在 DefaultButton 不是 None 时，用 PrimaryAsDefaultButton /
/// SecondaryAsDefaultButton / CloseAsDefaultButton 这几个 VisualState 把那一颗的 Style 换成内置
/// AccentButtonStyle（Microsoft.WindowsAppSDK.WinUI 2.7.0 的 generic.xaml）。那条内置样式既没有
/// MinHeight 也没有半粗字，于是默认键比另两颗矮 1 DIP，又因为模板里三颗键都是
/// VerticalAlignment="Center"，矮的那颗在 32 DIP 的行里整体下移 1 DIP —— 底栏错开一条线
/// （2026-12-05 实测：识别弹窗主键 31、另两颗 32，Y 分别是 25 和 24）。
/// </para>
/// <para>
/// VisualState 的 Setter 走动画值，本地 Style 压不过它，所以这里不改模板按钮的 Style，只把
/// EgDialogPrimaryButtonStyle / EgDialogSecondaryButtonStyle 已经声明过的 MinHeight、Padding 和主键字重
/// 按本地值写回模板部件 —— 本地值不在那条动画的管辖范围内，哪一颗当默认键结果都一样。
/// </para>
/// <para>
/// 几何值在应用资源初始化后读取，与 Styles.xaml 中两条样式引用相同资源。
/// public 类型与访问器只为 XAML 编译器读取附加属性元数据，不作为业务接口。
/// </para>
/// </summary>
public static class DialogFooter
{
    private static readonly (string Name, bool Primary)[] Roles =
        [("PrimaryButton", true), ("SecondaryButton", false), ("CloseButton", false)];

    public static readonly DependencyProperty KeepsSharedGeometryProperty = DependencyProperty.RegisterAttached(
        "KeepsSharedGeometry",
        typeof(bool),
        typeof(DialogFooter),
        new PropertyMetadata(false, OnKeepsSharedGeometryChanged));

    private static readonly DependencyProperty DefaultCallbackProperty = DependencyProperty.RegisterAttached(
        "DefaultCallback", typeof(long), typeof(DialogFooter), new PropertyMetadata(0L));

    public static void SetKeepsSharedGeometry(DependencyObject target, bool value) =>
        target.SetValue(KeepsSharedGeometryProperty, value);

    public static bool GetKeepsSharedGeometry(DependencyObject target) =>
        (bool)target.GetValue(KeepsSharedGeometryProperty);

    private static void OnKeepsSharedGeometryChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not ContentDialog dialog) return;
        // 样式可能先被隐式那条应用、再被某张表自己的 Style 换掉；重复赋值也只留一份处理器。
        dialog.Opened -= OnOpened;
        dialog.Loaded -= OnLoaded;
        if (dialog.ReadLocalValue(DefaultCallbackProperty) is long token)
        {
            dialog.UnregisterPropertyChangedCallback(ContentDialog.DefaultButtonProperty, token);
            dialog.ClearValue(DefaultCallbackProperty);
        }
        if (args.NewValue is not true)
        {
            RestorePrimary(dialog);
            return;
        }
        dialog.SetValue(DefaultCallbackProperty, dialog.RegisterPropertyChangedCallback(
            ContentDialog.DefaultButtonProperty, static (target, _) => UpdatePrimary((ContentDialog)target)));
        dialog.Opened += OnOpened;
        dialog.Loaded += OnLoaded;
        if (dialog.IsLoaded) Apply(dialog);
    }

    // WinUI 已把默认键换成强调色。只处理共享的主槽样式，保留调用方的危险样式和默认键行为。
    // 同一窗口会从编辑切到确认再返回（如换封面），不能让临时样式留到下一步。
    private static void UpdatePrimary(ContentDialog dialog)
    {
        var resources = Application.Current.Resources;
        if (dialog.DefaultButton is ContentDialogButton.Close or ContentDialogButton.Secondary)
        {
            if (dialog.PrimaryButtonStyle == (Style)resources["EgDialogPrimaryButtonStyle"]
                && dialog.ReadLocalValue(ContentDialog.PrimaryButtonStyleProperty) == DependencyProperty.UnsetValue)
                dialog.PrimaryButtonStyle = (Style)resources["EgDialogAlternatePrimaryButtonStyle"];
        }
        else RestorePrimary(dialog);
    }

    private static void RestorePrimary(ContentDialog dialog)
    {
        if (dialog.PrimaryButtonStyle == (Style)Application.Current.Resources["EgDialogAlternatePrimaryButtonStyle"])
            dialog.ClearValue(ContentDialog.PrimaryButtonStyleProperty);
    }

    private static void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) => Apply(sender);

    private static void OnLoaded(object sender, RoutedEventArgs args) => Apply((ContentDialog)sender);

    private static void Apply(ContentDialog dialog)
    {
        UpdatePrimary(dialog);
        // 只认模板里那个底栏网格：表自己的正文里要是也有叫这几个名字的按钮，一颗都不碰。
        if (DialogControls.TemplatePart(dialog, "CommandSpace") is not { } commandSpace) return;
        var height = (double)Application.Current.Resources["EgPickerRowHeight"];
        var padding = (Thickness)Application.Current.Resources["EgDialogButtonPadding"];
        foreach (var (name, primary) in Roles)
        {
            if (DialogControls.TemplatePart(commandSpace, name) is not Button button) continue;
            button.MinHeight = height;
            button.Padding = padding;
            if (primary) button.FontWeight = FontWeights.SemiBold;
        }
    }
}
