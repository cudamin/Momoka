namespace Momoka.Shell.Presentation;

internal static class EpisodeGroupPaging
{
    // 视口最右处未必正好对齐一张卡。向前取该偏移之前的卡首，向后取之后的卡首。
    // 容忍布局舍入，否则回到整卡位置时可能仍需再点一次才能继续向前。
    internal const double Tolerance = 0.5;

    internal static double Target(double offset, double maximum, double pitch, bool forward)
    {
        if (maximum <= Tolerance || pitch <= 0) return 0;
        var index = forward ? Math.Floor((offset + Tolerance) / pitch) + 1
            : Math.Ceiling((offset - Tolerance) / pitch) - 1;
        return Math.Clamp(index * pitch, 0, maximum);
    }
}
