using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;

namespace Momoka.SubscriptionWallFixture;

internal static class PlaybackOwnerTests
{
    private const string AnonymousToken = "subscription-owner-placeholder";

    internal static async Task<int> RunAsync(List<string> failures)
    {
        await CheckAsync(series: false, failures);
        await CheckAsync(series: true, failures);
        return 2;
    }

    private static async Task CheckAsync(bool series, List<string> failures)
    {
        var kind = series ? "series" : "movie";
        using var handler = new AnonymousSubscriptions();
        if (series) handler.SetStatistics(2, 0, 2, 0);
        else handler.SetStoredMovie();
        using var client = new MoviePilotClient(handler);
        var settings = new AppSettings();
        settings.MoviePilot.Enabled = true;
        settings.MoviePilot.Url = "http://round6-subscription.invalid:3001";
        settings.MoviePilot.Username = "anonymous-review";
        var protector = PassthroughSecretProtector.Instance;
        var credentials = new MoviePilotCredentials(protector);
        credentials.SetPassword(settings.MoviePilot, "placeholder");
        using var service = new MoviePilotService(client, credentials, settings);
        using var files = new MoviePilotSubscriptionsViewModel();
        files.Attach(service, (await service.SubscriptionsAsync(default)).Single());
        string[] expected = series ? ["ep1", "ep2"] : ["movie"];
        var handoffs = new List<string>();
        var store = new SettingsStore(new AppPaths(Path.Combine(AppContext.BaseDirectory, "inert-no-settings")), protector);
        var library = new LibraryHttp(series);
        using (var session = new EmbySession(settings, store, new CredentialVault(protector),
            new DeviceIdentity("Momoka", "anonymous", "fixture", "test"), library))
        {
            var source = AdoptAnonymousSource(session);
            var revision = (User: source.ConfirmUserStateChange(), Permission: session.ConfirmCollectionPermission(source, true, source.PermissionRevision));
            library.DuringLookup = () =>
            {
                source.ConfirmUserStateChange();
                session.ConfirmCollectionPermission(source, false, revision.Permission);
            };
            files.AttachPlayback(source, target =>
            {
                // Check the actual objects while the recipient has them, before any later command can mutate them.
                handoffs.Add(target.Item.Id);
                CheckTarget(source, revision, target, series, expected, failures);
                return Task.CompletedTask;
            });
            await files.ReloadAsync();
            if (source.UserStateRevision <= revision.User || source.PermissionRevision <= revision.Permission)
                throw new InvalidOperationException($"{kind}: no intervening user or permission update");
            if (series)
            {
                // Both episodes are stored. An empty missing-only view must still hand off ep1 and the full queue.
                files.FilterIndex = 4;
                if (files.Episodes.Count != 0 || files.FileSummary != "已入库 2 / 2" || files.FileRemainder != "未入库 0")
                    throw new InvalidOperationException("Empty filter changed the season totals");
            }
            if (!files.PlayFirstCommand.CanExecute(null))
                throw new InvalidOperationException($"{kind}: no playable target after matching");
            await files.PlayFirstCommand.ExecuteAsync(null);
            if (series)
            {
                files.FilterIndex = 0;
                var second = files.Episodes.Single(row => row.Episode.Number == 2);
                if (!second.PlayCommand.CanExecute(null)) throw new InvalidOperationException("Second episode unavailable");
                await second.PlayCommand.ExecuteAsync(null);
            }
            if (!handoffs.SequenceEqual(expected) || files.NoticeOpen)
                throw new InvalidOperationException($"{kind}: incorrect playback handoff order");
            if (!series)
            {
                handler.SetStatistics(0, 0, 0, 0);
                await files.ReloadAsync();
                if (files.PlaybackHint != "入库状态未知" || files.LibraryBadge.Length != 0 || files.PlayFirstCommand.CanExecute(null))
                    failures.Add($"Movie with empty file statistics must explain the unknown state: [{files.PlaybackHint}] [{files.LibraryBadge}]");
                handler.SetStoredMovie();
                await files.ReloadAsync();
                if (files.PlaybackHint.Length > 0 || !files.PlayFirstCommand.CanExecute(null)) failures.Add("Movie did not recover");
            }
        }

        var count = handoffs.Count;
        if (files.PlayFirstCommand.CanExecute(null) || files.Episodes.Any(row => row.PlayCommand.CanExecute(null)))
            failures.Add($"{kind}: revoked source kept playback available");
        await files.PlayFirstCommand.ExecuteAsync(null);
        if (series) await files.Episodes[1].PlayCommand.ExecuteAsync(null);
        if (handoffs.Count != count || handler.Writes != 0) failures.Add($"{kind}: stale playback or unexpected write");
        files.Cancel();
    }

    private static void CheckTarget(EmbySessionScope source, (long User, long Permission) revision,
        MoviePilotPlaybackTarget target, bool series, string[] expected, List<string> failures)
    {
        void CheckOwner(EmbyItem item, string role)
        {
            if (!ReferenceEquals(source.UserStateOwner, item.Source?.UserStateOwner))
                failures.Add($"{target.Item.Id}: {role} {item.Id} lost its original UserStateOwner");
            if ((item.UserStateReadRevision, item.PermissionReadRevision) != revision)
                failures.Add($"{target.Item.Id}: {role} {item.Id} lost its original read revisions");
        }

        CheckOwner(target.Item, "item");
        if (!series)
        {
            if (target.Parent is not null || target.Episodes.Count != 0)
                failures.Add("Movie handoff included a series or episodes");
            return;
        }
        if (target.Parent is { Id: "series" } parent) CheckOwner(parent, "parent");
        else failures.Add("Series handoff lost the parent");
        if (!target.Episodes.Select(item => item.Id).SequenceEqual(expected)) failures.Add("Series handoff lost the original season queue");
        foreach (var episode in target.Episodes) CheckOwner(episode, "queue");
    }

    // Seed an online identity in memory without login, settings writes or a player.
    private static EmbySessionScope AdoptAnonymousSource(EmbySession session)
    {
        var server = new ServerProfile { Id = "library", Name = "Library", Url = "https://subscription-library.invalid" };
        var account = new AccountProfile { Id = "viewer", Username = "viewer", UserId = "viewer" };
        server.Accounts.Add(account);
        var connection = new EmbyConnection(new Uri(server.Url + "/emby/"), AnonymousToken, account.UserId,
            account.Username, server.Name, session.Device)
        { ServerId = server.Id, ServerKind = MediaServerKind.Emby };
        var adopt = typeof(EmbySession).GetMethod("Adopt", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing source-adoption boundary");
        return (EmbySessionScope)adopt.Invoke(session, [server, account, connection, 0L])!;
    }

    private sealed class LibraryHttp(bool series) : HttpMessageHandler
    {
        internal Action? DuringLookup { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Method != HttpMethod.Get || request.RequestUri is not { Scheme: "https", Host: "subscription-library.invalid" } uri
                || uri.AbsoluteUri.Contains(AnonymousToken, StringComparison.Ordinal)
                || !request.Headers.TryGetValues("X-Emby-Token", out var tokens) || !tokens.SequenceEqual([AnonymousToken]))
                throw new InvalidOperationException("Unexpected library request");
            if (uri.AbsolutePath == "/emby/Users/viewer/Items") DuringLookup?.Invoke();
            EmbyItem[] items = uri.AbsolutePath switch
            {
                "/emby/Users/viewer/Items" => [new EmbyItem
                {
                    Id = series ? "series" : "movie", Type = series ? EmbyItemType.Series : EmbyItemType.Movie,
                    ProviderIds = new() { ["Tmdb"] = "42" }, Path = series ? "/library/" : "/library/movie.mkv"
                }],
                "/emby/Shows/series/Episodes" when series => [Episode(1), Episode(2)],
                _ => throw new InvalidOperationException("Unexpected library route")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = JsonContent.Create(new ItemsResult { Items = [.. items], TotalRecordCount = items.Length }) });
        }

        private static EmbyItem Episode(int number) => new()
        {
            Id = $"ep{number}",
            Type = EmbyItemType.Episode,
            SeriesId = "series",
            ParentIndexNumber = 1,
            IndexNumber = number,
            Path = $"/library/{number}.mkv"
        };
    }
}
