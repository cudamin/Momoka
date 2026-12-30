#if EMBY_CARD_MENU_FIXTURE
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;

// Only framework values, click dispatch and unrelated commands are substitutes.
// ItemCommands.cs / ItemCommands.Emby.cs / ItemCommands.MediaInfo.cs / ItemCommands.Requests.cs /
// ItemCommands.Root.cs / CardItem.cs / IShellActions.cs and the shared request helpers are real sources.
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
            ["EgContinueMenuItemStyle"] = new(),
            ["EgPanelSubMenuItemStyle"] = new()
        };
    }
    public sealed class XamlRoot;
    public class FrameworkElement
    {
        public object? DataContext { get; set; }
        public XamlRoot? XamlRoot { get; set; }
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
        public Windows.Foundation.Point? Position { get; set; }
        public bool TryGetPosition(FrameworkElement owner, out Windows.Foundation.Point point)
        {
            point = Position ?? default;
            return Position is not null;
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
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, string> Ids = new();

        public static void SetAutomationId(object element, string id) => Ids.AddOrUpdate(element, id);

        public static string GetAutomationId(object element) => Ids.TryGetValue(element, out var id) ? id : "";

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
        public FrameworkElement? ShownOwner { get; private set; }
        public Windows.Foundation.Point? ShownPosition { get; private set; }
        public void Hide()
        {
            HideCountForFixture++;
            OpenForFixture = false;
            Closed?.Invoke(this, EventArgs.Empty);
        }
        public void ShowAt(FrameworkElement owner)
        {
            ShownOwner = owner;
            OpenForFixture = true;
            ShownForFixture?.Invoke(this);
            Opened?.Invoke(this, EventArgs.Empty);
        }
        public bool UsedMenuAnchor { get; private set; }
        public void ShowAtMenuAnchor(FrameworkElement owner)
        {
            UsedMenuAnchor = true;
            ShowAt(owner);
        }
        public void ShowAt(FrameworkElement owner, Controls.Primitives.FlyoutShowOptions options)
        {
            ShownPosition = options.Position;
            ShowAt(owner);
        }
    }
}

namespace Momoka.Shell.Media
{
    internal static class PosterLoader
    {
        public static Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> DecodeAsync(byte[] bytes, int width) =>
            throw new InvalidOperationException("Emby card menu fixture must not load or decode artwork");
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

    // 媒体信息弹窗的 WinUI 那一段不在离线夹具里；读好的条目与行落在这里供用例核对。
    internal static class EmbyCardMenuProbe
    {
        internal static readonly List<(FrameworkElement Owner, EmbyItem Full, IReadOnlyList<InfoRow> Rows)> Presented = [];
        internal static void Reset() => Presented.Clear();
    }

    internal static partial class ItemCommands
    {
        private static Exception Unrelated() => new InvalidOperationException("Emby card menu fixture reached an unrelated server/dialog command");
        private static void HideFromResume(EmbySessionScope scope, IShellActions shell, CardItem card, Action? changed) => throw Unrelated();
        private static Task FnNasRemoveContinueAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task FnNasRemoveFromLibraryAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner,
            CardItem card, Action? changed, Action<CardItem>? removed) => throw Unrelated();
        private static void ScanLibrary(EmbySessionScope scope, IShellActions shell) => throw Unrelated();
        private static void OpenSeries(EmbySessionScope scope, IShellActions shell, EmbyItem item) => throw Unrelated();
        private static Task CollectAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card) => throw Unrelated();
        private static Task AddPlaylistAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card) => throw Unrelated();
        private static Task RemoveCollectionMemberAsync(EmbySessionScope scope, IShellActions shell, CardItem card, Action? changed) => throw Unrelated();
        private static Task DownloadAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw Unrelated();
        private static Task EditAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task CoverAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task SubtitlesAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task IdentifyAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task ResetMetadataAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task FnNasVersionsAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed, Action<CardItem>? removed = null) => throw Unrelated();
        private static Task FnNasMatchAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task FnNasUnmatchAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task FnNasManageEpisodesAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task FnNasLibraryFilesAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task FnNasLibrarySettingsAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw Unrelated();
        private static Task FnNasRestartAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw Unrelated();
        private static Task FnNasScanLibraryAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw Unrelated();
        private static Task FnNasLibraryPosterAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw Unrelated();
        private static Task RefreshAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card) => throw Unrelated();
        private static Task MissingEpisodesAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw Unrelated();
        private static Task DeleteAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed, Action<CardItem>? removed) => throw Unrelated();
        private static Task PlayLibraryAsync(EmbySessionScope scope, IShellActions shell, CardItem card, bool shuffle) => throw Unrelated();
        private static Task ScanLibraryFilesAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw Unrelated();
        private static Task ConvertLibraryAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card) => throw Unrelated();
        // Plex 封面菜单的容器播放、清单、媒体信息与写操作住在 ItemCommands.Plex.cs，不在 Emby 夹具里；
        // 返回 false 让 Emby／通用分支照原样执行（与 ItemUserStateOrderTests.Boundaries.cs 同一约定）。
        private static bool PlexInvoke(ItemCommand command, IShellActions shell, FrameworkElement owner, CardItem card,
            EmbySessionScope scope, Action? changed, Action<CardItem>? watched) => false;

        // Jellyfin 专属菜单执行层不在 Emby 夹具里：真被调到就是越界（由 Jellyfin 流程夹具与离线探针覆盖）。
        private static Task PlayAllFromHereAsync(EmbySessionScope scope, IShellActions shell, CardItem card,
            IReadOnlyList<CardItem>? visible, IReadOnlyList<EmbyItem>? shelf) => throw Unrelated();
        private static Task DownloadAllAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw Unrelated();
        private static Task JellyfinMediaInfoAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card) => throw Unrelated();

        // 真实 MediaInfoAsync 走到最后一步把行交给弹窗；这里只记录，不创建 WinUI。
        private static Task PresentMediaInfo(FrameworkElement owner, EmbyItem full, IReadOnlyList<InfoRow> rows)
        {
            EmbyCardMenuProbe.Presented.Add((owner, full, rows));
            return Task.CompletedTask;
        }
    }
}
#endif
