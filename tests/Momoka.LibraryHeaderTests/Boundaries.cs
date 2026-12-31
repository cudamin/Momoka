using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Emby;

// Value-only WinUI boundaries. The fixture executes the actual page methods, not a layout engine.
namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public enum HorizontalAlignment { Left, Center, Right, Stretch }
    public enum FocusState { Unfocused, Keyboard, Programmatic }
    public sealed class XamlRoot { public (double Width, double Height) Size { get; set; } }
    public sealed class RoutedEventArgs : EventArgs { public object? OriginalSource { get; init; } }
    public class DependencyObject { public DependencyObject? VisualParent { get; set; } }
    public class UIElement : DependencyObject
    {
        public XamlRoot? XamlRoot { get; set; }
        public static object KeyDownEvent { get; } = new();
        public static object KeyUpEvent { get; } = new();
        private readonly List<(object Event, Delegate Handler)> _handlers = [];
        public int HandlerCount => _handlers.Count;
        public void AddHandler(object routed, Delegate handler, bool handledEventsToo) => _handlers.Add((routed, handler));
        public void RemoveHandler(object routed, Delegate handler) => _handlers.RemoveAll(item => item.Event == routed && item.Handler.Equals(handler));
    }
    public readonly record struct CornerRadius(double Value)
    {
        public CornerRadius(double topLeft, double topRight, double bottomRight, double bottomLeft) : this(topLeft) { }
    }
    public sealed class SizeChangedEventArgs(double height) : EventArgs
    {
        public (double Width, double Height) NewSize => (30, height);
    }
    public static class VisualStateManager
    {
        // Characterized by the 25416 real-window log: states on this UserControl were never entered.
        public static bool GoToState(object control, string state, bool transitions) => false;
    }
    public readonly record struct Thickness(double Left, double Top, double Right, double Bottom)
    {
        public Thickness(double value) : this(value, value, value, value) { }
    }
    public sealed record Style(string Key);
    public class FrameworkElement : UIElement
    {
        public double ActualWidth { get; set; } = 900;
        public double Width { get; set; }
        public double MaxWidth { get; set; }
        public double RowSpacing { get; set; }
        public double ColumnSpacing { get; set; }
        public bool CenterRows { get; set; } = true;
        public Visibility Visibility { get; set; }
        public HorizontalAlignment HorizontalAlignment { get; set; }
        public Thickness Margin { get; set; }
        public Thickness Padding { get; set; }
        public CornerRadius CornerRadius { get; set; }
        public Style? Style { get; set; }
        public object Parent { get; set; } = null!;
        internal int Row, Column, Span;
    }
    public sealed class Application
    {
        public static Application Current { get; } = new();
        public Dictionary<string, object> Resources { get; } = new()
        {
            ["EgPageMargin"] = new Thickness(32, 28, 32, 28),
            ["EgPageTabPadding"] = new Thickness(8, 2, 8, 2),
            ["EgLibraryHeaderMargin"] = new Thickness(20, 32, 20, 0),
            ["EgLibraryToolbarGap"] = 12d,
            ["EgSectionTitleStyle"] = new Style("EgSectionTitleStyle"),
            ["EgPageTitleStyle"] = new Style("EgPageTitleStyle"),
            ["EgSegmentedTrackCornerRadius"] = new CornerRadius(16, 16, 16, 16)
        };
    }
}
namespace Microsoft.UI.Xaml.Controls
{
    public enum AutoSuggestionBoxTextChangeReason { UserInput, ProgrammaticChange }
    public sealed class AutoSuggestBoxTextChangedEventArgs
    {
        public AutoSuggestionBoxTextChangeReason Reason { get; init; }
        public bool Current { get; init; } = true;
        public bool CheckCurrent() => Current;
    }
    public sealed class AutoSuggestBoxQuerySubmittedEventArgs { public string? QueryText { get; init; } }
    public sealed class Frame { public object? Content { get; set; } }
    public sealed class AutoSuggestBox : FrameworkElement
    {
        public bool IsLoaded => true;
        public TextBox Editor { get; } = new();
        public event EventHandler? Loaded;
        public event EventHandler? SizeChanged;
        public void Load() => Loaded?.Invoke(this, EventArgs.Empty);
        public void Resize() => SizeChanged?.Invoke(this, EventArgs.Empty);
        public string Text { get; set; } = "";
        public string PlaceholderText { get; set; } = "";
        public FocusState FocusState { get; set; }
        public bool Focus(FocusState state) { FocusState = state; return true; }
        public event Action<object, RoutedEventArgs>? LostFocus;
        public void LoseFocus() { FocusState = FocusState.Unfocused; LostFocus?.Invoke(this, new()); }
    }
    public sealed class TextBox : FrameworkElement;
    public sealed class ComboBoxItem : ContentControl;
    public sealed class ComboBox : FrameworkElement
    {
        public List<ComboBoxItem> Items { get; } = [];
        public event EventHandler? SelectionChanged;
        public event EventHandler? DropDownClosed;
        public void Close() => DropDownClosed?.Invoke(this, EventArgs.Empty);
        public int SelectedIndex
        {
            get;
            set { if (field == value) return; field = value; SelectionChanged?.Invoke(this, EventArgs.Empty); }
        }
    }
    public class UserControl : FrameworkElement { public Dictionary<string, object> Resources { get; } = new(); }
    public class Border : FrameworkElement;
    public class ContentControl : FrameworkElement { public object? Content { get; set; } }
    public sealed class StackPanel : FrameworkElement
    {
        public double Spacing { get; set; }
        public List<FrameworkElement> Children { get; } = [];
    }
    public sealed class Button : ContentControl
    {
        public int TabIndex { get; set; }
        public bool UseSystemFocusVisuals { get; set; }
        public event EventHandler? Click;
        public event Action<object, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs>? KeyDown;
        public bool Focus(FocusState state) => true;
        public void Invoke() => Click?.Invoke(this, EventArgs.Empty);
        public void Press(Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args) => KeyDown?.Invoke(this, args);
    }
    public class Grid : Microsoft.UI.Xaml.FrameworkElement
    {
        public static void SetRow(Microsoft.UI.Xaml.FrameworkElement item, int value) => item.Row = value;
        public static void SetColumn(Microsoft.UI.Xaml.FrameworkElement item, int value) => item.Column = value;
        public static void SetColumnSpan(Microsoft.UI.Xaml.FrameworkElement item, int value) => item.Span = value;
    }
    public class TextBlock : Microsoft.UI.Xaml.FrameworkElement { public string Text { get; set; } = ""; }
}
namespace Microsoft.UI.Xaml.Media
{
    public static class VisualTreeHelper { public static DependencyObject? GetParent(DependencyObject item) => item.VisualParent; }
}
namespace Microsoft.UI.Xaml.Input
{
    public static class FocusManager { public static object? Focused { get; set; } public static object? GetFocusedElement(object root) => Focused; }
    public delegate void KeyEventHandler(object sender, KeyRoutedEventArgs args);
    public sealed class KeyRoutedEventArgs : EventArgs
    {
        public Windows.System.VirtualKey Key { get; set; }
        public bool Handled { get; set; }
    }
}
namespace Windows.System { public enum VirtualKey { Up, Down, Left, Right, Home, End } }
namespace CommunityToolkit.WinUI.Controls
{
    public sealed class SegmentedItem : Microsoft.UI.Xaml.FrameworkElement { public object? Content { get; set; } }
}
namespace Momoka.Shell.Views
{
    public sealed class HeaderRequest
    {
        public bool IsSearch { get; set; }
        public Momoka.Emby.HomeLayout.HomeRowTarget? Row { get; set; }
    }
    public sealed class HeaderViewModel
    {
        public string SearchText { get; set; } = "";
        public bool IsSectionLibrary, IsFolderDrillDown, UsesListLayoutPage, IsUpcomingPage, IsFavoritesPage, IsLibraryDetailPage;
        public Momoka.Emby.MediaServerKind SourceServerKind { get; set; }
        public bool UsesNativeLayout => SourceServerKind == Momoka.Emby.MediaServerKind.FnNas;
        public bool UsesListLayout => SourceServerKind == Momoka.Emby.MediaServerKind.Jellyfin;
        public Visibility MoviePilotTabsVisibility { get; set; }
        public Visibility ExtendedSearchCategoriesVisibility { get; set; }
        public Visibility AlphaVisibility { get; set; } = Visibility.Collapsed;
        public LibraryView View { get; set; }
        public LibrarySection Section { get; set; }
        public int GridColumns { get; set; }
        public double CellWidth { get; set; }
        public bool IsBrowseIndex { get; set; }
        public void ResizeUpcoming(double width) { }
        public void ResizeFavorites(double width) { }
    }
    public sealed class HeaderTabs : FrameworkElement
    {
        public List<CommunityToolkit.WinUI.Controls.SegmentedItem> Items { get; } = [];
    }
    public sealed class HeaderSitePicker : FrameworkElement { public void SetCompact(double width) { } }

    public sealed partial class ShellPage
    {
        private sealed class HistoryPanel
        {
            public int Opens { get; private set; }
            public void Show() => Opens++;
        }

        private readonly HistoryPanel _searchHistory = new();
        internal int HistoryOpens => _searchHistory.Opens;
        internal AutoSuggestBox Box { get; } = new() { Width = 600, PlaceholderText = "搜索媒体库、订阅等" };
        internal ComboBox Source { get; } = new();
        internal TitleSearchBar Bar { get; }
        internal bool DelayLoad { get; init; }
        public ShellPage() => Bar = new TitleSearchBar(Box, Source, OpenSearch, () => TitleSearchPage);

        internal sealed record Session(bool IsSignedIn);
        internal sealed record SearchPanel(bool IsOpen);
        internal bool IsEnabled { get; set; } = true;
        internal bool _closing { get; set; }
        internal bool Starting { get; set; }
        internal object? _services { get; set; } = new();
        internal object? _settings { get; set; } = new();
        internal Session? _session { get; set; } = new(true);
        internal bool SignInVisible { get; set; }
        internal bool _musicPageOpen { get; set; }
        internal FrameworkElement Chrome { get; } = new();
        internal FrameworkElement ContentHost { get; } = new();
        internal FrameworkElement Player { get; } = new() { Visibility = Visibility.Collapsed };
        internal SearchPanel MoviePilotSearch { get; set; } = new(false);
        internal bool BrowsingShortcutsEnabled => CanHandleBrowsingShortcuts;
        private readonly Microsoft.UI.Xaml.Controls.Frame ContentFrame = new();
        public LibraryPage? Page { get => ContentFrame.Content as LibraryPage; set => ContentFrame.Content = value; }
        public int Navigations { get; private set; }
        internal void OpenSearch()
        {
            Navigations++;
            Bar.ClearDraft(); // 导航会同步清空标题栏，提交的来源和词须在此前保留。
            Page = new LibraryPage { IsLoaded = !DelayLoad };
            Page.Apply(search: true);
        }
        internal void ReceiveTitleFocus(object source, bool tab)
        {
            _titleSearchTabPending = tab;
            OnTitleSearchGotFocus(Box, new RoutedEventArgs { OriginalSource = source });
        }
        public void FocusTitle() => ActivateTitleSearch();
    }
    internal static class AutomationProperties
    {
        public static void SetName(ComboBox source, string name) { }
    }
    internal static class SearchSiteSlot
    {
        internal static void ConfigureSubmit(AutoSuggestBox box) { }
        internal static T? Find<T>(AutoSuggestBox box, string name) where T : FrameworkElement => box.Editor as T;
    }
    public sealed class HeaderAlphaBar : FrameworkElement
    {
        public double RailRightInset => 2;
        public bool Drawn { get; set; }
    }

    public sealed partial class LibraryPage : FrameworkElement
    {
        private bool _attaching;
        private readonly Thickness _lanePadding = new(0, 0, 20, 0);
        private readonly Thickness _alphaMargin = new(0, 0, 8, 0);
        private double? _storeInset;
        private readonly HeaderSettings _settings = new();
        private sealed class HeaderSettings { public AppSettings Settings { get; } = new(); }
        public UiSettings Ui => _settings.Settings.Ui;
        internal (bool IsSearch, bool BoxShown) SearchState => (_request.IsSearch, true);
        private readonly HeaderRequest _request = new();
        private readonly FrameworkElement _moviePilotPanel = new(), _moviePilotResources = new(), _moviePilotSubtitles = new(), _aniBtPanel = new();
        public HeaderViewModel ViewModel { get; } = new();
        public Grid HeaderLayout { get; } = new();
        public Grid PageRoot { get; } = new();
        public Grid HeaderGrid { get; } = new();
        public Grid ResourceSearchHost { get; } = new();
        public FrameworkElement UpcomingScroll { get; } = new() { Parent = new Grid() };
        public FrameworkElement UpcomingGroups { get; } = new() { Margin = new Thickness(0, 0, 20, 32) };
        public FrameworkElement FavoritesScroll { get; } = new();
        public FrameworkElement FavoritesGroups { get; } = new() { Margin = new Thickness(0, 0, 20, 32) };
        public FrameworkElement RecommendedRows { get; } = new() { Margin = new Thickness(0, 0, 20, 32) };
        public FrameworkElement LibraryBatchSurface { get; } = new();
        public FrameworkElement UpcomingLoadingPanel { get; } = new();
        public FrameworkElement UpcomingRetryButton { get; } = new();
        public FrameworkElement LibraryEmptyPanel { get; } = new() { Margin = new Thickness(24, 72, 24, 0) };
        public FrameworkElement TableScroll { get; } = new();
        public FrameworkElement CardWall { get; } = new() { Padding = new Thickness(0, 0, 20, 0) };
        public HeaderTabs SearchCategories { get; } = new();
        public FrameworkElement SearchCategoriesScroll { get; } = new();
        public FrameworkElement LibrarySectionsSurface { get; } = new();
        public FrameworkElement LibrarySections { get; } = new();
        public FrameworkElement ToolbarSurface { get; } = new();
        public FrameworkElement Toolbar { get; } = new();
        public FrameworkElement LibraryBrowseGroup { get; } = new();
        public FrameworkElement LibraryFilterChips { get; } = new();
        public FrameworkElement FnNasFilterPanel { get; } = new();
        public FrameworkElement PlexFilterPanel { get; } = new();
        public FrameworkElement EmbyContent { get; } = new();
        public FrameworkElement LibraryNoticeBar { get; } = new();
        public FrameworkElement LibraryTitle { get; } = new();
        public FrameworkElement SortButton { get; } = new();
        public FrameworkElement SearchSurface { get; } = new();
        public FrameworkElement SearchEntry { get; } = new();
        public Microsoft.UI.Xaml.Controls.AutoSuggestBox SearchInput { get; } = new();
        public FrameworkElement SearchForm { get; } = new();
        public HeaderAlphaBar Alpha { get; } = new() { Margin = new Thickness(0, 0, 8, 0) };
        private AutoSuggestBox? _titleInput;
        private Action? _refreshTitle;
        internal AutoSuggestBox SearchEditor => _titleInput ?? SearchInput;
        internal int SelectedSearchSource => SearchSource;
        internal object? NavigationRequest { get; set; } = new();
        internal bool IsLoaded { get; set; } = true;
        internal event Action<object, RoutedEventArgs>? Loaded;
        internal void Load() { IsLoaded = true; Loaded?.Invoke(this, new()); }
        internal List<(int Source, string Text)> Submissions { get; } = [];
        internal List<string> Edits { get; } = [];
        internal void ApplySearchEdit(string text) => Edits.Add(text);
        internal Task SubmitSearchAsync(string text)
        {
            Submissions.Add((SearchSource, text));
            return Task.CompletedTask;
        }
        internal void ChooseSearchSource(int source) { SearchSource = source; ApplyHeaderLayout(); }
        internal void SetTitleInput(AutoSuggestBox? input, Action? refresh)
        {
            _titleInput = input;
            _refreshTitle = refresh;
            ApplyHeaderLayout();
        }
        public ComboBox SourceTabs { get; } = new();
        public HeaderSitePicker SearchSitePicker { get; } = new() { Visibility = Visibility.Collapsed };
        public int SearchSource { get; set; }
        public bool SearchSourceAvailable { get; set; }
        public int HeaderApplies { get; private set; }
        private void RefreshWallMetrics() { }
        public void ApplyGridView() => ApplyAlphaResize();

        public void Apply(bool search = false, bool attaching = false, bool resume = false)
        {
            _request.IsSearch = search;
            _request.Row = resume ? Momoka.Emby.HomeLayout.HomeRowTarget.Resume : null;
            _attaching = attaching;
            ApplyHeaderLayout();
        }
    }
}
