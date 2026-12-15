using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Scrobbling;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task ScrobblingRecordsAsync()
    {
        using var http = new HttpClient(new RejectNetwork());
        using var bangumi = new BangumiClient(http);
        ScrobblingService NewHistory() => new(new AppSettings(), PassthroughSecretProtector.Instance, bangumi);
        using var service = NewHistory();
        void Record(string title, ScrobblingRecordOutcome outcome, ScrobblingService? target = null) =>
            Call(target ?? service, "AddRecord", title, 8, outcome, "匿名同步结果");

        Record("离线示例三", ScrobblingRecordOutcome.Watched);
        Record("离线示例二", ScrobblingRecordOutcome.Skipped);
        Record("离线示例一", ScrobblingRecordOutcome.Failed);
        var original = _root.XamlRoot.Size;
        var isCurrent = true;
        try
        {
            await InspectScrobblingDialogAsync(service, () => isCurrent, async (content, _) =>
            {
                var filter = Get<ComboBox>(content, "ScrobblingRecordsFilter");
                var list = Get<ListView>(content, "ScrobblingRecordsList");
                var summary = Get<TextBlock>(content, "RecordsSummary");
                Require(filter.Visibility == Visibility.Visible && filter.SelectedIndex == 0 && filter.Items.Count == 4
                    && !string.IsNullOrEmpty(AutomationProperties.GetName(filter)), "同步记录没有完整且可访问的筛选选项");
                Require(list.Items.Count == 3 && list.Visibility == Visibility.Visible, "全部记录未完整显示");
                var episodeLabel = string.Format(UiText.Translate("第 {0} 集"), 8);
                (string Outcome, string Title)[] expected =
                [
                    ("已看", $"离线示例三 · {episodeLabel}"),
                    ("已跳过", $"离线示例二 · {episodeLabel}"),
                    ("失败", $"离线示例一 · {episodeLabel}")
                ];
                for (var index = 0; index < expected.Length; index++)
                {
                    var (outcome, title) = expected[index];
                    filter.SelectedIndex = index + 1;
                    Require(list.Items.Count == 1 && list.Items[0] is ScrobblingRecordRow row
                        && row.Outcome == UiText.Translate(outcome) && row.EpisodeTitle == title,
                        $"Bangumi「{outcome}」筛选应显示「{title}」");
                    await UntilAsync(() => list.ContainerFromIndex(0) is ListViewItem item
                        && Descendants(item).OfType<TextBlock>().Any(text => text.Text == title && text.ActualHeight > 0));
                }
                var firstFailure = list.Items[0];
                var source = list.ItemsSource;
                var selection = filter.SelectedItem;
                await Task.Run(() => Record("新增已看", ScrobblingRecordOutcome.Watched));
                await UntilAsync(() => summary.Text.Contains("4 / 100", StringComparison.Ordinal));
                Require(list.Items.Count == 1 && ReferenceEquals(firstFailure, list.Items[0]), "新增其他结果影响了失败筛选");

                for (var index = 0; index < 24; index++)
                    Record($"新增失败 {index}", ScrobblingRecordOutcome.Failed);
                await UntilAsync(() => list.Items.Count == 25);
                Require(ReferenceEquals(source, list.ItemsSource) && ReferenceEquals(selection, filter.SelectedItem)
                    && ReferenceEquals(firstFailure, list.Items[^1]) && list.Items[0] is ScrobblingRecordRow latest
                    && latest.EpisodeTitle.StartsWith("新增失败 23", StringComparison.Ordinal)
                    && selection is ScrobblingRecordsFilterOption { Text: var count } && count.EndsWith("(25)", StringComparison.Ordinal),
                    "实时记录未保留筛选或旧行，或者最新记录未排首位");

                var scroll = Descendants(list).OfType<ScrollViewer>().First();
                var panel = (ItemsStackPanel)list.ItemsPanelRoot;
                await UntilAsync(() => scroll.ActualHeight > 0 && scroll.ScrollableHeight > 0);
                await ScrollProbeAsync(scroll, scroll.ScrollableHeight * .45);
                Require(panel.FirstVisibleIndex > 0 && panel.FirstVisibleIndex < list.Items.Count, "长列表未滚动到中段");
                var firstVisible = list.Items[panel.FirstVisibleIndex];
                Record("滚动时新增", ScrobblingRecordOutcome.Failed);
                await UntilAsync(() => list.Items.Count == 26);
                await LayoutAsync(list);
                Require(panel.FirstVisibleIndex >= 0 && ReferenceEquals(firstVisible, list.Items[panel.FirstVisibleIndex]),
                    "读取旧记录时，新记录挤走了原先的滚动项");

                isCurrent = false;
                Record("旧活动期结果", ScrobblingRecordOutcome.Failed);
                await SettleAsync();
                Require(list.Items.Count == 26, "已失效活动期的事件仍更新了弹窗");
                isCurrent = true;
                Record("当前活动期结果", ScrobblingRecordOutcome.Failed);
                await UntilAsync(() => list.Items.Count == 28);

                await LayoutAtWindowSizeAsync(_root, 360, 520);
                await LayoutAsync(content);
                Require(_root.XamlRoot.Size.Width < 400 && content.ActualWidth is > 0 and < 300,
                    $"记录弹窗未随宿主缩窄：宿主 {_root.XamlRoot.Size.Width:0}，正文 {content.ActualWidth:0}（请求 {content.Width:0}）");
                var summaryBottom = summary.TransformToVisual(content).TransformPoint(new Windows.Foundation.Point(0, summary.ActualHeight)).Y;
                var filterOrigin = filter.TransformToVisual(content).TransformPoint(new Windows.Foundation.Point());
                Require(filter.ActualWidth > 0 && filter.ActualHeight > 0 && filterOrigin.Y >= summaryBottom - 1
                    && filterOrigin.X + filter.ActualWidth <= content.ActualWidth + 1, "窄窗中筛选未换行或超出内容边界");

                filter.SelectedIndex = 0;
                Require(list.Items.Count == 31 && ReferenceEquals(source, list.ItemsSource), "切回全部未恢复完整记录");
            });
        }
        finally { ResizeProbeClient((int)Math.Round(original.Width), (int)Math.Round(original.Height)); }

        using var fresh = NewHistory();
        await InspectScrobblingDialogAsync(fresh, () => true, async (content, dialog) =>
        {
            var filter = Get<ComboBox>(content, "ScrobblingRecordsFilter");
            var list = Get<ListView>(content, "ScrobblingRecordsList");
            var empty = Get<TextBlock>(content, "RecordsEmpty");
            Require(filter.Visibility == Visibility.Collapsed && list.Visibility == Visibility.Collapsed
                && list.Items.Count == 0 && empty.Visibility == Visibility.Visible && empty.ActualHeight > 0
                && empty.Text == UiText.Translate("还没有自动标记记录。"),
                "没有同步记录时，弹窗未正确显示空状态");
            await SaveProbeScreenAsync("scrobbling-empty-screen.png", PopupContaining(dialog));
            Record("首次已看", ScrobblingRecordOutcome.Watched, fresh);
            await UntilAsync(() => filter.Visibility == Visibility.Visible);
            Require(filter.SelectedIndex == 3 && empty.Visibility == Visibility.Visible && list.Items.Count == 0
                && empty.Text == UiText.Translate("这个分类下还没有同步记录。"), "空记录到实时更新未保留初选失败分类");
            Record("首次失败", ScrobblingRecordOutcome.Failed, fresh);
            await UntilAsync(() => list.Items.Count == 1);
            Require(list.Visibility == Visibility.Visible && empty.Visibility == Visibility.Collapsed, "筛选空状态未恢复为新记录");
            var episodeTitle = $"首次失败 · {string.Format(UiText.Translate("第 {0} 集"), 8)}";
            Require(list.Items[0] is ScrobblingRecordRow bangumiRow && bangumiRow.EpisodeTitle == episodeTitle,
                "Bangumi 记录标题应显示作品名和集号");
            await UntilAsync(() => Descendants(list).OfType<TextBlock>()
                .Any(text => text.Text == episodeTitle && text.ActualHeight > 0));
            await SaveProbeScreenAsync("scrobbling-recovered-screen.png", PopupContaining(dialog));
        }, ScrobblingRecordOutcome.Failed);
        Require(service.GetRecords().Count == 31 && fresh.GetRecords().Count == 2, "两次检查的同步记录串在了一起");
        await InspectScrobblingNotificationToggleAsync();
    }

    private async Task InspectScrobblingNotificationToggleAsync()
    {
        using var fixture = CreateFixture();
        using var moviePilot = new MoviePilotClient(new RejectNetwork());
        fixture.Settings.MoviePilot.Enabled = false;
        var paths = CreateProbePaths("settings-scrobbling");
        var page = CreateMotionSettingsPage(fixture, moviePilot, paths);
        _root.Children.Add(page);
        try
        {
            BeginSettingsFixtureVisit(page);
            await page.ViewModel.ReloadAsync();
            Require(page.Categories.Contains(SettingsViewModel.MoviePilotCategory) && !page.Categories.Contains("打格子"),
                "打格子应归入 MoviePilot，且 MoviePilot 关闭时设置入口仍可用");
            const string Bangumi = "启用 Bangumi 打格子";
            page.ViewModel.SettingsSearchQuery = Bangumi;
            var result = page.ViewModel.SettingsSearchResults.Single(entry => entry.Label == Bangumi);
            Require(page.NavigateSettingsSearchResult(result) && page.SelectedCategory == SettingsViewModel.MoviePilotCategory,
                "应通过设置搜索跳到 MoviePilot 下的 Bangumi 开关");
            await LayoutSettingsAsync(page);
            await UntilAsync(() => page.SearchNavigationReading.Contains("完成=", StringComparison.Ordinal));

            const string Notification = "打格子失败或跳过时发送系统通知";
            ToggleSwitch? VisibleToggle(string label) => Descendants(page).OfType<ToggleSwitch>()
                .FirstOrDefault(control => AutomationProperties.GetName(control) == UiText.Translate(label) && control.ActualHeight > 0);
            static void Toggle(ToggleSwitch control) =>
                ((IToggleProvider)new ToggleSwitchAutomationPeer(control).GetPattern(PatternInterface.Toggle)).Toggle();

            Require(VisibleToggle("MoviePilot 连接") is { IsOn: false }
                && VisibleToggle(Bangumi) is not null, "MoviePilot 关闭时应保留连接恢复和打格子入口");
            Require(VisibleToggle(Notification) is null && !fixture.Settings.Scrobbling.NotifyOnFailure,
                "站点关闭时通知开关未隐藏或开启了默认通知");
            var bangumi = VisibleToggle(Bangumi) ?? throw new InvalidOperationException("找不到 Bangumi 启用开关");
            Toggle(bangumi);
            await UntilAsync(() => VisibleToggle(Notification) is not null);
            var notification = VisibleToggle(Notification)!;
            Require(!notification.IsOn, "通知开关的显示值与设置默认值不一致");
            Toggle(notification);
            Require(fixture.Settings.Scrobbling.NotifyOnFailure, "通过无障碍开关启用通知未写回设置");
            Toggle(bangumi);
            await UntilAsync(() => VisibleToggle(Notification) is null);
            Toggle(bangumi);
            await UntilAsync(() => VisibleToggle(Notification) is { IsOn: true });
        }
        finally
        {
            page.Release();
            page.ViewModel.Dispose();
            _root.Children.Remove(page);
        }
    }

    private async Task InspectScrobblingDialogAsync(ScrobblingService service,
        Func<bool> isCurrent, Func<ScrobblingRecordsView, ContentDialog, Task> check, ScrobblingRecordOutcome? initialOutcome = null)
    {
        var dialog = SettingsPage.CreateScrobblingRecordsDialog(_root.XamlRoot, service.GetRecords(), initialOutcome);
        var content = (ScrobblingRecordsView)dialog.Content;
        var shown = SettingsPage.ShowScrobblingRecordsDialogAsync(dialog, service, isCurrent);
        try
        {
            await LayoutAsync(content);
            Require(Descendants(dialog).OfType<Button>().Any(button => button.Name == "CloseButton" && button.ActualWidth > 0)
                && DialogDismiss.GetClosesOnOutsideClick(dialog), "同步记录未加载统一弹窗模板");
            await check(content, dialog);
        }
        finally
        {
            dialog.Hide();
            await shown.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }
}
