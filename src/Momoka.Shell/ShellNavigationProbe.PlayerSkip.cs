using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Shell.Windowing;
using Windows.Foundation;
using Windows.System;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>假播放句柄只记录命令；不创建 mpv、不读取媒体或真实帐号，也不上报观看记录。</summary>
    private async Task PlayerSkipAsync()
    {
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = CreateFixture();
        fixture.Settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        fixture.Settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv;
        fixture.Settings.Playback.SkipSections = SkipSectionMode.Ask;
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, "player-skip"));
        paths.EnsureCreated();
        using var client = new DandanPlayClient(fixture.Settings, Path.Combine(paths.Root, "cache"), new RejectNetwork());
        var shaders = new ShaderGroupResolver(fixture.Settings.Shaders);
        var playback = new PlaybackService(fixture.Session, fixture.Settings, () => throw new InvalidOperationException("跳过探针禁止创建播放后端"),
            new PlaybackPlanner(fixture.Settings, shaders, paths.ShaderCacheDirectory, paths.ScreenshotDirectory), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client);
        var handle = new SkipProbeHandle();
        Field(playback, "_current", handle);
        var page = new PlayerPage();
        page.Attach(vm, new ShellPage(), _window!);
        _root.Children.Add(page);
        page.ShowChromeForShot(null, sampleMinimize: false);
        var button = Get<Button>(page, "SkipButton");
        var row = Get<StackPanel>(page, "SkipRow");
        var text = Get<TextBlock>(page, "SkipText");
        var skips = Get<SkipCoordinator>(vm, "_skips");
        var opening = new SkipSection(SkipSectionKind.Opening, 30, 120, "片头");
        var ending = new SkipSection(SkipSectionKind.Ending, 1400, 1500, "片尾");
        var report = new List<string>();
        using var savedMotion = new ProbeMotionScope();
        try
        {
            // 前一条播放用例可能留下窄窗口；通用 OSD 间距检查按足够容纳长标题的窗口档执行。
            ResizeProbeClient(1100, 680);
            _window!.SynchronizeContentLayout();
            await LayoutAsync(page);
            // 负向覆盖：检查不能把重新塞入的提示文字或竖排内容误认为已简化。同步还原，不提交一帧坏界面。
            var extraTip = new TextBlock { Text = "不应出现在按钮里的提示" };
            row.Children.Add(extraTip);
            try { Require(!page.SkipContentIsSimple, "单行检查没有发现额外提示"); }
            finally { row.Children.Remove(extraTip); }
            var orientation = row.Orientation;
            row.Orientation = Orientation.Vertical;
            try { Require(!page.SkipContentIsSimple, "单行检查没有发现竖排内容"); }
            finally { row.Orientation = orientation; }
            Require(page.SkipContentIsSimple, "负向夹具还原后按钮仍不是单行");
            var mapping = page.ProbeSkipAndChapters();
            Require(mapping.Ok, mapping.Detail);
            var narration = page.ProbeNarration();
            Require(narration.Ok, narration.Detail);
            var clearance = page.ProbeClearance();
            Require(clearance.Ok, clearance.Detail);

            // 播放器兜底接线：Emby 只认出片头时，mpv 的章节表到了要补片尾，且不撤掉已经摆着的片头提示。
            var serverOpening = new SkipSection(SkipSectionKind.Opening, 5, 95, "片头");
            Field(vm, "_embySkipSections", (IReadOnlyList<SkipSection>)[serverOpening]);
            skips.Begin([serverOpening], 1500);
            Field(vm, "_playerUp", true);
            SetStatus(10);
            Require(vm.SkipOffered && vm.SkipCaption == "跳过片头", "播放器兜底夹具的服务器片头提示没有摆出来");

            SetStatus(10,
            [
                new SkipChapter(0, "OP"),
                new SkipChapter(90, "正片"),
                new SkipChapter(1380, "ED"),
                new SkipChapter(1440, "预告")
            ]);
            var supplemented = skips.Sections;
            Require(supplemented.Count == 2, "播放器章节到了没有补上缺的片尾");
            Require(supplemented[0] == serverOpening, "Emby 的片头被播放器替换了");
            Require(supplemented[1].Kind == SkipSectionKind.Ending
                && supplemented[1].Origin == SkipSectionOrigin.Player
                && supplemented[1].Start == 1380 && supplemented[1].End == 1440,
                "播放器片尾的落点或来源不对");
            Require(vm.SkipOffered && vm.SkipCaption == "跳过片头", "补片尾时把片子头的提示撤掉了");

            SetStatus(1400);
            Require(vm.SkipOffered && vm.SkipCaption == "跳过片尾", "播放器片尾没有接上跳过提示");
            report.Add("播放器兜底：Emby 片头保留，mpv 章节补出片尾 1380–1440，提示来源与落点正确。");

            // 回归：Emby 的章节表与 mpv 的完全一样时，chaptersChanged 为假；兜底仍必须跑一次，
            // 否则「Emby 没标片头、播放器能认出来」的片子永远不出按钮。
            IReadOnlyList<SkipChapter> sameChapters =
            [
                new SkipChapter(0, "OP"),
                new SkipChapter(90, "正片"),
                new SkipChapter(1380, "ED"),
                new SkipChapter(1440, "预告")
            ];
            SetStatus(10, sameChapters);
            Field(vm, "_embySkipSections", (IReadOnlyList<SkipSection>)[]);
            skips.Begin([], 1500);
            Field(vm, "_playerSkipSeeded", false);
            SetStatus(10, sameChapters);
            var fallbackOnly = skips.Sections;
            Require(fallbackOnly.Count == 2
                && fallbackOnly[0].Kind == SkipSectionKind.Opening
                && fallbackOnly[0].Origin == SkipSectionOrigin.Player
                && fallbackOnly[1].Kind == SkipSectionKind.Ending
                && fallbackOnly[1].Origin == SkipSectionOrigin.Player,
                "章节表与 Emby 相同时播放器兜底没有跑");
            Require(vm.SkipOffered && vm.SkipCaption == "跳过片头", "章节表相同时播放器兜底没有摆出片头提示");
            report.Add("播放器兜底：章节表与 Emby 相同（chaptersChanged=false）时仍会补片头/片尾。");

            skips.Begin([], 0);
            Field(vm, "_embySkipSections", (IReadOnlyList<SkipSection>)[]);
            Field(vm, "_playerSkipSeeded", false);
            SetStatus(0);
            Require(!vm.SkipOffered, "兜底夹具清理后仍留着跳过提示");

            vm.Title = "跳过按钮 · 离线验证";
            vm.Subtitle = "仅图标和标题 · 没有提示文字或倒计时";
            await CheckSkipMotionAsync();
            await CheckBrightSkipAsync();
            foreach (var (width, height, section) in new[] { (1100, 680, opening), (760, 500, ending) })
            {
                ResizeProbeClient(width, height);
                page.ShowChromeForShot(null, sampleMinimize: false);
                Arm(section);
                await UntilAsync(() => VisibilityReveal.CurrentBoard(button) is null);
                await SettlePictureAsync();
                CheckLayout(fullscreen: false);
                await SaveSkipShotAsync($"player-skip-{width}");
                if (width == 1100)
                {
                    Require(VisualStateManager.GoToState(button, "PointerOver", false), "跳过按钮没有悬停态");
                    await SaveSkipShotAsync("player-skip-hover");
                    Require(VisualStateManager.GoToState(button, "Pressed", false), "跳过按钮没有按下态");
                    await SaveSettledFrameAsync(button, "player-skip-pressed-render.png");
                    await SettlePictureAsync();
                    await SaveProbeScreenAsync("player-skip-pressed-screen.png");
                    VisualStateManager.GoToState(button, "Normal", false);
                }
            }

            await CheckShortWindowsAsync();
            _window!.ToggleMaximize();
            await UntilAsync(() => _window.IsMaximized);
            Arm(opening);
            await SettlePictureAsync();
            CheckLayout(fullscreen: true);
            await SaveSkipShotAsync("player-skip-maximized");

            _window.Fullscreen = true;
            Arm(ending);
            await SettlePictureAsync();
            CheckLayout(fullscreen: true);
            await SaveSkipShotAsync("player-skip-fullscreen");

            // Invoke 走真实 Button.Command；回车、Delete 和 Esc 走页面与键盘共用的处理器，只记录假句柄命令。
            Arm(opening);
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button) ?? new ButtonAutomationPeer(button);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => handle.Commands.Any(command => command.StartsWith("seek|", StringComparison.Ordinal)));
            Require(handle.Commands.Contains("seek|120|absolute+exact") && !vm.SkipOffered, "点击没有跳到片头结尾并收起按钮");
            Require(!handle.Commands.Any(command => command.Contains("pause", StringComparison.Ordinal)), "跳过按钮错误地暂停了播放");
            Require(!handle.Commands.Any(command => command.StartsWith("show-text|", StringComparison.Ordinal)),
                "跳过后仍在画面上显示已跳过提示");

            Arm(ending);
            ((IWin32KeySink)page).Handle((int)VirtualKey.Enter, extended: false);
            // 片尾落点保留现有规则：停在总时长前半秒，由播放器自然走到 EOF。
            Require(handle.Commands.Contains("seek|1499.5|absolute+exact") && !vm.SkipOffered, "回车没有接受片尾提示或改变了原有 EOF 落点");
            Arm(opening);
            ((IWin32KeySink)page).Handle((int)VirtualKey.Delete, extended: true);
            Require(!vm.SkipOffered && handle.Commands.Count == 0 && _window.Fullscreen,
                "Delete 没有只取消提示，或误退出全屏/执行命令");
            vm.ApplySkipOffer();
            Require(!vm.SkipOffered, "取消后仍在同一区间又冒出提示");

            Arm(opening);
            // 与窗口命令自检相同，匿名页面只在此次窗口切换期间上台，检查真实退全屏结果。
            var wasOnStage = Get<bool>(page, "_onStage");
            Field(page, "_onStage", true);
            try
            {
                ((IWin32KeySink)page).Handle((int)VirtualKey.Escape, extended: false);
                await UntilAsync(() => !_window.Fullscreen && !Get<bool>(page, "_changingWindow"));
                Require(vm.SkipOffered && !handle.Commands.Any(command => command.StartsWith("seek|", StringComparison.Ordinal)),
                    "Esc 退全屏时误执行跳过或收起提示");
            }
            finally { Field(page, "_onStage", wasOnStage); }
            ((IWin32KeySink)page).Handle((int)VirtualKey.Delete, extended: true);
            Require(!vm.SkipOffered, "Esc 退出全屏之后 Delete 关不掉提示");
            vm.ApplySkipOffer();
            Require(!vm.SkipOffered, "取消后仍在同一区间又冒出提示");

            Arm(opening);
            SetStatus(31, paused: true);
            vm.ApplySkipOffer();
            Require(vm.SkipOffered, "暂停错误地撤掉了提示");
            SetStatus(46.1);
            vm.ApplySkipOffer();
            Require(!vm.SkipOffered && button.Visibility == Visibility.Collapsed, "移除倒计时条后十五秒时限失效");
            Arm(opening);
            Field(playback, "_current", null);
            vm.ApplySkipOffer();
            Require(button.Visibility == Visibility.Collapsed, "没有可控制播放时还显示跳过按钮");
            report.Add("点击、回车确认、Delete 取消、Esc 退全屏、暂停保持、十五秒过期和无播放隐藏均通过；未创建播放后端。");
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "player-skip-layout.txt"), report, new UTF8Encoding(false));
        }
        finally
        {
            savedMotion.Restore();
            _window!.Fullscreen = false;
            if (_window.IsMaximized) _window.ToggleMaximize();
            Field(playback, "_current", null);
            Field(vm, "_playerUp", false);
            page.Detach();
            page.Shutdown();
            _root.Children.Remove(page);
            page.ReleaseVideoSurface();
            await vm.ShutdownAsync();
        }

        async Task CheckSkipMotionAsync()
        {
            HomeMotion.ApplyPreference(true);
            await SettlePictureAsync();
            Arm(opening);
            Require(button.Visibility == Visibility.Visible && button.IsEnabled && button.IsHitTestVisible,
                "跳过动作在入场前就应可用");
            var board = VisibilityReveal.CurrentBoard(button);
            if (HomeMotion.AnimationsEnabled)
            {
                if (board is null) throw new InvalidOperationException("跳过提示没有入场");
                board.Pause();
                foreach (var ms in new[] { 0, 54, 115 })
                {
                    board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                    await SettlePictureAsync();
                    Require(button.Opacity is >= 0.65 and < 1 && button.IsHitTestVisible && vm.SkipOffered,
                        $"跳过提示 {ms}ms 不可用或没有中间帧 {button.Opacity:F3}");
                    CheckLayout(false);
                    var shift = ((Microsoft.UI.Xaml.Media.TranslateTransform)row.RenderTransform).X;
                    Require(shift is >= -6 and < 0 && (ms != 0 || Math.Abs(shift + 6) < 0.01),
                        $"跳过提示的图文位移不符：{ms}ms，{shift:F2}");
                    report.Add($"跳过 {ms}ms，亮度 {button.Opacity:F3}，图文位移 {shift:F2}，按钮底边 {Bounds(button).Bottom:F2}，控制行顶 {Bounds(Get<Grid>(page, "TransportRow")).Top:F2}");
                    await SaveProbeScreenAsync($"player-skip-{ms:000}-screen.png");
                }
            }
            HomeMotion.ApplyPreference(false);
            Require(VisibilityReveal.CurrentBoard(button) is null && button.Opacity == 1 && vm.SkipOffered
                && row.RenderTransform is not Microsoft.UI.Xaml.Media.TranslateTransform { X: not 0 },
                "中途关动画后跳过按钮未落定");
            await SettlePictureAsync();
            CheckLayout(false);
            await SaveProbeScreenAsync("player-skip-disabled-screen.png");
            ((IWin32KeySink)page).Handle((int)VirtualKey.Delete, extended: true);
            Require(!vm.SkipOffered && button.Visibility == Visibility.Collapsed, "关闭动画后取消失败");
            await SettlePictureAsync();
            HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, HomeMotion.GpuPreferenceEnabled);
            Arm(ending);
            if (HomeMotion.AnimationsEnabled)
            {
                var fade = VisibilityReveal.CurrentBoard(button) ?? throw new InvalidOperationException("精简档没有淡入");
                fade.Pause();
                fade.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(45));
                await SettlePictureAsync();
                CheckLayout(false);
                Require(button.Opacity is >= 0.65 and < 1 && button.IsHitTestVisible
                    && row.RenderTransform is not Microsoft.UI.Xaml.Media.TranslateTransform { X: not 0 },
                    "精简档没有仅淡入或命中丢失");
                report.Add($"精简档 45ms，亮度 {button.Opacity:F3}，图文不横移");
                await SaveProbeScreenAsync("player-skip-reduced-screen.png");
            }
            ((IWin32KeySink)page).Handle((int)VirtualKey.Delete, extended: true);
            var pending = VisibilityReveal.CurrentBoard(button) is not null;
            Require(!vm.SkipOffered && button.Visibility == Visibility.Collapsed && handle.Commands.Count == 0,
                $"精简档取消未立即收起或误跳过，提示 {vm.SkipOffered}，可见性 {button.Visibility}，命令 {handle.Commands.Count}");
            // VisibilityReveal.Hidden 在同一优先级的下一次调度才复位，以便同轮先清空再填回时接续入场。
            // 跟在它后面取第一份回执。精简档的时钟已暂停，若漏清不会靠自然结束蒙混过关。
            var cleanup = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Require(button.DispatcherQueue.TryEnqueue(() => cleanup.TrySetResult(
                VisibilityReveal.CurrentBoard(button) is null && button.Opacity == 1)), "精简档取消后无法排队检验复位");
            Require(await cleanup.Task.WaitAsync(TimeSpan.FromSeconds(2)), "精简档取消下一轮仍有残留时钟或透明度");
            await SettlePictureAsync();
            Require(!vm.SkipOffered && button.Visibility == Visibility.Collapsed && handle.Commands.Count == 0
                && VisibilityReveal.CurrentBoard(button) is null, "精简档取消后提示复活或误跳过");
            report.Add($"精简档 Delete 同步收起，待复位时钟 {pending}，下一轮停表、透明度 1，两帧后未复活、命令数 0。");
            HomeMotion.ApplyPreference(true);
            Arm(opening);
            var invoke = new ButtonAutomationPeer(button);
            ((IInvokeProvider)invoke.GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => !vm.SkipOffered && VisibilityReveal.CurrentBoard(button) is null);
            Require(handle.Commands.Count(command => command == "seek|120|absolute+exact") == 1
                && button.Visibility == Visibility.Collapsed, "跳过入场中点击未执行一次或复活");
            await SettlePictureAsync();
        }

        async Task CheckBrightSkipAsync()
        {
            // 沿用暗底用例的播放状态和同一颗按钮。用匿名白色背景做另一端对照，屏幕像素独立验算。
            if (!HomeMotion.AnimationsEnabled)
            {
                report.Add("系统未允许动画，白底中帧和快速接续未取证。");
                return;
            }
            var host = Get<Grid>(page, "VideoHost");
            var saved = host.Background;
            var log = Path.Combine(_options.Paths.LogDirectory, "player-skip-white.jsonl");
            File.WriteAllText(log, "");
            try
            {
                host.Background = new SolidColorBrush(Microsoft.UI.Colors.White);
                await SettlePictureAsync();
                Require(!vm.SkipOffered && button.Visibility == Visibility.Collapsed, "白底对照仍有跳过按钮");
                await SaveProbeScreenAsync("player-skip-white-empty-screen.png");
                Arm(opening);
                var board = VisibilityReveal.CurrentBoard(button) ?? throw new InvalidOperationException("白底无入场时钟");
                board.Pause();
                Rect? fixedTarget = null;
                var opacity = 0d;
                var offset = -7d;
                foreach (var ms in new[] { 0, 54, 115 })
                {
                    board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                    await SettlePictureAsync();
                    var shift = ((TranslateTransform)row.RenderTransform).X;
                    Require(button.Opacity > opacity && button.Opacity < 1 && shift > offset && shift < 0
                        && (ms != 0 || Math.Abs(shift + 6) < 0.01), $"白底 {ms}ms 淡入或位移不连续");
                    opacity = button.Opacity;
                    offset = shift;
                    await CaptureAsync($"{ms:000}", "跳过片头");
                }

                // 同一轮撤回和重新给出另一片段。下轮旧清理若误停表，暂停的中间帧会提前落定。
                Cancel();
                Arm(ending);
                await SettlePictureAsync();
                Require(ReferenceEquals(board, VisibilityReveal.CurrentBoard(button))
                    && Math.Abs(button.Opacity - opacity) < 0.001 && Math.Abs(((TranslateTransform)row.RenderTransform).X - offset) < 0.01,
                    "同轮换片段时重复入场或误执行前一次收起");
                await CaptureAsync("continued", "跳过片尾");
                Cancel();
                await SettlePictureAsync();
                Require(!vm.SkipOffered && button.Visibility == Visibility.Collapsed && VisibilityReveal.CurrentBoard(button) is null
                    && button.Opacity == 1 && handle.Commands.Count == 0, "第二次撤回后回弹或误发命令");
                Arm(opening);
                var fresh = VisibilityReveal.CurrentBoard(button);
                Require(fresh is not null && !ReferenceEquals(board, fresh), "真正收起后重进未建立新的入场时钟");
                await UntilAsync(() => VisibilityReveal.CurrentBoard(button) is null);
                await SettlePictureAsync();
                Require(button.Opacity == 1 && row.RenderTransform is not TranslateTransform { X: not 0 }, "重进未落定");
                await CaptureAsync("settled", "跳过片头");
                Cancel();
                await SettlePictureAsync();
                Require(!vm.SkipOffered && button.Visibility == Visibility.Collapsed && handle.Commands.Count == 0,
                    "重进后取消仍有可见提示或误发命令");
                report.Add("白底入场、同轮片头换片尾、下一轮收起和重新入场通过，未误发命令。对比度另按实屏验算。");

                void Cancel()
                {
                    ((IWin32KeySink)page).Handle((int)VirtualKey.Delete, extended: true);
                    Require(!vm.SkipOffered && button.Visibility == Visibility.Collapsed && handle.Commands.Count == 0,
                        "白底入场中取消没有立即收起或触发命令");
                }

                async Task CaptureAsync(string phase, string caption)
                {
                    CheckLayout(false);
                    var target = Bounds(button);
                    fixedTarget ??= target;
                    var point = button.TransformToVisual(_root).TransformPoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
                    Require(vm.SkipOffered && text.Text == caption && button.IsEnabled && target == fixedTarget.Value
                        && VisualTreeHelper.FindElementsInHostCoordinates(point, _root).Contains(button) && handle.Commands.Count == 0,
                        $"白底 {phase} 的文案、命中、外框或发令状态不符");
                    await SaveProbeScreenAsync($"player-skip-white-{phase}-screen.png");
                    File.AppendAllText(log, JsonSerializer.Serialize(new
                    {
                        phase,
                        caption,
                        scale = page.XamlRoot.RasterizationScale,
                        width = page.ActualWidth,
                        height = page.ActualHeight,
                        box = new[] { target.Left, target.Top, target.Right, target.Bottom },
                        opacity = button.Opacity,
                        offset = (row.RenderTransform as TranslateTransform)?.X ?? 0,
                        commands = handle.Commands.Count
                    }) + "\n");
                }
            }
            finally { host.Background = saved; }
        }

        async Task CheckShortWindowsAsync()
        {
            var rail = Get<FrameworkElement>(page, "Rail");
            var title = Get<FrameworkElement>(page, "TitleStrip");
            var bar = Get<Grid>(page, "Bar");
            var caption = vm.SkipCaption;
            var font = text.FontSize;
            try
            {
                // 先量当前底栏，再按普通档设计值跨过整格下限和水平让位两端。留意宽度变化也会影响底栏高度。
                ResizeProbeClient(560, 360);
                await SettlePictureAsync();
                CheckLayout(false);
                await SaveSkipShotAsync("player-skip-short");
                Require(Math.Abs(title.ActualHeight - 96) < 1, "未开启弹幕输入时标题拖动带未保持原高");
                var occupied = (int)Math.Round(title.ActualHeight + bar.ActualHeight);
                var lastInset = double.NaN;
                double maxStep = 0;
                // 窄窗整段逐点收短，覆盖开始横移、横移途中与结束横移。每次都等两次真渲染，
                // 只量已上树的布局，逐点不抓图，不重复等待抓屏需要的静置时间。
                for (var available = 190; available >= 140; available--)
                {
                    var height = occupied + available;
                    ResizeProbeClient(560, height);
                    _window!.SynchronizeContentLayout();
                    page.UpdateLayout();
                    await TwoFramesAsync();
                    CheckLayout(false);
                    var inset = page.ActualWidth - Bounds(button).Right;
                    var step = double.IsNaN(lastInset) ? 0 : inset - lastInset;
                    Require(Math.Abs(height - page.ActualHeight) <= 1 && step is >= -1 and <= 2,
                        $"矮窗 {height} 未命中或跳过按钮横跳 {lastInset:F1} → {inset:F1}");
                    maxStep = Math.Max(maxStep, Math.Abs(step));
                    lastInset = inset;
                }
                report.Add($"矮窗 {occupied + 190} → {occupied + 140}，51 个实窗高度逐点右沿最大位移 {maxStep:F1}。");
                ResizeProbeClient(560, occupied + 315);
                await SettlePictureAsync();
                var stationary = Bounds(rail);
                var lastButton = Bounds(button);
                double maxTravel = 0;
                for (var points = 15; points <= 32; points++)
                {
                    text.FontSize = points;
                    await SettlePictureAsync();
                    var current = Bounds(button);
                    var shift = Math.Abs(current.Right - lastButton.Right);
                    var grow = Math.Abs(current.Height - lastButton.Height);
                    Require(shift <= 4 * grow + 2 && stationary == Bounds(rail), "放大字号时按钮突跳或音量热区移动");
                    Require(current.Right <= stationary.Left - 7 || current.Top >= stationary.Bottom + 2,
                        "放大字号时音量热区与跳过按钮没有净距");
                    lastButton = current;
                    maxTravel = Math.Max(maxTravel, shift);
                }
                report.Add($"字号逐点 14 → 32，按钮右沿单步最大位移 {maxTravel:F1}，音量热区保持 {stationary}");
                text.FontSize = font;
                ResizeProbeClient(320, 300);
                await SettlePictureAsync();
                CheckLayout(false);
                var original = Bounds(rail);
                vm.SkipCaption = "Skip credits";
                await SettlePictureAsync();
                Require(text.Text == "Skip credits" && !text.IsTextTrimmed, "英文夹具未显示或被截断");
                CheckLayout(false);
                var scale = new Windows.UI.ViewManagement.UISettings().TextScaleFactor;
                text.FontSize = font * 2 / scale;
                await SettlePictureAsync();
                var enlarged = Bounds(button);
                Require(original == Bounds(rail) && enlarged.Bottom < Bounds(bar).Top && enlarged.Right < original.Left
                    && enlarged.Left >= 0 && !text.IsTextTrimmed && Bounds(text).Left >= enlarged.Left
                    && Bounds(text).Right <= enlarged.Right, "放大文字时越界、裁切或音量热区移动");
                await SaveProbeScreenAsync("player-skip-english-large-screen.png");
                report.Add($"英文夹具，系统文字缩放 {scale:F2}，字号补至两倍，按钮 {enlarged.Width:F1}×{enlarged.Height:F1}，音量热区不变");
                ((IWin32KeySink)page).Handle((int)VirtualKey.Delete, extended: true);
                await SettlePictureAsync();
                Require(!vm.SkipOffered && original == Bounds(rail), "提示收起时音量条移位");
            }
            finally
            {
                text.FontSize = font;
                vm.SkipCaption = caption;
                ResizeProbeClient(760, 500);
                await SettlePictureAsync();
            }
        }

        async Task SettlePictureAsync()
        {
            _window!.SynchronizeContentLayout();
            await LayoutAsync(page);
            await TwoFramesAsync();
        }

        async Task TwoFramesAsync()
        {
            // 窗口几何与 XAML 属性都能先于屏幕提交完成；两张真实渲染回调之后再抓屏。
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var frames = 0;
            void OnRendering(object? sender, object args)
            {
                if (++frames >= 2) ready.TrySetResult();
            }
            CompositionTarget.Rendering += OnRendering;
            try { await ready.Task.WaitAsync(TimeSpan.FromSeconds(2)); }
            finally { CompositionTarget.Rendering -= OnRendering; }
        }

        async Task SaveSkipShotAsync(string name)
        {
            await SaveSettledFrameAsync(page, name + "-render.png");
            await SettlePictureAsync();
            await SaveProbeScreenAsync(name + "-screen.png");
        }

        void Arm(SkipSection section)
        {
            handle.Commands.Clear();
            skips.Begin([section], 1500);
            Field(vm, "_playerUp", true);
            SetStatus(section.Start + 1);
            vm.ApplySkipOffer();
        }

        void SetStatus(double position, IReadOnlyList<SkipChapter>? chapters = null, bool paused = false)
        {
            handle.Status = new PlayerStatus
            {
                Position = position,
                Duration = 1500,
                Loaded = true,
                Paused = paused,
                Chapters = chapters
            };
            Call(vm, "ApplyStatus", handle.Status);
        }

        void CheckLayout(bool fullscreen)
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button) ?? new ButtonAutomationPeer(button);
            var bounds = Bounds(button);
            var bar = Bounds(Get<Grid>(page, "Bar"));
            var (clientWidth, clientHeight) = _window!.ClientSize;
            var raster = page.XamlRoot.RasterizationScale;
            Require(Math.Abs(page.ActualWidth * raster - clientWidth) <= 1 && Math.Abs(page.ActualHeight * raster - clientHeight) <= 1,
                "截图前播放页尚未铺满真实客户区");
            var scale = fullscreen ? 1.3 : 1;
            var padX = 14 * scale;
            var padY = 8 * scale;
            Require(page.SkipContentIsSimple && row.ActualHeight > 0, "按钮不是有尺寸的图标/标题单行");
            Require(peer.GetName() == text.Text && peer.GetAutomationId() == "SkipButton", "按钮动态读屏名称或自动化句柄丢失");
            Require(bounds.Left >= 0 && bounds.Right <= page.ActualWidth + 0.5 && bounds.Bottom <= bar.Top + 0.5, "跳过按钮超出画面或压住控制条");
            var rowTop = Bounds(Get<Grid>(page, "TransportRow")).Top;
            var gap = rowTop - bounds.Bottom;
            var inset = page.ActualWidth - bounds.Right;
            var rail = Bounds(Get<FrameworkElement>(page, "Rail"));
            Require(Math.Abs(gap - 12 * scale) <= 1, $"跳过按钮离控制行的距离异常 {gap:0.##}");
            Require(inset >= 20 * scale - 1 && inset <= 68 * scale + 1, $"跳过按钮右边距越界 {inset:0.##}");
            if (page.ActualHeight >= 500 * scale && bounds.Height <= 40 * scale + 0.5)
                Require(Math.Abs(bounds.Right - rail.Right) <= 1, $"跳过按钮与音量条右边线不齐 {inset:0.##}");
            Require(bounds.Right <= rail.Left - 7 * scale || bounds.Top >= rail.Bottom + 1,
                $"跳过按钮压住音量条或没有留白 {bounds} / {rail}");
            var header = Bounds(Get<FrameworkElement>(page, "TitleStrip"));
            Require(Math.Abs(header.Bottom - 96) < 1 && rail.Height > 2 * rail.Width - 1 && rail.Bottom <= bar.Top + 1
                && rail.Top >= header.Bottom - 1, "音量条越界或未容纳两格");
            // 音量数字是叠着的两份：轨道上浅色那份，填充里深色那份按填充高度裁出来（VolumeLabelClip 按轨道坐标算）。
            // 两份错开就是重影（2026-12-01 审查：两档放大把边距加在了深色那份的外框上，它比浅色那份高出一截）。
            var plainLabel = Bounds(Get<TextBlock>(page, "VolumeText"));
            var filledLabel = Bounds(Get<TextBlock>(page, "VolumeFilledText"));
            var labelLayer = Bounds(Get<Grid>(page, "VolumeFilledLabel"));
            var volumeTrack = Bounds(Get<Grid>(page, "VolumeTrack"));
            Require(Math.Abs(plainLabel.Top - filledLabel.Top) < 0.5 && Math.Abs(plainLabel.Left - filledLabel.Left) < 0.5,
                $"音量数字两份错开：浅色在 {plainLabel.Top:0.##}，深色在 {filledLabel.Top:0.##}");
            Require(Math.Abs(labelLayer.Top - volumeTrack.Top) < 0.5 && Math.Abs(labelLayer.Height - volumeTrack.Height) < 0.5,
                $"音量数字的裁剪层与轨道不同框：{labelLayer.Top:0.##}+{labelLayer.Height:0.##}，轨道 {volumeTrack.Top:0.##}+{volumeTrack.Height:0.##}");
            Require(Math.Abs(button.Padding.Left - padX) < 0.01 && Math.Abs(button.Padding.Top - padY) < 0.01, "窗口/全屏放大内边距不正确");
            Require(Math.Abs(button.CornerRadius.TopLeft - (fullscreen ? 2.6 : 2)) < 0.01, "没有使用独占模式的小圆角");
            var expected = Math.Max(40 * scale, row.ActualHeight + 2 * padY + button.BorderThickness.Top + button.BorderThickness.Bottom);
            var content = Bounds(row);
            Require(Math.Abs(bounds.Height - expected) <= 1 && Math.Abs(row.Spacing - 8 * scale) < 0.01
                && Math.Abs(text.FontSize - 14 * scale) < 0.01 && Math.Abs(Get<FontIcon>(page, "SkipGlyph").FontSize - 14 * scale) < 0.01,
                $"按钮高度、字号或图文间距不符 {bounds.Height:0.##} / {expected:0.##}");
            Require(Math.Abs(content.Top - bounds.Top - (bounds.Height - content.Height) / 2) <= 1
                && content.Left >= bounds.Left && content.Right <= bounds.Right && !text.IsTextTrimmed,
                "图文裁切或没有垂直居中");
            report.Add($"{page.ActualWidth:0}×{page.ActualHeight:0} {(fullscreen ? "大档" : "窗口")} {text.Text} 按钮 {bounds.Width:0.##}×{bounds.Height:0.##} 右边距 {inset:0.##}，离控制行 {gap:0.##}，音量条 {rail}；单行、位置、避让、圆角、缩放、UIA 名称和音量数字两份重合通过。");
        }

        Rect Bounds(FrameworkElement element)
        {
            var point = element.TransformToVisual(page).TransformPoint(new Point());
            return new(point.X, point.Y, element.ActualWidth, element.ActualHeight);
        }
    }

    private sealed class SkipProbeHandle : IPlaybackHandle, IPlayerControl
    {
        public List<string> Commands { get; } = [];
        public PlayerStatus Status { get; set; } = new();
        public bool HasControlChannel => true;
        public bool? PictureInHostWindow => true;
        public bool IsPaused => Status.Paused;
        public event Action<bool>? PauseChanged { add { } remove { } }
        public event Action<PlayerStatus>? StatusChanged { add { } remove { } }
        public event Action<IReadOnlyList<MpvTrack>>? TracksChanged { add { } remove { } }
        public Task<double?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult<double?>(Status.Position);
        public Task<PlaybackExit> WaitForExitAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("禁止播放");
        public Task StopAsync() => Task.CompletedTask;
        public Task ShowMessageAsync(string text) => Task.CompletedTask;
        public Task SetPropertyAsync(string name, object? value, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<MpvTrack>> GetTracksAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MpvTrack>>([]);
        public Task<double?> GetNumberAsync(string name, CancellationToken cancellationToken) => Task.FromResult<double?>(null);
        public Task<string?> GetTextAsync(string name, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public Task<bool> CommandAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            Commands.Add(string.Join('|', arguments));
            return Task.FromResult(true);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
