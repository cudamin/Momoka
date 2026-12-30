namespace Momoka.Shell.Views;

// 网速独立于标题条绘制，缓冲时只唤出读数；文件副行需为右侧读数让位。
public sealed partial class PlayerPage
{
    private PlayerChromeStrip? _networkSpeedStrip;

    private void AttachNetworkSpeed()
    {
        TextInk.Attach(FileGroupInk, FileGroupText, blur: 2, opacity: 1);
        TextInk.Attach(NetworkSpeedInk, NetworkSpeedText, blur: 2, opacity: 1);
        _networkSpeedStrip = new PlayerChromeStrip(NetworkSpeedLayer, this, []);
        NetworkSpeedLayer.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
        Root.SizeChanged += (_, _) => ArrangePlayerHeader();
        ApplyNetworkSpeedScale(BigChrome);
    }

    private void ApplyNetworkSpeedScale(bool fullscreen)
    {
        NetworkSpeedBox.Height = fullscreen ? 31 : 24;
        NetworkSpeedBox.Width = fullscreen ? 208 : 160;
        NetworkSpeedBox.Padding = new Thickness(fullscreen ? 13 : 10, 0, fullscreen ? 13 : 10, 0);
        NetworkSpeedBox.Margin = new Thickness(0, fullscreen ? 47 : 36, fullscreen ? 19.5 : 15, 0);
        NetworkSpeedText.FontSize = fullscreen ? FullscreenSubtitleFont : WindowSubtitleFont;
        ArrangeNetworkSpeed();
    }

    private void ArrangeNetworkSpeed()
    {
        if (ViewModel is null) return;
        var reserved = ViewModel.NetworkSpeedVisibility == Visibility.Visible
            ? NetworkSpeedBox.Width + NetworkSpeedBox.Margin.Right + 10 * ChromeFactor : 0;
        var room = Math.Max(0, Root.ActualWidth - SubtitleBox.Margin.Left - reserved);
        SubtitleBox.MaxWidth = Math.Min(SubtitleBox.MaxWidth, room);
    }

    private void RenderNetworkSpeed(double titleStrength)
    {
        if (ViewModel is null) return;
        var eligible = ViewModel.NetworkSpeedVisibility == Visibility.Visible && !_inputSuspended
            && !_chrome.Silenced && !_chrome.WindowDragging && !_chrome.PictureMenuOpen && !_holds.HasFlag(ChromeHold.Menu);
        var buffering = ViewModel.Status is { Loaded: true, Buffering: true };
        var strength = eligible ? Math.Clamp(buffering ? 1 : titleStrength, 0, 1) : 0;
        _networkSpeedStrip?.Present(strength > 0, eligible ? _chromeMilliseconds : 0);
        NetworkSpeedLayer.IsHitTestVisible = false;
        if (Math.Abs(NetworkSpeedLayer.Opacity - strength) >= 0.001) NetworkSpeedLayer.Opacity = strength;
    }
}
