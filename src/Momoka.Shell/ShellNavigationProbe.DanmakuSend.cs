using System.Net;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Foundation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private Task DanmakuSendAsync() => RunDanmakuSendAsync(null, 0, 0, 0, []);

    // 独立用例。即使设置浮层检查失败，仍须验证真正的发送按钮和回复期间的布局。
    private async Task DanmakuInputContrastAsync()
    {
        var restore = ThemeHost.Capture();
        var language = Localization.UiText.Language;
        var failures = new List<string>();
        var log = Path.Combine(_options.Paths.LogDirectory, "danmaku-input-scenes.jsonl");
        File.WriteAllText(log, "");
        try
        {
            foreach (var (locale, mode, size, width, shade) in new[]
            {
                (UiLanguages.Chinese, UiThemes.ModeDark, 14, 760, 25),
                (UiLanguages.Chinese, UiThemes.ModeLight, 14, 360, 245),
                (UiLanguages.English, UiThemes.ModeLight, 20, 360, 245),
                (UiLanguages.English, UiThemes.ModeDark, 20, 760, 25)
            })
            {
                Localization.UiLanguage.Initialize(locale);
                ThemeHost.Apply(new UiSettings
                {
                    AppearanceMode = mode,
                    Appearance = new() { Shared = new UiAppearanceProfile { FontSize = size } }
                });
                await RunDanmakuSendAsync($"{locale}-{mode}-{size}-{width}", width, (byte)shade, size, failures);
            }
            Require(failures.Count == 0, $"弹幕发送画面有 {failures.Count} 处错误，详见 danmaku-input-scenes.jsonl。{failures.FirstOrDefault()}");
        }
        finally
        {
            Localization.UiLanguage.Initialize(language);
            restore();
        }
    }

    private async Task InspectDanmakuInputAsync()
    {
        var window = _window!;
        Require(_options.ProbeShell && _options.AnonymousProbe && _options.InspectShell
            && _options.Screen == ScreenPlacement.Primary && !DualScreenProbe.IsPaired && !DualScreenProbe.IsSecondary
            && Interop.Native.GetForegroundWindow() == window.Handle, "弹幕键鼠只允许独立匿名主屏前台检查台");
        Require(Interop.Native.GetWindowRect(window.Handle, out var original), "无法记录原窗口");
        var restore = ThemeHost.Capture();
        var language = Localization.UiText.Language;
        var failures = new List<string>();
        var lost = false;
        void Changed(bool active) { if (!active) lost = true; }
        bool Active() => !lost && Interop.Native.GetForegroundWindow() == window.Handle;
        window.FocusChanged += Changed;
        try
        {
            Localization.UiLanguage.Initialize(UiLanguages.English);
            ThemeHost.Apply(new UiSettings
            {
                AppearanceMode = UiThemes.ModeLight,
                Appearance = new() { Shared = new UiAppearanceProfile { FontSize = 20 } }
            });
            await RunDanmakuSendAsync("en-US-light-20-360-manual", 360, 245, 20, failures, Active);
            Require(Active() && failures.Count == 0, $"弹幕键鼠失去前台或场景准备失败，{failures.FirstOrDefault()}");
        }
        finally
        {
            window.FocusChanged -= Changed;
            Localization.UiLanguage.Initialize(language);
            restore();
            Require(Interop.Native.SetWindowPos(window.Handle, IntPtr.Zero, original.Left, original.Top,
                original.Width, original.Height, Interop.Native.SwpNoZOrder | Interop.Native.SwpNoActivate), "弹幕键鼠未复原窗口");
        }
    }

    private async Task RunDanmakuSendAsync(string? scene, int sceneWidth, byte shade, int size, List<string> failures,
        Func<bool>? manualActive = null)
    {
        using var playerTitle = UsePlayerProbeTitleBar(scene is null ? nameof(DanmakuSendAsync) : nameof(DanmakuInputContrastAsync));
        using var fixture = CreateFixture();
        fixture.Settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        fixture.Settings.Danmaku.Enabled = true;
        Require(!fixture.Settings.Danmaku.ShowInput, "弹幕输入栏出厂应关闭");
        fixture.Settings.Danmaku.ShowInput = true; // 本用例验证主动开启后的发送与一键恢复。
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, scene is null ? "danmaku-send" : "danmaku-send-" + scene));
        paths.EnsureCreated();
        using var transport = new DanmakuSendTransport();
        using var client = new DandanPlayClient(fixture.Settings, Path.Combine(paths.Root, "cache"), transport,
            credentials: new DanmakuProbeCredentials("offline-app", "offline-secret"));
        var shaders = new ShaderGroupResolver(fixture.Settings.Shaders);
        var playback = new PlaybackService(fixture.Session, fixture.Settings, () => throw new InvalidOperationException("禁止实际播放"),
            new PlaybackPlanner(fixture.Settings, shaders, paths.ShaderCacheDirectory, paths.ScreenshotDirectory), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client);
        var handle = new DanmakuProbeHandle();
        Field(playback, "_current", handle); // 只模拟在播身份，永远不创建媒体/网络后端。
        vm.Connect();
        vm.Title = "葬送的芙莉莲 · 第 1 话 · 这是一个较长的测试标题";
        typeof(PlayerViewModel).GetProperty("Status", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(vm, new PlayerStatus { Position = 100, Duration = 1200, Loaded = true });
        var page = new PlayerPage();
        var shell = new ShellPage();
        page.Attach(vm, shell, _window!);
        page.Visibility = Visibility.Visible;
        _root.Children.Add(page);
        var english = Localization.UiText.Language == UiLanguages.English;
        var sent = english ? "Sent" : "已发送";
        var rejected = english
            ? "DandanPlay rejected this comment. Check the app’s sending quota and permissions."
            : "弹弹play 未接受这条弹幕，请检查应用的发送额度和权限。";
        var titleStrip = Get<Grid>(page, "TitleStrip");
        var input = Get<TextBox>(page, "DanmakuInputBox");
        var bar = Get<StackPanel>(page, "DanmakuInputBar");
        var button = Get<Button>(page, "SendDanmakuButton");
        var originalTitle = Get<Border>(page, "TitleBox");
        var windows = Get<FrameworkElement>(page, "WindowButtons");
        try
        {
            if (scene is not null)
            {
                var selected = await vm.SearchDanmakuAsync("测试作品", "1");
                await vm.LoadDanmakuAsync(selected.Episodes.Single());
                Require(vm.DanmakuCanSend, $"{scene}：匿名弹幕库未启用发送按钮");
                await CaptureDanmakuInputAsync(scene);
                return;
            }
            await PlayerDanmakuControlsAsync(page, vm, fixture.Settings);
            var item = new EmbyItem { Type = EmbyItemType.Movie, Name = "测试作品" };
            await vm.AutoMatchDanmakuAsync(item);
            Require(vm.DanmakuStatus.Contains("搜索结果过多", StringComparison.Ordinal) && transport.GetComments == 0,
                "不完整结果未提示细化或自动取了弹幕");
            var result = await vm.SearchDanmakuAsync("测试作品", "1");
            Require(result.Episodes.Count == 1 && result.HasMore, "手选结果被截断状态丢弃");
            await vm.LoadDanmakuAsync(result.Episodes[0]);
            Require(vm.DanmakuCanSend, "手选加载后未允许发送");
            vm.NudgeDanmakuDelay(10d);
            foreach (var width in new[] { 1000, 760, 360 })
            {
                ResizeProbeClient(width, 720);
                await LayoutAsync(page);
                Call(page, "ArrangeDanmakuInput");
                titleStrip.Visibility = Visibility.Visible;
                titleStrip.Opacity = 1;
                await LayoutAsync(page);
                var a = Bounds(originalTitle);
                var b = Bounds(bar);
                var c = Bounds(windows);
                File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "danmaku-input-layout.txt"), $"{width}: title={a}; input={b}; windows={c}\n");
                var stacked = b.Top >= Math.Max(a.Bottom, c.Bottom);
                if (!stacked)
                    Require(b.Left >= a.Right - 1 && b.Right <= c.Left + 1, $"{width}输入栏未位于标题和窗口按钮之间：title={a}; input={b}; windows={c}");
                Require(stacked == (width == 360) && b.Left >= 0 && b.Right <= page.ActualWidth + 0.1
                    && b.Bottom <= Bounds(titleStrip).Bottom + 0.1 && !Overlaps(a, b) && !Overlaps(b, c)
                    && input.ActualWidth >= 160 && input.ActualHeight >= 32 && button.ActualWidth >= 40 && button.ActualHeight >= 32,
                    $"{width}输入栏或发送按钮被挤没或越界：title={a}; input={b}; windows={c}");
                input.Text = "中文弹幕 空格 D";
                Require(vm.DanmakuDraft == input.Text, "输入框未即时绑定草稿");
                input.Focus(FocusState.Programmatic);
                await LayoutAsync(input);
                Require((bool)typeof(PlayerPage).GetProperty("DanmakuInputFocused", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(page)!, "输入焦点未被识别");
                Require(!((Momoka.Shell.Windowing.IWin32KeySink)page).Handle((int)Windows.System.VirtualKey.Space, extended: false), "输入中空格仍被播放器兜底接管");
                var inputBorder = Descendants(input).OfType<Border>().Single(element => element.Name == "BorderElement");
                Require(ReferenceEquals(inputBorder.Background, page.Resources["PlayerDanmakuInputBrush"]),
                    $"{width}播放器玻璃输入框聚焦后被普通表单底色盖住");
                var corners = (CornerRadius)Application.Current.Resources["EgPlayerControlCornerRadius"];
                Require(input.CornerRadius == corners && inputBorder.CornerRadius == corners
                    && button.CornerRadius == corners && button.IsTabStop && button.UseSystemFocusVisuals,
                    $"{width}弹幕输入框和发送按钮的圆角或焦点不符");
                if (width == 760) await CheckSendStatesAsync();
                await SaveProbeScreenAsync($"danmaku-input-{width}-screen.png");
                fixture.Settings.Danmaku.ShowInput = false;
                vm.RefreshDanmakuProperties();
                await LayoutAsync(page);
                Require(bar.Visibility == Visibility.Collapsed && fixture.Settings.Danmaku.Show && vm.DanmakuDraft == "中文弹幕 空格 D", "独立关闭输入栏影响了弹幕或草稿");
                await CheckClosedAsync("hidden");
                fixture.Settings.Danmaku.ShowInput = true;
                fixture.Settings.Danmaku.Show = false;
                vm.RefreshDanmakuProperties();
                await LayoutAsync(page);
                Require(bar.Visibility == Visibility.Collapsed, "关闭弹幕未隐藏输入栏");
                await CheckClosedAsync("off");
                fixture.Settings.Danmaku.Show = true;
                vm.RefreshDanmakuProperties();
                await LayoutAsync(page);
                var reopened = Bounds(bar);
                await SaveProbeScreenAsync($"danmaku-input-reopened-{width}-screen.png");
                Require(bar.Visibility == Visibility.Visible && input.Text == "中文弹幕 空格 D"
                    && vm.DanmakuDraft == input.Text && ControlAt(reopened) && Hit(input) && Hit(button)
                    && reopened.Equals(b) && Bounds(originalTitle).Equals(a) && Bounds(windows).Equals(c),
                    $"{width}重开后草稿、命中或布局未恢复，输入原位 {b}，现位 {reopened}");

                async Task CheckClosedAsync(string phase)
                {
                    var restored = Bounds(originalTitle);
                    var windowKeys = Bounds(windows);
                    var focus = FocusManager.GetFocusedElement(page.XamlRoot);
                    var editor = Get<Grid>(page, "DanmakuEditor");
                    var viewer = Get<ScrollViewer>(page, "DanmakuReceiptViewer");
                    var titleHit = ControlAt(a);
                    var editorHit = ControlAt(b);
                    var retained = ReferenceEquals(focus, input) || ReferenceEquals(focus, button) || ReferenceEquals(focus, viewer);
                    var detail = $"{width}/{phase} title={restored} keys={windowKeys} strip={titleStrip.ActualHeight} "
                        + $"titleHit={titleHit} editorHit={editorHit} focus={focus?.GetType().Name} retained={retained}";
                    File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "danmaku-input-layout.txt"), detail + "\n");
                    await SaveProbeScreenAsync($"danmaku-input-{phase}-{width}-screen.png");
                    Require(!titleHit && !editorHit && !retained && !viewer.IsTabStop && !viewer.IsHitTestVisible
                        && editor.Visibility == Visibility.Collapsed && vm.DanmakuDraft == "中文弹幕 空格 D"
                        && restored.Width >= a.Width - 1 && restored.Right <= windowKeys.Left + 1
                        && Math.Abs(titleStrip.ActualHeight - 96) < 1,
                        $"关闭后标题、焦点或拖窗区域未恢复，{detail}");
                    if (width == 360 && phase == "hidden")
                    {
                        // 只重放旧 XAML 的两列约束，其他隐藏、焦点及命中策略始终不变。
                        var columns = Get<Grid>(page, "TitleAndDanmaku").ColumnDefinitions;
                        Require(columns.Count == 0, "试验前的片名已有额外列约束");
                        try
                        {
                            columns.Add(new ColumnDefinition { Width = GridLength.Auto });
                            columns.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                            await LayoutAsync(page);
                            var legacy = Bounds(originalTitle);
                            var oldKeys = Bounds(windows);
                            await SaveProbeScreenAsync("danmaku-legacy-title-360-screen.png");
                            File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, "danmaku-legacy-title.json"),
                                JsonSerializer.Serialize(new
                                {
                                    before = restored.Right,
                                    after = legacy.Right,
                                    keyLeft = oldKeys.Left,
                                    strip = titleStrip.ActualHeight,
                                    titleHit = ControlAt(a),
                                    editorHit = ControlAt(b),
                                    sameFocus = ReferenceEquals(focus, FocusManager.GetFocusedElement(page.XamlRoot))
                                }));
                        }
                        finally { columns.Clear(); }
                        await LayoutAsync(page);
                        Require(Bounds(originalTitle).Equals(restored) && Bounds(windows).Equals(windowKeys)
                            && !ControlAt(a) && !ControlAt(b) && ReferenceEquals(focus, FocusManager.GetFocusedElement(page.XamlRoot)),
                            "移除旧标题列后片名、窗口键、命中或焦点未恢复");
                    }
                }
            }
            transport.Pending = Pending<HttpResponseMessage>();
            var invocation = new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Require(invocation is not null, "发送按钮没有UIA调用入口");
            invocation!.Invoke();
            await UntilAsync(() => transport.Posts == 1);
            Require(vm.DanmakuSending && !button.IsEnabled, "发送中未阻止重复提交");
            await LayoutAsync(button);
            CheckSendAppearance("Disabled", "PlayerDanmakuInputBrush", "PlayerInkDimBrush");
            await vm.SendDanmakuCommand.ExecuteAsync(null);
            Require(transport.Posts == 1, "并发发送重复写入");
            input.Text = "下一条草稿";
            fixture.Settings.Danmaku.ShowInput = false;
            vm.RefreshDanmakuProperties();
            transport.Pending.SetResult(Json(new { success = true, errorCode = 0, cid = 12L }));
            await UntilAsync(() => !vm.DanmakuSending);
            Require(vm.DanmakuSendStatus == sent && vm.DanmakuDraft == "下一条草稿", "隐藏后丢失已确认结果或清掉新草稿");
            Require(transport.Time == 90, "发送时间未减去10秒弹幕延迟");
            transport.Pending = null;
            fixture.Settings.Danmaku.ShowInput = true;
            vm.RefreshDanmakuProperties();
            await vm.SendDanmakuCommand.ExecuteAsync(null);
            Require(vm.DanmakuDraft.Length == 0 && transport.Posts == 2, "成功没有清除已发草稿");
            transport.Fail = true;
            vm.DanmakuDraft = "失败保留";
            await vm.SendDanmakuCommand.ExecuteAsync(null);
            Require(vm.DanmakuDraft == "失败保留" && vm.DanmakuSendStatus == rejected, "失败未保留输入及错误");
            transport.Fail = false;
            transport.Pending = Pending<HttpResponseMessage>();
            var sending = vm.SendDanmakuCommand.ExecuteAsync(null);
            await UntilAsync(() => transport.Posts == 4);
            vm.ResetDanmakuInput(false);
            vm.DanmakuDraft = "新影片草稿";
            transport.Pending.SetResult(Json(new { success = true, errorCode = 0, cid = 14L }));
            await sending;
            Require(vm.DanmakuDraft == "新影片草稿" && vm.DanmakuSendStatus.Length == 0, "旧片迟到回执污染新片");
            transport.Fail = true;
            await vm.LoadDanmakuAsync(new(230002, "另一个作品", "第2话"));
            Require(!vm.DanmakuCanSend && button.Visibility == Visibility.Collapsed, "换库加载失败仍显示可发送");
        }
        finally
        {
            // 假 POST 故意忽略取消以模拟迟到成功；断言失败也必须先释放它，避免清理遮住原始错误。
            transport.Pending?.TrySetCanceled();
            Field(playback, "_current", null);
            page.Detach();
            page.Shutdown();
            _root.Children.Remove(page);
            page.ReleaseVideoSurface();
            await vm.ShutdownAsync();
        }

        // 只送入合成坐标。走真实命中分区和指针记录入口，不移动系统指针，不改玻璃画刷。
        async Task InspectTitleGlassAsync(string name, Border subline)
        {
            var savedPoint = Get<Point>(page, "_pointerAt");
            var savedPart = Get<ChromePart>(page, "_pointerOn");
            var savedTitle = BrushColor(originalTitle.Background);
            var savedEdit = BrushColor(input.Background);
            var separate = !ReferenceEquals(input.Background, originalTitle.Background);
            var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
            var title = Bounds(originalTitle);
            var meta = Bounds(subline);
            var log = Path.Combine(_options.Paths.LogDirectory, "player-glass.jsonl");
            try
            {
                foreach (var (phase, y, alpha) in new[] { ("far", 270, 0x40), ("near", 20, 0xB3), ("return", 270, 0x40) })
                {
                    var point = new Point(40, y);
                    var part = (ChromePart)Call(page, "PartAt", point)!;
                    Call(page, "NotePointer", point, part);
                    await LayoutAsync(page);
                    var filename = $"player-glass-{name}-{phase}-screen.png";
                    await SaveProbeScreenAsync(filename);
                    var glass = BrushColor(originalTitle.Background);
                    var edit = BrushColor(input.Background);
                    var focused = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), button);
                    var stable = title.Equals(Bounds(originalTitle)) && meta.Equals(Bounds(subline));
                    var ok = part == (phase == "near" ? ChromePart.Title : ChromePart.None) && stable && focused
                        && ReferenceEquals(subline.Background, originalTitle.Background)
                        && (contrast ? glass.Equals(savedTitle) : glass.A == alpha)
                        && edit.Equals(separate ? savedEdit : glass);
                    File.AppendAllText(log, JsonSerializer.Serialize(new
                    {
                        name,
                        phase,
                        filename,
                        source = "NotePointer",
                        y,
                        part = part.ToString(),
                        fill = glass.ToString(),
                        editFill = edit.ToString(),
                        separate,
                        contrast,
                        focused,
                        stable,
                        ok
                    }) + "\n");
                    if (!ok) failures.Add($"{name}/{phase} 顶部玻璃浓度、布局、编辑区底色或焦点不符");
                }

                // 同窗同位置只换匿名底色，保留截断和省略号。宽窗的后续文字不能充当窄窗的投影参照。
                var film = Get<Grid>(page, "VideoHost");
                var original = film.Background;
                try
                {
                    film.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 25, 25, 25));
                    await LayoutAsync(page);
                    await SaveProbeScreenAsync($"player-glass-{name}-reference-screen.png");
                    if (!title.Equals(Bounds(originalTitle)) || !meta.Equals(Bounds(subline))
                        || !ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), button))
                        failures.Add($"{name} 同宽暗底参照的标题、文件信息或焦点漂移");
                }
                finally { film.Background = original; }
            }
            finally
            {
                Call(page, "NotePointer", savedPoint, savedPart);
            }
            if (!savedTitle.Equals(BrushColor(originalTitle.Background)) || !savedEdit.Equals(BrushColor(input.Background)))
                failures.Add($"{name} 退回原指针位置后顶部玻璃或编辑区未复原");
        }

        void CheckSendAppearance(string state, string fill, string ink)
        {
            var face = PanelPart<ContentPresenter>(button, "ContentPresenter");
            var current = VisualStateManager.GetVisualStateGroups(face).Single(group => group.Name == "CommonStates").CurrentState?.Name;
            Require(current == state && face.CornerRadius == button.CornerRadius
                && ReferenceEquals(face.Background, page.Resources[fill]) && ReferenceEquals(face.Foreground, page.Resources[ink]),
                $"弹幕发送模板应为 {state}、{fill}、{ink}，实测 {current}、{BrushColor(face.Background)}、{BrushColor(face.Foreground)}");
        }

        async Task CheckSendStatesAsync()
        {
            var face = PanelPart<ContentPresenter>(button, "ContentPresenter");
            var states = VisualStateManager.GetVisualStateGroups(face).Single(group => group.Name == "CommonStates");
            var previous = states.CurrentState?.Name ?? "Normal";
            try
            {
                foreach (var (state, fill, ink) in new[]
                {
                    ("Normal", "PlayerDanmakuInputBrush", "PlayerInkBrush"),
                    ("PointerOver", "PlayerStripHoverBrush", "PlayerStripHoverInkBrush"),
                    ("Pressed", "PlayerStripPressedBrush", "PlayerStripHoverInkBrush")
                })
                {
                    Require(VisualStateManager.GoToState(button, state, false), $"弹幕发送按钮缺少 {state}");
                    await LayoutAsync(button);
                    CheckSendAppearance(state, fill, ink);
                }
            }
            finally
            {
                Require(VisualStateManager.GoToState(button, previous, false), $"弹幕发送按钮未恢复 {previous}");
                await LayoutAsync(button);
            }
        }

        Rect Bounds(FrameworkElement element)
        {
            var point = element.TransformToVisual(page).TransformPoint(new Point());
            return new(point.X, point.Y, element.ActualWidth, element.ActualHeight);
        }

        static bool Overlaps(Rect a, Rect b) => Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > 0.1
            && Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top) > 0.1;

        bool Hit(FrameworkElement target)
        {
            var center = target.TransformToVisual(_root).TransformPoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
            return VisualTreeHelper.FindElementsInHostCoordinates(center, _root).Contains(target);
        }

        bool ControlAt(Rect bounds) => Call(page, "OnStripControl",
            new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2)) is true;

        async Task CaptureDanmakuInputAsync(string name)
        {
            var subline = Get<Border>(page, "SubtitleBox");
            var status = Get<TextBlock>(page, "DanmakuInputStatus");
            var video = Get<Grid>(page, "VideoHost");
            var root = Get<FrameworkElement>(page, "Root");
            if (english) vm.Title = "Under the midnight sky · An exceptionally long winter episode title from the northern mountains";
            vm.Subtitle = PlaybackTitles.Subline(new MediaSource
            {
                Path = @"C:\offline\Snowfall S01E12 1080p.AAC-Studio GreenTea.mp4",
                Size = 9_010_000_000L,
                DefaultAudioStreamIndex = 2,
                MediaStreams =
                {
                    new MediaStream { Index = 1, Type = "Video", Codec = "hevc", Width = 1920, Height = 1080 },
                    new MediaStream { Index = 2, Type = "Audio", Codec = "aac" }
                }
            });
            Require(vm.Subtitle is { Length: > 0 }, "播放文件信息行夹具为空");
            video.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, shade, shade, shade));
            ResizeProbeClient(sceneWidth, 540);
            _window!.SynchronizeContentLayout();
            await LayoutAsync(page);
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAsync(page);
            Require(Math.Abs(root.ActualWidth - sceneWidth) < 2 && subline.Visibility == Visibility.Visible
                && titleStrip.IsHitTestVisible && titleStrip.Opacity > 0.99 && bar.Visibility == Visibility.Visible,
                $"{name}：输入场景未按目标宽度显示标题、文件信息与输入栏");
            Require(input.Focus(FocusState.Keyboard), $"{name}：输入框未取得焦点");
            input.Text = english ? "A long comment typed at the keyboard near the end of the opening sequence" : "雪夜的第一幕";
            await LayoutAsync(page);
            var draft = input.Text;
            Require(vm.DanmakuDraft == draft && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), input),
                $"{name}：输入未到达实际文本框");
            await CaptureAsync("focus");
            if (size == 20 && sceneWidth == 760) await VerifyEditorTextScaleAsync();
            Require(button.Focus(FocusState.Keyboard), $"{name}：发送按钮无法聚焦");
            await LayoutAsync(page);
            Require(ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), button), $"{name}：发送按钮未持有焦点");
            await CaptureAsync("ready");
            if (shade == 245 && sceneWidth == 360) await InspectTitleGlassAsync(name, subline);
            var pending = Pending<HttpResponseMessage>();
            transport.Pending = pending;
            var send = FrameworkElementAutomationPeer.CreatePeerForElement(button)?.GetPattern(PatternInterface.Invoke)
                as IInvokeProvider ?? throw new InvalidOperationException("弹幕发送缺少调用入口");
            send.Invoke();
            await UntilAsync(() => transport.Posts == 1 && vm.DanmakuSending && !button.IsEnabled && status.Text.Length > 0);
            await LayoutAsync(page);
            await CaptureAsync("busy");
            pending.SetResult(Json(new { success = false, errorCode = 1 }));
            await UntilAsync(() => !vm.DanmakuSending && button.IsEnabled && status.Text.Length > 0);
            await LayoutAsync(page);
            Require(input.Text == draft && transport.Posts == 1, $"{name}：拒绝后草稿丢失或写入重复");
            await CaptureAsync("failed");
            if (manualActive is not null)
            {
                Require(failures.Count == 0 && manualActive(), $"手动检查前件失败，{failures.FirstOrDefault()}");
                await ObserveEditorAsync(manualActive);
                return;
            }
            if (sceneWidth == 360 && size == 20) await CheckShortHeightAsync();
            transport.Pending = null;
            // 重新取得当前自动化提供程序，避免失效对象掩盖重试真实结果。
            Invoke(button);
            await UntilAsync(() => transport.Posts == 2 && !vm.DanmakuSending && button.IsEnabled && input.Text.Length == 0);
            await LayoutAsync(page);
            await CaptureAsync("sent");

            // 缺少 cid 的回执不能算作成功。草稿刻意与词库键相同，验证翻译没有触及用户输入。
            input.Text = "已发送";
            var unconfirmed = Pending<HttpResponseMessage>();
            transport.Pending = unconfirmed;
            Invoke(button);
            await UntilAsync(() => transport.Posts == 3 && vm.DanmakuSending && !button.IsEnabled);
            unconfirmed.SetResult(Json(new { success = true, errorCode = 0, errorMessage = "server-only" }));
            await UntilAsync(() => !vm.DanmakuSending && button.IsEnabled);
            await LayoutAsync(page);
            var expected = english
                ? "Delivery unconfirmed. Your comment may have arrived. Don’t send it again right away."
                : "发送结果未确认，可能已经送达；请勿立即重复发送。";
            if (status.Text != expected || status.Visibility != Visibility.Visible || status.IsTextTrimmed
                || vm.DanmakuDraft != "已发送" || input.Text != "已发送" || !transport.CommentMatchesDraft || transport.Posts != 3)
                failures.Add($"{name}：未确认回执、原文或防重复提交不符");
            await SaveProbeScreenAsync($"danmaku-unconfirmed-{name}-screen.png");

            async Task ObserveEditorAsync(Func<bool> active)
            {
                var log = Path.Combine(_options.Paths.LogDirectory, "danmaku-manual.jsonl");
                var viewer = Get<ScrollViewer>(page, "DanmakuReceiptViewer");
                var row = Get<Grid>(page, "TransportRow");
                var dock = Get<Grid>(page, "Bar");
                var timeline = Get<FrameworkElement>(page, "SeekTrack");
                var original = vm.Status;
                var title = vm.Title;
                var full = dock.ActualHeight;
                var display = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_window!.Handle);
                var started = Environment.TickCount64;
                var stage = "prepare";
                bool On(Control control) => ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), control);
                string Focused() => On(input) ? "edit" : On(button) ? "send" : On(viewer) ? "receipt" : "outside";
                bool Ready() => active() && page.IsLoaded && page.XamlRoot is { IsHostVisible: true }
                    && ReferenceEquals(page.XamlRoot, _root.XamlRoot) && Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(display,
                        Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).IsPrimary
                    && Math.Abs(root.ActualWidth - 360) < 2 && Math.Abs(root.ActualHeight - 160) < 2
                    && vm.Status == original && vm.DanmakuDraft == draft && input.Text == draft && status.Text == rejected
                    && transport.Posts == 1 && button.IsEnabled && Hit(timeline);
                bool Compact() => row.Visibility == Visibility.Collapsed && viewer.IsTabStop && viewer.IsHitTestVisible
                    && viewer.ActualHeight >= status.FontSize && viewer.ScrollableHeight > 0.5 && Hit(input) && Hit(button)
                    && !Overlaps(Bounds(viewer), Bounds(dock)) && !Overlaps(Bounds(input), Bounds(dock));
                bool Restored() => Focused() == "outside" && row.Visibility == Visibility.Visible
                    && Math.Abs(dock.ActualHeight - full) < 1 && !viewer.IsTabStop && !viewer.IsHitTestVisible;
                void Record(string phase) => File.AppendAllText(log, JsonSerializer.Serialize(new
                {
                    ms = Environment.TickCount64 - started,
                    stage,
                    phase,
                    focus = Focused(),
                    dock = Box(Bounds(dock)),
                    edit = Box(Bounds(input)),
                    send = Box(Bounds(button)),
                    receipt = Box(Bounds(viewer)),
                    viewer.ScrollableHeight,
                    viewer.VerticalOffset,
                    viewer.IsTabStop,
                    transport.Posts,
                    draftPreserved = input.Text == draft,
                    statusPreserved = status.Text == rejected,
                    playingUnchanged = vm.Status == original
                }) + "\n");
                File.WriteAllText(log, "");
                ResizeProbeClient(360, 160);
                _window.SynchronizeContentLayout();
                await LayoutAsync(page);
                Require(Ready() && input.Focus(FocusState.Keyboard), "手动检查未进到目标尺寸或真实输入框");
                await LayoutAsync(page);
                var seen = false;
                var invalid = false;
                uint? pressed = null;
                var expected = Windows.System.VirtualKey.None;
                Control source = input;
                KeyEventHandler key = (_, e) =>
                {
                    if (seen || !Ready() || expected == Windows.System.VirtualKey.None || e.Key != expected
                        || e.KeyStatus.WasKeyDown || Interop.Native.ShiftHeld || Interop.Native.CtrlHeld || Interop.Native.AltHeld
                        || !On(source) || e.OriginalSource is not DependencyObject origin || !Inside(origin, source)) invalid = true;
                    else seen = true;
                    Record(invalid ? "wrong-key" : "key-" + e.Key);
                };
                PointerEventHandler pointer = (_, e) =>
                {
                    if (seen || !Ready() || stage != "click" || e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse
                        || e.OriginalSource is not DependencyObject origin || !Inside(origin, input)) invalid = true;
                    else if (e.GetCurrentPoint(input).Properties.IsLeftButtonPressed && pressed is null) pressed = e.Pointer.PointerId;
                    else if (pressed == e.Pointer.PointerId && !e.GetCurrentPoint(input).Properties.IsLeftButtonPressed) seen = true;
                    else invalid = true;
                    Record(invalid ? "wrong-pointer" : seen ? "up" : "down");
                };
                page.AddHandler(UIElement.PreviewKeyDownEvent, key, true);
                page.AddHandler(UIElement.PointerPressedEvent, pointer, true);
                page.AddHandler(UIElement.PointerReleasedEvent, pointer, true);
                try
                {
                    Require(Ready() && Compact() && On(input), "编辑区未持焦或回执无法滚动");
                    await StepAsync("escape", "1 · Esc", input, Windows.System.VirtualKey.Escape, Restored);
                    await StepAsync("click", "2 · Click input", input, Windows.System.VirtualKey.None, () => On(input) && Compact());
                    await StepAsync("send", "3 · Tab", input, Windows.System.VirtualKey.Tab, () => On(button) && Compact());
                    await StepAsync("receipt", "4 · Tab", button, Windows.System.VirtualKey.Tab, () => On(viewer) && Compact());
                    await StepAsync("end", "5 · End", viewer, Windows.System.VirtualKey.End, () => On(viewer) && Compact()
                        && viewer.VerticalOffset > 0.5 && Math.Abs(viewer.VerticalOffset - viewer.ScrollableHeight) < 1
                        && Bounds(status).Bottom <= Bounds(viewer).Bottom + 1);
                    await StepAsync("leave", "6 · Esc", viewer, Windows.System.VirtualKey.Escape, Restored);
                    Record("complete");
                }
                finally
                {
                    page.RemoveHandler(UIElement.PreviewKeyDownEvent, key);
                    page.RemoveHandler(UIElement.PointerPressedEvent, pointer);
                    page.RemoveHandler(UIElement.PointerReleasedEvent, pointer);
                    vm.Title = title;
                }

                async Task StepAsync(string label, string instruction, Control control, Windows.System.VirtualKey keyCode,
                    Func<bool> result)
                {
                    stage = label;
                    expected = keyCode;
                    source = control;
                    seen = false;
                    vm.Title = instruction;
                    Record("waiting");
                    await UntilAsync(() => seen || invalid || !Ready(), attempts: 2000);
                    Require(seen && !invalid && Ready(), "未观察到指定的弹幕键鼠动作 " + stage);
                    await UntilAsync(() => invalid || !Ready() || result(), attempts: 100);
                    Require(!invalid && Ready() && result(), "弹幕动作结果未到达 " + stage);
                    await LayoutAsync(page);
                    await SaveProbeScreenAsync($"danmaku-manual-{stage}-screen.png");
                    Require(!invalid && Ready() && result(), "实拍时弹幕动作状态变化 " + stage);
                    Record("settled");
                }
            }

            async Task CheckShortHeightAsync()
            {
                var viewer = Get<ScrollViewer>(page, "DanmakuReceiptViewer");
                var file = Get<Grid>(page, "PlayerFileInfo");
                var rail = Get<FrameworkElement>(page, "Rail");
                var bottom = Get<Grid>(page, "Bar");
                var row = Get<Grid>(page, "TransportRow");
                var timeline = Get<FrameworkElement>(page, "SeekTrack");
                var transportButton = Get<Button>(page, "DanmakuButton");
                var skip = Get<Button>(page, "SkipButton");
                var playbackStatus = vm.Status;
                var fullHeight = bottom.ActualHeight;
                var timelineHeight = timeline.ActualHeight;
                var log = Path.Combine(_options.Paths.LogDirectory, "danmaku-reflow.jsonl");
                var originalMessage = status.Text;
                var originalEdit = Bounds(input);
                var originalMeta = Bounds(subline);
                var originalStatus = Bounds(status);
                var initialRail = Bounds(rail);
                var originalTitleBox = Bounds(originalTitle);
                Require(input.Focus(FocusState.Keyboard), "缩窗前输入焦点未到达真实编辑框");
                // 独立超矮窗口取证。先记下真实失败，恢复尺寸后继续原有的滚动和重试流程。
                ResizeProbeClient(360, 160);
                _window!.SynchronizeContentLayout();
                await LayoutAsync(page);
                var tinyIssues = new List<string>();
                var tinyEdit = Bounds(input);
                var tinySend = Bounds(button);
                var tinyReceipt = Bounds(viewer);
                var tinyDock = Bounds(bottom);
                var tinyCommands = Bounds(windows);
                var tinyText = Bounds(status);
                var tinyHeld = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), input);
                var tinyHit = Hit(input) && Hit(button);
                if (Math.Abs(root.ActualWidth - 360) >= 2 || Math.Abs(root.ActualHeight - 160) >= 2)
                    tinyIssues.Add("未达到 360×160 客户区");
                if (!tinyHeld || !tinyHit || input.Text != draft || vm.DanmakuDraft != draft
                    || status.Text != originalMessage || transport.Posts != 1) tinyIssues.Add("草稿、回执、焦点、点击或发送次数变化");
                if (tinyReceipt.Height < status.FontSize || tinyReceipt.Width <= 0 || tinyText.Height <= 0)
                    tinyIssues.Add("回执不足一行");
                if (tinyEdit.Width < 160 || tinyEdit.Height < 32 || tinySend.Width < 40 || tinySend.Height < 32)
                    tinyIssues.Add("编辑或发送不可用");
                foreach (var area in new[] { tinyEdit, tinySend, tinyReceipt })
                    if (Overlaps(area, tinyDock) || Overlaps(area, tinyCommands)
                        || rail.IsHitTestVisible && Overlaps(area, Bounds(rail))) tinyIssues.Add("侵入底栏、窗口键或音量轨");
                if (Overlaps(tinyEdit, tinySend) || Overlaps(tinyEdit, tinyReceipt) || Overlaps(tinySend, tinyReceipt))
                    tinyIssues.Add("输入、发送或回执互相遮挡");
                await SaveProbeScreenAsync("danmaku-extra-360-160-failed-screen.png");
                var offeredFocus = viewer.IsTabStop;
                var acceptedFocus = offeredFocus && viewer.Focus(FocusState.Keyboard);
                await LayoutAsync(page);
                var focusArrived = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), viewer);
                if (tinyReceipt.Height <= 0.5 && (offeredFocus || acceptedFocus || focusArrived))
                    tinyIssues.Add("零高回执仍参与键盘焦点");
                if (row.Visibility != Visibility.Collapsed || transportButton.Focus(FocusState.Keyboard)
                    || Math.Abs(timeline.ActualHeight - timelineHeight) >= 1 || !Hit(timeline)
                    || Math.Abs(tinyDock.Height - timelineHeight) >= 1 || vm.Status != playbackStatus)
                    tinyIssues.Add("收起的播放行仍可达，或进度条、播放状态变化");
                if (viewer.ScrollableHeight > 0.5 && (!acceptedFocus || !focusArrived || !ControlAt(tinyReceipt)))
                    tinyIssues.Add("回执需滚动但焦点或命中不可用");
                if (acceptedFocus)
                {
                    await SaveProbeScreenAsync("danmaku-extra-360-160-focus-screen.png");
                    viewer.ChangeView(null, viewer.ScrollableHeight, null, disableAnimation: true);
                    await LayoutAsync(viewer);
                    if (viewer.VerticalOffset < 0.5 || Bounds(status).Bottom > tinyReceipt.Bottom + 1)
                        tinyIssues.Add("回执末行不可读");
                    await SaveProbeScreenAsync("danmaku-extra-360-160-end-screen.png");
                    viewer.ChangeView(null, 0, null, disableAnimation: true);
                    await LayoutAsync(viewer);
                }
                if (!input.Focus(FocusState.Keyboard)) tinyIssues.Add("未能返回编辑焦点");
                await LayoutAsync(page);
                File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, "danmaku-extra-360-160.json"), JsonSerializer.Serialize(new
                {
                    root = Box(Bounds(root)),
                    title = Box(Bounds(originalTitle)),
                    edit = Box(tinyEdit),
                    send = Box(tinySend),
                    receipt = Box(tinyReceipt),
                    text = Box(tinyText),
                    commands = Box(tinyCommands),
                    bottom = Box(tinyDock),
                    volume = Box(Bounds(rail)),
                    volumeActive = rail.IsHitTestVisible,
                    fileVisible = file.Visibility == Visibility.Visible,
                    tinyHeld,
                    tinyHit,
                    offeredFocus,
                    acceptedFocus,
                    focusArrived,
                    viewer.ScrollableHeight,
                    viewer.IsHitTestVisible,
                    restoredFocus = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), input),
                    draftPreserved = input.Text == draft,
                    messagePreserved = status.Text == originalMessage,
                    transport.Posts,
                    issues = tinyIssues
                }));
                foreach (var issue in tinyIssues) failures.Add($"{name}/360x160 {issue}");
                await CheckOfferAsync(160);
                await CheckExitAsync("escape");
                await CheckExitAsync("blur");
                await CheckExitAsync("hidden");
                foreach (var (width, height) in new[] { (360, 200), (760, 540), (360, 540) })
                {
                    ResizeProbeClient(width, height);
                    _window!.SynchronizeContentLayout();
                    await LayoutAsync(page);
                    var issues = new List<string>();
                    var edit = Bounds(input);
                    var action = Bounds(button);
                    var feedback = Bounds(viewer);
                    var commands = Bounds(windows);
                    var volume = Bounds(rail);
                    var dock = Bounds(bottom);
                    var compact = height == 200;
                    var scroll = viewer.ScrollableHeight > 0.5;
                    if (Math.Abs(root.ActualWidth - width) >= 2 || Math.Abs(root.ActualHeight - height) >= 2)
                        issues.Add("窗口未达到目标尺寸");
                    if (status.Text != originalMessage || input.Text != draft || vm.DanmakuDraft != draft
                        || transport.Posts != 1 || !button.IsEnabled || !Hit(input) || !Hit(button)
                        || !ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), input))
                        issues.Add("缩放丢失回执、草稿、焦点、命中或引起重复提交");
                    if (edit.Width < 160 || edit.Height < 32 || action.Width < 40 || action.Height < 32
                        || feedback.Height < status.FontSize || Overlaps(edit, action) || Overlaps(edit, feedback)
                        || Overlaps(action, feedback) || feedback.Bottom > Bounds(titleStrip).Bottom + 0.1)
                        issues.Add("输入或回执不可用");
                    foreach (var area in new[] { edit, action, feedback })
                        if (area.Left < 0 || area.Right > root.ActualWidth + 0.1 || Overlaps(area, commands)
                            || Overlaps(area, dock) || (rail.IsHitTestVisible && Overlaps(area, volume))
                            || file.Visibility == Visibility.Visible && Overlaps(area, Bounds(subline)))
                            issues.Add("回执或控件与文件、窗口键、底栏或可见音量条相交");
                    if (scroll != viewer.IsTabStop || scroll != viewer.IsHitTestVisible || scroll != ControlAt(feedback))
                        issues.Add("回执滚动状态与键盘、指针、拖动区不一致");
                    if (compact && !scroll) issues.Add("极矮场景没有覆盖到溢出回执");
                    if (row.Visibility != Visibility.Visible || bottom.Clip is not null || Math.Abs(bottom.ActualHeight - fullHeight) >= 1
                        || Math.Abs(timeline.ActualHeight - timelineHeight) >= 1 || vm.Status != playbackStatus)
                        issues.Add("恢复高度后播放行、时间轴或播放状态未复原");
                    if (scroll)
                    {
                        if (!viewer.Focus(FocusState.Keyboard)
                            || ((Momoka.Shell.Windowing.IWin32KeySink)page).Handle((int)Windows.System.VirtualKey.Space, extended: false))
                            issues.Add("可滚动回执聚焦时仍接管播放键");
                        viewer.ChangeView(null, viewer.ScrollableHeight, null, disableAnimation: true);
                        await LayoutAsync(viewer);
                        if (viewer.VerticalOffset < 0.5 || Bounds(status).Bottom > feedback.Bottom + 1)
                            issues.Add("回执无法读到末行");
                        await SaveProbeScreenAsync($"danmaku-reflow-{width}-{height}-end-screen.png");
                        if (!input.Focus(FocusState.Keyboard)) issues.Add("无法回到输入框");
                        await LayoutAsync(input);
                    }
                    if (!compact && (file.Visibility != Visibility.Visible || scroll || viewer.VerticalOffset > 0.5))
                        issues.Add("恢复高度后文件、回执滚动位置或焦点入口未复原");
                    if (width == 360 && !compact && (!Same(edit, originalEdit) || !Same(Bounds(subline), originalMeta)
                        || !Same(Bounds(status), originalStatus) || !Same(Bounds(originalTitle), originalTitleBox)
                        || !Same(volume, initialRail))) issues.Add("恢复窄窗后标题、文件、编辑、回执或音量几何漂移");
                    await SaveProbeScreenAsync($"danmaku-reflow-{width}-{height}-screen.png");
                    File.AppendAllText(log, JsonSerializer.Serialize(new
                    {
                        width,
                        height,
                        actual = Box(Bounds(root)),
                        edit = Box(edit),
                        send = Box(action),
                        receipt = Box(feedback),
                        commands = Box(commands),
                        volume = Box(volume),
                        volumeActive = rail.IsHitTestVisible,
                        bottom = Box(dock),
                        meta = Box(Bounds(subline)),
                        fileVisible = file.Visibility == Visibility.Visible,
                        viewer.ScrollableHeight,
                        viewer.VerticalOffset,
                        viewer.IsTabStop,
                        inputFocus = input.FocusState.ToString(),
                        issues
                    }) + "\n");
                    foreach (var issue in issues) failures.Add($"{name}/{width}x{height} {issue}");
                    if (compact) await CheckOfferAsync(height);
                }

                // 透明背景并不等于指针穿透。中心作参照，下沿距底 2 DIP 只取最前命中及其祖先。
                string FirstHit(FrameworkElement target, bool lower)
                {
                    if (target.ActualHeight < 2 || target.ActualWidth <= 0) return "none";
                    var local = new Point(target.ActualWidth / 2, lower ? target.ActualHeight - 2 : target.ActualHeight / 2);
                    var point = target.TransformToVisual(_root).TransformPoint(local);
                    var first = VisualTreeHelper.FindElementsInHostCoordinates(point, _root).FirstOrDefault();
                    return first is null ? "none" : Inside(first, target) ? "target" : Inside(first, bottom) ? "bar" : first.GetType().Name;
                }

                async Task CheckExitAsync(string phase)
                {
                    var keys = (Momoka.Shell.Windowing.IWin32KeySink)page;
                    var accepted = true;
                    if (phase == "escape")
                    {
                        // 只测实际窗口的 Win32 兜底，不注入桌面键，也不当成实体键盘事件。
                        const int key = (int)Windows.System.VirtualKey.Escape;
                        accepted = keys.Handle(key, extended: false);
                        keys.Handle(key, extended: false, released: true);
                    }
                    else if (phase == "blur") accepted = Get<Button>(page, "BackButton").Focus(FocusState.Keyboard);
                    else
                    {
                        fixture.Settings.Danmaku.ShowInput = false;
                        vm.RefreshDanmakuProperties();
                    }
                    await LayoutAsync(page);
                    var focus = FocusManager.GetFocusedElement(page.XamlRoot);
                    var editEdge = phase == "hidden" ? null : FirstHit(input, true);
                    var sendEdge = phase == "hidden" ? null : FirstHit(button, true);
                    var rowHit = FirstHit(transportButton, false);
                    var progressHit = FirstHit(timeline, false);
                    var edgeOk = phase == "hidden" ? bottom.Clip is null
                        : editEdge == "target" && sendEdge == "target" && FirstHit(input, false) == "target" && FirstHit(button, false) == "target";
                    var ok = accepted && edgeOk && rowHit == "target" && progressHit == "target"
                        && row.Visibility == Visibility.Visible && Math.Abs(bottom.ActualHeight - fullHeight) < 1
                        && !ReferenceEquals(focus, input) && !ReferenceEquals(focus, button) && !ReferenceEquals(focus, viewer)
                        && !viewer.IsTabStop && !viewer.IsHitTestVisible
                        && Math.Abs(timeline.ActualHeight - timelineHeight) < 1 && vm.Status == playbackStatus
                        && input.Text == draft && vm.DanmakuDraft == draft && vm.DanmakuSendStatus == originalMessage && transport.Posts == 1;
                    await SaveProbeScreenAsync($"danmaku-extra-360-160-{phase}-screen.png");
                    File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "danmaku-extra-restore.jsonl"),
                        JsonSerializer.Serialize(new
                        {
                            phase,
                            accepted,
                            ok,
                            dock = Box(Bounds(bottom)),
                            focus = focus?.GetType().Name,
                            transport.Posts,
                            viewer.IsTabStop,
                            viewer.IsHitTestVisible,
                            editEdge,
                            sendEdge,
                            rowHit,
                            progressHit,
                            clipTop = bottom.Clip?.Rect.Top ?? 0,
                            row = Box(Bounds(row)),
                            seek = Box(Bounds(timeline))
                        }) + "\n");
                    if (!ok) failures.Add($"{name}/160/{phase} 离开编辑后控件下沿、播放行、键盘、进度条或草稿未恢复");
                    if (phase == "hidden")
                    {
                        fixture.Settings.Danmaku.ShowInput = true;
                        vm.RefreshDanmakuProperties();
                        await LayoutAsync(page);
                    }
                    if (!input.Focus(FocusState.Keyboard)) failures.Add($"{name}/160/{phase} 无法重新聚焦编辑框");
                    await LayoutAsync(page);
                    if (row.Visibility != Visibility.Collapsed || bottom.Clip is not null
                        || !Same(tinyEdit, Bounds(input)) || !Same(tinyReceipt, Bounds(viewer))
                        || !Hit(input) || !Hit(button) || input.Text != draft || status.Text != originalMessage || transport.Posts != 1)
                        failures.Add($"{name}/160/{phase} 重进编辑未恢复几何、命中、草稿或回执");
                    await SaveProbeScreenAsync($"danmaku-extra-360-160-{phase}-return-screen.png");
                }

                async Task CheckOfferAsync(int height)
                {
                    var beforeEdit = Bounds(input);
                    var beforeReceipt = Bounds(viewer);
                    var beforeDock = Bounds(bottom);
                    var skips = new SkipCoordinator { Mode = SkipSectionMode.Ask };
                    skips.Begin([new SkipSection(SkipSectionKind.Ending, 90, 120, "片尾")], playbackStatus.Duration);
                    skips.Advance(playbackStatus.Position, playing: true);
                    vm.ShowSkipPrompt(skips.Prompt);
                    try
                    {
                        await LayoutAsync(page);
                        await UntilAsync(() => VisibilityReveal.CurrentBoard(skip) is null);
                        var offer = Bounds(skip);
                        var receipt = Bounds(viewer);
                        var edit = Bounds(input);
                        var send = Bounds(button);
                        var dock = Bounds(bottom);
                        var ok = vm.SkipOffered && skip.Visibility == Visibility.Visible && Hit(skip) && Hit(input) && Hit(button)
                            && page.PressOnSkipButton(new Point(offer.Left + offer.Width / 2, offer.Top + offer.Height / 2))
                            && !new[] { receipt, edit, send, dock, Bounds(windows) }.Any(area => Overlaps(offer, area))
                            && receipt.Width >= 120 && receipt.Height >= status.FontSize && edit.Width >= 160
                            && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), input)
                            && vm.Status == playbackStatus && input.Text == draft && transport.Posts == 1;
                        await SaveProbeScreenAsync($"danmaku-extra-360-{height}-offer-screen.png");
                        if (viewer.ScrollableHeight > 0.5)
                        {
                            if (!viewer.Focus(FocusState.Keyboard)) ok = false;
                            viewer.ChangeView(null, viewer.ScrollableHeight, null, disableAnimation: true);
                            await LayoutAsync(viewer);
                            if (viewer.VerticalOffset < 0.5 || Bounds(status).Bottom > receipt.Bottom + 1) ok = false;
                            await SaveProbeScreenAsync($"danmaku-extra-360-{height}-offer-end-screen.png");
                            if (!input.Focus(FocusState.Keyboard)) ok = false;
                            viewer.ChangeView(null, 0, null, disableAnimation: true);
                            await LayoutAsync(page);
                        }
                        File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "danmaku-extra-offer.jsonl"),
                            JsonSerializer.Serialize(new
                            {
                                height,
                                ok,
                                offer = Box(offer),
                                edit = Box(edit),
                                send = Box(send),
                                receipt = Box(receipt),
                                dock = Box(dock),
                                commands = Box(Bounds(windows)),
                                transport.Posts
                            }) + "\n");
                        if (!ok) failures.Add($"{name}/{height} 跳过按钮与编辑区同屏时发生遮挡或回执不可读");
                    }
                    finally { vm.ShowSkipPrompt(SkipPrompt.None); }
                    await LayoutAsync(page);
                    await SaveProbeScreenAsync($"danmaku-extra-360-{height}-withdrawn-screen.png");
                    if (vm.SkipOffered || skip.Visibility != Visibility.Collapsed || !Same(beforeEdit, Bounds(input))
                        || !Same(beforeReceipt, Bounds(viewer)) || !Same(beforeDock, Bounds(bottom)) || status.Text != originalMessage
                        || !ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), input) || input.Text != draft || transport.Posts != 1)
                        failures.Add($"{name}/{height} 跳过按钮退出后控件、回执、草稿或编辑焦点未还原");
                }

                static bool Same(Rect first, Rect second) => Math.Abs(first.Left - second.Left) < 1
                    && Math.Abs(first.Top - second.Top) < 1 && Math.Abs(first.Width - second.Width) < 1
                    && Math.Abs(first.Height - second.Height) < 1;
            }

            async Task VerifyEditorTextScaleAsync()
            {
                var restore = ThemeHost.Capture();
                try
                {
                    ThemeHost.Apply(new UiSettings
                    {
                        AppearanceMode = UiThemes.ModeDark,
                        Appearance = new() { Shared = new UiAppearanceProfile { FontSize = 12 } }
                    });
                    await ConfirmAsync(12);
                }
                finally
                {
                    restore();
                }
                await ConfirmAsync(20);

                async Task ConfirmAsync(int expected)
                {
                    await LayoutAsync(page);
                    var focused = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), input);
                    var retained = input.Text == draft && vm.DanmakuDraft == draft;
                    var correct = ThemeHost.CurrentProfile.FontSize == expected && Math.Abs(input.FontSize - expected) < 0.01
                        && Math.Abs(button.FontSize - expected) < 0.01 && focused && retained && Hit(input) && Hit(button);
                    File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "danmaku-input-fonts.jsonl"), JsonSerializer.Serialize(new
                    {
                        expected,
                        profile = ThemeHost.CurrentProfile.FontSize,
                        edit = input.FontSize,
                        send = button.FontSize,
                        focused,
                        retained,
                        correct
                    }) + "\n");
                    if (!correct) failures.Add($"{name}/{expected} 切字号后编辑或发送未更新，或丢失草稿、焦点和命中");
                }
            }

            async Task CaptureAsync(string phase)
            {
                var issues = new List<string>();
                var filename = $"danmaku-bar-{name}-{phase}-screen.png";
                var expectedMessage = phase switch
                {
                    "busy" => english ? "Sending…" : "正在发送…",
                    "failed" => rejected,
                    "sent" => sent,
                    _ => ""
                };
                var expectedLabel = phase == "busy" ? (english ? "Sending" : "发送中") : (english ? "Send" : "发送");
                if (input.PlaceholderText != (english ? "DandanPlay · max 100" : "发到弹弹play（最多100字）")
                    || button.Content?.ToString() != expectedLabel || status.Text != expectedMessage)
                    issues.Add("输入占位、发送按钮或回执与当前语言不符");
                if (AutomationProperties.GetName(input) != (english ? "Danmaku text" : "弹幕内容")
                    || AutomationProperties.GetName(button) != (english ? "Send danmaku" : "发送弹幕"))
                    issues.Add("输入或发送的辅助名称与当前语言不符");
                var face = PanelPart<ContentPresenter>(button, "ContentPresenter");
                var edge = PanelPart<Border>(input, "BorderElement");
                var title = Bounds(originalTitle);
                var edit = Bounds(input);
                var sendBox = Bounds(button);
                var meta = Bounds(subline);
                var result = Bounds(status);
                var commands = Bounds(windows);
                var valid = phase is "busy" or "failed" or "sent";
                var strip = Bounds(titleStrip);
                var plate = status.Parent as Border;
                var showPlate = plate is { Visibility: Visibility.Visible };
                var profileSize = ThemeHost.CurrentProfile.FontSize;
                if (profileSize != size || Math.Abs(input.FontSize - size) > 0.01 || Math.Abs(button.FontSize - size) > 0.01
                    || valid && Math.Abs(status.FontSize - 12d * size / 14) > 0.01) issues.Add("编辑、发送或回执未跟随字号");
                var field = page.Resources["PlayerDanmakuInputBrush"];
                var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
                if (ReferenceEquals(field, originalTitle.Background) || !ReferenceEquals(button.Background, field)
                    || !ReferenceEquals(input.Background, field) || (!contrast && !ReferenceEquals(edge.Background, field))
                    || (valid && !ReferenceEquals(plate?.Background, field))) issues.Add("输入、发送或回执未使用独立衬底");
                if (phase == "busy" && (!ReferenceEquals(face.Background, field)
                    || !ReferenceEquals(face.Foreground, page.Resources["PlayerInkDimBrush"]))) issues.Add("发送中禁用配色不符");
                var feedback = plate is null ? result : Bounds(plate);
                var back = Bounds(Get<Button>(page, "BackButton"));
                var bottom = Bounds(Get<Grid>(page, "Bar"));
                var rail = Get<FrameworkElement>(page, "Rail");
                var volume = Bounds(rail);
                var stacked = Math.Min(edit.Top, sendBox.Top) >= Math.Max(title.Bottom, commands.Bottom);
                if (!stacked && (edit.Left < title.Right - 1 || sendBox.Right > commands.Left + 1))
                    issues.Add("输入或发送超出标题中间可用区");
                if ((sceneWidth == 360) != stacked || (stacked && Math.Min(edit.Top, sendBox.Top) < meta.Bottom - 0.1)
                    || edit.Width < 160 || edit.Height < 32 || sendBox.Width < 40 || sendBox.Height < 32
                    || title.Width < 90 || edit.Right > sendBox.Left + 0.1 || Math.Abs(edit.Top - sendBox.Top) > 1)
                    issues.Add("标题或输入过窄、分行错误或发送未紧随输入");
                var boxes = new List<(string Name, Rect Bounds)>
                {
                    ("返回", back), ("标题", title), ("文件", meta), ("输入", edit), ("发送", sendBox), ("窗口键", commands)
                };
                if (valid) boxes.Add(("回执", feedback));
                for (var index = 0; index < boxes.Count; index++)
                {
                    var (label, area) = boxes[index];
                    if (!(area.Width > 0 && area.Height > 0 && area.Left >= -0.1 && area.Top >= -0.1
                        && area.Right <= root.ActualWidth + 0.1 && area.Bottom <= Math.Min(root.ActualHeight, strip.Bottom) + 0.1))
                        issues.Add($"{label}越过页面或标题条");
                    for (var other = 0; other < index; other++)
                        if (Overlaps(area, boxes[other].Bounds)) issues.Add($"{label}与{boxes[other].Name}相交");
                    if (Overlaps(area, bottom) || (rail.IsHitTestVisible && Overlaps(area, volume)))
                        issues.Add($"{label}侵入底栏或音量热区");
                }
                if (ControlAt(title) || ControlAt(meta) || !ControlAt(edit) || !ControlAt(sendBox)
                    || !ControlAt(back) || !ControlAt(commands)) issues.Add("拖动区或控件排除区错误");
                if (valid != showPlate || valid && (result.Left < feedback.Left - 0.1 || result.Top < feedback.Top - 0.1
                    || result.Right > feedback.Right + 0.1 || result.Bottom > feedback.Bottom + 0.1))
                    issues.Add("回执无底、空底残留或文字越过回执底");
                if (!Hit(input) || (button.IsEnabled && !Hit(button))) issues.Add("输入或发送中心未命中对应控件");
                if (valid)
                {
                    if (string.IsNullOrWhiteSpace(status.Text) || status.Visibility != Visibility.Visible || result.Width <= 0
                        || result.Height <= 0 || result.Left < 0 || result.Right > root.ActualWidth + 1 || result.Bottom > root.ActualHeight + 1
                        || status.IsTextTrimmed) issues.Add("发送回执无可读区域或被裁切");
                    if (Overlaps(meta, result)) issues.Add("发送回执与文件信息相叠");
                    if (Overlaps(edit, result) || Overlaps(sendBox, result)) issues.Add("发送回执压住操作控件");
                }
                await SaveProbeScreenAsync(filename);
                var sample = new
                {
                    name,
                    phase,
                    filename,
                    shade,
                    size,
                    width = root.ActualWidth,
                    height = root.ActualHeight,
                    scale = page.XamlRoot.RasterizationScale,
                    textScale = new Windows.UI.ViewManagement.UISettings().TextScaleFactor,
                    contrast,
                    receiptFill = plate is null ? null : BrushColor(plate.Background).ToString(),
                    language = Localization.UiText.Language,
                    theme = page.ActualTheme.ToString(),
                    title = Box(title),
                    meta = Box(meta),
                    edit = Box(edit),
                    send = Box(sendBox),
                    status = Box(result),
                    commands = Box(commands),
                    back = Box(back),
                    strip = Box(strip),
                    plate = Box(feedback),
                    showPlate,
                    stacked,
                    volume = Box(volume),
                    volumeActive = rail.IsHitTestVisible,
                    bottom = Box(bottom),
                    inputName = AutomationProperties.GetName(input),
                    sendName = AutomationProperties.GetName(button),
                    inputFocus = input.FocusState.ToString(),
                    buttonFocus = button.FocusState.ToString(),
                    placeholder = input.PlaceholderText,
                    label = button.Content?.ToString(),
                    message = status.Text,
                    profileSize,
                    inputSize = input.FontSize,
                    buttonSize = button.FontSize,
                    statusSize = status.FontSize,
                    glass = BrushColor(originalTitle.Background).ToString(),
                    editFill = BrushColor(edge.Background).ToString(),
                    editInk = BrushColor(input.Foreground).ToString(),
                    buttonFill = BrushColor(face.Background).ToString(),
                    buttonInk = BrushColor(face.Foreground).ToString(),
                    statusInk = BrushColor(status.Foreground).ToString(),
                    issues
                };
                File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "danmaku-input-scenes.jsonl"), JsonSerializer.Serialize(sample) + "\n");
                foreach (var issue in issues) failures.Add($"{name}/{phase} {issue}");
            }

            static double[] Box(Rect r) => [r.Left, r.Top, r.Width, r.Height];
        }
    }

    private async Task PlayerDanmakuControlsAsync(PlayerPage page, PlayerViewModel vm, AppSettings settings)
    {
        var panelButton = Get<Button>(page, "DanmakuButton");
        var toggle = Descendants(page).OfType<Button>().SingleOrDefault(control => control.Name == "DanmakuToggleButton")
            ?? throw new InvalidOperationException("播放页缺少独立的一键弹幕开关");
        var input = Get<StackPanel>(page, "DanmakuInputBar");
        var pictureMenu = Get<MenuFlyout>(page, "PictureMenu");
        var opacity = settings.Danmaku.Opacity;
        var layout = new List<string>();
        foreach (var width in new[] { 1100, 760, 420, 360 })
        {
            ResizeProbeClient(width, 720);
            _window!.SynchronizeContentLayout();
            await LayoutAsync(page);
            page.ShowChromeForShot("playing", sampleMinimize: false);
            Call(page, "ArrangeTransport");
            await LayoutAsync(page);
            Require(panelButton.Visibility == Visibility.Visible && toggle.Visibility == Visibility.Visible,
                $"{width}: 启用弹幕后面板与一键按钮未同时显示");
            var controls = new FrameworkElement[] { Get<FrameworkElement>(page, "PlayButton"),
                Get<FrameworkElement>(page, "TransportStatsButton"), panelButton, toggle,
                Get<FrameworkElement>(page, "SpeedStrip"), Get<FrameworkElement>(page, "SpeedButton"),
                Get<FrameworkElement>(page, "SubtitleButton"), Get<FrameworkElement>(page, "AudioButton"),
                Get<FrameworkElement>(page, "FullscreenButton") };
            Rect? previous = null;
            foreach (var control in controls.Where(control => control.Visibility == Visibility.Visible))
            {
                var bounds = Bounds(control);
                Require(bounds.Left >= -1 && bounds.Right <= width + 1 && bounds.Width > 0,
                    $"{width}: {control.Name}越界或无尺寸 {bounds}，页面={page.ActualWidth}，根={Get<FrameworkElement>(page, "Root").ActualWidth}，倍速={Get<Grid>(page, "SpeedStrip").Visibility}");
                Require(previous is not { } before || before.Right <= bounds.Left + 1,
                    $"{width}: {control.Name}与前一按钮重叠");
                previous = bounds;
            }
            Require(Math.Abs(toggle.ActualWidth - panelButton.ActualWidth) < 1
                && Math.Abs(toggle.ActualHeight - panelButton.ActualHeight) < 1, "弹幕两颗按钮缩放不同步");
            Require(AutomationProperties.GetName(toggle) == "关闭弹幕", "开启状态读屏操作不明确");
            Require(ReferenceEquals(toggle.Background, page.Resources["PlayerStripHoverBrush"]), "开启状态没有高亮");
            CheckToggleInk(width, "初始", shown: true);
            ((IInvokeProvider)new ButtonAutomationPeer(toggle).GetPattern(PatternInterface.Invoke)).Invoke();
            await LayoutAsync(page);
            Require(!settings.Danmaku.Show && toggle.Visibility == Visibility.Visible && input.Visibility == Visibility.Collapsed,
                "一键关闭未停止显示，或把恢复按钮一起隐藏");
            Require(AutomationProperties.GetName(toggle) == "开启弹幕"
                && !ReferenceEquals(toggle.Background, page.Resources["PlayerStripHoverBrush"]), "关闭状态提示或高亮未同步");
            Require(Get<Flyout?>(page, "_danmakuFlyout") is null, "一键开关打开了搜索面板");
            CheckToggleInk(width, "关闭", shown: false);
            await SaveProbeScreenAsync($"player-danmaku-toggle-off-{width}-screen.png");
            ((IInvokeProvider)new ButtonAutomationPeer(toggle).GetPattern(PatternInterface.Invoke)).Invoke();
            await LayoutAsync(page);
            Require(settings.Danmaku.Show && input.Visibility == Visibility.Visible, "一键恢复未更新弹幕或输入栏");
            CheckToggleInk(width, "恢复", shown: true);
            await SaveProbeScreenAsync($"player-danmaku-toggle-on-{width}-screen.png");
            if (width is 1100 or 360)
                await VerifyDanmakuFlyoutLayoutAsync(page, panelButton, width);
            layout.Add($"{width}: panel={Bounds(panelButton)}; toggle={Bounds(toggle)}; state={settings.Danmaku.Show}");
        }

        Call(page, "OnPictureMenuOpening", page, new object());
        Require(MenuDanmakuRows().Count == 1, "右键应只保留播放设置中的弹幕配置入口");
        var settingsGroup = pictureMenu.Items.OfType<MenuFlyoutSubItem>().Single(group => group.Text == PlayerSettingsLinks.MenuLabel);
        var settingsRequests = 0;
        void Requested(PlayerSettingsLink link) { if (link.Token == "danmaku") settingsRequests++; }
        vm.SettingsRequested += Requested;
        try
        {
            pictureMenu.ShowAt(page);
            await LayoutAsync(page);
            settings.Danmaku.Enabled = false;
            ShellPrefs.ApplyDanmaku();
            await LayoutAsync(page);
            Require(!pictureMenu.IsOpen, "关闭全局弹幕后旧右键菜单仍打开");
            Require(panelButton.Visibility == Visibility.Collapsed && toggle.Visibility == Visibility.Collapsed
                && input.Visibility == Visibility.Collapsed, "关闭全局弹幕后仍有弹幕播放控件");
            Call(page, "OnPictureMenuOpening", page, new object());
            Require(MenuDanmakuRows().Count == 1, "关闭全局弹幕后应只保留弹幕设置入口");
            var settingsRowWhenDisabled = pictureMenu.Items.OfType<MenuFlyoutSubItem>()
                .Single(group => group.Text == PlayerSettingsLinks.MenuLabel).Items.OfType<MenuFlyoutItem>()
                .Single(row => row.Tag is PlayerSettingsLink { Token: "danmaku" });
            Call(page, "OnPictureSettingsRow", settingsRowWhenDisabled, new RoutedEventArgs());
            Call(page, "OnDanmakuToggleClick", toggle, new RoutedEventArgs());
            Require(settingsRequests == 1 && settings.Danmaku.Show && settings.Danmaku.Opacity == opacity,
                "服务关闭时设置入口不能打开弹幕卡，或隐藏清空了偏好");
            await SaveProbeScreenAsync("player-danmaku-disabled-screen.png");
            settings.Danmaku.Enabled = true;
            ShellPrefs.ApplyDanmaku();
            await LayoutAsync(page);
            Call(page, "OnPictureMenuOpening", page, new object());
            Require(toggle.Visibility == Visibility.Visible && MenuDanmakuRows().Count == 1, "重新启用未恢复播放按钮，或右键重复弹幕入口");

            settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            settings.Danmaku.DanmuApiBaseUrl = "";
            ShellPrefs.ApplyDanmaku();
            await LayoutAsync(page);
            Call(page, "OnPictureMenuOpening", page, new object());
            Require(toggle.Visibility == Visibility.Collapsed && MenuDanmakuRows().Count == 1,
                "来源地址未配置时应隐藏弹幕操作并保留弹幕设置入口");
            var settingsRowWithInvalidSource = pictureMenu.Items.OfType<MenuFlyoutSubItem>()
                .Single(group => group.Text == PlayerSettingsLinks.MenuLabel).Items.OfType<MenuFlyoutItem>()
                .Single(row => row.Tag is PlayerSettingsLink { Token: "danmaku" });
            Call(page, "OnPictureSettingsRow", settingsRowWithInvalidSource, new RoutedEventArgs());
            Require(settingsRequests == 2, "来源未配置时弹幕设置入口没有打开设置卡");
            settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            settings.Mpv.Backend = MpvBackendKind.ExternalMpv;
            ShellPrefs.ApplyDanmaku();
            await LayoutAsync(page);
            Call(page, "OnPictureMenuOpening", page, new object());
            Require(toggle.Visibility == Visibility.Collapsed && MenuDanmakuRows().Count == 0, "外部后端仍显示弹幕操作");
            settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv;
            ShellPrefs.ApplyDanmaku();
            await LayoutAsync(page);
            Call(page, "OnPictureMenuOpening", page, new object());
            Require(toggle.Visibility == Visibility.Visible && MenuDanmakuRows().Count == 1
                && settings.Danmaku.Opacity == opacity && settings.Danmaku.Show, "恢复内置后端未恢复原值与入口");
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "danmaku-toggle-layout.txt"), layout);
        }
        finally
        {
            vm.SettingsRequested -= Requested;
            pictureMenu.Hide();
        }

        // 真实切换后的按钮本色和模板前景分别检查。指针若恰在按钮上，模板仍应使用悬停色。
        void CheckToggleInk(int width, string phase, bool shown)
        {
            var face = PanelPart<ContentPresenter>(toggle, "ContentPresenter");
            var state = VisualStateManager.GetVisualStateGroups(face).Single(group => group.Name == "CommonStates").CurrentState?.Name;
            var glyph = Descendants(toggle).OfType<FontIcon>().Single();
            var normal = shown ? "PlayerStripHoverInkBrush" : "PlayerInkBrush";
            var ink = state is "PointerOver" or "Pressed" ? "PlayerStripHoverInkBrush" : normal;
            var fill = state == "Pressed" ? "PlayerStripPressedBrush" : shown || state == "PointerOver" ? "PlayerStripHoverBrush" : null;
            var detail = $"{width} 弹幕{phase} {state} 按钮={BrushColor(toggle.Foreground)} 模板={BrushColor(face.Foreground)}"
                + $" 图标={BrushColor(glyph.Foreground)} 背景={BrushColor(face.Background)}";
            layout.Add(detail);
            Require(state is "Normal" or "PointerOver" or "Pressed"
                && ReferenceEquals(toggle.Foreground, page.Resources[normal])
                && ReferenceEquals(face.Foreground, page.Resources[ink]) && ReferenceEquals(glyph.Foreground, page.Resources[ink])
                && (fill == null ? face.Background is SolidColorBrush { Color.A: 0 } : ReferenceEquals(face.Background, page.Resources[fill])),
                $"{detail}，应为 {normal}/{ink}/{fill ?? "透明"}");
        }

        List<MenuFlyoutItem> MenuDanmakuRows() => pictureMenu.Items.OfType<MenuFlyoutItem>()
            .Where(row => row.Text.Contains("弹幕", StringComparison.Ordinal)).Concat(
                pictureMenu.Items.OfType<MenuFlyoutSubItem>().SelectMany(group => group.Items.OfType<MenuFlyoutItem>())
                    .Where(row => row.Tag is PlayerSettingsLink { Token: "danmaku" })).ToList();

        Rect Bounds(FrameworkElement element)
        {
            var point = element.TransformToVisual(page).TransformPoint(new Point());
            return new(point.X, point.Y, element.ActualWidth, element.ActualHeight);
        }
    }

    private async Task VerifyDanmakuFlyoutLayoutAsync(PlayerPage page, Button panelButton, int width)
    {
        if (width == 360)
        {
            ResizeProbeClient(width, 500);
            await LayoutAsync(page);
        }
        try
        {
            ((IInvokeProvider)new ButtonAutomationPeer(panelButton).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => Get<Flyout?>(page, "_danmakuFlyout") is
            { IsOpen: true, Content: DanmakuPanel { IsLoaded: true } });
            var flyout = Get<Flyout>(page, "_danmakuFlyout");
            var panel = (DanmakuPanel)flyout.Content;
            Require(ReferenceEquals(flyout.SystemBackdrop, page.Resources["PlayerMenuBackdrop"]),
                $"{width}：弹幕设置未使用播放菜单的系统背景");
            await LayoutAsync(panel);
            DependencyObject? parent = VisualTreeHelper.GetParent(panel);
            while (parent is not null && parent is not FlyoutPresenter)
                parent = VisualTreeHelper.GetParent(parent);
            var presenter = parent as FlyoutPresenter ?? throw new InvalidOperationException("没有找到弹幕浮层外壳");
            Require(ScrollViewer.GetHorizontalScrollMode(presenter) == ScrollMode.Disabled
                && ScrollViewer.GetHorizontalScrollBarVisibility(presenter) == ScrollBarVisibility.Disabled
                && ScrollViewer.GetVerticalScrollMode(presenter) == ScrollMode.Disabled
                && ScrollViewer.GetVerticalScrollBarVisibility(presenter) == ScrollBarVisibility.Disabled,
                $"{width}：弹幕浮层外壳抢占了滚动");
            var surface = Bounds(presenter, _root);
            Require(surface.Left >= -1 && surface.Right <= _root.ActualWidth + 1
                && surface.Top >= -1 && surface.Bottom <= _root.ActualHeight + 1,
                $"{width}：弹幕浮层越出播放窗口 {surface}");
            var caption = Bounds(Get<StackPanel>(page, "WindowButtons"), _root);
            Require(surface.Top >= caption.Bottom - 1 && surface.Bottom <= Bounds(panelButton, _root).Top + 1,
                $"{width}：弹幕浮层 {surface} 侵入标题按钮 {caption} 或底部控制条");

            var scroll = Get<ScrollViewer>(panel, "PanelScroll");
            var more = Get<Expander>(panel, "MoreAppearance");
            Require(!more.IsExpanded && Get<Slider>(panel, "OpacitySlider").ActualWidth > 0, "常用滑块不可见或字体选项抢占首屏");
            await SaveProbeScreenAsync($"player-danmaku-flyout-{width}-screen.png", PopupContaining(presenter));
            // 矮窗里标题本来就在视口下方。先滚到它，再经自动化展开，避免直接操作尚未排版的离屏内容。
            var footer = Get<Button>(panel, "RestoreAppearanceButton");
            var log = Path.Combine(_options.Paths.LogDirectory, $"danmaku-flyout-expand-{width}.txt");
            void TraceExpansion(string phase)
            {
                File.AppendAllText(log, $"{phase} open={flyout.IsOpen} current={ReferenceEquals(Get<Flyout?>(page, "_danmakuFlyout"), flyout)} "
                    + $"loaded={panel.IsLoaded}/{more.IsLoaded}/{footer.IsLoaded} expanded={more.IsExpanded} "
                    + $"viewport={scroll.ViewportWidth}x{scroll.ViewportHeight} extent={scroll.ExtentHeight} "
                    + $"range={scroll.ScrollableHeight} offset={scroll.VerticalOffset} expander={more.ActualHeight} footer={footer.ActualHeight}\n");
            }
            bool CurrentPanel()
            {
                Require(flyout.IsOpen && panel.IsLoaded && ReferenceEquals(Get<Flyout?>(page, "_danmakuFlyout"), flyout),
                    $"{width}：展开期间弹幕设置关闭或更换，详见 {Path.GetFileName(log)}");
                return true;
            }
            TraceExpansion("captured");
            try
            {
                CurrentPanel();
                await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
                await LayoutAsync(panel);
                var header = Bounds(more, scroll);
                TraceExpansion("positioned");
                Require(more.IsLoaded && header.Height > 0 && header.Top >= -1 && header.Bottom <= scroll.ViewportHeight + 1,
                    $"{width}：字体选项标题没有进入弹幕浮层视口 {header}");
                var expand = FrameworkElementAutomationPeer.CreatePeerForElement(more)?.GetPattern(PatternInterface.ExpandCollapse)
                    as IExpandCollapseProvider ?? throw new InvalidOperationException("弹幕字体选项没有展开入口");
                expand.Expand();
                await UntilAsync(() => CurrentPanel() && more.IsExpanded && scroll.ScrollableHeight > 1);
                await LayoutAsync(panel);
                TraceExpansion("expanded");
                await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
                await UntilAsync(() => CurrentPanel() && footer.IsLoaded && footer.ActualHeight > 0 && scroll.ScrollableHeight > 1);
                await LayoutAsync(panel);
            }
            finally { TraceExpansion("end"); }
            Require(scroll.HorizontalScrollMode == ScrollMode.Disabled
                && scroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled
                && scroll.ViewportWidth > 0 && scroll.ViewportHeight > 0 && scroll.ScrollableHeight > 1,
                $"{width}：弹幕面板缺少有限视口或纵向滚动范围");
            await ScrollProbeAsync(scroll, 0);
            var bar = Descendants(scroll).OfType<ScrollBar>()
                .SingleOrDefault(candidate => candidate.Name == "VerticalScrollBar" && BelongsTo(candidate, scroll))
                ?? throw new InvalidOperationException($"{width}：弹幕面板未找到自己的原生纵向滚动条");
            var content = scroll.Content as FrameworkElement
                ?? throw new InvalidOperationException($"{width}：弹幕面板没有可测量的正文");
            var barBounds = Bounds(bar, presenter);
            var contentBounds = Bounds(content, presenter);
            var pixel = 1 / (panel.XamlRoot?.RasterizationScale ?? 1);
            var barInset = presenter.ActualWidth - barBounds.Right;
            var contentInset = presenter.ActualWidth - contentBounds.Right;
            var reading = $"{width} DIP：浮层宽={presenter.ActualWidth:0.00}，滚动条={barBounds}，正文={contentBounds}，"
                + $"滚动条右距={barInset:0.00}，正文右距={contentInset:0.00}，视口宽={scroll.ViewportWidth:0.00}";
            File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, $"danmaku-flyout-scroll-lane-{width}.txt"), reading);
            Require(bar.Visibility == Visibility.Visible && barBounds.Width > 0 && barBounds.Height > 0
                && barInset >= -pixel && barInset <= 3 + pixel, $"原生纵向滚动条未贴到弹层右侧：{reading}");
            Require(contentBounds.Width > 0 && contentBounds.Right <= barBounds.Left + pixel && contentInset <= 28 + pixel,
                $"弹幕正文未用足可用宽度或压住滚动条：{reading}");
            var row = Get<WrapRow>(panel, "DisplayOptionsRow");
            var scale = Get<CheckBox>(panel, "ScaleCheck");
            var subtitle = Get<CheckBox>(panel, "SubtitleCheck");
            var source = Get<TextBlock>(panel, "SingleSourceLabel");
            Require(source.Visibility == Visibility.Visible && source.Text == "弹弹play"
                && Get<SelectorBar>(panel, "SearchTabs").Visibility == Visibility.Collapsed,
                "单一来源没有和弹幕库标题合为一组");
            var originalHeight = scale.ActualHeight;
            if (width == 360)
                scale.Content = "弹幕随窗口缩放，" + new string('幕', 70);
            await LayoutAsync(row);
            var first = Bounds(scale, row);
            var second = Bounds(subtitle, row);
            Require(first.Width > 0 && second.Width > 0 && first.Right <= row.ActualWidth + 1
                && second.Right <= row.ActualWidth + 1, $"{width}：显示选项越过可用宽度");
            Require(width == 1100
                    ? second.Left >= first.Right + row.Spacing - 1 && second.Top < first.Bottom - 1
                    : first.Height > originalHeight && second.Top >= first.Bottom + row.RowSpacing - 1,
                $"{width}：显示选项没有按可用空间排布，第一项 {first}，第二项 {second}");
            if (width == 1100)
            {
                row.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.2 });
                await UntilAsync(() => Bounds(row, scroll).Top >= -1 && Bounds(row, scroll).Bottom <= scroll.ViewportHeight + 1);
                await SaveProbeScreenAsync("player-danmaku-flyout-display-screen.png", PopupContaining(presenter));
            }

            // 按钮现在位于 Expander 内，按钮下方另有模板内边距。滚到正文末端再量完整按钮。
            await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
            await UntilAsync(() => scroll.VerticalOffset > 0 && scroll.VerticalOffset >= scroll.ScrollableHeight - 1);
            var footerBounds = Bounds(footer, scroll);
            Require(footerBounds.Top >= -1 && footerBounds.Bottom <= scroll.ViewportHeight + 1,
                $"{width}：滚到底后恢复默认按钮仍未完整进入视口 {footerBounds}");
            Require(scroll.ScrollableWidth < 1 && Math.Abs(scroll.HorizontalOffset) < 1,
                $"{width}：定位底部按钮后出现横向滚动或位移");
            var tabs = Get<SelectorBar>(panel, "PanelTabs");
            Require(Bounds(tabs, panel).Bottom <= Bounds(scroll, panel).Top + 1
                && Bounds(Get<Button>(panel, "SettingsButton"), panel).Top >= -1, "滚动后分页或设置被卷走");
            tabs.SelectedItem = Get<SelectorBarItem>(panel, "MatchTab");
            await LayoutAsync(panel);
            Require(Get<StackPanel>(panel, "Matching").Visibility == Visibility.Visible && scroll.VerticalOffset < 1,
                "切页没有回到表单顶部");
            Require(Bounds(presenter, _root).Top >= caption.Bottom - 1, "切换到匹配页后浮层遮挡标题按钮");
            await SaveProbeScreenAsync($"player-danmaku-match-{width}-screen.png", PopupContaining(presenter));
        }
        finally
        {
            Call(page, "CloseDanmakuPanel");
            if (width == 360)
            {
                ResizeProbeClient(width, 720);
                await LayoutAsync(page);
            }
        }

        static Rect Bounds(FrameworkElement element, UIElement relativeTo) =>
            element.TransformToVisual(relativeTo).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

        static bool BelongsTo(ScrollBar bar, ScrollViewer scroll)
        {
            for (var ancestor = VisualTreeHelper.GetParent(bar); ancestor is not null; ancestor = VisualTreeHelper.GetParent(ancestor))
                if (ancestor is ScrollViewer owner) return ReferenceEquals(owner, scroll);
            return false;
        }
    }

    private sealed class DanmakuSendTransport : HttpMessageHandler
    {
        public int Posts { get; private set; }
        public int GetComments { get; private set; }
        public bool CommentMatchesDraft { get; private set; }
        public double Time { get; private set; }
        public bool Fail { get; set; }
        public TaskCompletionSource<HttpResponseMessage>? Pending { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                Posts++;
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Time = body.RootElement.GetProperty("time").GetDouble();
                CommentMatchesDraft = body.RootElement.GetProperty("comment").GetString() == "已发送";
                if (Pending is { } pending) return await pending.Task; // 故意模拟取消之后仍确认成功。
                return Json(new { success = !Fail, errorCode = Fail ? 1 : 0, cid = 13 });
            }
            if (request.RequestUri!.AbsolutePath.Contains("/search/", StringComparison.Ordinal))
                return Json(new
                {
                    success = true,
                    errorCode = 0,
                    hasMore = true,
                    animes = new[] { new { animeTitle = "测试作品", episodes = new[] { new { episodeId = 230001, episodeTitle = "第1话" } } } },
                });
            GetComments++;
            return Fail ? Json(new { success = false, errorCode = 1 }) : Json(new { comments = Array.Empty<object>() });
        }
    }

    private sealed class DanmakuProbeHandle : IPlaybackHandle
    {
        public bool HasControlChannel => false;
        public bool? PictureInHostWindow => true;
        public bool IsPaused => false;
        public event Action<bool>? PauseChanged { add { } remove { } }
        public Task<double?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(100);
        public Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("禁止播放");
        public Task StopAsync() => Task.CompletedTask;
        public Task ShowMessageAsync(string text) => Task.CompletedTask;
        public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MpvTrack>>([]);
        public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken) => Task.FromResult<double?>(null);
        public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private async Task DanmakuNoticeAsync()
    {
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = CreateFixture();
        var settings = fixture.Settings;
        settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv;
        settings.Danmaku.Enabled = settings.Danmaku.Show = true;
        settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
        settings.Danmaku.DanmuApiBaseUrl = "https://danmu.invalid";
        using var transport = new FakeTransport
        {
            Reply = (_, _) => Task.FromResult(Json(new
            {
                success = true,
                errorCode = 0,
                isMatched = false,
                matches = Array.Empty<object>(),
                animes = Array.Empty<object>()
            }))
        };
        using var client = new DandanPlayClient(settings, CreateProbePaths("danmaku-notice").Root, transport);
        var shaders = new ShaderGroupResolver(settings.Shaders);
        var playback = new PlaybackService(fixture.Session, settings, () => throw new InvalidOperationException("禁止实际播放"),
            new PlaybackPlanner(settings, shaders), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client);
        Field(playback, "_current", new DanmakuProbeHandle());
        vm.Connect();
        var shell = new ShellPage();
        var page = Get<PlayerPage>(shell, "Player");
        var toast = Get<InfoBar>(shell, "Toast");
        var originalTheme = ThemeHost.Current;
        var transparency = ThemeHost.TransparencyEnabled;
        page.Attach(vm, shell, _window!);
        vm.DanmakuMatchFailed += shell.NotifyDanmakuMatchFailed;
        _root.Children.Add(shell);
        try
        {
            shell.ShowPlayer(true);
            var image = new BitmapImage();
            using (var stream = new MemoryStream(await FixtureImageAsync(640, 360)).AsRandomAccessStream()) await image.SetSourceAsync(stream);
            Get<Grid>(page, "VideoHost").Background = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAtClientSizeAsync(shell, 1100, 640);
            var movie = new EmbyItem { Type = EmbyItemType.Movie, Name = "测试作品" };
            vm.ResetDanmaku(movie);
            await vm.AutoMatchDanmakuAsync(movie);
            await LayoutAsync(shell);
            Require(transport.Requests.Count > 0 && shell.NoticeShown && toast.Severity == InfoBarSeverity.Warning
                && toast.Message.Contains("没有找到匹配", StringComparison.Ordinal), $"弹幕未匹配提示未出现：{vm.DanmakuStatus} / {toast.Message}");
            var backdrop = Descendants(toast).OfType<Border>().Single(b => b.Name == "ContentRoot");
            var close = Descendants(toast).OfType<Button>().Single(b => b.Name == "CloseButton");
            // 焦点停留可暂停倒计时，避免多主题实屏取证把六秒提示耗尽。
            Require(close.Focus(FocusState.Programmatic), "关闭按钮无法取得焦点");
            foreach (var theme in UiThemes.All)
            {
                ThemeHost.Apply(theme);
                await CheckSurfaceAsync(theme.Id == UiThemes.DefaultId ? "dark" : null);
            }
            ThemeHost.Apply(new UiSettings { Theme = UiThemes.DefaultId, AppearanceMode = UiThemes.ModeLight, TransparencyEffects = true });
            await CheckSurfaceAsync("light");
            ThemeHost.Apply(originalTheme, transparencyEnabled: false);
            Require(toast.Background is AcrylicBrush { AlwaysUseFallback: true }, "关闭透明效果时未切换到回退色");
            ThemeHost.Apply(originalTheme, transparency);

            async Task CheckSurfaceAsync(string? shot)
            {
                await LayoutAsync(shell);
                var theme = ThemeHost.Current;
                Require(shell.NoticeShown && toast.Background is AcrylicBrush && backdrop.Background is SolidColorBrush { Color.A: 0 }
                    && toast.ActualTheme == (theme.IsDark ? ElementTheme.Dark : ElementTheme.Light),
                    $"{theme.Id} 匹配提示材质错误：{toast.ActualTheme} / {toast.Background?.GetType().Name} / {(backdrop.Background as SolidColorBrush)?.Color}");
                if (shot is not null) await SaveProbeScreenAsync($"player-danmaku-miss-{shot}-screen.png");
            }
            _window!.Fullscreen = true;
            Field(page, "_onStage", true);
            await LayoutAsync(shell);
            var keys = (Momoka.Shell.Windowing.IWin32KeySink)page;
            const int escape = (int)Windows.System.VirtualKey.Escape;
            Require(shell.NoticeShown && keys.Handle(escape, extended: false) && !shell.NoticeShown, "Esc 未优先关闭提示");
            keys.Handle(escape, extended: false, released: true);
            await UntilAsync(() => !toast.IsOpen);
            Require(_window.Fullscreen && page.Visibility == Visibility.Visible, "首次 Esc 同时退出了全屏或播放");
            keys.Handle(escape, extended: false);
            keys.Handle(escape, extended: false, released: true);
            await UntilAsync(() => !_window.Fullscreen && !Get<bool>(page, "_changingWindow"));
            shell.Notify("普通警告", InfoBarSeverity.Warning);
            await LayoutAsync(shell);
            Require(shell.NoticeShown && toast.Background is SolidColorBrush { Color.A: > 0 }, "普通警告沿用了弹幕提示材质");
            Invoke(close);
            await UntilAsync(() => !toast.IsOpen);

            vm.ResetDanmaku(null);
            _root.Children.Remove(shell);
            using var moviePilot = new MoviePilotClient(new RejectNetwork());
            var preferences = CreateMotionSettingsPage(fixture, moviePilot, CreateProbePaths("danmaku-notice-settings"));
            using (MountProbePage(preferences, restoreWindow: true))
            {
                BeginSettingsFixtureVisit(preferences);
                await preferences.ViewModel.ReloadAsync();
                preferences.SelectedCategory = "弹幕";
                await LayoutAtClientSizeAsync(preferences, 1100, 800);
                await WaitForSettingsSettledAsync(preferences);
                await ToggleMatchNoticeAsync(preferences, fixture, false);
                await SaveProbeScreenAsync("settings-danmaku-match-notice-off-screen.png");
            }
            _root.Children.Add(shell);
            page.ShowChromeForShot(null, sampleMinimize: false);
            await LayoutAtClientSizeAsync(shell, 1100, 640);
            var before = transport.Requests.Count;
            var next = new EmbyItem { Type = EmbyItemType.Movie, Name = "另一部测试作品" };
            Field(vm, "_nowPlaying", next);
            vm.ResetDanmaku(next);
            await UntilAsync(() => transport.Requests.Count > before && vm.DanmakuStatus.Contains("没有找到", StringComparison.Ordinal));
            await LayoutAsync(shell);
            Require(!shell.NoticeShown && !toast.IsOpen, "关闭匹配失败提示后仍然弹出通知");
            InvokeButton(Get<Button>(page, "DanmakuButton"));
            await UntilAsync(() => Get<Flyout?>(page, "_danmakuFlyout") is { IsOpen: true, Content: DanmakuPanel { IsLoaded: true } });
            var flyout = Get<Flyout>(page, "_danmakuFlyout");
            var panel = (DanmakuPanel)flyout.Content;
            Get<SelectorBar>(panel, "PanelTabs").SelectedItem = Get<SelectorBarItem>(panel, "MatchTab");
            await LayoutAsync(panel);
            Require(Get<Border>(panel, "StatusStrip").Child is TextBlock { ActualHeight: > 0 } reason
                && reason.Text == vm.DanmakuStatus && Get<StackPanel>(panel, "Matching").ActualHeight > 0,
                "关闭匹配失败提示后面板未显示失败原因或手动搜索入口");
            await SaveProbeScreenAsync("player-danmaku-match-notice-off-screen.png", PopupContaining(panel));
            flyout.Hide();
            await UntilAsync(() => !flyout.IsOpen);
        }
        finally
        {
            ThemeHost.Apply(originalTheme, transparency);
            _window!.Fullscreen = false;
            vm.DanmakuMatchFailed -= shell.NotifyDanmakuMatchFailed;
            Field(playback, "_current", null);
            Field(page, "_onStage", false);
            page.Detach();
            page.Shutdown();
            _root.Children.Remove(shell);
            await vm.ShutdownAsync();
        }
    }
}
