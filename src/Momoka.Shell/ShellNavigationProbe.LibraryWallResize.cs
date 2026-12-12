using System.Net;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Shell.Views;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task LibraryWallResizeAsync()
    {
        using var fixture = CreateFixture();
        const string libraryId = "resize-library";
        var movies = Enumerable.Range(1, 12).Select(index =>
        {
            var movie = new EmbyItem { Id = $"resize-movie-{index}", Name = $"匿名影片 {index}", Type = EmbyItemType.Movie };
            movie.ImageTags["Primary"] = "fixture";
            return movie;
        }).ToArray();
        var poster = await FixtureImageAsync(160, 240);
        fixture.Transport.Reply = (request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath.Contains("/Images/", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(poster) }
                : Query(request, "ParentId") == libraryId
                    ? Json(new { Items = Query(request, "Limit") == "0" ? [] : movies, TotalRecordCount = movies.Length })
                    : FakeTransport.Standard(request));
        await fixture.SelectAsync("library-resize.invalid");

        var window = _window ?? throw new InvalidOperationException("探针窗口尚未创建");
        var frame = new Frame();
        var readings = new List<string>();
        var failures = new List<string>();
        var restoreMaximized = window.IsMaximized;
        if (restoreMaximized) window.ToggleMaximize();
        Require(Interop.Native.GetWindowRect(window.Handle, out var original), "探针无法读取窗口大小");
        _root.Children.Add(frame);
        try
        {
            ResizeProbeClient(760, 850);
            Require(frame.Navigate(typeof(LibraryPage), new LibraryRequest
            {
                Services = fixture.Services,
                Title = "匿名媒体库缩放",
                ParentId = libraryId,
                CollectionType = "movies",
                Section = LibrarySection.Items,
                Source = fixture.Session.Capture()
            }), "匿名媒体库导航失败");
            var page = (LibraryPage)frame.Content;
            await UntilAsync(() => page.IsReady && !page.ViewModel.Busy && page.ViewModel.Cards.Count == movies.Length);
            await LayoutAsync(page);
            Require(page.ViewModel.View == LibraryView.Poster, "匿名夹具没有进入海报视图");
            var wall = Get<ItemsView>(page, "CardWall");
            var repeater = Descendants(wall).OfType<ItemsRepeater>().First();
            var viewport = page.TableScroll;
            double AvailableWidth() => viewport.ActualWidth - wall.Padding.Left - wall.Padding.Right;
            var outsideWall = _root.ActualWidth - AvailableWidth();
            var tolerance = Math.Max(0.65, 0.6 / _root.XamlRoot.RasterizationScale);
            var origin = new Point(0, 0);

            // 170 DIP 海报的 3 ↔ 4 列断点是 635。先从窄边来到断点，再从宽边回来。
            await CheckAsync(600, 3);
            foreach (var width in new[] { 633, 635, 634, 636, 633, 635 })
                await CheckAsync(width, 3);
            await CheckAsync(690, 4);
            foreach (var width in new[] { 635, 633, 634, 632, 635, 633 })
                await CheckAsync(width, 4);
            await CheckAsync(600, 3);

            // 单向收窄且全程应是四列。若布局使用上一轮格宽，第一帧也可能先折成三列。
            double previousCardWidth = double.MaxValue;
            double firstCardWidth = 0;
            foreach (var width in Enumerable.Range(0, 8).Select(step => 760 - step * 7))
            {
                var cardWidth = await CheckAsync(width, 4);
                if (firstCardWidth == 0) firstCardWidth = cardWidth;
                if (cardWidth > previousCardWidth + 1) failures.Add($"{width} DIP 收窄时封面反而变宽");
                previousCardWidth = cardWidth;
            }
            Require(firstCardWidth > previousCardWidth + 5, "连续收窄期间封面没有随窗口缩小");
            Require(failures.Count == 0, string.Join("；", failures));
            Require(fixture.Actions.Plays == 0, "缩窗检查意外请求播放");

            async Task<double> CheckAsync(int width, int expectedColumns)
            {
                var clientWidth = (int)Math.Round(width + outsideWall);
                var clientPixels = (int)Math.Round(clientWidth * _root.XamlRoot.RasterizationScale);
                var committed = Pending<(int Columns, double MinWidth, double MaxWidth, double Right, double Available)>();
                (int Columns, double MinWidth, double MaxWidth, double Right, double Available)? firstFrame = null;
                var requested = false;
                var closed = false;
                var frames = 0;

                void OnRendering(object? sender, object args)
                {
                    if (!requested || firstFrame is not null) return;
                    frames++;
                    var available = AvailableWidth();
                    if (Math.Abs(available - width) > tolerance) return;
                    try
                    {
                        // 读取前五个实际实现的控件，四列或更少时至少能看到第二行的第一张。
                        var bounds = Enumerable.Range(0, 5).Select(index =>
                        {
                            var container = repeater.TryGetElement(index)
                                ?? throw new InvalidOperationException($"第 {index + 1} 个海报容器未实现");
                            var card = Descendants(container).OfType<PosterCard>().Single();
                            var position = card.TransformToVisual(wall).TransformPoint(origin);
                            return (position.X, position.Y, Width: card.ActualWidth);
                        }).ToArray();
                        var firstRow = bounds.TakeWhile(card => Math.Abs(card.Y - bounds[0].Y) <= 1).ToArray();
                        firstFrame = (firstRow.Length, bounds.Min(card => card.Width), bounds.Max(card => card.Width),
                            firstRow.Max(card => card.X + card.Width) - wall.Padding.Left, available);
                    }
                    catch (Exception ex)
                    {
                        committed.TrySetException(ex);
                    }
                }

                void OnRendered(object? sender, RenderedEventArgs args)
                {
                    if (firstFrame is { } sample) committed.TrySetResult(sample);
                }

                CompositionTarget.Rendering += OnRendering;
                CompositionTarget.Rendered += OnRendered;
                try
                {
                    Require(_root.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                    {
                        if (closed) return;
                        try
                        {
                            requested = true;
                            ResizeProbeClient(clientWidth, 850);
                            Require(Interop.Native.GetClientRect(window.Handle, out var client) && client.Width == clientPixels,
                                $"探针窗口请求 {clientPixels} px，客户区实际宽 {client.Width} px");
                        }
                        catch (Exception ex)
                        {
                            committed.TrySetException(ex);
                        }
                    }), "探针无法将缩放请求加入 UI 队列");
                    // 在首个到达目标宽度的 Rendering 中取样，等它提交后才在 UI 队列发起下一次缩放。
                    var (columns, minWidth, maxWidth, right, available) = await committed.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    var detail = FormattableString.Invariant(
                        $"{width} DIP，实宽 {available:0.##}，首行 {columns}/{expectedColumns} 列，卡宽 {minWidth:0.##}–{maxWidth:0.##}，右缘 {right:0.##}");
                    readings.Add(detail);
                    if (columns != expectedColumns || minWidth <= 0 || maxWidth - minWidth > 1 || right > available + 1)
                        failures.Add(detail);
                    return minWidth;
                }
                catch (TimeoutException ex)
                {
                    var client = Interop.Native.GetClientRect(window.Handle, out var host) ? host.Width : 0;
                    var island = Interop.Native.GetClientRect(window.IslandHandle, out var child) ? child.Width : 0;
                    var detail = FormattableString.Invariant(
                        $"未提交 {width} DIP 的渲染帧，客户区请求 {clientPixels} px、实际 {client} px，岛 {island} px，根 {_root.ActualWidth:0.##} DIP，视口 {AvailableWidth():0.##} DIP，候选帧 {frames}，已取样 {firstFrame is not null}");
                    readings.Add(detail);
                    throw new InvalidOperationException(detail, ex);
                }
                finally
                {
                    closed = true;
                    CompositionTarget.Rendering -= OnRendering;
                    CompositionTarget.Rendered -= OnRendered;
                }
            }
        }
        finally
        {
            (frame.Content as IShellContent)?.Release();
            frame.Content = null;
            _root.Children.Remove(frame);
            ResizeInspect(original.Width, original.Height);
            if (restoreMaximized) window.ToggleMaximize();
            await File.WriteAllLinesAsync(Path.Combine(_options.Paths.LogDirectory, "library-wall-resize-frames.txt"), readings);
        }
    }
}
