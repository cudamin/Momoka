using System.Net;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Views;

public sealed partial class ShellPage
{
    private CancellationTokenSource? _moviePilotSubtitleLookup;

    void IShellActions.SearchMoviePilotSubtitles(EmbySessionScope scope, EmbyItem item) =>
        _ = SearchMoviePilotSubtitlesAsync(scope, item);

    private async Task SearchMoviePilotSubtitlesAsync(EmbySessionScope scope, EmbyItem item)
    {
        if (_moviePilotService is not { Available: true } service || _services is null
            || !scope.IsAvailable || !MoviePilotVersionQuery.Supports(item)) return;
        CloseMoviePilotSearch();
        var stamp = service.ConnectionStamp;
        var page = ContentFrame.Content;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(scope.Lifetime);
        var previous = _moviePilotSubtitleLookup;
        _moviePilotSubtitleLookup = lifetime;
        previous?.Cancel();
        var token = lifetime.Token;
        void Changed(object? sender, EventArgs args)
        {
            try { lifetime.Cancel(); }
            catch (ObjectDisposedException)
            {
                // The service may already have captured the handler while the UI was cleaning up.
            }
        }
        void Navigated(object sender, Microsoft.UI.Xaml.Navigation.NavigatingCancelEventArgs args) => Changed(sender, EventArgs.Empty);
        service.AvailabilityChanged += Changed;
        ContentFrame.Navigating += Navigated;
        bool Current() => ReferenceEquals(_moviePilotSubtitleLookup, lifetime) && !token.IsCancellationRequested
            && scope.IsAvailable && service.Available && service.IsCurrentConnection(stamp)
            && ReferenceEquals(page, ContentFrame.Content);
        try
        {
            var full = await scope.ExecuteAsync((client, cancellationToken) => client.GetItemAsync(item.Id, cancellationToken, EmbyFields.Detail), token).ConfigureAwait(true);
            if (!Current()) return;
            EmbyItem? series = null;
            if (full.Type is EmbyItemType.Season or EmbyItemType.Episode && full.SeriesId is { Length: > 0 } seriesId)
            {
                try { series = await scope.ExecuteAsync((client, cancellationToken) => client.GetItemAsync(seriesId, cancellationToken, EmbyFields.Detail), token).ConfigureAwait(true); }
                catch (EmbyApiException error) when (error.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                { /* A visible episode can outlive its readable parent; offer title selection. */ }
            }
            if (!Current()) return;
            var season = MoviePilotSubtitleQuery.Season(full);
            var episode = full.Type == EmbyItemType.Episode ? full.IndexNumber : null;
            var media = MoviePilotSubtitleQuery.Media(full, series, stamp);
            if (media is not null)
            {
                MoviePilotMediaDetail? detail = null;
                try { detail = await service.MediaDetailAsync(media, token).ConfigureAwait(true); }
                catch (MoviePilotException error) when (error is MoviePilotMediaNotRecognizedException
                    || error.Status is HttpStatusCode.NotFound or HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
                { /* A library identity need not be enabled in this MP instance. */ }
                if (!Current()) return;
                if (detail is not null)
                {
                    var search = MoviePilotSearch.ShowSubtitlesAsync(service, new MoviePilotDetailSearch(
                        detail.Media with { Season = season }, new(Episode: episode, Subtitles: true), null));
                    MoviePilotSearch.BindSourceLifetime(scope.Lifetime);
                    await search.ConfigureAwait(true);
                    return;
                }
            }
            var title = MoviePilotSubtitleQuery.Title(full, series);
            if (title.Length == 0) { Notify(UiText.Translate("缺少作品名称，暂时无法搜索字幕"), InfoBarSeverity.Warning); return; }
            var searchByTitle = MoviePilotSearch.ShowSubtitlesAsync(service, title,
                (MoviePilotSubtitleQuery.Type(full), season, episode));
            MoviePilotSearch.BindSourceLifetime(scope.Lifetime);
            await searchByTitle.ConfigureAwait(true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (Current()) Notify(UiText.Format("搜索 MP 字幕失败：{0}", Momoka.Diagnostics.Failure.Describe(error)), InfoBarSeverity.Warning);
        }
        finally
        {
            service.AvailabilityChanged -= Changed;
            ContentFrame.Navigating -= Navigated;
            if (ReferenceEquals(_moviePilotSubtitleLookup, lifetime)) _moviePilotSubtitleLookup = null;
        }
    }
}
