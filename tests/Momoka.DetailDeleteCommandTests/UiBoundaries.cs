using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Shell.ViewModels;

// UI values, dialog choices and unused visual decoding are boundaries only.
// Actual command method slices, ConfirmDialog and CardItem execute unchanged.
namespace Windows.Foundation
{
    public readonly record struct Point(double X, double Y);
}

namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public enum TextAlignment { Left, Center }
    public enum TextWrapping { NoWrap, Wrap }
    public enum GridUnitType { Auto, Pixel, Star }
    public enum ElementTheme { Default, Light, Dark }
    public readonly record struct GridLength(double Value, GridUnitType GridUnitType);
    public readonly record struct Thickness(double Left, double Top, double Right, double Bottom)
    {
        public Thickness(double value) : this(value, value, value, value) { }
    }
    public sealed class XamlRoot;
    public sealed class Setter
    {
        public Setter() { }
        public Setter(object? property, object? value) { Property = property; Value = value; }
        public object? Property { get; set; }
        public object? Value { get; set; }
    }
    public sealed class Style
    {
        public Style() { }
        public Style(Type targetType) { TargetType = targetType; }
        public Type? TargetType { get; set; }
        public Style? BasedOn { get; set; }
        public List<Setter> Setters { get; } = [];
    }
    public sealed class ResourceDictionary : Dictionary<string, object>
    {
        public Dictionary<string, object> ThemeDictionaries { get; } = [];
    }
    public sealed class Application
    {
        public static Application Current { get; } = new();
        public Dictionary<string, object> Resources { get; } = new()
        {
            ["EgDetailMenuPresenterStyle"] = new Style(),
            ["EgContinueMenuItemStyle"] = new Style(),
            ["EgDialogSurfaceStyle"] = new Style(),
            ["EgPosterDialogStyle"] = new Style(),
            ["EgDialogSecondaryButtonStyle"] = new Style(),
            ["EgDialogDangerButtonStyle"] = new Style(),
            ["EgDangerBrush"] = new object()
        };
    }
    public class FrameworkElement
    {
        public object? DataContext { get; set; }
        public XamlRoot? XamlRoot { get; set; } = new();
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

namespace Microsoft.UI.Dispatching
{
    // 「更多」菜单里点预告片那一行只把开菜单排到下一拍；这一套不驱动真实调度。
    public sealed class DispatcherQueue
    {
        public bool TryEnqueue(Action action) => true;
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public sealed class MenuFlyout
    {
        internal FrameworkElement? Anchor { get; set; }
        public List<MenuFlyoutItemBase> Items { get; } = [];
        public event EventHandler<object>? Closed;
        public void Hide() => Closed?.Invoke(this, new object());
    }
    public class MenuFlyoutItemBase
    {
        internal string? AutomationId { get; set; }
    }
    public sealed class FontIcon
    {
        public string Glyph { get; set; } = "";
        public double FontSize { get; set; }
        public double Opacity { get; set; } = 1;
    }
    public sealed class MenuFlyoutItem : MenuFlyoutItemBase
    {
        public Style? Style { get; set; }
        public string Text { get; set; } = "";
        public FontIcon? Icon { get; set; }
        internal string? ItemStatus { get; set; }
        public event EventHandler<RoutedEventArgs>? Click;
        internal void ClickForFixture() => Click?.Invoke(this, new RoutedEventArgs());
    }
    public enum InfoBarSeverity { Informational, Success, Warning, Error }
    public enum ContentDialogResult { None, Primary, Secondary }
    public enum ContentDialogButton { None, Primary, Secondary, Close }
    public sealed class ContentDialogClosedEventArgs : EventArgs;
    public class Control : FrameworkElement
    {
        public static readonly object ForegroundProperty = new();
    }
    public class ContentControl : Control
    {
        public object? Content { get; set; }
    }
    public sealed class Button : ContentControl;
    public sealed class TextBlock
    {
        public string Text { get; set; } = "";
        public TextWrapping TextWrapping { get; set; }
        public double MaxWidth { get; set; }
    }
    public class ContentDialog : ContentControl
    {
        internal string? AutomationId { get; set; }
        public event Action<ContentDialog, ContentDialogClosedEventArgs>? Closed;
        internal void CompleteClose() => Closed?.Invoke(this, new());
        internal int CloseSubscribers => Closed?.GetInvocationList().Length ?? 0;
        public Style? Style { get; set; }
        public ResourceDictionary Resources { get; } = [];
        public ElementTheme RequestedTheme { get; set; }
        public object? Title { get; set; }
        public string PrimaryButtonText { get; set; } = "";
        public string SecondaryButtonText { get; set; } = "";
        public string CloseButtonText { get; set; } = "";
        public Style? PrimaryButtonStyle { get; set; }
        public Style? SecondaryButtonStyle { get; set; }
        public ContentDialogButton DefaultButton { get; set; }
        public Task<ContentDialogResult> ShowAsync() => Momoka.Tests.DialogPlan.Current.Show(this);
    }

}

namespace Microsoft.UI.Xaml.Automation
{
    internal static class AutomationProperties
    {
        internal static void SetAutomationId(ContentDialog dialog, string id) => dialog.AutomationId = id;
        internal static void SetAutomationId(MenuFlyoutItemBase item, string id) => item.AutomationId = id;
        internal static void SetItemStatus(MenuFlyoutItem item, string status) => item.ItemStatus = status;
    }
}

namespace Microsoft.UI.Xaml.Automation.Provider
{
    internal interface IInvokeProvider { void Invoke(); }
}

namespace Microsoft.UI.Xaml.Automation.Peers
{
    internal enum PatternInterface { Invoke }
    internal sealed class ButtonAutomationPeer(Momoka.Shell.Views.DeleteProbeReceiptFixture.FixtureButton button)
        : Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider
    {
        internal object GetPattern(PatternInterface pattern) => this;
        public void Invoke() => button.OnInvoke();
    }
}

namespace Momoka.Shell.Media
{
    internal static class PosterLoader
    {
        public static Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> DecodeAsync(byte[] bytes, int width) =>
            throw new Momoka.Tests.AssertionException("禁止图片解码/native");
    }
}

namespace Momoka.Shell.ViewModels
{
    internal delegate Task<bool> ConfirmRequest(string title, string message, string primary);
}

namespace Momoka.Shell.Presentation
{
    // Deletion contracts do not mount a browse Frame or load artwork.
    internal static class BrowsePresentation
    {
        internal static Task WaitForImagesAsync() => Task.CompletedTask;
    }
}

namespace Momoka.Shell.Views
{
    internal static class ThemeHost
    {
        public static ThemeValue Current { get; } = new();
        internal sealed class ThemeValue
        {
            public bool IsDark => true;
        }
    }
    public sealed class FnNasVersionsDialog(string itemName, IReadOnlyList<FnNasVersion> versions, bool allowRemoval = false) : ContentDialog
    {
        public string ItemName { get; } = itemName;
        public IReadOnlyList<FnNasVersion> Versions { get; } = versions;
        public bool AllowRemoval { get; } = allowRemoval;
        public FnNasVersion? Selected { get; set; }
    }
    internal static class DialogControls
    {
        internal static void ShowAtMenuAnchor(MenuFlyout menu, FrameworkElement owner) => menu.Anchor = owner;
    }
    // Menu placement/visuals are a boundary; dispatch below enters the verbatim Invoke slice.
    internal static partial class ItemCommands
    {
        internal static ItemCommand NextCommand { get; set; } = ItemCommand.Delete;
        internal static bool MenuOnlyForFixture { get; set; }
        internal static bool LastSelfForFixture { get; private set; }
        private static Task FnNasRestartAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw new InvalidOperationException("Fixture rejects unrelated command");
        private static Task FnNasScanLibraryAsync(EmbySessionScope scope, IShellActions shell, CardItem card) => throw new InvalidOperationException("Fixture rejects unrelated command");
        private static Task FnNasLibraryPosterAsync(EmbySessionScope scope, IShellActions shell, FrameworkElement owner, CardItem card, Action? changed) => throw new InvalidOperationException("Fixture rejects unrelated command");
        internal static MenuFlyout Show(EmbySession session, IShellActions shell, FrameworkElement owner, CardItem card,
            Windows.Foundation.Point? position, IReadOnlyList<EmbyItem>? siblings = null, Action? changed = null,
            Action<CardItem>? removed = null, Action<CardItem>? watched = null, Style? presenterStyle = null,
            Func<CardItem, Action?>? select = null, bool self = false,
            Action? restart = null, Action? trailer = null,
            Action<CardItem>? resumeRemoved = null, Func<CardItem, IReadOnlyList<EmbyItem>?>? playFromHere = null,
            Action<MenuFlyout, FrameworkElement>? showAtAnchor = null,
            Func<MenuFlyoutItemBase?>? continuePlayback = null)
        {
            var menu = new MenuFlyout();
            LastSelfForFixture = self;
            if (continuePlayback?.Invoke() is { } continuation) menu.Items.Add(continuation);
            if (position is null) showAtAnchor?.Invoke(menu, owner);
            if (!ReferenceEquals(menu.Anchor, owner))
                throw new InvalidOperationException("详情命令必须由原来的更多按钮定位菜单");
            if (!MenuOnlyForFixture) Invoke(NextCommand, shell, owner, card, siblings, changed, removed, watched);
            return menu;
        }
        internal static IReadOnlyList<EmbyItem>? PlayFromHere(Momoka.Tests.DetailVmBridge viewModel, CardItem card) => null;
        // Plex 分支的菜单执行层不在删除命令夹具里；返回 false 走通用的删除／合集分支。
        private static bool PlexInvoke(ItemCommand command, IShellActions shell, FrameworkElement owner, CardItem card,
            EmbySessionScope scope, Action? changed, Action<CardItem>? watched) => false;
    }
    // Only forwards view-model calls to the real VM from the supplied fresh Shell DLL.
    internal sealed partial class DetailPage
    {
        private readonly EmbySession? _session;
        private readonly IShellActions? _actions;
        private readonly EmbyImageStore? _images;
        private Microsoft.UI.Xaml.Controls.MenuFlyout? _moreMenu;
        internal Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new();
        internal Momoka.Tests.DetailVmBridge ViewModel { get; }
        internal DetailPage(EmbySession session, IShellActions actions, EmbyImageStore images, Momoka.Tests.DetailVmBridge vm)
        {
            _session = session;
            _actions = actions;
            _images = images;
            ViewModel = vm;
        }
        internal void OpenMore(FrameworkElement owner) => OnMoreClicked(owner, new RoutedEventArgs());
        internal MenuFlyout? MoreMenuForFixture => _moreMenu;
        // 本机媒体库的「更多」属于详情页复用的另一条支线；删除命令夹具只验证服务器条目的菜单组装。
        private void ShowLocalMore(Button owner) { }
        // 预告片菜单属于另一条播放生命周期；本夹具只验证「更多」那一拍的菜单组装。
        private Task ShowTrailersAsync(FrameworkElement anchor) => Task.CompletedTask;
    }
}
