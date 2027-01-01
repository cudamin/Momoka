using Momoka.MoviePilot;

// These are deliberately tiny framework boundaries for source-linked control flow, not WinUI fakes
// claiming rendered layout/input coverage. Nothing creates a window, contacts a server or reads config.
namespace Microsoft.UI.Xaml
{
    public class FrameworkElement : DependencyObject
    {
        public object? Tag { get; set; }
        public object? DataContext { get; set; }
        public Dictionary<object, object> Resources { get; } = [];
        public event EventHandler? Loaded;
        public event EventHandler? Unloaded;
        public void RaiseLoaded() => Loaded?.Invoke(this, EventArgs.Empty);
        public void RaiseUnloaded() => Unloaded?.Invoke(this, EventArgs.Empty);
        public double ActualHeight { get; set; } = 100;
        public double Y { get; set; }
        public List<DependencyObject> Children { get; } = [];
        public LibraryAnchorTransform TransformToVisual(FrameworkElement? _) => new(Y);
    }
    public sealed class LibraryAnchorTransform(double y)
    {
        public Windows.Foundation.Point TransformPoint(Windows.Foundation.Point _) => new(0, y);
    }
    public class RoutedEventArgs : EventArgs;
    public enum Visibility { Visible, Collapsed }
    public sealed class Application
    {
        public static Application Current { get; } = new();
        public Dictionary<string, object> Resources { get; } = [];
    }
}

namespace Microsoft.UI.Xaml.Navigation
{
    public sealed class NavigationEventArgs(object? parameter) : EventArgs
    {
        public object? Parameter { get; } = parameter;
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public enum InfoBarSeverity { Informational, Success, Warning, Error }
    public enum ContentDialogResult { None, Primary, Secondary }
    public sealed class ContentDialog;
    public class Page : Microsoft.UI.Xaml.FrameworkElement
    {
        protected virtual void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs args) { }
        protected virtual void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs args) { }
    }
    public class ToggleButton : Microsoft.UI.Xaml.FrameworkElement
    {
        public bool IsChecked { get; set; }
    }
    public sealed class StackPanel : Microsoft.UI.Xaml.FrameworkElement
    {
        public Microsoft.UI.Xaml.Visibility Visibility { get; set; }
    }
    public class ScrollViewer : Microsoft.UI.Xaml.FrameworkElement
    {
        public double VerticalOffset { get; set; }
        public double ViewportHeight { get; set; }
        public double ScrollableHeight { get; set; }
        public void ChangeView(double? horizontalOffset, double? verticalOffset, double? zoomFactor, bool disableAnimation) { }
    }
    public sealed class ScrollViewerViewChangedEventArgs : EventArgs;
}

namespace Momoka.Shell.ViewModels
{
    public sealed class MoviePilotSubscriptionsViewModel : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public string? PageCategory { get; private set; }
        internal void UsePageCategory(string key) =>
            PageCategory = key is Momoka.Emby.HomeLayout.MoviePilotMovies or Momoka.Emby.HomeLayout.MoviePilotSeries ? key : null;
        public int Reloads { get; private set; }
        public int Cancels { get; private set; }
        public int NavigationCancels { get; private set; }
        private bool _active;
        public bool Busy => false;
        public bool Working => false;
        public bool NoticeOpen => false;
        public bool IsReady => Reloads > 0;
        public double RowHeight => 300;
        public Microsoft.UI.Xaml.Visibility Visible => Microsoft.UI.Xaml.Visibility.Visible;
        public Microsoft.UI.Xaml.Visibility EmptyStateVisibility => Microsoft.UI.Xaml.Visibility.Visible;
        public Microsoft.UI.Xaml.Visibility LoadingVisibility => Microsoft.UI.Xaml.Visibility.Collapsed;
        public bool Loading => false;
        public List<MoviePilotSubscriptionCard> Movies { get; } = [];
        public List<MoviePilotSubscriptionCard> Series { get; } = [];
        public void Attach(MoviePilotService _) { _active = true; }
        public void Cancel() => Cancels++;
        internal void CancelForNavigation() { NavigationCancels++; _active = false; }
        public void RefreshAvailability() => PropertyChanged?.Invoke(this, new(nameof(Visible)));
        public bool Owns(MoviePilotSubscriptionCard card) => _active && (Movies.Contains(card) || Series.Contains(card));
        public Task ReloadAsync() { Reloads++; return Task.CompletedTask; }
    }
    public sealed class MoviePilotSubscriptionCard(MoviePilotSubscription subscription)
    {
        public MoviePilotSubscription Subscription { get; } = subscription;
    }
}

namespace Momoka.Shell.Views
{
    internal sealed class MoviePilotSubscriptionHistoryView : Microsoft.UI.Xaml.FrameworkElement
    {
        public MoviePilotSubscriptionHistoryView ViewModel => this;
        public bool Busy { get; set; }
        public int Reloads { get; private set; }
        public Task ReloadAsync() { Reloads++; return Task.CompletedTask; }
        public Microsoft.UI.Xaml.Visibility Visibility { get; set; } = Microsoft.UI.Xaml.Visibility.Collapsed;
        public int Attaches { get; private set; }
        public int Detaches { get; private set; }
        public int Activations { get; private set; }
        public int Deactivations { get; private set; }
        public string? MediaType { get; private set; }
        public bool CanChooseType { get; private set; }
        public void Attach(MoviePilotService service, string mediaType, bool canChooseType, ViewModels.ConfirmRequest confirm)
        {
            Attaches++;
            MediaType = mediaType;
            CanChooseType = canChooseType;
        }
        public void Detach() => Detaches++;
        public Task ActivateAsync() { Activations++; return Task.CompletedTask; }
        public void Deactivate() => Deactivations++;
    }

    internal static class ConfirmDialog
    {
        public static ViewModels.ConfirmRequest ForLibrary(Microsoft.UI.Xaml.FrameworkElement owner, Func<Microsoft.UI.Xaml.Controls.ContentDialog, Task<Microsoft.UI.Xaml.Controls.ContentDialogResult>> show)
            => (_, _, _) => Task.FromResult(false);
    }

    internal static class MoviePilotDialog
    {
        public static Task<Microsoft.UI.Xaml.Controls.ContentDialogResult> ShowAsync(Microsoft.UI.Xaml.Controls.ContentDialog dialog, MoviePilotService? service)
            => Task.FromResult(Microsoft.UI.Xaml.Controls.ContentDialogResult.None);
    }

    internal sealed class MoviePilotSubscriptionsView
    {
        public ViewModels.MoviePilotSubscriptionsViewModel ViewModel { get; } = new();
        public Microsoft.UI.Xaml.Visibility Visibility { get; set; } = Microsoft.UI.Xaml.Visibility.Visible;
        public int Attaches { get; private set; }
        public int Detaches { get; private set; }
        public int Releases { get; private set; }
        public string? RowKey { get; private set; }
        public void AttachRow(MoviePilotHomeSubscriptions owner, object row, MoviePilotService service,
            Action<MoviePilotSubscription> open)
        {
            Attaches++;
            RowKey = ((MoviePilotHomeRow)row).Key;
        }
        public void DetachRow() => Detaches++;
        public void Release() => Releases++;
    }

    // 墙视图的边界替身：只记录宿主页面交给它的接线与轮询收放信号，不创建 WinUI 控件或定时器。
    // 真实 DispatcherTimer 的启停住在墙视图 code-behind，由运行期 UI 探针覆盖，不在本契约项目证明。
    internal sealed class MoviePilotSubscriptionWallView : Microsoft.UI.Xaml.FrameworkElement
    {
        public Microsoft.UI.Xaml.Visibility Visibility { get; set; } = Microsoft.UI.Xaml.Visibility.Collapsed;
        public int Attaches { get; private set; }
        public int Detaches { get; private set; }
        public bool Active { get; private set; }
        public void Attach(MoviePilotHomeSubscriptions owner, MoviePilotService service, Action<MoviePilotSubscription> open)
        {
            Attaches++;
            Active = true;
        }
        public void Detach()
        {
            Detaches++;
            Active = false;
        }
    }

    // 详情标签的分区仍在页面里，边界替身只记「接没接上、是哪个入口、要不要小标题」。
    internal sealed class MoviePilotSubscriptionPosterWallView
    {
        public Microsoft.UI.Xaml.Visibility Visibility { get; set; } = Microsoft.UI.Xaml.Visibility.Visible;
        public int Attaches { get; private set; }
        public int Detaches { get; private set; }
        public string? Key { get; private set; }
        public bool ShowHeads { get; private set; }
        public void Attach(MoviePilotHomeSubscriptions owner, MoviePilotService service,
            Action<MoviePilotSubscription> open, string key, bool showHeads)
        {
            Attaches++;
            Key = key;
            ShowHeads = showHeads;
        }
        public void Detach() => Detaches++;
    }

    internal sealed class MoviePilotPopularViewModel
    {
        public bool Loading { get; set; }
        public bool LoadingMore { get; set; }
        public int Retries { get; private set; }
        public void Retry() => Retries++;
        public int Prepares { get; private set; }
        public int Releases { get; private set; }
        public string? Type { get; private set; }
        public bool Active { get; private set; }
        public int MoreLoads { get; private set; }
        public void Prepare(MoviePilotService service, string type, Action<MoviePilotMedia>? open)
        {
            Prepares++;
            Type = type;
        }
        public Task ActivateAsync() { Active = true; return Task.CompletedTask; }
        public void Deactivate() => Active = false;
        public void Release() { Releases++; Active = false; }
        public Task LoadMoreIfNeededAsync(double verticalOffset, double viewport, double scrollableHeight)
        {
            MoreLoads++;
            return Task.CompletedTask;
        }
    }

    internal sealed class MoviePilotSubscriptionPopularView : Microsoft.UI.Xaml.FrameworkElement
    {
        public Microsoft.UI.Xaml.Visibility Visibility { get; set; } = Microsoft.UI.Xaml.Visibility.Collapsed;
        public MoviePilotPopularViewModel ViewModel { get; } = new();
        public void Deactivate() => ViewModel.Deactivate();
        public void Release() => ViewModel.Release();
        public int Refreshes { get; private set; }
        public void Refresh() => Refreshes++;
    }

    // 换标签淡入的记账替身：只记下页面要求哪一块淡入、多长多远；真实时间轴由 UiMotionTests 用生产代码证明。
    internal static class HomeMotion
    {
        internal static List<(Microsoft.UI.Xaml.FrameworkElement Element, int Delay, int DurationMs, double Distance)> Reveals { get; } = [];
        internal static void Reveal(Microsoft.UI.Xaml.FrameworkElement element, int delay, int durationMs, double distance) =>
            Reveals.Add((element, delay, durationMs, distance));
    }

    public sealed partial class MoviePilotSubscriptionsPage
    {
        internal sealed class TextBoundary { public string Text { get; set; } = ""; }
        internal sealed class BindingBoundary
        {
            public int Updates { get; private set; }
            public void Update() => Updates++;
        }
        private readonly MoviePilotSubscriptionPosterWallView PosterWall = new();
        private readonly MoviePilotSubscriptionWallView Wall = new();
        private readonly MoviePilotSubscriptionPopularView Popular = new();
        private readonly MoviePilotSubscriptionHistoryView History = new();
        private readonly Microsoft.UI.Xaml.Controls.StackPanel DetailPanel = new();
        private readonly Microsoft.UI.Xaml.Controls.ToggleButton DetailTabButton = new();
        private readonly Microsoft.UI.Xaml.Controls.ToggleButton SubscriptionsTabButton = new();
        private readonly Microsoft.UI.Xaml.Controls.ToggleButton PopularTabButton = new();
        private readonly Microsoft.UI.Xaml.Controls.ToggleButton HistoryTabButton = new();
        private readonly Microsoft.UI.Xaml.Controls.ScrollViewer Scroller = new();
        private readonly TextBoundary EmptyText = new();
        private readonly BindingBoundary Bindings = new();
        private void InitializeComponent() { }

        internal string? ContractTitle => (NavigationRequest as MoviePilotSubscriptionsRequest)?.Title;
        internal string ContractEmptyText => EmptyText.Text;
        internal string? ContractPageCategory => _owner?.ViewModel.PageCategory;
        internal Microsoft.UI.Xaml.Visibility ContractWallVisibility => Wall.Visibility;
        internal Microsoft.UI.Xaml.Visibility ContractDetailVisibility => DetailPanel.Visibility;
        internal Microsoft.UI.Xaml.Visibility ContractDetailToolbar(Microsoft.UI.Xaml.Visibility movies, Microsoft.UI.Xaml.Visibility series)
            => DetailToolbarVisibility(movies, series);
        internal string ContractCategoryNote => CategoryNote("电影计数", "电视剧计数");
        internal Microsoft.UI.Xaml.Visibility ContractPopularVisibility => Popular.Visibility;
        internal Microsoft.UI.Xaml.Visibility ContractHistoryVisibility => History.Visibility;
        internal int ContractWallAttaches => Wall.Attaches;
        internal int ContractWallDetaches => Wall.Detaches;
        internal bool ContractWallActive => Wall.Active;
        internal int ContractPosterWallAttaches => PosterWall.Attaches;
        internal int ContractPosterWallDetaches => PosterWall.Detaches;
        internal string? ContractPosterWallKey => PosterWall.Key;
        internal bool ContractPosterWallHeads => PosterWall.ShowHeads;
        internal int ContractPopularPrepares => Popular.ViewModel.Prepares;
        internal int ContractPopularReleases => Popular.ViewModel.Releases;
        internal string? ContractPopularType => Popular.ViewModel.Type;
        internal bool ContractPopularActive => Popular.ViewModel.Active;
        internal int ContractHistoryAttaches => History.Attaches;
        internal int ContractHistoryDetaches => History.Detaches;
        internal int ContractHistoryActivations => History.Activations;
        internal int ContractHistoryDeactivations => History.Deactivations;
        internal string? ContractHistoryMediaType => History.MediaType;
        internal bool ContractHistoryCanChooseType => History.CanChooseType;
        internal int ContractPopularMoreLoads => Popular.ViewModel.MoreLoads;
        internal SubscriptionLibraryTab ContractTab => _tab;
        internal MoviePilotPopularViewModel ContractPopular => Popular.ViewModel;
        internal MoviePilotSubscriptionHistoryView ContractHistory => History;
        internal Microsoft.UI.Xaml.Visibility ContractTabEmptyVisibility => TabEmptyVisibility();
        internal Microsoft.UI.Xaml.Visibility ContractTabLoadingVisibility => TabLoadingVisibility();
        internal void ContractClickTab(string tab)
        {
            var sender = tab switch
            {
                "detail" => (object)DetailTabButton,
                "popular" => PopularTabButton,
                "history" => HistoryTabButton,
                _ => SubscriptionsTabButton
            };
            OnTabClicked(sender, new Microsoft.UI.Xaml.RoutedEventArgs());
        }
        internal Microsoft.UI.Xaml.FrameworkElement ContractPanel(string tab) => tab switch
        {
            "detail" => DetailPanel,
            "popular" => Popular,
            "history" => History,
            _ => Wall
        };
        internal void ContractScrollToEnd() => OnScrollerViewChanged(Scroller, new());
        internal void ContractNavigateTo(object? request) => OnNavigatedTo(new(request));
        internal void ContractNavigateFrom() => OnNavigatedFrom(new(null));
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public class Brush;
}

namespace Momoka.Shell.Platform
{
    public interface IUiDispatcher
    {
        bool Post(Action work);
        void Run(Action work);
    }
    internal interface IClipboard { void SetText(string text); }
    internal interface ISystemLauncher
    {
        void OpenFolder(string path);
        void OpenUrl(string url);
    }
}

namespace Momoka.Shell.Views
{
    internal interface IShellActions
    {
        void Notify(string message, Microsoft.UI.Xaml.Controls.InfoBarSeverity severity);
    }
}
