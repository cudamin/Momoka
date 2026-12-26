using System.Diagnostics;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 用与播放器拖边探针相同的系统消息包住实窗缩放。中断或断言失败也要成对退出。
    private IDisposable BeginProbeResize()
    {
        var handle = _window!.Handle;
        Interop.Native.SendMessage(handle, Interop.Native.WmEnterSizeMove, IntPtr.Zero, IntPtr.Zero);
        return new ProbePageScope(() =>
        {
            if (_window.Handle == handle)
                Interop.Native.SendMessage(handle, Interop.Native.WmExitSizeMove, IntPtr.Zero, IntPtr.Zero);
        });
    }

    /// <summary>连续改变真实窗口尺寸，跨过商店宽窄断点和背景裁切线；只使用匿名假传输。</summary>
    private async Task DetailResizeAsync()
    {
        var total = Stopwatch.StartNew();
        using var fixture = await CreateFixture().SelectDefaultAsync();
        if (_window!.IsMaximized) _window.ToggleMaximize();
        await SettleAsync();
        var series = Series();
        series.Overview = ResponsiveOverview;
        var episode = Episode("a");
        episode.MediaSources = [ResponsiveSource()];
        var movie = new EmbyItem
        {
            Id = "movie",
            Name = "离线电影 · 连续缩放",
            Type = EmbyItemType.Movie,
            Overview = ResponsiveOverview,
            MediaSources = episode.MediaSources
        };
        var season = Season("a");
        season.Overview = ResponsiveOverview;
        var poster = await FixtureImageAsync(400, 600);
        var backdrop = await FixtureImageAsync(1600, 900);
        fixture.Transport.Reply = DetailReplies([series, movie, season], DetailImages(poster, backdrop), episode);

        var readings = new List<string>();
        foreach (var subject in new[] { series, movie, season })
            foreach (var artwork in new[] { "none", "backdrop", "poster" })
            {
                var item = subject;
                foreach (var withArt in new[] { series, movie, season })
                {
                    withArt.BackdropImageTags.Clear();
                    withArt.ImageTags.Clear();
                    if (artwork != "none") withArt.BackdropImageTags.Add("fixture");
                    if (artwork == "poster") withArt.ImageTags["Primary"] = "fixture";
                }
                ResizeProbeClient(1280, 900);
                var host = new Grid { Margin = new Thickness(0, 68, 0, 0) };
                var frame = new Frame();
                host.Children.Add(frame);
                _root.Children.Add(host);
                try
                {
                    frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, item));
                    var page = (DetailPage)frame.Content;
                    page.AttachWindow(_window!);
                    var tail = Get<StackPanel>(page, "TailContent");
                    var overview = Get<StackPanel>(page, "OverviewPanel");
                    var pickers = Get<StackPanel>(page, "PickerPanel");
                    var changes = 0;
                    page.ViewModel.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName != nameof(ViewModels.DetailViewModel.TailIntrinsic)) return;
                        changes++;
                        if (changes < 180)
                            Log.Debug("详情缩放探针", $"{artwork} #{changes}: 宽 {page.ViewModel.PageWidth:0.###}，"
                                + $"内容 {page.ViewModel.TailIntrinsic:0.#####}，收 {page.ViewModel.Squeeze:0.##}，"
                                + $"尾 {tail.ActualHeight:0.#####}，垫 {tail.Padding.Top:0.#####}，"
                                + $"距 {tail.Spacing:0.#####}，面板 {pickers.Padding.Top:0.#####}/{overview.Padding.Top:0.#####}");
                    };
                    await UntilAsync(() => page.IsReady);
                    if (artwork != "none") await UntilAsync(() => page.ViewModel.HeroImage is not null);
                    if (artwork == "poster") await UntilAsync(() => page.ViewModel.StillImage is not null);
                    await LayoutAsync(page);
                    var narrowSeen = false;
                    var wideSeen = false;
                    var elapsed = Stopwatch.StartNew();
                    var windowTime = new Stopwatch();
                    var layoutTime = new Stopwatch();
                    var queueTime = new Stopwatch();
                    var layoutWaits = 0;
                    var measured = 0;
                    using (BeginProbeResize())
                    {
                        for (var round = 0; round < 2; round++)
                        {
                            for (var step = 0; step <= 64; step++)
                            {
                                var width = round == 0 ? 760 + step * 9 : 1336 - step * 9;
                                var height = round == 0 ? 760 + step * 2 : 888 - step * 2;
                                // 前台切换时改窗消息可能晚到，反向第一步则可能没有新的布局事件。
                                // 每步都量客户区和页面，不用排队次数代替到位检查。
                                bool AtTarget()
                                {
                                    var client = _window.ClientSize;
                                    var scale = _root.XamlRoot.RasterizationScale;
                                    return Math.Abs(client.Width / scale - width) < 1 && Math.Abs(client.Height / scale - height) < 1
                                        && Math.Abs(page.ViewModel.PageWidth - width) < 1 && Math.Abs(_root.ActualHeight - height) < 1;
                                }
                                var started = Environment.TickCount64;
                                for (var attempt = 0; attempt < 3 && Environment.TickCount64 - started < 3000; attempt++)
                                {
                                    // 岛随客户区重排，无需把上个尺寸的旧像素逐次复制到新窗口。
                                    windowTime.Start();
                                    ResizeProbeClient(width, height, discardOldPixels: true);
                                    windowTime.Stop();
                                    layoutTime.Start();
                                    if (!AtTarget()) _window.SynchronizeContentLayout();
                                    layoutTime.Stop();
                                    // 岛的尺寸通知有时晚于同步排版。只等到本步的布局完成，避免每步再等一个定时器。
                                    if (!AtTarget())
                                    {
                                        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                                        void OnLayout(object? sender, object args)
                                        {
                                            if (AtTarget()) ready.TrySetResult();
                                        }
                                        page.LayoutUpdated += OnLayout;
                                        try
                                        {
                                            layoutTime.Start();
                                            page.UpdateLayout();
                                            layoutTime.Stop();
                                            if (AtTarget()) break;
                                            var remaining = (attempt + 1) * 1000 - (Environment.TickCount64 - started);
                                            if (remaining <= 0) continue;
                                            layoutWaits++;
                                            queueTime.Start();
                                            try { await ready.Task.WaitAsync(TimeSpan.FromMilliseconds(remaining)); }
                                            catch (TimeoutException) { /* 按原三秒总限重试，最后用实际尺寸判定。 */ }
                                            finally { queueTime.Stop(); }
                                        }
                                        finally { page.LayoutUpdated -= OnLayout; }
                                    }
                                    // 连续同步完成时也定期处理队列。端点在下面另外等两帧。
                                    else if (step % 4 == 0 && step is not (0 or 64))
                                    {
                                        queueTime.Start();
                                        await Task.Yield();
                                        queueTime.Stop();
                                    }
                                    if (AtTarget()) break;
                                }
                                Require(AtTarget() && Environment.TickCount64 - started < 3000,
                                    $"{item.Type} {artwork} 未按时排到 {width}×{height}，客户区 {_window.ClientSize}，页面 {page.ViewModel.PageWidth}×{_root.ActualHeight}，已用 {Environment.TickCount64 - started} ms");
                                measured++;
                                if (step is 0 or 64) await WaitForDiagnosticsFrameAsync();
                                var view = page.ViewModel;
                                var inset = DetailHero.StorePageInset(view.PageWidth) + view.ContentGutterWidth;
                                var actual = Get<Grid>(page, "HeroContent").Margin;
                                Require(view.StoreMode && !view.IsCompact && view.HeroCardShown
                                    && Math.Abs(actual.Left - inset) < 1 && Math.Abs(actual.Right - inset) < 1,
                                    $"{item.Type}/{artwork} 连续缩放 {width} 时卡面或留白没有跟上，{actual.Left:0.#}/{actual.Right:0.#}，应为 {inset:0.#}");
                                narrowSeen |= view.PageWidth < DetailHero.StoreWideFloor;
                                wideSeen |= view.PageWidth >= DetailHero.StoreWideFloor;
                            }
                        }
                    }
                    elapsed.Stop();
                    var buttons = ShellSelfCheck.SystemButtons(_window);
                    Require(buttons.Ok, $"{item.Type}/{artwork} 松手后 {buttons.Detail}");
                    Require(measured == 130 && narrowSeen && wideSeen, $"{item.Type} {artwork} 连续缩放没有真正跨过宽窄断点");
                    await ResizeResponsiveAsync(page, 1280, 900);
                    await LayoutAsync(page);
                    var settledChanges = changes;
                    for (var settle = 0; settle < 12; settle++)
                    {
                        await Task.Delay(16);
                        page.UpdateLayout();
                    }
                    Require(changes == settledChanges, $"{item.Type} {artwork} 窗口停止后内容高仍在反复更新");
                    // 固定窗口下，内容高不能混入响应式父级留白的取整误差。
                    var intrinsic = new[] { pickers, Get<StackPanel>(page, "CompactBlock"), overview }
                        .Where(panel => panel.Visibility == Visibility.Visible)
                        .Sum(panel =>
                        {
                            var children = panel.Children.Where(child => child.Visibility == Visibility.Visible).ToList();
                            return children.Sum(child => child.DesiredSize.Height)
                                + Math.Max(0, children.Count - 1) * panel.Spacing;
                        });
                    Require(Math.Abs(page.ViewModel.TailIntrinsic - intrinsic) < 0.01,
                        $"{item.Type} {artwork} 尾部内容混入留白取整误差：{page.ViewModel.TailIntrinsic:0.#####} 对 {intrinsic:0.#####}");
                    Require(double.IsFinite(page.ViewModel.HeroHeight) && page.ViewModel.HeroHeight > 0,
                        $"{artwork} 缩放后头部尺寸无效");
                    Require(Math.Abs(tail.ActualWidth - page.ViewModel.PageWidth) < 1,
                        $"{artwork} 缩放后尾部宽度没有跟上视口");
                    readings.Add($"{item.Type} {artwork}: {measured} 次窗口缩放后布局完成，缩放用时 {elapsed.ElapsedMilliseconds} ms，尾部内容更新 {changes} 次，"
                        + $"改窗 {windowTime.ElapsedMilliseconds}、同步布局 {layoutTime.ElapsedMilliseconds}、让出队列 {queueTime.ElapsedMilliseconds} 毫秒，等布局通知 {layoutWaits} 次；{buttons.Detail}");
                    File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "detail-resize.txt"), readings);
                    if (artwork == "poster") await SaveProbeScreenAsync($"detail-resize-{item.Type}-1280.png");
                }
                finally
                {
                    if (frame.Content is DetailPage page) page.Release();
                    frame.Content = null;
                    _root.Children.Remove(host);
                }
            }
        File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "detail-resize.txt"), readings);
        File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, "detail-resize-total.txt"), $"含准备、稳定检查及截图 {total.ElapsedMilliseconds} ms");
    }
}
