using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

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
/// VisualState 的 Setter 走动画值，本地 Style 压不过它，所以这里不去改 Style，只把
/// EgDialogPrimaryButtonStyle / EgDialogSecondaryButtonStyle 已经声明过的 MinHeight、Padding 和主键字重
/// 按本地值写回模板部件 —— 本地值不在那条动画的管辖范围内，哪一颗当默认键结果都一样。
/// </para>
/// <para>
/// 三个数与 Styles.xaml 里那两条样式一致，由 DialogChromeTests 钉住；只改一处会立刻红。
/// public 类型与访问器只为 XAML 编译器读取附加属性元数据，不作为业务接口。
/// </para>
/// </summary>
public static class DialogFooter
{
    /// <summary>与 EgDialogPrimaryButtonStyle / EgDialogSecondaryButtonStyle 的 MinHeight 同一个数。</summary>
    private const double ButtonMinHeight = 32;

    /// <summary>与那两条样式的 Padding 同一个值。</summary>
    private static readonly Thickness ButtonPadding = new(11, 5, 11, 6);

    private static readonly (string Name, bool Primary)[] Roles =
        [("PrimaryButton", true), ("SecondaryButton", false), ("CloseButton", false)];

    public static readonly DependencyProperty KeepsSharedGeometryProperty = DependencyProperty.RegisterAttached(
        "KeepsSharedGeometry",
        typeof(bool),
        typeof(DialogFooter),
        new PropertyMetadata(false, OnKeepsSharedGeometryChanged));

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
        if (args.NewValue is not true) return;
        dialog.Opened += OnOpened;
        dialog.Loaded += OnLoaded;
        if (dialog.IsLoaded) Apply(dialog);
    }

    private static void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) => Apply(sender);

    private static void OnLoaded(object sender, RoutedEventArgs args) => Apply((ContentDialog)sender);

    private static void Apply(ContentDialog dialog)
    {
        // 只认模板里那个底栏网格：表自己的正文里要是也有叫这几个名字的按钮，一颗都不碰。
        if (TemplatePart(dialog, "CommandSpace") is not { } commandSpace) return;
        foreach (var (name, primary) in Roles)
        {
            if (TemplatePart(commandSpace, name) is not Button button) continue;
            button.MinHeight = ButtonMinHeight;
            button.Padding = ButtonPadding;
            if (primary) button.FontWeight = FontWeights.SemiBold;
        }
    }

    /// <summary>按名字取模板部件（弹窗的模板命名域在控件外面，只能走可视树）。</summary>
    private static DependencyObject? TemplatePart(DependencyObject root, string name)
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
