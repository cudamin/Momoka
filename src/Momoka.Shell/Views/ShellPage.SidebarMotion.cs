using Microsoft.UI.Xaml.Controls.AnimatedVisuals;

namespace Momoka.Shell.Views;

public sealed partial class ShellPage
{
    private readonly AnimatedSettingsVisualSource _sidebarSettingsIconSource = new();
    private MotionPreferenceWatch? _sidebarMotion;

    private void AttachSidebarMotion()
    {
        // 平台拒绝观察时保留静态图标，重复 Loaded 也要同步当前偏好。
        _sidebarMotion ??= new MotionPreferenceWatch(this, SyncSidebarSettingsIcon);
        _sidebarMotion.Start();
        SyncSidebarSettingsIcon();
    }

    private void DetachSidebarMotion()
    {
        _sidebarMotion?.Stop();
        SyncSidebarSettingsIcon();
    }

    /// <summary>
    /// Gallery 6de91feccadfbb0a796b71caedead5a2284f730e，Samples/AnimatedIcon/AnimatedIconPage.xaml：
    /// NavigationViewItem 驱动 AnimatedIcon 状态，FontIconSource 提供静态回退。
    /// 本地只补应用/Windows 偏好与离树收尾，保留 XAML 原有语义。
    /// </summary>
    private void SyncSidebarSettingsIcon()
    {
        var source = _sidebarMotion?.AnimationsEnabled == true ? _sidebarSettingsIconSource : null;
        if (!ReferenceEquals(SidebarSettingsIcon.Source, source)) SidebarSettingsIcon.Source = source;
    }
}
