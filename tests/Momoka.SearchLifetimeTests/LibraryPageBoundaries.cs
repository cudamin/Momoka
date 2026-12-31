// Only unused page controls/owners are boundaries. Release/OnNavigatedFrom/ApplySource/SearchSource and
// the source-tab handler with its switch reveal come verbatim from the current production file at every
// build; the MoviePilot panel/VM are complete.
namespace Microsoft.UI.Xaml.Navigation
{
    public sealed class NavigationEventArgs : EventArgs;
    public enum NavigationCacheMode { Disabled, Required, Enabled }
}
namespace Microsoft.UI.Xaml.Controls
{
    public class Page : Microsoft.UI.Xaml.FrameworkElement
    {
        public Microsoft.UI.Xaml.Navigation.NavigationCacheMode NavigationCacheMode { get; set; } = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Enabled;
        internal int Departures { get; private set; }
        protected virtual void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs args) { Departures++; }
    }
}
namespace Momoka.Shell
{
    internal static class ShellPrefs
    {
        internal static event Action<Momoka.Configuration.UiSettings>? AppearanceChanged;
        internal static void RaiseAppearanceChanged() => AppearanceChanged?.Invoke(new());
    }
}
namespace Momoka.Shell.Views
{
    internal sealed class SearchSourceTabs : Microsoft.UI.Xaml.FrameworkElement
    {
        internal int SelectedIndex { get; set; }
    }

    internal static class ItemMenuAvailability
    {
        internal static void Detach(Microsoft.UI.Xaml.FrameworkElement page) { }
    }

    public sealed partial class LibraryPage : Microsoft.UI.Xaml.Controls.Page
    {
        private bool _released;
        internal sealed class ResizeTimer
        {
            internal int Stops { get; private set; }
            internal void Stop() => Stops++;
        }
        internal readonly ResizeTimer _gridResize = new();
        internal Momoka.Diagnostics.NavigationTimingRun? _timing;
        private Momoka.MoviePilot.MoviePilotService? _moviePilot;
        private Momoka.Services.ISettingsService? _settings = null; // Unused owner boundary; no saved settings in this fixture.
        private int _navigation;
        private bool _waitingForNavigationFrame;
        internal int AppearanceChanges { get; private set; }
        internal List<(bool Released, bool WaitingForNavigation)> LoadingPosterUpdates { get; } = [];
        private void OnAppearanceChanged(Momoka.Configuration.UiSettings _) => AppearanceChanges++;
        private void UpdateLoadingPosters() => LoadingPosterUpdates.Add((_released, _waitingForNavigationFrame));
        internal void ObserveAppearanceFixture() => ShellPrefs.AppearanceChanged += OnAppearanceChanged;
        internal void StopObservingAppearanceFixture() => ShellPrefs.AppearanceChanged -= OnAppearanceChanged;
        internal void AwaitNavigationFrameFixture() => _waitingForNavigationFrame = true;
        // 批选择（第三批多选）是另一份夹具的面，这里没有它的控件、命令与权限通道；Release 里那几句
        // 退订与收尾因此落在替身上：_session 永远为空，块体不执行，EndSelection 什么都不做。
        // 写成属性而不是字段：这份夹具从不为它赋值，字段会招来 CS0649，而「这里没有会话」正是要说的意思。
        private Momoka.Emby.EmbySession? _session => null;
        private void EndSelection() { }
        private void EndSelectionImmediately() { }
        // 这一份夹具不承载整墙动效；真实 Release 里的复位与淡入标记收在同名生产方法里。
        private void ResetWallReveal() { }
        internal int ViewSwitchStops { get; private set; }
        private void StopViewSwitch() => ViewSwitchStops++;
        private void FinishSettingsClose() => SettingsOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        private void OnBatchPermissionsChanged(object? sender, Momoka.Emby.EmbySessionScope source) { }
        private void OnBatchSourcesChanged(object? sender, EventArgs args) { }
        // Search never owns a library window anchor; real Release still clears these inactive slots.
        internal object? _pendingAnchor;
        internal double? _pendingScroll;
        internal bool _restoringAnchor;
        private readonly LibraryLifetimeRequest _request = new();
        internal LibraryLifetimeViewModel ViewModel { get; } = new();
        private MoviePilotSearchPanel? _moviePilotPanel;
        private PanelBoundary? _moviePilotResources;
        private PanelBoundary? _moviePilotSubtitles;
        private PanelBoundary? _aniBtPanel;
        private PickerBoundary? _filterPane;
        internal MoviePilotSearchPanel MoviePilotPanel => _moviePilotPanel ??= new();
        internal PanelBoundary MoviePilotResources => _moviePilotResources ??= new();
        internal PanelBoundary MoviePilotSubtitles => _moviePilotSubtitles ??= new();
        internal PanelBoundary AniBtPanel => _aniBtPanel ??= new();
        internal PickerBoundary SearchSitePicker { get; } = new();
        internal PickerBoundary FilterPane => _filterPane ??= new();
        private MoviePilotSearchPanel EnsureMoviePilotPanel() => MoviePilotPanel;
        private PanelBoundary EnsureMoviePilotResources() => MoviePilotResources;
        private PanelBoundary EnsureMoviePilotSubtitles() => MoviePilotSubtitles;
        private PanelBoundary EnsureAniBtPanel() => AniBtPanel;
        internal SearchSourceTabs SourceTabs { get; } = new();
        internal Microsoft.UI.Xaml.FrameworkElement EmbyContent { get; } = new();
        internal Microsoft.UI.Xaml.FrameworkElement ToolbarSurface { get; } = new();
        internal Microsoft.UI.Xaml.FrameworkElement SettingsOverlay { get; } = new();
        // 浮层可冻结退场时钟，在生产关闭和释放路径之间验证命中与旧回调。
        internal Microsoft.UI.Xaml.FrameworkElement FilterOverlay { get; } = new();
        private LibraryPanelInput? _filterInput;
        private LibraryPanelInput? _settingsInput;
        internal Microsoft.UI.Xaml.Controls.Button SettingsButton { get; } = new();
        internal Microsoft.UI.Xaml.Controls.Button SettingsClose { get; } = new();
        private SurfaceMotion? _filterScrimMotion;
        private SurfaceMotion? _filterMotion;
        internal void OpenRootFilterFixture(bool closing)
        {
            _request.IsSearch = false;
            ViewModel.NavigationReuseEligible = true;
            _filterInput = new LibraryPanelInput(FilterOverlay, new(), new());
            _filterInput.Open();
            _filterScrimMotion = new SurfaceMotion(FilterScrim);
            _filterMotion = new SurfaceMotion(FilterPane);
            if (!closing) return;
            FilterPane.HoldClock = true;
            _filterMotion.Exit(140, 8, () => FilterOverlay.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed);
        }
        private SurfaceMotion? _settingsScrimMotion;
        private SurfaceMotion? _settingsMotion;
        internal Microsoft.UI.Xaml.FrameworkElement FilterScrim { get; } = new();
        internal Microsoft.UI.Xaml.FrameworkElement SettingsScrim { get; } = new();
        private PickerBoundary? _settingsPane;
        internal PickerBoundary OpenRootSettingsFixture()
        {
            _request.IsSearch = false;
            ViewModel.NavigationReuseEligible = true;
            SettingsClose.XamlRoot = SettingsButton.XamlRoot = SettingsOverlay.XamlRoot;
            SettingsClose.Parent = SettingsOverlay;
            SettingsButton.Focus(FocusState.Keyboard);
            _settingsInput = new LibraryPanelInput(SettingsOverlay, SettingsButton, SettingsClose);
            _settingsInput.Open();
            _settingsPane = new PickerBoundary { HoldClock = true };
            _settingsScrimMotion = new SurfaceMotion(SettingsScrim);
            _settingsMotion = new SurfaceMotion(_settingsPane);
            return _settingsPane;
        }
        internal Microsoft.UI.Xaml.FrameworkElement SearchUnavailableSurface { get; } = new();
        internal Microsoft.UI.Xaml.FrameworkElement SearchSourceHost { get; } = new();
        internal Microsoft.UI.Xaml.FrameworkElement SearchGroupsScroll { get; } = new();
        internal void ArmResultFixture(string text) => ArmSearchResultReveal(text);
        internal void ArriveResultFixture() => RevealSearchResultsIfPending();
        // 来源标签的钉定窗口与「用户自己选过」两枚标记：真页面由导航、指针按下与方向键写，这里由下面三个入口写。
        private bool _suppressSourceApply;
        private bool _pinningSource;
        private bool _sourceChosen;
        private int _requestedSource;
        internal Microsoft.UI.Xaml.Controls.TextBox SearchUnavailableTitle { get; } = new();
        internal Microsoft.UI.Xaml.Controls.TextBox SearchUnavailableMessage { get; } = new();
        internal Microsoft.UI.Xaml.Controls.TextBox SearchInput { get; } = new();
        internal bool _selecting;
        internal string? SavedSearchTerm => _request.SearchTerm;
        internal Momoka.Shell.ViewModels.MoviePilotSearchSnapshot? SavedMoviePilotSearch => _request.MoviePilotSearch;
        private double ContentScrollOffset => _request.IsSearch ? 73 : 0;
        internal int TypingCancellations { get; private set; }
        internal int HeaderUpdates { get; private set; }
        internal double SavedOffset => _request.ScrollOffset;
        internal int SavedCount => _request.LoadedCount;
        internal LibraryLifetimeRequest SavedSearch => _request;
        internal int Navigation => _navigation;
        private void CancelTyping() { TypingCancellations++; }
        private void ApplyHeaderLayout() { HeaderUpdates++; }
        private void RememberScrollAnchor(bool allowReleased = false) { }
        private void OnMoviePilotAvailabilityChanged(object? sender, EventArgs args) { }
        private void OnSearchSettingsChanged(object? sender, EventArgs args) { }
        // 来源钉定的窗口只属于真页面：这份夹具没有来源标签的 LayoutUpdated，收手是空操作。
        private void StopSourcePin() { }
        internal void AttachFixture(Momoka.MoviePilot.MoviePilotService service)
        {
            if (_moviePilot is { } old) old.AvailabilityChanged -= OnMoviePilotAvailabilityChanged;
            _released = false;
            _moviePilot = service;
            service.AvailabilityChanged += OnMoviePilotAvailabilityChanged;
            MoviePilotPanel.Attach(service, new Momoka.Tests.Launcher());
        }
        internal void SwitchFixture(int source) { SourceTabs.SelectedIndex = source; ApplySource(); }
        // 导航把请求的来源写进标签并钉住，来源标签加载后控件补发一次选中变化，用户按下标签再换：
        // 真页面里来源栏的指针和按键事件在选中变化之前记下「用户选的」。
        internal void NavigateSourceFixture(int source)
        {
            _requestedSource = source;
            _sourceChosen = false;
            _pinningSource = true;
            SourceTabs.SelectedIndex = source;
            ApplySource();
        }
        internal void SettleSourceFixture() => OnSourceChanged(SourceTabs, new());
        internal void ChooseSourceFixture(int source)
        {
            _sourceChosen = true;
            SourceTabs.SelectedIndex = source;
            OnSourceChanged(SourceTabs, new());
        }
        internal void NavigateFromFixture() => OnNavigatedFrom(new());
    }
    // 换来源淡入的记账替身：只记下页面要求哪一格淡入、多长多远；真实时间轴由 UiMotionTests 用生产代码证明。
    internal static class HomeMotion
    {
        internal static List<(Microsoft.UI.Xaml.FrameworkElement Element, int Delay, int DurationMs, double Distance)> Reveals { get; } = [];
        internal static Microsoft.UI.Xaml.FrameworkElement? LastStopped { get; private set; }
        internal static void Stop(Microsoft.UI.Xaml.FrameworkElement element) => LastStopped = element;
        internal static void Reveal(Microsoft.UI.Xaml.FrameworkElement element, int delay, int durationMs, double distance) =>
            Reveals.Add((element, delay, durationMs, distance));
    }
    internal sealed class LibraryLifetimeRequest
    {
        public bool IsSearch { get; set; } = true;
        public double ScrollOffset { get; set; }
        public int LoadedCount { get; set; }
        public string? SearchTerm { get; set; }
        public int SearchSource { get; set; }
        public double MoviePilotScrollOffset { get; set; }
        public Momoka.Shell.ViewModels.MoviePilotSearchSnapshot? MoviePilotSearch { get; set; }
    }
    internal sealed class LibraryLifetimeViewModel
    {
        public bool NavigationReuseEligible { get; set; }
        public int WindowStart => 0;
        public Microsoft.UI.Xaml.Visibility MoviePilotTabsVisibility { get; set; } = Microsoft.UI.Xaml.Visibility.Visible;
        public Microsoft.UI.Xaml.Visibility ToolbarVisibility { get; set; } = Microsoft.UI.Xaml.Visibility.Visible;
        public Microsoft.UI.Xaml.Visibility ExtendedSearchCategoriesVisibility { get; set; } = Microsoft.UI.Xaml.Visibility.Collapsed;
        public List<object> Cards { get; } = [new(), new(), new()];
        internal List<object> SearchGroups { get; } = [];
        internal List<object> MatchingSubscriptions { get; } = [];
        public int LoadedCount => Cards.Count;
        public bool NoticeOpen { get; set; }
        public string SearchText { get; set; } = "";
        internal int Cancels { get; private set; }
        internal int PosterReleases { get; private set; }
        internal int Resumes { get; private set; }
        internal int EmbySourceChanges { get; private set; }
        public void Cancel() { Cancels++; }
        public void ReleaseSearchPosters() { PosterReleases++; }
        public void SetEmbySourceActive(bool active) { EmbySourceChanges++; }
        public void Resume(bool reload)
        {
            if (reload) throw new InvalidOperationException("同页切来源不能自动读取");
            Resumes++;
        }
    }
    internal sealed class PanelBoundary : Microsoft.UI.Xaml.FrameworkElement
    {
        internal int Releases { get; private set; }
        public void Release() { Releases++; }
        // 缓存预读属于真实 MoviePilotVersionsView；这一份边界只证明来源切换接上了它。
        internal System.Threading.Tasks.Task LoadCachedResultsAsync() => System.Threading.Tasks.Task.CompletedTask;
    }
    internal static class LibraryMotion
    {
        internal static void Stop(Microsoft.UI.Xaml.FrameworkElement target) => target.HoldClock = false;
    }
    internal sealed class PickerBoundary : Microsoft.UI.Xaml.FrameworkElement
    {
        internal FrameworkElement Content { get; } = new() { HoldClock = true };
        internal int Closes { get; private set; }
        public void ClosePopup() { Closes++; }
        public void Dismiss() { Closes++; }
    }
    /// <summary>设置与筛选浮层由替身直接完成动画。</summary>
    internal sealed class SurfaceMotion
    {
        private readonly Microsoft.UI.Xaml.FrameworkElement _element;
        private System.Action? _landed;
        internal SurfaceMotion(Microsoft.UI.Xaml.FrameworkElement element, bool horizontal = false) { _element = element; }
        internal bool IsAnimating => _landed is not null;
        internal void Enter(int milliseconds, double offset, System.Action? landed = null, double startOpacity = 0)
            => Change(landed);
        internal void Exit(int milliseconds, double offset, System.Action? landed = null) => Change(landed);
        private void Change(System.Action? landed)
        {
            _element.MotionRequests++;
            _landed = landed;
            _element.Finish = () => { var callback = _landed; _landed = null; callback?.Invoke(); };
            if (!_element.HoldClock) _element.Finish();
        }
        internal void Collapse() { _landed = null; }
        internal void Settle() { _landed = null; }
    }
}
