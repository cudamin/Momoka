using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Momoka.Playback;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class PlayerPage
{
    private FlyoutBase[] _transportMenus = [];
    private Flyout? _danmakuFlyout;
    private TransportMenuInput? _menuInput;
    private bool TransportMenuOpen => _holds.HasFlag(ChromeHold.Menu);
    private bool AnyMenuOpen => TransportMenuOpen || _chrome.PictureMenuOpen;
    private ChromeState PresentedChrome => TransportMenuOpen ? _chrome.State with { Title = false, Rail = false } : _chrome.State;

    private void WireTransportMenus()
    {
        _transportMenus = [ChapterMenu, EpisodeMenu, VersionMenu, BitrateMenu, AudioMenu, SubtitleMenu, SpeedWheelFlyout, _speedMenu];
        foreach (var flyout in _transportMenus)
        {
            flyout.Opened += (_, _) => RefreshTransportMenuHold();
            flyout.Closed += (_, _) => RefreshTransportMenuHold();
        }
    }

    // Closed 可能晚于下一次 Opened，甚至是同一只弹层重开。只在开关事件中核对当前状态。
    private void RefreshTransportMenuHold() => Hold(Attached && !_inputSuspended
        && (_danmakuFlyout?.IsOpen == true || _transportMenus.Any(menu => menu.IsOpen)), ChromeHold.Menu);

    private void CloseTransportMenus()
    {
        _menuInput = null;
        CloseDanmakuPanel();
        foreach (var menu in _transportMenus)
            if (menu.IsOpen) menu.Hide();
        ReleaseSpeedWheel();
        Hold(false, ChromeHold.Menu);
    }

    private void WireDanmakuMenu(Flyout flyout, DanmakuPanel panel)
    {
        _menuInput = null;
        _danmakuFlyout = flyout;
        flyout.Opened += (_, _) =>
        {
            if (ReferenceEquals(_danmakuFlyout, flyout)) RefreshTransportMenuHold();
        };
        flyout.Closed += (_, _) => OnDanmakuFlyoutClosed(flyout, panel);
    }

    private void OnDanmakuFlyoutClosed(Flyout flyout, DanmakuPanel panel)
    {
        // Hide 的 Closed 可以晚于下一次打开；旧浮层不能关掉新面板或取消新搜索。
        if (!ReferenceEquals(_danmakuFlyout, flyout)) return;
        _danmakuFlyout = null;
        panel.Close();
        RefreshTransportMenuHold();
    }

    private void CloseDanmakuPanel()
    {
        var flyout = _danmakuFlyout;
        _danmakuFlyout = null;
        if (flyout?.Content is DanmakuPanel panel) panel.Close();
        flyout?.Hide();
        if (flyout is not null) RefreshTransportMenuHold();
    }

    // 一次打开共用一份归属。换片、页面重挂或再次打开菜单都使旧行失效。
    private TransportMenuInput BeginMenuInput(FlyoutBase menu) => _menuInput = new TransportMenuInput(this, menu);

    private sealed class TransportMenuInput(PlayerPage page, FlyoutBase menu)
    {
        private readonly int _presentation = page._presentationGeneration;
        private readonly PlayerViewModel.InteractionContext _context = page.ViewModel.CaptureInteraction();
        private readonly long? _file = page.ViewModel.CaptureFreeze().FileGeneration;

        internal bool IsCurrent => ReferenceEquals(page._menuInput, this) && page.Attached && !page._inputSuspended && menu.IsOpen
            && _presentation == page._presentationGeneration && page.ViewModel.IsCurrentInteraction(_context)
            && _file == page.ViewModel.CaptureFreeze().FileGeneration;

        internal void Bind(MenuFlyoutItem row, Action select)
        {
            row.Click += (_, _) =>
            {
                if (!IsCurrent) return;
                // 菜单项先触发 Click 再关闭。先收回本次选择，防止同一菜单重复提交。
                page._menuInput = null;
                select();
            };
        }
    }

    private void OnChapterMenuOpening(object sender, object e)
    {
        ChapterMenu.Items.Clear();
        if (!Attached) return;

        // 章节表可以比一屏还长（一章一个文件的那种片源），与剧集列表同一条规矩：不出窗口，超出的滚动。
        FitMenuToWindow(ChapterMenu, ChapterButton.Visibility == Visibility.Visible ? ChapterButton : Bar);
        var input = BeginMenuInput(ChapterMenu);
        var selected = ViewModel.TimelineChapters.IndexAt(ViewModel.Status.Position);
        for (var index = 0; index < ViewModel.TimelineChapters.Chapters.Count; index++)
        {
            var mark = ViewModel.TimelineChapters.Chapters[index];
            var row = new RadioMenuFlyoutItem
            {
                Text = $"{TimelineScale.Clock(mark.Start, ViewModel.Status.Duration)}  {mark.Title}",
                GroupName = "PlaybackChapters",
                IsChecked = index == selected
            };
            input.Bind(row, () => ViewModel.SeekTimelineChapter(mark.Start));
            ChapterMenu.Items.Add(row);
        }
        if (ChapterMenu.Items.Count == 0)
            ChapterMenu.Items.Add(new MenuFlyoutItem { Text = "这个文件没有章节", IsEnabled = false });
    }

    // 不同原因可以同时钉住控件。右键画面菜单单独由 ChromeReveal 收起三条边。
    [Flags]
    private enum ChromeHold
    {
        None = 0,
        Menu = 1,
        Drag = 2,
        Dialog = 4,
        Shot = 16,
        Timeline = 32,
        Speed = 64
    }

    private void Hold(bool held, ChromeHold reason, long? now = null)
    {
        if (held && (reason is ChromeHold.Menu or ChromeHold.Dialog))
            _pendingModifierShortcut = null;
        var before = _holds;
        _holds = held ? _holds | reason : _holds & ~reason;
        // 重复关闭不能重置空闲钟。合成探针和生产路径分别使用传入时钟与页面时钟。
        if (_holds == before) return;
        var stamp = now ?? Now;

        // 拖窗与保持都设置好再画，避免过渡帧露出进度条。
        var changed = _chrome.SetHold(_holds != ChromeHold.None, stamp);
        if (_chrome.SetWindowDrag(_holds.HasFlag(ChromeHold.Drag), stamp)) changed = true;
        // 其他 hold 已在时 SetHold 可能没有变化，菜单仍须刷新顶部的显隐与命中。
        if (changed || reason == ChromeHold.Menu) Render();
    }

    private void HoldPictureMenu(bool held)
    {
        if (held) _pendingModifierShortcut = null;
        if (_chrome.SetPictureMenu(held, Now)) Render();
    }
}
