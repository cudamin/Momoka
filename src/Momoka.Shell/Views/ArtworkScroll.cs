using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Momoka.Shell.Views;

/// <summary>
/// 模板晚到图只关心自身所在的滚动面，不依赖指针是否停过封面。每个面只挂一份原生事件，
/// 平时只记位置和时间，真正开始滚动时只收尾正在淡入的图片，不逐张通知静止图。
/// </summary>
internal sealed class ArtworkScroll
{
    private static readonly ConditionalWeakTable<FrameworkElement, ArtworkScroll> Surfaces = new();
    private readonly WeakReference<FrameworkElement> _source;
    private ArtworkScroll? _outer;
    private HashSet<ImageArrivalFade>? _playing;
    private int _count;
    private long _last = long.MinValue;
    private double _x, _y;

    private ArtworkScroll(FrameworkElement source) => _source = new(source);

    internal static ArtworkScroll? Watch(FrameworkElement host)
    {
        for (var parent = VisualTreeHelper.GetParent(host); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not (ScrollView or ScrollViewer)) continue;
            var source = (FrameworkElement)parent;
            var surface = Surfaces.GetValue(source, static element => new ArtworkScroll(element));
            if (++surface._count == 1) surface.Start(source);
            return surface;
        }
        return null;
    }

    private void Start(FrameworkElement source)
    {
        _outer = Watch(source);
        if (source is ScrollViewer viewer)
        {
            (_x, _y) = (viewer.HorizontalOffset, viewer.VerticalOffset);
            viewer.ViewChanged += OnViewerScrolled;
        }
        else if (source is ScrollView view)
        {
            (_x, _y) = (view.HorizontalOffset, view.VerticalOffset);
            view.ViewChanged += OnViewScrolled;
        }
    }

    internal void Release()
    {
        if (--_count != 0) return;
        _outer?.Release();
        _outer = null;
        if (!_source.TryGetTarget(out var source)) return;
        if (source is ScrollViewer viewer) viewer.ViewChanged -= OnViewerScrolled;
        else if (source is ScrollView view) view.ViewChanged -= OnViewScrolled;
    }

    internal void Started(ImageArrivalFade fade)
    {
        (_playing ??= []).Add(fade);
        _outer?.Started(fade);
    }

    internal void Finished(ImageArrivalFade fade)
    {
        _playing?.Remove(fade);
        _outer?.Finished(fade);
    }

    private void OnViewerScrolled(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (sender is ScrollViewer viewer) Record(viewer.HorizontalOffset, viewer.VerticalOffset);
    }

    private void OnViewScrolled(ScrollView sender, object args) => Record(sender.HorizontalOffset, sender.VerticalOffset);

    private void Record(double x, double y)
    {
        if (_count == 0 || (_x == x && _y == y)) return;
        (_x, _y) = (x, y);
        _last = Environment.TickCount64;
        if (_playing is not { Count: > 0 } active) return;
        _playing = null;
        foreach (var fade in active) fade.Stop();
    }

    // 换批回收时订阅数可能暂时归零。只要还是同一个滚动面，重挂后仍沿用这段落定时间。
    internal bool Recent() => (_last != long.MinValue && (ulong)(Environment.TickCount64 - _last) <= HoverScrollGate.ScrollSnapWindowMs)
        || _outer?.Recent() == true;
}
