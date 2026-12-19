using System.Collections.ObjectModel;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

public sealed class UpcomingDay(DateOnly? date, string title, int cardWidth)
{
    public DateOnly? Date { get; } = date;
    public string Title { get; } = title;
    public int CardWidth { get; } = cardWidth;
    public double RowHeight => LibraryUpcoming.RowHeight(CardWidth);
    public ObservableCollection<CardItem> Cards { get; } = [];

    internal void UpdateCards(IReadOnlyList<CardItem> desired) => UpcomingListDiff.Apply(Cards, desired);
}
