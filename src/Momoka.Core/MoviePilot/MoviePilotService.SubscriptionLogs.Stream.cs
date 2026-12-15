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
        await ReadSubscriptionLogAsync(subscription, "", async (client, url, token) =>
        {
            await client.StreamSubscriptionLogAsync(url, token, connected, onData, cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }
}
