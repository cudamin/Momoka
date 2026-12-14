using System.Net.Http.Headers;

namespace Momoka.MoviePilot;

public sealed partial class MoviePilotClient
{
    private const int SubscriptionLogEventLimit = 256 * 1024;
    private static readonly TimeSpan SubscriptionLogStreamTimeout = TimeSpan.FromMinutes(15);

    /// <summary>Reads the owner's live log stream. The UI owns cancellation; the connection also has a finite lifetime.</summary>
    internal async Task StreamSubscriptionLogAsync(Uri url, string token, Action connected, Action<string> onData,
        CancellationToken cancellationToken, TimeSpan? maximumDuration = null)
    {
        var duration = maximumDuration ?? SubscriptionLogStreamTimeout;
        if (duration <= TimeSpan.Zero || duration > SubscriptionLogStreamTimeout) throw new ArgumentOutOfRangeException(nameof(maximumDuration));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(duration);
        try
        {
            using var response = await SendAsync(request, timeout.Token, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new MoviePilotException(Describe(response, "读取订阅实时日志"), response.StatusCode);
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
                throw new MoviePilotException("MoviePilot 未返回订阅日志实时流，请刷新重试");

            connected();
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var parser = new EventStreamParser(SubscriptionLogEventLimit, "MoviePilot 订阅日志实时消息超过本地读取上限", onData);
            var buffer = new char[4096];
            while (true)
            {
                var count = await reader.ReadAsync(buffer.AsMemory(), timeout.Token).ConfigureAwait(false);
                if (count == 0) break;
                parser.Append(buffer.AsSpan(0, count));
            }
            cancellationToken.ThrowIfCancellationRequested();
            parser.Flush();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MoviePilotUnreachableException("订阅日志实时连接达到时限，请刷新后重新连接");
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new MoviePilotUnreachableException("订阅日志实时连接已中断，请刷新后重新连接");
        }
    }
}
