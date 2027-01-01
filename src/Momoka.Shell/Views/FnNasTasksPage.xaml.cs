using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class FnNasTasksPage : FnNasSessionPage
{
    internal override FnNasTasksViewModel ViewModel { get; } = new();

    public FnNasTasksPage() => InitializeComponent();
}
