using Momoka.MoviePilot;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Views;

/// <summary>资源结果和字幕搜索共用保存位置选择器，保留手动输入以及空路径使用服务器默认值的语义。</summary>
internal static class MoviePilotSubtitlePathDialog
{
    internal static async Task<string?> ShowAsync(FrameworkElement owner, MoviePilotService service,
        IReadOnlyList<string> paths, CancellationToken token)
    {
        if (owner.XamlRoot is not { } root || token.IsCancellationRequested) return null;
        var path = new ComboBox
        {
            Header = UiText.Translate("服务器保存路径"),
            IsEditable = true,
            PlaceholderText = UiText.Translate("留空使用 MoviePilot 默认路径")
        };
        AutomationProperties.SetAutomationId(path, "SubtitleSavePath");
        foreach (var value in paths) path.Items.Add(value);
        var dialog = new ContentDialog
        {
            Style = (Style)Application.Current.Resources["EgPosterDialogStyle"],
            XamlRoot = root,
            Title = UiText.Translate("下载字幕"),
            PrimaryButtonText = UiText.Translate("下载"),
            CloseButtonText = UiText.Translate("取消"),
            DefaultButton = ContentDialogButton.Close,
            Content = path,
            RequestedTheme = owner.ActualTheme
        };
        DialogControls.Apply(dialog);
        var dispatcher = owner.DispatcherQueue;
        using var cancelled = token.Register(() => dispatcher.TryEnqueue(() => dialog.Hide()));
        var result = await MoviePilotDialog.ShowAsync(dialog, service);
        return result == ContentDialogResult.Primary && !token.IsCancellationRequested ? path.Text : null;
    }
}
