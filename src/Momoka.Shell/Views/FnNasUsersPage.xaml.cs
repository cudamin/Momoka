using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class FnNasUsersPage : FnNasSessionPage
{
    internal override FnNasUsersViewModel ViewModel { get; } = new();
    private readonly FnNasAdminDialogs _dialogs = new("FnNasUsersConfirmDialog", () => UiText.Translate("取消"));

    public FnNasUsersPage()
    {
        InitializeComponent();

        // Only fixed, index-based choices are localized; selected values keep their original indices.
        for (var index = 0; index < FnNasUserPermission.Items.Count; index++)
            if (FnNasUserPermission.Items[index] is string label) FnNasUserPermission.Items[index] = UiText.Translate(label);
        ViewModel.UseConfirm(_dialogs.For(this));
    }

    private void OnUserClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FnNasUserRow row) ViewModel.Open(row);
    }

    internal override void CloseDialog() => _dialogs.Current?.Hide();
}
