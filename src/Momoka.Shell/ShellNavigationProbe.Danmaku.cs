using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task SettingsDanmakuAsync(int width)
    {
        using var fixture = CreateFixture();
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        var paths = CreateProbePaths($"danmaku-settings-{width}");
        var page = CreateMotionSettingsPage(fixture, moviePilot, paths);
        using (MountProbePage(page, restoreWindow: true))
        {
            BeginSettingsFixtureVisit(page);
            await page.ViewModel.ReloadAsync();
            page.SelectedCategory = "弹幕";
            await LayoutAsync(page);
            await WaitForSettingsSettledAsync(page);
            await WaitForClientWidthAsync();
            // 2026-11-02 起「弹幕」分类是四张卡：弹幕（开关与匹配）、来源与聚合、显示与外观、类型与屏蔽。
            // 旧版弹弹play应用凭据和 danmu_api 令牌都不再有输入行。
            var cards = DanmakuCards(page);
            Require(cards.Length == 4, "弹幕分类应分成四张卡");
            var first = cards[0];
            Require(DanmakuRows(page).Length == 1 && !fixture.Settings.Danmaku.Enabled, "初始应只显示总开关");
            Require(cards.Count(section => section.SectionVisibility == Visibility.Visible) == 1, "服务关着时应只显示一张有内容的卡");
            await SaveProbeScreenAsync($"settings-danmaku-off-{width}-screen.png");
            var enabled = Descendants(page).OfType<ToggleSwitch>().Single(control => AutomationProperties.GetName(control) == "启用弹幕");
            ((IToggleProvider)new ToggleSwitchAutomationPeer(enabled).GetPattern(PatternInterface.Toggle)).Toggle();
            await LayoutAsync(page);
            Require(DanmakuRows(page).OfType<SettingSliderRow>().Count() == 5, "开启后没有显示外观设置");
            await ToggleMatchNoticeAsync(page, fixture, false);
            var auto = Descendants(page).OfType<ToggleSwitch>().Single(control => AutomationProperties.GetName(control) == "自动匹配弹幕");
            ((IToggleProvider)new ToggleSwitchAutomationPeer(auto).GetPattern(PatternInterface.Toggle)).Toggle();
            await WaitForSettingsSettledAsync(page);
            Require(!DanmakuRows(page).Any(row => row.Label == "弹幕匹配失败提示"), "关闭自动匹配后仍显示失败提示开关");
            ((IToggleProvider)new ToggleSwitchAutomationPeer(auto).GetPattern(PatternInterface.Toggle)).Toggle();
            await WaitForSettingsSettledAsync(page);
            await ToggleMatchNoticeAsync(page, fixture, true);
            Require(DanmakuRows(page).OfType<SettingToggleRow>().Any(row => row.Label == "在进度条显示弹幕热力"),
                "开启后没有显示弹幕热力开关");
            Require(!DanmakuRows(page).OfType<SettingTextRow>().Any(row => row.Label == "AppId"), "应用凭据已退役，设置里仍出现 AppId");
            var sourceRow = DanmakuRows(page).OfType<SettingChoiceRow>().Single(row => row.Label == "弹幕来源");
            var sourceCombo = Descendants(page).OfType<ComboBox>().Single(control => AutomationProperties.GetName(control) == "弹幕来源");
            Require(sourceCombo.Items.Count == sourceRow.Choices.Count, "来源下拉没有画全三档");

            // 合并模式的新配置只有服务地址。
            Require(fixture.Settings.Danmaku.Source == DanmakuSourceMode.Both, "出厂来源不是「两个都用」");
            Require(DanmakuRows(page).OfType<SettingTextRow>().Any(row => row.Label == "danmu_api 地址"), "合并模式下没有地址行");
            Require(!DanmakuRows(page).OfType<SettingSecretRow>().Any(), "合并模式仍显示令牌输入");
            Require(!DanmakuRows(page).Any(row => row.Label == "danmu_api 旧令牌"), "新配置不应显示清除旧令牌");
            sourceCombo.SelectedItem = sourceRow.Choices.Single(choice => choice.Label == "弹弹play");
            await UntilAsync(() => page.IsContentMotionSettled);
            await LayoutAsync(page);
            Require(fixture.Settings.Danmaku.Source == DanmakuSourceMode.DandanPlay, "来源下拉未写回弹弹play");
            Require(!DanmakuRows(page).OfType<SettingTextRow>().Any(row => row.Label == "danmu_api 地址"), "弹弹play 来源下不应出现地址行");
            Require(!DanmakuRows(page).Any(row => row.Label == "danmu_api 旧令牌"), "弹弹play 来源下仍显示清除旧令牌");

            fixture.Settings.Danmaku.ProtectedDanmuApiToken = "anonymous-legacy-token";
            sourceCombo.SelectedItem = sourceRow.Choices.Single(choice => choice.Label.StartsWith("danmu_api", StringComparison.Ordinal));
            await UntilAsync(() => page.IsContentMotionSettled);
            await LayoutAsync(page);
            Require(fixture.Settings.Danmaku.Source == DanmakuSourceMode.DanmuApi, "来源下拉未写回 danmu_api");
            Require(DanmakuRows(page).OfType<SettingTextRow>().Any(row => row.Label == "danmu_api 地址"), "danmu_api 来源下没有地址行");
            Require(!DanmakuRows(page).OfType<SettingSecretRow>().Any(), "danmu_api 来源仍显示令牌输入");
            Require(!DanmakuRows(page).OfType<SettingToggleRow>().Any(row => row.Label == "包含关联弹幕"), "danmu_api 来源下仍显示弹弹play 的关联弹幕");
            var addressRow = DanmakuRows(page).OfType<SettingTextRow>().Single(row => row.Label == "danmu_api 地址");
            addressRow.Text = "http://127.0.0.1:9321";
            await LayoutAsync(page);
            Require(fixture.Settings.Danmaku.DanmuApiBaseUrl == "http://127.0.0.1:9321", "danmu_api 地址未写回偏好");
            Require(!page.ViewModel.DanmakuReady, "保存有旧令牌时不应允许 danmu_api 查询");
            var clearRow = DanmakuRows(page).OfType<SettingFactRow>().Single(row => row.Label == "danmu_api 旧令牌");
            var clearButton = Descendants(page).OfType<Button>().Single(button => ReferenceEquals(button.Command, clearRow.RunCommand));
            clearButton.StartBringIntoView();
            await LayoutAsync(page);
            var clearPeer = new ButtonAutomationPeer(clearButton);
            // 事实行的按钮名是「标签，动作」（SettingFactRow.ActionAutomationName，2026-11-26 起为了让读屏
            // 一次听清这是哪一行），不是光秃秃的动作名；照它自己拼出来的那串比，才是这条断言该问的事。
            Require(clearPeer.GetName() == clearRow.DisplayLabel + "，" + clearRow.DisplayActionLabel,
                "清除旧令牌按钮没有可访问名称");
            Require(clearButton.Focus(FocusState.Keyboard), "清除旧令牌按钮无法取得键盘焦点");
            await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), clearButton));
            await WaitForClientWidthAsync();
            await SaveProbeScreenAsync($"settings-danmaku-legacy-token-{width}-screen.png");
            ((IInvokeProvider)clearPeer.GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => !fixture.Settings.Danmaku.HasLegacyDanmuApiToken());
            await UntilAsync(() => page.IsContentMotionSettled);
            await LayoutAsync(page);
            Require(!fixture.Settings.Danmaku.HasLegacyDanmuApiToken() && page.ViewModel.DanmakuReady,
                "清除旧令牌后未恢复无令牌来源");
            Require(!DanmakuRows(page).Any(row => row.Label == "danmu_api 旧令牌"), "清除后仍显示旧令牌行");
            await WaitForClientWidthAsync();
            await SaveProbeScreenAsync($"settings-danmaku-source-{width}-screen.png");
            sourceCombo.SelectedItem = sourceRow.Choices.Single(choice => choice.Label == "两者合并");
            await UntilAsync(() => page.IsContentMotionSettled);
            await LayoutAsync(page);
            Require(DanmakuRows(page).OfType<SettingToggleRow>().Any(row => row.Label == "包含关联弹幕"), "合并模式没有恢复关联弹幕");
            Require(fixture.Settings.Danmaku.Source == DanmakuSourceMode.Both, "来源下拉未写回合并模式");
            sourceCombo.SelectedItem = sourceRow.Choices.Single(choice => choice.Label == "弹弹play");
            await UntilAsync(() => page.IsContentMotionSettled);
            await LayoutAsync(page);
            Require(!DanmakuRows(page).OfType<SettingTextRow>().Any(row => row.Label == "danmu_api 地址"), "回到弹弹play 后地址行未收起");
            Require(!DanmakuRows(page).Any(row => row.Label == "danmu_api 旧令牌"), "回到弹弹play 后清除行未收起");
            Require(ReferenceEquals(first, DanmakuCards(page)[0]), "开关变更替换了卡片");
            var opacity = Descendants(page).OfType<Slider>().Single(control => control.DataContext is SettingSliderRow row && row.Label == "弹幕不透明度（%）");
            opacity.Value = 55;
            await LayoutAsync(page);
            Require(fixture.Settings.Danmaku.Opacity == 55, "真实滑块未写回偏好");
            var scale = Descendants(page).OfType<ToggleSwitch>().Single(control => AutomationProperties.GetName(control) == "弹幕随窗口缩放");
            scale.IsOn = false;
            var subtitles = Descendants(page).OfType<ToggleSwitch>().Single(control => AutomationProperties.GetName(control) == "防挡字幕");
            subtitles.IsOn = true;
            var densityRow = DanmakuRows(page).OfType<SettingChoiceRow>().Single(row => row.Label == "弹幕密度");
            densityRow.Selected = densityRow.Choices.Single(choice => choice.Label == "重叠");
            await UntilAsync(() => page.IsContentMotionSettled);
            Require(!fixture.Settings.Danmaku.ScaleWithWindow && fixture.Settings.Danmaku.AvoidSubtitles && fixture.Settings.Danmaku.DensityMode == 2,
                "新外观控件未保存偏好");
            Require(!DanmakuRows(page).Any(row => row.Label == "智能防挡弹幕"), "重叠档应隐藏无效的防重叠开关");
            densityRow.Selected = densityRow.Choices.Single(choice => choice.Label == "正常");
            await UntilAsync(() => page.IsContentMotionSettled);
            Require(DanmakuRows(page).Any(row => row.Label == "智能防挡弹幕"), "恢复正常密度没有恢复防重叠开关");
            Require(DanmakuRows(page).OfType<SettingFontRow>().Any(row => row.Label == "弹幕字体"), "未接入本机字体选择");
            await SaveProbeScreenAsync($"settings-danmaku-on-{width}-screen.png");

            var inputToggle = Descendants(page).OfType<ToggleSwitch>().Single(control => AutomationProperties.GetName(control) == "显示弹幕输入栏");
            // 2026-11-08 出厂关（「把当前的系统设置设为默认」）：这一行验的是开关写回，不再假设初始是开。
            Require(!inputToggle.IsOn, "出厂输入栏不是关闭");
            inputToggle.IsOn = true;
            await LayoutAsync(page);
            Require(fixture.Settings.Danmaku.ShowInput && fixture.Settings.Danmaku.Show, "打开输入栏影响了弹幕显示或未保存偏好");
            var heatToggle = Descendants(page).OfType<ToggleSwitch>()
                .Single(control => AutomationProperties.GetName(control) == "在进度条显示弹幕热力");
            Require(heatToggle.IsOn && fixture.Settings.Danmaku.ShowHeatmap, "热力开关默认值或自动化定位不一致");
            ((IToggleProvider)new ToggleSwitchAutomationPeer(heatToggle).GetPattern(PatternInterface.Toggle)).Toggle();
            await LayoutAsync(page);
            Require(!fixture.Settings.Danmaku.ShowHeatmap, "热力开关没有保存关闭偏好");
            var show = Descendants(page).OfType<ToggleSwitch>().Single(control => AutomationProperties.GetName(control) == "显示弹幕");
            ((IToggleProvider)new ToggleSwitchAutomationPeer(show).GetPattern(PatternInterface.Toggle)).Toggle();
            await UntilAsync(() => page.IsContentMotionSettled);
            Require(!DanmakuRows(page).OfType<SettingSliderRow>().Any() && fixture.Settings.Danmaku.Opacity == 55, "关闭显示未完整隐藏或丢失偏好");
            Require(!DanmakuRows(page).Any(row => row.Label == "在进度条显示弹幕热力")
                && !fixture.Settings.Danmaku.ShowHeatmap, "关闭弹幕未隐藏热力行或清掉了关闭偏好");
            Require(cards.Single(section => section.Title == "显示与外观").Rows.Count == 1
                && cards.Single(section => section.Title == "类型与屏蔽").Rows.Count == 0,
                "关闭显示后「类型与屏蔽」应整张收起");
            ((IToggleProvider)new ToggleSwitchAutomationPeer(show).GetPattern(PatternInterface.Toggle)).Toggle();
            await UntilAsync(() => page.IsContentMotionSettled);
            await LayoutAsync(page);
            Require(fixture.Settings.Danmaku.ShowInput && DanmakuRows(page).OfType<SettingToggleRow>().Any(row => row.Label == "显示弹幕输入栏"), "恢复弹幕未保留输入栏偏好或未恢复开关");
            heatToggle = Descendants(page).OfType<ToggleSwitch>()
                .Single(control => AutomationProperties.GetName(control) == "在进度条显示弹幕热力");
            Require(!heatToggle.IsOn && !fixture.Settings.Danmaku.ShowHeatmap, "恢复弹幕后热力行未保留关闭偏好");
            ((IToggleProvider)new ToggleSwitchAutomationPeer(heatToggle).GetPattern(PatternInterface.Toggle)).Toggle();
            await LayoutAsync(page);
            Require(fixture.Settings.Danmaku.ShowHeatmap, "恢复热力开关未保存开启偏好");
            Require(DanmakuRows(page).OfType<SettingSliderRow>().Single(row => row.Label == "弹幕不透明度（%）").Value == 55, "恢复显示时滑块不是原值");
            enabled.IsOn = false;
            await UntilAsync(() => page.IsContentMotionSettled);
            Require(DanmakuRows(page).Length == 1 && fixture.Settings.Danmaku.Opacity == 55, "关闭服务未隐藏从属区域或清空偏好");
            enabled.IsOn = true;
            await UntilAsync(() => page.IsContentMotionSettled);
            Require(DanmakuRows(page).OfType<SettingSliderRow>().Any(), "重新启用没有恢复外观设置");
            var block = Descendants(page).OfType<TextBox>().Single(control => AutomationProperties.GetName(control) == "屏蔽词");
            block.Focus(FocusState.Programmatic);
            block.Text = "未提交的草稿";
            page.ViewModel.OnDanmakuPreferencesChanged();
            Require(block.Text == "未提交的草稿", "外观同步覆盖了正在编辑的屏蔽词");
            enabled.Focus(FocusState.Programmatic);
            await LayoutAsync(block);
            block.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.9 });
            await LayoutAsync(block);
            await SaveProbeScreenAsync($"settings-danmaku-bottom-{width}-screen.png");

            // 2026-10-27「开启隐藏下方说明之后用线条分割每个功能」：说明收起后，同一张卡里除首行外每行顶上
            // 一条 1px 细线；说明放回来就撤掉。拨的是「界面」卡上那颗真开关，量的是行容器模板根上的
            // BorderThickness —— 自检的 ProbeCompactMode 量的是同一条规则的模型那一侧。
            page.SelectedCategory = "界面";
            await LayoutAsync(page);
            await WaitForSettingsSettledAsync(page);
            var compact = Descendants(page).OfType<ToggleSwitch>().Single(control => AutomationProperties.GetName(control) == "隐藏功能下方说明");
            Require(!compact.IsOn, "「隐藏功能下方说明」默认应关闭");
            compact.IsOn = true;
            await UntilAsync(() => page.IsContentMotionSettled);
            await LayoutAsync(page);
            // 「界面」卡里是色板那一种行（StackPanel 模板根），跟弹幕那几种形状不是同一个模板：精简模式下
            // 它也必须有分隔线，所以在这里另拍一张。
            await SaveProbeScreenAsync($"settings-interface-compact-{width}-screen.png");
            page.SelectedCategory = "弹幕";
            await LayoutAsync(page);
            await WaitForSettingsSettledAsync(page);
            var compactCard = DanmakuCards(page).First(section => section.Rows.Count > 1);
            var rowsList = Descendants(page).OfType<ItemsControl>()
                .Single(control => control.Name == "SettingsRowsList" && ReferenceEquals(control.ItemsSource, compactCard.Rows));
            Require((await RowBorderAsync(rowsList, compactCard.Rows[0])).Top == 0, "精简模式下第一行仍画了分隔线");
            Require((await RowBorderAsync(rowsList, compactCard.Rows[1])).Top == 1, "精简模式下其余行没有分隔线");
            await SaveProbeScreenAsync($"settings-danmaku-compact-{width}-screen.png");
            compact.IsOn = false;
            await UntilAsync(() => page.IsContentMotionSettled);
            await LayoutAsync(page);
            Require((await RowBorderAsync(rowsList, compactCard.Rows[1])).Top == 0, "关掉精简模式后分隔线没有撤掉");

            // 2026-10-27 拆卡的另外四个分类各拍一张：主页、播放行为、音频输出、字幕。自检走查量的是行容器
            // 数量，看不出「卡分得对不对」；这几张是给人看的证据，宽窄两档都拍。
            foreach (var (category, name) in new[] { ("主页", "home"), ("播放行为", "playback"), ("音频输出", "audio"), ("字幕", "subtitle") })
            {
                page.SelectedCategory = category;
                await LayoutAsync(page);
                await WaitForSettingsSettledAsync(page);
                await SaveProbeScreenAsync($"settings-split-{name}-{width}-screen.png");
            }

            page.SelectedCategory = "播放器";
            await LayoutAsync(page);
            var backend = page.ViewModel.Sections.Single(section => section.Title == "播放器").Rows.OfType<SettingChoiceRow>().Single();
            var picker = Descendants(page).OfType<ComboBox>().Single(control => AutomationProperties.GetName(control) == "播放后端");
            picker.SelectedItem = backend.Choices.Single(choice => choice.Label.StartsWith("外部", StringComparison.Ordinal));
            await LayoutAsync(page);
            Require(!page.ViewModel.Categories.Any(entry => entry.Label == "弹幕") && !page.ViewModel.Sections.Any(section => section.Category == "弹幕"), "外部后端没有隐藏弹幕入口及卡片");
            Require(fixture.Settings.Danmaku.Opacity == 55, "外部后端清空了弹幕偏好");
            picker.SelectedItem = backend.Choices.Single(choice => choice.Label.StartsWith("内置", StringComparison.Ordinal));
            await LayoutAsync(page);
            Require(page.ViewModel.Categories.Any(entry => entry.Label == "弹幕") && page.ViewModel.Sections.Any(section => section.Category == "弹幕"), "内置后端没有恢复弹幕入口及卡片");

            page.SelectedCategory = "快捷键";
            await LayoutAsync(page);
            await WaitForSettingsSettledAsync(page);
            var scroll = Descendants(page).OfType<ScrollViewer>().Single(view => view.Name == "SettingsScroll");
            await ScrollProbeAsync(scroll, 0);
            await LayoutAsync(page);
            // 快捷键页 2026-11-24 按动作分区分成十三张卡；启用弹幕后按整页合计点行数，别按单张卡的。
            var shortcuts = page.ViewModel.Sections.Where(section => section.Category == "快捷键").ToList();
            Require(shortcuts.SelectMany(section => section.Rows).OfType<SettingShortcutRow>().Count() == ShortcutCatalog.Actions.Count, "启用弹幕后快捷键目录不完整");
            await SaveProbeScreenAsync($"settings-shortcuts-{width}-screen.png");
            var last = Descendants(page).OfType<ShortcutCaptureBox>().Last();
            last.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.9 });
            await LayoutAsync(last);
            await SaveProbeScreenAsync($"settings-shortcuts-new-{width}-screen.png");
            page.SelectedCategory = "关于";
            await LayoutAsync(page);
            await WaitForSettingsSettledAsync(page);
            await ScrollProbeAsync(scroll, 0);
            await LayoutAsync(page);
            // 关于 2026-10-27 拆成四张卡，点星行在第一张。
            Require(page.ViewModel.Sections.Where(section => section.Category == "关于")
                .SelectMany(section => section.Rows).OfType<SettingFactRow>()
                .Any(row => row.Label == AboutFacts.StarLabel), "关于没有点星行");
            var star = Descendants(page).OfType<TextBlock>().Single(text => text.Text == AboutFacts.StarLabel);
            Require(star.ActualWidth > 0 && star.ActualHeight > 0, "点星行没有实际布局到界面");
            // 截图和随后的亮像素正/负采样必须共用可见窗口。SaveProbeScreenAsync 会还原置顶状态，
            // 单独拍完就取消置顶时，其他窗口可以在两次采样之间盖上来；遮挡守卫仍保持原样。
            var wasTopMost = _window!.TopMost;
            try
            {
                _window.TopMost = true;
                // 树有尺寸不代表合成器已绘制当前分类；先渲染当前页并等两帧，再做正/负实屏采样。
                await SaveReturnFrameAsync(page, $"settings-about-star-{width}-render.png");
                await WaitForDiagnosticsFrameAsync();
                await SaveProbeScreenAsync($"settings-about-star-{width}-screen.png");
                Require(StarPixels() > 30, "点星文字在实际截图中没有足够的亮像素，不能把空白卡片判为通过");
                star.Opacity = 0;
                try
                {
                    await SaveReturnFrameAsync(page, $"settings-about-star-{width}-hidden-render.png");
                    await WaitForDiagnosticsFrameAsync();
                    await SaveProbeScreenAsync($"settings-about-star-{width}-hidden-screen.png");
                    Require(StarPixels() == 0, "文字像素检查未能识别故意隐藏的点星文字");
                }
                finally { star.Opacity = 1; }
            }
            finally { _window.TopMost = wasTopMost; }

            int StarPixels()
            {
                var bounds = star.TransformToVisual(_root).TransformBounds(new Windows.Foundation.Rect(0, 0, star.ActualWidth, star.ActualHeight));
                var scale = _root.XamlRoot.RasterizationScale;
                return CompositionPlaybackProbe.BrightPixels(_window!, new Windows.Foundation.Rect(bounds.X * scale, bounds.Y * scale,
                    bounds.Width * scale, bounds.Height * scale));
            }
        }

        async Task WaitForClientWidthAsync()
        {
            ResizeProbeClient(width, 900);
            var clientWidth = (int)Math.Round(width * _root.XamlRoot.RasterizationScale);
            await UntilAsync(() => Interop.Native.GetClientRect(_window!.Handle, out var client)
                && Math.Abs(client.Width - clientWidth) <= 1 && Math.Abs(page.ActualWidth - width) <= 2);
        }
    }

    private async Task ToggleMatchNoticeAsync(SettingsPage page, Fixture fixture, bool enabled)
    {
        await LayoutAsync(page);
        var toggle = Descendants(page).OfType<ToggleSwitch>().Single(control => AutomationProperties.GetName(control) == "弹幕匹配失败提示");
        Require(toggle.IsOn != enabled && toggle.IsEnabled && toggle.ActualWidth > 0, "弹幕匹配失败提示开关初始状态错误");
        ((IToggleProvider)new ToggleSwitchAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
        await LayoutAsync(page);
        Require(toggle.IsOn == enabled && fixture.Settings.Danmaku.AutoMatch && fixture.Settings.Danmaku.Show
            && await fixture.SettingsService.FlushAsync(), "提示开关影响了自动匹配或显示，或未保存");
        var store = new SettingsStore(fixture.Services.GetRequiredService<AppPaths>(), PassthroughSecretProtector.Instance);
        Require(store.LoadStrict().Danmaku.ShowMatchFailureNotice == enabled, "弹幕匹配失败提示偏好未写回");
    }

    private async Task DanmakuPanelAsync(int width)
    {
        using var fixture = CreateFixture();
        fixture.Settings.Danmaku.Enabled = true;
        fixture.Settings.Danmaku.Source = DanmakuSourceMode.Both;
        fixture.Settings.Danmaku.DanmuApiBaseUrl = "http://127.0.0.1:9321";
        fixture.Settings.Danmaku.AutoMatch = false;
        var paths = CreateProbePaths($"danmaku-panel-{width}");
        using var transport = new DanmakuPanelSearchTransport();
        using var client = new DandanPlayClient(fixture.Settings, Path.Combine(paths.Root, "cache"), transport,
            credentials: new DanmakuProbeCredentials("offline-panel-app", "offline-panel-secret"));
        var shaders = new ShaderGroupResolver(fixture.Settings.Shaders);
        var playback = new PlaybackService(fixture.Session, fixture.Settings, () => throw new InvalidOperationException("离线面板不创建播放后端"),
            new PlaybackPlanner(fixture.Settings, shaders, paths.ShaderCacheDirectory, paths.ScreenshotDirectory), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client);
        Field(playback, "_current", new DanmakuProbeHandle());
        vm.Connect();
        var movie = new EmbyItem
        {
            Type = EmbyItemType.Movie,
            Name = "测试作品",
            ProductionYear = 2020,
            PremiereDate = new DateTimeOffset(2024, 4, 7, 0, 0, 0, TimeSpan.Zero),
            ProviderIds = { ["Tmdb"] = "209867" }
        };
        Field(vm, "_nowPlaying", movie);
        vm.ResetDanmaku(movie);
        var panel = new DanmakuPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(24), Width = width < 500 ? 300 : 440 };
        panel.Attach(vm);
        var yearBox = Get<TextBox>(panel, "DateYearBox");
        var monthBox = Get<TextBox>(panel, "DateMonthBox");
        var dayBox = Get<TextBox>(panel, "DateDayBox");
        var autoFill = Get<Button>(panel, "AutoFillDateButton");
        void InvokeAutoFill() =>
            ((IInvokeProvider)new ButtonAutomationPeer(autoFill).GetPattern(PatternInterface.Invoke)).Invoke();
        var seasonBox = Get<TextBox>(panel, "SeasonBox");
        Require(yearBox.Text == "" && monthBox.Text == "" && dayBox.Text == "",
            $"danmu_api 首播日期默认被预填：{yearBox.Text}-{monthBox.Text}-{dayBox.Text}");
        Require(seasonBox.Visibility == Visibility.Collapsed && seasonBox.Text == "",
            "电影仍显示或预填了季输入框");
        vm.DanmakuStatus = "弹弹play · 已加载 2488 条弹幕 · 测试作品：用于核对长标题与自动换行";
        _root.Children.Add(panel);
        try
        {
            ResizeProbeClient(width, 900);
            await LayoutAsync(panel);
            var tabs = Get<SelectorBar>(panel, "PanelTabs");
            var libraries = Get<SelectorBar>(panel, "SearchTabs");
            RequireSelectorTab(tabs, Get<SelectorBarItem>(panel, "DisplayTab"));
            Require(tabs.SelectedItem == Get<SelectorBarItem>(panel, "DisplayTab")
                && Get<StackPanel>(panel, "Matching").Visibility == Visibility.Collapsed
                && Get<StackPanel>(panel, "Filters").Visibility == Visibility.Collapsed,
                "首次打开没有直接显示外观，或其它表单占据首屏");
            await SaveProbeScreenAsync($"player-danmaku-display-{width}-screen.png");
            tabs.SelectedItem = Get<SelectorBarItem>(panel, "MatchTab");
            await LayoutAsync(libraries);
            libraries.SelectedItem = Get<SelectorBarItem>(panel, "CustomSectionLabel");
            await LayoutAsync(panel);
            RequireSelectorTab(tabs, Get<SelectorBarItem>(panel, "MatchTab"));
            RequireSelectorTab(libraries, Get<SelectorBarItem>(panel, "CustomSectionLabel"));
            Require(Get<StackPanel>(panel, "Appearance").Visibility == Visibility.Collapsed && autoFill.ActualHeight > 0,
                $"匹配页没有切到自部署搜索：{tabs.SelectedItem?.Text}/{libraries.SelectedItem?.Text}，自部署区={Get<StackPanel>(panel, "CustomSearchSection").Visibility}，日期按钮高={autoFill.ActualHeight}");
            InvokeAutoFill();
            await UntilAsync(() => yearBox.Text.Length > 0);
            Require(yearBox.Text == "2024" && monthBox.Text == "04" && dayBox.Text == "07" && transport.Requests.IsEmpty,
                $"自动填充没有取电影首播日期或擅自搜索：{yearBox.Text}-{monthBox.Text}-{dayBox.Text}");
            libraries.SelectedItem = Get<SelectorBarItem>(panel, "DandanSectionLabel");
            Get<ComboBox>(panel, "MatchModeBox").SelectedIndex = 0;
            await LayoutAsync(panel);
            RequireSearchRadius(Get<TextBox>(panel, "TitleBox"));
            RequirePanelText(Get<TextBox>(panel, "TitleBox"), NativePanelContrast);
            await DanmakuPanelTmdbSearchAsync(panel, vm, transport, width);
            Require(!fixture.Settings.Danmaku.ShowInput && !vm.DanmakuInputVisible, "合并模式默认应隐藏发送栏");
            vm.ChangeDanmakuPreferences(settings => settings.ShowInput = true);
            Require(vm.DanmakuInputVisible, "合并模式开启输入栏后未显示发送栏");
            vm.ChangeDanmakuPreferences(settings => settings.Source = DanmakuSourceMode.DanmuApi);
            Require(!vm.DanmakuInputVisible, "danmu_api 来源仍显示发送栏");
            vm.ChangeDanmakuPreferences(settings => settings.Source = DanmakuSourceMode.Both);
            Require(vm.DanmakuInputVisible, "回到合并模式没有恢复发送栏");
            tabs.SelectedItem = Get<SelectorBarItem>(panel, "DisplayTab");
            await LayoutAsync(panel);
            var opacity = Get<Slider>(panel, "OpacitySlider");
            opacity.Value = 45;
            Require(fixture.Settings.Danmaku.Opacity == 45 && Get<TextBlock>(panel, "OpacityLabel").Text == "45%",
                "面板滑块未写回与设置页同一偏好或读数未同步");
            var scaleCheck = Get<CheckBox>(panel, "ScaleCheck");
            ((IToggleProvider)new CheckBoxAutomationPeer(scaleCheck).GetPattern(PatternInterface.Toggle)).Toggle();
            Require(!fixture.Settings.Danmaku.ScaleWithWindow, "缩放开关没有独立保存");
            Get<Expander>(panel, "MoreAppearance").IsExpanded = true;
            await LayoutAsync(panel);
            var boldCheck = Get<CheckBox>(panel, "BoldCheck");
            ((IToggleProvider)new CheckBoxAutomationPeer(boldCheck).GetPattern(PatternInterface.Toggle)).Toggle();
            Require(fixture.Settings.Danmaku.Bold, "粗体开关没有独立保存");
            Get<ComboBox>(panel, "DensityModeBox").SelectedIndex = 2;
            Require(!fixture.Settings.Danmaku.ScaleWithWindow && fixture.Settings.Danmaku.Bold && fixture.Settings.Danmaku.DensityMode == 2,
                "面板新外观选择没有写回偏好");
            Require(Get<CheckBox>(panel, "OverlapCheck").Visibility == Visibility.Collapsed, "重叠档仍显示无效防重叠开关");
            Get<ComboBox>(panel, "BorderStyleBox").SelectedIndex = 2;
            vm.ChangeDanmakuPreferences(settings => settings.BlockedWords = "测试屏蔽词");
            Require(Get<TextBox>(panel, "BlockBox").Text == "测试屏蔽词", "外部修改屏蔽词没有同步到面板");
            var show = Get<ToggleSwitch>(panel, "ShowToggle");
            show.IsOn = false;
            await LayoutAsync(panel);
            Require(Get<StackPanel>(panel, "Appearance").Visibility == Visibility.Collapsed && fixture.Settings.Danmaku.Opacity == 45
                && tabs.Visibility == Visibility.Collapsed && Get<StackPanel>(panel, "Matching").Visibility == Visibility.Visible,
                "面板关闭显示未隐藏外观、匹配不可用或丢失偏好");
            show.IsOn = true;
            await LayoutAsync(panel);
            Require(Get<StackPanel>(panel, "Appearance").Visibility == Visibility.Visible && opacity.Value == 45, "面板恢复显示未恢复偏好");
            await SaveProbeScreenAsync($"player-danmaku-panel-{width}-screen.png");
            tabs.SelectedItem = Get<SelectorBarItem>(panel, "FilterTab");
            await LayoutAsync(panel);
            Require(Get<StackPanel>(panel, "Filters").Visibility == Visibility.Visible
                && Get<StackPanel>(panel, "Matching").Visibility == Visibility.Collapsed, "屏蔽分区没有独立显示");
            var block = Get<TextBox>(panel, "BlockBox");
            block.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 1 });
            await LayoutAsync(block);
            await SaveProbeScreenAsync($"player-danmaku-panel-bottom-{width}-screen.png");
            tabs.SelectedItem = Get<SelectorBarItem>(panel, "DisplayTab");
            var restore = Get<Button>(panel, "RestoreAppearanceButton");
            ((IInvokeProvider)new ButtonAutomationPeer(restore).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => opacity.Value == 80);
            Require(fixture.Settings.Danmaku.Enabled && fixture.Settings.Danmaku.BlockedWords == "测试屏蔽词"
                && opacity.Value == 80 && fixture.Settings.Danmaku.Opacity == 80
                && (string?)Get<ComboBox>(panel, "FontFamilyBox").SelectedItem == "Microsoft YaHei Semibold"
                && Get<ComboBox>(panel, "BorderStyleBox").SelectedIndex == 1
                && !fixture.Settings.Danmaku.Bold && fixture.Settings.Danmaku.ScaleWithWindow,
                "恢复外观没有复位，或清空了启用/屏蔽词");
            opacity.Value = 45;
            Field(vm, "_generation", 1);
            opacity.Value = 50;
            Require(fixture.Settings.Danmaku.Opacity == 45, "过期面板修改了新一场播放的设置");
            Require(Get<TextBlock>(panel, "SessionMessage").Visibility == Visibility.Visible, "过期面板没有显示恢复提示");

            // 不创建播放后端；直接重放真实 Closed 回调的迟到顺序，检查旧面板不会取消新搜索。
            var holder = new PlayerPage();
            var oldFlyout = new Flyout { Content = panel };
            var nextPanel = new DanmakuPanel();
            nextPanel.Attach(vm);
            var nextFlyout = new Flyout { Content = nextPanel };
            try
            {
                Field(holder, "_danmakuFlyout", oldFlyout);
                Call(holder, "CloseDanmakuPanel");
                Require(Get<bool>(panel, "_closed") && Get<Flyout?>(holder, "_danmakuFlyout") is null,
                    "主动关闭未释放当前浮层及其面板");
                var request = vm.DanmakuSearchRequest;
                panel.Close();
                Require(vm.DanmakuSearchRequest == request, "重复关闭旧面板取消了后续搜索");
                Field(holder, "_danmakuFlyout", nextFlyout);
                Call(holder, "OnDanmakuFlyoutClosed", oldFlyout, panel);
                Require(ReferenceEquals(Get<Flyout?>(holder, "_danmakuFlyout"), nextFlyout)
                    && ReferenceEquals(nextFlyout.Content, nextPanel)
                    && !Get<bool>(nextPanel, "_closed") && vm.DanmakuSearchRequest == request,
                    "旧浮层的迟到关闭影响了新面板或新搜索");
                Call(holder, "OnDanmakuFlyoutClosed", nextFlyout, nextPanel);
                Require(Get<bool>(nextPanel, "_closed") && Get<Flyout?>(holder, "_danmakuFlyout") is null,
                    "当前浮层关闭后未释放面板");
            }
            finally { nextPanel.Close(); holder.Detach(); holder.Shutdown(); }
        }
        finally { panel.Close(); _root.Children.Remove(panel); await vm.ShutdownAsync(); }
    }

    private async Task DanmakuPanelTmdbSearchAsync(DanmakuPanel panel, PlayerViewModel vm,
        DanmakuPanelSearchTransport transport, int width)
    {
        var tmdbRow = Get<Grid>(panel, "TmdbRow");
        var tmdb = Get<TextBox>(panel, "TmdbIdBox");
        var mode = Get<ComboBox>(panel, "MatchModeBox");
        var title = Get<TextBox>(panel, "TitleBox");
        var episode = Get<TextBox>(panel, "EpisodeBox");
        var search = Get<Button>(panel, "SearchButton");
        var results = Get<ListView>(panel, "Results");
        var customTitle = Get<TextBox>(panel, "CustomTitleBox");
        var customEpisode = Get<TextBox>(panel, "CustomEpisodeBox");
        var customSearch = Get<Button>(panel, "CustomSearchButton");
        var customResults = Get<ListView>(panel, "CustomResults");
        var libraries = Get<SelectorBar>(panel, "SearchTabs");
        var officialTab = Get<SelectorBarItem>(panel, "DandanSectionLabel");
        var customTab = Get<SelectorBarItem>(panel, "CustomSectionLabel");
        var load = Get<Button>(panel, "LoadButton");
        var message = Get<TextBlock>(panel, "SessionMessage");
        var seasonBox = Get<TextBox>(panel, "SeasonBox");
        Require(mode.Visibility == Visibility.Visible && mode.Items.Count == 2 && tmdb.Text == "209867",
            "官方搜索没有匹配方式选择或没有预填当前电影的 TMDB ID");
        Require(libraries.SelectedItem == officialTab && Get<StackPanel>(panel, "DandanSearchSection").Visibility == Visibility.Visible
            && Get<StackPanel>(panel, "CustomSearchSection").Visibility == Visibility.Collapsed,
            "合并模式在搜索弹弹play 时没有收起自部署表单");
        Require(customTitle.Visibility == Visibility.Visible && customTitle.Text == "测试作品",
            "合并模式没有给 danmu_api 自己一栏可改的片名");
        Require(results.Visibility == Visibility.Collapsed && customResults.Visibility == Visibility.Collapsed,
            "还没搜索就显示了某个来源的结果区");
        mode.SelectedIndex = 1;
        await LayoutAsync(panel);
        Require(tmdbRow.Visibility == Visibility.Visible && title.Visibility == Visibility.Collapsed
            && customTitle.Visibility == Visibility.Visible && customTitle.Text == "测试作品",
            "弹弹play 切到 TMDB 后没有收起自己的片名，或连 danmu_api 的片名一起收起了");
        Require(episode.Visibility == Visibility.Collapsed && customEpisode.Visibility == Visibility.Collapsed,
            "电影仍然显示集数输入");
        Require(new TextBoxAutomationPeer(tmdb).GetName().Contains("TMDB ID", StringComparison.Ordinal),
            "TMDB ID 输入框没有可访问名称");
        Require(tmdb.Focus(FocusState.Keyboard), "TMDB ID 输入框无法取得键盘焦点");
        episode.Text = "7";
        customEpisode.Text = "7";

        tmdb.Text = "209868";
        await SearchAsync(search, results, 1);
        var official = transport.Requests.Last(request => request.Host == "api.dandanplay.net");
        Require(official.TmdbId == "209868" && official.TmdbType == "1" && official.Episode is null && official.Title is null,
            "弹弹play 没有按 TMDB 编号和电影类型请求，或电影仍发送了集数");
        Require(customResults.Visibility == Visibility.Collapsed, "只搜弹弹play 时自部署结果区被显示");
        tmdb.StartBringIntoView();
        await LayoutAsync(panel);
        await SaveProbeScreenAsync($"player-danmaku-tmdb-{width}-screen.png");

        results.SelectedIndex = 0;
        await LayoutAsync(panel);
        Require(load.Visibility == Visibility.Visible && load.ActualHeight > 0, "选中结果后没有加载入口");
        libraries.SelectedItem = customTab;
        await LayoutAsync(panel);
        Require(load.Visibility == Visibility.Collapsed && results.SelectedItem is null && customTitle.ActualHeight > 0
            && Get<TextBox>(panel, "DateYearBox").Text == "2024", "切库仍允许加载隐藏选中项或丢失自部署草稿");
        customTitle.Text = "自部署测试作品";
        await SearchAsync(customSearch, customResults, 1);
        var custom = transport.Requests.Last(request => request.Host == "127.0.0.1"
            && request.Path.EndsWith("/search/episodes", StringComparison.Ordinal));
        Require(custom.Title == "自部署测试作品" && custom.TmdbId is null && custom.Episode is null,
            "自部署来源没有按自己那栏的片名搜索或泄漏了 TMDB 编号");
        Require(results.Visibility == Visibility.Visible && results.Items.Count == 1
            && customResults.Visibility == Visibility.Visible && customResults.Items.Count == 1,
            "两个来源的结果没有各占一栏，或后搜的一栏把前一栏清掉了");
        customResults.SelectedIndex = 0;
        await UntilAsync(() => customResults.ActualHeight > 0);
        customResults.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
        await LayoutAsync(panel);
        await LayoutAsync(panel);
        await SaveProbeScreenAsync($"player-danmaku-both-{width}-screen.png");

        libraries.SelectedItem = officialTab;
        await LayoutAsync(panel);
        Require(results.Items.Count == 1 && tmdb.Text == "209868" && load.Visibility == Visibility.Collapsed,
            "切回弹弹play 丢失结果或编号，或仍能加载自部署选择");
        results.SelectedIndex = 0;
        Invoke(load);
        await UntilAsync(() => load.IsEnabled && transport.CommentReads == 1 && vm.DanmakuStatus.Contains("已下载", StringComparison.Ordinal));
        Require(transport.CommentHost == "api.dandanplay.net", "同号结果加载到了错误的弹幕库");
        foreach (var invalid in new[] { "", "abc", "0", "-1", "2147483648" })
        {
            var before = transport.Requests.Count;
            tmdb.Text = invalid;
            Invoke(search);
            await LayoutAsync(panel);
            await UntilAsync(() => message.Visibility == Visibility.Visible && message.Text.Contains("TMDB ID", StringComparison.Ordinal));
            Require(transport.Requests.Count == before && search.IsEnabled, "无效 TMDB ID 仍发出请求或未恢复搜索按钮");
        }

        tmdb.Text = "209870";
        mode.SelectedIndex = 0;
        await LayoutAsync(panel);
        Require(tmdbRow.Visibility == Visibility.Collapsed && title.Visibility == Visibility.Visible
            && title.Text == "测试作品" && episode.Visibility == Visibility.Collapsed,
            "片名匹配模式没有收起编号并恢复自己的片名，或电影仍显示集数");
        await SearchAsync(search, results, 1);
        var byTitle = transport.Requests.Last(request => request.Host == "api.dandanplay.net");
        Require(byTitle.Title == "测试作品" && byTitle.TmdbId is null && byTitle.TmdbType is null && byTitle.Episode is null,
            "片名匹配模式仍发送了隐藏的 TMDB 编号或电影集数");
        title.StartBringIntoView();
        await LayoutAsync(panel);
        await SaveProbeScreenAsync($"player-danmaku-title-{width}-screen.png");

        // 换成一集：两栏的集数都回来，TMDB 类型变成剧集，各自照常搜索。
        var episodeItem = new EmbyItem
        {
            Type = EmbyItemType.Episode,
            Name = "测试单集",
            SeriesId = "series",
            IndexNumber = 7,
            ParentIndexNumber = 1,
            PremiereDate = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };
        Field(vm, "_nowPlaying", episodeItem);
        Field(vm, "_parent", new EmbyItem
        {
            Type = EmbyItemType.Series,
            Id = "series",
            Name = "测试剧",
            PremiereDate = new DateTimeOffset(2024, 4, 7, 0, 0, 0, TimeSpan.Zero)
        });
        vm.ResetDanmaku(episodeItem);
        panel.Attach(vm);
        Get<SelectorBar>(panel, "PanelTabs").SelectedItem = Get<SelectorBarItem>(panel, "MatchTab");
        await LayoutAsync(libraries);
        libraries.SelectedItem = customTab;
        await LayoutAsync(panel);
        var yearBox = Get<TextBox>(panel, "DateYearBox");
        var monthBox = Get<TextBox>(panel, "DateMonthBox");
        var dayBox = Get<TextBox>(panel, "DateDayBox");
        var autoFill = Get<Button>(panel, "AutoFillDateButton");
        Require(yearBox.Text == "" && monthBox.Text == "" && dayBox.Text == "",
            $"单集把所属剧的首播日期预填进了 danmu_api 输入框：{yearBox.Text}-{monthBox.Text}-{dayBox.Text}");
        Invoke(autoFill);
        await UntilAsync(() => yearBox.Text.Length > 0);
        Require(yearBox.Text == "2024" && monthBox.Text == "04" && dayBox.Text == "07",
            $"单集自动填充没有取所属剧首播日期：{yearBox.Text}-{monthBox.Text}-{dayBox.Text}");
        Require(seasonBox.Visibility == Visibility.Visible, "播放电视剧时季输入框仍被电影规则收起");
        await LayoutAsync(panel);
        RequireSearchRadius(customTitle);
        RequirePanelText(customTitle, NativePanelContrast);
        var dateGrid = Get<Grid>(panel, "SeasonDateRow");
        foreach (var field in new[] { seasonBox, customEpisode, yearBox, monthBox, dayBox })
        {
            var column = Grid.GetColumn(field);
            var slot = dateGrid.ColumnDefinitions[column].ActualWidth;
            var face = PanelPart<Border>(field, "BorderElement");
            var area = Bounds(face, field);
            RequirePanelText(field, NativePanelContrast);
            Require(PanelVisible(field) && field.ActualWidth <= slot + 1 && area.Left >= -1 && area.Right <= slot + 1
                && Math.Abs(area.Width - slot) <= 1, $"{width} {field.Name} 模板边角越出列宽：{area} / {slot}");
        }
        await SaveProbeScreenAsync($"player-danmaku-episode-{width}-screen.png");
        libraries.SelectedItem = officialTab;
        Require(mode.SelectedIndex == 0 && tmdbRow.Visibility == Visibility.Collapsed,
            "没有编号的条目没有回到片名匹配");
        Require(episode.Visibility == Visibility.Visible && customEpisode.Visibility == Visibility.Visible,
            "剧集条目没有在两栏都显示集数");
        title.Text = "测试剧集";
        episode.Text = "7";
        customTitle.Text = "测试剧集自部署";
        customEpisode.Text = "7";
        mode.SelectedIndex = 1;
        tmdb.Text = "209870";
        await LayoutAsync(panel);
        await SearchAsync(search, results, 1);
        var seriesRequest = transport.Requests.Last(request => request.Host == "api.dandanplay.net");
        Require(seriesRequest.TmdbId == "209870" && seriesRequest.TmdbType == "0" && seriesRequest.Episode == "7",
            "剧集条目没有按剧集类型和集数请求");

        vm.ChangeDanmakuPreferences(settings => settings.Source = DanmakuSourceMode.DanmuApi);
        await UntilAsync(() => Get<StackPanel>(panel, "DandanSearchSection").Visibility == Visibility.Collapsed);
        Require(Get<StackPanel>(panel, "CustomSearchSection").Visibility == Visibility.Visible
            && Get<StackPanel>(panel, "DandanSearchSection").Visibility == Visibility.Collapsed,
            "单来源 danmu_api 模式仍显示弹弹play 的搜索分区");
        Require(Get<Grid>(panel, "SeasonDateRow").Visibility == Visibility.Visible
            && customTitle.Visibility == Visibility.Visible,
            "切到 danmu_api 后没有显示季与首播日期输入或丢失片名");
        Require(customEpisode.Visibility == Visibility.Visible, "剧集条目在 danmu_api 下丢了集数");
        await SearchAsync(customSearch, customResults, 1);
        var customOnly = transport.Requests.Skip(transport.Requests.Count - 2).ToArray();
        Require(customOnly.Length == 2 && customOnly.All(request => request.Host == "127.0.0.1"
                && request.TmdbId is null && request.TmdbType is null)
            && customOnly.Any(request => request.Path.EndsWith("/search/episodes", StringComparison.Ordinal)),
            "自部署搜索没有使用标题或泄漏了隐藏的 TMDB 编号");
        vm.ChangeDanmakuPreferences(settings => settings.Source = DanmakuSourceMode.Both);
        await UntilAsync(() => libraries.Visibility == Visibility.Visible);
        Require(libraries.SelectedItem == customTab && Get<StackPanel>(panel, "DandanSearchSection").Visibility == Visibility.Collapsed
            && Get<StackPanel>(panel, "CustomSearchSection").Visibility == Visibility.Visible,
            "切回合并模式没有保留当前搜索库");
        libraries.SelectedItem = officialTab;
        Require(tmdbRow.Visibility == Visibility.Visible && tmdb.Text == "209870" && title.Text == "测试剧集"
            && customTitle.Text == "测试剧集自部署",
            "切回合并模式丢失了任一栏的片名或 TMDB 草稿");
        Require(transport.Writes == 0, "搜索夹具出现非 GET 写入");
        File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, $"player-danmaku-tmdb-{width}.txt"),
            "真实 TextBox/ComboBox 与 UIA 搜索按钮流程通过：弹弹play 与 danmu_api 各一栏输入与结果、片名与TMDB二选一、两栏互不覆盖、电影不显示也不发送集数、剧集按集数查、编号类型跟随条目、空及非法编号零请求、隐藏字段不参与请求、切源与草稿保留；匿名假 HTTP，无真实服务与播放。\n");

        void Invoke(Button button) =>
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        async Task SearchAsync(Button button, ListView list, int expected)
        {
            var before = transport.Requests.Count;
            Invoke(button);
            await UntilAsync(() => button.IsEnabled && transport.Requests.Count > before
                && list.Visibility == Visibility.Visible && list.Items.Count == expected);
            await LayoutAsync(panel);
        }
    }

    private sealed record DanmakuPanelSearchRequest(string Host, string Path, string? TmdbId, string? TmdbType, string? Title, string? Episode);

    private sealed class DanmakuPanelSearchTransport : HttpMessageHandler
    {
        internal ConcurrentQueue<DanmakuPanelSearchRequest> Requests { get; } = new();
        internal int Writes { get; private set; }
        internal int CommentReads { get; private set; }
        internal string? CommentHost { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get)
            {
                Writes++;
                throw new InvalidOperationException("弹幕搜索探针禁止非 GET 请求");
            }
            var uri = request.RequestUri!;
            if (uri.Host == "api.dandanplay.net" && uri.AbsolutePath == "/api/v2/comment/230001")
            {
                CommentReads++;
                CommentHost = uri.Host;
                return Task.FromResult(Json(new { comments = new[] { new { p = "12,1,16777215,1", m = "离线匹配" } } }));
            }
            if (uri.Host is not ("api.dandanplay.net" or "127.0.0.1")
                || !uri.AbsolutePath.StartsWith("/api/v2/search/", StringComparison.Ordinal))
                throw new InvalidOperationException("弹幕搜索探针拒绝未知请求");
            Requests.Enqueue(new(uri.Host, uri.AbsolutePath, Query(request, "tmdbId"), Query(request, "tmdbIdType"),
                Query(request, "anime"), Query(request, "episode")));
            return Task.FromResult(uri.AbsolutePath.EndsWith("/anime", StringComparison.Ordinal)
                ? Json(new { success = true, errorCode = 0, animes = new[] { new { animeId = 23, startDate = "2024-04-07" } } })
                : Json(new
                {
                    success = true,
                    errorCode = 0,
                    hasMore = false,
                    animes = new[] { new { animeId = 23, animeTitle = "离线 TMDB 搜索结果",
                        episodes = new[] { new { episodeId = 230001, episodeTitle = "第7话" } } } }
                }));
        }
    }

    /// <summary>
    /// 「弹幕」分类下的三张卡，按屏上次序。拆卡之后不能再拿 <c>Single(Category == "弹幕")</c> 找它 —— 那是
    /// 2026-10-27 之前的形状。
    /// </summary>
    private static SettingSection[] DanmakuCards(SettingsPage page) =>
        [.. page.ViewModel.Sections.Where(section => section.Category == "弹幕")];

    private static SettingRow[] DanmakuRows(SettingsPage page) =>
        [.. DanmakuCards(page).SelectMany(section => section.Rows)];

    /// <summary>
    /// 一行容器模板根上的边框粗细。设置行的分隔线是行模板根上的 1px 上边框（见 SettingRow.DividerThickness），
    /// 容器要等模板落定才拿得到 —— 所以等它，超时就是失败，不返回一个「看起来像 0」的默认值。
    /// </summary>
    private static async Task<Thickness> RowBorderAsync(ItemsControl list, object row)
    {
        for (var attempt = 0; attempt < 120; attempt++)
        {
            if (list.ContainerFromItem(row) is FrameworkElement container
                && VisualTreeHelper.GetChildrenCount(container) > 0
                && VisualTreeHelper.GetChild(container, 0) is Grid root) return root.BorderThickness;
            list.UpdateLayout();
            await Task.Delay(16);
        }
        throw new InvalidOperationException("设置行容器没有落到模板根上");
    }
}
