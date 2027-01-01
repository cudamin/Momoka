using Momoka.Emby;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>卡片从所在行开始播放。推荐页和主页各行独立，聚合库不跨账号组队。</summary>
internal static partial class ItemCommands
{
    internal static IEnumerable<EmbyItem>? PlayFromHere(LibraryViewModel viewModel, CardItem card) =>
        viewModel.IsRecommendedPage ? ShelfTail(viewModel.RecommendedShelves, card) : PlayFromHere(viewModel.Cards, card);

    internal static IEnumerable<EmbyItem>? PlayFromHere(DetailViewModel viewModel, CardItem card) =>
        ShelfTail([viewModel.EpisodeShelf, viewModel.SimilarShelf], card);

    internal static IEnumerable<EmbyItem>? PlayFromHere(HomeViewModel viewModel, CardItem card) =>
        ShelfTail(viewModel.Shelves, card);

    internal static IEnumerable<EmbyItem>? PlayFromHere(PersonViewModel viewModel, CardItem card) =>
        ShelfTail([viewModel.MovieShelf, viewModel.EpisodeShelf], card);

    private static IEnumerable<EmbyItem>? ShelfTail(IEnumerable<CardShelf?> shelves, CardItem card) =>
        shelves.Select(shelf => shelf?.Cards.PlaybackTail(card)).FirstOrDefault(tail => tail is not null);
}
