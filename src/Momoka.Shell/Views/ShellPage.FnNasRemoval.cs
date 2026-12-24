using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class ShellPage
{
    bool IShellActions.FnNasRemovalAvailable => _services?.GetService<Momoka.Shell.Services.FnNasLibraryRemovalService>() is not null;
    Task<Momoka.FnNas.FnNasRemovalReceipt> IShellActions.RemoveFnNasLibraryItemAsync(Momoka.Emby.EmbySessionScope scope, Momoka.Emby.EmbyItem item,
        IReadOnlyList<Momoka.FnNas.FnNasVersion> versions, string? mediaGuid, CancellationToken cancellationToken) =>
        (_services?.GetService<Momoka.Shell.Services.FnNasLibraryRemovalService>()
            ?? throw new InvalidOperationException("飞牛移出能力尚未附加")).RemoveAsync(scope, item, versions, mediaGuid, cancellationToken);

    void IShellActions.OpenFnNasLibraryFiles(Momoka.Emby.EmbySessionScope scope, Momoka.Emby.EmbyItem item, FrameworkElement owner, Action? changed)
    {
        if (_services?.GetService<Momoka.Shell.Services.FnNasLibraryRemovalService>() is not { } service
            || _services.GetService<Momoka.Emby.EmbySession>() is not { } session || owner.XamlRoot is null) return;
        var dialog = new FnNasLibraryFilesDialog(session, scope.Key, service, item,
            entry => ItemCommands.FnNasMatchFileAsync(scope, this, owner, entry, changed)) { XamlRoot = owner.XamlRoot };
        _ = dialog.ShowAsync();
    }
    void IShellActions.OpenFnNasLibrarySettings(Momoka.Emby.EmbySessionScope scope, Momoka.Emby.EmbyItem item) =>
        ShowSettings(SettingsViewModel.FnNasLibrariesCategory, scope.Key, item.Id);
}
