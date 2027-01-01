using Momoka.Emby;
using Momoka.Mpv;

namespace Momoka.Shell.ViewModels;

public sealed partial class PlayerViewModel
{
    private int _interactionVersion;

    private VideoMenuSnapshot<EmbyItem>? _episodeMenuSnapshot;
    private InteractionContext _episodeMenuContext;
    private VideoMenuSnapshot<MediaSource>? _versionMenuSnapshot;
    private InteractionContext _versionMenuContext;
    internal PlayerSelectionMenus SelectionMenus { get; }
    private VideoMenuSnapshot<PlayerMenuNode>? _pictureMenuSnapshot;
    private InteractionContext _pictureMenuContext;
    private int _pictureMenuRequest;

    private void InvalidateMenuInteractions()
    {
        _interactionVersion++;
        _episodeMenuSnapshot = null;
        _versionMenuSnapshot = null;
        SelectionMenus.Invalidate();
        _pictureMenuSnapshot = null;
        _pictureMenuRequest++;
        _menuReadings = new Dictionary<string, string?>();
    }

    private void SelectEpisodeMenu(string value)
    {
        if (_episodeMenuSnapshot is not { } menu || !IsCurrentInteraction(_episodeMenuContext)
            || !menu.TryResolve(value, out var episode)) return;
        _episodeMenuSnapshot = null;
        SwitchEpisode(episode);
    }

    private void SelectVersionMenu(string value)
    {
        if (_versionMenuSnapshot is not { } menu || !IsCurrentInteraction(_versionMenuContext)
            || !menu.TryResolve(value, out var source)) return;
        _versionMenuSnapshot = null;
        SwitchVersion(source);
    }

    private void SelectPictureMenu(string value)
    {
        if (SelectionMenus.TrySelectSpeed(value)) return;
        if (_pictureMenuSnapshot is not { } menu || !IsCurrentInteraction(_pictureMenuContext)
            || !menu.TryResolve(value, out var node)) return;
        _ = RunMenuNodeAsync(node);
    }
}
