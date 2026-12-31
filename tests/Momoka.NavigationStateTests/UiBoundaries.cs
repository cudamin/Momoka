using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Services;

// Only platform/page-model boundaries are simulated. The extracted page visits and shell
// navigation methods execute unchanged, without a HWND, saved account or media request.
namespace Microsoft.UI.Xaml
{
    public class FrameworkElement { public object? Tag { get; set; } }
    public sealed class RoutedEventArgs : EventArgs;
}
namespace Microsoft.UI.Xaml.Navigation
{
    public enum NavigationMode { New, Back, Forward }
    public sealed class NavigationEventArgs(object? parameter, NavigationMode mode = NavigationMode.New) : EventArgs
    {
        public object? Parameter { get; } = parameter;
        public NavigationMode NavigationMode { get; } = mode;
    }
}
namespace Microsoft.UI.Xaml.Media.Animation
{
    public abstract class NavigationTransitionInfo;
    public sealed class SuppressNavigationTransitionInfo : NavigationTransitionInfo;
}
namespace Microsoft.UI.Xaml.Controls
{
    public class Page : FrameworkElement
    {
        internal Task FirstFrameForTest { get; set; } = Task.CompletedTask;
        protected virtual void OnNavigatedTo(NavigationEventArgs args) { }
        protected virtual void OnNavigatedFrom(NavigationEventArgs args) { }
        internal void VisitForTest(object? request, NavigationMode mode = NavigationMode.New) => OnNavigatedTo(new(request, mode));
        internal void LeaveForTest(NavigationMode mode = NavigationMode.New) => OnNavigatedFrom(new(null, mode));
    }
    public sealed record EntryBoundary(Page Page, object Request);    // This models only the Frame's synchronous page hand-off and two history stacks.
    // It does not assert native Frame caching, rendering, input or event ordering.
    public sealed class Frame : FrameworkElement
    {
        private EntryBoundary? _current;
        public Page? Content
        {
            get => _current?.Page;
            set
            {
                if (value is not null) throw new InvalidOperationException("只允许导航或清空内容");
                Clearing?.Invoke();
                _current = null;
            }
        }
        internal Action? Clearing { get; set; }
        internal object? Request => _current?.Request;
        public List<EntryBoundary> BackStack { get; } = [];
        public List<EntryBoundary> ForwardStack { get; } = [];
        public bool CanGoBack => BackStack.Count > 0;
        public bool CanGoForward => ForwardStack.Count > 0;
        public int Navigations { get; private set; }
        public int BackNavigations { get; private set; }
        public int ForwardNavigations { get; private set; }
        internal bool FailNextBack { get; set; }
        internal bool FailNextForward { get; set; }
        [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(Content))]
        public bool Navigate(Type pageType, object request, object? transition = null)
        {
            if (_current is not null) { _current.Page.LeaveForTest(); BackStack.Add(_current); }
            ForwardStack.Clear();
            var page = (Page)Activator.CreateInstance(pageType)!;
            _current = new(page, request);
            page.VisitForTest(request);
            if (Content is null) throw new InvalidOperationException("测试导航未交接页面");
            Navigations++;
            return true;
        }
        public void GoBack(object? transition = null)
        {
            if (FailNextBack) { FailNextBack = false; throw new ArgumentException("Value does not fall within the expected range."); }
            if (_current is null || !CanGoBack) throw new InvalidOperationException("No backward frame entry");
            _current.Page.LeaveForTest(NavigationMode.Back);
            ForwardStack.Add(_current);
            _current = BackStack[^1]; BackStack.RemoveAt(BackStack.Count - 1);
            _current.Page.VisitForTest(_current.Request, NavigationMode.Back);
            BackNavigations++;
        }
        public void GoForward()
        {
            if (FailNextForward) { FailNextForward = false; throw new ArgumentException("Value does not fall within the expected range."); }
            if (_current is null || !CanGoForward) throw new InvalidOperationException("No forward frame entry");
            _current.Page.LeaveForTest(NavigationMode.Forward);
            BackStack.Add(_current);
            _current = ForwardStack[^1]; ForwardStack.RemoveAt(ForwardStack.Count - 1);
            _current.Page.VisitForTest(_current.Request, NavigationMode.Forward);
            ForwardNavigations++;
        }
    }
}
namespace Microsoft.Extensions.DependencyInjection
{
    internal static class BoundaryServiceExtensions
    {
        internal static T GetRequiredService<T>(this IServiceProvider services) =>
            services.GetService(typeof(T)) is T result ? result : throw new InvalidOperationException("Missing boundary service " + typeof(T).Name);
    }
}
namespace Momoka.Shell.ViewModels
{
    public sealed class MoviePilotSearchSnapshot;
    public sealed class MusicPlaybackViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public string CurrentKey => "";
        public void RaiseForTest() => PropertyChanged?.Invoke(this, new(nameof(CurrentKey)));
    }
    public sealed class MusicLibraryViewModel
    {
        public int Attaches { get; private set; }
        public int Reloads { get; private set; }
        public int Releases { get; private set; }
        public bool Busy { get; set; }
        public bool IsReady { get; set; }
        internal void Attach(Presentation.LibraryRequest request, EmbySession session, EmbyImageStore images) => Attaches++;
        internal void MarkPlaying(string key) { }
        internal Task ReloadAsync() { Reloads++; return Task.CompletedTask; }
        internal void Release() => Releases++;
    }
}
namespace Momoka.Shell.Platform
{
    internal interface ISystemLauncher;
}
namespace Momoka.Shell.Windowing
{
    internal sealed class HostWindow;
}
namespace Momoka.Shell.Views
{
    internal static class BrowsePresentation
    {
        internal static Task WaitToLoadLibraryAsync(Page page) => page.FirstFrameForTest;
    }

    internal sealed partial class ShellNavigationProbe
    {
        private sealed class Root { internal List<FrameworkElement> Children { get; } = []; }
        private readonly Root _root = new();
        internal IReadOnlyList<FrameworkElement> Children => _root.Children;
        private sealed record Options(Momoka.Infrastructure.AppPaths Paths);
        private readonly Options _options = new(new(Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"))));
        internal string Reports => _options.Paths.LogDirectory;
        internal List<(int Width, int Height, int Frames)> Sizes { get; } = [];
        private void ResizeInspect(int width, int height) => Sizes.Add((width, height, Children.Count));

        internal IDisposable Mount(DetailPage page, bool restore, Action? afterRemove = null) => MountProbePage(page, restore, afterRemove);
        internal Momoka.Infrastructure.AppPaths Paths(string folder) => CreateProbePaths(folder);
        internal Frame Start() => AddProbeFrame();
        internal static LibraryPage Open(Frame frame, LibraryRequest request) => NavigateLibrary(frame, request);
        internal void Clear(Frame frame, IShellContent? page, bool history) => ClearAndRemoveProbeFrame(frame, page, history);
        internal void Finish(Frame frame, string name, List<string> readings) => FinishDetailProbe(frame, name, readings);
        internal Task CheckAsync(Func<Frame, Task> check, bool restore = false) => WithProbeFrameAsync(check, restore);
        internal Task<DetailPage> DetailAsync(Frame frame, IServiceProvider services, EmbyItem item) =>
            NavigateDetailAsync(frame, services, item);

        private static Task LayoutAsync(DetailPage page) => page.IsReady
            ? Task.CompletedTask : throw new InvalidOperationException("详情页就绪前开始布局");
    }

    internal interface IShellActions { void SetTitleStrip(TitleStrip strip); }
    internal readonly record struct TitleStrip { internal static TitleStrip Plain => new(); }
    internal sealed class SectionBoundary : FrameworkElement
    {
        internal int Stops { get; set; }
    }
    internal static class HomeMotion
    {
        internal static UiAnimationLevel PreferenceLevel { get; private set; } = UiAnimationLevel.Full;
        internal static bool GpuPreferenceEnabled { get; private set; }
        internal static bool HardwareAccelerationRequested { get; private set; }
        internal static void ApplyPreference(UiAnimationLevel level, bool gpu, bool acceleration = false) =>
            (PreferenceLevel, GpuPreferenceEnabled, HardwareAccelerationRequested) = (level, gpu, acceleration);
        internal static void Stop(SectionBoundary target) => target.Stops++;
    }
    public sealed partial class MusicLibraryPage
    {
        private IShellActions? _actions;
        private LibraryRequest? _request;
        private ViewModels.MusicPlaybackViewModel? _music;
        private bool _released;
        public ViewModels.MusicLibraryViewModel ViewModel { get; } = new();
        internal object? RequestForTest => _request;
        internal bool ReleasedForTest => _released;
        internal int ArtworkDetachesForTest { get; private set; }
        internal int TrackArtworkStopsForTest { get; private set; }
        internal SectionBoundary WallHost { get; } = new();
        internal SectionBoundary TrackView { get; } = new();
        private FrameworkElement MusicRows { get; } = new();
        private void DetachWallArtwork() => ArtworkDetachesForTest++;
        private void DetachSearchInput() { }
        private void SetArtworkRealized(FrameworkElement root, bool realized)
        {
            if (!ReferenceEquals(root, MusicRows) || realized)
                throw new InvalidOperationException("导航释放边界仅允许结束曲目图片需求");
            TrackArtworkStopsForTest++;
        }
        private void PlaceSearchBox() { }
        private void OnMusicChanged(object? sender, PropertyChangedEventArgs args) { }
    }
    internal sealed record HomeRequest(IServiceProvider Services, IReadOnlyList<EmbyItem> LibraryViews,
        Windowing.HostWindow? Window, Action<MoviePilotSubscription> Open)
    {
        internal Action<string>? OpenSubscriptionLibrary { get; init; }
        internal Func<IReadOnlyList<EmbyItem>>? CurrentLibraryViews { get; init; }
        internal Action<EmbySessionScope, IReadOnlyList<EmbyItem>>? LibraryDirectoryUpdated { get; init; }
        internal bool SuppressShelfEntrance { get; init; }
        internal bool DeferRefresh { get; set; }
    }
    public sealed class HomePage : Page
    {
        protected override void OnNavigatedTo(NavigationEventArgs args) => Tag = "home";
        internal bool IsReady { get; set; } = true;
        internal string? Title { get; set; }
        internal List<string> Shots { get; } = [];
        internal string? ShowFirstCardMenu() { Shots.Add("menu"); return Title; }
        internal string? ShowCardPreviewForShot() { Shots.Add("preview"); return Title; }
    }

    // 只替代页面加载、卡片和命令出口。条目资格、参数选择、失败提示都由提取的原方法决定。
    internal sealed partial class DetailPage : Page, IShellContent
    {
        public object? NavigationRequest { get; private set; }
        protected override void OnNavigatedTo(NavigationEventArgs args) => NavigationRequest = args.Parameter;
        internal bool IsReady { get; set; }
        internal int Releases { get; private set; }
        internal Action? Releasing { get; set; }
        public void Release()
        {
            Releasing?.Invoke();
            Releases++;
        }

        internal EmbySession? _session;
        internal IShellActions? _actions;
        internal EmbyImageStore? _images;
        internal DetailPage ViewModel => this;
        internal EmbyItem? CurrentItem { get; set; }
        internal IReadOnlyList<EmbyItem> Episodes { get; } = [new() { Id = "episode" }];
        internal List<(ItemCommand Command, CardItem Card)> Panels { get; } = [];
        internal int Reloads { get; private set; }
        internal void Reload() => Reloads++;
    }
    internal sealed record CardItem(EmbyItem Item, EmbyImageStore Images, int Width)
    {
        internal bool AllowResumeRemoval { get; init; }
    }
    internal static class ItemCommands
    {
        internal static void Run(ItemCommand command, EmbySession session, IShellActions actions, DetailPage owner,
            CardItem card, IReadOnlyList<EmbyItem> siblings, Action changed)
        {
            if (session != owner._session || actions != owner._actions || card.Images != owner._images
                || !ReferenceEquals(siblings, owner.Episodes) || changed != owner.Reload)
                throw new InvalidOperationException("面板未沿用详情页的会话、命令、图片、选集或刷新回调");
            owner.Panels.Add((command, card));
        }
    }
    public sealed class LibraryPage : Page
    {
        protected override void OnNavigatedTo(NavigationEventArgs args) => Tag = (args.Parameter as LibraryRequest)?.Tag;
    }
    public sealed class MoviePilotSubscriptionsPage : Page;
    internal sealed class MoviePilotCalendarPage : Page
    {
        internal const string Destination = "moviepilot:calendar";
    }
    internal sealed record MoviePilotCalendarRequest(MoviePilotService? Service, MoviePilotSettings Settings, Momoka.AniBt.AniBtClient AniBt);
    internal sealed record MoviePilotSubscriptionsRequest(MoviePilotService Service, string Key, Action<MoviePilotSubscription> Open,
        Action<MoviePilotMedia>? OpenMedia = null)
    {
        internal const string LibraryKey = "mp-subscriptions";
        internal string Title => Key;
    }
    internal sealed class MenuBoundary { internal int Hides { get; private set; } internal void Hide() => Hides++; }
    internal sealed partial class ShellPage
    {
        private const string Category = "anonymous-navigation-fixture";
        private readonly IServiceProvider _services;
        private readonly EmbySession _session;
        private readonly Dictionary<string, LibraryRequest> _libraries = [];
        private readonly List<EmbyItem> _libraryViews = [];
        private static readonly Dictionary<string, string> Hosted = [];
        private readonly List<Crumb[]> _backTrails = [];
        private readonly List<Crumb[]> _forwardTrails = [];
        private readonly ObservableCollection<Crumb> _trail = [];
        private readonly Windowing.HostWindow? _window = null;
        private readonly MoviePilotService? _moviePilotService = null;
        private bool CalendarAvailable => false;
        private AppSettings Settings { get; } = new();
        private bool _closing;
        private string? _current;
        private readonly MenuBoundary AccountMenu = new();
        internal Frame ContentFrame { get; } = new();
        internal Task DetailReady { get; set; } = Task.CompletedTask;
        internal List<bool> DetailVisits { get; } = [];
        private Task ShowDetailAsync(bool episode)
        {
            DetailVisits.Add(episode);
            return DetailReady;
        }
        internal string? CurrentForTest => _current;
        internal ShellPage(IServiceProvider services, EmbySession session) { _services = services; _session = session; }
        internal void AddLibraryForTest(LibraryRequest request) => _libraries.Add(request.Tag, request);
        internal void BackForTest() => GoBack();
        internal void ForwardForTest() => GoForward();
        internal void AdoptForTest() => AdoptContentTag();
        internal void LeaveForHomeForTest() => GoTo("home");
        internal void ClosingForTest() => _closing = true;
        private void SyncChrome() { }
        private void PruneMoviePilotHistory() { }
        // 搜索弹层由 ShellPage.xaml 生成，夹具不编译 XAML；GoBack／GoForward 与关闭路径调用到的
        // 这两处按生产同名留边界，弹层打开状态在夹具里恒为收起。
        private SearchModalBoundary MoviePilotSearch { get; } = new();
        private void CloseMoviePilotSearch() => MoviePilotSearch.Hide();
        private sealed class SearchModalBoundary
        {
            internal bool IsOpen { get; private set; }
            internal void Hide() => IsOpen = false;
        }
        private static string SourcesStamp() => "anonymous";
        private void OpenSubscription(MoviePilotSubscription subscription) => throw new InvalidOperationException("No subscription navigation in this fixture");
        private void OpenMoviePilotMedia(MoviePilotMedia media) => throw new InvalidOperationException("No popular media navigation in this fixture");
        private void ApplyLibraryDirectory(EmbySessionScope source, IReadOnlyList<EmbyItem> views) => throw new InvalidOperationException("No directory reads in this fixture");
        private void ShowSettings(string category) => throw new InvalidOperationException("No settings window in this fixture");
        private void OpenSearch() => throw new InvalidOperationException("No search in this fixture");
    }
}
