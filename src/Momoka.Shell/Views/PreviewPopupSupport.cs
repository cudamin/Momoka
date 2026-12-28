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

    internal static (double Width, double Height)? Open<T>(Popup popup, CardPreview preview, UIElement content,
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
        try
        {
            preview.IsHitTestVisible = true;
            popup.HorizontalOffset = CardPreviewPlacement.Horizontal(art.Left, art.Width, width, rootWidth, margin) + art.Left;
            popup.VerticalOffset = CardPreviewPlacement.Vertical(art.Top, art.Height, height, rootHeight, margin) + art.Top;

            // Popup 接入活动视觉树之后才能量图片 Canvas。动画源矩形用面板内坐标。
            popup.IsOpen = true;
            preview.Prepare(new Rect(art.Left - popup.HorizontalOffset, art.Top - popup.VerticalOffset, art.Width, art.Height), height);
            return (width, height);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException
            or NotSupportedException or ArgumentException)
        {
            // 宿主此时还未登记预览，常规关闭路径不会撤回已挂入的 Popup。
            Momoka.Diagnostics.Log.Warn("动效", $"预览准备失败，撤回弹层 (PreviewPrepare, 0x{error.HResult:X8})");
            try
            {
                preview.IsHitTestVisible = false;
                preview.ResetFailedPreparation();
            }
            finally { popup.IsOpen = false; }
            return null;
        }
    }

    internal static void Close(Popup popup, CardPreview preview, bool immediately, CoverHoverSession hover,
        FrameworkElement? caption = null)
    {
        preview.IsHitTestVisible = false;
        if (immediately || !HomeMotion.AnimationsEnabled) Reset();
        else preview.PlayExit(hover.DeferPreviewExit(Reset));

        void Reset()
        {
            popup.IsOpen = false;
            // 与实际退场绑定。切换卡片或中断时立即恢复，反向重开则旧收尾不会再改新卡。
            if (caption is not null) caption.Opacity = 1;
            preview.Reset();
        }
    }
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
