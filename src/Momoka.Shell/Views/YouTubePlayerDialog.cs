using Microsoft.Web.WebView2.Core;
using Momoka.Diagnostics;
using Momoka.Shell.Media;
using Windows.Foundation;

namespace Momoka.Shell.Views;

/// <summary>
/// 详情页里点开一支 YouTube 预告时用的播放窗：加载正常 watch 页，保留 YouTube 自己的播放控件。
/// 与详情页预览共用 <see cref="YouTubeSession"/> 的登录配置，需要登录的网络上也能用同一份会话；
/// 窗口底部可以把链接交给系统浏览器。
/// </summary>
internal static class YouTubePlayerDialog
{
    /// <summary>返回 true 表示用户要去系统浏览器打开。</summary>
    internal static async Task<bool> ShowAsync(FrameworkElement owner, string id, string title, YouTubeSession session)
    {
        if (owner.XamlRoot is not { } root) return false;
        if (id.Length != 11 || !id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_')) return false;

        var web = new WebView2();
        var dialog = Create(root, title, web, out var browser);
        var browserRequested = false;
        var lifetime = new CancellationTokenSource();
        try
        {
            // 与详情页预览共用一份配置：这里登录过的账号，右上角的嵌入预告也会直接用上。
            var environment = await session.GetEnvironmentAsync(lifetime.Token);
            await web.EnsureCoreWebView2Async(environment);
            var core = web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Profile.PreferredColorScheme = ThemeHost.Current.IsDark
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Light;
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var next)) core.Navigate(next.AbsoluteUri);
            };
            core.DownloadStarting += (_, args) => args.Cancel = true;
            var token = lifetime.Token;
            core.NavigationCompleted += (_, args) =>
            {
                if (!token.IsCancellationRequested && !args.IsSuccess
                    && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    Log.Warn(TrailerDiagnostics.Category, $"YouTube 预告窗口网页加载失败（{args.WebErrorStatus}）");
            };
            browser.Click += (_, _) => { browserRequested = true; dialog.Hide(); };
            core.Navigate($"https://www.youtube.com/watch?v={id}");
            await dialog.ShowAsync();
        }
        catch (Exception error)
        {
            TrailerDiagnostics.Failed("打开 YouTube 预告窗口", error);
        }
        finally
        {
            lifetime.Cancel();
            try { web.Close(); } catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException) { }
            lifetime.Dispose();
        }
        return browserRequested;
    }

    // 外框可以独立布局。网页会话、导航与关闭仍由 ShowAsync 管理。
    internal static ContentDialog Create(XamlRoot root, string title, FrameworkElement video, out Button browser)
    {
        var hint = new TextBlock
        {
            Text = "如果画面没有开始播放，可以交给系统浏览器打开。",
            Style = (Style)Application.Current.Resources["EgPanelHintStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, (double)Application.Current.Resources["EgSpaceL"], 0)
        };
        browser = new Button
        {
            Content = "在浏览器打开",
            Style = (Style)Application.Current.Resources["EgDialogSecondaryButtonStyle"]
        };
        var footer = new Grid();
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(hint);
        Grid.SetColumn(browser, 1);
        footer.Children.Add(browser);
        // 先为提示和按钮保留真实高度。标题换行、缩放或窗口变矮时，让上方的网页视口随剩余空间收缩。
        var panel = new Grid { RowSpacing = (double)Application.Current.Resources["EgSpaceS"] };
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.Children.Add(new TrailerViewport { Children = { video } });
        Grid.SetRow(footer, 1);
        panel.Children.Add(footer);

        var dialog = new ContentDialog
        {
            Style = (Style)Application.Current.Resources["EgPosterDialogStyle"],
            XamlRoot = root,
            RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light,
            Title = string.IsNullOrWhiteSpace(title) ? "YouTube 预告" : title,
            Content = panel,
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Close
        };
        // 只限制模板内的表面。根层须铺满客户区，否则窄于客户区时会以自己的宽度居中。
        dialog.Resources["ContentDialogMaxWidth"] = 1080d;
        return dialog;
    }
}

/// <summary>按弹窗实际分给网页的空间量取 16:9 可视区，避免缩放网页本身或裁去下方操作。</summary>
internal sealed partial class TrailerViewport : Panel
{
    private static Size Fit(Size available)
    {
        var width = Math.Min(1000, Math.Min(available.Width, available.Height * 16 / 9));
        return new Size(width, width * 9 / 16);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = Fit(availableSize);
        Children[0].Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = Fit(finalSize);
        Children[0].Arrange(new Rect((finalSize.Width - size.Width) / 2, (finalSize.Height - size.Height) / 2, size.Width, size.Height));
        return finalSize;
    }
}
