using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Momoka.Diagnostics;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;

namespace Momoka.Shell.Presentation;

/// <summary>每次导航独立选择呈现方式；首帧与图片门控不依赖动效完成。</summary>
internal enum BrowseMotion
{
    None,
    Fade,
    Native,
    ConnectedPending,
    ConnectedStarted
}

/// <summary>
/// 新页当拍淡入，首帧之后才放行图片处理。侧栏切库也在首帧之后填充列表。
/// 普通导航淡入，前进和返回只沿历史方向轻移。首帧、垂直锚点与命中不等动画落定。
/// </summary>
internal sealed class BrowsePresentation(Frame frame)
{
    private static readonly AsyncLocal<Task?> ImageGate = new();
    private static readonly ConditionalWeakTable<Frame, BrowsePresentation> Owners = new();
    // 只用于无等待者时的快路径。任一窗口仍在等首帧，就按原来的 Frame 归属查询。
    private static int _pendingImageGates;
    private readonly UISettings _systemSettings = new();
    private TaskCompletionSource? _images;
    private NavigationTimingRun? _timing;
    private FrameworkElement? _page;
    private RoutedEventHandler? _loaded;
    private RoutedEventHandler? _unloaded;
    private EventHandler<object>? _rendering;
    private Storyboard? _motion;
    private EventHandler<object>? _completed;
    private bool _watchingPreference;
    private SettingsPreferenceWatch? _preferenceWatch;
    private BrowseMotion _presentation;
    private bool _prioritizeFirstFrame;
    private int _historyDirection;
    private bool _interrupted;
    private int _generation;

    /// <summary>
    /// 图片调用保留自己导航的等待；未由浏览导航启动的调用立即继续。
    /// AsyncLocal 随异步请求流动，另一个窗口或后续导航不会替换旧请求的门控。
    /// </summary>
    internal static Task WaitForImagesAsync()
    {
        var gate = ImageGate.Value ?? Task.CompletedTask;
        if (!gate.IsCompleted) NavigationTiming.Mark("browse-images-wait");
        return gate;
    }

    /// <summary>
    /// WinRT 的 Loaded/导航回调未必带着发起方的 ExecutionContext，原生控件按所属 Frame 捕获。
    /// 没有注册的浏览 Frame 直接继续，不借用同线程其他窗口的等待。
    /// </summary>
    internal static Task WaitForImagesAsync(DependencyObject owner)
    {
        if (Volatile.Read(ref _pendingImageGates) == 0) return Task.CompletedTask;
        for (DependencyObject? current = owner; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            var frame = current as Frame ?? (current as Page)?.Frame;
            if (frame is null) continue;
            if (!Owners.TryGetValue(frame, out var presentation) || presentation._images is null) return Task.CompletedTask;
            var gate = presentation._images.Task;
            if (!gate.IsCompleted) presentation._timing?.Mark("browse-images-wait");
            return gate;
        }
        return Task.CompletedTask;
    }

    /// <summary>只等待本次侧栏导航所属页面的首帧，其他入口继续当拍加载列表。</summary>
    internal static Task WaitToLoadLibraryAsync(Page page) =>
        page.Frame is { } frame && ReferenceEquals(frame.Content, page)
        && Owners.TryGetValue(frame, out var owner) && owner._prioritizeFirstFrame && owner._images is { } gate
            ? gate.Task
            : Task.CompletedTask;

    internal void Begin(BrowseMotion presentation = BrowseMotion.Fade, bool prioritizeFirstFrame = false,
        NavigationMode navigationMode = NavigationMode.New)
    {
        _interrupted = _motion is not null;
        Stop();
        _historyDirection = navigationMode switch
        {
            NavigationMode.Back => -1,
            NavigationMode.Forward => 1,
            _ => 0
        };
        // 离线视图模型夹具和未上树的启动路径没有可提交的帧，不给它们制造永远等不到的门。
        if (frame.XamlRoot is null) return;
        _images = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Increment(ref _pendingImageGates);
        _presentation = presentation;
        _prioritizeFirstFrame = prioritizeFirstFrame;
        _timing = NavigationTiming.Capture();
        ImageGate.Value = _images.Task;
        Owners.Remove(frame);
        Owners.Add(frame, this);
    }

    internal void Attach()
    {
        if (_images is null) return;
        if (frame.Content is not FrameworkElement page)
        {
            Stop();
            return;
        }

        _page = page;
        var generation = _generation;
        _unloaded = (_, _) =>
        {
            if (generation == _generation && ReferenceEquals(_page, page)) Stop();
        };
        page.Unloaded += _unloaded;

        // Frame 已经接到新页，先淡入，再等目标页完成初次布局。
        if (_prioritizeFirstFrame && _presentation == BrowseMotion.Fade) StartMotion(generation);
        if (page.IsLoaded) Start(page, generation);
        else
        {
            _loaded = (_, _) =>
            {
                if (generation != _generation || !ReferenceEquals(_page, page)) return;
                page.Loaded -= _loaded;
                _loaded = null;
                Start(page, generation);
            };
            page.Loaded += _loaded;
        }
    }

    private void Start(FrameworkElement page, int generation)
    {
        if (generation != _generation || !ReferenceEquals(frame.Content, page)) return;

        _rendering = (_, _) =>
        {
            if (generation != _generation || !ReferenceEquals(_page, page)) return;
            DetachRendering();
            _timing?.Mark("browse-first-frame");
            // Rendering 是提交当前帧之前的事件。低优先级回调与异步续接把内容加载留到首帧之后。
            if (!frame.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (generation != _generation || !ReferenceEquals(_page, page)) return;
                ReleaseImages();
            })) ReleaseImages();
        };
        CompositionTarget.Rendering += _rendering;

        if (!_prioritizeFirstFrame && _presentation == BrowseMotion.Fade) StartMotion(generation);
    }

    /// <summary>关联动画只接管呈现；首帧图片门控始终继续，失败恢复原页面淡入。</summary>
    internal static void ResolveConnectedMotion(Frame frame, bool started)
    {
        if (!Owners.TryGetValue(frame, out var owner) || owner._presentation != BrowseMotion.ConnectedPending) return;
        owner._presentation = started ? BrowseMotion.ConnectedStarted : BrowseMotion.Fade;
        if (!started && owner._page?.IsLoaded == true) owner.StartMotion(owner._generation);
    }

    private void StartMotion(int generation)
    {
        if (!HomeMotion.AnimationsEnabled || frame.XamlRoot is null || _motion is not null) return;

        var motion = new Storyboard();
        var from = _interrupted ? 0.92 : 0.8;
        var duration = _interrupted ? 115 : 180;
        motion.AddDouble(frame, "Opacity", from, 1, duration);
        if (!_interrupted && _historyDirection != 0 && frame.RenderTransform is TranslateTransform drift)
            motion.AddDouble(drift, "X", _historyDirection * 9, 0, duration);
        _motion = motion;
        _completed = (_, _) =>
        {
            if (generation == _generation && ReferenceEquals(_motion, motion)) StopMotion();
        };
        motion.Completed += _completed;
        frame.Opacity = from;
        try
        {
            WatchPreference();
            motion.Begin();
            _timing?.Mark("browse-motion-start");
        }
        catch (Exception error)
        {
            StopMotion();
            Log.Warn("浏览导航", "页面淡入失败，直接显示内容", error);
        }
    }

    private void WatchPreference()
    {
        if (_watchingPreference) return;
        _watchingPreference = true;
        HomeMotion.PreferenceChanged += OnPreferenceChanged;
        var watch = new SettingsPreferenceWatch(this);
        _preferenceWatch = watch;
        _systemSettings.AnimationsEnabledChanged += watch.OnChanged;
    }

    private void OnPreferenceChanged()
    {
        if (!HomeMotion.AnimationsEnabled) StopMotion();
    }

    private sealed class SettingsPreferenceWatch(BrowsePresentation owner)
    {
        internal bool Active { get; set; } = true;
        internal void OnChanged(UISettings sender, object args)
        {
            if (!Active) return;
            var generation = owner._generation;
            owner.FrameDispatcher.TryEnqueue(() =>
            {
                if (Active && generation == owner._generation) owner.OnPreferenceChanged();
            });
        }
    }

    private DispatcherQueue FrameDispatcher => frame.DispatcherQueue;

    private void StopMotion()
    {
        var motion = _motion;
        _motion = null;
        if (motion is not null)
        {
            try { motion.Completed -= _completed; }
            catch (Exception) { /* 平台事件清理失败不阻断终值或图片放行。 */ }
            _completed = null;
            try { motion.Stop(); }
            catch (Exception) { /* native时钟停止失败仍继续本地清理。 */ }
        }
        frame.Opacity = 1;
        if (!_watchingPreference) return;
        _watchingPreference = false;
        HomeMotion.PreferenceChanged -= OnPreferenceChanged;
        var watch = _preferenceWatch;
        _preferenceWatch = null;
        if (watch is null) return;
        watch.Active = false;
        try { _systemSettings.AnimationsEnabledChanged -= watch.OnChanged; }
        catch (Exception) { /* 只确认本地观察失效，不能声称native已退订。 */ }
    }

    private void DetachRendering()
    {
        if (_rendering is null) return;
        CompositionTarget.Rendering -= _rendering;
        _rendering = null;
    }

    private void ReleaseImages()
    {
        _timing?.Mark("browse-images-released");
        CompleteImages(_images);
    }

    private static void CompleteImages(TaskCompletionSource? images)
    {
        // 首帧放行和稍后的 Stop 共享同一张门票，只在第一次兑现时扣减。
        if (images?.TrySetResult() == true) Interlocked.Decrement(ref _pendingImageGates);
    }

    /// <summary>换页、导航取消和身份释放都放行旧请求，由调用方自己的取消与访问归属拒绝迟到结果。</summary>
    internal void Stop()
    {
        _generation++;
        if (Owners.TryGetValue(frame, out var owner) && ReferenceEquals(owner, this)) Owners.Remove(frame);
        if (_page is { } page)
        {
            page.Loaded -= _loaded;
            page.Unloaded -= _unloaded;
        }
        _page = null;
        _presentation = BrowseMotion.None;
        _prioritizeFirstFrame = false;
        _loaded = null;
        _unloaded = null;
        var images = _images;
        _images = null;
        _timing = null;
        try
        {
            DetachRendering();
            StopMotion();
        }
        finally
        {
            CompleteImages(images);
            if (images is not null && ReferenceEquals(ImageGate.Value, images.Task)) ImageGate.Value = null;
        }
    }
}
