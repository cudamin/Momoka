using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotMoreSourcesAsync()
    {
        var downloads = 0;
        var icon = await FixtureImageAsync(32, 32);
        var rows = new[]
        {
            Row("站点甲", 0), Row("站点乙", 0.5), Row("站点丙", 1)
        };
        var browser = new MoviePilotResourceBrowserViewModel();
        browser.SetResults(rows);
        var view = new MoviePilotResourceBrowser { Margin = new Thickness(24) };
        view.Attach(browser);
        _root.Children.Add(view);
        try
        {
            await LayoutAsync(view);
            await UntilAsync(() => Descendants(view).OfType<MoviePilotSiteIcon>().Any(site =>
                Get<Image>(site, "Icon").Source is BitmapImage { PixelWidth: > 0 }
                && Get<TextBlock>(site, "Initial").Visibility == Visibility.Collapsed));
            var more = Descendants(view).OfType<Button>().Single(button => button.Name == "MoreSources"
                && button.Visibility == Visibility.Visible);
            foreach (var state in new[] { "PointerOver", "Pressed", "Normal" })
            {
                Require(VisualStateManager.GoToState(more, state, false), "更多来源按钮缺少状态：" + state);
                await LayoutAsync(more);
            }
            ((IInvokeProvider)new ButtonAutomationPeer(more).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => view.MoreSourcesDialog is not null);
            var dialog = view.MoreSourcesDialog!;
            await LayoutAsync(dialog);
            await UntilAsync(() => Descendants(dialog).OfType<MoviePilotSiteIcon>().Count(site =>
                Get<Image>(site, "Icon").Source is BitmapImage { PixelWidth: > 0 }
                && Get<TextBlock>(site, "Initial").Visibility == Visibility.Collapsed) == 2);
            Require(Descendants(dialog).OfType<MoviePilotSiteIcon>().All(site =>
                Descendants(site).OfType<Grid>().All(grid => grid.Background is null)), "站点图标仍有额外背景");
            var close = Get<Button>(dialog, "HeaderCloseButton");
            var header = Get<Grid>(dialog, "DialogTitleRow");
            var closeOrigin = close.TransformToVisual(header).TransformPoint(new Windows.Foundation.Point());
            Require(Math.Abs(closeOrigin.X + close.ActualWidth - header.ActualWidth) < 1
                && closeOrigin.Y >= 0 && closeOrigin.Y + close.ActualHeight <= header.ActualHeight + 1,
                "关闭图标没有对齐弹窗右上角");
            Require(string.IsNullOrEmpty(dialog.CloseButtonText)
                && Descendants(dialog).OfType<FrameworkElement>().Single(element => element.Name == "CommandSpace")
                    .Visibility == Visibility.Collapsed, "底部按钮区域仍可见");
            Require(close.Focus(FocusState.Keyboard), "右上角关闭图标无法通过键盘聚焦");
            await SaveProbeScreenAsync("mp-more-sources-load-screen.png", PopupContaining(dialog));
            var labels = Descendants(Get<ListView>(dialog, "SourceList")).OfType<TextBlock>().Select(label => label.Text).ToArray();
            Require(labels.Contains(rows[1].PromotionBadge), "促销标签没有渲染：" + string.Join(" | ", labels));
            Require(dialog.Rows.Count == 2 && downloads == 0, "更多来源没有列出两站，或打开清单意外下载");
            Require(Descendants(dialog).OfType<TextBlock>().Where(label => label.ActualWidth > 0)
                .All(label => label.Foreground is SolidColorBrush), "来源行前景画笔没有解析为颜色");
            ((IInvokeProvider)new ButtonAutomationPeer(close).GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => view.MoreSourcesDialog is null);
            Require(downloads == 0, "关闭更多来源意外启动下载");

            dialog = view.OpenMoreSources(browser.Rows[0])!;
            await LayoutAsync(dialog);
            Require(dialog.ChooseSource(rows[1]), "重开后无法选择可下载来源");
            await UntilAsync(() => view.MoreSourcesDialog is null && downloads == 1);
            Require(downloads == 1, "选择来源未等弹窗关闭或重复执行下载");
        }
        finally
        {
            view.ClosePopups();
            _root.Children.Remove(view);
        }

        MoviePilotResourceRow Row(string site, double factor) => new(new MoviePilotResource
        {
            Title = "Anonymous.S01E01.1080p",
            SiteName = site,
            SiteId = site[^1] == '甲' ? 1 : site[^1] == '乙' ? 2 : 3,
            SeasonEpisode = "S01 E01",
            DownloadFactor = factor,
            Size = 2147483648,
            Seeders = 12,
            TorrentInfo = JsonSerializer.SerializeToElement(new { title = "anonymous fixture" })
        }, _ =>
        {
            downloads++;
            return Task.CompletedTask;
        }, fetchSiteIcon: (_, token) =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(icon);
        });
    }
}
