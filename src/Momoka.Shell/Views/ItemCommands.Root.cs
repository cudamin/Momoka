using Microsoft.UI.Xaml;

namespace Momoka.Shell.Views;

internal static partial class ItemCommands
{
    /// <summary>
    /// 弹对话框要的那个根。取不到就什么都不做 —— 这一句只在窗口已经关掉的路上成立，那时候也没有人在等这张表。
    /// </summary>
    private static XamlRoot? Root(FrameworkElement owner) => owner.XamlRoot;
}
