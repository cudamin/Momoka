using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotReceiptsAsync()
    {
        var preference = HomeMotion.PreferenceEnabled;
        var size = _root.XamlRoot.Size;
        try
        {
            foreach (var scenario in new[] { "review", "interrupt", "disabled", "smart", "cancel", "rejected", "auto" })
            {
                HomeMotion.ApplyPreference(scenario != "disabled");
                ResizeProbeClient(1120, 860);
                await CheckMoviePilotReceiptAsync(scenario);
            }
        }
        finally
        {
            HomeMotion.ApplyPreference(preference);
            ResizeProbeClient((int)Math.Round(size.Width), (int)Math.Round(size.Height));
        }
    }

    private async Task CheckMoviePilotReceiptAsync(string scenario)
    {
        var smart = scenario == "smart";
        var auto = scenario == "auto";
        var review = scenario == "review";
        var server = new MediaManagementProbeServer
        {
            Type = smart || auto ? "电视剧" : "电影",
            HistoryCount = review ? 3 : auto ? 2 : 1
        };
        using var fixture = CreateFixture(server);
        await fixture.SelectAsync();
        await ConnectMoviePilotAsync(fixture);
        var service = (MoviePilotService)fixture.Services.GetService(typeof(MoviePilotService))!;
        var scope = fixture.Session.Capture();
        var item = Subject(smart ? EmbyItemType.Series : auto ? EmbyItemType.Episode : EmbyItemType.Movie);
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/Items/" + item.Id, StringComparison.Ordinal)) return Task.FromResult(Json(item));
            if (path.EndsWith("/Items/mp-series", StringComparison.Ordinal)) return Task.FromResult(Json(Subject(EmbyItemType.Series)));
            if (path.EndsWith("/Items", StringComparison.Ordinal) && Query(request, "ParentId") == "mp-series")
                return Task.FromResult(Json(new { Items = new[] { Subject(EmbyItemType.Episode) }, TotalRecordCount = 1 }));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        var release = Pending<bool>();
        var requests = new List<string>();
        server.WriteReply = async token =>
        {
            requests.Add($"{server.LastMethod} {server.LastPath} {server.LastBody}");
            if (review && server.Writes == 3)
            {
                await release.Task.WaitAsync(token);
                throw new HttpRequestException("匿名第三条回执丢失");
            }
            return scenario == "rejected" ? new HttpResponseMessage(HttpStatusCode.BadRequest) : null;
        };
        var action = smart ? MoviePilotHistoryAction.SmartReorganize : MoviePilotHistoryAction.DeleteAll;
        var plan = auto ? await service.PrepareItemHistoryActionAsync(scope, item, action, service.ConnectionStamp, CancellationToken.None) : null;
        var dialog = new MoviePilotMediaManagementDialog(service, scope, item, action, preparedPlan: plan) { XamlRoot = _root.XamlRoot };
        var list = Get<ListView>(dialog, "RecordList");
        var notice = Get<InfoBar>(dialog, "Notice");
        var count = Get<TextBlock>(dialog, "CountText");
        var warning = Get<TextBlock>(dialog, "WarningText");
        var activity = Get<ProgressBar>(dialog, "Activity");
        var boards = new Dictionary<Storyboard, long>();
        var animated = HomeMotion.AnimationsEnabled;
        var showing = dialog.ShowAsync().AsTask();
        CompositionTarget.Rendering += Observe;
        try
        {
            await UntilAsync(() => dialog.IsPrimaryButtonEnabled || notice.IsOpen);
            Require(dialog.IsPrimaryButtonEnabled && dialog.Records.Count == server.HistoryCount && server.Writes == 0,
                $"{scenario} 未取得完整确认范围或提前写入，{notice.Message}");
            await UntilAsync(() => Mark(0) is not null);
            Require(NoMarks(), "原历史的整理成功误报为本次操作完成");
            await InvokeMediaCardDialogAsync(dialog, scenario == "cancel" ? "CloseButton" : "PrimaryButton");
            if (scenario == "cancel")
            {
                await showing;
                Require(server.Writes == 0 && dialog.CompletedResult is null && boards.Count == 0, "取消后仍提交或播放了确认");
                return;
            }
            if (review)
            {
                await UntilAsync(() => server.Writes == 3);
                await WaitForDiagnosticsFrameAsync();
                Require(PanelVisible(warning) && warning.Text.StartsWith("正在提交", StringComparison.Ordinal) && PanelVisible(activity),
                    "批次回执未收齐就撤下提交提示或进度条");
                Require(!dialog.IsPrimaryButtonEnabled && !list.IsEnabled && NoMarks(), "批次回执未收齐就显示完成或放开重复提交");
                await SaveProbeScreenAsync("mp-receipt-pending.png", PopupContaining(dialog));
                release.TrySetResult(true);
            }
            await UntilAsync(() => dialog.PrimaryButtonText.Length == 0 || showing.IsCompleted);
            string[] expected = smart ? ["POST /api/v1/history/transfer/ai-redo {\"history_ids\":[2]}"]
                : Enumerable.Range(auto ? 2 : 1, server.HistoryCount).Reverse()
                    .Select(id => $"DELETE /api/v1/history/transfer?deletesrc=true&deletedest=true {{\"id\":{id}}}").ToArray();
            Require(requests.SequenceEqual(expected), $"{scenario} 提交次数或范围不符，{string.Join(", ", requests)}");
            if (auto)
            {
                await showing.WaitAsync(TimeSpan.FromSeconds(3));
                Require(dialog.CompletedResult is { NeedsReview: false } && boards.Count == 0, "单集成功结果为播放勾号滞留");
                return;
            }
            await WaitForDiagnosticsFrameAsync();
            Require(!showing.IsCompleted && !dialog.IsPrimaryButtonEnabled, "需用户查看的结果自动关闭或允许再次提交");
            Require(warning.Visibility == Visibility.Collapsed && activity.Visibility == Visibility.Collapsed,
                $"{scenario} 提交结束仍显示提交提示或进度条");
            if (smart || scenario == "rejected")
            {
                Require(NoMarks() && (smart
                    ? State(0) == "已提交" && count.Text.Contains("不代表文件已整理完成", StringComparison.Ordinal)
                    : notice.IsOpen && notice.Severity == InfoBarSeverity.Error && notice.Message.Contains("HTTP 400", StringComparison.Ordinal)
                        && dialog.CompletedResult is null),
                    $"{scenario} 冒充完成或丢失原有提示");
                await SaveProbeScreenAsync($"mp-receipt-{scenario}.png", PopupContaining(dialog));
            }
            else await VerifyCompletedAsync();
            await InvokeMediaCardDialogAsync(dialog, "CloseButton");
            await showing;
        }
        catch (TimeoutException error)
        {
            var panel = list.ItemsPanelRoot as ItemsStackPanel;
            var rows = Enumerable.Range(0, dialog.Records.Count).Select(index =>
                $"#{dialog.Records[index].Id} {dialog.Records[index].State} {Mark(index)?.Visibility} {Mark(index)?.Opacity}");
            throw new TimeoutException($"{scenario} 回执超时，写入 {server.Writes} 次，动画 {boards.Count} 次，"
                + $"可见区 {panel?.FirstVisibleIndex}–{panel?.LastVisibleIndex}，{count.Text}，{notice.Message}，{string.Join(", ", rows)}", error);
        }
        finally
        {
            CompositionTarget.Rendering -= Observe;
            release.TrySetResult(true);
            if (!showing.IsCompleted)
            {
                if (!list.IsEnabled) await UntilAsync(() => list.IsEnabled || showing.IsCompleted);
                if (!showing.IsCompleted) dialog.Hide();
                await showing;
            }
        }

        FrameworkElement? Row(int index) => (list.ContainerFromIndex(index) as ListViewItem)?.ContentTemplateRoot as FrameworkElement;
        FontIcon? Mark(int index) => Row(index)?.FindName("HistoryCompletedMark") as FontIcon;
        bool NoMarks() => boards.Count == 0 && Descendants(list).OfType<FontIcon>().Where(icon => icon.Name == "HistoryCompletedMark")
            .All(mark => mark.Visibility == Visibility.Collapsed && HomeMotion.CurrentBoard(mark) is null);
        string State(int index)
        {
            var state = (TextBlock)Row(index)!.FindName("HistoryState");
            Require(FrameworkElementAutomationPeer.CreatePeerForElement(state)?.GetName() == state.Text,
                "整理状态的可访问名称与画面不符");
            return state.Text;
        }
        bool InView(FrameworkElement element)
        {
            var top = element.TransformToVisual(list).TransformPoint(default).Y;
            return top < list.ActualHeight && top + element.ActualHeight > 0;
        }
        static bool Settled(FontIcon mark) => HomeMotion.CurrentBoard(mark) is null && mark.Opacity == 1
            && (mark.RenderTransform is not TranslateTransform drift || drift.Y == 0);
        void Observe(object? sender, object args)
        {
            for (var index = 0; index < dialog.Records.Count; index++)
                if (Mark(index) is { DataContext: MoviePilotHistoryRecordRow row } mark && HomeMotion.CurrentBoard(mark) is { } board
                    && boards.TryAdd(board, row.Id) && (review || scenario == "interrupt")) board.Pause();
        }
        async Task<double> SampleAsync(int milliseconds)
        {
            foreach (var board in boards.Keys) board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(milliseconds));
            await WaitForDiagnosticsFrameAsync();
            var opacity = Mark(0)!.Opacity;
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "library-motion.txt"),
                $"媒体管理完成勾号 {milliseconds}ms={opacity:0.####}\n");
            return opacity;
        }

        async Task VerifyCompletedAsync()
        {
            var completed = review ? 2 : 1;
            await UntilAsync(() => Mark(completed - 1) is { ActualWidth: > 0, Visibility: Visibility.Visible });
            Require(count.Text == $"已完成 {completed} / {server.HistoryCount} 条记录", "回执数量错误");
            var marks = Enumerable.Range(0, completed).Select(index => Mark(index)!).ToArray();
            Require(marks.All(mark => mark is { Visibility: Visibility.Visible, Glyph: "\uE73E", IsHitTestVisible: false }
                && AutomationProperties.GetAccessibilityView(mark) == AccessibilityView.Raw)
                && Enumerable.Range(0, completed).All(index => State(index) == "已完成"), "完成行标记、文字或无障碍状态不符");
            if (animated)
            {
                await UntilAsync(() => boards.Count >= completed);
                Require(boards.Values.Order().SequenceEqual(dialog.Records.Take(completed).Select(row => row.Id).Order()),
                    "完成勾号重复播放或播到了其它行");
                if (review)
                {
                    var first = await SampleAsync(15);
                    var middle = await SampleAsync(70);
                    Require(first >= 0 && first < middle && middle < 1, $"完成勾号未淡入，{first} → {middle}");
                    await SaveProbeScreenAsync("mp-receipt-middle.png", PopupContaining(dialog));
                    foreach (var board in boards.Keys) board.Resume();
                }
                else HomeMotion.ApplyPreference(false);
            }
            if (scenario == "interrupt") Require(marks.All(Settled), "途中关闭动画未立即落定");
            await UntilAsync(() => marks.All(Settled));
            await SaveProbeScreenAsync($"mp-receipt-{scenario}.png", PopupContaining(dialog));
            if (review)
            {
                Require(notice.IsOpen && notice.Severity == InfoBarSeverity.Warning && notice.Message.Contains("#1", StringComparison.Ordinal),
                    "缺回执未保留待核对提示");
                ResizeProbeClient(660, 620);
                var scroll = Descendants(list).OfType<ScrollViewer>().First();
                await UntilAsync(() => list.ActualWidth < 660 && scroll.ScrollableHeight > 0);
                await WaitForDiagnosticsFrameAsync();
                await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
                await UntilAsync(() => Mark(2) is not null && (Mark(0) is not { } top || !InView(top)));
                Require(Mark(2)!.Visibility == Visibility.Collapsed && State(2) == "待核对"
                    && Descendants(list).OfType<TextBlock>().Any(text => text.Visibility == Visibility.Visible
                        && text.Text.Contains("未取得回执", StringComparison.Ordinal) && InView(text)), "缺回执的记录误标为完成或丢失原因");
                await SaveProbeScreenAsync("mp-receipt-missing.png", PopupContaining(dialog));
                await ScrollProbeAsync(scroll, 0);
                await UntilAsync(() => Mark(0) is { Visibility: Visibility.Visible } top && InView(top));
                await WaitForDiagnosticsFrameAsync();
                Require(Settled(Mark(0)!) && State(0) == "已完成", "滚回时丢失或重播完成标记");
            }
            Require(boards.Count == (animated ? completed : 0) && server.Writes == server.HistoryCount,
                $"{scenario} 动画重复、关闭后仍播放或额外提交，动画 {boards.Count} 次，请求 {server.Writes} 次");
        }
    }
}
