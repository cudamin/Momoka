using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.Plex;

namespace Momoka.Shell.Views;

/// <summary>
/// Plex 封面菜单专属的程序化弹窗：加入播放列表（只列可编辑的视频列表）与只读「媒体信息」。
/// 不新增 XAML 类型，也不在弹窗里放入任何带 Plex 令牌的地址。
/// </summary>
internal static class PlexMenuDialogs
{
    internal sealed record PlexPlaylistChoice(string? PlaylistId, string? NewName);

    internal static async Task<PlexPlaylistChoice?> PlaylistAsync(FrameworkElement owner,
        IReadOnlyList<EmbyItem> playlists, CancellationToken cancellationToken)
    {
        var list = new ComboBox
        {
            Name = "PlexPlaylist",
            Header = "播放列表",
            DisplayMemberPath = "Name",
            ItemsSource = playlists,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var name = new TextBox
        {
            Name = "PlexPlaylistName",
            Header = "新建播放列表",
            PlaceholderText = "输入名称以新建"
        };
        var panel = new StackPanel { Spacing = (double)Application.Current.Resources["EgSpaceM"] };
        DialogControls.Apply(panel);
        panel.Children.Add(new TextBlock
        {
            Text = "把这一项加入已有视频播放列表，或新建一个视频播放列表。",
            Style = (Style)Application.Current.Resources["EgPanelHintStyle"]
        });
        if (playlists.Count > 0) panel.Children.Add(list);
        panel.Children.Add(name);
        var dialog = Create(owner, "加入播放列表", "添加", panel);
        var updating = false;
        void Validate() => dialog.IsPrimaryButtonEnabled = list.SelectedItem is EmbyItem || !string.IsNullOrWhiteSpace(name.Text);
        list.SelectionChanged += (_, _) =>
        {
            if (updating) return;
            updating = true;
            if (list.SelectedItem is not null) name.Text = "";
            updating = false;
            Validate();
        };
        name.TextChanged += (_, _) =>
        {
            if (updating) return;
            updating = true;
            if (!string.IsNullOrWhiteSpace(name.Text)) list.SelectedItem = null;
            updating = false;
            Validate();
        };
        Validate();
        using var registration = LibraryBatchDialogs.CancelDialog(owner, dialog, cancellationToken);
        if (cancellationToken.IsCancellationRequested || await dialog.ShowAsync() != ContentDialogResult.Primary
            || cancellationToken.IsCancellationRequested) return null;
        return list.SelectedItem is EmbyItem chosen
            ? new(chosen.Id, null)
            : new(null, name.Text.Trim());
    }

    internal static async Task MediaInfoAsync(FrameworkElement owner, string itemName, PlexMediaInfo info,
        CancellationToken cancellationToken)
    {
        var panel = new StackPanel { Spacing = (double)Application.Current.Resources["EgSpaceM"] };
        panel.Children.Add(new TextBlock
        {
            Name = "PlexMediaInfoTitle",
            Text = itemName,
            Style = (Style)Application.Current.Resources["EgPanelRowHeadingStyle"],
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(new TextBlock
        {
            Name = "PlexMediaInfoSummary",
            Text = info.Versions.Count == 0
                ? "服务器没有返回可显示的媒体版本"
                : $"共 {info.Versions.Count} 个版本 · {info.PartCount} 个文件分段",
            Style = (Style)Application.Current.Resources["EgPanelHintStyle"]
        });

        for (var index = 0; index < info.Versions.Count; index++)
        {
            var version = info.Versions[index];
            var block = new StackPanel { Spacing = 6 };
            block.Children.Add(new TextBlock
            {
                Name = "PlexMediaInfoVersion",
                Text = $"版本 {index + 1} · {VersionLine(version)}",
                Style = (Style)Application.Current.Resources["EgPanelGroupHeadingStyle"],
                TextWrapping = TextWrapping.Wrap
            });
            if (version.Parts.Count == 0)
            {
                block.Children.Add(new TextBlock { Text = "该版本没有返回分段文件", Style = (Style)Application.Current.Resources["EgPanelHintStyle"] });
            }
            for (var partIndex = 0; partIndex < version.Parts.Count; partIndex++)
            {
                var part = version.Parts[partIndex];
                block.Children.Add(new TextBlock
                {
                    Name = "PlexMediaInfoPart",
                    Text = $"分段 {partIndex + 1}/{version.Parts.Count}：{PartLine(part)}",
                    TextWrapping = TextWrapping.Wrap,
                    Style = (Style)Application.Current.Resources["EgBodyStyle"],
                    IsTextSelectionEnabled = true
                });
                foreach (var track in part.Streams)
                {
                    block.Children.Add(new TextBlock
                    {
                        Name = "PlexMediaInfoTrack",
                        Text = $"{track.Kind}：{track.Title}",
                        Style = (Style)Application.Current.Resources["EgCaptionStyle"],
                        Margin = new Thickness(16, 0, 0, 0),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
            }
            panel.Children.Add(block);
        }

        var dialog = new ContentDialog
        {
            XamlRoot = owner.XamlRoot,
            Title = "媒体信息",
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light,
            Style = (Style)Application.Current.Resources["EgPosterDialogStyle"],
            Content = new ScrollViewer
            {
                Padding = DialogControls.ScrollBarLane,
                Content = panel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = 480
            }
        };
        dialog.Resources["ContentDialogMaxWidth"] = 560d;
        using var registration = LibraryBatchDialogs.CancelDialog(owner, dialog, cancellationToken);
        if (cancellationToken.IsCancellationRequested) return;
        await dialog.ShowAsync();
    }

    private static ContentDialog Create(FrameworkElement owner, string title, string primary, FrameworkElement content)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = owner.XamlRoot,
            Title = title,
            PrimaryButtonText = primary,
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light,
            Style = (Style)Application.Current.Resources["EgPosterDialogStyle"],
            Content = new ScrollViewer
            {
                Padding = DialogControls.ScrollBarLane,
                Content = content,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = 480
            }
        };
        dialog.Resources["ContentDialogMaxWidth"] = 520d;
        return dialog;
    }

    private static string VersionLine(PlexMediaVersion version)
    {
        var parts = new List<string>(5);
        if (version.Resolution is { Length: > 0 } resolution) parts.Add(resolution);
        if (version.Container is { Length: > 0 } container) parts.Add(container.ToUpperInvariant());
        if (version.BitrateKbps is { } kbps) parts.Add($"{kbps.ToString(CultureInfo.InvariantCulture)} kbps");
        if (version.SizeBytes is { } size) parts.Add(Size(size));
        if (version.DurationMs is { } duration) parts.Add(Duration(duration));
        return parts.Count == 0 ? "未标注规格" : string.Join(" · ", parts);
    }

    private static string PartLine(PlexMediaPart part)
    {
        var path = part.Path is { Length: > 0 } value ? value
            : part.FileName is { Length: > 0 } name ? name : "未命名文件";
        var details = new List<string>(2);
        if (part.SizeBytes is { } size) details.Add(Size(size));
        if (part.DurationMs is { } duration) details.Add(Duration(duration));
        return details.Count == 0 ? path : $"{path}（{string.Join(" · ", details)}）";
    }

    private static string Size(long bytes)
    {
        const double KiB = 1024, MiB = 1024 * 1024, GiB = 1024 * 1024 * 1024;
        if (bytes >= GiB) return (bytes / GiB).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        if (bytes >= MiB) return (bytes / MiB).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        if (bytes >= KiB) return (bytes / KiB).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        return bytes.ToString(CultureInfo.InvariantCulture) + " B";
    }

    private static string Duration(long milliseconds)
    {
        var span = TimeSpan.FromMilliseconds(milliseconds);
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes}:{span.Seconds:00}";
    }
}
