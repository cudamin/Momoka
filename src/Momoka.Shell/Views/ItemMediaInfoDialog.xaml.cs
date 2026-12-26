using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.Infrastructure;

namespace Momoka.Shell.Views;

/// <summary>
/// 卡片「更多 → 媒体信息」那张只读表：内容由 <see cref="ItemDetail.MediaInfo"/> 算好，这里只负责摆出来。
/// 数据由 <c>ItemCommands.MediaInfoAsync</c> 按需读回（<see cref="EmbyFields.MediaInfo"/>），弹窗自己不碰网络。
/// </summary>
public sealed partial class ItemMediaInfoDialog : ContentDialog
{
    public ItemMediaInfoDialog(EmbyItem item, IReadOnlyList<InfoRow> rows)
    {
        InitializeComponent();

        // 对话框摆在 XamlRoot 的浮层根上，从提出它的那棵树上继承不到主题 —— 不点明就会按 Windows 应用模式来。
        RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        ItemTitle.Text = item.Name;
        InfoRows.ItemsSource = rows;
    }
}
