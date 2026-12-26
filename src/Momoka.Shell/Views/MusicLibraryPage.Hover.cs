using Microsoft.UI.Xaml;

namespace Momoka.Shell.Views;

public sealed partial class MusicLibraryPage
{
    /// <summary>曲目缩略图与封面墙格子上的暗罩随模板上树接入，离树时真正释放。</summary>
    private void OnCoverShadeLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement shade) return;
        // 同一回收池可能保留 XamlRoot 并重发 Loaded，图片的实际占用状态优先。
        if (VisualTreeHelper.GetParent(shade) is Grid cover)
            foreach (var child in cover.Children)
                if (child is Image image && !CardArtwork.IsRealized(image)) return;
        HoverMask.Attach(shade);
    }

    private void OnCoverShadeUnloaded(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement shade && !PreviewScrollWatch.IsConnected(shade)) HoverMask.Detach(shade);
    }
}
