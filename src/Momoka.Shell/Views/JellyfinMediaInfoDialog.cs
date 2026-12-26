using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Platform;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// Jellyfin「媒体信息」只读弹窗（对齐 jellyfin-web <c>components/itemMediaInfo</c>）。
/// <para>
/// 内容模型由 Core 的 <see cref="JellyfinMediaInfo"/> 算好，这里只把各版本分区摆成可滚动文本：每个版本名与
/// 每条流各带一颗复制按钮，复制的是该块纯文本（不含 URL 或令牌）；版本之间用一条细线分开，多版本时加
/// 额外间距。弹窗表面交给共享的 <c>EgDialogSurfaceStyle</c>（点外面关闭、底栏共用几何）。
/// </para>
/// <para>
/// 不定义为 <c>ContentDialog</c> 子类：代码创建的普通 <see cref="ContentDialog"/> 已经覆盖全部隐式样式与点外关闭，
/// 弹窗工厂保持一个静态入口，离线夹具也只需要一个记录调用的桩。
/// </para>
/// </summary>
internal static class JellyfinMediaInfoDialog
{
    internal static async Task ShowAsync(FrameworkElement owner, JellyfinMediaInfoReport report, IShellActions shell)
    {
        if (owner.XamlRoot is not { } root) return;

        var panel = new StackPanel { Spacing = 8 };
        var clipboard = new SystemClipboard();
        if (report.Sources.Count == 0)
            panel.Children.Add(new TextBlock { Text = "服务器没有返回这个条目的媒体源信息。", TextWrapping = TextWrapping.Wrap });

        var multiple = report.Sources.Count > 1;
        for (var sourceIndex = 0; sourceIndex < report.Sources.Count; sourceIndex++)
        {
            var source = report.Sources[sourceIndex];
            if (multiple && sourceIndex > 0)
                panel.Children.Add(new Border
                {
                    Height = 1,
                    Background = (Brush)Application.Current.Resources["EgCardStrokeBrush"],
                    Margin = new Thickness(0, 8, 0, 8)
                });

            if (!string.IsNullOrEmpty(source.Name))
                panel.Children.Add(Header(source.Name, $"MediaInfoCopySource{sourceIndex}", () => source.CopyText, shell, clipboard));
            foreach (var row in source.Rows)
                panel.Children.Add(Row(row));

            for (var streamIndex = 0; streamIndex < source.Streams.Count; streamIndex++)
            {
                var stream = source.Streams[streamIndex];
                var block = new StackPanel { Spacing = 4, Margin = new Thickness(12, 6, 0, 4) };
                block.Children.Add(Header(stream.TypeLabel, $"MediaInfoCopyStream{sourceIndex}_{streamIndex}",
                    () => stream.CopyText, shell, clipboard));
                foreach (var row in stream.Rows) block.Children.Add(Row(row));
                if (stream.Rows.Count == 0)
                    block.Children.Add(new TextBlock { Text = "（没有更多字段）", Opacity = 0.7 });
                panel.Children.Add(block);
            }
        }

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = $"媒体信息 · {report.ItemName}",
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light,
            Style = (Style)Application.Current.Resources["EgDialogSurfaceStyle"],
            Content = new ScrollViewer
            {
                Content = panel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = 520
            }
        };
        dialog.Resources["ContentDialogMaxWidth"] = 640d;
        await dialog.ShowAsync();
    }

    private static StackPanel Header(string text, string automationId, Func<string> copyText, IShellActions shell, IClipboard clipboard)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        });
        var copy = new Button
        {
            Content = new FontIcon { Glyph = "\uE8C8" },
            Padding = new Thickness(6, 2, 6, 2),
            MinWidth = 0,
            MinHeight = 24,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAutomationId(copy, automationId);
        ToolTipService.SetToolTip(copy, "复制这一块");
        copy.Click += (_, _) =>
        {
            try
            {
                clipboard.SetText(copyText());
                shell.Notify("已复制媒体信息");
            }
            catch (Exception error)
            {
                Log.Warn("ui", "复制媒体信息失败", error);
                shell.Notify("复制失败", InfoBarSeverity.Warning);
            }
        };
        row.Children.Add(copy);
        return row;
    }

    private static TextBlock Row(JellyfinMediaInfoRow row) => new()
    {
        Text = $"{row.Label}：{row.Value}",
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true
    };
}
