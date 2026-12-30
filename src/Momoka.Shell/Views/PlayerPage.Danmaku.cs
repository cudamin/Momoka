using Momoka.Playback;
using Momoka.Shell.Presentation;
using Windows.Foundation;

namespace Momoka.Shell.Views;

public sealed partial class PlayerPage
{
    private bool _titleLayoutQueued;

    private void OnPlayerTitleSizeChanged(object sender, SizeChangedEventArgs e) => ArrangePlayerHeader();

    // 等 x:Bind 写入文字和前缀后合并重排，避免按旧文本锁住宽度。
    private void QueuePlayerFileInfoLayout()
    {
        if (_titleLayoutQueued) return;
        _titleLayoutQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _titleLayoutQueued = false;
            if (Attached) ArrangePlayerHeader();
        });
    }

    private void ArrangePlayerHeader()
    {
        if (ViewModel is null) return;
        TitleBox.MaxWidth = SubtitleBox.MaxWidth = double.PositiveInfinity;
        ArrangePlayerFileInfo(Math.Max(0, PlayerTitle.ActualWidth - TitleBox.Margin.Left));
        ArrangeNetworkSpeed();
    }

    private void ArrangePlayerFileInfo(double titleRoom)
    {
        if (ViewModel is null) return;
        TitleBox.MaxWidth = titleRoom;
        SubtitleBox.Margin = new Thickness(BigChrome ? 6 : 5, BigChrome ? 47 : 36, 0, 0);
        if (ViewModel.FileGroupVisibility != Visibility.Visible) return;

        TitleText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        FileGroupText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var layout = PlayerFileInfoLayout.Fit(titleRoom,
            TitleText.DesiredSize.Width + TitleBox.Padding.Left + TitleBox.Padding.Right,
            FileGroupText.DesiredSize.Width + FileGroupBox.Padding.Left + FileGroupBox.Padding.Right, ChromeFactor);
        TitleBox.MaxWidth = layout.TitleWidth;
        FileGroupBox.MaxWidth = layout.FileWidth;
        FileGroupBox.Margin = new Thickness(TitleBox.Margin.Left + layout.FileLeft,
            TitleBox.Margin.Top + TitleBox.Height - FileGroupBox.Height, 0, 0);
    }

    private Flyout? _danmakuFlyout;

    private void OnDanmakuToggleClick(object sender, RoutedEventArgs e)
    {
        if (!Attached || !ViewModel.DanmakuAvailable) return;
        ViewModel.ToggleDanmaku();
    }

    private bool TransportActive(Button button) => Attached && (ReferenceEquals(button, FullscreenButton)
        ? _window?.Fullscreen == true
        : ReferenceEquals(button, TransportStatsButton)
            ? ViewModel.StatsVisible : ReferenceEquals(button, DanmakuToggleButton) && ViewModel.DanmakuShown);

    // 统计、弹幕与全屏开启时沿用悬停底色和图标色；最大化不点亮全屏键。
    private void RefreshTransportToggles()
    {
        if (!Attached) return;
        foreach (var button in new[] { TransportStatsButton, DanmakuToggleButton, FullscreenButton })
        {
            if (TransportActive(button))
            {
                button.Background = (Brush)Resources["PlayerStripHoverBrush"];
                button.Foreground = (Brush)Resources["PlayerStripHoverInkBrush"];
            }
            else
            {
                button.ClearValue(Button.BackgroundProperty);
                button.ClearValue(Button.ForegroundProperty);
            }
        }
    }
    private void OnDanmakuClick(object sender, RoutedEventArgs e) => OpenDanmakuPanel();

    private void OpenDanmakuPanel()
    {
        if (!Attached || !ViewModel.DanmakuAvailable) return;
        CloseDanmakuPanel();
        var panel = new DanmakuPanel();
        panel.Attach(ViewModel);
        // 矮窗中系统标题按钮仍在弹层上方接收输入。把整张浮层限制在这排按钮和底栏之间。
        var presenter = (Style)Resources["PlayerDanmakuPresenterStyle"];
        var anchor = DanmakuButton.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point());
        var caption = WindowButtons.Margin.Top + Math.Max(PinButton.Height, WindowButtons.ActualHeight);
        var room = PlayerMenuFit.MaxHeight(anchor.Y, Root.ActualHeight) - caption;
        if (double.IsFinite(room) && room > 0)
        {
            presenter = new Style(typeof(FlyoutPresenter)) { BasedOn = presenter };
            presenter.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, room));
        }
        var flyout = new Flyout
        {
            Content = panel,
            Placement = FlyoutPlacementMode.Top,
            ShouldConstrainToRootBounds = true,
            FlyoutPresenterStyle = presenter,
            // 与详情「更多」菜单共用同一份轻透系统亚克力；presenter 的实色回退经 DetailMenuSurface.Backdrop 同指这一份。
            SystemBackdrop = (SystemBackdrop)Resources["PlayerMenuBackdrop"],
        };
        _danmakuFlyout = flyout;
        flyout.Opened += (_, _) =>
        {
            if (ReferenceEquals(_danmakuFlyout, flyout)) Hold(true, ChromeHold.Menu);
        };
        flyout.Closed += (_, _) => OnDanmakuFlyoutClosed(flyout, panel);
        flyout.ShowAt(DanmakuButton);
    }

    private void OnDanmakuFlyoutClosed(Flyout flyout, DanmakuPanel panel)
    {
        // Hide 的 Closed 可以晚于下一次打开；旧浮层不能关掉新面板或取消新搜索。
        if (!ReferenceEquals(_danmakuFlyout, flyout)) return;
        _danmakuFlyout = null;
        panel.Close();
        Hold(false, ChromeHold.Menu);
    }

    private void CloseDanmakuPanel()
    {
        var flyout = _danmakuFlyout;
        _danmakuFlyout = null;
        if (flyout?.Content is DanmakuPanel panel) panel.Close();
        flyout?.Hide();
        if (flyout is not null) Hold(false, ChromeHold.Menu);
    }
}
