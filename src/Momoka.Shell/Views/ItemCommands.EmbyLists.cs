using Momoka.Emby;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>卡片从所在行开始播放。推荐页和主页各行独立，聚合库不跨账号组队。</summary>
internal static partial class ItemCommands
{
    internal static IReadOnlyList<EmbyItem>? PlayFromHere(LibraryViewModel viewModel, CardItem card) =>
        viewModel.IsRecommendedPage ? ShelfTail(viewModel.RecommendedShelves, card) : PlayFromHere(viewModel.Cards, card);

    internal static IReadOnlyList<EmbyItem>? PlayFromHere(DetailViewModel viewModel, CardItem card) =>
        ShelfTail([viewModel.EpisodeShelf, viewModel.SimilarShelf], card);

    internal static IReadOnlyList<EmbyItem>? PlayFromHere(HomeViewModel viewModel, CardItem card) =>
        ShelfTail(viewModel.Shelves, card);

    internal static IReadOnlyList<EmbyItem>? PlayFromHere(PersonViewModel viewModel, CardItem card) =>
        ShelfTail([viewModel.MovieShelf, viewModel.EpisodeShelf], card);

    private static IReadOnlyList<EmbyItem>? ShelfTail(IEnumerable<CardShelf?> shelves, CardItem card) =>
        shelves.FirstOrDefault(shelf => shelf?.Cards.Contains(card) == true)?.Cards.PlaybackTail(card);
}
