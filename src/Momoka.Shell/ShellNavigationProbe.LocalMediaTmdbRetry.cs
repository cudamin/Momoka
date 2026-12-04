using System.Collections.Concurrent;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.LocalMedia;
using Momoka.MoviePilot;
using Momoka.Shell.Platform;
using Momoka.Shell.Services;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task LocalMediaTmdbRetryAsync()
    {
        const string showTitle = "Sample Ocean Story";
        const string episodeRoute = "/3/tv/42/season/2/episode/19";
        const string networkError = "无法连接TMDB，请检查网络后重试。";
        const string original = "anonymous fixture episode";
        using var fixture = CreateFixture();
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, "local-media-tmdb-retry"));
        var source = Path.Combine(paths.Root, "source");
        var season = Path.Combine(source, "Sample.Ocean.Story.S02.2026.1080p.WEB-DL.HDR.H265.AAC-Fixture");
        Directory.CreateDirectory(season);
        var known = Path.Combine(season, "Sample.Ocean.Story.S02E18.2026.1080p.WEB-DL.HDR.H265.AAC-Fixture.mkv");
        var failed = Path.Combine(season, "Sample.Ocean.Story.S02E19.2026.1080p.WEB-DL.HDR.H265.AAC-Fixture.mkv");
        await File.WriteAllTextAsync(known, original);
        await File.WriteAllTextAsync(failed, original);

        using var coordinator = new LocalLibraryCoordinator(fixture.SettingsService, PassthroughSecretProtector.Instance,
            fixture.Services.GetRequiredService<MoviePilotService>(), paths,
            new UiDispatcher(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()!));
        var services = new LocalLibrariesProbeServices(fixture.Services, coordinator);
        var requests = new ConcurrentQueue<string>();
        var transportFailures = 0;
        var unexpectedRequests = 0;
        var show = new { id = 42, name = "示例海洋剧", original_name = showTitle, first_air_date = "2026-04-01" };
        var frame = new Frame { Margin = new Thickness(24, 42, 24, 18) };
        _root.Children.Add(frame);
        var topMost = _window!.TopMost;
        _window.TopMost = true;
        try
        {
            var request = new LocalMediaRequest(services)
            {
                TmdbTransport = () => new LocalMediaTmdbTransport(ReplyAsync)
            };
            frame.Navigate(typeof(LocalMediaPage), request);
            var page = (LocalMediaPage)frame.Content;
            await LayoutAsync(page);
            var modal = await OpenLocalMediaManageAsync(page);
            var scan = LocalManageControl<Button>(modal, "LocalMediaScan");
            Require(scan.Visibility == Visibility.Collapsed && !scan.IsEnabled, "未保存读访问令牌时已开放扫描");
            await CloseLocalMediaManageAsync(modal);
            Get<PasswordBox>(page, "LocalMediaToken").Password = "fixture-tmdb";
            await InvokeLocalMediaButtonAsync(Get<Button>(page, "LocalMediaSaveToken"));
            modal = await OpenLocalMediaManageAsync(page);
            scan = LocalManageControl<Button>(modal, "LocalMediaScan");
            await UntilAsync(() => scan.Visibility == Visibility.Visible);
            Require(string.IsNullOrEmpty(Get<PasswordBox>(page, "LocalMediaToken").Password) && !scan.IsEnabled,
                "令牌输入未清空，或还未创建媒体库便能扫描");
            await CloseLocalMediaManageAsync(modal);
            var saved = await CreateLocalMediaLibraryAsync(page, coordinator, "示例本地剧集", source, LocalMediaLibraryType.Series);

            modal = await OpenLocalMediaManageAsync(page);
            scan = LocalManageControl<Button>(modal, "LocalMediaScan");
            await InvokeLocalMediaButtonAsync(scan);
            var vm = page.ViewModel;
            await UntilAsync(() => !vm.Busy && vm.Rows.Count == 2 && vm.Rows.Any(row => row.CanRetry), attempts: 200);
            var first = vm.Rows.Single(row => row.SourcePath == known);
            var second = vm.Rows.Single(row => row.SourcePath == failed);
            var firstPlan = first.Plan;
            Require(first.Ready && first.Recognized.Contains("S02E18", StringComparison.Ordinal)
                && !second.Ready && Volatile.Read(ref transportFailures) == 1
                && coordinator.EntriesFor(saved.Id).Count == 0,
                $"扫描后第 18 集：{first.Status}；第 19 集：{second.Status}；注入失败：{transportFailures}；请求：{string.Join(", ", requests)}");

            var files = LocalManageControl<ListView>(modal, "LocalMediaFiles");
            var retry = await LocalMediaRetryButtonAsync(files, second);
            var failedRow = (ListViewItem)files.ContainerFromItem(second);
            Require(Descendants(failedRow).OfType<TextBlock>().Any(label => label.Text == "需要校正")
                && Descendants(failedRow).OfType<TextBlock>().Any(label => label.Text == networkError),
                "失败集没有显示连接提示和可操作的单项重试按钮");
            await SaveProbeScreenAsync("local-media-tmdb-connection-failure-screen.png", PopupContaining(modal));

            var before = requests.Count;
            await InvokeLocalMediaButtonAsync(retry);
            await UntilAsync(() => !vm.Busy && Volatile.Read(ref transportFailures) == 2);
            retry = await LocalMediaRetryButtonAsync(files, second);
            Require(second.CanRetry && second.Status == networkError && retry.Visibility == Visibility.Visible
                && coordinator.EntriesFor(saved.Id).Count == 0, "仍断线时没有保留原错误和重试入口");
            CheckRetryRequests(before);

            before = requests.Count;
            await InvokeLocalMediaButtonAsync(retry);
            var apply = LocalManageControl<Button>(modal, "LocalMediaApply");
            await UntilAsync(() => !vm.Busy && second.Ready && !second.CanRetry
                && apply.Visibility == Visibility.Visible && apply.Content is string label && label.Contains("（2）", StringComparison.Ordinal));
            CheckRetryRequests(before);
            Require(second.Recognized.Contains("S02E19", StringComparison.Ordinal) && second.Status != networkError
                && coordinator.EntriesFor(saved.Id).Count == 0, "连接恢复后没有得到正确季集预览，或重试直接写入了索引");
            await SaveProbeScreenAsync("local-media-tmdb-recovered-preview-screen.png", PopupContaining(modal));

            await ConfirmLocalMediaApplyAsync(modal, failed, accept: true);
            await UntilAsync(() => !vm.Busy && apply.Visibility == Visibility.Collapsed, attempts: 200);
            var entries = coordinator.EntriesFor(saved.Id);
            Require(entries.Count == 2 && entries.All(entry => entry.IsInLibrary && entry.Complete)
                && entries.Select(entry => entry.Metadata.Episode).Order().SequenceEqual(new int?[] { 18, 19 })
                && entries.All(entry => File.Exists(LocalMediaEntryArtwork.PathFor(entry, LocalMediaOutputKind.SeriesNfo))),
                "确认后没有生成剧集 NFO 和两条入库记录");
            foreach (var entry in entries)
            {
                var episodeNfo = LocalMediaEntryArtwork.PathFor(entry, LocalMediaOutputKind.EpisodeNfo);
                Require(File.Exists(episodeNfo) && XDocument.Load(episodeNfo).Root is { } metadata
                    && metadata.Name == "episodedetails" && (int?)metadata.Element("season") == 2
                    && (int?)metadata.Element("episode") == entry.Metadata.Episode, "分集 NFO 未保留正确的季集编号");
            }
            Require(await File.ReadAllTextAsync(known) == original && await File.ReadAllTextAsync(failed) == original,
                "处理过程改动了源视频");
            Require(Volatile.Read(ref unexpectedRequests) == 0, "TMDB 探针收到了意外的请求");
            await SaveProbeScreenAsync("local-media-tmdb-ingested-screen.png", PopupContaining(modal));
            await CloseLocalMediaManageAsync(modal);

            void CheckRetryRequests(int start)
            {
                Require(requests.Skip(start).SequenceEqual(new[] { "/3/search/tv", "/3/tv/42", episodeRoute })
                    && vm.Rows.Contains(first) && ReferenceEquals(first.Plan, firstPlan) && first.Ready,
                    "单集重试重新处理了另一集，或改动了已有预览");
            }
        }
        finally
        {
            (frame.Content as IShellContent)?.Release();
            _root.Children.Remove(frame);
            _window.TopMost = topMost;
        }

        Task<HttpResponseMessage> ReplyAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            requests.Enqueue(uri.AbsolutePath);
            if (request.Method == HttpMethod.Get && uri.Host == "api.themoviedb.org"
                && request.Headers.Authorization is { Scheme: "Bearer", Parameter: "fixture-tmdb" })
            {
                switch (uri.AbsolutePath)
                {
                    case "/3/search/tv" when Query(request, "query") == showTitle:
                        return Task.FromResult(Json(new { results = new[] { show }, total_pages = 1 }));
                    case "/3/tv/42":
                        return Task.FromResult(Json(show));
                    case "/3/tv/42/season/2/episode/18":
                        return Task.FromResult(Json(new { id = 118, show_id = 42, season_number = 2, episode_number = 18, name = "第十八集" }));
                    case episodeRoute:
                        if (Volatile.Read(ref transportFailures) < 2)
                        {
                            Interlocked.Increment(ref transportFailures);
                            throw new HttpRequestException(HttpRequestError.ConnectionError, "fixture connection failure");
                        }
                        return Task.FromResult(Json(new { id = 119, show_id = 42, season_number = 2, episode_number = 19, name = "第十九集" }));
                }
            }
            Interlocked.Increment(ref unexpectedRequests);
            throw new InvalidOperationException("TMDB 探针只允许匿名夹具的剧名、剧集与两集详情请求");
        }
    }

    private sealed class LocalMediaTmdbTransport(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            reply(request, cancellationToken);
    }
}
