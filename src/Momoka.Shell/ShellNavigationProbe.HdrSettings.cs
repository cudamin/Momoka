using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Mpv;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task SettingsWindowsHdrAsync(SettingsPage page, Fixture fixture, int width)
    {
        const string ToggleLabel = "播放 HDR 视频时临时开启 Windows HDR";
        const string RevokeLabel = "临时开启 Windows HDR 的授权";
        const string ScreenLabel = "当前播放屏幕";
        const string SupportLabel = "屏幕 HDR 支持情况";
        const string WindowsLabel = "Windows HDR 开关";
        const string CalibrationLabel = "Windows HDR 校准";
        var settings = fixture.Settings;
        settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv;
        settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        settings.Ui.CompactMode = false;
        var vm = page.ViewModel;
        var revoked = 0;
        var openedSettings = 0;
        var openedCalibration = 0;
        var screen = new HdrDisplay("fixture-private-id", 2, true, false, true, 620, 203, 10);
        var current = screen;
        vm.AttachWindowsHdr(() => Task.FromResult(current), () => revoked++,
            () => Task.FromResult(++openedSettings > 1), () => Task.FromResult(++openedCalibration > 1));
        await vm.ReloadAsync();
        page.SelectedCategory = "视频输出";
        await SettleAsync();
        var hdr = vm.Sections.Single(section => section.Title == "HDR 与杜比视界");
        Require(settings.Video.HdrMode == "tonemap" && !settings.Video.TemporaryWindowsHdr && Switch() is null,
            "新装默认没有保持映射到 SDR 和不授权");
        AssertFact(ScreenLabel, "屏幕 2");
        AssertFact(SupportLabel, "支持 HDR");
        AssertFact(WindowsLabel, "关闭");
        AssertFact(CalibrationLabel, "620 nits");
        Require(!Descendants(page).OfType<TextBlock>().Any(text => text.Text.Contains(screen.Id, StringComparison.Ordinal)),
            "设置页泄露屏幕标识");
        await PickAsync("");
        Require(Switch() is null, "自动模式不能授权临时开启");
        await PickAsync("passthrough");
        await CaptureAsync("ready", "HDR 处理", ScreenLabel, SupportLabel, WindowsLabel, CalibrationLabel, ToggleLabel);
        Require(Switch() is { IsOn: false, IsTabStop: true } control && control.Focus(FocusState.Keyboard), "授权开关不可聚焦");
        await AnswerAsync(false);
        Require(!settings.Video.TemporaryWindowsHdr && Switch() is { IsOn: false }, "点取消后仍授予权限");
        await AnswerAsync(true);
        Require(settings.Video.TemporaryWindowsHdr && Switch() is { IsOn: true }, "确认后授权未生效");
        await PickAsync("tonemap");
        Require(Switch() is null && settings.Video.TemporaryWindowsHdr, "切走模式清除了偏好或留下授权开关");
        await PickAsync("passthrough");
        Require(Switch() is { IsOn: true }, "切回 HDR 输出丢失授权");
        Switch()!.IsOn = false;
        await SettleAsync();
        Require(!settings.Video.TemporaryWindowsHdr && revoked == 1, "撤销未即时通知播放服务");
        await AnswerAsync(true);
        current = new();
        await InvokeAsync(ScreenLabel);
        AssertFact(WindowsLabel, "未知");
        Require(Switch() is null && settings.Video.TemporaryWindowsHdr, "屏幕未知时仍可授权或丢失原授权");
        await CaptureAsync("unknown", ScreenLabel, SupportLabel, WindowsLabel, RevokeLabel);
        await InvokeAsync(RevokeLabel);
        Require(!settings.Video.TemporaryWindowsHdr && revoked == 2 && hdr.Rows.All(row => row.Label != RevokeLabel),
            "屏幕丢失时无法撤销旧授权");
        current = screen with { Supported = false, WideColorOnly = true, CanSwitch = false };
        await InvokeAsync(ScreenLabel);
        AssertFact(SupportLabel, "仅支持广色域");
        Require(Switch() is null, "只有广色域的屏幕暴露了授权入口");
        current = screen with { UserEnabledButInactive = true, CanSwitch = false, PeakNits = null, WhiteNits = null };
        await InvokeAsync(ScreenLabel);
        AssertFact(ScreenLabel, "屏幕 2");
        AssertFact(SupportLabel, "支持 HDR");
        AssertFact(WindowsLabel, "已选择开启，当前未生效");
        Require(Switch() is null, "已选择但未生效的 HDR 不允许自动接管");
        await CaptureAsync("inactive", ScreenLabel, SupportLabel, WindowsLabel, CalibrationLabel);
        current = screen with { Enabled = true };
        await InvokeAsync(ScreenLabel);
        AssertFact(WindowsLabel, "开启");
        await InvokeAsync(WindowsLabel);
        await InvokeAsync(CalibrationLabel);
        AssertFact(WindowsLabel, "Win + I");
        AssertFact(CalibrationLabel, "Microsoft Store");
        await CaptureAsync("tools-unavailable", WindowsLabel, CalibrationLabel);
        await InvokeAsync(WindowsLabel);
        await InvokeAsync(CalibrationLabel);
        Require(openedSettings == 2 && openedCalibration == 2 && !Fact(WindowsLabel).Value.Contains("Win + I", StringComparison.Ordinal)
            && !Fact(CalibrationLabel).Value.Contains("Microsoft Store", StringComparison.Ordinal), "系统入口重试后未更新失败说明");
        await CaptureAsync("recovered", ScreenLabel, SupportLabel, WindowsLabel, CalibrationLabel, ToggleLabel);

        var language = UiText.Language;
        try
        {
            UiText.Language = UiLanguages.English;
            await vm.ReloadAsync();
            await SettleAsync();
            hdr = vm.Sections.Single(section => section.Title == "HDR 与杜比视界");
            AssertFact(ScreenLabel, "Display 2");
            AssertFact(SupportLabel, "HDR supported");
            AssertFact(WindowsLabel, "On");
            await AnswerAsync(false, english: true);
            Require(!settings.Video.TemporaryWindowsHdr, "英文取消选项仍触发了授权");
        }
        finally { UiText.Language = language; }

        SettingFactRow Fact(string label) => hdr.Rows.OfType<SettingFactRow>().Single(row => row.Label == label);
        ToggleSwitch? Switch() => Descendants(page).OfType<ToggleSwitch>()
            .SingleOrDefault(item => AutomationProperties.GetName(item) == UiText.Translate(ToggleLabel));

        void AssertFact(string label, string value)
        {
            var fact = Fact(label);
            Require(fact.Value.Contains(value, StringComparison.Ordinal) && Descendants(page).OfType<TextBlock>()
                .Any(text => text.Text == fact.Value && text.IsLoaded && text.Visibility == Visibility.Visible), "读数未显示：" + label);
        }

        Task CaptureAsync(string stage, params string[] labels) => CaptureSettingsRecoveryRowsAsync(page, hdr,
            labels.Select(label => hdr.Rows.Single(row => row.Label == label)).ToArray(), $"settings-windows-hdr-{stage}-{width}-screen.png");

        async Task SettleAsync()
        {
            await LayoutAsync(page);
            await WaitForSettingsSettledAsync(page);
        }

        async Task PickAsync(string mode)
        {
            var row = hdr.Rows.OfType<SettingChoiceRow>().Single(row => row.Label == "HDR 处理");
            var combo = Descendants(page).OfType<ComboBox>().Single(item => AutomationProperties.GetName(item) == row.Label);
            combo.SelectedItem = row.Choices.Single(option => option.Label == MpvOutputOptions.Describe(MpvOutputOptions.HdrModes, mode));
            await SettleAsync();
            Require(settings.Video.HdrMode == mode, "处理模式未写回");
        }

        async Task InvokeAsync(string label)
        {
            var fact = Fact(label);
            var button = Descendants(page).OfType<Button>().Single(item => AutomationProperties.GetName(item) == fact.ActionAutomationName);
            Require(button.IsTabStop && button.Focus(FocusState.Keyboard), "操作按钮不可聚焦：" + label);
            new ButtonAutomationPeer(button).Invoke();
            await SettleAsync();
        }

        async Task AnswerAsync(bool agree, bool english = false)
        {
            var toggle = Switch()!;
            Require(!vm.HdrConfirmationPending && !toggle.IsOn && toggle.IsEnabled && toggle.IsLoaded,
                "授权开关未恢复可操作状态");
            ((IToggleProvider)new ToggleSwitchAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
            var title = UiText.Translate(ToggleLabel);
            await UntilAsync(() => DialogsFor(page.XamlRoot).Any(dialog => Equals(dialog.Title, title)));
            var dialog = DialogsFor(page.XamlRoot).Single(dialog => Equals(dialog.Title, title));
            await LayoutAsync(dialog);
            Require(!settings.Video.TemporaryWindowsHdr && dialog.Content is string warning
                && warning.Contains(english ? "briefly go black" : "短暂黑屏", StringComparison.Ordinal)
                && warning.Contains(english ? "other apps" : "其他应用", StringComparison.Ordinal)
                && dialog.CloseButtonText == (english ? "Cancel" : "取消")
                && dialog.PrimaryButtonText == (english ? "Allow temporary switching" : "允许临时开启")
                && dialog.DefaultButton == ContentDialogButton.Close, "未在授权前说明影响并默认取消");
            if (!agree) await SaveProbeScreenAsync($"settings-windows-hdr-consent{(english ? "-en" : "")}-{width}-screen.png", PopupContaining(dialog));
            var action = agree ? "PrimaryButton" : "CloseButton";
            new ButtonAutomationPeer(Descendants(dialog).OfType<Button>().Single(button => button.Name == action)).Invoke();
            // Dismissal removes the popup before ShowAsync completes. The old answer must have
            // settled, even on Cancel where the switch already displays Off during confirmation.
            await UntilAsync(() => !vm.HdrConfirmationPending && !DialogsFor(page.XamlRoot).Contains(dialog)
                && Switch()?.IsOn == agree);
            await SettleAsync();
        }
    }
}
