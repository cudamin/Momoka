using Microsoft.UI.Input;
using Momoka.Playback;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class PlayerPage
{
    private readonly Border[] _speedNotches = new Border[SpeedScale.TickCount];
    private (Pointer Pointer, PlayerViewModel.InteractionContext Context, double Speed, double X, double Center)? _speedDrag;

    private void WireInlineSpeed()
    {
        SpeedStrip.PointerPressed += BeginSpeedDrag;
        SpeedStrip.PointerMoved += MoveSpeed;
        SpeedStrip.PointerReleased += MoveSpeed;
        SpeedStrip.PointerCanceled += CancelSpeedDrag;
        SpeedStrip.PointerCaptureLost += CancelSpeedDrag;
        SpeedStrip.RightTapped += OnSpeedReset;
        SpeedStrip.ContextRequested += (sender, e) => e.Handled = e.TryGetPosition(sender, out _);
        SpeedStrip.SizeChanged += (_, _) =>
        {
            EndSpeedDrag();
            RenderSpeedNotches();
        };

        SpeedReadout.Foreground = SpeedGuide.Fill = _timelineInk;
        TextInk.Attach(SpeedInk, SpeedReadout, GlyphInkBlur);
        for (var index = 0; index < _speedNotches.Length; index++)
        {
            var tick = new Border { Background = _timelineInk, IsHitTestVisible = false };
            _speedNotches[index] = tick;
            SpeedNotches.Children.Add(tick);
        }
    }

    private void BeginSpeedDrag(object sender, PointerRoutedEventArgs e)
    {
        if (!Attached || _inputSuspended || _speedDrag is not null) return;
        var point = e.GetCurrentPoint(SpeedStrip);
        if (!point.Properties.IsLeftButtonPressed || !SpeedStrip.CapturePointer(e.Pointer)) return;
        var speed = ViewModel.SpeedValue;
        _speedDrag = (e.Pointer, ViewModel.CaptureInteraction(), speed, point.Position.X, speed);
        InlineSpeedSlider.Focus(FocusState.Pointer);
        HideChapterPeek();
        Hold(true, ChromeHold.Speed);
        e.Handled = true;
    }

    private void MoveSpeed(object sender, PointerRoutedEventArgs e)
    {
        if (_speedDrag is not { } drag || drag.Pointer.PointerId != e.Pointer.PointerId) return;
        e.Handled = true;
        if (!Attached || _inputSuspended || !ViewModel.IsCurrentInteraction(drag.Context))
        {
            EndSpeedDrag();
            return;
        }

        // 同时按下第二个鼠标键时，WinUI 通过 PointerMoved 报告右键。
        var point = e.GetCurrentPoint(SpeedStrip);
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
        {
            ResetSpeed();
            return;
        }

        var (center, speed) = SpeedScale.Drag(drag.Speed, point.Position.X - drag.X, SpeedStrip.ActualWidth);
        drag.Center = center;
        _speedDrag = drag;
        if (speed != ViewModel.SpeedValue) ViewModel.SetSpeed(speed, notice: false);
        if (point.Properties.IsLeftButtonPressed) RenderSpeedNotches();
        else EndSpeedDrag();
    }

    private void CancelSpeedDrag(object sender, PointerRoutedEventArgs e)
    {
        if (_speedDrag?.Pointer.PointerId == e.Pointer.PointerId) EndSpeedDrag();
    }

    private void EndSpeedDrag()
    {
        if (_speedDrag is not { } drag) return;
        _speedDrag = null;
        SpeedStrip.ReleasePointerCapture(drag.Pointer);
        RenderSpeedNotches();
        Hold(false, ChromeHold.Speed);
    }

    private void RollSpeed(int delta)
    {
        if (_speedDrag is null)
            ViewModel.SetSpeed(SpeedScale.Shift(ViewModel.SpeedValue, Math.Sign(delta)), notice: false);
    }

    private void ResetSpeed()
    {
        if (!Attached || _inputSuspended) return;
        EndSpeedDrag();
        ViewModel.SetSpeed(1, notice: false);
    }

    // uosc 5.12.0，elements/Speed.lua 的 render：整数、半倍、普通三档，刻度越靠边越淡。
    private void RenderSpeedNotches()
    {
        var width = SpeedStrip.ActualWidth;
        var height = SpeedStrip.ActualHeight;
        if (!Attached || width <= 0 || height <= 0) return;
        var center = _speedDrag?.Center ?? ViewModel.SpeedValue;
        var guide = Math.Floor(height / 7.5);
        var bottom = height - guide;
        var labelHeight = Math.Round(height * 0.48 * 1.1);
        SpeedReadout.FontSize = Math.Round(height * 0.48) * 0.75;
        SpeedReadout.LineHeight = labelHeight;
        SpeedReadout.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        SpeedGuide.Height = guide;
        SpeedGuide.Width = guide * 2;
        for (var index = 0; index < _speedNotches.Length; index++)
        {
            var (notch, x, opacity) = SpeedScale.Tick(center, index, width);
            var tick = _speedNotches[index];
            tick.Visibility = notch is >= 1 and <= 200 ? Visibility.Visible : Visibility.Collapsed;
            tick.Width = notch % 10 == 0 ? 3 : 2;
            tick.Height = (bottom - labelHeight) * (notch % 10 == 0 ? 1 : notch % 5 == 0 ? 0.8 : 0.6);
            tick.Opacity = opacity;
            Canvas.SetTop(tick, bottom - tick.Height);
            Canvas.SetLeft(tick, x - tick.Width / 2);
        }
    }
}
