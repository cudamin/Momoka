using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Momoka.Diagnostics;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace Momoka.Shell.Views;

/// <summary>静态文字页签共用媒体库的选中底色滑动。原按钮负责选择、业务、焦点和辅助功能。</summary>
public static class PageTabMotion
{
    private static readonly ConditionalWeakTable<Border, Track> Tracks = new();

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(PageTabMotion), new PropertyMetadata(false, OnEnabled));

    public static bool GetIsEnabled(DependencyObject owner) => owner.GetValue(IsEnabledProperty) is true;
    public static void SetIsEnabled(DependencyObject owner, bool value) => owner.SetValue(IsEnabledProperty, value);

    private static void OnEnabled(DependencyObject owner, DependencyPropertyChangedEventArgs args)
    {
        if (owner is not Border surface) return;
        if (args.NewValue is true)
        {
            surface.Loaded += OnLoaded;
            surface.Unloaded += OnUnloaded;
            if (surface.IsLoaded) Attach(surface);
        }
        else
        {
            surface.Loaded -= OnLoaded;
            surface.Unloaded -= OnUnloaded;
            Detach(surface);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e) => Attach((Border)sender);
    private static void OnUnloaded(object sender, RoutedEventArgs e) => Detach((Border)sender);

    private static void Attach(Border surface)
    {
        if (!GetIsEnabled(surface) || Tracks.TryGetValue(surface, out _) || surface.Child is not Grid { Children.Count: 2 } grid
            || grid.Children[0] is not Canvas { IsHitTestVisible: false, Children.Count: 1 } canvas
            || canvas.Children[0] is not Border { IsHitTestVisible: false } pill
            || grid.Children[1] is not WrapRow row) return;
        Tracks.Add(surface, new Track(surface, row, pill));
    }

    private static void Detach(Border surface)
    {
        if (!Tracks.TryGetValue(surface, out var track)) return;
        Tracks.Remove(surface);
        track.Detach();
    }

    private sealed class Track
    {
        private readonly Border _surface;
        private readonly WrapRow _row;
        private readonly Border _pill;
        private readonly long _visibility;
        private ToggleButton? _selected;
        private ToggleButton? _previous;
        private Rect? _continuation;
        private Rect _destination;
        private AccessibilitySettings? _accessibility;
        private ToggleButton? _movingTo;
        private Border? _fill;

        internal Track(Border surface, WrapRow row, Border pill)
        {
            _surface = surface;
            _row = row;
            _pill = pill;
            _visibility = surface.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, OnVisibility);
            foreach (var button in row.Children.OfType<ToggleButton>())
            {
                if (button.IsChecked == true) _selected = button;
                button.Checked += OnChecked;
                button.Unchecked += OnUnchecked;
                // Loaded 时原有 XAML Click 已挂好。只观察最终选择，不再触发页面操作。
                button.Click += OnClick;
            }
        }

        internal void Detach()
        {
            _surface.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, _visibility);
            foreach (var button in _row.Children.OfType<ToggleButton>())
            {
                button.Checked -= OnChecked;
                button.Unchecked -= OnUnchecked;
                button.Click -= OnClick;
            }
            Stop();
        }

        private void OnVisibility(DependencyObject sender, DependencyProperty property) => Stop();

        private void OnUnchecked(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(sender, _selected)) Stop();
        }

        private void OnChecked(object sender, RoutedEventArgs e)
        {
            // ToggleButton 先切换再 Click。程序恢复选择也会到这里，只更新起点，绝不播放。
            _previous = _selected;
            _selected = (ToggleButton)sender;
            _continuation = null;
            if (_fill is null) return;
            // 连击可能早于下一次 Arrange。由当前变换和目标中心还原画面，不强制布局。
            if (_pill.RenderTransform is CompositeTransform pose)
            {
                var width = _destination.Width * pose.ScaleX;
                _continuation = new Rect(_destination.X + pose.TranslateX + (_destination.Width - width) / 2,
                    _destination.Y, width, _destination.Height);
            }
            Stop();
        }

        private void OnClick(object sender, RoutedEventArgs e)
        {
            var previous = _previous;
            var continuation = _continuation;
            _previous = null;
            _continuation = null;
            if (sender is not ToggleButton next || next != _selected || previous == next || previous is null
                || !Ready(next) || !Ready(previous) || _surface.Visibility != Visibility.Visible
                || next.IsChecked != true || _row.Children.OfType<ToggleButton>().Any(t => t != next && t.IsChecked == true)
                || !HomeMotion.AnimationsEnabled) return;
            try
            {
                _accessibility ??= new AccessibilitySettings();
                if (_accessibility.HighContrast) return;
                var from = continuation ?? Bounds(previous);
                var to = Bounds(next);
                if (Math.Abs(from.Y - to.Y) > 1 || from.Width <= 0 || to.Width <= 0
                    || Math.Abs(from.X - to.X) < .01 && Math.Abs(from.Width - to.Width) < .01
                    || FindFill(next) is not { Opacity: 1 } fill
                    || fill.ReadLocalValue(UIElement.OpacityProperty) != DependencyProperty.UnsetValue) return;
                _destination = to;
                Canvas.SetLeft(_pill, to.X);
                Canvas.SetTop(_pill, to.Y);
                _pill.Width = to.Width;
                _pill.Height = to.Height;
                _fill = fill;
                _movingTo = next;
                next.IsEnabledChanged += OnInteractionChanged;
                _pill.Visibility = Visibility.Visible;
                fill.Opacity = 0;
                _row.LayoutUpdated += OnLayout;
                LibraryMotion.SlidePill(_pill, from.X - to.X + (from.Width - to.Width) / 2, from.Width / to.Width, Reset);
            }
            catch (Exception error)
            {
                Stop();
                Log.Warn("页签", "无法滑动选中底色，保留原生选择", error);
            }
        }

        private static bool Ready(ToggleButton button) => button is
        {
            IsLoaded: true, IsEnabled: true,
            XamlRoot: not null, Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0
        };

        private Rect Bounds(ToggleButton button) => button.TransformToVisual(_row)
            .TransformBounds(new(0, 0, button.ActualWidth, button.ActualHeight));

        private void OnInteractionChanged(object sender, DependencyPropertyChangedEventArgs args) => Stop();

        private void OnLayout(object? sender, object args)
        {
            try
            {
                if (_movingTo is not { } current || !Ready(current) || current.IsChecked != true
                    || !Bounds(current).Equals(_destination) || _accessibility?.HighContrast == true) Stop();
            }
            catch (Exception error)
            {
                Stop();
                Log.Warn("页签", "页签布局已失效，保留原生选择", error);
            }
        }

        private void Stop()
        {
            if (_fill is null) return;
            try { LibraryMotion.Stop(_pill); }
            finally { Reset(); }
        }

        private void Reset()
        {
            if (_fill is not { } fill) return;
            _fill = null;
            _row.LayoutUpdated -= OnLayout;
            if (_movingTo is { } current) current.IsEnabledChanged -= OnInteractionChanged;
            _movingTo = null;
            if (fill.ReadLocalValue(UIElement.OpacityProperty) is 0d) fill.ClearValue(UIElement.OpacityProperty);
            _pill.Visibility = Visibility.Collapsed;
        }
    }

    private static Border? FindFill(DependencyObject node)
    {
        if (node is Border { Name: "TabFill" } fill) return fill;
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var index = 0; index < count; index++)
            if (FindFill(VisualTreeHelper.GetChild(node, index)) is { } found) return found;
        return null;
    }
}
