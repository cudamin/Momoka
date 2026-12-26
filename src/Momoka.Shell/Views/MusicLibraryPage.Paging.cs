using Microsoft.UI.Xaml;

namespace Momoka.Shell.Views;

public sealed partial class MusicLibraryPage
{
    public static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private async void OnMore(object sender, RoutedEventArgs args) => await ViewModel.LoadMoreAsync();

    private async void OnRetry(object sender, RoutedEventArgs args)
    {
        if (ViewModel.MoreAvailable) await ViewModel.LoadMoreAsync();
        else await ViewModel.ReloadAsync();
    }

    /// <summary>
    /// 播放栏悬浮压在封面墙上（外壳不再整行预留），滚动区自己留避让：末行／「加载更多」
    /// 能滚到栏上方。clearance 为 0 时回到出厂内边距。墙保留原有的 32 底边。
    /// </summary>
    internal void SetPlayerClearance(double clearance)
    {
        MusicWall.Padding = new Thickness(0, 0, 20, 32 + clearance);
        WallMoreButton.Margin = new Thickness(0, 16, 20, clearance);
        MusicRows.Padding = new Thickness(0, 0, 20, clearance);
    }
}
