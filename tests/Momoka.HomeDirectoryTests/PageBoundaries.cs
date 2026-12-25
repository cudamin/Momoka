using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Services;

namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public class DependencyObject;
    public sealed class DataTemplate;
    public class FrameworkElement : DependencyObject { public Visibility Visibility { get; set; } = Visibility.Visible; }
    public sealed class XamlRootChangedEventArgs : EventArgs;
    public sealed class XamlRoot
    {
        public event Action<XamlRoot, XamlRootChangedEventArgs>? Changed;
        internal int ChangeSubscribers => Changed?.GetInvocationList().Length ?? 0;
        internal void RaiseChanged() => Changed?.Invoke(this, new());
    }
}
namespace Microsoft.UI.Xaml.Navigation
{
    public enum NavigationCacheMode { Disabled, Enabled }
    public enum NavigationMode { New, Back, Forward, Refresh }
    public sealed class NavigationEventArgs(NavigationMode mode) { public NavigationMode NavigationMode { get; } = mode; }
}
namespace Microsoft.UI.Xaml.Media.Animation
{
    public abstract class NavigationTransitionInfo;
    public sealed class EntranceNavigationTransitionInfo : NavigationTransitionInfo;
    public sealed class SuppressNavigationTransitionInfo : NavigationTransitionInfo;
}
namespace Microsoft.UI.Xaml.Controls
{
    public enum InfoBarSeverity { Informational, Success, Warning, Error }
    public class Page : FrameworkElement
    {
        public Frame? Frame { get; set; }
        public NavigationCacheMode NavigationCacheMode { get; set; }
    }
    public class DataTemplateSelector
    {
        protected virtual DataTemplate? SelectTemplateCore(object item) => null;
        protected virtual DataTemplate? SelectTemplateCore(object item, DependencyObject container) => null;
    }
    public sealed class ItemsRepeater
    {
        public object? ItemsSource { get; set; }
        public object? ItemTemplate { get; set; }
    }
    public sealed class Frame : FrameworkElement
    {
        public object? Content { get; set; }
        public List<object> BackStack { get; } = [];
        public List<object> ForwardStack { get; } = [];
        private int _cacheSize = 2;
        public List<int> CacheWrites { get; } = [];
        public static object CacheSizeProperty { get; } = new();
        private readonly Dictionary<long, Action<DependencyObject, object>> _callbacks = [];
        private long _sequence;
        internal int Watchers => _callbacks.Count;
        public int CacheSize
        {
            get => _cacheSize;
            set
            {
                CacheWrites.Add(value);
                if (_cacheSize == value) return;
                _cacheSize = value;
                foreach (var callback in _callbacks.Values.ToArray()) callback(this, CacheSizeProperty);
            }
        }
        public long RegisterPropertyChangedCallback(object property, Action<DependencyObject, object> callback)
        {
            if (property != CacheSizeProperty) throw new ArgumentException(nameof(property));
            _callbacks.Add(++_sequence, callback);
            return _sequence;
        }
        public void UnregisterPropertyChangedCallback(object property, long token)
        {
            if (property != CacheSizeProperty || !_callbacks.Remove(token)) throw new ArgumentException(nameof(token));
        }
        public int Navigations { get; private set; }
        public object? LastParameter { get; private set; }
        public object? LastTransition { get; private set; }
        public Type? LastPage { get; private set; }
        public void Navigate(Type page, object parameter, object? transition)
        {
            Navigations++;
            LastParameter = parameter;
            LastTransition = transition;
            LastPage = page;
            if (Content is not null) BackStack.Add(Content);
            Content = page == typeof(Momoka.Shell.Views.HomePage)
                ? new Momoka.Shell.Views.HomePage((Momoka.Shell.Views.HomeRequest)parameter) { Frame = this }
                : new object();
        }
    }
}
// 选择器只需要两个行类型标识。缓存、模板选择、解挂均由生产源码执行。
namespace Momoka.Shell.ViewModels { internal sealed class CardShelf; }
namespace Momoka.Shell.Presentation { internal sealed class MoviePilotHomeRow; }
namespace Momoka.Shell.Windowing { internal sealed class HostWindow; }
namespace Momoka.Shell.Platform
{
    internal interface ISystemLauncher { void OpenFolder(string path); void OpenUrl(string url); }
    internal sealed class SystemLauncher : ISystemLauncher
    {
        public void OpenFolder(string path) => throw new Momoka.Tests.AssertionException("匿名目录夹具禁止系统目录启动");
        public void OpenUrl(string url) => throw new Momoka.Tests.AssertionException("匿名目录夹具禁止系统浏览器启动");
    }
}
namespace Momoka.Shell.Media
{
    internal sealed class DoubanSession
    {
        internal void Attach(Microsoft.UI.Xaml.FrameworkElement host) { }
        internal void Dispose() { }
    }
}
namespace Momoka.Shell.Views
{
    internal sealed class BrowsePresentation
    {
        internal void Stop() { }
    }
    internal interface IShellContent { void Release(); }
    internal sealed partial class HomePage : Page, IShellContent
    {
        internal HomePage(HomeRequest request) => Request = request;
        public HomeRequest Request { get; }
    }
    internal sealed class LibraryPage;
    internal sealed class MusicLibraryPage;
    internal sealed class MoviePilotSubscriptionsPage;
    internal sealed class MoviePilotCalendarPage
    {
        internal const string Destination = "moviepilot:calendar";
    }
    internal sealed record MoviePilotCalendarRequest(MoviePilotService? Service, MoviePilotSettings Settings, Momoka.AniBt.AniBtClient AniBt);
    internal sealed record MoviePilotSubscriptionsRequest(MoviePilotService Service, string Key, Action<MoviePilotSubscription> Open,
        Action<MoviePilotMedia>? OpenMedia = null)
    {
        // 与 Views/MoviePilotSubscriptionsPage.xaml.cs 里那一份同值：主页面板新增的「MP 订阅库」入口按这两个
        // 成员导航，夹具少了它们就编译不过（2026-11-10 合并后全方案构建红在 Momoka.HomeDirectoryTests）。
        internal const string LibraryKey = "mp-subscriptions";
        internal const string LibraryTitle = "MP 订阅库";
        internal string Title => Key == LibraryKey ? LibraryTitle : HomeLayout.FixedTitle(Key)!;
    }
    internal sealed class LibraryRequest
    {
        public const string SearchTag = "search";
        public const string FavoritesTag = "favorites";
        public IServiceProvider Services { get; init; } = null!;
        public string Title { get; init; } = "";
        public string Tag { get; init; } = "";
        public string? ParentId { get; init; }
        public EmbySessionScope? Source { get; init; }
        public string? CollectionType { get; init; }
        // 与 ShellPage.xaml.cs 同值：媒体库根条目带的 Emby Subviews，传给 LibraryViewModel 决定分区签。
        public IReadOnlyList<string>? Subviews { get; init; }
        public static LibraryRequest Favorites(IServiceProvider services) => new() { Services = services, Title = "favorites", Tag = FavoritesTag };
        // 与 Presentation/LibraryRequest.cs 的 ForLibrary 同签名：ShellPage 的库根目录改为经它构造。
        public static LibraryRequest ForLibrary(IServiceProvider services, EmbyItem view, string tag, EmbySessionScope? source) => new()
        {
            Services = services,
            Title = view.Name,
            Tag = tag,
            ParentId = view.Id,
            Source = source,
            CollectionType = view.CollectionType,
            Subviews = view.Subviews is { Count: > 0 } subviews ? [.. subviews] : null
        };
    }
    internal sealed class FavoritesBoundary : IDisposable
    {
        public void Attach(EmbySession session) { }
        public Task RefreshAsync() => Task.CompletedTask;
        public void Clear() { }
        public void Dispose() { }
    }
    internal sealed class SignInBoundary : Microsoft.UI.Xaml.FrameworkElement
    {
        internal Momoka.Shell.ViewModels.SignInViewModel ViewModel { get; } = new();
        internal event EventHandler? SignedIn;
        internal SignInBoundary() => ViewModel.SignedIn += (_, e) => SignedIn?.Invoke(this, e);
        public void Detach() => ViewModel.Detach();
        internal void Attach(ISettingsService settings, EmbySession session, CredentialVault vault) => ViewModel.Attach(settings, session, vault);
        internal void Prepare(ServerProfile? server = null, bool newAccount = false, AccountProfile? account = null) => ViewModel.Prepare(server, newAccount, account);
        internal void ShowRestoring(string name) => ViewModel.ShowRestoring(name);
    }
    internal sealed partial class ShellPage
    {
        private readonly BrowsePresentation _browsePresentation = new();
        private const string Category = "fixture-shell";
        private static readonly Dictionary<string, string> Hosted = [];
        private readonly LoadGeneration _identityLoads = new();
        private readonly Dictionary<string, LibraryRequest> _libraries = [];
        private readonly List<EmbyItem> _libraryViews = [];
        private readonly List<object> _backTrails = [];
        private readonly List<object> _forwardTrails = [];
        private readonly List<Crumb> _trail = [];
        private string? _current;
        private bool _librariesFailed;
        private string _displayedSources = "";
        private readonly EmbySession? _session;
        private readonly IServerCapabilities? _capabilities;
        private readonly IServiceProvider? _services;
        private readonly ISettingsService? _settings;
        private readonly LoadGeneration _aggregateLoads = new();
        private readonly AccountModeBoundary _accountMode = new();
        private int _sourceOperations;
        private bool _pendingSourcesChange;
        private bool SignInVisible => SignIn.Visibility == Microsoft.UI.Xaml.Visibility.Visible;
        private ToggleBoundary AggregateModeItem { get; } = new();
        private MenuBoundary AccountMenu { get; } = new();
        private PlayerBoundary Player { get; } = new();
        private CloseBoundary? _settingsWindow = null;
        private DispatchBoundary DispatcherQueue { get; } = new();
        private readonly Windowing.HostWindow? _window = null;
        private readonly MoviePilotService? _moviePilotService = null;
        private bool CalendarAvailable => false;
        private FavoritesBoundary Favorites { get; } = new();
        private SignInBoundary SignIn { get; } = new();
        private Microsoft.UI.Xaml.FrameworkElement ContentHost { get; } = new();
        private Microsoft.UI.Xaml.FrameworkElement AccountButton { get; } = new();
        internal Microsoft.UI.Xaml.Controls.Frame ContentFrame { get; } = new();
        internal IReadOnlyList<EmbyItem> Directory => _libraryViews;
        internal List<string> Notices { get; } = [];
        private AppSettings Settings { get; }
        private sealed record Crumb(string Label, string Tag);

        internal ShellPage(EmbySession session, AppSettings settings, ISettingsService? settingsService = null,
            CredentialVault? vault = null, Momoka.Shell.Services.SubtitleTranslationController? translation = null)
        {
            _session = session;
            _capabilities = new CapabilitiesBoundary();
            _services = new ServicesBoundary(translation);
            Settings = settings;
            _settings = settingsService;
            if (settingsService is not null && vault is not null)
            {
                SignIn.Attach(settingsService, session, vault);
                SubscribeAccountEvents();
            }
        }
        internal Task Enter() => EnterShellAsync();
        internal Task Retry() => RetryLibrariesAsync();
        internal void ResetContent() => ReleaseContent();
        internal IReadOnlyList<EmbyItem> HomeSnapshot => (ContentFrame.Content as HomePage)?.Request.LibraryViews ?? [];
        internal void LeaveForOtherPage()
        {
            _current = "different-page";
            ContentFrame.Content = new object();
        }
        internal void InvalidateVisit() => _identityLoads.Cancel();
        internal void RevokeHomeAccess() => _session!.SignOut();
        private void RebuildSidebarLibraries() { }
        private void SyncSidebar() { }
        private void ShowAccount(string? username, string? server) { }
        private void FillSwitchMenus() { }
        private void RememberTrail() { }
        private void SyncChrome() { }
        // 搜索弹层由 ShellPage.xaml 生成，夹具不编译 XAML；退出与释放路径调用到的关闭入口按生产同名留边界。
        private SearchModalBoundary MoviePilotSearch { get; } = new();
        private void CloseMoviePilotSearch() => MoviePilotSearch.Hide();
        private sealed class SearchModalBoundary
        {
            internal bool IsOpen { get; private set; }
            internal void Hide() => IsOpen = false;
        }
        private void Notify(string message, Microsoft.UI.Xaml.Controls.InfoBarSeverity severity) => Notices.Add(message);
        private void OpenSubscription(MoviePilotSubscription subscription) => throw new Momoka.Tests.AssertionException("夹具不打开订阅");
        private void OpenMoviePilotMedia(MoviePilotMedia media) => throw new Momoka.Tests.AssertionException("夹具不打开热门媒体");
        private void ShowSettings(string category) => throw new Momoka.Tests.AssertionException("夹具不打开设置");
        private void OpenSearch() => throw new Momoka.Tests.AssertionException("夹具不打开搜索");
        private sealed class CapabilitiesBoundary : IServerCapabilities
        {
            public Version? ServerVersion => null;
            public bool? IsAdministrator => false;
            public Task ProbeAsync(CancellationToken token = default) => Task.CompletedTask;
        }
        private sealed class ServicesBoundary(Momoka.Shell.Services.SubtitleTranslationController? translation) : IServiceProvider
        {
            public object? GetService(Type serviceType) => serviceType == typeof(Momoka.Shell.Services.SubtitleTranslationController) ? translation
                : serviceType == typeof(Momoka.Shell.Media.DoubanSession) ? null
                : throw new Momoka.Tests.AssertionException("夹具不创建产品服务");
        }
    }
}
