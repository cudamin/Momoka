namespace Momoka.Shell.Views;

public sealed partial class DetailPage
{
    internal PlaybackReturnReading PlaybackReturnReading() => new(Body.VerticalOffset, Body.ScrollableHeight,
        Body.ExtentHeight, Body.ViewportHeight, (Body.Content as FrameworkElement)?.ActualHeight ?? 0,
        ViewModel.Busy, ViewModel.IsReady, _revealScrollTarget,
        _revealScrollTarget is null ? -1 : Environment.TickCount64 - _revealArmedAt,
        Body.State.ToString(), FocusManager.GetFocusedElement(XamlRoot)?.GetType().Name,
        ViewModel.EpisodeShelf?.Cards.Count ?? 0, _revealScrollCorrelation, _revealRequestedOffset);
}
