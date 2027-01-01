using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace Momoka.Shell.Views;

/// <summary>只转开合箭头，按钮、焦点和弹层仍由原控件负责。向右的分组箭头展开到向下。</summary>
public static class ChevronMotion
{
    private static readonly ConditionalWeakTable<FontIcon, FeedbackMotion> Motions = new();
    private static readonly ConditionalWeakTable<FontIcon, MenuWatch> Menus = new();
    private static readonly AccessibilitySettings Accessibility = new();

    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.RegisterAttached(
        "IsOpen", typeof(bool), typeof(ChevronMotion), new PropertyMetadata(false, OnOpenChanged));

    public static bool GetIsOpen(DependencyObject owner) => owner.GetValue(IsOpenProperty) is true;
    public static void SetIsOpen(DependencyObject owner, bool value) => owner.SetValue(IsOpenProperty, value);

    // FlyoutBase.IsOpen 在本机打开时可读，但属性通知不可靠。使用实际开合事件，取消关闭时保留向上状态。
    public static readonly DependencyProperty FollowFlyoutProperty = DependencyProperty.RegisterAttached(
        "FollowFlyout", typeof(bool), typeof(ChevronMotion), new PropertyMetadata(false, OnFollowChanged));

    public static bool GetFollowFlyout(DependencyObject owner) => owner.GetValue(FollowFlyoutProperty) is true;
    public static void SetFollowFlyout(DependencyObject owner, bool value) => owner.SetValue(FollowFlyoutProperty, value);

    private static void OnFollowChanged(DependencyObject owner, DependencyPropertyChangedEventArgs args)
    {
        if (owner is not FontIcon icon) return;
        if (args.NewValue is true)
        {
            icon.Loaded += OnLoaded;
            icon.Unloaded += OnUnloaded;
            if (icon.IsLoaded) Attach(icon);
        }
        else
        {
            icon.Loaded -= OnLoaded;
            icon.Unloaded -= OnUnloaded;
            Detach(icon);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs args) => Attach((FontIcon)sender);
    private static void OnUnloaded(object sender, RoutedEventArgs args) => Detach((FontIcon)sender);

    private static void Attach(FontIcon icon)
    {
        if (Menus.TryGetValue(icon, out _)) return;
        for (var parent = VisualTreeHelper.GetParent(icon); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not Button { Flyout: { } menu }) continue;
            var watch = new MenuWatch(icon);
            Menus.Add(icon, watch);
            watch.Attach(menu);
            return;
        }
    }

    private static void Detach(FontIcon icon)
    {
        if (!Menus.TryGetValue(icon, out var watch)) return;
        Menus.Remove(icon);
        watch.Detach();
    }

    private sealed class MenuWatch(FontIcon icon)
    {
        private FlyoutBase? _menu;

        internal void Attach(FlyoutBase menu)
        {
            _menu = menu;
            menu.Opening += OnOpening;
            menu.Closed += OnClosed;
            SetIsOpen(icon, menu.IsOpen);
        }

        internal void Detach()
        {
            if (_menu is null) return;
            _menu.Opening -= OnOpening;
            _menu.Closed -= OnClosed;
            _menu = null;
            SetIsOpen(icon, false);
            if (Motions.TryGetValue(icon, out var motion)) motion.Stop();
        }

        private void OnOpening(object? sender, object args)
        {
            if (ReferenceEquals(_menu, sender)) SetIsOpen(icon, true);
        }

        private void OnClosed(object? sender, object args)
        {
            if (_menu is { IsOpen: false } && ReferenceEquals(_menu, sender)) SetIsOpen(icon, false);
        }
    }

    internal static Storyboard? CurrentBoard(FontIcon icon) =>
        Motions.TryGetValue(icon, out var motion) ? motion.Current : null;

    private static void OnOpenChanged(DependencyObject owner, DependencyPropertyChangedEventArgs args)
    {
        if (owner is not FontIcon icon) return;
        if (icon.RenderTransform is not RotateTransform rotation)
        {
            // WinUI 默认可能给单位矩阵。模板显式提供的变换和绑定仍由模板持有。
            if (!HomeMotion.HasDefaultTransform(icon)) return;
            rotation = new RotateTransform();
            icon.RenderTransformOrigin = new(0.5, 0.5);
            icon.RenderTransform = rotation;
        }
        var motion = Motions.GetValue(icon, static target => new FeedbackMotion(target));
        Turn(motion, rotation, args.NewValue is true, icon.IsLoaded && icon.XamlRoot is not null
            && icon.Visibility == Visibility.Visible && icon.ActualWidth > 0, icon.Glyph == "\uE76C" ? 90 : 180);
    }

    internal static void Turn(FeedbackMotion motion, RotateTransform rotation, bool expanded, bool animate, int arc = 180)
    {
        // 停表前取当前角度，停表后先写终值。反向只转剩余角度，中断时直接露出正确方向。
        var from = rotation.Angle;
        motion.Stop();
        var to = expanded ? arc : 0;
        rotation.Angle = to;
        if (from == to || !animate || !HomeMotion.DecorativeAnimationsEnabled || Accessibility.HighContrast) return;

        var board = new Storyboard();
        var duration = Math.Max(65, (int)(Math.Abs(to - from) / arc * (expanded ? 160 : 125)));
        board.AddDouble(rotation, "Angle", from, to, duration);
        motion.Play(board);
    }
}
