using Microsoft.UI.Xaml;
using Momoka.Emby;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// 「媒体信息」弹窗的 WinUI 那一段：读好的条目与信息行交给 <see cref="ItemMediaInfoDialog"/> 摆出来。
/// 单独一份 partial 让离线夹具只编译取数与竞态守卫（ItemCommands.MediaInfo.cs），弹窗本身由边界桩记录。
/// </summary>
internal static partial class ItemCommands
{
    private static async Task PresentMediaInfo(FrameworkElement owner, EmbyItem full, IReadOnlyList<InfoRow> rows)
    {
        if (Root(owner) is not { } root) return;
        var dialog = new ItemMediaInfoDialog(full, rows) { XamlRoot = root };
        void Unloaded(object sender, RoutedEventArgs args) => dialog.Hide();
        owner.Unloaded += Unloaded;
        try { await dialog.ShowAsync(); }
        finally { owner.Unloaded -= Unloaded; }
    }
}
