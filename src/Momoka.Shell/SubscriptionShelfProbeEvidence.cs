namespace Momoka.Shell;

/// <summary>订阅详情匿名夹具的首屏读数。只检查已实现的卡片，不能为探针强制创建容器。</summary>
internal readonly record struct SubscriptionShelfProbeEvidence(double InnerWidth, double ViewportWidth,
    double HorizontalOffset, double Top, double Bottom, double ViewportHeight, int SourceCount)
{
    internal readonly record struct Tile(int Index, double Left, double Width, double ArtworkHeight, bool Current);

    internal const int FixtureCount = 12;
    private const double CardWidth = 128;
    private const double Gap = 16;
    private const double ArtworkHeight = 184;

    // 刷新会复用集合，旧一轮的十二条在新请求完成前仍在。只有首项换了才能继续量这一轮。
    internal static bool Fresh<T>(IReadOnlyList<T> cards, T? previous) where T : class =>
        cards.Count == FixtureCount && cards[0] is { } first && !ReferenceEquals(first, previous);

    internal int VisibleCount => ViewportWidth > 0 && double.IsFinite(ViewportWidth)
        ? (int)Math.Min(FixtureCount, Math.Ceiling(ViewportWidth / (CardWidth + Gap))) : 0;

    internal bool Ready(IReadOnlyList<Tile> tiles)
    {
        var inView = double.IsFinite(ViewportHeight) && Top >= -1 && Bottom - Top >= ArtworkHeight - 1
            && Bottom <= ViewportHeight + 1 && Math.Abs(HorizontalOffset) <= 1 && Math.Abs(ViewportWidth - InnerWidth) <= 1;
        if (!inView || SourceCount != FixtureCount || VisibleCount == 0 || tiles.Count != VisibleCount) return false;

        double right = 0;
        for (var index = 0; index < tiles.Count; index++)
        {
            var tile = tiles[index];
            var aligned = Math.Abs(tile.Width - CardWidth) < 1 && Math.Abs(tile.ArtworkHeight - ArtworkHeight) < 1
                && Math.Abs(tile.Left - index * (CardWidth + Gap)) <= 1 && tile.Left < ViewportWidth
                && (index == 0 || Math.Abs(tile.Left - right - Gap) <= 1);
            if (!tile.Current || tile.Index != index || !aligned) return false;
            right = tile.Left + tile.Width;
        }
        return right >= ViewportWidth - 1;
    }
}
