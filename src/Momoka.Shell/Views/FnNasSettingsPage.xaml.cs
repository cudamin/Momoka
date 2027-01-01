using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class FnNasSettingsPage : FnNasSessionPage
{
    internal override FnNasSettingsViewModel ViewModel { get; } = new();
    private readonly FnNasAdminDialogs _dialogs = new("FnNasSettingsConfirmDialog");

    public FnNasSettingsPage()
    {
        InitializeComponent();
        ViewModel.UseConfirm(_dialogs.For(this));
    }

    internal override void CloseDialog() => _dialogs.Current?.Hide();
}
