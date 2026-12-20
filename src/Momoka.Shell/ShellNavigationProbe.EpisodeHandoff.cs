using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Theming;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task EpisodeHandoffAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync("episode-handoff.invalid");
        var show = Series();
        var seasons = new[] { Season("a"), Season("b") };
        var episodes = Enumerable.Range(0, 16).Select(index =>
        {
            var episode = LongEpisode(index, show.Id, seasons[index / 8]);
            episode.SeriesName = show.Name;
            episode.Overview = $"第 {index + 1} 集的独立简介。";
            episode.UserData = new();
            return episode;
        }).ToArray();
        var known = seasons.Concat(episodes).Append(show).ToDictionary(item => item.Id);
        fixture.Transport.Reply = (request, _) =>
        {
            Require(request.Method == HttpMethod.Get, "单集浏览出现写请求");
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (path.Contains("/Items/", StringComparison.Ordinal) && known.TryGetValue(path.Split('/')[^1], out var item))
                return Task.FromResult(Json(item));
            if (path.EndsWith("/Seasons", StringComparison.Ordinal)) return Task.FromResult(Json(new { Items = seasons }));
            if (path.EndsWith("/Episodes", StringComparison.Ordinal))
            {
                var id = Query(request, "SeasonId");
                var items = episodes.Where(episode => id is null || episode.SeasonId == id).ToArray();
                return Task.FromResult(Json(new { Items = items, TotalRecordCount = items.Length }));
            }
            if (path.EndsWith("/Similar", StringComparison.Ordinal)) return Task.FromResult(Items(0, 0));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        var shell = DiscoveryShell(fixture);
        var frame = shell.Pages;
        var presentation = Get<BrowsePresentation>(shell, "_browsePresentation");
        var preference = HomeMotion.PreferenceEnabled;
        var originalTheme = ThemeHost.Current;
        var readings = new List<object>();
        fixture.Actions.CaptureOpen = shell.OpenItem;
        _root.Children.Add(shell);
        try
        {
            ResizeProbeClient(1240, 940);
            HomeMotion.ApplyPreference(true);
            shell.OpenDetail(DetailRequest.For(fixture.Services, episodes[0]));
            var first = await CheckEpisodeAsync(0, "first");
            InvokeEpisode(first, 1);
            await UntilAsync(() => fixture.Actions.Opened == 1 && !ReferenceEquals(frame.Content, first));
            var second = await CheckEpisodeAsync(1, "second");
            InvokeEpisode(second, 2);
            await UntilAsync(() => fixture.Actions.Opened == 2 && !ReferenceEquals(frame.Content, second));
            HomeMotion.ApplyPreference(false);
            var back = Get<Button>(shell, "BackButton");
            Require(back.IsEnabled && back.Focus(FocusState.Keyboard), "切集后返回按钮不可用");
            new ButtonAutomationPeer(back).Invoke();
            await UntilAsync(() => frame.CanGoForward);
            ResizeProbeClient(760, 850);
            var returned = await CheckEpisodeAsync(1, "back");
            foreach (var theme in UiThemes.All)
            {
                ThemeHost.Apply(theme);
                await CheckThemeAsync(returned, theme.Id);
            }
            ThemeHost.Apply(new Momoka.Configuration.UiSettings
            {
                AppearanceMode = UiThemes.ModeLight,
                TransparencyEffects = ThemeHost.TransparencyEnabled
            });
            await CheckThemeAsync(returned, "light");
            ThemeHost.Apply(originalTheme);

            shell.OpenDetail(DetailRequest.For(fixture.Services, show));
            var series = (DetailPage)frame.Content;
            await UntilAsync(() => series.IsReady && !series.ViewModel.Busy && series.ViewModel.Episodes.Count == episodes.Length);
            ScrollLongEpisodePanel(series);
            var strip = Get<ShelfStrip>(series, "EpisodeStrip");
            var scroll = Get<ScrollView>(strip, "Scroller");
            await UntilAsync(() => scroll.ScrollableWidth > 0);
            var play = series.ViewModel.PlayTarget?.IdentityKey;
            scroll.ScrollTo(scroll.ScrollableWidth, 0, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
            await UntilAsync(() => series.ViewModel.SelectedSeason?.Id == seasons[1].Id);
            Require(series.ViewModel.PlayTarget?.IdentityKey == play && fixture.Actions.Plays == 0 && fixture.Actions.Opened == 2,
                "集带横滚改变了播放目标或打开了单集");
            await SaveRenderAsync(series, "episode-handoff-season.png");
            readings.Add(new { phase = "season", season = series.ViewModel.SelectedSeason?.Id, play, fixture.Actions.Plays });
        }
        finally
        {
            fixture.Actions.CaptureOpen = null;
            CardDetailTransition.Cancel(frame);
            presentation.Stop();
            Call(shell, "ReleaseContent");
            frame.Content = null;
            Get<DispatcherTimer>(shell, "_toast").Stop();
            _root.Children.Remove(shell);
            HomeMotion.ApplyPreference(preference);
            ThemeHost.Apply(originalTheme);
            ResizeInspect(1420, 980);
            await WritePerformanceEvidenceAsync("episode-handoff.json", readings);
        }

        static Button[] Cards(DetailPage page) => Descendants(Get<ShelfStrip>(page, "EpisodeStrip"))
            .OfType<Button>().Where(button => button.Content is PosterCard { Card: not null } && button.ActualWidth > 0).ToArray();

        async Task CheckThemeAsync(DetailPage page, string name)
        {
            await LayoutAsync(page);
            var current = Cards(page).Single(button => ((PosterCard)button.Content).Card!.IsCurrentEpisode);
            var mark = Descendants(current).OfType<Border>().Single(border => border.Name == "CurrentEpisodeBadge");
            var label = (TextBlock)mark.Child;
            var peer = new ButtonAutomationPeer(current);
            Require(peer.GetItemStatus() == label.Text && peer.GetName() == ((PosterCard)current.Content).Card!.Title
                && mark.Background is SolidColorBrush background && label.Foreground is SolidColorBrush ink
                && ink.Color != background.Color && !mark.IsHitTestVisible && mark.ActualWidth <= current.ActualWidth,
                $"{name} 的当前集标记、可访问状态或命中不正确");
            readings.Add(new { theme = name, ThemeHost.Current.IsDark, label.Text, mark.ActualWidth });
            await SaveRenderAsync(page, $"episode-handoff-{name}-render.png");
        }

        void InvokeEpisode(DetailPage page, int index)
        {
            var button = Cards(page).First(value => ((PosterCard)value.Content).Card?.Item.Id == episodes[index].Id);
            Require(button.Focus(FocusState.Keyboard), "可见集卡无法取得键盘焦点");
            new ButtonAutomationPeer(button).Invoke();
        }

        async Task<DetailPage> CheckEpisodeAsync(int index, string phase)
        {
            var page = (DetailPage)frame.Content;
            var episode = episodes[index];
            await UntilAsync(() => page.IsReady && !page.ViewModel.Busy && page.ViewModel.CurrentItem?.Id == episode.Id);
            await LayoutAsync(page);
            var title = Get<TextBlock>(page, "TitleText").Text;
            var synopsis = Get<TextBlock>(page, "Overview").Text;
            Require(title == show.Name && synopsis == episode.Overview && Descendants(page).OfType<TextBlock>()
                .Any(text => text.Text == page.ViewModel.Subline && text.Text.Contains(episode.Name, StringComparison.Ordinal)),
                $"{phase} 标题、集名与简介不一致：{title} / {page.ViewModel.Subline} / {synopsis}");
            ScrollLongEpisodePanel(page);
            await UntilAsync(() => Cards(page).Any(button => ((PosterCard)button.Content).Card?.Item.Id == episode.Id));
            await WaitForDiagnosticsFrameAsync();
            var cards = Cards(page);
            var current = cards.Single(button => ((PosterCard)button.Content).Card!.IsCurrentEpisode);
            var marker = Descendants(current).OfType<Border>().SingleOrDefault(border => border.Name == "CurrentEpisodeBadge");
            Require(((PosterCard)current.Content).Card!.Item.Id == episode.Id && marker is { ActualWidth: > 0, IsLoaded: true }
                && AutomationProperties.GetItemStatus(current) == "正在查看"
                && cards.Count(value => !string.IsNullOrEmpty(AutomationProperties.GetItemStatus(value))) == 1
                && cards.SelectMany(Descendants).OfType<Border>().Count(border => border.Name == "CurrentEpisodeBadge") == 1,
                $"{phase} 当前集标记缺失或指向旧卡");
            Require(!CardDetailTransition.Started(frame) && fixture.Actions.Plays == 0, "无图单集错误触发关联或播放");
            await UntilAsync(() => Get<Storyboard?>(presentation, "_motion") is null && frame.Opacity == 1);
            // 窄窗重排可能把集卡送到静止指针下。只收起本页的悬停预览，保留拍屏守卫和卡片命中。
            foreach (var card in Descendants(page).OfType<PosterCard>()) Call(card, "ClosePreview", true);
            await SaveProbeScreenAsync($"episode-handoff-{phase}-screen.png");
            readings.Add(new
            {
                phase,
                episode.Id,
                title,
                page.ViewModel.Subline,
                synopsis,
                status = AutomationProperties.GetItemStatus(current),
                markerWidth = marker!.ActualWidth,
                frame.Opacity,
                HomeMotion.AnimationsEnabled,
                fixture.Actions.Plays
            });
            return page;
        }
    }
}
