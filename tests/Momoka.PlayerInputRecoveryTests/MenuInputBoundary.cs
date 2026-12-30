using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Momoka.Playback;

// 控件只提供事件、行和 IsOpen，关闭通知可以故意晚到。菜单处理器、快捷键和 seek 路径直引生产分部。
namespace Microsoft.UI.Xaml.Controls.Primitives
{
    public class FlyoutBase
    {
        public bool IsOpen { get; private set; }
        public event EventHandler? Opened;
        public event EventHandler? Closed;
        public void Show() { IsOpen = true; Opened?.Invoke(this, EventArgs.Empty); }
        public void Hide() { IsOpen = false; NotifyClosed(); }
        public void NotifyClosed() => Closed?.Invoke(this, EventArgs.Empty);
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public sealed class Flyout : FlyoutBase
    {
        public object? Content { get; init; }
    }

    public sealed class MenuFlyout : FlyoutBase
    {
        public List<MenuFlyoutItem> Items { get; } = [];
    }

    public class MenuFlyoutItem
    {
        public string Text { get; set; } = "";
        public bool IsEnabled { get; set; } = true;
        public event EventHandler? Click;
        public void Invoke() => Click?.Invoke(this, EventArgs.Empty);
    }

    public sealed class RadioMenuFlyoutItem : MenuFlyoutItem
    {
        public string GroupName { get; set; } = "";
        public bool IsChecked { get; set; }
    }
}

namespace Momoka.Shell.ViewModels
{
    public sealed partial class PlayerViewModel
    {
        private const int SeekScale = 1000;
        private const int ScrubGraceMilliseconds = 400;
        private static long Now => Environment.TickCount64;
        private long _seekSentAt, _seekTouched;
        private double? _seekPending, _seekSent;
        private bool Scrubbing => TimelineBusy || Now - _seekTouched < ScrubGraceMilliseconds;
        private string RemainingClock { get; set; } = "";
        private double SpeedValue => 1;
        internal double SeekValue { get; private set; }
        internal PlayerStatus Status { get; } = new() { Loaded = true, Position = 0, Duration = 400 };
        internal TimelineChapterMap TimelineChapters { get; } = TimelineChapterMap.Build([new(0, "片头"), new(100, "第二章")]);
    }
}

namespace Momoka.Shell.Views
{
    internal sealed class DanmakuPanel
    {
        internal int CloseCount { get; private set; }
        internal void Close() => CloseCount++;
    }

    public sealed partial class PlayerPage
    {
        internal MenuFlyout ChapterMenu { get; } = new();
        internal MenuFlyout EpisodeMenu { get; } = new();
        internal MenuFlyout VersionMenu { get; } = new();
        internal MenuFlyout BitrateMenu { get; } = new();
        internal MenuFlyout SubtitleMenu { get; } = new();
        internal MenuFlyout AudioMenu { get; } = new();
        internal FlyoutBase SpeedWheelFlyout { get; } = new();
        private object ChapterButton { get; } = new();
        private static void FitMenuToWindow(MenuFlyout menu, object button) { }
        private int _presentationGeneration;
        internal Flyout OpenDanmaku(DanmakuPanel panel)
        {
            var menu = new Flyout { Content = panel };
            WireDanmakuMenu(menu, panel);
            menu.Show();
            return menu;
        }
        private static void ReleaseSpeedWheel() { }
        internal ChromeState Presented => PresentedChrome;
        internal void HoldTimeline(bool hold) => Hold(hold, ChromeHold.Timeline);
        internal void Reenter()
        {
            _presentationGeneration++;
            CloseTransportMenus();
        }
        internal MenuFlyoutItem OpenChapter()
        {
            OnChapterMenuOpening(ChapterMenu, EventArgs.Empty);
            ChapterMenu.Show();
            return ChapterMenu.Items[1];
        }
    }
}
