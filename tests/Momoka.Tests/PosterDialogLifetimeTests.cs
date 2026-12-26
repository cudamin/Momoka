using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>检查探针入口与关窗任务的接线。异常后同一 XamlRoot 再开弹窗由 MoviePilot 匿名探针实际驱动。</summary>
internal static class PosterDialogLifetimeTests
{
    public static void Register()
    {
        Test("订阅分享取证中断后先观察完整显示任务，再在同一窗口查看活动与文件统计", () =>
        {
            var home = Probe("Subscriptions");
            Assert.Contains("foreach (var action in new[] { \"分享订阅\", \"订阅活动\", \"文件统计\" })", home);
            Assert.Contains("WithMoviePilotDialogCleanupAsync(InspectActionAsync, () => CloseMoviePilotDialogAsync(active ?? FindAction(), show))", home);
            Assert.Contains("show.IsCompleted || (active = FindAction()) is not null", home);
            Assert.Contains("Require(interrupted is null,", home);
            Assert.Contains("when (ReferenceEquals(error, interrupted))", home);
            Assert.Contains("show.IsCompletedSuccessfully && DialogsFor(view.XamlRoot).Length == 0", home);
            Assert.Contains("Require(server.Writes.Count == 0, \"取消或只读弹窗触发服务器写入\")", home);
            var capture = home.IndexOf("SaveProbeScreenAsync(\"mp-home-\" + action", StringComparison.Ordinal);
            var interruption = home.IndexOf("if (interrupted is not null) throw interrupted;", StringComparison.Ordinal);
            Assert.True(capture >= 0 && interruption > capture);
        });

        Test("订阅编辑、电影核对与选季先绑定关闭结果，检查中断也等待页面释放操作", () =>
        {
            var recovery = Probe("SubscriptionRecovery");
            var home = Probe("Subscriptions");
            Assert.Contains("dialog.Closed += (_, args) => closed.TrySetResult(args.Result)", recovery);
            Assert.Contains("await closed.Task.WaitAsync(MoviePilotDialogTimeout)", recovery);
            Assert.Contains("Require(result == expected,", recovery);
            Assert.Contains("await CloseMoviePilotDialogAsync(dialog, closed.Task)", recovery);
            Assert.Contains("await UntilAsync(released)", recovery);
            Assert.Contains("OpenEditor() is null && !page.ViewModel.Working", recovery);
            Assert.Contains("confirm ? ContentDialogResult.Primary : ContentDialogResult.None", recovery);
            Assert.Contains("!Get<bool>(page, \"_choosingSeasons\") && Review() is null", recovery);
            Assert.Contains("OpenPicker() is null && dialog.ViewModel.Detail is null && !Get<bool>(page, \"_choosingSeasons\")", home);
            Assert.Equal(2, recovery.Split("await InspectSubscriptionDialogAsync(dialog,", StringSplitOptions.None).Length - 1);
            Assert.Contains("await InspectSubscriptionDialogAsync(dialog, ContentDialogResult.None, Released,", home);
            Assert.Contains("control.Name == \"ExpandMediaSeason\" && PanelVisible(control)", home);
        });

        Test("剧整理依次跟踪全部弹窗，预览检查失败后只取消当前窗口并重开清单", () =>
        {
            var series = Probe("SeriesReorganize");
            foreach (var name in new[] { "picker", "canceled", "form", "retry", "reopened", "empty", "late", "unavailable" })
                Assert.Contains($"= OpenAsync({name});", series);
            Assert.Equal(1, series.Split("MoviePilotDialog.ShowAsync(", StringSplitOptions.None).Length - 1);
            Assert.Contains("active = dialog;", series);
            Assert.Contains("return CloseMoviePilotDialogAsync(active, operation)", series);
            Assert.Contains("server.PendingHistory?.TrySetResult(true)", series);
            Assert.DoesNotContain("picker.Hide();", series);
            var preview = series.IndexOf("RequirePosterControls(form,", StringComparison.Ordinal);
            var interrupted = series.IndexOf("WithMoviePilotDialogCleanupAsync(() => Task.FromException(interrupted), CloseAsync)", StringComparison.Ordinal);
            var closed = series.IndexOf("await editing == ContentDialogResult.None && DialogsFor(_root.XamlRoot).Length == 0", StringComparison.Ordinal);
            var retry = series.IndexOf("OpenAsync(retry)", StringComparison.Ordinal);
            Assert.True(preview >= 0 && preview < interrupted && interrupted < closed && closed < retry);
            Assert.Contains("when (ReferenceEquals(error, interrupted))", series);
            Assert.Contains("server.Writes == 0 && fixture.Actions.Plays == 0", series[closed..retry]);
        });

        Test("整理和订阅按系统实际主题切换已打开的表单，选项加载完成后再读取模板", () =>
        {
            var series = Probe("SeriesReorganize");
            Assert.Contains("var restoreTheme = ThemeHost.Capture();", series);
            Assert.Contains("_root.RequestedTheme = requested;", series);
            Assert.Contains("var expected = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;", series);
            Assert.Contains("_root.RequestedTheme = dialog.RequestedTheme = expected;", series);
            Assert.Contains("_root.ActualTheme == expected && dialog.ActualTheme == expected", series);
            foreach (var (name, dialog) in new[] { ("SeriesReorganize", "picker"), ("ManualOrganize", "dialog!"), ("SubscriptionEditor", "dialog") })
            {
                var source = Probe(name);
                Assert.DoesNotContain("RequestedTheme = ElementTheme.Dark", source);
                Assert.Contains($"await ApplyMoviePilotPaletteAsync({dialog}, theme);", source);
                Assert.Contains($"RequirePosterControls({dialog},", source);
            }
            var chrome = Probe("LibraryDialogChrome");
            var sections = chrome.Split("private async Task RequireUnifiedMetadataAndTransferAsync");
            var readiness = sections[0].Split("private static bool StoragePickerReady")[1];
            Assert.Contains("Get<ContentControl>(transfer, \"FormPanel\").IsEnabled", readiness);
            Assert.Contains("Get<ComboBox>(transfer, \"TargetStorageBox\")", readiness);
            Assert.Contains("!picker.IsEnabled || picker.Items.Count == 0 || !PanelVisible(picker)", readiness);
            Assert.Contains("group.Name == \"CommonStates\"", readiness);
            var samples = sections[1];
            var ready = samples.IndexOf("await UntilAsync(() => StoragePickerReady(transfer)", StringComparison.Ordinal);
            var layout = samples.IndexOf("await LayoutAsync(transfer)", StringComparison.Ordinal);
            var inspect = samples.IndexOf("RequirePosterControls(dialog,", StringComparison.Ordinal);
            Assert.True(ready >= 0 && layout > ready && inspect > layout);
            Assert.Contains("action.MinHeight == PanelRowHeight && action.Padding == PanelToken<Thickness>(\"EgDialogButtonPadding\")", samples);
        });

        Test("海报与资源弹窗轮色结束后恢复外观档案、透明度和系统跟随", () =>
        {
            foreach (var name in new[] { "LibraryDialogChrome", "PosterDialogs", "JellyfinCardMenu", "FnNasToolbar", "JellyfinFilterPanel",
                "ResourceContrast", "ResourceOptions", "SeriesResourceBrowser", "SeriesReorganize", "MediaManagement", "SubscriptionScenes",
                "SearchLayout", "SearchPreview", "SearchProgress" })
            {
                var code = Probe(name);
                var capture = code.IndexOf("ThemeHost.Capture()", StringComparison.Ordinal);
                var cleanup = code.IndexOf("finally", Math.Max(0, capture), StringComparison.Ordinal);
                Assert.True(capture >= 0 && cleanup > capture && code.LastIndexOf("restoreTheme();", StringComparison.Ordinal) > cleanup, name);
            }
        });

        Test("手动整理与订阅编辑在异常时等待提交保护解除，观察显示任务并恢复主题", () =>
        {
            var series = Probe("SeriesReorganize");
            var editor = Probe("SubscriptionEditor");
            var manual = Probe("ManualOrganize");
            foreach (var source in new[] { series, editor, manual })
                Assert.Contains("await InspectMoviePilotDialogsAsync(InspectAsync,", source);
            Assert.Contains("try { await WithMoviePilotDialogCleanupAsync(inspect, close); }", series);
            Assert.Contains("await close();", series);
            Assert.Contains("!ReferenceEquals(failure, error)", series);
            Assert.Contains("throw new AggregateException(", series);
            Assert.Equal(2, series.Split("ThemeHost.Capture()").Length - 1);
            Assert.Equal(2, series.Split("restoreTheme();").Length - 1);
            Assert.Contains("!Get<bool>(form, \"_submitting\")", series);
            Assert.Contains("!editor.ViewModel.Working", series);
            Assert.Contains("if (!showing.IsCompleted) dialog.Hide();", series);
            Assert.Contains("await showing.WaitAsync(MoviePilotDialogTimeout)", series);
            Assert.Contains("!DialogsFor(_root.XamlRoot).Contains(dialog)", series);
            Assert.Contains("CloseMoviePilotDialogAsync(dialog, showing)", manual);
            Assert.Contains("CloseMoviePilotDialogAsync(dialog ?? FindEditor(), showing)", editor);
            Assert.Contains("showing.IsCompleted || (dialog = FindEditor()) is not null", editor);
            Assert.Contains("await showing.WaitAsync(MoviePilotDialogTimeout)", editor);
        });
    }

    private static string Probe(string part)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                return File.ReadAllText(Path.Combine(directory.FullName, "src", "Momoka.Shell", $"ShellNavigationProbe.{part}.cs"));
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }
}
