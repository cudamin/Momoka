namespace Momoka.Shell.Views;

public sealed partial class ShellPage
{
    private void CloseMoviePilotSearch()
    {
        _moviePilotSubtitleLookup?.Cancel();
        MoviePilotSearch.Hide();
    }

    private void SyncMoviePilotSearchModal()
    {
        // Disable one parent without replacing any child control's local state or binding.
        SearchBackground.IsEnabled = !Starting && !MoviePilotSearch.IsOpen;
        ReportTitleBarHoles();
    }
}
