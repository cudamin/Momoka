using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Interop;
using Microsoft.UI.Input;
using Windows.Foundation;

namespace Momoka.Shell.Views
{
    internal static class PreviewTree
    {
        internal static IEnumerable<UIElement> Descendants(UIElement root)
        {
            IEnumerable<UIElement> children = root switch
            {
                Grid grid => grid.Children,
                StackPanel panel => panel.Children,
                Border { Child: { } child } => [child],
                Button { Content: UIElement content } => [content],
                _ => []
            };
            foreach (var child in children)
            {
                yield return child;
                foreach (var descendant in Descendants(child)) yield return descendant;
            }
        }
    }

    internal sealed class PreviewClock : TimeProvider
    {
        internal static long Now;
        internal static PreviewClock Instance { get; } = new();
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now;
    }

    internal static class HomePage { internal const double ChromeHeight = 48; }
    internal static class ArtworkArrival
    {
        internal static bool GetIsEnabled(Image picture) => picture.WatchingArrival;
        internal static void SetIsEnabled(Image picture, bool enabled) => picture.WatchingArrival = enabled;
    }
    /// <summary>
    /// 面板进出的替身。真实时间轴（淡入淡出、打断接续、关动画当场落定）由 UiMotionTests 用生产 SurfaceMotion 证明；
    /// 这里按同一契约记账：显示作废还没兑现的退场回调，本来就收着时退场当场兑现。<see cref="HoldExit"/> 打开时
    /// 退场停在半路，由用例 <see cref="Land"/> 决定何时淡完，用来看淡出那一段外壳的状态。
    /// </summary>
    internal sealed class SurfaceMotion
    {
        internal const int EnterMilliseconds = 180;
        internal const int ExitMilliseconds = 140;
        internal const double EnterOffset = 12;
        internal const double ExitOffset = 8;
        internal static readonly List<SurfaceMotion> Created = [];
        private Action? _landed;

        internal SurfaceMotion(FrameworkElement element, bool horizontal = false)
        {
            Element = element;
            Horizontal = horizontal;
            Created.Add(this);
        }

        internal FrameworkElement Element { get; }
        internal bool Horizontal { get; }
        internal bool HoldExit { get; set; }
        internal bool Entering { get; set; }
        internal bool IsShown { get; private set; }
        internal bool IsAnimating => Entering || _landed is not null;
        internal List<(string Kind, int Milliseconds, double Offset)> Calls { get; } = [];

        internal void Enter(int milliseconds = EnterMilliseconds, double offset = EnterOffset, Action? landed = null)
        {
            Calls.Add(("Enter", milliseconds, offset));
            _landed = null;
            IsShown = true;
            landed?.Invoke();
        }

        internal void Exit(int milliseconds = ExitMilliseconds, double offset = ExitOffset, Action? landed = null)
        {
            Calls.Add(("Exit", milliseconds, offset));
            if (!IsShown && _landed is null)
            {
                landed?.Invoke();
                return;
            }
            IsShown = false;
            _landed = landed;
            if (!HoldExit) Land();
        }

        internal void Collapse()
        {
            Calls.Add(("Collapse", 0, 0));
            _landed = null;
            IsShown = false;
        }

        internal void Land()
        {
            var landed = _landed;
            _landed = null;
            landed?.Invoke();
        }
    }

    /// <summary>Only the surrounding shell/UI endpoints are substitutes; its complete preview partial is production source.</summary>
    public sealed partial class ShellPage : FrameworkElement
    {
        private readonly AppSettings? _settings;
        private readonly EmbySession? _session;
        private readonly IServiceProvider? _services;
        private readonly Dictionary<string, LibraryRequest> _libraries = [];
        private readonly List<EmbyItem> _libraryViews = [];
        internal AppSettings Settings => _settings!;
        internal bool SidebarShown { get; set; } = true;
        internal Visibility ContentHostVisibility { get; set; } = Visibility.Visible;
        internal bool SidebarPaneShown => SidebarShown && ContentHostVisibility == Visibility.Visible;
        internal NavigationView Sidebar { get; } = new();
        internal FrameworkElement SidebarHost { get; } = new() { ActualWidth = 56 };
        // 订阅入口：接线与预览面板与库项共用，这里只给两项让浮层认得出 Tag 与标题。
        internal NavigationViewItem SidebarMoviePilotMovies { get; } = new()
            { Content = "订阅·电影", Tag = HomeLayout.MoviePilotMovies, XamlRoot = new() };
        internal NavigationViewItem SidebarMoviePilotSeries { get; } = new()
            { Content = "订阅·电视剧", Tag = HomeLayout.MoviePilotSeries, XamlRoot = new() };
        private readonly MoviePilotService? _moviePilotService = null;
        internal List<MoviePilotSubscription> OpenedSubscriptions { get; } = [];
        private void OpenSubscription(MoviePilotSubscription subscription) => OpenedSubscriptions.Add(subscription);
        internal Border LibraryPreviewPanel { get; } = new() { Width = 360, Visibility = Visibility.Collapsed };
        internal Grid LibraryPreviewCovers { get; } = new();
        internal TextBlock LibraryPreviewTitle { get; } = new();
        internal TextBlock LibraryPreviewMeta { get; } = new();
        internal TextBlock LibraryPreviewEmpty { get; } = new();
        internal ProgressRing LibraryPreviewLoading { get; } = new();
        internal Button LibraryPreviewMore { get; } = new();
        internal DispatcherQueue DispatcherQueue { get; } = new();
        internal List<EmbyItem> Played { get; } = [];
        internal List<EmbyItem> Opened { get; } = [];
        internal List<string> Navigated { get; } = [];
        internal bool PreviewWasClosedOnPlay { get; private set; }
        internal bool PreviewWasClosedOnOpen { get; private set; }
        internal bool Visible => LibraryPreviewPanel.Visibility == Visibility.Visible;
        internal string? DisplayedTag => _previewTag;
        internal NavigationViewItem? DisplayedAnchor => _previewAnchor;
        internal NavigationViewItem? HoverAnchor => _previewHoverAnchor;
        internal DispatcherQueueTimer OpenTimer => _previewOpenTimer!;
        internal DispatcherQueueTimer CloseTimer => DispatcherQueue.LastTimer is { } timer && timer != OpenTimer
            ? timer : throw new InvalidOperationException("尚未安排关闭");
        internal bool CloseRunning => DispatcherQueue.LastTimer is { IsRunning: true } timer && timer != OpenTimer;
        internal CancellationTokenSource? CurrentLoad => _previewLoad;
        internal SurfaceMotion? Motion => SurfaceMotion.Created.LastOrDefault(motion => ReferenceEquals(motion.Element, LibraryPreviewPanel));

        internal ShellPage(AppSettings settings, EmbySession session, IServiceProvider? services = null)
        {
            _settings = settings;
            _session = session;
            _services = services;
            ActualWidth = 760;
            ActualHeight = 650;
            LibraryPreviewPanel.XamlRoot = XamlRoot;
            Sidebar.XamlRoot = XamlRoot;
            PreviewClock.Now = 0;
            Native.PointerAvailable = true;
            InitializeLibraryPreview();
        }

        internal NavigationViewItem AddLibrary(EmbyItem library, double y)
        {
            _libraryViews.Add(library);
            var tag = HomeLayout.LibraryKey(library);
            _libraries.Add(tag, new LibraryRequest(library.Name, library.Id, library.CollectionType ?? "movies"));
            var anchor = new NavigationViewItem
            {
                Tag = tag,
                Content = library.Name,
                Origin = new Point(0, y),
                ActualWidth = 56,
                ActualHeight = 44,
                XamlRoot = XamlRoot
            };
            _previewDwells.Add(anchor, new PosterHoverDwell());
            return anchor;
        }

        internal void At(NavigationViewItem item, long now, int x = 20, int offsetY = 20)
        {
            PreviewClock.Now = now;
            Native.PointerPosition = new NativePoint { X = x, Y = (int)item.Origin.Y + offsetY };
        }

        internal void Enter(NavigationViewItem item, PointerDeviceType type = PointerDeviceType.Mouse, bool pressed = false)
            => OnSidebarLibraryPointerEntered(item, Event(type, pressed));
        internal void Move(NavigationViewItem item, PointerDeviceType type = PointerDeviceType.Mouse, bool pressed = false)
            => OnSidebarLibraryPointerMoved(item, Event(type, pressed));
        internal void Exit(NavigationViewItem item) => OnSidebarLibraryPointerExited(item, Event());
        internal void PressSidebar() => Sidebar.Press(Event(pressed: true));
        internal void InvokeNavigation(NavigationViewItem item) => SuppressLibraryPreview(item);
        internal bool Suppressed(NavigationViewItem item) => _previewDwells[item].IsSuppressed;
        internal Task Show(NavigationViewItem item) => ShowLibraryPreviewAsync(item, (string)item.Tag!);
        internal void Hide() => HideLibraryPreview();
        internal void HideNow() => HideLibraryPreviewNow();
        internal void More() => OnLibraryPreviewMoreClicked(LibraryPreviewMore, new());
        internal void EnterPanel() => OnLibraryPreviewPointerEntered(LibraryPreviewPanel, Event());
        internal void ExitPanel() => OnLibraryPreviewPointerExited(LibraryPreviewPanel, Event());
        internal void RebuildBoundary()
        {
            HideLibraryPreview();
            _previewDwells.Clear();
            _libraries.Clear();
            _libraryViews.Clear();
        }
        internal Task LoadImage(Image picture, FontIcon placeholder, EmbyItem item, EmbySessionScope scope, CancellationTokenSource load, EmbyImageStore images)
        {
            _previewImages = images;
            return LoadPreviewCoverAsync(picture, placeholder, item, scope, EmbyImageStore.Primary, 100, load);
        }
        internal bool IsCurrent(CancellationTokenSource load) => IsCurrentPreview(load);
        internal Task LoadSubscription(Image picture, FontIcon icon, Task<byte[]> bytes) =>
            LoadSubscription(picture, icon, "https://fixture.invalid/poster", (_, _) => bytes);
        internal Task LoadSubscription(Image picture, FontIcon icon, string? address,
            Func<string, CancellationToken, Task<byte[]>> fetch) =>
            LoadSubscriptionCoverAsync(fetch, picture, icon, new MoviePilotSubscription
            {
                Id = 1, Data = default, Media = new() { Title = "匿名订阅", PosterUrl = address }
            }, 100, CurrentLoad!);
        internal StackPanel SubscriptionCover(MoviePilotSubscription subscription) =>
            (StackPanel)CreateSubscriptionCover(100, 0, subscription, CurrentLoad!).Cell;
        internal void ReplaceLoadBoundary(CancellationTokenSource load) => _previewLoad = load;
        internal void ClickHandler(Button button, EmbyItem item, CancellationTokenSource load) => OnLibraryPreviewCoverClicked(button, item, load);
        internal void PlayHandler(Button button, EmbyItem item, CancellationTokenSource load) => OnLibraryPreviewPlayClicked(button, item, load);
        internal (FrameworkElement Frame, Image Picture, FontIcon Placeholder) Create(EmbyItem item, CancellationTokenSource load)
        {
            var (cell, picture, placeholder) = CreatePreviewCover(100, 0, item, load);
            return (((StackPanel)cell).Children.OfType<FrameworkElement>().First(), picture, placeholder);
        }
        private void OpenItem(EmbyItem item)
        {
            PreviewWasClosedOnOpen = !Visible && LibraryPreviewCovers.Children.Count == 0;
            Opened.Add(item);
        }
        private Task PlayAsync(EmbyItem item)
        {
            PreviewWasClosedOnPlay = !Visible && LibraryPreviewCovers.Children.Count == 0;
            Played.Add(item);
            return Task.CompletedTask;
        }
        private void GoTo(string tag) => Navigated.Add(tag);
        private void SyncSidebar() { }
        private static PointerRoutedEventArgs Event(PointerDeviceType type = PointerDeviceType.Mouse, bool pressed = false)
        {
            var args = new PointerRoutedEventArgs();
            args.Pointer.PointerDeviceType = type;
            args.Point.Properties.IsLeftButtonPressed = pressed;
            return args;
        }
    }
}

namespace Microsoft.UI.Xaml.Media
{
    internal class ImageSource;
}

namespace Momoka.Shell.Media
{
    internal sealed class Bitmap : Microsoft.UI.Xaml.Media.ImageSource;
    internal static class PosterLoader
    {
        internal static Func<byte[], int, Task<Bitmap?>> Decode { get; set; } = (_, _) => Task.FromResult<Bitmap?>(new());
        internal static Task<Bitmap?> DecodeAsync(byte[] bytes, int width) => Decode(bytes, width);
    }
}

namespace Momoka.Shell.Presentation
{
    internal sealed record LibraryRequest(string Title, string ParentId, string CollectionType);
}
