using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task SubscriptionConnectedShellAsync()
    {
        using var motion = new ProbeMotionScope();
        var evidence = new List<object>();
        var imageWrites = new MotionImageWrites();
        var failures = new List<ExceptionDispatchInfo>();
        byte[] png = [];
        MotionFrameBuffers? wallBuffers = null;
        MotionFrameBuffers? homeBuffers = null;
        MotionCaptureRegion? captureRegion = null;
        try
        {
            ResizeProbeClient(1280, 850);
            var size = _window!.ClientSize;
            captureRegion = new(new(240, 70, Math.Min(size.Width / 2, 500), Math.Min(size.Height - 1, 560)), 0);
            // 两入口各预备独立帧并一起保留；261×491时像素合计250.295MiB，每池仍受128MiB预算。
            // 禁止在两个入口之间再次分配整池或复用旧帧，避免测量工具本身制造LOH回收压力。
            wallBuffers = new MotionFrameBuffers(captureRegion.Area.Right - captureRegion.Area.Left + 1, captureRegion.Area.Bottom - captureRegion.Area.Top + 1, 256);
            homeBuffers = new MotionFrameBuffers(captureRegion.Area.Right - captureRegion.Area.Left + 1, captureRegion.Area.Bottom - captureRegion.Area.Top + 1, 256);
            png = await CoverMarkedImageAsync(260, 375);
            // 先连续采集两个入口，避免在主页采屏前额外保留三轮夹具的整窗截图。
            foreach (var home in new[] { false, true })
                await CheckAsync(home, UiAnimationLevel.Full, hasPoster: true);
            foreach (var home in new[] { false, true })
            {
                await CheckAsync(home, UiAnimationLevel.Full, hasPoster: true, arriving: true);
                await CheckAsync(home, UiAnimationLevel.Off, hasPoster: true);
                await CheckAsync(home, UiAnimationLevel.Full, hasPoster: false);
            }
        }
        catch (Exception error) { RememberFailure(error); }
        finally
        {
            try
            {
                try { await WritePerformanceEvidenceAsync("mp-subscription-shell-connected.json", evidence); }
                catch (Exception error) { RememberFailure(error); }
                finally
                {
                    try { await imageWrites.FlushAsync(); }
                    catch (Exception error) { RememberFailure(error); }
                }
            }
            finally
            {
                GC.KeepAlive(wallBuffers);
                GC.KeepAlive(homeBuffers);
            }
        }
        if (failures.Count == 1) failures[0].Throw();
        if (failures.Count > 1) throw new AggregateException("订阅封面验收或证据保存失败", failures.Select(failure => failure.SourceException));

        void RememberFailure(Exception error)
        {
            if (!failures.Any(failure => ReferenceEquals(failure.SourceException, error)))
                failures.Add(ExceptionDispatchInfo.Capture(error));
        }

        async Task CheckAsync(bool homeEntry, UiAnimationLevel level, bool hasPoster, bool arriving = false)
        {
            var prefix = $"mp-{(homeEntry ? "home" : "wall")}-shell-{(arriving ? "arriving" : hasPoster ? level.ToString().ToLowerInvariant() : "missing")}";
            const string posterUrl = "https://poster.invalid/1.png";
            using var server = new SubscriptionProbeServer { Poster = png };
            var sourceGate = Pending<bool>();
            if (arriving) { server.ImageGate = sourceGate; server.ImageGateUrl = posterUrl; }
            foreach (var id in server.Items.Keys.Where(id => id != 1).ToArray()) server.Items.Remove(id);
            server.Items[1]["poster"] = hasPoster ? posterUrl : "";
            server.Items[1]["backdrop"] = "";
            using var transport = new PosterNavigationDetailServer(server, "1", hasPoster ? posterUrl : "");
            using var fixture = await CreateFixture(transport).SelectDefaultAsync();
            fixture.Settings.Ui.ShowHomeBanner = false;
            fixture.Settings.Ui.HomeRows =
            [
                new() { Key = HomeLayout.MoviePilotMovies },
                new() { Key = HomeLayout.Libraries, Visible = false },
                new() { Key = HomeLayout.Resume, Visible = false },
                new() { Key = HomeLayout.NextUp, Visible = false }
            ];
            var service = await ConnectMoviePilotAsync(fixture);
            var shell = DiscoveryShell(fixture);
            Field(shell, "_moviePilotService", service);
            var frame = shell.Pages;
            var receipts = new List<CardDetailTransitionReceipt>();
            var pixels = new List<(MotionCaptureTiming Timing, CompositionPlaybackProbe.ResizeScreenFrame Frame,
                MotionCaptureBounds Bounds, CompositionPlaybackProbe.MotionCaptureDiagnostic? Diagnostic)>(256);
            var clock = new Stopwatch();
            using var stopping = new CancellationTokenSource();
            var imageGate = Pending<bool>();
            Task? sampler = null;
            Action? detach = null;
            Page? sourcePage = null;
            MoviePilotSubscriptionPoster? poster = null;
            MoviePilotSubscriptionCard? card = null;
            var opened = 0;
            var captured = 0;
            var prepared = false;
            var sourceRetainedAfterNavigation = false;
            var reusedImmediately = false;
            double? coverageUntil = null;
            var invokeAt = 0d;
            var settledAt = 0d;
            var window = _window!;
            var topMost = window.TopMost;
            var connected = false;
            var recorded = false;
            var flightImagesRetained = false;
            var arrivalRunningAtClick = false;
            var arrivalStoppedByPreparation = false;
            PosterContinuityBounds sourceBounds = default;
            PosterContinuityBounds targetBounds = default;
            MotionCaptureRegion? region = null;
            void Open(MoviePilotSubscription subscription)
            {
                opened++;
                Call(shell, "OpenSubscription", subscription);
            }
            void Navigating(object sender, Microsoft.UI.Xaml.Navigation.NavigatingCancelEventArgs args)
            {
                if (args.Parameter is not MoviePilotSubscriptionRequest) return;
                prepared = MoviePilotPosterTransition.IsPrepared(frame, args.Parameter);
                detach = MoviePilotPosterTransition.Observe(frame, receipts.Add);
            }
            frame.Navigating += Navigating;
            _root.Children.Add(shell);
            try
            {
                ResizeProbeClient(1280, 850);
                HomeMotion.ApplyPreference(level, HomeMotion.GpuPreferenceEnabled);
                connected = ConnectedPosterContinuity.RequireAnimationEnabled(level == UiAnimationLevel.Full,
                    hasPoster, HomeMotion.ConnectedAnimationsEnabled);
                if (homeEntry)
                {
                    Require(frame.Navigate(typeof(HomePage), new HomeRequest(fixture.Services, [], window, Open),
                        new SuppressNavigationTransitionInfo()), "主页订阅正式入口无法导航");
                    var home = (HomePage)frame.Content;
                    sourcePage = home;
                    await UntilAsync(() => home.IsReady && home.Subscriptions.ViewModel.Movies.Count == 1);
                }
                else
                {
                    Require(frame.Navigate(typeof(MoviePilotSubscriptionsPage),
                        new MoviePilotSubscriptionsRequest(service, HomeLayout.MoviePilotMovies, Open),
                        new SuppressNavigationTransitionInfo()), "订阅库正式入口无法导航");
                    var library = (MoviePilotSubscriptionsPage)frame.Content;
                    sourcePage = library;
                    await LayoutAsync(library);
                    ((IToggleProvider)new ToggleButtonAutomationPeer(Get<ToggleButton>(library, "DetailTabButton"))
                        .GetPattern(PatternInterface.Toggle)).Toggle();
                }
                await UntilAsync(() =>
                {
                    sourcePage.UpdateLayout();
                    poster = Descendants(sourcePage).OfType<MoviePilotSubscriptionPoster>()
                        .FirstOrDefault(value => value.Card?.Subscription.Id == 1
                            && CardDetailTransition.ArrangedSurface(value.ConnectedPosterSurface));
                    return poster?.Card is { } found && (hasPoster && !arriving ? found.Poster is { PixelWidth: > 0 } : found.Poster is null);
                }, attempts: 240);
                card = poster!.Card!;
                var sourceBrush = poster.ConnectedPosterBrush;
                var sourceSurface = poster.ConnectedPosterSurface;
                var button = Get<Button>(poster, "SubscriptionCover");
                await LayoutAsync(sourcePage);
                await UntilAsync(() => ArtworkArrival.CurrentBoard(sourceSurface) is null
                    && HomeMotion.CurrentBoard(sourcePage) is null);
                window.TopMost = true;
                await WaitForDiagnosticsFrameAsync();
                if (!arriving) await SaveProbeScreenAsync(prefix + "-source-screen.png", deferred: imageWrites);
                if (arriving)
                {
                    await UntilAsync(() => !HoverScrollGate.ScrollingRecently()
                        && !Descendants(sourcePage).OfType<FrameworkElement>().Any(element => HomeMotion.CurrentBoard(element) is not null));
                    sourceGate.TrySetResult(true);
                    await UntilAsync(() => card.Poster is { PixelWidth: > 0 }
                        && ArtworkArrival.CurrentBoard(sourceSurface) is not null);
                    // 使用真实图片请求到图的淡入，尚未结束即从生产按钮进入详情。
                    await Task.Delay(30);
                }
                var sourceImage = card.Poster;
                sourceBounds = SubscriptionMarkerBounds(sourceSurface);
                // 刚到图场景已读取一次来源封面，仅计算本次打开详情新增的同址请求。
                server.ImageGate = imageGate;
                server.ImageGateUrl = posterUrl;
                var posterReadsBeforeOpen = Volatile.Read(ref server.GatedPortraitRequestCount);
                if (connected && !arriving)
                {
                    region = captureRegion;
                    var handle = window.Handle;
                    var buffers = homeEntry ? homeBuffers : wallBuffers;
                    clock.Start();
                    // 先开始真实采屏，再调用控件；覆盖离页释放与平台下一帧快照之间的窗口。
                    sampler = MotionScreenSampler.RunAsync(
                        () => CompositionPlaybackProbe.CaptureMotionFrame(handle, Stopwatch.GetTimestamp(), region, buffers),
                        (sample, timing) =>
                        {
                            pixels.Add((timing, sample.Pixels, sample.Bounds, sample.Diagnostic));
                            Interlocked.Increment(ref captured);
                        }, () => clock.Elapsed.TotalMilliseconds, 250, 1, stopping.Token, () => coverageUntil);
                    await UntilAsync(() => Volatile.Read(ref captured) >= 3);
                    invokeAt = clock.Elapsed.TotalMilliseconds;
                }
                arrivalRunningAtClick = ArtworkArrival.CurrentBoard(sourceSurface) is not null;
                if (arriving) Require(arrivalRunningAtClick && sourceSurface.Opacity is >= 0 and < 1,
                    "刚到图场景未在真实淡入过程中点击");
                InvokeSubscriptionButton(button);
                arrivalStoppedByPreparation = ArtworkArrival.CurrentBoard(sourceSurface) is null && sourceSurface.Opacity == 1;
                if (arriving) Require(arrivalStoppedByPreparation, "关联准备未恢复刚到图封面的不透明度");
                sourceRetainedAfterNavigation = ReferenceEquals(poster.Card, card)
                    && (!hasPoster || ReferenceEquals(card.Poster, sourceImage)
                        && ReferenceEquals(sourceBrush?.ImageSource, sourceImage));
                var detail = frame.Content as MoviePilotSubscriptionPage;
                reusedImmediately = detail is not null && sourceImage is not null
                    && ReferenceEquals(detail.MediaViewModel.Poster, sourceImage);
                Require(detail is not null && opened == 1 && prepared == connected && frame.CanGoBack,
                    $"Shell订阅封面入口状态错误：detail={detail is not null}, opened={opened}, prepared={prepared}, connected={connected}, back={frame.CanGoBack}");
                await UntilAsync(() => detail!.MediaViewModel.Detail?.Media.MediaId == "1" && !detail.MediaViewModel.Busy);
                var targetBrush = Get<ImageBrush>(detail!, "DetailPosterBrush");
                Require(transport.DetailReads == 1 && server.Writes.Count == 0, "Shell订阅详情重复读取或产生写入");
                if (connected)
                {
                    Require(sourceRetainedAfterNavigation && reusedImmediately, "正式离页清空了待抓取的源封面或详情没有立即接图");
                    await UntilAsync(() => receipts.Any(value => value.Terminal));
                    Require(receipts.Single(value => value.Terminal) is
                    { Started: true, Completed: true, TimedOut: false, Reason: ConnectedMotionReason.None },
                        "Shell订阅关联动画未正常落定");
                    Require(ReferenceEquals(detail!.MediaViewModel.Poster, sourceImage)
                        && ReferenceEquals(targetBrush.ImageSource, sourceImage) && !imageGate.Task.IsCompleted,
                        "关联海报落定时没有保留来源位图");
                }
                else Require(!prepared && !reusedImmediately && receipts.All(value => !value.Started),
                    "关闭动画或缺图时仍执行关联动画");
                imageGate.TrySetResult(true);
                if (connected) Require(ReferenceEquals(detail!.MediaViewModel.Poster, sourceImage)
                    && ReferenceEquals(targetBrush.ImageSource, sourceImage), "同地址关联海报被重复替换");
                else if (hasPoster) await UntilAsync(() => detail!.MediaViewModel.Poster is { PixelWidth: > 0 } replacement
                    && !ReferenceEquals(replacement, sourceImage) && ReferenceEquals(targetBrush.ImageSource, replacement));
                await WaitForDiagnosticsFrameAsync();
                settledAt = clock.Elapsed.TotalMilliseconds;
                coverageUntil = settledAt;
                targetBounds = SubscriptionMarkerBounds(detail!.ConnectedPosterSurface);
                if (sampler is not null)
                {
                    await sampler;
                    var readings = pixels.Select(sample => ReadSubscriptionMarker(sample.Timing, sample.Frame, region!.Area)).ToArray();
                    var decision = ConnectedPosterContinuity.Evaluate(readings,
                        sourceBounds, targetBounds, invokeAt, settledAt);
                    await WritePerformanceEvidenceAsync(prefix + "-continuity.json", new
                    {
                        decision,
                        invokeAt,
                        settledAt,
                        sourceBounds,
                        targetBounds,
                        region,
                        frames = readings,
                        timings = pixels.Select(sample => sample.Timing),
                        captures = pixels.Select(sample => new { sample.Timing, sample.Bounds, sample.Diagnostic })
                    });
                    RetainFlightImages();
                    Require(decision.Outcome == "passed", $"订阅封面连续实屏验收 {decision.Outcome}: {decision.Reason}");
                }
                if (connected) Require(ReferenceEquals(detail!.MediaViewModel.Poster, sourceImage)
                    && ReferenceEquals(targetBrush.ImageSource, sourceImage), "关联海报落定后没有持续保留来源位图");
                await UntilAsync(() => detail!.ViewModel.IsReady && !detail.ViewModel.Busy);
                Require(detail!.ViewModel.Episodes.Count == 1, "订阅文件统计未加载，无法核对详情双路取图");
                var posterReads = Volatile.Read(ref server.GatedPortraitRequestCount) - posterReadsBeforeOpen;
                Require(posterReads == (hasPoster && !connected ? 1 : 0), $"订阅详情封面额外读取 {posterReads} 次，关联={connected}，有图={hasPoster}");
                await SaveProbeScreenAsync(prefix + "-final-screen.png", deferred: imageWrites);
                evidence.Add(new
                {
                    prefix,
                    homeEntry,
                    level,
                    hasPoster,
                    arriving,
                    arrivalRunningAtClick,
                    arrivalStoppedByPreparation,
                    connected,
                    prepared,
                    sourceRetainedAfterNavigation,
                    reusedImmediately,
                    opened,
                    transport.DetailReads,
                    posterReads,
                    writes = server.Writes.Count,
                    receipts,
                    sampled = pixels.Count
                });
                recorded = true;
            }
            catch (Exception error) { RememberFailure(error); }
            finally
            {
                sourceGate.TrySetResult(true);
                imageGate.TrySetResult(true);
                try { stopping.Cancel(); }
                catch (Exception error) { RememberFailure(error); }
                try { if (sampler is not null) await sampler; }
                catch (Exception error) { RememberFailure(error); }
                finally
                {
                    try { RetainFlightImages(); }
                    catch (Exception error) { RememberFailure(error); }
                    finally
                    {
                        try
                        {
                            if (!recorded) evidence.Add(new { prefix, prepared, sourceRetainedAfterNavigation, reusedImmediately, opened, receipts });
                            detach?.Invoke();
                            frame.Navigating -= Navigating;
                            MoviePilotPosterTransition.Cancel(frame);
                            Call(shell, "ReleaseContent");
                            (sourcePage as IShellContent)?.Release();
                            frame.Content = null;
                            frame.BackStack.Clear();
                            Get<DispatcherTimer>(shell, "_toast").Stop();
                            _root.Children.Remove(shell);
                        }
                        catch (Exception error) { RememberFailure(error); }
                        finally
                        {
                            try { window.TopMost = topMost; }
                            catch (Exception error) { RememberFailure(error); }
                        }
                    }
                }
            }
            if (failures.Count > 0) failures[0].Throw();

            void RetainFlightImages()
            {
                if (flightImagesRetained || sampler is null) return;
                flightImagesRetained = true;
                foreach (var index in Enumerable.Range(0, pixels.Count).Where(index => index % 6 == 0 || index == pixels.Count - 1))
                {
                    var retained = pixels[index].Frame;
                    var path = Path.Combine(_options.Paths.LogDirectory, $"{prefix}-flight-{index:000}-screen.png");
                    imageWrites.Add(() => retained.SaveAsync(path));
                }
            }
        }
    }

    private PosterContinuityBounds SubscriptionMarkerBounds(FrameworkElement surface)
    {
        var bounds = surface.TransformToVisual(_root).TransformBounds(new(0, 0, surface.ActualWidth, surface.ActualHeight));
        return ConnectedPosterContinuity.ProjectMarker(bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            surface.XamlRoot.RasterizationScale);
    }

    private static PosterContinuityFrame ReadSubscriptionMarker(MotionCaptureTiming timing, CompositionPlaybackProbe.ResizeScreenFrame frame, MotionMarkerRegion region, int minimumRed = 170)
    {
        var valid = frame.Stable && frame.Width > 0 && frame.Height > 0
            && frame.Bytes.LongLength == (long)frame.Width * frame.Height * 4;
        var left = frame.Width;
        var top = frame.Height;
        var right = -1;
        var bottom = -1;
        var count = 0;
        for (var y = 0; valid && y < frame.Height; y++)
            for (var x = 0; x < frame.Width; x++)
            {
                var offset = (y * frame.Width + x) * 4;
                if (frame.Bytes[offset + 2] < minimumRed || frame.Bytes[offset + 1] > 65 || frame.Bytes[offset] > 65) continue;
                count++;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
            }
        return new(timing.StartMs, timing.EndMs, left + region.Left, top + region.Top, right + region.Left, bottom + region.Top, count, valid);
    }
}
