namespace Momoka.Configuration;

/// <summary>主页媒体库封面的客户端显示预设；存储、设置选项和绘制共用同一组标识。</summary>
public static class HomeLibraryCoverPresets
{
    public const string Stack = "stack";
    public const string Wall = "wall";
    public const string Gradient = "gradient";
    public const string FilmDrift = "film-drift";
    public const string Aurora = "aurora";

    // 胶片按格子的逻辑宽度预缩小，避免倾斜移动时每帧直接从大图跳采细节。
    public const int FilmFrameWidth = 41;

    public static int TileWidth(string? preset, int cardWidth) =>
        Math.Min(cardWidth, preset == FilmDrift ? FilmFrameWidth : 130);

    // 已退役的 diagonal 与空值、未知值一并回到叠卡，旧配置不阻塞启动。
    public static string Normalize(string? value) => value switch
    {
        Stack or Wall or Gradient or FilmDrift or Aurora => value,
        _ => Stack
    };

    /// <summary>纯文字和山海流光由客户端绘制，不需要读取服务器或订阅海报。</summary>
    public static bool RequiresArtwork(string? value) => value is Stack or Wall or FilmDrift;
}
