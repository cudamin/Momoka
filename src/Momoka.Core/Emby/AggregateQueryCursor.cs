namespace Momoka.Emby;

/// <summary>
/// 多来源查询的分页位置。每个来源独立计数，不能把聚合结果的条数当成任一服务器的 StartIndex。
/// 一次读取并发请求各来源并轮流排列结果；离线来源只影响自己，刷新时由新的游标重试。
/// </summary>
public sealed class AggregateQueryCursor
{
    private readonly Source[] _sources;

    public AggregateQueryCursor(IEnumerable<string> sourceKeys)
        : this(sourceKeys.Distinct(StringComparer.Ordinal).Select(key => new Source(key)).ToArray()) { }

    private AggregateQueryCursor(Source[] sources) => _sources = sources;

    public bool HasMore => _sources.Any(source => source.HasMore);

    /// <summary>已经消费且仍留在服务器清单内的记录数，不包含调用方合成的显示卡片。</summary>
    public int ConsumedCount => (int)Math.Min(int.MaxValue, _sources.Sum(source => (long)source.Offset));

    /// <summary>读取用的独立副本；调用方接收页面后再发布，不让未接收的响应消费当前游标。</summary>
    public AggregateQueryCursor Copy() => new(Array.ConvertAll(_sources, source => source with { }));

    /// <summary>已消费的条目从服务器清单移除后，只回退它所属来源的偏移。</summary>
    public void RemoveConsumed(string sourceKey)
    {
        if (_sources.FirstOrDefault(source => source.Key == sourceKey) is not { Offset: > 0 } source) return;
        source.Offset--;
        source.Total--;
    }

    public async Task<AggregateQueryPage> ReadAsync(
        Func<string, int, CancellationToken, Task<ItemsResult>> read,
        CancellationToken cancellationToken,
        bool allowPartialFailure = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // 调用 read 时可能同步重入，先固定本次要读取的来源。
        var pending = Array.FindAll(_sources, source => source.HasMore);
        var replies = await Task.WhenAll(pending.Select(async source =>
        {
            try
            {
                return (Source: source, Result: await read(source.Key, source.Offset, cancellationToken).ConfigureAwait(false), Error: (Exception?)null);
            }
            catch (Exception error) when (allowPartialFailure && !cancellationToken.IsCancellationRequested)
            {
                return (Source: source, Result: (ItemsResult?)null, Error: error);
            }
        })).ConfigureAwait(false);

        // 迟到的响应不能消费游标；调用方切换关键字时会取消旧查询并换一份游标。
        cancellationToken.ThrowIfCancellationRequested();
        var failures = new Dictionary<string, Exception>(StringComparer.Ordinal);
        var longest = 0;
        var length = 0;
        foreach (var (source, result, error) in replies)
        {
            if (error is not null) failures[source.Key] = error;
            var count = result?.Items.Count ?? 0;
            source.Offset += count;
            source.Total = count == 0 ? source.Offset : Math.Max(source.Offset, result!.TotalRecordCount);
            longest = Math.Max(longest, count);
            length += count;
        }

        var items = new List<EmbyItem>(length);
        for (var index = 0; index < longest; index++)
            foreach (var (_, result, _) in replies)
                if (result is not null && index < result.Items.Count) items.Add(result.Items[index]);

        return new AggregateQueryPage(new ItemsResult
        {
            Items = items,
            TotalRecordCount = (int)Math.Min(int.MaxValue, _sources.Sum(source => (long)source.Total))
        }, failures);
    }

    private sealed record Source(string Key)
    {
        public int Offset { get; set; }
        // 首次读取前总数未知。收到末页、空页或允许部分失败后，总数都等于已消费量。
        public int Total { get; set; } = -1;
        public bool HasMore => Total != Offset;
    }
}

public sealed record AggregateQueryPage(ItemsResult Result, IReadOnlyDictionary<string, Exception> Failures);
