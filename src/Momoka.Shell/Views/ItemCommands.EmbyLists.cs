using Momoka.Emby;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>
/// 「从这里播放」在页面这一侧的列表上下文来源：媒体库页按当前网格（推荐页三排拼成一份），
/// 详情页按屏上那一排集卡片。单独一份 partial 是为了让离线夹具只编译动作本身（ItemCommands.Emby.cs），
/// 不必把两个页面的视图模型一起拖进来。
/// </summary>
internal static partial class ItemCommands
{
    /// <summary>媒体库页：推荐页三排拼成一份，其余页面就是当前网格的 Cards。</summary>
    internal static IReadOnlyList<EmbyItem>? PlayFromHere(LibraryViewModel viewModel, CardItem card) =>
        PlayFromHere(viewModel.IsRecommendedPage
            ? viewModel.RecommendedShelves.SelectMany(shelf => shelf.Cards)
            : viewModel.Cards, card);

    /// <summary>详情页：屏上那一排集卡片；条目不在集列表里（电影/剧/季本身）就没有这一条。</summary>
    internal static IReadOnlyList<EmbyItem>? PlayFromHere(DetailViewModel viewModel, CardItem card) =>
        viewModel.EpisodeShelf?.Cards is { } cards ? PlayFromHere(cards, card) : null;
}
