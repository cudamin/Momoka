using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Momoka.Diagnostics;
using Momoka.Music;

namespace Momoka.Shell.Views;

public sealed partial class MusicLibraryPage
{
    private const int SectionDurationMs = 120;
    private const double SectionRise = 4;

    public static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// 分区互斥由这里保证：<see cref="ToggleButton"/> 只认得自己，点第二颗不会替第一颗取消；
    /// 再点已选中的那一颗则要把它按回去，否则一排里会一颗都不亮。
    /// </summary>
    private async void OnSectionClick(object sender, RoutedEventArgs args)
    {
        try { await SelectSectionAsync(sender); }
        catch (Exception error) { Log.Warn("音乐库", "分区切换失败", error); }
    }

    private async Task SelectSectionAsync(object sender)
    {
        if (_released || sender is not ToggleButton { Tag: string tag } || !int.TryParse(tag, out var index)) return;
        var section = (MusicSection)index;
        foreach (var tab in SectionTabs.Children.OfType<ToggleButton>())
            tab.IsChecked = ReferenceEquals(tab, sender);
        if (ViewModel.Section == section) return;

        StopSectionMotion();
        // 空分区由空态自己的 VisibilityReveal 负责，空列表无需入场或滚动。
        if (!await ViewModel.SelectAsync(section) || _released || ViewModel.Section != section || ViewModel.Rows.Count == 0) return;
        // 新数据已就绪，第一帧就能看到内容。只在用户换分区时轻提一次，刷新和追加不经过这里。
        var wall = MusicCatalog.UsesCoverWall(section);
        HomeMotion.RevealSection(wall ? WallHost : TrackView, SectionDurationMs, SectionRise);
        if (wall)
            MusicWall.ScrollView?.ScrollTo(0, 0,
                new ScrollingScrollOptions(ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore));
    }

    private void StopSectionMotion()
    {
        HomeMotion.Stop(WallHost);
        HomeMotion.Stop(TrackView);
    }

    // 首屏重试、原生提交和回车补搜会替换整批内容。组字和追加下一页不受影响。
    private async Task ReloadSectionAsync()
    {
        if (_released) return;
        try
        {
            StopSectionMotion();
            await ViewModel.ReloadAsync();
        }
        catch (Exception error) { Log.Warn("音乐库", "刷新音乐列表失败", error); }
    }

    private async void OnMore(object sender, RoutedEventArgs args) => await ViewModel.LoadMoreAsync();

    private async void OnRetry(object sender, RoutedEventArgs args)
    {
        if (_released) return;
        if (ViewModel.MoreAvailable) await ViewModel.LoadMoreAsync();
        else await ReloadSectionAsync();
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
