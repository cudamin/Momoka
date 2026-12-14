using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class FnNasLibrariesPage
{
    private async void OnRemovedFiles(object sender, RoutedEventArgs e)
    {
        if (_dialogs.Current is not null || XamlRoot is null || sender is not Button { Tag: FnNasLibraryRow row }
            || row.Category == "IPTV" || ViewModel.RemovalContext() is not { } context) return;
        var dialog = new FnNasRemovedFilesDialog(context.Session, context.SourceKey, context.Service, row.Id, row.Name)
        { XamlRoot = XamlRoot };
        _dialogs.Current = dialog;
        try { await dialog.ShowAsync(); }
        catch (Exception error)
        {
            ViewModel.ReportRemovalFailure(error);
            dialog.ViewModel.Dispose();
        }
        finally { _dialogs.Current = null; }
    }
}
