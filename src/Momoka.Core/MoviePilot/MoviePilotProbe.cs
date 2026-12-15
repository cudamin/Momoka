namespace Momoka.MoviePilot;

/// <summary>
/// The connection test behind the settings card's 「测试连接」 button: sign in, then ask the three endpoints
/// that together say whether this MoviePilot is one this app can work with.
/// <para>
/// The three calls are what they are because no single endpoint reports all of it — the version comes from
/// the dashboard, and the configured media servers and downloaders each have their own endpoint. Doing it
/// here rather than in the view model is the usual rule: assembling one reported result out of three
/// responses is a judgment with a right answer, and a view model is a place nothing tests can reach.
/// </para>
/// <para>
/// Every call after the sign-in is best-effort on purpose. Version is the one fact that must be there — it
/// is the proof the connection works at all — but a MoviePilot with no downloader configured is a perfectly
/// normal installation, and failing the whole test because one list came back empty would turn a working
/// setup into an error message.
/// </para>
/// </summary>
public sealed class MoviePilotProbe(MoviePilotClient client)
{
    public async Task<MoviePilotStatus> RunAsync(
        Uri apiBase,
        string username,
        string password,
        CancellationToken cancellationToken)
    {
        var session = await client.SignInAsync(apiBase, username, password, cancellationToken).ConfigureAwait(false);

        return await ReadAsync(session, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<MoviePilotStatus> ReadAsync(MoviePilotSession session, CancellationToken cancellationToken)
    {
        var apiBase = session.ApiBase;

        var system = await client
            .GetAsync(apiBase, session.AccessToken, "dashboard/system", cancellationToken)
            .ConfigureAwait(false);

        var servers = await NamesAsync(apiBase, session.AccessToken, "mediaserver/clients", cancellationToken)
            .ConfigureAwait(false);
        var downloaders = await NamesAsync(apiBase, session.AccessToken, "download/clients", cancellationToken)
            .ConfigureAwait(false);

        return new MoviePilotStatus(
            MoviePilotJson.String(system, "version") ?? "未知版本",
            MoviePilotJson.String(system, "hostname") ?? "",
            MoviePilotJson.String(system, "operating_system") ?? "",
            servers,
            downloaders);
    }

    /// <summary>
    /// The <c>name</c> of every entry in a list endpoint. Missing optional endpoints or malformed lists
    /// do not fail the test, but a lost connection or expired authentication must not report success.
    /// </summary>
    private async Task<IReadOnlyList<string>> NamesAsync(
        Uri apiBase,
        string token,
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            var data = await client.GetAsync(apiBase, token, path, cancellationToken).ConfigureAwait(false);
            return Names(data);
        }
        catch (Exception error) when (error is MoviePilotException or JsonException && !MoviePilotService.ConnectionFailed(error))
        {
            return [];
        }
    }

    /// <summary>
    /// Names out of either shape these endpoints use — a list of objects, or a single object. Kept apart
    /// from the call above because it is the part with a right answer per input, and it is what a test can
    /// hold down without a server.
    /// </summary>
    internal static IReadOnlyList<string> Names(JsonElement data)
    {
        IEnumerable<JsonElement> entries = data.ValueKind == JsonValueKind.Array ? data.EnumerateArray() : [data];
        return entries.Select(entry =>
        {
            var name = MoviePilotJson.String(entry, "name");
            return string.IsNullOrWhiteSpace(name) ? MoviePilotJson.String(entry, "type") : name;
        }).OfType<string>().Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
    }
}
