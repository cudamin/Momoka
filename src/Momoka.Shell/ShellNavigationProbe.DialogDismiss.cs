using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Shell.Views;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 2026-10-29 用户令的两条：所有弹窗点外面就关（<see cref="DialogDismiss"/>），以及字幕管理右上角那颗 ✕。
    /// <para>
    /// 这一关用的是真模板、真弹窗：判「外面」靠的是模板里那颗 <c>BackgroundElement</c> 的矩形，而弹窗元素
    /// 自己铺满整个窗口，所以只有真表量得出这个矩形；屏幕截图另外留一张给右上角的 ✕。
    /// </para>
    /// <para>
    /// 遮罩那一路在这里只能验到「找得到、铺满、不在弹窗树里、点击入口通」：框架把
    /// <c>SmokeLayerBackground</c> 搬进了另一个 Popup，它收不收到真实按下要真鼠标才看得见
    /// （2026-10-30 用离线检查台 + UIA 真实点击回归，见 PROGRESS 当日条）。这里不拿合成指针冒充。
    /// </para>
    /// </summary>
    private async Task DialogDismissAsync()
    {
        ResizeProbeClient(1100, 900);
        await LayoutAsync(_root);

        // 一、代码里 new 出来的普通表 —— 隐式 TargetType="ContentDialog" 那条样式。
        var plain = new ContentDialog
        {
            XamlRoot = _root.XamlRoot,
            Title = "点外面关闭（离线）",
            Content = "离线夹具，不含账号与网络。",
            CloseButtonText = "关闭"
        };
        var plainShown = plain.ShowAsync();
        string insideRead;
        try
        {
            await LayoutAsync(plain);
            Require(DialogDismiss.GetClosesOnOutsideClick(plain), "普通弹窗没有接上「点外面关闭」");
            var bounds = SurfaceBounds(plain);
            var inside = new Point(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
            var outside = OutsidePoint(bounds);
            // 「外面」必须落在弹窗元素自己身上，且落在框架搬出去的那层遮罩上：真实按下是从遮罩走的，
            // 不在遮罩上就说明这一下没人接。
            Require(new Rect(0, 0, plain.ActualWidth, plain.ActualHeight).Contains(outside),
                "「外面」那个点已经在弹窗元素之外，真实按下打不到弹窗");
            var overlay = DialogDismiss.Overlay(plain)
                ?? throw new InvalidOperationException("没有找到框架搬出去的那层遮罩");
            Require(overlay.Name == "SmokeLayerBackground", $"遮罩部件名字变了：{overlay.Name}");
            Require(overlay.IsHitTestVisible, "遮罩不可命中，按在上面会被穿过去");
            Require(!Inside(overlay, plain), "遮罩还在弹窗自己的树里，说明没走那个独立 Popup");
            Require(overlay.ActualWidth >= _root.ActualWidth - 2 && overlay.ActualHeight >= _root.ActualHeight - 2,
                $"遮罩没铺满内容区：遮罩 {overlay.ActualWidth:0}×{overlay.ActualHeight:0}、内容区 {_root.ActualWidth:0}×{_root.ActualHeight:0}");
            Require(!DialogDismiss.ShouldDismissAt(plain, inside), "弹窗里面的点被当成外面");
            Require(DialogDismiss.ShouldDismissAt(plain, outside), "弹窗外面那块没被认出来");
            Require(!DialogDismiss.TryDismiss(plain, inside), "点在弹窗里面就把表关了");
            await Task.Delay(120);
            Require(plainShown.Status == Windows.Foundation.AsyncStatus.Started, "点在弹窗里面之后表已经关了");
            insideRead = $"表面 {bounds.Width:0}×{bounds.Height:0}，里面 {inside.X:0},{inside.Y:0}，"
                + $"外面 {outside.X:0},{outside.Y:0}（弹窗元素 {plain.ActualWidth:0}×{plain.ActualHeight:0}、遮罩 {overlay.ActualWidth:0}×{overlay.ActualHeight:0}）";
            Require(DialogDismiss.TryDismissFromBackdrop(plain), "按在遮罩上没有关表");
            Require(await plainShown == ContentDialogResult.None, "点外面关表的结果不是「没选」");
        }
        finally { plain.Hide(); await plainShown; }

        // 一之二、关掉再开：遮罩是每次显示时重新找的，第二次也得找得到。
        var reopened = plain.ShowAsync();
        string reopenRead;
        try
        {
            await LayoutAsync(plain);
            var overlay = DialogDismiss.Overlay(plain)
                ?? throw new InvalidOperationException("重开之后没找到遮罩，订阅会漏掉这一轮");
            reopenRead = $"重开后遮罩 {overlay.ActualWidth:0}×{overlay.ActualHeight:0}、可命中={overlay.IsHitTestVisible}";
            Require(overlay.IsHitTestVisible, "重开之后遮罩不可命中");
            Require(DialogDismiss.TryDismissFromBackdrop(plain), "重开之后按在遮罩上没有关表");
            Require(await reopened == ContentDialogResult.None, "重开之后点外面的结果不是「没选」");
        }
        finally { plain.Hide(); await reopened; }

        // 二、字幕管理：右下角那颗关闭没了，右上角那颗 ✕ 与正文右沿对齐、按它真的关表。
        var (dialog, shown) = SubtitleFixture("第 4 集", () => Task.CompletedTask);
        string headerRead;
        try
        {
            await LayoutAsync(dialog);
            Require(DialogDismiss.GetClosesOnOutsideClick(dialog), "字幕弹窗没有接上「点外面关闭」");
            var header = dialog.ProbeHeader();
            Require(header.Ok, header.Detail);
            headerRead = header.Detail;
            await SaveProbeScreenAsync("dialog-dismiss-subtitle-screen.png", PopupContaining(dialog));
            dialog.OnCloseForProbe();
            Require(await shown == ContentDialogResult.None, "点右上角 ✕ 没有关表");
        }
        finally { dialog.Hide(); await shown; }

        // 三、写入在飞时点外面也关不掉：Closing 里那条拦截要照样管住这一条新出口。
        var write = Pending<bool>();
        var (busy, busyShown) = SubtitleFixture("写入在飞", () => write.Task);
        string busyRead;
        try
        {
            await LayoutAsync(busy);
            busy.OnDownloadForProbe();
            DialogDismiss.TryDismiss(busy, OutsidePoint(SurfaceBounds(busy)));
            await Task.Delay(150);
            var stillOpen = busyShown.Status == Windows.Foundation.AsyncStatus.Started;
            var closeEnabled = busy.ProbeHeader().CloseEnabled;
            Require(stillOpen, "写入在飞时点外面把表关掉了");
            Require(!closeEnabled, "写入在飞时右上角 ✕ 还能按");
            busyRead = $"点外面后仍开着={stillOpen}、✕ 可用={closeEnabled}";
            write.SetResult(true);
            // 写入收尾后 Closing 不再拦，这条出口要恢复；也是 finally 里 Hide 能真的关掉它的前提。
            await UntilAsync(() => !busy.ProbeBusy);
        }
        finally
        {
            write.TrySetResult(true);
            // 收尾不抛：这里再抛一次只会盖掉上面真正的失败原因。
            for (var waited = 0; waited < 40 && busy.ProbeBusy; waited++) await Task.Delay(50);
            busy.Hide();
            await busyShown;
        }

        Require(true, $"{insideRead}；{reopenRead}；{headerRead}；{busyRead}");
    }

    /// <summary>Real subtitle controls and UIA with inert delegates; a returned request does not prove a download.</summary>
    private async Task SubtitleDownloadReceiptAsync()
    {
        foreach (var width in new[] { 1100, 760 })
        {
            ResizeProbeClient(width, 900);
            await LayoutAsync(_root);
            var writes = 0;
            var reads = 0;
            var source = new MediaSource
            {
                Id = "offline-receipt",
                Name = "离线文件.mkv",
                MediaStreams = [new MediaStream { Index = 1, Type = "Subtitle", Codec = "srt", IsExternal = true, Title = "已有字幕" }]
            };
            var dialog = new SubtitleDialog(new EmbyItem { Id = "offline-receipt", Name = "字幕请求回执核对（离线）" }, source,
                _ => Task.FromResult(new List<RemoteSubtitleInfo> { new() { Id = "offline-candidate", Name = "离线候选" } }),
                _ => { writes++; return Task.CompletedTask; },
                _ => throw new InvalidOperationException("只读核对不可删除"),
                () => { reads++; return Task.FromResult(source); },
                supportsForcedOnly: false, downloadProvidesConfirmation: false)
            { XamlRoot = _root.XamlRoot };
            var shown = dialog.ShowAsync().AsTask();
            try
            {
                await LayoutAsync(dialog);
                var search = Get<Button>(dialog, "SearchButton");
                await UntilAsync(() => search.IsLoaded && search.ActualWidth > 0 && search.IsEnabled);
                MetadataInvoke(search);
                await UntilAsync(() => !dialog.ProbeBusy && Descendants(dialog).OfType<Button>().Any(button =>
                    button.Name == "DownloadSubtitleButton" && button.IsLoaded && button.ActualWidth > 0 && button.IsEnabled));
                await LayoutAsync(dialog);
                MetadataInvoke(Descendants(dialog).OfType<Button>().Single(button => button.Name == "DownloadSubtitleButton"));
                await UntilAsync(() => writes == 1 && reads == 1 && !dialog.ProbeBusy);
                var status = Get<TextBlock>(dialog, "Status");
                var refresh = Get<Button>(dialog, "RefreshTracksButton");
                CheckUnconfirmedReceipt(dialog, status);
                Require(refresh.Visibility == Visibility.Visible && refresh.IsEnabled && dialog.ProbeHeader().CloseEnabled,
                    "未确认时缺少可用的只读刷新或关闭出口");
                MetadataInvoke(refresh);
                await UntilAsync(() => reads == 2 && !dialog.ProbeBusy);
                Require(writes == 1 && !dialog.Touched && dialog.NeedsRefresh && Get<bool>(dialog, "_tracksStale")
                    && !Get<ItemsControl>(dialog, "Tracks").IsEnabled && !Get<ItemsControl>(dialog, "Results").IsEnabled
                    && !Get<Button>(dialog, "SearchButton").IsEnabled
                    && status.Text.Contains("未确认", StringComparison.Ordinal)
                    && !status.Text.Contains("已挂上", StringComparison.Ordinal), "未变的只读GET解除保护、重发写入或覆盖未确认状态");
                await LayoutAsync(dialog);
                await SaveProbeScreenAsync($"subtitle-receipt-{width}-screen.png", PopupContaining(dialog));
                MetadataInvoke(Get<Button>(dialog, "HeaderCloseButton"));
                Require(await shown == ContentDialogResult.None, "未确认请求完成后右上角关闭不可用");
            }
            finally { dialog.Hide(); await shown; }

            if (width == 1100)
            {
                // 故意省略无确认回执能力，模拟旧接线。检查必须拒绝这张真实表的成功反馈。
                var wrong = new SubtitleDialog(new EmbyItem { Id = "offline-negative", Name = "字幕回执反例（离线）" }, source,
                    _ => Task.FromResult(new List<RemoteSubtitleInfo> { new() { Id = "offline-candidate", Name = "离线候选" } }),
                    _ => Task.CompletedTask, _ => throw new InvalidOperationException("反例不删除字幕"),
                    () => Task.FromResult(source), supportsForcedOnly: false, downloadProvidesConfirmation: true)
                { XamlRoot = _root.XamlRoot };
                var wrongShown = wrong.ShowAsync().AsTask();
                try
                {
                    await LayoutAsync(wrong);
                    var search = Get<Button>(wrong, "SearchButton");
                    await UntilAsync(() => search.IsLoaded && search.ActualWidth > 0 && search.IsEnabled);
                    MetadataInvoke(search);
                    await UntilAsync(() => !wrong.ProbeBusy && Descendants(wrong).OfType<Button>().Any(button =>
                        button.Name == "DownloadSubtitleButton" && button.IsLoaded && button.ActualWidth > 0 && button.IsEnabled));
                    await LayoutAsync(wrong);
                    MetadataInvoke(Descendants(wrong).OfType<Button>().Single(button => button.Name == "DownloadSubtitleButton"));
                    await UntilAsync(() => wrong.Touched && !wrong.ProbeBusy);
                    var status = Get<TextBlock>(wrong, "Status");
                    Require(status.Text.Contains("已挂上", StringComparison.Ordinal), "反例未制造原来的错误成功反馈");
                    var rejected = false;
                    try { CheckUnconfirmedReceipt(wrong, status); }
                    catch (InvalidOperationException error) when (error.Message == "无确认回执被显示为所选字幕已添加")
                    { rejected = true; }
                    Require(rejected, "字幕回执检查未拒绝已知误报成功的反例");
                    await SaveProbeScreenAsync("subtitle-receipt-negative-control-screen.png", PopupContaining(wrong));
                }
                finally { wrong.Hide(); await wrongShown; }
            }
        }

        static void CheckUnconfirmedReceipt(SubtitleDialog dialog, TextBlock status) =>
            Require(!dialog.Touched && dialog.NeedsRefresh && status.Visibility == Visibility.Visible
                && status.Text.Contains("请求已返回", StringComparison.Ordinal)
                && status.Text.Contains("未确认", StringComparison.Ordinal)
                && !status.Text.Contains("已挂上", StringComparison.Ordinal), "无确认回执被显示为所选字幕已添加");
    }

    private (SubtitleDialog Dialog, Windows.Foundation.IAsyncOperation<ContentDialogResult> Shown) SubtitleFixture(
        string name, Func<Task> download)
    {
        var stream = new MediaStream { Index = 1, Type = "Subtitle", Codec = "srt", IsExternal = true, Title = "离线字幕" };
        var source = new MediaSource { Id = "fixture", Name = "离线文件.mkv", MediaStreams = [stream] };
        var dialog = new SubtitleDialog(new EmbyItem { Id = "fixture", Name = name }, source,
            _ => Task.FromResult(new List<RemoteSubtitleInfo>()),
            _ => download(),
            _ => Task.CompletedTask)
        { XamlRoot = _root.XamlRoot };
        return (dialog, dialog.ShowAsync());
    }

    private static Rect SurfaceBounds(ContentDialog dialog)
    {
        var surface = DialogDismiss.Surface(dialog) ?? throw new InvalidOperationException("弹窗模板里没有 BackgroundElement");
        return surface.TransformToVisual(dialog).TransformBounds(new Rect(0, 0, surface.ActualWidth, surface.ActualHeight));
    }

    /// <summary>这棵元素在不在弹窗自己的子树里（遮罩被框架搬出去之后应该答 false）。</summary>
    private static bool Inside(DependencyObject element, DependencyObject root)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, root)) return true;
        return false;
    }

    /// <summary>表面左上方 8 DIP —— 落在那圈遮罩上，也就是用户说的「弹窗外部主窗口内」。</summary>
    private static Point OutsidePoint(Rect bounds)
    {
        if (bounds.X >= 12) return new Point(bounds.X - 8, bounds.Y + 8);
        if (bounds.Y >= 12) return new Point(bounds.X + 8, bounds.Y - 8);
        return new Point(bounds.Right + 8, bounds.Y + 8);
    }
}
