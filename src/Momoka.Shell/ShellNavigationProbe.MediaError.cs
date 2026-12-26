using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotMediaErrorAsync()
    {
        var app = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_window!.Handle));
        var originalBounds = new Windows.Graphics.RectInt32(app.Position.X, app.Position.Y, app.Size.Width, app.Size.Height);
        using var server = new SubscriptionProbeServer { DetailFailure = "missing" };
        var (_, service) = SubscriptionService(server);
        var subscription = (await service.SubscriptionsAsync(CancellationToken.None)).First(item => item.IsSeries);
        using var fixture = CreateFixture();
        var detailGate = Pending<bool>();
        server.DetailGate = detailGate;
        var preference = HomeMotion.PreferenceEnabled;
        var page = new MoviePilotSubscriptionPage();
        var error = Get<ScrollViewer>(page, "DetailErrorState");
        var copy = Get<StackPanel>(page, "DetailErrorCopy");
        var retry = Get<Button>(page, "RetryMediaDetail");
        var hold = true;
        void HoldFrame(object? sender, object args)
        {
            if (hold && error.Visibility == Visibility.Visible) HomeMotion.CurrentBoard(copy)?.Pause();
        }
        // 首帧在滚动模板完成加载后才存在，属性通知的先后不能用作时钟已经开始的证据。
        CompositionTarget.Rendering += HoldFrame;
        _root.Children.Add(page);
        try
        {
            page.Attach(new(service, subscription, Launcher: fixture.Launcher));
            var vm = page.MediaViewModel;
            await UntilAsync(() => vm.InitialLoading);
            await LayoutAsync(page);
            var animated = HomeMotion.AnimationsEnabled;
            detailGate.TrySetResult(true);
            await UntilAsync(() => vm.IsReady && page.ViewModel.IsReady);
            server.DetailGate = null;
            await LayoutAsync(page);
            Require(vm.DetailError == "未识别到媒体信息。" && vm.Detail is null, "缺失身份未显示未识别状态");
            var content = Get<Grid>(page, "DetailContent");
            Require(content.Visibility == Visibility.Collapsed && error.Visibility == Visibility.Visible, "半成品媒体与错误页同时显示");
            Require(Get<ProgressBar>(page, "DetailLoadingProgress").Visibility == Visibility.Collapsed
                && !Get<Shimmer>(page, "DetailPosterShimmer").IsActive, "错误页背后仍在运行动画");
            var anchor = Bounds(retry, _root);
            if (animated)
            {
                var board = HomeMotion.CurrentBoard(copy) ?? throw new InvalidOperationException("错误页图文没有入场");
                var duration = board.Children[0].Duration.TimeSpan.TotalMilliseconds;
                double lastOpacity = 0, lastY = double.PositiveInfinity;
                try
                {
                    foreach (var (phase, time) in new[] { ("start", 0d), ("middle", duration * .32), ("end", duration) })
                    {
                        board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(time));
                        await WaitForDiagnosticsFrameAsync();
                        await WaitForDiagnosticsFrameAsync();
                        var y = (copy.RenderTransform as TranslateTransform)?.Y ?? 0;
                        VerifyRetry(phase, time, y);
                        Require(copy.Opacity > lastOpacity && copy.Opacity >= .6, "错误说明闪回或被过度淡化");
                        Require(phase switch
                        {
                            "start" => Math.Abs(y - 8) < .01,
                            "middle" => y > 0 && y < lastY,
                            _ => Math.Abs(y) < .01
                        }, "错误图文没有从 8 DIP 连续回到原位");
                        lastOpacity = copy.Opacity;
                        lastY = y;
                        await SaveProbeScreenAsync($"mp-media-error-motion-{phase}-screen.png");
                    }
                }
                finally
                {
                    // 结束取帧后先放开渲染回调，避免下一帧再次暂停同一时钟。
                    hold = false;
                    if (HomeMotion.CurrentBoard(copy) == board) board.Resume();
                }
                await UntilAsync(() => HomeMotion.CurrentBoard(copy) is null);
                Require(lastOpacity > .999 && Math.Abs(lastY) < .01, "错误说明没有到达终帧");
            }
            VerifyRetry("settled", 0, (copy.RenderTransform as TranslateTransform)?.Y ?? 0);
            var scale = _root.XamlRoot?.RasterizationScale ?? 1;
            foreach (var theme in UiThemes.All)
            {
                ThemeHost.Apply(theme.Id);
                await LayoutAtWindowSizeAsync(page, (int)Math.Round(1040 * scale), (int)Math.Round(760 * scale));
                await SaveProbeScreenAsync($"mp-media-unrecognized-{theme.Id}-1040-screen.png");
            }
            await LayoutAtWindowSizeAsync(page, (int)Math.Round(520 * scale), (int)Math.Round(760 * scale));
            await SaveProbeScreenAsync("mp-media-unrecognized-520-screen.png");
            server.DetailFailure = "";
            InvokeSubscriptionButton(retry);
            await UntilAsync(() => vm.IsReady && vm.Detail is not null);
            await LayoutAsync(page);
            Require(content.Visibility == Visibility.Visible && error.Visibility == Visibility.Collapsed, "重试成功后没有恢复媒体详情");
            hold = true;
            server.DetailFailure = "mismatch";
            await vm.ReloadAsync();
            Require(vm.Detail is null && vm.DetailError.Contains("身份不匹配", StringComparison.Ordinal), "显式身份冲突被当作缺失或正常媒体");
            await LayoutAsync(page);
            anchor = Bounds(retry, _root);
            if (animated)
            {
                var interrupted = HomeMotion.CurrentBoard(copy) ?? throw new InvalidOperationException("再次失败没有呈现说明");
                interrupted.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(48));
                await WaitForDiagnosticsFrameAsync();
                Require(copy.Opacity is > .6 and < 1, "未在错误图文动画中触发重试");
            }
            VerifyRetry("retry", 48, (copy.RenderTransform as TranslateTransform)?.Y ?? 0);
            hold = false;
            server.DetailFailure = "";
            InvokeSubscriptionButton(retry);
            await UntilAsync(() => vm.IsReady && vm.Detail is not null && !page.ViewModel.Busy);
            Require(error.Visibility == Visibility.Collapsed && HomeMotion.CurrentBoard(copy) is null && copy.Opacity == 1
                && copy.RenderTransform is not TranslateTransform { Y: not 0 }, "重试后旧错误时钟未复位");
            HomeMotion.ApplyPreference(false);
            server.DetailFailure = "network";
            await vm.ReloadAsync();
            await LayoutAsync(page);
            Require(error.Visibility == Visibility.Visible && HomeMotion.CurrentBoard(copy) is null && copy.Opacity == 1
                && retry.IsEnabled, "关闭动效后错误信息或重试不可用");
            Require(vm.DetailError.Length > 0 && vm.DetailError != "未识别到媒体信息。", "网络错误被误报成未识别");
            server.DetailFailure = "";
            await vm.ReloadAsync();
            Require(vm.Detail is not null && vm.DetailError.Length == 0, "连接失败后重试不能恢复");
            server.FailSubscriptionRead = true;
            await vm.ReloadAsync();
            Require(vm.Detail is not null && vm.DetailError.Length == 0 && vm.NoticeOpen && !vm.CanInteract
                && vm.SubscribeLabel == "订阅状态未知", "附属读取失败不应丢失已验证媒体或伪造未订阅");
            Require(server.Writes.Count == 0 && fixture.Actions.Plays == 0, "错误页重试不应修改订阅或播放");

            void VerifyRetry(string phase, double time, double y)
            {
                var box = Bounds(retry, _root);
                var point = new Windows.Foundation.Point(box.X + box.Width / 2, box.Y + box.Height / 2);
                var hit = VisualTreeHelper.FindElementsInHostCoordinates(point, _root).Contains(retry);
                File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "mp-media-error-motion.txt"),
                    $"{phase} {time:F2}ms opacity={copy.Opacity:F4} y={y:F3} retry={box} hit={hit}\n");
                Require(box.Equals(anchor) && box.Width > 0 && box.Height > 0 && hit && retry.IsEnabled && retry.Opacity == 1,
                    "错误图文动画改变了重试按钮位置或命中");
            }
        }
        finally
        {
            detailGate.TrySetResult(true);
            CompositionTarget.Rendering -= HoldFrame;
            HomeMotion.ApplyPreference(preference);
            page.Release(); _root.Children.Remove(page);
            app.MoveAndResize(originalBounds);
            ThemeHost.Apply(_options.Theme ?? "midnight");
        }
    }
}
