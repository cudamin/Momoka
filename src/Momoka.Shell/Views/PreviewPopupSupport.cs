using Microsoft.UI.Dispatching;
using Momoka.Infrastructure;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>独立于缩放卡片的弹层。挂在卡片下会把祖先变换再次乘进窗口偏移。</summary>
internal static class PreviewPopup
{
    internal static Popup Create(XamlRoot root, CardPreview preview, Action dismissed)
    {
        var popup = new Popup
        {
            IsLightDismissEnabled = true,
            ShouldConstrainToRootBounds = true,
            Child = preview,
            XamlRoot = root,
        };
        popup.Closed += (_, _) =>
        {
            // 同一弹层已经重开时，忽略上次收起迟到的 Closed。
            if (!popup.IsOpen) dismissed();
        };
        return popup;
    }

    internal static HoverWatch Watch(CardPreview preview, Action<bool> changed)
    {
        var watch = new HoverWatch(preview, changed);
        preview.PointerEntered += (_, _) => watch.Enter();
        preview.PointerExited += (_, args) =>
        {
            var point = args.GetCurrentPoint(preview).Position;
            if (point.X >= 0 && point.Y >= 0 && point.X < preview.ActualWidth && point.Y < preview.ActualHeight) return;
            watch.Leave();
        };
        return watch;
    }

    internal static (double Width, double Height) Open<T>(Popup popup, CardPreview preview, UIElement content,
        FrameworkElement root, FrameworkElement cover, T card, Action<CardPreview, T> show, bool album = false)
    {
        const double margin = CardPreviewPlacement.PreviewMargin;
        var rootWidth = content is FrameworkElement page ? page.ActualWidth : 0;
        var rootHeight = content is FrameworkElement frame ? frame.ActualHeight : 0;
        var width = CardPreviewPlacement.PanelWidth(rootWidth, album);
        var art = cover.TransformToVisual(content).TransformBounds(new Rect(0, 0, cover.ActualWidth, cover.ActualHeight));

        // 先填入各自的文字、按钮和图片比例，再量最终高度。
        preview.SetSize(width);
        preview.MinHeight = Math.Max(root.ActualHeight, 0);
        show(preview, card);
        preview.Measure(new Size(width, double.PositiveInfinity));
        var height = preview.DesiredSize.Height;
        preview.IsHitTestVisible = true;
        popup.HorizontalOffset = CardPreviewPlacement.Horizontal(art.Left, art.Width, width, rootWidth, margin) + art.Left;
        popup.VerticalOffset = CardPreviewPlacement.Vertical(art.Top, art.Height, height, rootHeight, margin) + art.Top;

        // Popup 接入活动视觉树之后才能量图片 Canvas。动画源矩形用面板内坐标。
        popup.IsOpen = true;
        preview.Prepare(new Rect(art.Left - popup.HorizontalOffset, art.Top - popup.VerticalOffset, art.Width, art.Height), height);
        return (width, height);
    }

    internal static void Close(Popup popup, CardPreview preview, bool immediately, Func<bool> reopened)
    {
        preview.IsHitTestVisible = false;
        if (immediately || !HomeMotion.AnimationsEnabled) Reset();
        else preview.PlayExit(() =>
        {
            if (!reopened()) Reset();
        });

        void Reset()
        {
            popup.IsOpen = false;
            preview.Reset();
        }
    }
}

/// <summary>
/// 悬停预览收起前那点宽限：指针离开封面后先等一小会儿，好让它跨到面板上；期间回到任一处就不收。
/// 媒体卡与订阅卡共用，计时器只在第一次排程时建。
/// </summary>
internal sealed class PreviewCloseDelay(Action close, Func<bool> keep)
{
    /// <summary>面板与卡片之间那点空隙的宽限，和原先两张卡各自写死的那一份相同。</summary>
    internal const int GraceMilliseconds = 180;
    private DispatcherQueueTimer? _timer;

    internal void Schedule()
    {
        if (_timer is null)
        {
            _timer = DispatcherQueue.GetForCurrentThread()?.CreateTimer();
            if (_timer is null) return;
            _timer.Interval = TimeSpan.FromMilliseconds(GraceMilliseconds);
            _timer.IsRepeating = false;
            _timer.Tick += OnTick;
        }
        _timer.Stop();
        _timer.Start();
    }

    internal void Cancel() => _timer?.Stop();

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        if (keep()) return;
        close();
    }
}

/// <summary>
/// 盯住卡片所在的那几条滚动：面板是照打开那一刻的卡片位置摆的，内容一动两者就错位。
/// 卡片在横向货架里、货架又在页面的纵向滚动里，两条都要盯。媒体卡与订阅卡共用。
/// </summary>
internal sealed class PreviewScrollWatch(FrameworkElement anchor, Action scrolled)
{
    private readonly List<ScrollViewer> _viewers = [];

    internal void Watch()
    {
        if (_viewers.Count > 0) return;
        for (var parent = VisualTreeHelper.GetParent(anchor); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ScrollViewer viewer) continue;
            viewer.ViewChanged += OnScrolled;
            _viewers.Add(viewer);
        }
    }

    internal void Stop()
    {
        foreach (var viewer in _viewers) viewer.ViewChanged -= OnScrolled;
        _viewers.Clear();
    }

    private void OnScrolled(object? sender, ScrollViewerViewChangedEventArgs e) => scrolled();
}

internal static class PreviewPopupGate
{
    /// <summary>
    /// 有没有别的浮层正开着（更多菜单、对话框、筛选面板）。参数里的面板自己不算，工具提示也不算 ——
    /// 提示是「指针正停在这颗按钮上」的副产品，它开着的时候预览该照常出现。
    /// </summary>
    internal static bool AnotherOpen(XamlRoot? root, Popup? own)
    {
        if (root is not { } value) return false;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(value))
        {
            if (ReferenceEquals(popup, own)) continue;
            if (popup.Child is ToolTip) continue;
            return true;
        }
        return false;
    }
}
