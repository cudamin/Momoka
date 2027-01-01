using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class FnNasPreferencesPage : FnNasSessionPage
{
    internal override FnNasPreferencesViewModel ViewModel { get; } = new();

    public FnNasPreferencesPage() => InitializeComponent();
}
