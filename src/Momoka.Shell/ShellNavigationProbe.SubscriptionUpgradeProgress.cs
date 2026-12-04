using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotSubscriptionUpgradeProgressAsync()
    {
        using var server = new SubscriptionProbeServer();
        var (_, service) = SubscriptionService(server);
        using var connection = service;
        server.Items[4]["best_version"] = 1;
        server.Items[4]["completed_episode"] = 1;
        server.Items[4]["lack_episode"] = 2;
        var owner = new MoviePilotHomeSubscriptions();
        var view = new MoviePilotSubscriptionWallView();
        _root.Children.Add(view);
        try
        {
            ResizeInspect(760, 900);
            owner.ViewModel.UsePageCategory(HomeLayout.MoviePilotSeries);
            owner.Attach(service, _ => { });
            view.Attach(owner, service, _ => { });
            await UntilAsync(() => view.ViewModel.Wall.Count == 2);
            MoviePilotSubscriptionWallCard? card = null;
            await UntilAsync(() => (card = Descendants(view).OfType<MoviePilotSubscriptionWallCard>()
                .SingleOrDefault(item => item.Card?.Subscription.Id == 4)) is not null);
            var download = Get<TextBlock>(card!, "WallDownloadProgressText");
            var upgrade = Get<TextBlock>(card!, "WallUpgradeProgressText");
            var progress = Get<StackPanel>(card!, "WallUpgradeProgress");
            Require(progress.Visibility == Visibility.Visible && download.Text.Contains("2 / 4", StringComparison.Ordinal)
                && upgrade.Text.Contains("1 / 4", StringComparison.Ordinal), "洗版订阅未区分已下载和已洗版集数");
            await SaveProbeScreenAsync("mp-subscription-upgrade-progress-screen.png");

            server.Items[4].Remove("completed_episode");
            // Trigger the wall's existing refresh control, so both labels exercise the production refresh/binding path.
            InvokeSubscriptionButton(Get<Button>(view, "WallRefresh"));
            await UntilAsync(() => !upgrade.Text.Contains("1 / 4", StringComparison.Ordinal));
            Require(progress.Visibility == Visibility.Visible && download.Text.Contains("2 / 4", StringComparison.Ordinal),
                "洗版完成数缺失被推测成下载数或清掉已知下载进度");

            server.Items[4]["best_version"] = 0;
            InvokeSubscriptionButton(Get<Button>(view, "WallRefresh"));
            await UntilAsync(() => progress.Visibility == Visibility.Collapsed);
            Require(Get<TextBlock>(card!, "CardProgress").Text.Contains("2 / 4", StringComparison.Ordinal),
                "退出洗版后没有恢复普通下载集数");
        }
        finally
        {
            view.Detach();
            owner.Release();
            _root.Children.Remove(view);
            ResizeInspect(1420, 980);
        }
    }
}
