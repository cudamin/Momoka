using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Momoka.Shell.Views;

internal static class PanelDismissal
{
    // 键盘重开面板后，指针可能仍停在关闭钮上。提示气泡不接管 Esc，菜单和确认层则先自行处理。
    internal static bool HasChildPopup(XamlRoot? root) => root is not null
        && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.IsOpen && popup.Child is not ToolTip);
}
