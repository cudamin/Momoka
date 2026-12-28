using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task SubscriptionMotionAsync()
    {
        using var server = new SubscriptionProbeServer();
        var (_, service) = SubscriptionService(server);
        using var connection = service;
        var owner = new MoviePilotHomeSubscriptions();
        var wall = new MoviePilotSubscriptionWallView();
        var english = Localization.UiText.Language == Configuration.UiLanguages.English;
        using var preference = new ProbeMotionScope();
        void SetStatus(string state, int count) => server.Items[4]["execution_status"] = new JsonObject
        {
            ["state"] = state,
            ["source"] = "manual",
            ["submitted_count"] = count,
            ["updated_at"] = DateTimeOffset.UtcNow.ToString("O")
        };

        _root.Children.Add(wall);
        try
        {
            ResizeProbeClient(960, 720);
            HomeMotion.ApplyPreference(true);
            SetStatus("searching", 0);
            owner.ViewModel.UsePageCategory(HomeLayout.MoviePilotSeries);
            owner.Attach(service, _ => { });
            wall.Attach(owner, service, _ => { });
            MoviePilotSubscriptionWallCard? card = null;
            await UntilAsync(() => (card = Descendants(wall).OfType<MoviePilotSubscriptionWallCard>()
                .SingleOrDefault(candidate => candidate.Card?.Subscription.Id == 4)) is not null);
            var mark = Get<FontIcon>(card!, "SubmittedMark");
            var label = Get<TextBlock>(card!, "CardState");
            await UntilAsync(() => card!.IsLoaded && card.ActualWidth > 0 && label.Text == (english ? "Searching" : "搜索中"));
            Require(mark.Visibility == Visibility.Collapsed, "搜索中提前显示了提交标记");

            async Task RefreshAsync(string state, int submitted, string expected)
            {
                await UntilAsync(() => !owner.ViewModel.Busy);
                SetStatus(state, submitted);
                // 状态变化会立即启动 180 ms 的标记动画，在后台读取收尾前开始取样。
                var reading = owner.ViewModel.RefreshWallListAsync(silent: true);
                if (state == "completed" && submitted > 0 && HomeMotion.AnimationsEnabled)
                    await SampleLibraryMotionAsync("订阅提交", mark, () => mark.Opacity);
                await reading;
                await UntilAsync(() => label.Text == expected);
                Require((mark.Visibility == Visibility.Visible) == (submitted > 0 && state == "completed"),
                    $"订阅状态 {expected} 与提交标记不符");
            }

            await RefreshAsync("completed", 1, english ? "Added" : "已添加下载");
            await UntilAsync(() => HomeMotion.CurrentBoard(mark) is null && mark.Opacity == 1);
            await SaveRenderAsync(wall, "micro-subscription-render.png");
            await RefreshAsync("failed", 1, english ? "Failed" : "搜索失败");
            await RefreshAsync("completed", 0, english ? "No results" : "暂无资源");
            await RefreshAsync("searching", 0, english ? "Searching" : "搜索中");
            HomeMotion.ApplyPreference(false);
            await RefreshAsync("completed", 2, english ? "Added" : "已添加下载");
            Require(HomeMotion.CurrentBoard(mark) is null && mark.Opacity == 1 && server.Writes.Count == 0,
                "关闭动画后标记未落定或订阅刷新意外写入");
        }
        finally
        {
            wall.Detach();
            owner.Release();
            _root.Children.Remove(wall);
            preference.Restore();
        }
    }
}
