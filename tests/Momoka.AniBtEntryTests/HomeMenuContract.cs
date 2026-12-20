using Microsoft.UI.Xaml;
using Momoka.Emby;
using Momoka.Shell.Views;

namespace Momoka.Shell.Views;

// Only the realized-card/owner value boundary. MenuRead itself is linked from the real page partial.
public sealed partial class HomePage : FrameworkElement
{
    private EmbySession? _session;
    private IShellActions? _actions;
    private List<PosterCard> _cards = [];
    internal HomePage() { }
    internal HomePage(EmbySession session, IShellActions actions, CardItem card)
    {
        _session = session;
        _actions = actions;
        _cards = [new PosterCard { Card = card }];
    }
    private List<PosterCard> RealisedCards() => _cards;
}
