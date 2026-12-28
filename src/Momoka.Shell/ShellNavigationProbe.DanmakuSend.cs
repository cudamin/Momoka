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
    private async Task DanmakuSendAsync()
    {
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = CreateFixture();
        fixture.Settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        fixture.Settings.Danmaku.Enabled = true;
        Require(!fixture.Settings.Danmaku.ShowInput, "弹幕输入栏出厂应关闭");
        fixture.Settings.Danmaku.ShowInput = true; // 本用例验证主动开启后的发送与一键恢复。
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, "danmaku-send"));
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
        var titleStrip = Get<Grid>(page, "TitleStrip");
        var input = Get<TextBox>(page, "DanmakuInputBox");
        var bar = Get<StackPanel>(page, "DanmakuInputBar");
        var button = Get<Button>(page, "SendDanmakuButton");
        var originalTitle = Get<Border>(page, "TitleBox");
        var windows = Get<FrameworkElement>(page, "WindowButtons");
        try
        {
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
                Require(b.Left >= a.Right - 1 && b.Right <= c.Left + 1, $"{width}输入栏未位于标题和窗口按钮之间：title={a}; input={b}; windows={c}");
                Require(input.ActualWidth >= 40 && button.ActualWidth >= 40, $"{width}输入栏或发送按钮被挤没");
                input.Text = "中文弹幕 空格 D";
                Require(vm.DanmakuDraft == input.Text, "输入框未即时绑定草稿");
                input.Focus(FocusState.Programmatic);
                await LayoutAsync(input);
                Require((bool)typeof(PlayerPage).GetProperty("DanmakuInputFocused", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(page)!, "输入焦点未被识别");
                Require(!((Momoka.Shell.Windowing.IWin32KeySink)page).Handle((int)Windows.System.VirtualKey.Space, extended: false), "输入中空格仍被播放器兜底接管");
                var inputBorder = Descendants(input).OfType<Border>().Single(element => element.Name == "BorderElement");
                Require(ReferenceEquals(inputBorder.Background, page.Resources["PlayerGlassTopBrush"]),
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
                await SaveProbeScreenAsync($"danmaku-input-hidden-{width}-screen.png");
                fixture.Settings.Danmaku.ShowInput = true;
                fixture.Settings.Danmaku.Show = false;
                vm.RefreshDanmakuProperties();
                await LayoutAsync(page);
                Require(bar.Visibility == Visibility.Collapsed, "关闭弹幕未隐藏输入栏");
                fixture.Settings.Danmaku.Show = true;
                vm.RefreshDanmakuProperties();
                await LayoutAsync(page);
            }
            transport.Pending = Pending<HttpResponseMessage>();
            var invocation = new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Require(invocation is not null, "发送按钮没有UIA调用入口");
            invocation!.Invoke();
            await UntilAsync(() => transport.Posts == 1);
            Require(vm.DanmakuSending && !button.IsEnabled, "发送中未阻止重复提交");
            await LayoutAsync(button);
            CheckSendAppearance("Disabled", "PlayerGlassTopBrush", "PlayerInkDimBrush");
            await vm.SendDanmakuCommand.ExecuteAsync(null);
            Require(transport.Posts == 1, "并发发送重复写入");
            input.Text = "下一条草稿";
            fixture.Settings.Danmaku.ShowInput = false;
            vm.RefreshDanmakuProperties();
            transport.Pending.SetResult(Json(new { success = true, errorCode = 0, cid = 12L }));
            await UntilAsync(() => !vm.DanmakuSending);
            Require(vm.DanmakuSendStatus == "已发送" && vm.DanmakuDraft == "下一条草稿", "隐藏后丢失已确认结果或清掉新草稿");
            Require(transport.Time == 90, "发送时间未减去10秒弹幕延迟");
            transport.Pending = null;
            fixture.Settings.Danmaku.ShowInput = true;
            vm.RefreshDanmakuProperties();
            await vm.SendDanmakuCommand.ExecuteAsync(null);
            Require(vm.DanmakuDraft.Length == 0 && transport.Posts == 2, "成功没有清除已发草稿");
            transport.Fail = true;
            vm.DanmakuDraft = "失败保留";
            await vm.SendDanmakuCommand.ExecuteAsync(null);
            Require(vm.DanmakuDraft == "失败保留" && vm.DanmakuSendStatus.Contains("未接受", StringComparison.Ordinal), "失败未保留输入及错误");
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
                    ("Normal", "PlayerGlassTopBrush", "PlayerInkBrush"),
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
            more.IsExpanded = true;
            await UntilAsync(() => scroll.ScrollableHeight > 1 && Get<Button>(panel, "RestoreAppearanceButton").ActualHeight > 0);
            await LayoutAsync(panel);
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

            var footer = Get<Button>(panel, "RestoreAppearanceButton");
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
