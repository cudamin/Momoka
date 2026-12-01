using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Momoka.MoviePilot;

public sealed partial class MoviePilotService
{
    private const int SubscriptionLogTextLimit = 2 * 1024 * 1024;
    private const int SubscriptionLogArchiveLimit = 16 * 1024 * 1024;
    private const int SubscriptionLogArchiveExpandedLimit = 64 * 1024 * 1024;

    public async Task<string> SubscriptionLogAsync(MoviePilotSubscription subscription, CancellationToken cancellationToken)
    {
        var identity = RequireResultConnection(subscription.ConnectionStamp);
        var url = MoviePilotAddress.Combine(identity.ApiBase, "api/v1/subscribe/" +
            subscription.Id.ToString(CultureInfo.InvariantCulture) + "/logs?length=-1");
        var bytes = await CallAsync(async (address, token, client) =>
        {
            // MoviePilot authenticates log routes with its resource cookie. A normal Bearer API
            // read refreshes that cookie when a long-lived session has outlived it.
            await client.GetAsync(address, token, "dashboard/system", cancellationToken).ConfigureAwait(false);
            return await client.GetResourceBytesAsync(url, SubscriptionLogTextLimit,
                "读取订阅日志", cancellationToken).ConfigureAwait(false);
        }, cancellationToken, identity).ConfigureAwait(false);
        CheckIdentity(identity, cancellationToken);
        return Encoding.UTF8.GetString(bytes);
    }

    public async Task<byte[]> SubscriptionLogArchiveAsync(MoviePilotSubscription subscription, CancellationToken cancellationToken)
    {
        var identity = RequireResultConnection(subscription.ConnectionStamp);
        var url = MoviePilotAddress.Combine(identity.ApiBase, "api/v1/subscribe/" +
            subscription.Id.ToString(CultureInfo.InvariantCulture) + "/logs/download");
        var bytes = await CallAsync(async (address, token, client) =>
        {
            await client.GetAsync(address, token, "dashboard/system", cancellationToken).ConfigureAwait(false);
            return await client.GetResourceBytesAsync(url, SubscriptionLogArchiveLimit,
                "下载订阅日志", cancellationToken).ConfigureAwait(false);
        }, cancellationToken, identity).ConfigureAwait(false);
        CheckIdentity(identity, cancellationToken);
        ValidateSubscriptionLogArchive(bytes);
        return bytes;
    }

    private static void ValidateSubscriptionLogArchive(byte[] bytes)
    {
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var archive = new ZipArchive(input, ZipArchiveMode.Read);
            var buffer = new byte[16 * 1024];
            var expanded = 0;
            foreach (var entry in archive.Entries)
            {
                using var content = entry.Open();
                while (true)
                {
                    var read = content.Read(buffer, 0, buffer.Length);
                    if (read == 0) break;
                    expanded = checked(expanded + read);
                    if (expanded > SubscriptionLogArchiveExpandedLimit)
                        throw new MoviePilotException("MoviePilot 日志压缩包解压后超过本地读取上限");
                }
            }
        }
        catch (MoviePilotException) { throw; }
        catch (Exception error) when (error is InvalidDataException or IOException or ArgumentException)
        {
            throw new MoviePilotException("MoviePilot 返回的日志压缩包格式不正确");
        }
    }
}
