namespace Momoka.Infrastructure;

/// <summary>
/// 悬停预览摆在哪儿（2026-11-12 用户令「从中心向两边扩散」）。
/// <para>
/// 横向、纵向都以封面中心为原点：面板比封面大，向两边各长出同样多的一段。只做这一件事的话，靠边的卡片
/// 会把面板顶出窗口 —— 所以再把它夹回窗口里，夹的代价只是那一边少长一点。
/// </para>
/// <para>
/// 这里放纯算术而不是写在视图里：窗口宽窄、卡片在货架里的位置、面板比窗口还宽这几种情形，真机上很难
/// 一个个摆出来看，而算错一格就是「面板半个身子在窗外」。Shell 那边只把卡片的位置和窗口的尺寸递进来，
/// 拿两个偏移交给 Popup。
/// </para>
/// </summary>
public static class CardPreviewPlacement
{
    /// <summary>
    /// 影视条目的缩略图高宽比：宽是高的两倍。竖版海报裁进这个框，取的是商店那块宽条的形状。
    /// 不是 16:9 —— 400 宽的面板配 16:9 的图有 225 高，整块预览压住了两排货架；2:1 的图仍然认得出
    /// 是一格画面，面板却矮了四十像素。
    /// <para>
    /// 音乐专辑例外：专辑封面本身就是 1:1 的正方形（2026-11-24 用户令「音乐专辑都是正方形的，
    /// 下面都被裁切了」），再塞进 2:1 只会上下各裁一条。专辑改用 <see cref="SquareMediaHeight"/>，
    /// 面板也相应收窄成 <see cref="AlbumPreviewWidth"/>。
    /// </para>
    /// </summary>
    public const double WideRatio = 0.5;

    /// <summary>音乐专辑的悬停面板宽。比影视的 400 窄，配正方形封面才不至于高过一屏。</summary>
    public const double AlbumPreviewWidth = 360;

    public const double PreviewMargin = 12;

    /// <summary>一般面板宽 400，专辑收窄以容纳方图。窄窗先让出两侧边距，至少保留 300。</summary>
    public static double PanelWidth(double windowWidth, bool album) =>
        Math.Min(album ? AlbumPreviewWidth : 400, Math.Max(300, windowWidth - (PreviewMargin * 2)));

    /// <summary>面板宽 <paramref name="width"/> 时那块影视缩略图该多高。</summary>
    public static double MediaHeight(double width) => width <= 0 ? 0 : Math.Round(width * WideRatio);

    /// <summary>专辑那块缩略图是正方形：面板内容有多宽，图就多高，不再上下裁切。</summary>
    public static double SquareMediaHeight(double width) => width <= 0 ? 0 : width;

    /// <summary>
    /// 面板左沿相对卡片左沿的偏移：先按「面板中心对卡片中心」算，再夹进窗口左右各留
    /// <paramref name="margin"/> 的范围。
    /// </summary>
    /// <param name="cardLeft">卡片左沿在窗口内容里的横坐标。</param>
    /// <param name="cardWidth">卡片当前的宽。</param>
    /// <param name="panelWidth">面板的宽。</param>
    /// <param name="windowWidth">窗口内容的宽。</param>
    /// <param name="margin">面板与窗口边缘至少留出的距离。</param>
    public static double Horizontal(double cardLeft, double cardWidth, double panelWidth, double windowWidth,
        double margin) => Offset(cardLeft, cardWidth, panelWidth, windowWidth, margin);

    /// <summary>
    /// 面板上沿相对封面上沿的偏移：上下以封面中心对齐，空间不足时夹回窗口边界。
    /// </summary>
    /// <param name="cardTop">卡片上沿在窗口内容里的纵坐标。</param>
    /// <param name="cardHeight">封面当前的高，不包含下方标题。</param>
    /// <param name="panelHeight">面板量出来的高。</param>
    /// <param name="windowHeight">窗口内容的高。</param>
    /// <param name="margin">面板与窗口边缘至少留出的距离。</param>
    public static double Vertical(double cardTop, double cardHeight, double panelHeight, double windowHeight, double margin)
        => Offset(cardTop, cardHeight, panelHeight, windowHeight, margin);

    private static double Offset(double start, double card, double panel, double window, double margin)
    {
        if (panel <= 0 || window <= 0) return 0;

        var wanted = start + ((card - panel) / 2);
        // 两边都夹不住时让左沿或上沿可见。
        var highest = Math.Max(margin, window - margin - panel);
        return Math.Clamp(wanted, margin, highest) - start;
    }
}
