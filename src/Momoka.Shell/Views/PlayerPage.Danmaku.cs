using Momoka.Playback;
using Momoka.Shell.Presentation;
using Windows.Foundation;
using Windows.System;

namespace Momoka.Shell.Views;

public sealed partial class PlayerPage
{
    private bool _danmakuComposing;
    private bool _titleLayoutQueued;
    private double _danmakuBarHeight;
    private RectangleGeometry? _danmakuTransportClip;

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
                if (ReferenceEquals(current, DanmakuInputBar) || ReferenceEquals(current, DanmakuReceiptViewer)) return true;
                current = VisualTreeHelper.GetParent(current);
            }
            return false;
        }
    }

    private void OnDanmakuInputGotFocus(object sender, RoutedEventArgs e)
    {
        Hold(true, ChromeHold.DanmakuInput);
        ArrangeDanmakuInput();
    }

    private void OnDanmakuInputLostFocus(object sender, RoutedEventArgs e) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!Attached) return;
            Hold(DanmakuInputFocused, ChromeHold.DanmakuInput);
            ArrangeDanmakuInput();
        });

    private void OnDanmakuInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_danmakuComposing || e.Handled) return;
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            if (ViewModel.DanmakuSendEnabled) ViewModel.SendDanmakuCommand.Execute(null);
        }
    }

    private void OnDanmakuEditorPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!e.Handled && e.Key == VirtualKey.Escape) e.Handled = LeaveDanmakuEditor();
    }

    private bool LeaveDanmakuEditor()
    {
        if (_danmakuComposing || !Attached || _inputSuspended || !DanmakuInputFocused) return false;
        return Focus(FocusState.Programmatic);
    }

    private void OnDanmakuTitleSizeChanged(object sender, SizeChangedEventArgs e) => ArrangeDanmakuInput();

    // 等 x:Bind 写入文字和前缀后合并重排，避免按旧文本锁住宽度。
    private void QueuePlayerFileInfoLayout()
    {
        if (_titleLayoutQueued) return;
        _titleLayoutQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _titleLayoutQueued = false;
            if (Attached) ArrangeDanmakuInput();
        });
    }

    private void ArrangeDanmakuInput()
    {
        if (ViewModel is null) return;
        var visible = Attached && ViewModel.DanmakuInputVisible;
        var receipt = visible && !string.IsNullOrWhiteSpace(ViewModel.DanmakuSendStatus);
        var showReceipt = receipt ? Visibility.Visible : Visibility.Collapsed;
        if (DanmakuStatusPlate.Visibility != showReceipt)
        {
            DanmakuStatusPlate.Visibility = showReceipt;
            DanmakuReceiptViewer.Visibility = showReceipt;
        }
        if (!visible)
        {
            if (DanmakuInputFocused) Focus(FocusState.Programmatic);
            TransportRow.Visibility = Visibility.Visible;
            ClipDanmakuTransportMargin(0);
            DanmakuEditor.Visibility = Visibility.Collapsed;
            DanmakuReceiptViewer.IsTabStop = DanmakuReceiptViewer.IsHitTestVisible = false;
            TitleBox.MaxWidth = SubtitleBox.MaxWidth = double.PositiveInfinity;
            PlayerFileInfo.Visibility = Visibility.Visible;
            ArrangePlayerFileInfo(Math.Max(0, TitleAndDanmaku.ActualWidth - TitleBox.Margin.Left));
            ArrangeNetworkSpeed();
            Hold(false, ChromeHold.DanmakuInput);
            return;
        }

        DanmakuEditor.Visibility = Visibility.Visible;
        DanmakuInputBox.MinHeight = BigChrome ? 40 : 32;
        SendDanmakuButton.MinHeight = DanmakuInputBox.MinHeight;
        var inputHeight = Math.Max(DanmakuInputBox.MinHeight, DanmakuInputBar.ActualHeight);
        var fileBottom = ViewModel.SubtitleVisibility == Visibility.Visible
            ? ViewModel.IsMovieFileInfo ? TitleBox.Margin.Top + TitleBox.Height : SubtitleBox.Margin.Top + SubtitleBox.Height
            : 0;
        // 仅编辑区持焦时允许暂收播放按钮行。始终保留原生进度行，关闭、失焦或放大时复原。
        var height = Root.ActualHeight - 4;
        var editingHeight = DanmakuInputFocused ? height - TimelineFullHeight : 0;
        var skipHeight = ViewModel.SkipOffered
            ? Math.Max(SkipButton.ActualHeight, SkipButton.MinHeight) + WindowSkipRowGap * ChromeFactor - TransportRow.Margin.Top
            : 0;
        var fileInset = BigChrome ? 6 : 5;
        var plan = DanmakuInputLayout.Fit(TitleAndDanmaku.ActualWidth, BackButton.Width + fileInset,
            fileInset, TitleBox.Margin.Top, Math.Ceiling(WindowButtons.Margin.Top + PinButton.Height),
            fileBottom, RailRoom() ? Rail.Width + Rail.Margin.Right : 0, height - _danmakuBarHeight,
            inputHeight, receipt ? DanmakuStatusPlate.ActualHeight : 0, ChromeFactor, editingHeight,
            Math.Ceiling(DanmakuInputStatus.FontSize * 1.3), skipHeight, SkipButton.ActualWidth + SkipButton.Margin.Right);
        var transport = plan.HideTransport ? Visibility.Collapsed : Visibility.Visible;
        if (TransportRow.Visibility != transport) TransportRow.Visibility = transport;
        ClipDanmakuTransportMargin(plan.TransportClipTop(inputHeight, Root.ActualHeight - _danmakuBarHeight, TransportRow.Margin.Top));
        var column = plan.Stacked ? 0 : 1;
        var span = plan.Stacked ? 3 : 1;
        if (Grid.GetColumn(DanmakuEditor) != column) Grid.SetColumn(DanmakuEditor, column);
        if (Grid.GetColumnSpan(DanmakuEditor) != span) Grid.SetColumnSpan(DanmakuEditor, span);
        var margin = new Thickness(plan.Left, plan.Top, plan.Right, 0);
        if (DanmakuEditor.Margin != margin) DanmakuEditor.Margin = margin;
        TitleBox.MaxWidth = Math.Max(0, plan.TitleWidth - TitleBox.Margin.Left);
        SubtitleBox.MaxWidth = plan.FileWidth;
        PlayerFileInfo.Visibility = plan.ShowFile ? Visibility.Visible : Visibility.Collapsed;
        ArrangePlayerFileInfo(TitleBox.MaxWidth);
        ArrangeNetworkSpeed();

        // 矮窗先让文件行临时让位，仍放不下完整回执时才让这一行滚动并接受键盘焦点。
        var receiptMargin = new Thickness(0, 4, plan.ReceiptRight, 0);
        if (DanmakuReceiptViewer.Margin != receiptMargin) DanmakuReceiptViewer.Margin = receiptMargin;
        DanmakuReceiptViewer.MaxHeight = plan.ReceiptHeight;
        var overflow = receipt && Math.Min(plan.ReceiptHeight, DanmakuReceiptViewer.ActualHeight) >= DanmakuInputStatus.FontSize
            && DanmakuStatusPlate.ActualHeight > plan.ReceiptHeight + 0.5;
        if (!overflow && DanmakuReceiptViewer.FocusState != FocusState.Unfocused)
            DanmakuInputBox.Focus(FocusState.Programmatic);
        DanmakuReceiptViewer.IsTabStop = DanmakuReceiptViewer.IsHitTestVisible = overflow;
    }

    private void ArrangePlayerFileInfo(double titleRoom)
    {
        if (ViewModel is null) return;
        TitleBox.MaxWidth = titleRoom;
        var inset = BigChrome ? 6 : 5;
        if (!ViewModel.IsMovieFileInfo)
        {
            SubtitleBox.Margin = new Thickness(inset, BigChrome ? 47 : 36, 0, 0);
            return;
        }

        var top = TitleBox.Margin.Top + (TitleBox.Height - SubtitleBox.Height) / 2;
        if (ViewModel.SubtitleVisibility != Visibility.Visible)
        {
            SubtitleBox.Margin = new Thickness(inset, top, 0, 0);
            return;
        }

        TitleText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SubtitleText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var layout = PlayerFileInfoLayout.Fit(titleRoom,
            TitleText.DesiredSize.Width + TitleBox.Padding.Left + TitleBox.Padding.Right,
            SubtitleText.DesiredSize.Width + SubtitleBox.Padding.Left + SubtitleBox.Padding.Right, ChromeFactor);
        TitleBox.MaxWidth = layout.TitleWidth;
        SubtitleBox.MaxWidth = layout.FileWidth;
        SubtitleBox.Margin = new Thickness(inset + BackButton.Width + TitleBox.Margin.Left + layout.FileLeft, top, 0, 0);
    }

    // Bar 有透明底。只裁掉按钮上方的外边距，保留所有按钮、时间轴和章节标记的命中。
    private void ClipDanmakuTransportMargin(double top)
    {
        if (top <= 0 || _danmakuBarHeight <= top)
        {
            if (_danmakuTransportClip is not null && ReferenceEquals(Bar.Clip, _danmakuTransportClip)) Bar.Clip = null;
            return;
        }

        var clip = _danmakuTransportClip ??= new RectangleGeometry();
        var rect = new Windows.Foundation.Rect(0, top, Root.ActualWidth, _danmakuBarHeight - top);
        if (!clip.Rect.Equals(rect)) clip.Rect = rect;
        if (!ReferenceEquals(Bar.Clip, clip)) Bar.Clip = clip;
    }

    private Flyout? _danmakuFlyout;

    private void OnDanmakuToggleClick(object sender, RoutedEventArgs e)
    {
        if (!Attached || !ViewModel.DanmakuAvailable) return;
        ViewModel.ToggleDanmaku();
    }

    private bool TransportActive(Button button) => Attached && (ReferenceEquals(button, TransportStatsButton)
        ? ViewModel.StatsVisible : ReferenceEquals(button, DanmakuToggleButton) && ViewModel.DanmakuShown);

    // 统计与弹幕开启时沿用悬停底色和图标色；文字模板跟随按钮前景，图标沿模板状态换色。
    private void RefreshTransportToggles()
    {
        if (!Attached) return;
        foreach (var button in new[] { TransportStatsButton, DanmakuToggleButton })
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
