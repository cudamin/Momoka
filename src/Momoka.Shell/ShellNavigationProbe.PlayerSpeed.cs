using System.Globalization;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 自动分区仅用 UIA，鼠标手势留给检查台。两条路径均由真实控件向同一个匿名播放句柄发命令。
    private async Task PlayerSpeedAsync(bool inspect)
    {
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var settings = fixture.Settings;
        settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        settings.Danmaku.Enabled = false;
        var paths = CreateProbePaths("player-speed");
        using var client = new DandanPlayClient(settings, paths.Root, new RejectNetwork());
        var shaders = new ShaderGroupResolver(settings.Shaders);
        var playback = new PlaybackService(fixture.Session, settings, () => throw new InvalidOperationException("倍速检查禁止真实播放"),
            new PlaybackPlanner(settings, shaders), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client)
        { Title = "播放倍速与章节 · 离线验证" };
        var handle = AttachControlHandle(fixture, playback);
        var page = new PlayerPage();
        page.Attach(vm, new ShellPage(), _window!);
        _root.Children.Add(page);
        var trace = new List<string>();
        try
        {
            var image = new BitmapImage();
            using (var stream = new MemoryStream(await FixtureImageAsync(640, 360)).AsRandomAccessStream()) await image.SetSourceAsync(stream);
            Get<Grid>(page, "VideoHost").Background = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
            var strip = Get<Grid>(page, "SpeedStrip");
            var slider = Get<Slider>(page, "InlineSpeedSlider");
            var label = strip.Children.OfType<TextBlock>().Single();
            var previous = Get<Button>(page, "PreviousChapterButton");
            var next = Get<Button>(page, "NextChapterButton");
            SkipChapter[] chapters = [new(0, "序章"), new(200, "第一章"), new(600, "第二章"), new(900, "尾声")];
            var status = handle.Status with { Chapters = chapters, Position = 201 };
            Call(vm, "ApplyStatus", status);
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAtClientSizeAsync(page, 1100, 640);
            slider.ValueChanged += (_, e) => trace.Add($"slider={e.NewValue:0.##}");
            if (inspect)
            {
                strip.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
                    trace.Add($"wheel={e.GetCurrentPoint(strip).Properties.MouseWheelDelta}")), true);
                strip.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
                    trace.Add($"pressed={e.GetCurrentPoint(strip).Properties.PointerUpdateKind}")), true);
                strip.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
                    trace.Add($"released={e.GetCurrentPoint(strip).Properties.PointerUpdateKind}")), true);
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var close = new Button { Content = "返回检查台", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetAutomationId(close, "InspectPlayerSpeedDone");
                close.Click += (_, _) => done.TrySetResult();
                _root.Children.Add(close);
                try { await done.Task.WaitAsync(TimeSpan.FromMinutes(12)); }
                finally { _root.Children.Remove(close); }
                return;
            }

            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(slider) ?? new SliderAutomationPeer(slider);
            var range = (IRangeValueProvider)peer.GetPattern(PatternInterface.RangeValue);
            Require(strip.ActualWidth > 0 && !range.IsReadOnly && !string.IsNullOrWhiteSpace(peer.GetName())
                && Math.Abs(range.Minimum - 0.1) < 1e-6 && range.Maximum == 20 && Math.Abs(range.SmallChange - 0.1) < 1e-6,
                $"倍速尺宽度 {strip.ActualWidth}，只读 {range.IsReadOnly}，名称 {peer.GetName()}，范围 {range.Minimum}～{range.Maximum}，步距 {range.SmallChange}");
            var timeline = Get<Grid>(page, "TimelineMaterial");
            bool SameBackground(Brush brush) => brush is SolidColorBrush speed && timeline.Background is SolidColorBrush track
                && speed.Color == track.Color && speed.Opacity == track.Opacity;
            Require(SameBackground(strip.Background), "倍速尺底色或透明度与时间轴不一致");
            var background = (SolidColorBrush)strip.Background;
            Require(!SameBackground(new SolidColorBrush(background.Color) { Opacity = background.Opacity / 2 }), "倍速尺检查未拒绝二次叠加透明度");
            trace.Add($"speed={background.Color} timeline={((SolidColorBrush)timeline.Background).Color} opacity={background.Opacity}");
            var surface = Get<Canvas>(page, "SpeedNotches");
            Require(surface.IsHitTestVisible && surface.Background is not null && surface.ActualWidth == strip.ActualWidth
                && surface.ActualHeight == strip.ActualHeight && strip.Children.IndexOf(surface) > strip.Children.IndexOf(slider),
                "尺面没有完整覆盖原生滑杆，按下会跳到绝对倍速");
            var ticks = surface.Children.OfType<Border>().OrderBy(Canvas.GetLeft).ToArray();
            Require(ticks.Length == 11 && ticks.All(tick => tick.ActualHeight > 0)
                && ticks[5].Height > ticks[0].Height && ticks[0].Height > ticks[1].Height
                && ticks[5].Opacity > ticks[0].Opacity, "1× 的整倍、半倍、普通刻度高度或边缘淡化不正确");
            await SaveProbeScreenAsync("player-speed-normal-screen.png");
            CheckCenter(chapters.Length);
            var volume = vm.Volume;
            foreach (var value in new[] { 1.5, 0.9, 1.0 })
            {
                range.SetValue(value);
                await LayoutAsync(page);
                var expected = value.ToString("0.0", CultureInfo.InvariantCulture) + "×";
                trace.Add($"label={label.Text} speed={handle.Numbers.GetValueOrDefault("speed")} volume={vm.Volume}");
                Require(Math.Abs(handle.Numbers.GetValueOrDefault("speed") - value) < 0.001 && label.Text == expected
                    && vm.Volume == volume && !handle.Numbers.ContainsKey("volume") && handle.Commands.Count == 0,
                    $"调到 {expected} 时倍速未送达、读数不符或误发其他命令");
                if (value == 1.5)
                {
                    Require(ticks[0].Height > ticks[5].Height && ticks[5].Height > ticks[1].Height, "调到 1.5× 时整倍刻度未移到两端");
                    await SaveProbeScreenAsync("player-speed-faster-screen.png");
                }
            }

            await JumpAsync(next, 600);
            await JumpAsync(previous, 200);
            foreach (var count in new[] { 1, 0, 2 })
            {
                Call(vm, "ApplyStatus", status with { Chapters = chapters[..count] });
                await LayoutAsync(page);
                var expected = count < 2 ? Visibility.Collapsed : Visibility.Visible;
                Require(previous.Visibility == expected && next.Visibility == expected && strip.Visibility == Visibility.Visible,
                    $"{count} 个章节时上下章按钮或倍速尺显隐错误");
                trace.Add($"chapters={count} previous={previous.Visibility} next={next.Visibility}");
                if (count == 0) await SaveProbeScreenAsync("player-speed-no-chapters-screen.png");
                CheckCenter(count);
            }
            Require(fixture.Actions.Plays == 0 && handle.Commands.Count == 2, "倍速或章节操作误发播放或其他命令");
            Call(playback, "Subscribe", Get<object>(playback, "_active"));
            await CheckStatsButtonAsync(page, handle);

            void CheckCenter(int chapterCount)
            {
                var center = strip.TransformToVisual(page).TransformPoint(default).X + strip.ActualWidth / 2;
                trace.Add($"chapters={chapterCount} speedCenter={center:0.##} pageCenter={page.ActualWidth / 2:0.##}");
                Require(Math.Abs(center - page.ActualWidth / 2) <= 1, $"倍速尺偏离播放页中心：{trace[^1]}");
            }

            async Task JumpAsync(Button button, int seconds)
            {
                var before = handle.Commands.Count;
                Require(button.Visibility == Visibility.Visible && button.IsEnabled && button.ActualWidth > 0,
                    "跳章按钮不可用：" + button.Name);
                new ButtonAutomationPeer(button).Invoke();
                await UntilAsync(() => handle.Commands.Count > before);
                Require(handle.Commands.Count == before + 1 && handle.Commands[^1] == $"seek|{seconds / 10}|absolute-percent+exact"
                    && Math.Abs(Get<Slider>(page, "SeekSlider").Value - seconds) < 0.01, "跳章位置或时间轴读数错误：" + button.Name);
                status = status with { Position = seconds };
                Call(vm, "ApplyStatus", status);
            }
        }
        finally
        {
            Field(playback, "_active", null);
            Field(playback, "_current", null);
            page.Detach();
            page.Shutdown();
            _root.Children.Remove(page);
            await vm.ShutdownAsync();
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "player-speed.txt"), trace.Concat(handle.Commands));
        }
    }

    private async Task CheckStatsButtonAsync(PlayerPage page, ShortcutProbeHandle handle)
    {
        var button = Get<Button>(page, "TransportStatsButton");
        var glyph = Descendants(button).OfType<FontIcon>().Single();
        Require(button.IsEnabled && button.Visibility == Visibility.Visible && button.ActualWidth > 0, "统计按钮不可用");
        Check(false);
        foreach (var step in new[] { "playback", "shaders", "closed" })
        {
            var before = handle.Commands.Count;
            InvokeButton(button);
            await UntilAsync(() => handle.Commands.Count > before);
            Require(handle.Commands.Count == before + 1 && handle.Commands[before] == "script-binding|stats/cycle-stats",
                "统计按钮未发出一次切页命令");
            Check(step != "playback");
            if (step != "shaders") handle.Receive(MpvStats.Visible, step == "closed" ? "no" : "yes");
            await LayoutAsync(page);
            Check(step != "closed");
            await SaveProbeScreenAsync($"player-stats-{step}-screen.png");
        }

        void Check(bool active)
        {
            Require(ReferenceEquals(button.Background, page.Resources["PlayerStripHoverBrush"]) == active
                && ReferenceEquals(glyph.Foreground, page.Resources[active ? "PlayerStripHoverInkBrush" : "PlayerInkBrush"]),
                $"统计按钮移开指针后高亮与图标色不符，期望开启={active}");
        }
    }
}
