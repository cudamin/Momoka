using System.Collections.ObjectModel;
using System.Text.Json;
using System.ComponentModel;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;

namespace DanmakuReview;

internal static class Program
{
    private static async Task<int> Main()
    {
        var sendProbeFailures = await SendProbeTests.RunAsync();
        PrivacyTests.Register();
        Momoka.Tests.TestHarness.Test("TMDB 面板搜索：意外失败有提示且按钮恢复，不逸出UI事件", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.StartSearch();
            endpoint.FailSearch(new IOException("anonymous private response"));
            context.Drain();
            Momoka.Tests.Assert.True(panel.SearchEnabled);
            Momoka.Tests.Assert.Contains("搜索弹幕失败", panel.Message);
            Momoka.Tests.Assert.DoesNotContain("private response", panel.Message);
        });
        Momoka.Tests.TestHarness.Test("TMDB 面板搜索：取消不显示失败并恢复按钮", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.StartSearch();
            endpoint.FailSearch(new OperationCanceledException());
            context.Drain();
            Momoka.Tests.Assert.True(panel.SearchEnabled);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.MessageVisibility);
        });
        Momoka.Tests.TestHarness.Test("TMDB 面板搜索：迟到异常不覆盖已切换的匹配方式", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.SeedForTest();
            panel.StartSearch();
            panel.SelectMatchMode(byTmdb: true);
            endpoint.FailSearch(new IOException("anonymous late failure"));
            context.Drain();
            Momoka.Tests.Assert.True(panel.SearchEnabled);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.MessageVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.TmdbVisibility);
        });
        Momoka.Tests.TestHarness.Test("TMDB 手动输入：官方来源把编号和条目类型传给宿主", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint { DanmakuSearchIsMovie = true };
            var panel = new Panel(endpoint);
            panel.SeedForTest();
            panel.SelectMatchMode(byTmdb: true);
            panel.SetTmdbFields(" 123456 ");
            panel.StartSearch();
            var request = endpoint.Requests.Single();
            Momoka.Tests.Assert.Equal(DanmakuSource.DandanPlay, request.Source);
            Momoka.Tests.Assert.Equal(new DandanPlayTmdbId(123456, true), request.Tmdb!.Value);
            Momoka.Tests.Assert.Null(request.Episode);
            endpoint.CompleteSearch(new(230001, "anonymous", "episode 1"));
            context.Drain();
        });
        Momoka.Tests.TestHarness.Test("TMDB 手动输入：剧集条目取剧集类型并照发集数", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint { DanmakuSearchIsMovie = false };
            var panel = new Panel(endpoint);
            panel.SeedForTest();
            panel.SelectMatchMode(byTmdb: true);
            panel.SetTmdbFields("123456");
            panel.SetEpisode(" 7 ");
            panel.StartSearch();
            var request = endpoint.Requests.Single();
            Momoka.Tests.Assert.Equal(new DandanPlayTmdbId(123456, false), request.Tmdb!.Value);
            Momoka.Tests.Assert.Equal("7", request.Episode);
            endpoint.CompleteSearch(new(230001, "anonymous", "episode 7"));
            context.Drain();
        });
        Momoka.Tests.TestHarness.Test("TMDB 手动输入：片名模式忽略已有编号", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.SeedForTest();
            panel.SetTmdbFields("123456");
            panel.SelectMatchMode(byTmdb: false);
            panel.StartSearch();
            Momoka.Tests.Assert.Null(endpoint.Requests.Single().Tmdb);
            endpoint.CompleteSearch(new(230001, "anonymous", "episode 1"));
            context.Drain();
        });
        foreach (var invalid in new[] { "", "0", "-1", "+12", "12.5", "１２３", "2147483648", "wrong" })
            Momoka.Tests.TestHarness.Test("TMDB 手动输入：非法编号不发请求 " + invalid, () =>
            {
                var endpoint = new PanelEndpoint();
                var panel = new Panel(endpoint);
                panel.SeedForTest();
                panel.SetTmdbFields(invalid);
                panel.SelectMatchMode(byTmdb: true);
                panel.StartSearch();
                Momoka.Tests.Assert.Equal(0, endpoint.Searches);
                Momoka.Tests.Assert.Contains("TMDB ID", panel.Message);
            });
        Momoka.Tests.TestHarness.Test("TMDB 手动输入：显式匹配方式显隐并保留两个草稿", () =>
        {
            var panel = new Panel(new PanelEndpoint());
            panel.SeedForTest();
            panel.SetTmdbFields("123456");
            panel.SelectMatchMode(byTmdb: true);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.TitleVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.TmdbVisibility);
            panel.SelectMatchMode(byTmdb: false);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.TitleVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.TmdbVisibility);
            Momoka.Tests.Assert.Equal("123456", panel.TmdbText);
            Momoka.Tests.Assert.Equal("anonymous title", panel.TitleText);
        });
        Momoka.Tests.TestHarness.Test("电影按条目类型隐藏集数，剧集保留集数", () =>
        {
            var movie = new PanelEndpoint { DanmakuSearchIsMovie = true };
            var moviePanel = new Panel(movie);
            moviePanel.SeedForTest();
            moviePanel.SelectMatchMode(byTmdb: true);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, moviePanel.EpisodeVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, moviePanel.CustomEpisodeVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, moviePanel.SeasonVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Visible, moviePanel.DateVisibility);
            moviePanel.SelectMatchMode(byTmdb: false);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, moviePanel.EpisodeVisibility);
            var series = new PanelEndpoint { DanmakuSearchIsMovie = false };
            var seriesPanel = new Panel(series);
            seriesPanel.SeedForTest();
            seriesPanel.SelectMatchMode(byTmdb: true);
            Momoka.Tests.Assert.Equal(Visibility.Visible, seriesPanel.EpisodeVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Visible, seriesPanel.SeasonVisibility);
        });
        Momoka.Tests.TestHarness.Test("电影隐藏的集数草稿不参与请求", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint { DanmakuSearchIsMovie = true };
            var panel = new Panel(endpoint);
            panel.SeedForTest();
            panel.SelectMatchMode(byTmdb: false);
            panel.SetEpisode("3");
            panel.StartSearch();
            var request = endpoint.Requests.Single();
            Momoka.Tests.Assert.Null(request.Episode);
            Momoka.Tests.Assert.Null(request.Tmdb);
            endpoint.CompleteSearch(new(230001, "anonymous", "movie"));
            context.Drain();
        });
        Momoka.Tests.TestHarness.Test("合并模式：两个来源各一颗按钮、各一栏结果、分开搜索", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint
            {
                DanmakuSearchIsMovie = true,
                Sources = [new("弹弹play", DanmakuSource.DandanPlay), new("danmu_api", DanmakuSource.DanmuApi)]
            };
            var panel = new Panel(endpoint);
            panel.SeedForTest();
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.SearchHeadingVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.SingleSourceVisibility);
            Momoka.Tests.Assert.Equal("", panel.SingleSourceText);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.SearchTabsVisibility);
            Momoka.Tests.Assert.Equal("搜索弹弹play", panel.SearchLabel);
            Momoka.Tests.Assert.Equal("搜索danmu_api", panel.CustomSearchLabel);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.SearchButtonVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.CustomSearchButtonVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.DandanSectionVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.CustomSectionVisibility);
            panel.StartCustomSearch();
            Momoka.Tests.Assert.Equal(0, endpoint.Searches);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.DandanResultsVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.CustomResultsVisibility);
            panel.SelectMatchMode(byTmdb: true);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.TitleVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.CustomTitleVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.TmdbVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.EpisodeVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.CustomEpisodeVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.SeasonDateVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.SeasonVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.DateVisibility);
            panel.SetTmdbFields("123456");
            panel.SetSearchFields("2", "2024");
            panel.StartSearch();
            var official = endpoint.Requests.Single();
            Momoka.Tests.Assert.Equal(DanmakuSource.DandanPlay, official.Source);
            Momoka.Tests.Assert.Equal(new DandanPlayTmdbId(123456, true), official.Tmdb!.Value);
            Momoka.Tests.Assert.Null(official.Season);
            Momoka.Tests.Assert.Null(official.AirDate);
            endpoint.CompleteSearch(new(11, "dandan hit", "episode 1"));
            context.Drain();
            Momoka.Tests.Assert.Equal(1, panel.Count);
            Momoka.Tests.Assert.Equal(0, panel.CustomCount);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.DandanResultsVisibility);
            Momoka.Tests.Assert.Equal(DanmakuSource.DandanPlay, panel.Hits[0].Source);
            panel.LoadFirst();
            Momoka.Tests.Assert.Equal(DanmakuSource.DandanPlay, endpoint.LoadSource!.Value);
            Momoka.Tests.Assert.Equal(11L, endpoint.LoadedId!.Value);

            panel.SwitchLibrary(custom: true);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.DandanSectionVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.CustomSectionVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.SeasonDateVisibility);
            panel.LoadFirst();
            Momoka.Tests.Assert.Equal(1, endpoint.Loads);
            panel.StartCustomSearch();
            var custom = endpoint.Requests.Single();
            Momoka.Tests.Assert.Equal(DanmakuSource.DanmuApi, custom.Source);
            Momoka.Tests.Assert.Null(custom.Tmdb);
            // 电影没有季：即使季框里还留着草稿，也不能把隐藏的季号发出去。
            Momoka.Tests.Assert.Null(custom.Season);
            Momoka.Tests.Assert.Equal(new DanmakuAirDate(2024), custom.AirDate!.Value);
            endpoint.CompleteSearch(new(22, "custom hit", "episode 2"));
            context.Drain();
            Momoka.Tests.Assert.Equal(1, panel.CustomCount);
            Momoka.Tests.Assert.Equal(1, panel.Count);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.CustomResultsVisibility);
            Momoka.Tests.Assert.Equal(DanmakuSource.DanmuApi, panel.CustomHits[0].Source);
            panel.LoadCustomFirst();
            Momoka.Tests.Assert.Equal(DanmakuSource.DanmuApi, endpoint.LoadSource!.Value);
            Momoka.Tests.Assert.Equal(22L, endpoint.LoadedId!.Value);
        });
        Momoka.Tests.TestHarness.Test("单来源模式只显示这一来源的标题、按钮和结果栏", () =>
        {
            foreach (var (source, label) in new[] { (DanmakuSource.DandanPlay, "弹弹play"), (DanmakuSource.DanmuApi, "danmu_api") })
            {
                var panel = new Panel(new PanelEndpoint { Sources = [new(label, source)] });
                panel.SeedForTest();
                Momoka.Tests.Assert.Equal(source, panel.SearchSources.Single());
                Momoka.Tests.Assert.Equal(Visibility.Visible, panel.SearchHeadingVisibility);
                Momoka.Tests.Assert.Equal(Visibility.Visible, panel.SingleSourceVisibility);
                Momoka.Tests.Assert.Equal(label, panel.SingleSourceText);
                Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.SearchTabsVisibility);
                var official = source == DanmakuSource.DandanPlay;
                Momoka.Tests.Assert.Equal(official ? "搜索弹弹play" : "搜索danmu_api", official ? panel.SearchLabel : panel.CustomSearchLabel);
                Momoka.Tests.Assert.Equal(official ? Visibility.Visible : Visibility.Collapsed, panel.SearchButtonVisibility);
                Momoka.Tests.Assert.Equal(official ? Visibility.Collapsed : Visibility.Visible, panel.CustomSearchButtonVisibility);
            }
        });
        Momoka.Tests.TestHarness.Test("无可用来源时隐藏搜索标题和两个搜索分区", () =>
        {
            var panel = new Panel(new PanelEndpoint { Sources = [] });
            panel.SeedForTest();
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.SearchHeadingVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.SingleSourceVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.DandanSectionVisibility);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.CustomSectionVisibility);
        });
        Momoka.Tests.TestHarness.Test("R14-004 current panel refreshes sources after connection changes", () =>
        {
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.SeedForTest();
            endpoint.Sources = [new("danmu_api", DanmakuSource.DanmuApi)];
            endpoint.DanmakuConnectionVersion++;
            panel.ConnectionChanged();
            Momoka.Tests.Assert.Equal(DanmakuSource.DanmuApi, panel.SearchSources.Single());
            Momoka.Tests.Assert.Equal("danmu_api", panel.SingleSourceText);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.SearchButtonVisibility);
            Momoka.Tests.Assert.Equal("搜索danmu_api", panel.CustomSearchLabel);
        });
        Momoka.Tests.TestHarness.Test("R14-007 danmu_api 手动搜索把季与首播日期送到宿主", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint { Sources = [new("danmu_api", DanmakuSource.DanmuApi)] };
            var panel = new Panel(endpoint);
            panel.SeedForTest();
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.SeasonDateVisibility);
            panel.SetSearchFields("2", "2024-04-07");
            panel.StartCustomSearch();
            Momoka.Tests.Assert.Equal(2, endpoint.LastSeason);
            Momoka.Tests.Assert.Equal(new DanmakuAirDate(2024, 4, 7), endpoint.LastAirDate!.Value);
            endpoint.CompleteSearch(new DandanPlayEpisode(230001, "anonymous", "episode 1", Season: 2, AirDate: "2024-04-07"));
            context.Drain();
            Momoka.Tests.Assert.Equal(1, panel.CustomCount);
        });
        Momoka.Tests.TestHarness.Test("R14-007 首播日期非法时不发请求", () =>
        {
            var endpoint = new PanelEndpoint { Sources = [new("danmu_api", DanmakuSource.DanmuApi)] };
            var panel = new Panel(endpoint);
            panel.SeedForTest();
            foreach (var invalid in new[] { "2024-13-01", "2024-02-30", "1700", "abc", "2024-04" })
            {
                panel.SetSearchFields("2", invalid);
                panel.StartCustomSearch();
                Momoka.Tests.Assert.Equal(0, endpoint.Searches);
                Momoka.Tests.Assert.Contains("首播日期", panel.Message);
            }
        });
        Momoka.Tests.TestHarness.Test("R14-007 季与首播日期只在包含自部署来源时显示", () =>
        {
            var official = new Panel(new PanelEndpoint());
            official.SeedForTest();
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, official.SeasonDateVisibility);
            var custom = new Panel(new PanelEndpoint { Sources = [new("danmu_api", DanmakuSource.DanmuApi)] });
            custom.SeedForTest();
            Momoka.Tests.Assert.Equal(Visibility.Visible, custom.SeasonDateVisibility);
            var both = new Panel(new PanelEndpoint
            {
                Sources = [new("弹弹play", DanmakuSource.DandanPlay), new("danmu_api", DanmakuSource.DanmuApi)]
            });
            both.SeedForTest();
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, both.SeasonDateVisibility);
            both.SwitchLibrary(custom: true);
            Momoka.Tests.Assert.Equal(Visibility.Visible, both.SeasonDateVisibility);
        });
        foreach (var valid in new[] { false, true })
            Momoka.Tests.TestHarness.Test("R14-006 missing custom endpoint hides dependent settings " + valid, () =>
            {
                var settings = Settings();
                settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                settings.Danmaku.DanmuApiBaseUrl = valid ? "https://source.invalid/" : "";
                var labels = new SettingsRows(settings).Labels();
                Momoka.Tests.Assert.True(labels.Contains("启用弹幕") && labels.Contains("弹幕来源") && labels.Contains("danmu_api 地址"));
                Momoka.Tests.Assert.Equal(valid, labels.Contains("自动匹配弹幕"));
                Momoka.Tests.Assert.Equal(valid, labels.Contains("弹幕字体"));
            });
        Momoka.Tests.TestHarness.Test("R-003 旧令牌可以清除，保存失败时来源仍不可用", () =>
        {
            var settings = Settings();
            settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            settings.Danmaku.ProtectedDanmuApiToken = "anonymous-saved-value";
            var rows = new SettingsRows(settings) { CanSave = false };
            var clear = rows.ClearTokenRow();
            Momoka.Tests.Assert.True(rows.Labels().Contains("danmu_api 地址"));
            Momoka.Tests.Assert.False(rows.Labels().Contains("自动匹配弹幕"));
            clear.Run();
            Momoka.Tests.Assert.Equal("anonymous-saved-value", settings.Danmaku.ProtectedDanmuApiToken);
            Momoka.Tests.Assert.Equal(0, rows.Refreshes);
            Momoka.Tests.Assert.True(rows.Labels().Contains("danmu_api 旧令牌"));

            rows.CanSave = true;
            clear.Run();
            Momoka.Tests.Assert.Equal("", settings.Danmaku.ProtectedDanmuApiToken);
            Momoka.Tests.Assert.Equal(1, rows.Refreshes);
            Momoka.Tests.Assert.False(rows.Labels().Contains("danmu_api 旧令牌"));
            Momoka.Tests.Assert.True(rows.Labels().Contains("自动匹配弹幕"));
        });
        Momoka.Tests.TestHarness.Test("R14-005 closing an old panel does not cancel resident replacement search", () =>
        {
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.Close();
            Momoka.Tests.Assert.Equal(0, endpoint.Cancellations);
        });
        Momoka.Tests.TestHarness.Test("R14-005 close cancels only its own pending search token", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.StartSearch();
            panel.Close();
            Momoka.Tests.Assert.True(endpoint.SearchToken.IsCancellationRequested);
            Momoka.Tests.Assert.Equal(0, endpoint.Cancellations);
            endpoint.CompleteSearch(new(10001, "late", "one"));
            context.Drain();
            Momoka.Tests.Assert.Equal(0, panel.Count);
        });
        Momoka.Tests.TestHarness.Test("R14-003 service off/on keeps current draft while revoking send context", () =>
        {
            var settings = Settings();
            settings.Danmaku.AutoMatch = false;
            var host = new Host(settings);
            host.Seed(new(10001, "anonymous", "one"));
            host.DanmakuDraft = "draft";
            var original = host.InputContext;
            settings.Danmaku.Enabled = false;
            host.Change();
            Momoka.Tests.Assert.Equal("draft", host.DanmakuDraft);
            Momoka.Tests.Assert.True(original != host.InputContext);
            settings.Danmaku.Enabled = true;
            host.Change();
            Momoka.Tests.Assert.Equal("draft", host.DanmakuDraft);
            host.ResetForNewVideo();
            Momoka.Tests.Assert.Equal("", host.DanmakuDraft);
        });
        foreach (var switched in new[] { false, true })
            Momoka.Tests.TestHarness.Test($"danmaku source late search switched={switched}", () =>
            {
                using var context = new QueueContext();
                SynchronizationContext.SetSynchronizationContext(context);
                var endpoint = new PanelEndpoint();
                var panel = new Panel(endpoint);
                panel.SeedForTest();
                panel.StartSearch();
                if (switched)
                {
                    endpoint.Sources = [new("danmu_api", DanmakuSource.DanmuApi)];
                    endpoint.DanmakuConnectionVersion++;
                    panel.ConnectionChanged();
                }
                endpoint.CompleteSearch(new DandanPlayEpisode(230001, "anonymous late result", "episode 1"));
                context.Drain();
                Momoka.Tests.Assert.Equal(switched ? 0 : 1, panel.Count);
                Momoka.Tests.Assert.True(panel.SearchEnabled);
                if (!switched)
                {
                    panel.LoadFirst();
                    Momoka.Tests.Assert.Equal(DanmakuSource.DandanPlay, endpoint.LoadSource!.Value);
                    Momoka.Tests.Assert.Equal(230001L, endpoint.LoadedId!.Value);
                }
            });
        Momoka.Tests.TestHarness.Test("danmaku rejects stale displayed instance result", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.StartSearch();
            endpoint.CompleteSearch(new DandanPlayEpisode(230001, "old instance", "episode 1"));
            context.Drain();
            endpoint.DanmakuConnectionVersion++;
            panel.LoadFirst();
            Momoka.Tests.Assert.Null(endpoint.LoadSource);
        });
        Momoka.Tests.TestHarness.Test("danmaku rejects in-flight changed instance response", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.StartSearch();
            endpoint.DanmakuConnectionVersion++;
            endpoint.CompleteSearch(new DandanPlayEpisode(230001, "old instance", "episode 1"));
            context.Drain();
            Momoka.Tests.Assert.Equal(0, panel.Count);
            Momoka.Tests.Assert.True(panel.SearchEnabled);
        });
        foreach (var change in new[] { "related", "address", "token" })
            foreach (var dandan in new[] { false, true })
                Momoka.Tests.TestHarness.Test($"danmaku reload identity {change} dandan={dandan}", () =>
                {
                    var settings = Settings();
                    settings.Danmaku.Source = dandan ? DanmakuSourceMode.Both : DanmakuSourceMode.DanmuApi;
                    var host = new Host(settings);
                    host.Seed(new DandanPlayEpisode(10002, "anonymous A result", "episode 1"));
                    if (dandan) host.SeedDandan(new DandanPlayEpisode(20001, "dandan result", "episode 1"));
                    if (change == "address") settings.Danmaku.DanmuApiBaseUrl = "https://source-b.invalid/";
                    else if (change == "token") settings.Danmaku.ProtectedDanmuApiToken = "different anonymous token";
                    else settings.Danmaku.WithRelated = !settings.Danmaku.WithRelated;
                    host.Change();
                    Momoka.Tests.Assert.Equal(change == "related", host.LoadSelections.Any(x => x.Source == DanmakuSource.DanmuApi));
                    Momoka.Tests.Assert.Equal(dandan, host.LoadSelections.Any(x => x.Source == DanmakuSource.DandanPlay));
                    Momoka.Tests.Assert.Equal(change == "address" && !dandan ? 1 : 0, host.AutoMatches);
                    Momoka.Tests.Assert.Equal((0, 0, "", ""), host.ResetSnapshot);
                });
        foreach (var original in new[] { DanmakuSourceMode.DandanPlay, DanmakuSourceMode.DanmuApi })
            foreach (var autoMatch in new[] { false, true })
                Momoka.Tests.TestHarness.Test($"DM-002 扩充来源保留原选择 original={original} auto={autoMatch}", () =>
                {
                    var settings = Settings();
                    settings.Danmaku.Source = original;
                    settings.Danmaku.AutoMatch = autoMatch;
                    var host = new Host(settings);
                    var custom = new DandanPlayEpisode(10002, "manual custom selection", "one");
                    var official = new DandanPlayEpisode(20001, "manual official selection", "one");
                    host.Seed(custom);
                    host.SeedDandan(official);
                    settings.Danmaku.Source = DanmakuSourceMode.Both;
                    host.Change();
                    var expected = original == DanmakuSourceMode.DandanPlay
                        ? (DanmakuSource.DandanPlay, official) : (DanmakuSource.DanmuApi, custom);
                    Momoka.Tests.Assert.Equal(autoMatch ? 1 : 0, host.AutoMatches);
                    var selections = autoMatch ? host.KeptSelections : host.LoadSelections;
                    Momoka.Tests.Assert.Equal(1, selections.Count);
                    Momoka.Tests.Assert.Equal(expected, selections[0]);
                });
        Momoka.Tests.TestHarness.Test("DM-002 缩减来源只重载保留选择，不再自动匹配", () =>
        {
            var settings = Settings();
            var host = new Host(settings);
            host.Seed(new(10002, "custom", "one"));
            var official = new DandanPlayEpisode(20001, "official", "one");
            host.SeedDandan(official);
            settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            host.Change();
            Momoka.Tests.Assert.Equal(0, host.AutoMatches);
            Momoka.Tests.Assert.Equal(1, host.LoadSelections.Count);
            Momoka.Tests.Assert.Equal((DanmakuSource.DandanPlay, official), host.LoadSelections[0]);
        });
        foreach (var pipeline in new[] { VideoPipelineKind.Integrated, VideoPipelineKind.Standalone })
            foreach (var source in new[] { DanmakuSourceMode.DandanPlay, DanmakuSourceMode.DanmuApi, DanmakuSourceMode.Both })
                Momoka.Tests.TestHarness.Test($"danmaku input preference {pipeline} {source}", () =>
                {
                    var settings = Settings();
                    settings.Danmaku.Source = source;
                    settings.Mpv.Pipeline = pipeline;
                    settings.Danmaku.ShowInput = true;
                    Momoka.Tests.Assert.Equal(DanmakuSourceRules.CanSend(source), new SettingsRows(settings).Labels().Contains("显示弹幕输入栏"));
                    settings.Danmaku.Show = false;
                    Momoka.Tests.Assert.False(new SettingsRows(settings).Labels().Contains("显示弹幕输入栏"));
                    settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                    settings.Danmaku.Show = true;
                    Momoka.Tests.Assert.True(new SettingsRows(settings).Labels().Contains("显示弹幕输入栏"));
                    Momoka.Tests.Assert.True(settings.Danmaku.ShowInput);
                });
        Momoka.Tests.TestHarness.Test("review settings probe registration and restoration contract", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            Momoka.Tests.Assert.NotNull(root);
            var probe = File.ReadAllText(Path.Combine(root!.FullName, "src/Momoka.Shell/ShellNavigationProbe.ReviewSettings.cs"));
            var runner = File.ReadAllText(Path.Combine(root.FullName, "src/Momoka.Shell/ShellNavigationProbe.cs"));
            foreach (var width in new[] { 760, 1100 })
                Momoka.Tests.Assert.Contains($"ReviewSettingsAvailabilityAsync({width}), 60, section: ShellProbeSections.Settings", runner);
            foreach (var contract in new[] { "CreateMotionSettingsPage", "BeginSettingsFixtureVisit", "SelectRow", "AssertRow", "FrameInterpolationMode.Smooth",
                "FrameInterpolationMode.Off", "DanmakuSourceMode.DanmuApi", "DanmakuSourceMode.DandanPlay", "settings.Video.VideoSync == \"audio\"",
                "settings.Danmaku.ShowInput", "new RejectNetwork()", "SaveProbeScreenAsync", "MountProbePage(page, restoreWindow: true)" })
                Momoka.Tests.Assert.Contains(contract, probe);
            Momoka.Tests.Assert.Contains("private void RemoveProbePage<T>", runner);
            Momoka.Tests.Assert.Contains("page.Release();", runner);
            Momoka.Tests.Assert.DoesNotContain("PlayAsync(", probe);
        });
        return Momoka.Tests.TestHarness.Run() == 0 && sendProbeFailures == 0 ? 0 : 1;
    }

    private static AppSettings Settings()
    {
        var settings = new AppSettings();
        settings.Danmaku.Enabled = true;
        settings.Danmaku.AutoMatch = true;
        settings.Danmaku.DanmuApiBaseUrl = "https://source-a.invalid/";
        return settings;
    }
}

internal sealed class QueueContext : SynchronizationContext, IDisposable
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();
    public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));
    internal void Drain() { while (_queue.TryDequeue(out var work)) work.Callback(work.State); }
    public void Dispose() => SynchronizationContext.SetSynchronizationContext(null);
}

internal enum Visibility { Visible, Collapsed }
internal sealed class RoutedEventArgs : EventArgs;
internal sealed class SelectionChangedEventArgs : EventArgs;
internal sealed class SelectorBarSelectionChangedEventArgs : EventArgs;
internal sealed class SelectorBar : Control;
internal static class UiText
{
    internal static string Translate(string text) => text;
}
internal sealed class Button : Control;
internal sealed class ListView : Control;
internal sealed class TextBlock : Control;
internal sealed class TextBox : Control;
internal sealed class ComboBox : Control;
internal sealed class Grid : Control;
internal sealed class BringIntoViewOptions
{
    public bool AnimationDesired { get; set; }
}

internal class Control
{
    public bool IsEnabled { get; set; } = true;
    public void StartBringIntoView() { }
    // 2026-12-08：面板在结果到达后按无动画选项滚到首项，夹具保留同名重载。
    public void StartBringIntoView(BringIntoViewOptions options) { }
    public void UpdateLayout() { }
    public Visibility Visibility { get; set; }
    public string Text { get; set; } = "anonymous title";
    public object? Content { get; set; }
    public object? SelectedItem { get; set; }
    public object? ItemsSource { get; set; }
    public string? DisplayMemberPath { get; set; }
    public int SelectedIndex { get; set; }
}

internal sealed record DanmakuSearchHit(DandanPlayEpisode Episode, DanmakuSource Source, string SourceLabel);
internal sealed record DanmakuSourceSearch(DanmakuSource Source, DandanPlaySearchResult Result);

internal sealed class PanelEndpoint
{
    internal bool DanmakuShown => true;
    internal bool DanmakuAvailable => true;
    internal bool DanmakuSearchIsMovie { get; set; }
    internal string EntryAirDate { get; set; } = "";
    internal Task<string> DanmakuEntryAirDateAsync() => Task.FromResult(EntryAirDate);
    internal IReadOnlyList<DanmakuSourceOption> Sources { get; set; } = [new("弹弹play", DanmakuSource.DandanPlay)];
    internal IReadOnlyList<DanmakuSourceOption> DanmakuSearchSources() => Sources;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    internal int DanmakuConnectionVersion { get; set; }
    internal int DanmakuCandidatesVersion { get; set; }
    internal int Cancellations { get; private set; }
    internal CancellationToken SearchToken { get; private set; }
    internal int Searches { get; private set; }
    internal int Loads { get; private set; }
    internal List<(DanmakuSource Source, string? Title, string? Episode, int? Season, DanmakuAirDate? AirDate, DandanPlayTmdbId? Tmdb)> Requests { get; } = [];
    internal int? LastSeason => Requests.Count > 0 ? Requests[^1].Season : null;
    internal DanmakuAirDate? LastAirDate => Requests.Count > 0 ? Requests[^1].AirDate : null;
    internal DanmakuSource? LoadSource { get; private set; }
    internal long? LoadedId { get; private set; }
    private TaskCompletionSource<IReadOnlyList<DanmakuSourceSearch>> _pending = new();
    internal Task<IReadOnlyList<DanmakuSourceSearch>> SearchDanmakuSourcesAsync(string title, string? episode,
        int? season, DanmakuAirDate? airDate, DandanPlayTmdbId? tmdb, IReadOnlyList<DanmakuSource>? only = null,
        CancellationToken cancellationToken = default)
    {
        if (_pending.Task.IsCompleted) _pending = new();
        Requests.Clear();
        foreach (var source in only ?? [.. Sources.Select(option => option.Source)])
        {
            var official = source == DanmakuSource.DandanPlay;
            Requests.Add((source, title, episode, official ? null : season, official ? null : airDate, official ? tmdb : null));
        }
        SearchToken = cancellationToken;
        Searches++;
        return _pending.Task;
    }
    internal void CompleteSearch(DandanPlayEpisode episode) =>
        _pending.SetResult([.. Requests.Select(request => new DanmakuSourceSearch(request.Source, new([episode], false)))]);
    internal void CompleteBatch(params (DanmakuSource Source, DandanPlayEpisode Episode)[] rows) =>
        _pending.SetResult([.. rows.Select(row => new DanmakuSourceSearch(row.Source, new([row.Episode], false)))]);
    internal Task LoadDanmakuAsync(DandanPlayEpisode episode, DanmakuSource source)
    { Loads++; LoadSource = source; LoadedId = episode.EpisodeId; return Task.CompletedTask; }
    internal void FailSearch(Exception error) => _pending.SetException(error);
    internal void CancelDanmakuSearch() => Cancellations++;
}

internal sealed partial class Panel(PanelEndpoint endpoint)
{
    private readonly PanelEndpoint? _viewModel = endpoint;
    private readonly ObservableCollection<DanmakuSearchHit> _dandanResults = [];
    private readonly ObservableCollection<DanmakuSearchHit> _customResults = [];
    private SearchPane? _dandanPaneInstance, _customPaneInstance;
    private SearchPane _dandanPane => _dandanPaneInstance ??= new(DanmakuSource.DandanPlay, _dandanResults,
        Results, SearchButton, TitleBox, EpisodeBox, MatchModeBox, TmdbIdBox, TmdbRow, null, null);
    private SearchPane _customPane => _customPaneInstance ??= new(DanmakuSource.DanmuApi, _customResults,
        CustomResults, CustomSearchButton, CustomTitleBox, CustomEpisodeBox, null, null, null, SeasonBox,
        new DateFields(DateYearBox, DateMonthBox, DateDayBox));
    private bool _closed = false;
    private bool _selectionSync = false;
    private IReadOnlyList<DanmakuSource> _searchSources = [];
    private void Seed() { }
    private void SeedSourceModes() { }
    private void SeedCandidates() { }
    internal void SeedForTest() => SeedSources(_viewModel!);
    internal void ConnectionChanged() => OnPlayerChanged(_viewModel, new(nameof(PanelEndpoint.DanmakuConnectionVersion)));
    internal IReadOnlyList<DanmakuSource> SearchSources => _searchSources;
    private readonly Button SearchButton = new() { Content = "搜索弹弹play" },
        CustomSearchButton = new() { Content = "搜索danmu_api" }, LoadButton = new();
    private readonly ListView Results = new() { Visibility = Visibility.Collapsed },
        CustomResults = new() { Visibility = Visibility.Collapsed };
    private readonly TextBox TitleBox = new(), EpisodeBox = new() { Text = "" },
        CustomTitleBox = new(), CustomEpisodeBox = new() { Text = "" },
        SeasonBox = new() { Text = "" }, DateYearBox = new() { Text = "" },
        DateMonthBox = new() { Text = "" }, DateDayBox = new() { Text = "" },
        TmdbIdBox = new() { Text = "" };
    private readonly ComboBox MatchModeBox = new();
    private readonly Button AutoFillDateButton = new() { Content = "自动填充" };
    private readonly TextBlock DateHint = new() { Visibility = Visibility.Collapsed };
    private readonly Grid SeasonDateRow = new(), TmdbRow = new();
    private readonly SelectorBar SearchTabs = new();
    private readonly Control SessionMessage = new(), SearchHeadingRow = new(), SingleLibrary = new(), Matching = new(),
        DandanSearchSection = new(), CustomSearchSection = new();
    private readonly TextBlock SingleSourceLabel = new() { Text = "", Visibility = Visibility.Collapsed },
        DandanSectionLabel = new() { Text = "弹弹play" }, CustomSectionLabel = new() { Text = "danmu_api" };
    private bool Current() => !_closed;
    internal int Count => _dandanResults.Count;
    internal int CustomCount => _customResults.Count;
    internal IReadOnlyList<DanmakuSearchHit> Hits => _dandanResults;
    internal IReadOnlyList<DanmakuSearchHit> CustomHits => _customResults;
    internal Visibility SearchHeadingVisibility => SearchHeadingRow.Visibility;
    internal Visibility SingleSourceVisibility => SingleSourceLabel.Visibility;
    internal string SingleSourceText => SingleSourceLabel.Text;
    internal Visibility SearchTabsVisibility => SearchTabs.Visibility;
    internal void SwitchLibrary(bool custom)
    {
        SearchTabs.SelectedItem = custom ? CustomSectionLabel : DandanSectionLabel;
        OnSearchTabChanged(SearchTabs, new());
    }
    internal Visibility DandanSectionVisibility => DandanSearchSection.Visibility;
    internal Visibility CustomSectionVisibility => CustomSearchSection.Visibility;
    internal Visibility DandanResultsVisibility => Results.Visibility;
    internal Visibility CustomResultsVisibility => CustomResults.Visibility;
    internal Visibility SearchButtonVisibility => DandanSearchSection.Visibility;
    internal Visibility CustomSearchButtonVisibility => CustomSearchSection.Visibility;
    internal bool SearchEnabled => SearchButton.IsEnabled;
    internal string SearchLabel => SearchButton.Content?.ToString() ?? "";
    internal string CustomSearchLabel => CustomSearchButton.Content?.ToString() ?? "";
    internal Visibility SeasonDateVisibility => CustomSearchSection.Visibility == Visibility.Visible
        ? SeasonDateRow.Visibility
        : Visibility.Collapsed;
    internal Visibility SeasonVisibility => SeasonBox.Visibility;
    internal Visibility DateVisibility => DateYearBox.Visibility;
    internal Visibility TmdbVisibility => TmdbRow.Visibility;
    internal Visibility TitleVisibility => TitleBox.Visibility;
    internal Visibility CustomTitleVisibility => CustomTitleBox.Visibility;
    internal Visibility EpisodeVisibility => EpisodeBox.Visibility;
    internal Visibility CustomEpisodeVisibility => CustomEpisodeBox.Visibility;
    internal string TitleText => TitleBox.Text;
    internal string TmdbText => TmdbIdBox.Text;
    internal string Message => SessionMessage.Text;
    internal Visibility MessageVisibility => SessionMessage.Visibility;
    internal void SetTmdbFields(string text) => TmdbIdBox.Text = text;
    internal void SetEpisode(string text) => EpisodeBox.Text = text;
    internal void SetCustomFields(string title, string episode) { CustomTitleBox.Text = title; CustomEpisodeBox.Text = episode; }
    internal void SetSearchFields(string season, string airDate)
    {
        SeasonBox.Text = season;
        var parts = airDate.Split('-');
        DateYearBox.Text = parts[0];
        DateMonthBox.Text = parts.Length > 1 ? parts[1] : "";
        DateDayBox.Text = parts.Length > 2 ? parts[2] : "";
    }
    internal void SelectMatchMode(bool byTmdb) { MatchModeBox.SelectedIndex = byTmdb ? 1 : 0; OnMatchModeChanged(this, new()); }
    internal void StartSearch() => OnSearch(SearchButton, new());
    internal void StartCustomSearch() => OnSearch(CustomSearchButton, new());
    internal void LoadFirst()
    { Results.SelectedItem = _dandanResults.First(); OnLoad(this, new()); }
    internal void LoadCustomFirst()
    { CustomResults.SelectedItem = _customResults.First(); OnLoad(this, new()); }
}

internal sealed partial class Host(AppSettings settings)
{
    private string _danmakuInputContext = "original";
    // 2026-12-08：生产宿主在状态变化时同步独占面板；本夹具只核对集成面板与来源边界，
    // 原生面板桥接由 Momoka.DanmakuPanelTests 覆盖，这里保持无副作用。
    private void RefreshNativeDanmakuPanel() { }
    private readonly HashSet<string> _danmakuNativeRequests = [];
    private CancellationTokenSource? _danmakuSend;
    private bool _preserveDanmakuDraft;
    private bool DanmakuSending;
    internal string DanmakuDraft { get; set; } = "";
    private string DanmakuSendStatus = "";
    internal string InputContext => _danmakuInputContext;
    internal void ResetForNewVideo() => ResetDanmakuInput();
    private AppSettings Settings { get; } = settings;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly EmbyItem? _nowPlaying = new() { Type = EmbyItemType.Movie, Name = "anonymous movie" };
    private string _danmakuConnection = "";
    private string _danmuApiConnection = "";
    private DanmakuSourceMode _danmakuSourceMode = settings.Danmaku.Source;
    private bool _danmakuAutoMatch = settings.Danmaku.AutoMatch;
    internal int DanmakuConnectionVersion { get; private set; }
    private DandanPlayEpisode? _danmakuEpisode;
    private DandanPlayEpisode? _danmakuDanmuApiEpisode;
    private IReadOnlyList<DanmakuComment> _danmakuComments = [];
    private bool _danmakuFetched;
    private int _danmakuDandanCount, _danmakuDanmuApiCount;
    private string _danmakuLabel = "", _danmakuWarning = "", _danmakuSourceSummary = "";
    private long _danmakuTransfer;
    private bool DanmakuAvailable => DanmakuSourceRules.IsAvailable(Settings);
    private string DanmakuStatus { get; set; } = "";
    private string DefaultDanmakuStatus => "anonymous default";
    internal IReadOnlyList<(DanmakuSource Source, DandanPlayEpisode Episode)> LoadSelections { get; private set; } = [];
    internal string? LoadEndpoint { get; private set; }
    internal int AutoMatches { get; private set; }
    internal IReadOnlyList<(DanmakuSource Source, DandanPlayEpisode Episode)> KeptSelections { get; private set; } = [];
    internal (int DandanCount, int CustomCount, string Label, string Warning) ResetSnapshot =>
        (_danmakuDandanCount, _danmakuDanmuApiCount, _danmakuLabel, _danmakuWarning);
    internal void Seed(DandanPlayEpisode episode)
    {
        _danmakuDanmuApiEpisode = DanmakuSourceRules.IncludesDanmuApi(Settings.Danmaku.Source) ? episode : null;
        _danmakuDandanCount = 2;
        _danmakuDanmuApiCount = 3;
        _danmakuLabel = "previous label";
        _danmakuWarning = "previous warning";
        _danmakuConnection = DanmakuConnection();
        _danmuApiConnection = DanmuApiConnection();
    }
    internal void SeedDandan(DandanPlayEpisode episode) =>
        _danmakuEpisode = DanmakuSourceRules.IncludesDandanPlay(Settings.Danmaku.Source) ? episode : null;
    internal void Change() => DanmakuSettingsChanged();
    private void RefreshDanmakuProperties() { }
    private void ClearDanmakuCandidates() { }
    private void RefreshDanmakuHeat() { }
    private void OnPropertyChanged(string name) { }
    private void CancelDanmakuRequests() { }
    private void RefreshDanmakuInput() { _ = DanmakuSending; _ = DanmakuSendStatus; _ = _preserveDanmakuDraft; }
    private Task ClearDanmakuAsync() => Task.CompletedTask;
    private Task PingDanmakuAsync() => Task.CompletedTask;
    private Task LoadSourcesAsync(IReadOnlyList<(DanmakuSource Source, DandanPlayEpisode Episode)> selections)
    { LoadSelections = selections; LoadEndpoint = Settings.Danmaku.DanmuApiBaseUrl; return Task.CompletedTask; }
    private Task AutoMatchDanmakuAsync(EmbyItem item,
        IReadOnlyList<(DanmakuSource Source, DandanPlayEpisode Episode)>? keep = null)
    { AutoMatches++; KeptSelections = keep ?? []; return Task.CompletedTask; }
    private Task ScheduleDanmakuPushAsync() => Task.CompletedTask;
    private Task PushDanmakuVisibilityAsync() => Task.CompletedTask;
    private void ShowDanmakuMatchFailureNotice() { }
}
