using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Runtime.CompilerServices;

namespace Momoka.Shell.Views;

/// <summary>模板中只对已上树的空图位补一次淡入。只标在图片或专门承载 ImageBrush 的图层上。</summary>
public static class ArtworkArrival
{
    private static readonly ConditionalWeakTable<FrameworkElement, ImageArrivalFade> Active = new();

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(ArtworkArrival), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetIsEnabled(DependencyObject target) => target.GetValue(IsEnabledProperty) is true;
    public static void SetIsEnabled(DependencyObject target, bool value) => target.SetValue(IsEnabledProperty, value);

    internal static Storyboard? CurrentBoard(FrameworkElement element) =>
        Active.TryGetValue(element, out var fade) ? fade.CurrentBoard : null;

    internal static void Stop(FrameworkElement element)
    {
        if (Active.TryGetValue(element, out var fade)) fade.Stop();
    }

    private static void OnEnabledChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement host) return;
        if (args.NewValue is true)
        {
            host.Loaded += OnLoaded;
            host.Unloaded += OnUnloaded;
            if (host.IsLoaded) Start(host);
        }
        else
        {
            host.Loaded -= OnLoaded;
            host.Unloaded -= OnUnloaded;
            Release(host);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs args) => Start((FrameworkElement)sender);
    private static void OnUnloaded(object sender, RoutedEventArgs args) => Release((FrameworkElement)sender);

    private static void Start(FrameworkElement host)
    {
        if (Active.TryGetValue(host, out _)) return;
        ImageArrivalFade? fade = host switch
        {
            Image image => new(image) { LateOnly = true },
            Border { Background: ImageBrush brush } => new(brush, host) { LateOnly = true },
            Grid { Background: ImageBrush brush } => new(brush, host) { LateOnly = true },
            _ => null
        };
        if (fade is not null) Active.Add(host, fade);
    }

    private static void Release(FrameworkElement host)
    {
        if (!Active.TryGetValue(host, out var fade)) return;
        Active.Remove(host);
        fade.Dispose();
    }
}
