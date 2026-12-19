namespace Momoka.Shell.Views;

public sealed partial class PlayerPage
{
    /// <summary>
    /// One named part from inside a control's template, or null when the template has not been applied or the
    /// framework has renamed it.
    /// <para>
    /// There is no other way to reach one: a <c>ControlTemplate</c> carries its own namescope, so the page's
    /// <c>FindName</c> cannot see <c>VerticalTrackRect</c>, and <c>GetTemplateChild</c> is the control's own
    /// protected member. Two probes need it — the volume rail's track, the seek slider's three rectangles —
    /// and both are asking about geometry and colour the framework decides, which is exactly the class of
    /// thing no unit test in this repository can reach.
    /// </para>
    /// <para>
    /// Depth-first, first match wins. That the walk really does find template internals is not a
    /// supposition: the <c>--dump-ui</c> tree is built the same way and prints
    /// 「Rectangle x:Name=VerticalTrackRect」 among the volume rail's children.
    /// </para>
    /// </summary>
    private static FrameworkElement? PartNamed(DependencyObject parent, string name)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);

        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);

            if (child is FrameworkElement element && string.Equals(element.Name, name, StringComparison.Ordinal))
                return element;

            if (PartNamed(child, name) is { } found) return found;
        }

        return null;
    }
}
