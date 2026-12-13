namespace Momoka.Infrastructure;

internal static class BoundedResponse
{
    // Content-Length 可能缺失或偏小。以实际读出的字节数再次检查，超限错误由各来源定义。
    internal static async Task<byte[]> ReadAsync(HttpContent content, int limit, CancellationToken cancellationToken,
        Func<Exception> tooLarge, int bufferSize = 81920)
    {
        if (content.Headers.ContentLength > limit) throw tooLarge();
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[bufferSize];
        while (true)
        {
            var count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (count == 0) return output.ToArray();
            if (output.Length + count > limit) throw tooLarge();
            output.Write(buffer, 0, count);
        }
    }
}
