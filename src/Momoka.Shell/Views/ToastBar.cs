using Momoka.Shell.Localization;
using Momoka.Updates;

namespace Momoka.Shell.Views;

/// <summary>主窗口和独立设置窗口各自持有提示条，共用停留、关闭和下载链接的行为。</summary>
internal static class ToastBar
{
    internal static ToastPresence Attach(InfoBar bar, DispatcherTimer timer)
    {
        timer.Interval = TimeSpan.FromSeconds(6);
        var presence = new ToastPresence(bar, timer, () => bar.IsOpen = false);
        bar.Closing += (_, args) =>
        {
            if (args.Reason == InfoBarCloseReason.CloseButton && presence.Hide()) args.Cancel = true;
        };
        bar.Closed += (_, _) =>
        {
            presence.Closed();
            bar.ActionButton = null;
        };
        bar.PointerEntered += (_, _) => presence.Hover(true);
        bar.PointerExited += (_, _) => presence.Hover(false);
        bar.GotFocus += (_, _) => presence.Focus(true);
        bar.LostFocus += (_, _) => presence.Focus(false);
        return presence;
    }

    internal static void ShowUpdate(InfoBar bar, ToastPresence presence, AppRelease release, Platform.ISystemLauncher launcher)
    {
        var link = new HyperlinkButton { Content = UiText.Translate(UpdateNotice.OpenLabel) };
        AutomationProperties.SetAutomationId(link, "OpenUpdateDownload");
        link.Click += (_, _) =>
        {
            if (!presence.IsShown || bar.ActionButton != link) return;
            try
            {
                launcher.OpenUrl(release.PageUrl);
                presence.Hide();
            }
            catch (Exception)
            {
                bar.Message = UiText.Translate("无法打开下载页，请检查默认浏览器后重试。");
                presence.Show();
            }
        };
        bar.Severity = InfoBarSeverity.Informational;
        bar.Message = UiText.Format(UpdateNotice.BannerFormatOf(release), release.VersionText, AppIdentity.Version);
        bar.ActionButton = link;
        bar.IsOpen = true;
        presence.Show();
    }
}
