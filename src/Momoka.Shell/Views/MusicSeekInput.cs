using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Diagnostics;
using Momoka.Shell.ViewModels;
using Windows.System;

namespace Momoka.Shell.Views;

/// <summary>底栏和整页共享播放进度。每个滑杆只处理自己按下的指针，退场交接时立即撤销自己的拖动。</summary>
internal sealed class MusicSeekInput
{
    private readonly FrameworkElement _surface;
    private readonly Slider _slider;
    private readonly Func<MusicPlaybackViewModel?> _current;
    private Drag? _drag;
    private (VirtualKey Key, double Value)? _beforeKey;
    private (VirtualKey Key, MusicPlaybackViewModel Model, MusicPlaybackViewModel.Scrub Owner)? _keyboard;

    private sealed class Drag(uint pointerId, MusicPlaybackViewModel model)
    {
        internal uint PointerId { get; } = pointerId;
        internal bool CaptureLost { get; set; }
        internal MusicPlaybackViewModel Model { get; } = model;
        internal MusicPlaybackViewModel.Scrub Owner { get; } = model.BeginScrub();
    }

    internal MusicSeekInput(FrameworkElement surface, Slider slider, Func<MusicPlaybackViewModel?> current)
    {
        _surface = surface;
        _slider = slider;
        _current = current;
        surface.Unloaded += (_, _) => Cancel();
        surface.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            if (surface.Visibility != Visibility.Visible) Cancel();
        });
        surface.RegisterPropertyChangedCallback(UIElement.IsHitTestVisibleProperty, (_, _) =>
        {
            if (!surface.IsHitTestVisible) Cancel();
        });
        slider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPressed), true);
        slider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnReleased), true);
        slider.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnCanceled), true);
        slider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnCaptureLost), true);
        slider.PreviewKeyDown += OnPreviewKeyDown;
        slider.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), true);
        slider.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler(OnKeyUp), true);
        slider.LostFocus += (_, _) => CancelKeyboard();
    }

    private MusicPlaybackViewModel? Current => _surface.IsLoaded && _surface.IsHitTestVisible
        && _surface.Visibility == Visibility.Visible ? _current() : null;

    private void OnPressed(object sender, PointerRoutedEventArgs args)
    {
        if (Current is not { } model || _drag is { CaptureLost: false } drag && model.OwnsScrub(drag.Owner)) return;
        // 原生滑杆可能已定位到点击处。接手键盘操作或丢失捕获的旧拖动时保留这个新目标。
        _beforeKey = null;
        _keyboard = null;
        _drag = new Drag(args.Pointer.PointerId, model);
    }

    private async void OnReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_drag is not { } drag || drag.PointerId != args.Pointer.PointerId) return;
        if (!ReferenceEquals(Current, drag.Model) || !drag.Model.OwnsScrub(drag.Owner)) { Cancel(); return; }
        _drag = null;
        try { await drag.Model.EndScrubAsync(drag.Owner, _slider.Value); }
        catch (Exception error) { Log.Warn("音乐", "拖动调整进度失败", error); }
    }

    private void OnCanceled(object sender, PointerRoutedEventArgs args)
    {
        if (_drag?.PointerId == args.Pointer.PointerId) Cancel();
    }

    private void OnCaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (_drag is not { } drag || drag.PointerId != args.Pointer.PointerId) return;
        if (drag.CaptureLost) return;
        drag.CaptureLost = true;
        // 模板可能在抬起路由到 Slider 之前先释放捕获。等本轮路由结束，只撤回仍在等待的这次拖动。
        if (!_slider.DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(_drag, drag)) Cancel();
        })) Cancel();
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        _beforeKey = null;
        // 先还原到当前曲目的进度，再由 Slider 计算这一步。旧曲的目标不能作为新步进的起点。
        if (_keyboard is { } key && !key.Model.OwnsScrub(key.Owner)) CancelKeyboard();
        if (_drag is { } drag && !drag.Model.OwnsScrub(drag.Owner)) Cancel();
        if (_drag is not null)
        {
            if (args.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down
                or VirtualKey.PageUp or VirtualKey.PageDown or VirtualKey.Home or VirtualKey.End) args.Handled = true;
            return;
        }
        if (!args.Handled && Current is not null) _beforeKey = (args.Key, _slider.Value);
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        // WinUI 在 KeyDown 中处理滑杆步长。只认这次路由内原生控件实际做出的调整。
        var before = _beforeKey;
        _beforeKey = null;
        if (!args.Handled || before is not { } start || start.Key != args.Key || start.Value == _slider.Value
            || _drag is not null || Current is not { } model) return;
        _keyboard = (args.Key, model, _keyboard?.Owner ?? model.BeginScrub());
    }

    private async void OnKeyUp(object sender, KeyRoutedEventArgs args)
    {
        if (_keyboard is not { } key || key.Key != args.Key) return;
        if (!ReferenceEquals(Current, key.Model) || !key.Model.OwnsScrub(key.Owner)) { CancelKeyboard(); return; }
        _keyboard = null;
        try { await key.Model.EndScrubAsync(key.Owner, _slider.Value); }
        catch (Exception error) { Log.Warn("音乐", "键盘调整进度失败", error); }
    }

    private void CancelKeyboard()
    {
        _beforeKey = null;
        if (_keyboard is not { } key) return;
        _keyboard = null;
        key.Model.CancelScrub(key.Owner);
        _slider.Value = key.Model.Position;
    }

    internal void Cancel()
    {
        CancelKeyboard();
        if (_drag is not { } drag) return;
        // 释放模板捕获可能同步触发回调。先清掉本地指针，重复取消就不会碰到另一面的新拖动。
        _drag = null;
        drag.Model.CancelScrub(drag.Owner);
        _slider.Value = drag.Model.Position;
        ReleaseCaptures(_slider);
    }

    // WinUI 可能由模板里的轨道或滑块捕获拖动，仅释放 Slider 本身不足以结束本次手势。
    private static void ReleaseCaptures(DependencyObject element)
    {
        if (element is UIElement { PointerCaptures.Count: > 0 } owner) owner.ReleasePointerCaptures();
        for (var index = VisualTreeHelper.GetChildrenCount(element) - 1; index >= 0; index--)
            ReleaseCaptures(VisualTreeHelper.GetChild(element, index));
    }
}
