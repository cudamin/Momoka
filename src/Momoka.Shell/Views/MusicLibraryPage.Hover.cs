using Microsoft.UI.Xaml;

namespace Momoka.Shell.Views;

public sealed partial class MusicLibraryPage
{
    /// <summary>曲目缩略图与封面墙格子上的暗罩随模板上树接入，离树时真正释放。</summary>
    private void OnCoverShadeLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement shade) HoverMask.Attach(shade);
    }

    private void OnCoverShadeUnloaded(object sender, RoutedEventArgs args)
    {
        // 回收容器偶发「还在屏上却报 Unloaded」的幻影；只有真离树（XamlRoot 为空）才解除并释放。
        if (sender is FrameworkElement { XamlRoot: null } shade) HoverMask.Detach(shade);
    }
}
