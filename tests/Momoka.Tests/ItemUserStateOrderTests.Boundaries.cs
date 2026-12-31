#if ITEM_USER_STATE_ORDER_FIXTURE
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;

// Only framework values, click dispatch and unrelated commands are substitutes.
// ItemCommands.cs, CardItem.cs, IShellActions.cs and the shared request helpers are real sources.
namespace Windows.Foundation
{
    public readonly record struct Point(double X, double Y);
}

namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public enum TextAlignment { Left, Center }
    public enum GridUnitType { Auto, Pixel, Star }
    public readonly record struct GridLength(double Value, GridUnitType GridUnitType);
    public readonly record struct Thickness(double Left, double Top, double Right, double Bottom)
    {
        public Thickness(double value) : this(value, value, value, value) { }
    }
    public sealed class Style;
    public sealed class Application
    {
        public static Application Current { get; } = new();
        public Dictionary<string, Style> Resources { get; } = new()
        {
            ["EgPanelMenuPresenterStyle"] = new(),
            ["EgPanelMenuItemStyle"] = new(),
            ["EgPanelSubMenuItemStyle"] = new()
        };
    }
    public class DependencyObject
    {
        internal DependencyObject? ParentForFixture { get; set; }
        internal List<DependencyObject> ChildrenForFixture { get; } = [];
    }
    public class FrameworkElement : DependencyObject
    {
        public object? DataContext { get; set; }
        public FixtureDispatcherQueue DispatcherQueue { get; } = new();
    }
    public sealed class FixtureDispatcherQueue
    {
        // Only the UI scheduling endpoint: tests may hold a callback instead of creating WinUI.
        public Func<Action, bool>? EnqueueForFixture { get; set; }
        public bool TryEnqueue(Action callback)
        {
            if (EnqueueForFixture is { } enqueue) return enqueue(callback);
            callback();
            return true;
        }
    }
    public sealed class RoutedEventArgs : EventArgs;
}

namespace Microsoft.UI.Xaml.Media
{
    public enum Stretch { None, Fill, Uniform, UniformToFill }
    public static class VisualTreeHelper
    {
        public static DependencyObject? GetParent(DependencyObject node) => node.ParentForFixture;
        public static int GetChildrenCount(DependencyObject node) => node.ChildrenForFixture.Count;
        public static DependencyObject GetChild(DependencyObject node, int index) => node.ChildrenForFixture[index];
    }
}

namespace Microsoft.UI.Xaml.Media.Imaging
{
    // PosterCache 的像素预算与动画判断读这三个成员；边界值只够编译和预算计算，不表示真实解码。
    public sealed class BitmapImage
    {
        public int PixelWidth { get; set; } = 200;
        public int PixelHeight { get; set; } = 200;
        public bool IsAnimatedBitmap { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Input
{
    public sealed class ContextRequestedEventArgs : EventArgs
    {
        public bool Handled { get; set; }
        public bool TryGetPosition(FrameworkElement owner, out Windows.Foundation.Point point)
        {
            point = default;
            return false;
        }
    }
}

namespace Microsoft.UI.Xaml.Controls.Primitives
{
    public enum FlyoutPlacementMode { BottomEdgeAlignedLeft }
    public sealed class FlyoutShowOptions
    {
        public Windows.Foundation.Point Position { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Automation
{
    public static class AutomationProperties
    {
        public static void SetAutomationId(MenuFlyoutItemBase item, string id) => item.AutomationId = id;
        public static string GetAutomationId(MenuFlyoutItemBase item) => item.AutomationId;
        public static void SetItemStatus(MenuFlyoutItem item, string status) => item.ItemStatus = status;
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public enum InfoBarSeverity { Informational, Success, Warning, Error }
    public class ContentControl : FrameworkElement
    {
        public object? Content { get; set; }
    }
    public sealed class FontIcon
    {
        public string Glyph { get; set; } = "";
        public double FontSize { get; set; }
        public double Opacity { get; set; } = 1;
    }
    public class MenuFlyoutItemBase
    {
        internal string AutomationId { get; set; } = "";
        public Style? Style { get; set; }
        public bool IsEnabled { get; set; } = true;
        // WinUI metadata is null-oblivious here; mirror that signature for verbatim MenuRead.
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public object Tag { get; set; } = null!;
    }
    public sealed class MenuFlyoutSeparator : MenuFlyoutItemBase;
    public class MenuFlyoutItem : MenuFlyoutItemBase
    {
        internal string? ItemStatus { get; set; }
        public string Text { get; set; } = "";
        public FontIcon? Icon { get; set; }
        public event EventHandler<RoutedEventArgs>? Click;
        public void ClickForFixture() => Click?.Invoke(this, new RoutedEventArgs());
    }
    public sealed class MenuFlyoutSubItem : MenuFlyoutItemBase
    {
        public string Text { get; set; } = "";
        public FontIcon? Icon { get; set; }
        public List<MenuFlyoutItemBase> Items { get; } = [];
    }
    public sealed class Button : FrameworkElement;
    public sealed class MenuFlyout
    {
        public Style? MenuFlyoutPresenterStyle { get; set; }
        public Controls.Primitives.FlyoutPlacementMode Placement { get; set; }
        public List<MenuFlyoutItemBase> Items { get; } = [];
        public event EventHandler? Opened;
        public event EventHandler? Closed;
        public static Action<MenuFlyout>? ShownForFixture { get; set; }
        public bool OpenForFixture { get; private set; }
        public int HideCountForFixture { get; private set; }
        public void Hide()
        {
            HideCountForFixture++;
            OpenForFixture = false;
            Closed?.Invoke(this, EventArgs.Empty);
        }
        public void ShowAt(FrameworkElement owner)
        {
            OpenForFixture = true;
            ShownForFixture?.Invoke(this);
            Opened?.Invoke(this, EventArgs.Empty);
        }
        public void ShowAtMenuAnchor(FrameworkElement owner) => ShowAt(owner);
        public void ShowAt(FrameworkElement owner, Controls.Primitives.FlyoutShowOptions options) => ShowAt(owner);
    }
}

namespace Momoka.Shell.Media
{
    internal static class PosterLoader
    {
        public static Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> DecodeAsync(byte[] bytes, int width) =>
            throw new InvalidOperationException("R-016 fixture must not load or decode artwork");
    }
}

namespace Momoka.Shell.Presentation
{
    // These command fixtures have no browse Frame or artwork presentation lifecycle.
    internal static class BrowsePresentation
    {
        internal static Task WaitForImagesAsync() => Task.CompletedTask;
        internal static Task WaitForImagesAsync(object owner) => Task.CompletedTask;
    }
}

namespace Momoka.Shell.Views
{
    // 这一套夹具没有悬停面板，也就没有徽标/片名的交接；这一句什么也不接。
    internal static class PreviewHeadingTransition
    {
        internal static bool Attach(object page, Momoka.Emby.EmbyItem item) => false;
    }

    public sealed class PosterCard : FrameworkElement
    {
        public CardItem? Card { get; set; }
    }
    public sealed class EpisodeRow : FrameworkElement
    {
        public CardItem? Card { get; set; }
    }

    internal static partial class ItemCommands
    {
        private static Exception Unrelated() => new InvalidOperationException("R-016 fixture reached an unrelated server/dialog command");
        private static void HideFromResume(EmbySessionScope scope, IShellActions shell, CardItem card, Action? changed) => throw Unrelated();
        private static Task FnNasRemoveContinueAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        // 飞牛「移出媒体库」是第三批多选/移除那一轮新增的命令，它自己的服务、确认框与恢复记录都不在这几份
        // 卡片命令夹具里。照上面那一整排的办法当边界：真被调到就是夹具越界，而不是静悄悄什么都不做。
        private static Task FnNasRemoveFromLibraryAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner,
            CardItem card, Action? changed, Action<CardItem>? removed) => throw Unrelated();
        private static void ScanLibrary(EmbySessionScope scope, IShellActions shell) => throw Unrelated();
        private static void OpenSeries(EmbySessionScope scope, IShellActions shell, EmbyItem item) => throw Unrelated();
        private static Task CollectAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card) => throw Unrelated();
        private static Task AddPlaylistAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card) => throw Unrelated();
        private static Task RemoveCollectionMemberAsync(EmbySessionScope scope, IShellActions shell, CardItem card, Action? changed) => throw Unrelated();
        private static Task EditAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task CoverAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task SubtitlesAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task IdentifyAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        // 单条「移除识别」是 2026-11-28 那一轮新加的命令（和批量那一层同一个 Reset 接口，多一句确认）：
        // 它的服务器那一路不在这几份卡片命令夹具里，照这排的办法当边界。
        private static Task ResetMetadataAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task FnNasVersionsAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed, Action<CardItem>? removed = null) => throw Unrelated();
        private static Task FnNasRestartAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw Unrelated();
        private static Task FnNasScanLibraryAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw Unrelated();
        private static Task FnNasLibraryPosterAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task FnNasMatchAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task FnNasUnmatchAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task RefreshAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card) => throw Unrelated();
        private static Task MissingEpisodesAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw Unrelated();
        private static Task DeleteAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed, Action<CardItem>? removed) => throw Unrelated();
        private static Task FnNasManageEpisodesAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task FnNasLibraryFilesAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task FnNasLibrarySettingsAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw Unrelated();
        // 媒体库卡片整库播放与单库扫描同样属于别的批次的执行层（ItemCommands.Library.cs），
        // 这几份只验卡片命令的夹具不复制那条收集／对话框／扫描链路，真被调到就是越界。
        private static Task PlayLibraryAsync(EmbySessionScope scope, IShellActions shell, CardItem card, bool shuffle) => throw Unrelated();
        private static Task ScanLibraryFilesAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw Unrelated();
        private static Task ConvertLibraryAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card) => throw Unrelated();

        // Emby 对齐那一批（ItemCommands.Emby.cs / ItemCommands.MediaInfo.cs）的执行层也不在夹具里：
        // 真被调到就是越界；它们自己的流程由专门的 Emby 流程夹具覆盖。
        private static void PlayFromBeginning(EmbySessionScope scope, IShellActions shell, CardItem card, IReadOnlyList<EmbyItem>? siblings) => throw Unrelated();
        private static Task PlayFromHereAsync(EmbySessionScope scope, IShellActions shell, CardItem card, IReadOnlyList<EmbyItem>? items) => throw Unrelated();
        private static Task OpenSeasonAsync(EmbySessionScope scope, IShellActions shell, EmbyItem item) => throw Unrelated();
        private static Task MissingItemsAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw Unrelated();
        private static Task MediaInfoAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card) => throw Unrelated();
        // Plex 封面菜单的容器播放、清单、媒体信息与写操作住在 ItemCommands.Plex.cs，不在这些旧夹具里；
        // 返回 false 让既有通用分支（电影/单集播放、详情、已看）照原样执行。
        private static bool PlexInvoke(ItemCommand command, IShellActions shell, FrameworkElement owner, CardItem card,
            EmbySessionScope scope, Action? changed, Action<CardItem>? watched) => false;

        // 真实 Shell 里 Root 读 owner.XamlRoot（WinUI 类型）；夹具没有窗口，把 owner 本身当作「窗口还在」的根。
        // Jellyfin 的媒体信息命令先用它核对窗口仍在，再交给下面这个弹窗桩记录算好的模型。
        private static object? Root(FrameworkElement owner) => owner;
    }

    /// <summary>
    /// Jellyfin「媒体信息」弹窗在真实 Shell 里是 WinUI ContentDialog；夹具只记录「弹了什么报告」，
    /// 渲染与点外关闭由真实弹窗的 DialogChromeTests 与离线实跑截图另外盯住。
    /// </summary>
    internal static class JellyfinMediaInfoDialog
    {
        internal static List<JellyfinMediaInfoReport> ShownForFixture { get; } = [];
        internal static Task ShowAsync(FrameworkElement owner, JellyfinMediaInfoReport report, IShellActions shell)
        {
            ShownForFixture.Add(report);
            return Task.CompletedTask;
        }
    }
}
#endif
