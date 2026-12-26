using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>每页独占一份。媒体库的已移除文件窗口与管理确认框共用同一个弹窗位置。</summary>
internal sealed class FnNasAdminDialogs(string automationId, Func<string>? closeText = null)
{
    internal ContentDialog? Current { get; set; }

    internal ConfirmRequest For(FrameworkElement owner) => async (title, message, primary) =>
    {
        if (Current is not null || owner.XamlRoot is not { } root) return false;
        var dialog = new ContentDialog
        {
            Style = (Style)Application.Current.Resources["EgPosterDialogStyle"],
            XamlRoot = root,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 },
            PrimaryButtonText = primary,
            CloseButtonText = closeText?.Invoke() ?? "取消",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light
        };
        AutomationProperties.SetAutomationId(dialog, automationId);
        Current = dialog;
        try { return await dialog.ShowAsync() == ContentDialogResult.Primary; }
        finally { Current = null; }
    };
}
