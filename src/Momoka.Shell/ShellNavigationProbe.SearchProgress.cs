using System.Net;
using System.Text;
using System.Threading.Channels;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotSearchProgressAsync()
    {
        var app = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_window!.Handle));
        var originalBounds = new Windows.Graphics.RectInt32(app.Position.X, app.Position.Y, app.Size.Width, app.Size.Height);
        var server = new SearchProgressServer();
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true;
        var service = await ConnectMoviePilotAsync(fixture);
        var view = new MoviePilotVersionsView();
        _root.Children.Add(view);
        var restoreTheme = ThemeHost.Capture();
        Task? search = null;
        using var preference = new ProbeMotionScope();
        try
        {
            view.Margin = new Thickness(0, HomePage.ChromeHeight, 0, 0);
            view.Attach(service, fixture.Launcher);
            await LayoutAtClientSizeAsync(view, 780, 560);
            await CheckProgressEntryAsync(view, server, "query");
            HomeMotion.ApplyPreference(false);
            await CheckProgressEntryAsync(view, server, "static");
            preference.Restore();
            // 搜索页嵌入时共用外部输入框。保留这一路的完整主题、宽窄窗口和终止检查。
            view.Release();
            _root.Children.Remove(view);
            view = new MoviePilotVersionsView();
            _root.Children.Add(view);
            view.Attach(service, fixture.Launcher, sharedInput: true);
            var previous = server.Stream;
            search = view.SearchAsync("罗小黑战记");
            await UntilAsync(() => server.Stream is not null && server.Stream != previous && view.ViewModel.SearchProgress.IsActive);
            await LayoutAsync(view);
            var card = Get<MoviePilotSearchProgressView>(view, "SearchProgress");
            var ring = Get<ProgressRing>(card, "SearchRing");
            var bar = Get<ProgressBar>(card, "SearchBar");
            Require(ring.IsActive && ring.IsIndeterminate && bar.IsIndeterminate, "服务端进度到达前应显示不确定动画");
            server.Stream!.Send("{\"type\":\"progress\",\"value\":54,\"text\":\"已完成 9 / 15 个搜索来源\"}");
            await UntilAsync(() => view.ViewModel.SearchProgress.Value == 54);
            await LayoutAsync(view);
            Require(!ring.IsIndeterminate && ring.Value == 54 && bar.Value == 54, "真实环形和横向进度没有同步服务端数值");
            Require(Get<TextBlock>(card, "ProgressPercent").Text == "54%"
                && Get<TextBlock>(card, "ProgressStatus").Text.Contains("9 / 15", StringComparison.Ordinal), "进度文案未更新");
            var scale = _root.XamlRoot?.RasterizationScale ?? 1;
            foreach (var theme in UiThemes.All)
            {
                ThemeHost.Apply(theme.Id);
                await LayoutAtWindowSizeAsync(view, (int)Math.Round(1040 * scale), (int)Math.Round(760 * scale));
                await SaveProbeScreenAsync($"mp-search-progress-{theme.Id}-1040-screen.png");
            }
            await LayoutAtWindowSizeAsync(view, (int)Math.Round(520 * scale), (int)Math.Round(760 * scale));
            var width = view.ActualWidth;
            var percent = Get<TextBlock>(card, "ProgressPercent");
            var edge = percent.TransformToVisual(view).TransformPoint(default).X + percent.ActualWidth;
            Require(edge <= width && edge > 0, "窄窗百分比超出卡片边界");
            await SaveProbeScreenAsync("mp-search-progress-520-screen.png");
            // A known bad geometry must be rejected by the same boundary check.
            Require(!(edge + width <= width), "进度边界守卫未拒绝越界读数");
            server.Stream.Send("{\"type\":\"done\",\"value\":100,\"text\":\"搜索完成\",\"items\":[],\"total_items\":0}");
            server.Stream.Complete();
            await search;
            await LayoutAsync(view);
            Require(!view.ViewModel.SearchProgress.IsActive && !ring.IsActive && view.ViewModel.ShowEmptyNotice,
                "完成后应停止动画并切到空结果状态");
            Require(fixture.Actions.Plays == 0 && server.Writes == 0, "搜索进度不应写服务器或播放");
        }
        finally
        {
            preference.Restore();
            try
            {
                view.Release();
                server.Stream?.Complete();
                if (search is not null) await search;
            }
            finally
            {
                restoreTheme();
                _root.Children.Remove(view);
                app.MoveAndResize(originalBounds);
            }
        }
    }

    private async Task CheckProgressEntryAsync(MoviePilotVersionsView view, SearchProgressServer server, string mode)
    {
        var progress = Get<MoviePilotSearchProgressView>(view, "SearchProgress");
        var card = Get<Border>(progress, "ProgressCard");
        var ring = Get<ProgressRing>(progress, "SearchRing");
        var bar = Get<ProgressBar>(progress, "SearchBar");
        var input = Get<AutoSuggestBox>(view, "SearchInput");
        var query = Descendants(input).OfType<Button>().Single(button => button.Name == "QueryButton");
        input.Text = "离线示例 " + mode;
        Require(query.Focus(FocusState.Keyboard), "真实搜索按钮无法获得键盘焦点");
        await WaitForDiagnosticsFrameAsync();
        var anchor = Bounds(query, _root);
        var previous = server.Stream;
        var animated = HomeMotion.AnimationsEnabled;
        Invoke(query);
        var board = VisibilityReveal.CurrentBoard(card);
        board?.Pause();
        try
        {
            await UntilAsync(() => server.Stream is not null && server.Stream != previous && view.ViewModel.SearchProgress.IsActive);
            await WaitForDiagnosticsFrameAsync();
            Require((board is not null) == animated && ring.IsActive && ring.IsIndeterminate, "搜索未按动画偏好显示进度卡");
            var stillRing = ProgressMotion.GetStillTemplate(ring);
            var stillBar = ProgressMotion.GetStillTemplate(bar);
            Require(stillRing is not null && stillBar is not null && bar.IsIndeterminate, "未加载减动效等待样式");
            bool UsingStill(bool value) => ReferenceEquals(ring.Template, stillRing) == value
                && ProgressBarMatches(bar, value) && ring.Template is not null;
            Require(UsingStill(!animated), "等待控件未响应动画开关");
            await CaptureAsync("start");
            if (!animated)
            {
                var geometry = (Bounds(ring, _root), Bounds(bar, _root), Bounds(card, _root));
                await SaveProbeScreenAsync($"mp-progress-{mode}-held-screen.png");
                foreach (var enabled in new[] { true, false })
                {
                    HomeMotion.ApplyPreference(enabled);
                    await LayoutAsync(view);
                    Require(UsingStill(!HomeMotion.AnimationsEnabled) && ring.IsActive && bar.IsIndeterminate
                        && ring.IsIndeterminate && geometry == (Bounds(ring, _root), Bounds(bar, _root), Bounds(card, _root))
                        && Bounds(query, _root) == anchor && query.FocusState == FocusState.Keyboard,
                        "等待中开关动画改变了进度、布局或焦点");
                    if (HomeMotion.AnimationsEnabled) RequireNativeProgressBar(bar, "search-resumed", waiting: true);
                }
            }
            server.Stream!.Send("{\"type\":\"progress\",\"value\":54,\"text\":\"已完成 9 / 15 个搜索来源\"}");
            await UntilAsync(() => view.ViewModel.SearchProgress.Value == 54 && ring.Value == 54);
            Require(UsingStill(false) && !ring.IsIndeterminate && !bar.IsIndeterminate && bar.Value == 54,
                "真实百分比到达后未恢复原生进度模板");
            Require(ReferenceEquals(board, VisibilityReveal.CurrentBoard(card)), "进度更新重启了入场");
            if (board is not null)
            {
                board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(60));
                await WaitForDiagnosticsFrameAsync();
                await WaitForDiagnosticsFrameAsync();
                await CaptureAsync("middle");
                HomeMotion.ApplyPreference(false);
            }
            Require(VisibilityReveal.CurrentBoard(card) is null, "关动画未释放进度卡时钟");
            await CaptureAsync("end");
            RequireNativeProgressBar(bar, $"{mode}-end", waiting: false);
            server.Stream.Send("{\"type\":\"done\",\"value\":100,\"text\":\"搜索完成\",\"items\":[],\"total_items\":0}");
            server.Stream.Complete();
            await UntilAsync(() => !view.ViewModel.SearchProgress.IsActive && !view.ViewModel.Busy && view.ViewModel.ShowEmptyNotice);
            await LayoutAsync(view);
            Require(!ring.IsActive && card.Visibility == Visibility.Collapsed && VisibilityReveal.CurrentBoard(card) is null,
                "搜索完成后没有释放进度反馈");
        }
        finally { VisibilityReveal.CurrentBoard(card)?.Resume(); }

        async Task CaptureAsync(string phase)
        {
            var y = (card.RenderTransform as TranslateTransform)?.Y ?? 0;
            var opacity = card.Opacity;
            var correct = (animated, phase) switch
            {
                (true, "start") => Math.Abs(opacity - .66) < .01 && Math.Abs(y - 8) < .01,
                (true, "middle") => opacity is > .66 and < 1 && y is > 0 and < 8,
                _ => opacity == 1 && y == 0
            };
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "mp-progress-motion.txt"),
                $"{mode} {phase} y={y:F3} opacity={opacity:F4} value={ring.Value} focus={query.FocusState}\n");
            Require(correct && card.ActualWidth > 0 && card.ActualHeight > 0 && card.Visibility == Visibility.Visible
                && query.FocusState == FocusState.Keyboard && Bounds(query, _root) == anchor, "进度卡跳帧或改变了输入焦点和按钮位置");
            await SaveProbeScreenAsync($"mp-progress-{mode}-{phase}-screen.png");
        }
    }

    private void RequireNativeProgressBar(ProgressBar bar, string stage, bool waiting)
    {
        var parts = Descendants(bar).OfType<FrameworkElement>().ToArray();
        var border = parts.OfType<Border>().SingleOrDefault(p => p.Name == "ProgressBarRoot");
        var applied = (border?.Child as Border)?.Clip as RectangleGeometry;
        var clip = applied?.Rect ?? default;
        var track = Part("ProgressBarTrack");
        var first = Part(waiting ? "IndeterminateProgressBarIndicator" : "DeterminateProgressBarIndicator");
        var second = Part("IndeterminateProgressBarIndicator2");
        var settings = bar.TemplateSettings;
        var details = $"{stage} bar={bar.ActualWidth:F2}x{bar.ActualHeight:F2} clip={clip.X:F2},{clip.Y:F2},{clip.Width:F2},{clip.Height:F2} "
            + $"track={track?.ActualWidth:F2} first={first?.ActualWidth:F2} second={second?.ActualWidth:F2} "
            + $"travel={settings.ContainerAnimationStartPosition:F2}..{settings.ContainerAnimationEndPosition:F2} "
            + $"{settings.Container2AnimationStartPosition:F2}..{settings.Container2AnimationEndPosition:F2}";
        File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "mp-progress-geometry.txt"), details + "\n");
        var indicatorReady = waiting
            ? Matches(first, .4) && Matches(second, .6)
                && Fits(-settings.ContainerAnimationStartPosition, bar.ActualWidth * .4)
                && Fits(settings.ContainerAnimationEndPosition, bar.ActualWidth * 1.2)
                && Fits(-settings.Container2AnimationStartPosition, bar.ActualWidth * .9)
                && Fits(settings.Container2AnimationEndPosition, bar.ActualWidth * .996)
            : bar.Value == 54 && Matches(first, .54) && first!.Opacity > .99;
        Require(bar.IsIndeterminate == waiting && bar.Visibility == Visibility.Visible && bar.Opacity > .99
            && applied is not null && ReferenceEquals(applied, settings.ClipRect)
            && Math.Abs(clip.X) < 1 && Math.Abs(clip.Y) < 1
            && Fits(clip.Width, bar.ActualWidth) && Fits(clip.Height, bar.ActualHeight)
            && Matches(track, 1) && indicatorReady,
            "原生进度条裁切、指示宽度或动画范围不正确，" + details);
        Require(!Fits(0, bar.ActualWidth) && !Fits(bar.ActualWidth * .4, bar.ActualWidth * .54),
            "进度条尺寸守卫未拒绝空裁切或错误宽度");

        FrameworkElement? Part(string name) => parts.SingleOrDefault(p => p.Name == name);
        bool Matches(FrameworkElement? part, double ratio) => part is { Visibility: Visibility.Visible, ActualHeight: > 0 }
            && Fits(part.ActualWidth, bar.ActualWidth * ratio);
        static bool Fits(double actual, double expected) => actual > 0 && expected > 0 && Math.Abs(actual - expected) <= 1;
    }

    private sealed class SearchProgressServer : HttpMessageHandler
    {
        internal ProgressEventStream? Stream { get; private set; }
        internal int Writes { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.RequestUri!.Host == "moviepilot.invalid", "进度探针拒绝真实服务器");
            var path = request.RequestUri.AbsolutePath;
            if (path.EndsWith("login/access-token", StringComparison.Ordinal))
                return Task.FromResult(Json(new { access_token = "fixture" }));
            if (request.Method != HttpMethod.Get) Writes++;
            if (path.EndsWith("/dashboard/system", StringComparison.Ordinal)) return Task.FromResult(Json(new { }));
            if (path.EndsWith("/mediaserver/clients", StringComparison.Ordinal) || path.EndsWith("/download/clients", StringComparison.Ordinal))
                return Task.FromResult(Json(Array.Empty<object>()));
            if (path.EndsWith("/search/title/stream", StringComparison.Ordinal))
            {
                Stream = new ProgressEventStream();
                var content = new StreamContent(Stream);
                content.Headers.ContentType = new("text/event-stream");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class ProgressEventStream : Stream
    {
        private readonly Channel<byte[]> _messages = Channel.CreateUnbounded<byte[]>();
        private byte[]? _current;
        private int _offset;
        internal void Send(string json) => _messages.Writer.TryWrite(Encoding.UTF8.GetBytes("data: " + json + "\n\n"));
        internal void Complete() => _messages.Writer.TryComplete();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_current is null || _offset == _current.Length)
            {
                if (!await _messages.Reader.WaitToReadAsync(cancellationToken)) return 0;
                if (!_messages.Reader.TryRead(out _current)) continue;
                _offset = 0;
            }
            var count = Math.Min(buffer.Length, _current.Length - _offset);
            _current.AsMemory(_offset, count).CopyTo(buffer);
            _offset += count;
            return count;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
