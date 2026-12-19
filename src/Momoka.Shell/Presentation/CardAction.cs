namespace Momoka.Shell.Presentation;

/// <summary>需求 6：which of the card's hover buttons was pressed.</summary>
public enum CardAction
{
    /// <summary>
    /// Starts the item straight away. In the middle of the artwork, where the eye already is, because
    /// the card body itself opens the detail page (「把播放按钮移动到媒体封面的中心」).
    /// </summary>
    Play,
    Watched,
    Favorite,
    More,
    Details
}
