using Momoka.Playback;
using Windows.System;

namespace Momoka.Shell.Views;

public sealed partial class PlayerPage
{
    private bool _danmakuComposing;

    private void OnDanmakuCompositionStarted(TextBox sender, TextCompositionStartedEventArgs args) => _danmakuComposing = true;
    private void OnDanmakuCompositionEnded(TextBox sender, TextCompositionEndedEventArgs args) => _danmakuComposing = false;

    private bool DanmakuInputFocused
    {
        get
        {
            if (XamlRoot is null) return false;
            var current = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
            while (current is not null)
            {
                if (ReferenceEquals(current, DanmakuInputBar)) return true;
                current = VisualTreeHelper.GetParent(current);
            }
            return false;
        }
    }

    private void OnDanmakuInputGotFocus(object sender, RoutedEventArgs e) => Hold(true, ChromeHold.DanmakuInput);

    private void OnDanmakuInputLostFocus(object sender, RoutedEventArgs e) =>
        DispatcherQueue.TryEnqueue(() => Hold(DanmakuInputFocused, ChromeHold.DanmakuInput));

    private void OnDanmakuInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_danmakuComposing || e.Handled) return;
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            if (ViewModel.DanmakuSendEnabled) ViewModel.SendDanmakuCommand.Execute(null);
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            Focus(FocusState.Programmatic);
        }
    }

    private void OnDanmakuTitleSizeChanged(object sender, SizeChangedEventArgs e) => ArrangeDanmakuInput();

    private void ArrangeDanmakuInput()
    {
        var visible = Attached && ViewModel.DanmakuInputVisible;
        var width = TitleAndDanmaku.ActualWidth;
        if (!visible)
        {
            PlayerTitleColumn.MaxWidth = double.PositiveInfinity;
            TitleBox.MaxWidth = double.PositiveInfinity;
            if (DanmakuInputFocused) Focus(FocusState.Programmatic);
            Hold(false, ChromeHold.DanmakuInput);
            return;
        }
        var scale = BigChrome ? 1.3 : 1;
        var inputWidth = Math.Clamp(width * 0.48, 120, 280 * scale);
        PlayerTitleColumn.MaxWidth = Math.Max(0, width - inputWidth);
        TitleBox.MaxWidth = Math.Max(0, PlayerTitleColumn.MaxWidth - TitleBox.Margin.Left);
        DanmakuInputStatus.MaxWidth = Math.Max(0, inputWidth - 16);
        DanmakuInputBox.Width = Math.Max(44, inputWidth - (ViewModel.DanmakuCanSend ? 70 : 16));
        DanmakuInputBar.Margin = new Thickness(8, BigChrome ? 6 : 5, 4, 0);
        DanmakuInputBox.Height = BigChrome ? 40 : 32;
        SendDanmakuButton.Height = DanmakuInputBox.Height;
        DanmakuInputStatus.Margin = new Thickness(8, BigChrome ? 50 : 42, 8, 0);
    }

    private Flyout? _danmakuFlyout;

    private void OnDanmakuToggleClick(object sender, RoutedEventArgs e)
    {
        if (!Attached || !ViewModel.DanmakuAvailable) return;
        ViewModel.ToggleDanmaku();
    }

    private void RefreshDanmakuToggle()
    {
        if (!Attached) return;
        if (ViewModel.DanmakuShown)
        {
            DanmakuToggleButton.Background = (Brush)Resources["PlayerStripHoverBrush"];
            DanmakuToggleButton.Foreground = (Brush)Resources["PlayerStripHoverInkBrush"];
        }
        else
        {
            DanmakuToggleButton.ClearValue(Button.BackgroundProperty);
            DanmakuToggleButton.ClearValue(Button.ForegroundProperty);
        }
    }

    private void OnDanmakuClick(object sender, RoutedEventArgs e)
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
