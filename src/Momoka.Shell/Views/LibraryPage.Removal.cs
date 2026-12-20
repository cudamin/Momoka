using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Emby;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

public sealed partial class LibraryPage
{
    private Action<CardItem>? CaptureResumeRemoval()
    {
        if (_request?.Row != HomeLayout.HomeRowTarget.Resume) return null;
        var token = ViewModel.QueryToken;
        return card => _ = RefreshResumeAsync(card, token);
    }

    private async Task RefreshResumeAsync(CardItem card, CancellationToken query)
    {
        if (_released || !ViewModel.QueryCurrent(query)) return;
        var motion = new ResumeRemoval(CardWall, ViewModel.Cards,
            () => DescendantsOf(CardWall).OfType<UserControl>().Where(view => view is PosterCard or EpisodeRow));
        var removed = await ViewModel.RefreshResumeAsync(card, query, token => motion.LeaveAsync(card, token)).ConfigureAwait(true);
        if (!removed || _released || !ViewModel.QueryCurrent(query)) return;
        motion.Complete(() =>
        {
            var next = DescendantsOf(Toolbar).OfType<Control>()
                .FirstOrDefault(control => control.Visibility == Visibility.Visible && control.IsEnabled && control.IsTabStop);
            if (next?.Focus(FocusState.Keyboard) == true) return;
            CardWall.Focus(FocusState.Keyboard);
        });
        PumpIfShort();
    }
}
