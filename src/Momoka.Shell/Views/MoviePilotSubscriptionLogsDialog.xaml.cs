using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using Windows.Storage.Pickers;

namespace Momoka.Shell.Views;

/// <summary>Shows one subscription's raw execution log and saves its ZIP archive.</summary>
public sealed partial class MoviePilotSubscriptionLogsDialog : ContentDialog
{
    private readonly MoviePilotService _service;
    private readonly MoviePilotSubscription _subscription;
    private readonly Func<bool> _owns;
    private bool _closed;

    public MoviePilotSubscriptionLogsViewModel ViewModel { get; } = new();
    public string SubscriptionTitle { get; }
    public bool RefreshEnabled => IsLive && !ViewModel.Busy;
    public bool SaveEnabled => IsLive && !ViewModel.Busy;

    private MoviePilotSubscriptionLogsDialog(XamlRoot root, ElementTheme theme, MoviePilotService service,
        MoviePilotSubscription subscription, Func<bool> owns)
    {
        InitializeComponent();
        XamlRoot = root;
        RequestedTheme = theme;
        Title = UiText.Translate("订阅执行日志");
        RefreshSubscriptionLog.Content = UiText.Translate("重新连接实时日志");
        SaveSubscriptionLogArchive.Content = UiText.Translate("下载 ZIP 日志");
        CloseButtonText = UiText.Translate("关闭订阅弹窗");
        _service = service;
        _subscription = subscription;
        _owns = owns;
        SubscriptionTitle = subscription.Media.Display;
        AutomationProperties.SetAutomationId(this, "SubscriptionLogDialog");
        ViewModel.Attach(service, subscription, owns);
        ViewModel.PropertyChanged += (_, _) => Synchronize();
        Closed += (_, _) => Invalidate();
        Synchronize();
    }

    internal static async Task ShowAsync(FrameworkElement owner, MoviePilotSubscription subscription,
        MoviePilotService service, Func<bool> owns)
    {
        if (owner.XamlRoot is not { } root || !owns() || !service.Available || !service.IsCurrentSubscription(subscription)) return;
        var dialog = new MoviePilotSubscriptionLogsDialog(root, owner.ActualTheme, service, subscription, owns);
        void InvalidateOnUnload(object sender, RoutedEventArgs args) => dialog.Invalidate();
        void AvailabilityChanged(object? sender, EventArgs args)
        {
            if (service.Available && service.IsCurrentSubscription(subscription) && owns()) return;
            owner.DispatcherQueue.TryEnqueue(dialog.Invalidate);
        }
        owner.Unloaded += InvalidateOnUnload;
        service.AvailabilityChanged += AvailabilityChanged;
        try
        {
            if (!dialog.IsLive) return;
            _ = dialog.ViewModel.LoadAsync();
            await MoviePilotDialog.ShowAsync(dialog, service);
        }
        finally
        {
            service.AvailabilityChanged -= AvailabilityChanged;
            owner.Unloaded -= InvalidateOnUnload;
            dialog.Invalidate();
        }
    }

    private bool IsLive => !_closed && ViewModel.OwnsCurrentConnection && _service.Available
        && _service.IsCurrentSubscription(_subscription) && _owns();

    private void Synchronize()
    {
        LogSubscriptionTitle.Text = SubscriptionTitle;
        SubscriptionLogText.Text = ViewModel.LogText;
        LogProgress.Visibility = ViewModel.BusyVisibility;
        RefreshSubscriptionLog.IsEnabled = IsLive && !ViewModel.Busy;
        SaveSubscriptionLogArchive.IsEnabled = IsLive && !ViewModel.Busy;
        LogNotice.IsOpen = ViewModel.NoticeOpen;
        LogNotice.Visibility = ViewModel.NoticeVisibility;
        LogNotice.Severity = ViewModel.NoticeSeverity;
        LogNotice.Title = UiText.Translate(ViewModel.NoticeTitle ?? "");
        LogNotice.Message = UiText.Translate(ViewModel.NoticeMessage ?? "");
    }

    private void OnRefresh(object sender, RoutedEventArgs args)
    {
        if (IsLive) _ = ViewModel.RefreshAsync();
    }

    private async void OnSaveArchive(object sender, RoutedEventArgs args)
    {
        try
        {
            if (!IsLive || XamlRoot is not { } root
                || root.ContentIslandEnvironment.AppWindowId is not { Value: not 0 } windowId) return;
            var picker = new FileSavePicker { SuggestedFileName = $"MoviePilot-subscription-{_subscription.Id}-logs.zip" };
            picker.FileTypeChoices.Add(UiText.Translate("ZIP 压缩包"), [".zip"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, Win32Interop.GetWindowFromWindowId(windowId));
            var file = await picker.PickSaveFileAsync();
            if (file is null || !IsLive) return;
            var bytes = await ViewModel.LoadArchiveAsync();
            if (bytes is null || !IsLive) return;
            await Windows.Storage.FileIO.WriteBytesAsync(file, bytes);
            if (IsLive) ViewModel.NotifyArchiveSaved();
        }
        catch (Exception)
        {
            if (IsLive) ViewModel.NotifyArchiveSaveFailed();
        }
    }

    private void Invalidate()
    {
        if (_closed) return;
        _closed = true;
        ViewModel.Cancel();
        Hide();
    }
}
