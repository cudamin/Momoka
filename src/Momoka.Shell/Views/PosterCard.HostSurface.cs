namespace Momoka.Shell.Views;

public sealed partial class PosterCard
{
    private static readonly string[] HostStates = ["Normal", "PointerOver", "Pressed"];

    private bool HostSurfaceIsTransparent()
    {
        if (Up<Button>(this) is not { } host || HostPresenter(host) is not { } presenter)
            return false;

        var group = VisualStateManager.GetVisualStateGroups(presenter)
            .FirstOrDefault(value => value.Name == "CommonStates");
        if (group is null) return false;
        var previous = group.CurrentState?.Name ?? "Normal";

        try
        {
            foreach (var state in HostStates)
            {
                if (!VisualStateManager.GoToState(host, state, false)) return false;
                host.UpdateLayout();
                if (group.CurrentState?.Name != state || !Transparent(presenter.Background)) return false;
            }

            return Transparent(host.Background);
        }
        finally
        {
            VisualStateManager.GoToState(host, previous, false);
        }

        static bool Transparent(Brush? brush) => brush is null or SolidColorBrush { Color.A: 0 };
    }

    private static ContentPresenter? HostPresenter(Button host)
    {
        host.ApplyTemplate();
        return VisualTreeHelper.GetChildrenCount(host) > 0
            ? VisualTreeHelper.GetChild(host, 0) as ContentPresenter
            : null;
    }
}
