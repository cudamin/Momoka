using Momoka.Emby;

namespace Momoka.Shell.Views;

/// <summary>
/// 媒体库批量栏菜单项的文案与图标字形。独立于 <see cref="LibraryPage"/> 类型族（热点类型行数预算），
/// 页面只按 <see cref="ItemCommand"/> 取显示文本。
/// </summary>
internal static class LibraryBatchMenuText
{
    public static string Label(ItemCommand command) => command switch
    {
        ItemCommand.Play => "立即播放",
        ItemCommand.PlayFromBeginning => "从头播放",
        ItemCommand.Shuffle => "随机播放",
        ItemCommand.MarkPlayed => "标记为已看",
        ItemCommand.MarkUnplayed => "标记为未看",
        ItemCommand.Favorite => "添加收藏",
        ItemCommand.Unfavorite => "取消收藏",
        ItemCommand.AddToCollection => "加入合集…",
        ItemCommand.AddToPlaylist => "加入播放列表…",
        ItemCommand.Delete => "删除…",
        ItemCommand.ResetMetadata => "移除识别…",
        ItemCommand.RefreshMetadata => "刷新元数据…",
        ItemCommand.ScanLibraryFiles => "扫描媒体库文件",
        ItemCommand.RemoveFromCollection => "移出当前合集",
        _ => throw new ArgumentOutOfRangeException(nameof(command))
    };

    public static string Glyph(ItemCommand command) => command switch
    {
        ItemCommand.Play or ItemCommand.PlayFromBeginning => "\uE768",
        ItemCommand.Shuffle => "\uE8B1",
        ItemCommand.AddToCollection or ItemCommand.AddToPlaylist => "\uE8F4",
        ItemCommand.Favorite or ItemCommand.Unfavorite => "\uEB52",
        ItemCommand.MarkPlayed or ItemCommand.MarkUnplayed => "\uE73E",
        ItemCommand.Delete => "\uE74D",
        ItemCommand.ResetMetadata => "\uE8E4",
        _ => "\uE72C"
    };
}
