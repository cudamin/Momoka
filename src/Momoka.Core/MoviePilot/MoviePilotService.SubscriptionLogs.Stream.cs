using System.Globalization;

namespace Momoka.MoviePilot;

public sealed partial class MoviePilotService
{
    /// <summary>Streams the latest server log lines and subsequent updates for one captured subscription.</summary>
    public async Task StreamSubscriptionLogAsync(MoviePilotSubscription subscription, Action connected, Action<string> onData,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connected);
        ArgumentNullException.ThrowIfNull(onData);
        if (subscription.Id <= 0) throw new MoviePilotException("订阅编号无效");
        var identity = RequireResultConnection(subscription.ConnectionStamp);
        var url = MoviePilotAddress.Combine(identity.ApiBase, "api/v1/subscribe/" +
            subscription.Id.ToString(CultureInfo.InvariantCulture) + "/logs");
        await CallAsync(async (address, token, client) =>
        {
            // The live log route uses the resource cookie. Refresh it with the captured Bearer session first.
            await client.GetAsync(address, token, "dashboard/system", cancellationToken).ConfigureAwait(false);
            await client.StreamSubscriptionLogAsync(url, token, connected, onData, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken, identity).ConfigureAwait(false);
        CheckIdentity(identity, cancellationToken);
    }
}
