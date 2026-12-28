using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;

namespace Momoka.Shell.Views;

// Only generated controls and handler invocation endpoints are substituted.
// Constructor, Apply, row values, selection checks, Hide and still flow are production.
public sealed partial class MissingEpisodesDialog
{
    private readonly ListView List = new();
    private readonly TextBlock Summary = new();
    private readonly FrameworkElement Filters = new();
    private readonly ToggleSwitch SpecialsSwitch = new();
    private readonly ToggleSwitch UnairedSwitch = new();

    private void InitializeComponent()
    {
        SpecialsSwitch.Toggled += OnToggled;
        UnairedSwitch.Toggled += OnToggled;
    }

    internal IReadOnlyList<MissingEpisodeRow> Rows => _rows;
    internal object? ListSource => List.ItemsSource;
    internal Visibility ListVisibility => List.Visibility;
    internal string SummaryText => Summary.Text;
    internal TextBlock Heading => Summary;
    internal void InvokeMoviePilot(EmbyItem episode) => OnSearchMoviePilot(new Button { Tag = episode }, new RoutedEventArgs());
    internal void InvokeAniBt(EmbyItem episode) => OnSearchAniBt(new Button { Tag = episode }, new RoutedEventArgs());
    internal void SetFilters(bool specials, bool unaired)
    {
        SpecialsSwitch.IsOn = specials;
        UnairedSwitch.IsOn = unaired;
    }
    internal Task<byte[]?> Fetch(ArtworkRef artwork) => _fetch(artwork, CancellationToken.None);
}

// 这里只记录生产控件对动画边界的调用。时钟由 UiMotionTests 覆盖，实屏走 anibt。
internal static class HomeMotion
{
    internal static bool AnimationsEnabled { get; set; } = true;
    internal static void RevealSection(TextBlock target, int duration, double distance) =>
        target.Entrances.Add((target.Text, duration, distance));
    internal static void Stop(TextBlock target) => target.Stops++;
}
