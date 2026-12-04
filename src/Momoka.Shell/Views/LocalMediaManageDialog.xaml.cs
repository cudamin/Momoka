using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class LocalMediaManageDialog : ContentDialog
{
    private TaskCompletionSource<bool>? _confirmation;
    private bool _writing;
    private bool _releasing;

    public LocalMediaViewModel ViewModel { get; }

    internal LocalMediaManageDialog(LocalMediaViewModel viewModel, XamlRoot root)
    {
        ViewModel = viewModel;
        InitializeComponent();
        XamlRoot = root;
        FitPanel();
        Opened += OnOpened;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    public static Visibility HideWhen(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    private void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        XamlRoot.Changed += OnRootChanged;
        FitPanel();
        FocusAction();
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => FitPanel();

    private void FitPanel()
    {
        var size = XamlRoot.Size;
        ManageRoot.Width = Math.Clamp(size.Width - 104, 260, 800);
        ManageRoot.Height = Math.Clamp(size.Height - 174, 230, 580);
        LocalMediaCorrection.MaxHeight = Math.Min(220, ManageRoot.Height * 0.47);
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (_writing && !_releasing)
        {
            args.Cancel = true;
            return;
        }
        ViewModel.Stop();
        CompleteConfirmation(false);
    }

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        XamlRoot.Changed -= OnRootChanged;
        ViewModel.CurrentRow = null;
    }

    internal void Release()
    {
        _releasing = true;
        Hide();
    }

    internal Task<bool> ConfirmAsync(string message)
    {
        if (_releasing || _confirmation is not null) return Task.FromResult(false);
        _confirmation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConfirmationText.Text = message;
        ManageBody.Visibility = Visibility.Collapsed;
        ConfirmationBody.Visibility = Visibility.Visible;
        ConfirmationCancel.Focus(FocusState.Programmatic);
        return _confirmation.Task;
    }

    internal void CancelConfirmation() => CompleteConfirmation(false);

    private void CompleteConfirmation(bool accept)
    {
        if (_confirmation is not { } completion) return;
        _confirmation = null;
        _writing = accept;
        ConfirmationBody.Visibility = Visibility.Collapsed;
        ManageBody.Visibility = Visibility.Visible;
        ConfirmationText.Text = "";
        completion.TrySetResult(accept);
    }

    private void OnCancelConfirmation(object sender, RoutedEventArgs args) => CompleteConfirmation(false);
    private void OnAcceptConfirmation(object sender, RoutedEventArgs args) => CompleteConfirmation(true);
    private async void OnScan(object sender, RoutedEventArgs args) => await ViewModel.ScanAsync();
    private void OnStop(object sender, RoutedEventArgs args) => ViewModel.Stop();

    private async void OnApply(object sender, RoutedEventArgs args)
    {
        try { await ViewModel.ApplyAsync(); }
        finally
        {
            _writing = false;
            if (!_releasing && IsLoaded) FocusAction();
        }
    }

    private void FocusAction()
    {
        if (LocalMediaApply.Visibility == Visibility.Visible)
            LocalMediaApply.Focus(FocusState.Programmatic);
        else if (LocalMediaScan.Visibility == Visibility.Visible && LocalMediaScan.IsEnabled)
            LocalMediaScan.Focus(FocusState.Programmatic);
        else LocalMediaAttentionOnly.Focus(FocusState.Programmatic);
    }

    private void OnCorrectFile(object sender, RoutedEventArgs args)
    {
        if (ViewModel.Busy || !ViewModel.ProviderReady
            || sender is not FrameworkElement { Tag: LocalMediaRow row } || row.Attempted) return;
        ViewModel.CurrentRow = row;
        LocalMediaSearchText.Focus(FocusState.Programmatic);
    }

    private void OnCloseCorrection(object sender, RoutedEventArgs args)
    {
        ViewModel.CurrentRow = null;
        LocalMediaFiles.Focus(FocusState.Programmatic);
    }

    private async void OnSearch(object sender, RoutedEventArgs args) => await ViewModel.SearchAsync();
    private async void OnUpdatePreview(object sender, RoutedEventArgs args) => await ViewModel.CorrectAsync();

    private async void OnRetryRecognition(object sender, RoutedEventArgs args)
    {
        if (_releasing || ViewModel.Busy || sender is not FrameworkElement { Tag: LocalMediaRow row } || !row.CanRetry) return;
        try { await ViewModel.RetryRecognitionAsync(row); }
        catch (OperationCanceledException) { /* Leaving the dialog needs no failure notice. */ }
        catch (Exception)
        {
            if (!_releasing) ViewModel.Notice = UiText.Translate("无法重试识别，请检查识别服务配置后重试。");
        }
    }
}
