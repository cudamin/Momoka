using System.Collections.ObjectModel;
using System.Reflection;
using System.Xml.Linq;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;

namespace Momoka.Shell.ViewModels
{
    internal sealed class CardShelf
    {
        internal string HomeKey { get; set; } = "";
        internal double RowHeight { get; set; } = 180;
        internal bool OnScrim { get; set; }
    }
}

namespace Momoka.Shell.Presentation
{
    internal sealed class MoviePilotHomeRow
    {
        internal double RowHeight { get; set; }
    }
}

namespace Momoka.Shell.Views
{
    internal sealed class ShelfStrip : FrameworkElement
    {
        internal List<PosterCard> RealizedCards { get; } = [];
        internal void ForEachRealizedCard(Action<PosterCard> apply)
        {
            foreach (var card in RealizedCards) apply(card);
        }
    }
    internal static class GlyphPulse
    {
        internal static void Stop(FrameworkElement target) => target.Opacity = 1;
    }
    internal sealed partial class PosterCard : FrameworkElement
    {
        private readonly CaptionWatchBoundary _watch = new();
        private readonly PosterHoverDwell _hoverDwell = new();
        private readonly HoverScrollWatchBoundary _hoverScrollWatch = new();
        private bool _live = true;
        // 抽取的生产切片只读 _hovered、只写 _snapHoverOverlay，夹具替身保留字段供切片编译。
#pragma warning disable CS0649, CS0414
        private bool _hovered;
        private bool _scrollMaskShown;
        private bool _snapHoverOverlay;
#pragma warning restore CS0649, CS0414
        private void AnimateCard(bool snapOverlay = false) { _ = snapOverlay; }
        internal void ChangeCard(CardItem? item = null) => OnCardChanged(this, new DependencyPropertyChangedEventArgs { NewValue = item });
        internal Grid? WideBackground { get; private set; }
        internal Grid? FolderTiles { get; private set; }
        internal Grid? LibraryTiles { get; private set; }
        internal int LayerLoads { get; private set; }
        private object FindName(string name)
        {
            LayerLoads++;
            return name switch
            {
                nameof(WideBackground) => WideBackground = new Grid(),
                nameof(FolderTiles) => FolderTiles = new Grid(),
                nameof(LibraryTiles) => LibraryTiles = new Grid(),
                _ => throw new ArgumentException(name)
            };
        }
        internal static BitmapImage? ReadSource(bool active, BitmapImage? image) => TileSource(active, image);
        private int _cardVisit;
        internal int CardVisit => _cardVisit;
        internal FrameworkElement WatchedGlyphs { get; private set; } = null!;
        internal FrameworkElement FavoriteGlyphs { get; private set; } = null!;
        internal void LoadActions()
        {
            WatchedGlyphs = new();
            FavoriteGlyphs = new();
        }
        private void ApplyCaptionStyles() { }
        private void ClosePreview(bool immediately) { }
        private void CancelHoverDwell() { }
        private void ResetMotion() { }
        internal object? XamlRoot { get; set; }
        internal DemandCard? Card { get; set; }
        internal FrameworkElement Root { get; } = new()
        {
            RenderTransform = new CompositeTransform(),
            TestUseLocalCoordinates = true
        };
        internal TextBlock TitleLine { get; } = new()
        {
            Text = "Anonymous series",
            ActualHeight = 24,
            TestTop = 52,
            TestUseLocalCoordinates = true
        };
        internal TextBlock SubLine { get; } = new()
        {
            Text = "S01E07 - Episode 7",
            ActualHeight = 18,
            TestTop = 82,
            TestUseLocalCoordinates = true
        };
        internal TextBlock SourceLine { get; } = new()
        {
            Text = "Anonymous account",
            ActualHeight = 18,
            TestTop = 106,
            TestUseLocalCoordinates = true
        };
        internal PosterCard()
        {
            TestUseLocalCoordinates = true;
            TestChildren.Add(Root);
            Root.TestParent = this;
            foreach (var text in new[] { TitleLine, SubLine, SourceLine })
            {
                Root.TestChildren.Add(text);
                text.TestParent = Root;
            }
            var xaml = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "PosterCard.xaml"));
            XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var (name, line) in new[] { ("TitleLine", TitleLine), ("SubLine", SubLine) })
            {
                var node = xaml.Descendants().Single(element => element.Attribute(xamlNamespace + "Name")?.Value == name);
                if (node.Attribute("Loaded")?.Value is { } loaded)
                {
                    var method = GetType().GetMethod(loaded, BindingFlags.Instance | BindingFlags.NonPublic)
                        ?? throw new InvalidOperationException("Missing production caption Loaded handler " + loaded);
                    line.Loaded += method.CreateDelegate<EventHandler<RoutedEventArgs>>(this);
                }
                if (node.Attribute("SizeChanged")?.Value is { } sizeChanged)
                {
                    var method = GetType().GetMethod(sizeChanged, BindingFlags.Instance | BindingFlags.NonPublic)
                        ?? throw new InvalidOperationException("Missing production caption SizeChanged handler " + sizeChanged);
                    line.SizeChanged += method.CreateDelegate<EventHandler<SizeChangedEventArgs>>(this);
                }
            }
        }
    }
    internal sealed class CardItem
    {
        internal bool FnNasWide { get; init; }
        internal bool FolderCollage { get; init; }
        internal bool LibraryWall { get; init; }
        internal void ClaimCard(PosterCard card) { }
        internal void ReleasePoster(PosterCard card, bool keepWaiting) { }
    }
    internal sealed class CaptionWatchBoundary
    {
        internal void Enter() { }
        internal void Leave() { }
    }
    /// <summary>滚动监听是 UI 归属边界；本夹具只编译常驻订阅调用，不驱动滚动事件。</summary>
    internal sealed class HoverScrollWatchBoundary
    {
        internal void Watch() { }
        internal void Stop() { }
    }
    /// <summary>物理光标读数边界；本夹具不模拟滚轮后的静止闸门。</summary>
    internal static class HoverScrollSensor
    {
        internal static void Scrolled() { }
        internal static bool AllowsPointer() => true;
        internal static bool ScrollingRecently() => false;
        internal static bool TryReadPointerOver(FrameworkElement target, out (int X, int Y) position)
        {
            position = default;
            return false;
        }
        internal static void Reset() { }
    }
    internal sealed class HomeRowsLayout
    {
        internal double Spacing { get; set; } = 4;
    }
    internal sealed class ShelfHead : FrameworkElement;
    internal sealed class TestHomeState
    {
        internal bool LibraryOnBanner { get; set; }
        internal CardShelf? LibraryShelf { get; set; }
        internal List<CardShelf> Shelves { get; } = [];
        internal List<object> Slides { get; } = [new object()];
        internal HomeLibraryPlacement LibraryPlacement { get; set; } = HomeLibraryPlacement.BelowCarousel;
        internal Action<bool>? PublishLayout { get; set; }
        internal int CancelCalls { get; private set; }
        // This is an input/publication boundary, not a copy of HomeViewModel's collection logic.
        internal void SetLibraryOverlay(bool on)
        {
            LibraryOnBanner = on;
            PublishLayout?.Invoke(on);
        }
        internal void Cancel() => CancelCalls++;
    }
    internal sealed class TestBanner : FrameworkElement
    {
        internal FrameworkElement InfoBlock { get; } = new() { RenderTransform = new TranslateTransform(), TestTop = 100 };
        internal double LibraryOverlayRightInset { get; set; } = 36;
        internal double LibraryOverlayBottomInset { get; set; }
        internal bool RailShown { get; set; }
        internal CarouselLayout Layout { get; set; }
        internal double MainColumnWidth { get; set; } = 660;
        internal double NaturalBandHeight { get; set; } = 400;
        internal CornerRadius CardCornerRadius { get; private set; }
        internal void SetCardCornerRadius(CornerRadius radius) => CardCornerRadius = radius;
        internal bool OverlayOn { get; private set; }
        internal double OverlayHeight { get; private set; }
        internal int SetLibraryOverlayCalls { get; private set; }
        internal void SetLibraryOverlay(bool on, double height)
        {
            SetLibraryOverlayCalls++;
            OverlayOn = on;
            OverlayHeight = height;
            InfoBlock.TestTop = on ? 20 : 100;
        }
    }
    internal sealed class TestWindow
    {
        internal bool PlayerLayer { get; set; }
        internal event Action? PlayerLayerEnded;
        internal void EndPlayerLayer()
        {
            PlayerLayer = false;
            PlayerLayerEnded?.Invoke();
        }
    }
    internal sealed class TestShellActions
    {
        internal TitleStrip Current { get; private set; }
        internal void SetTitleStrip(TitleStrip strip) => Current = strip;
        internal int HeaderRefreshes { get; private set; }
        internal void RefreshHomeHeader() => HeaderRefreshes++;
    }
    internal sealed class TestSubscriptions
    {
        internal void Release() { }
    }
    internal static class ShellPrefs
    {
        internal static event Action? Changed;
        internal static event Action<Momoka.Configuration.UiSettings>? HomeLibraryEntriesChanged;
        internal static event Action<Momoka.Configuration.UiSettings>? HomeLibraryCoverChanged;
        internal static event Action<Momoka.Configuration.UiSettings>? HomeDragPagingChanged;
        internal static event Action<Momoka.Configuration.UiSettings>? EmbyRealtimeChanged;
        internal static int RealtimeSubscribers => EmbyRealtimeChanged?.GetInvocationList().Length ?? 0;
        internal static event Action<Momoka.Configuration.UiSettings>? AppearanceChanged;
        internal static int HomeLibraryCoverSubscribers => HomeLibraryCoverChanged?.GetInvocationList().Length ?? 0;
        internal static void NotifyHomeLibraryEntries(Momoka.Configuration.UiSettings ui) => HomeLibraryEntriesChanged?.Invoke(ui);
        internal static void NotifyHomeDragPaging(Momoka.Configuration.UiSettings ui) => HomeDragPagingChanged?.Invoke(ui);
        internal static void NotifyAppearance(Momoka.Configuration.UiSettings ui) => AppearanceChanged?.Invoke(ui);
        internal static void Notify() => Changed?.Invoke();
    }
    internal static class HomeMotion
    {
        internal static bool AnimationsEnabled { get; set; } = true;
        internal static int EnterStops { get; private set; }
        internal static void Enter(HomePage page, ItemsRepeater rows, int count) => page.EntranceCalls++;
        internal static FrameworkElement? TargetOf(FrameworkElement row) => row;
        internal static void Stop(FrameworkElement row)
        {
            if (row.RenderTransform is TranslateTransform drift) drift.Y = 0;
            row.Opacity = 1;
        }
        internal static void StopEnter(ItemsRepeater rows)
        {
            EnterStops++;
            foreach (var row in rows.Elements.Values) Stop(row);
        }
    }

    public sealed partial class HomePage
    {
        public HomePage()
        {
            // Read the production XAML event names; a missing hook must leave the behavior test red.
            var page = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "HomePage.xaml"));
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var (name, element) in new (string, FrameworkElement)[] { ("Scroller", Scroller), ("ShelfRepeater", ShelfRepeater) })
            {
                var node = page.Descendants().Single(node => node.Attribute(xaml + "Name")?.Value == name);
                if (node.Attribute("SizeChanged")?.Value is not { } handler) continue;
                var method = GetType().GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("Missing production size handler " + handler);
                element.SizeChanged += method.CreateDelegate<EventHandler<SizeChangedEventArgs>>(this);
            }
            WireLoaded();
        }

        private const string Category = "主页";
        private const double LibraryOverlayBaseWidth = 660;
        private Momoka.Diagnostics.NavigationTimingRun? _timing;
        private readonly DispatcherQueueTimer _watch = new();
        private TestWindow? _window = new();
        private TestShellActions? _actions = new();
        private TestHomeSettings? _homeSettings = new();
        private const double ChromeHeight = 48;
        private int _homeLibraryFlowIndex;
        internal TestHomeState ViewModel { get; } = new();
        internal ObservableCollection<object> HomeRows { get; } = [];
        internal TestSubscriptions Subscriptions { get; } = new();
        internal TestBanner Banner { get; } = new() { ActualWidth = 1280, ActualHeight = 400 };
        internal FrameworkElement BannerZone { get; } = new();
        internal Border BannerCard { get; } = new();
        internal FrameworkElement Overlay { get; } = new();
        internal Momoka.Configuration.UiSettings Ui => _homeSettings!.Settings.Ui;
        internal TitleStrip CurrentTitle => _actions!.Current;
        internal void ApplyCarousel() => SyncCarouselLayout();
        internal void NotifyAppearance(Momoka.Configuration.UiSettings ui) => OnAppearanceChanged(ui);
        internal FrameworkElement LibraryOverlay { get; } = new()
        {
            RenderTransform = new TranslateTransform(),
            ActualHeight = 180,
            TestTop = 260
        };
        internal ContentControl LibraryHost { get; } = new();
        internal ItemsRepeater ShelfRepeater { get; } = new() { Layout = new HomeRowsLayout { Spacing = 4 } };
        internal ScrollView Scroller { get; } = new() { ActualHeight = 900 };
        internal int HeaderRefreshes => _actions!.HeaderRefreshes;
        internal int EntranceCalls { get; set; }
        internal void SuppressShelfEntrance() => _shelfEntranceSuppressed = true;
        internal bool RestoringHeader => _restoringHeaderScroll;
        internal void ScrollHeader(double offset)
        {
            Scroller.VerticalOffset = offset;
            OnHeaderViewChanged(Scroller, new object());
        }
        internal void BeginHeaderRestore(double offset) => BeginHeaderScrollRestore(offset);
        internal void ExpireHeaderRestore()
        {
            _headerRestoreArmedAt = Environment.TickCount64 - 1000;
            _headerRestoreTimer?.Fire();
        }
        internal void TickHeaderRestore() => _headerRestoreTimer?.Fire();
        internal void CompleteHeaderRestore(int correlation) =>
            OnHeaderScrollCompleted(Scroller, new ScrollingScrollCompletedEventArgs { CorrelationId = correlation });
        internal void SetPendingHeaderRestore(double? offset) => _restoredScroll = offset;
        internal HomeFoldMotion? MainMotion => _fold;
        internal HomeFoldMotion? LateMotion => _foldLate;
        internal bool EntranceSuppressed => _entranceSuppressed;
        internal bool HasSettings => _homeSettings is not null;
        internal DispatcherQueueTimer? Retry => _foldRetry;
        internal void Apply() => ApplyLibraryChrome();
        internal void UpdateFold() => UpdateLibraryOverlay();
        internal void QueueFold() => ScheduleFold();
        internal void QueueOverlay() => ScheduleOverlay();
        internal void EndPlayerLayer() => OnPlayerLayerEnded();
        internal void SetPlayerLayer(bool on) => _window!.PlayerLayer = on;
        internal void ExpireSettle() => _foldPlacedAt = Environment.TickCount64 - 10000;
        internal void ClearBefore() => _before = null;
        internal void SetBefore(double? strip, double? info = null) =>
            _before = new FoldSites(new Dictionary<object, double>(), strip, info);
        internal void SetReal(bool real) => _foldReal = real;
        internal void ResumeVisit() { _released = false; _navigation++; }
        internal void ResumeLibraryPosterDemand() => ResumeLibraryPosters();
        internal void SetPlaced(bool on) => _foldOn = on;
        internal (double Line, bool HasNext)? ReadCoversLine() => MeasureCoversLine();
        internal void BindCaptionGeometry(PosterCard card)
        {
            var page = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "HomePage.xaml"));
            var node = page.Descendants().Single(element => element.Name.LocalName == "PosterCard");
            if (node.Attribute("CaptionGeometryChanged")?.Value is not { } handler) return;
            var method = GetType().GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Missing production caption handler " + handler);
            card.CaptionGeometryChanged += method.CreateDelegate<EventHandler>(this);
        }
        internal void ReplaceMain(HomeFoldMotion motion) => _fold = motion;
        internal void ReplaceLate(HomeFoldMotion motion) => _foldLate = motion;
        internal void SetFlowIndex(int index) => _homeLibraryFlowIndex = index;
        private void OnShellPrefsChanged() { }
        private void OnHomeLibraryEntriesChanged(Momoka.Configuration.UiSettings ui) { }
        internal void UseHomeLibraryCoverPreferences() => ShellPrefs.HomeLibraryCoverChanged += OnHomeLibraryCoverChanged;
        private void OnHomeLibraryCoverChanged(Momoka.Configuration.UiSettings ui) { }
        internal void UseHomeDragPagingPreferences() => ShellPrefs.HomeDragPagingChanged += OnHomeDragPagingChanged;
        private void OnHomeDragPagingChanged(Momoka.Configuration.UiSettings ui) { }
        internal void UseRealtimePreferences() => ShellPrefs.EmbyRealtimeChanged += OnEmbyRealtimeChanged;
        private void OnEmbyRealtimeChanged(Momoka.Configuration.UiSettings ui) { }
        internal static Storyboard BoardOf(HomeFoldMotion motion) =>
            (Storyboard)(typeof(HomeFoldMotion).GetField("_board", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(motion) ?? throw new InvalidOperationException("Missing production storyboard"));
    }
    internal sealed class TestHomeSettings
    {
        internal Momoka.Configuration.AppSettings Settings { get; } = new()
        {
            Ui = new()
        };
    }
}

namespace Momoka.Shell.Presentation
{
    internal enum TitleStrip { Plain, OnScrim }
}
