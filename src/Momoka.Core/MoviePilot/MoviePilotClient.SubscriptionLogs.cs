using System.Net.Http.Headers;
using System.Text;

namespace Momoka.MoviePilot;

public sealed partial class MoviePilotClient
{
    internal async Task<byte[]> GetResourceBytesAsync(Uri url, int maxBytes, string action, CancellationToken cancellationToken)
    {
        if (maxBytes is < 1 or > 32 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        using var response = await SendAsync(request, cancellationToken, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new MoviePilotException(Describe(response, action), response.StatusCode);
        if (response.Content.Headers.ContentLength is { } length && length > maxBytes)
            throw new MoviePilotException($"{action}超过本地读取上限");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_http.Timeout);
        try
        {
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var output = new MemoryStream(response.Content.Headers.ContentLength is { } size
                ? Math.Min(maxBytes, (int)size) : 0);
            var buffer = new byte[32 * 1024];
            while (true)
            {
                var remaining = maxBytes - (int)output.Length;
                var read = await input.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining + 1)), timeout.Token).ConfigureAwait(false);
                if (read == 0) break;
                if (read > remaining) throw new MoviePilotException($"{action}超过本地读取上限");
                output.Write(buffer, 0, read);
            }
            return output.ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MoviePilotUnreachableException($"连接 {url.Host} 超时");
        }
    }

    internal async Task<string> GetResourceTextAsync(Uri url, int maxBytes, CancellationToken cancellationToken) =>
        Encoding.UTF8.GetString(await GetResourceBytesAsync(url, maxBytes, "读取订阅日志", cancellationToken).ConfigureAwait(false));
}
