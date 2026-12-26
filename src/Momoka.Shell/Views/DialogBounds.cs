using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Windowing;

namespace Momoka.Shell.Views;

/// <summary>海报菜单的原生弹窗只调整可见表面，保留 SDK 遮罩、动画、键盘与点外关闭。</summary>
public static class DialogBounds
{
    public static readonly DependencyProperty TitleBarGapProperty = DependencyProperty.RegisterAttached(
        "TitleBarGap", typeof(double), typeof(DialogBounds), new PropertyMetadata(-1d, OnGapChanged));

    public static double GetTitleBarGap(DependencyObject target) => (double)target.GetValue(TitleBarGapProperty);
    public static void SetTitleBarGap(DependencyObject target, double value) => target.SetValue(TitleBarGapProperty, value);

    // 上下总留白固定，避免表面被约束后的高度反过来改变可用空间。短窗仍以客户区中心为准。
    internal static Thickness Insets(double viewport, double height, double caption, double gap)
    {
        var half = caption / 2 + gap;
        var shift = Math.Clamp(caption + gap - (viewport - height) / 2, 0, caption / 2);
        return new Thickness(0, half + shift, 0, half - shift);
    }

    private static readonly ConditionalWeakTable<ContentDialog, Action> Detach = new();

    private static void OnGapChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not ContentDialog dialog) return;
        dialog.Opened -= OnOpened;
        dialog.Loaded -= OnLoaded;
        dialog.Closed -= OnClosed;
        Stop(dialog);
        if (GetTitleBarGap(dialog) < 0) return;
        dialog.Opened += OnOpened;
        dialog.Loaded += OnLoaded;
        dialog.Closed += OnClosed;
        if (dialog.IsLoaded) Watch(dialog);
    }

    private static void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) => Watch(sender);
    private static void OnLoaded(object sender, RoutedEventArgs args) => Watch((ContentDialog)sender);
    private static void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args) => Stop(sender);

    private static void Watch(ContentDialog dialog)
    {
        Stop(dialog);
        if (DialogDismiss.Surface(dialog) is not { Parent: FrameworkElement viewport } surface
            || HostWindow.BrowseTitleBarHeight(dialog.XamlRoot) <= 0) return;
        var original = surface.Margin;
        void Fit()
        {
            var caption = HostWindow.BrowseTitleBarHeight(dialog.XamlRoot);
            var margin = caption > 0 ? Insets(viewport.ActualHeight, surface.ActualHeight, caption, GetTitleBarGap(dialog)) : original;
            if (!surface.Margin.Equals(margin)) surface.Margin = margin;
        }
        void Resize(object sender, SizeChangedEventArgs args) => Fit();
        viewport.SizeChanged += Resize;
        surface.SizeChanged += Resize;
        Detach.Add(dialog, () =>
        {
            viewport.SizeChanged -= Resize;
            surface.SizeChanged -= Resize;
            surface.Margin = original;
        });
        Fit();
    }

    private static void Stop(ContentDialog dialog)
    {
        if (!Detach.TryGetValue(dialog, out var stop)) return;
        Detach.Remove(dialog);
        stop();
    }
}
