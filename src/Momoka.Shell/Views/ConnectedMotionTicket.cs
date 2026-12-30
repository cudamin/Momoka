using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;
using Windows.Foundation;
using Windows.UI.ViewManagement;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// 一张关联动画票据持有自己的计时器、偏好订阅和来源位图。两条导航路径各自按 Frame 登记票据，
/// 决定身份是否仍有效，以及完成后是否保留返回资格。
/// </summary>
internal abstract class ConnectedSurfaceTicket<TReceipt> : IDisposable
{
    private readonly UISettings _settings = new();
    private readonly DispatcherTimer _timeout = new();
    private Action? _releaseSource;
    private TypedEventHandler<ConnectedAnimation, object>? _completed;
    private bool _completedDuringStart;
    private EventHandler<object>? _timedOut;
    private int _preferenceGeneration;
    private Action? _preferenceChanged;
    private TypedEventHandler<UISettings, UISettingsAnimationsEnabledChangedEventArgs>? _systemPreferenceChanged;

    protected ConnectedSurfaceTicket(string surface, Frame frame, BitmapSource picture,
        ConnectedAnimation animation, Action releaseSource, TimeProvider clock, long preparedTimestamp)
    {
        Frame = frame;
        Picture = picture;
        Animation = animation;
        _releaseSource = releaseSource;
        Clock = clock;
        Lifecycle = new(surface, "forward", clock, preparedTimestamp);
        Lifecycle.Prepared();
    }

    protected Frame Frame { get; }
    protected BitmapSource? Picture { get; private set; }
    protected ConnectedAnimation? Animation { get; set; }
    protected TimeProvider Clock { get; }
    protected ConnectedMotionLifecycle Lifecycle { get; set; }
    protected bool IsDisposed { get; private set; }
    protected bool IsStarting { get; private set; }
    protected int Generation { get; set; }
    internal bool IsResolved { get; private set; }
    internal bool Started { get; private protected set; }
    internal event Action<TReceipt>? Observed;

    // PrepareToAnimate 调用中可能已经切页。待登记的动画只能释放自己的来源，不能取消新页面的票据。
    internal static void DiscardPreparation(ConnectedAnimation? animation, Action? releaseSource = null)
    {
        try { animation?.Cancel(); }
        catch (Exception) { /* 原生服务已失效，来源仍须解锁。 */ }
        try { releaseSource?.Invoke(); }
        catch (Exception) { /* 来源已离树，未挂接任何回调。 */ }
    }

    protected abstract void CancelCurrent(ConnectedMotionReason reason);
    protected abstract void DetachTargetWait();
    protected virtual void DetachReturnWait() { }
    protected abstract void OnCompleted();
    protected abstract void OnCompletionTimeout();
    protected abstract TReceipt Receipt(ConnectedMotionState state);

    internal void Watch()
    {
        WatchPreferences();
        Frame.Unloaded += OnFrameUnloaded;
        BeginTimeout(700, () => Resolve(false, ConnectedMotionReason.PrepareTimeout));
        Frame.NavigationStopped += OnNavigationStopped;
        Frame.NavigationFailed += OnNavigationFailed;
    }

    private void OnFrameUnloaded(object sender, RoutedEventArgs args) => CancelCurrent(ConnectedMotionReason.NavigationCancelled);
    private void OnNavigationStopped(object sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs args) => CancelCurrent(ConnectedMotionReason.NavigationCancelled);
    private void OnNavigationFailed(object sender, Microsoft.UI.Xaml.Navigation.NavigationFailedEventArgs args) => CancelCurrent(ConnectedMotionReason.NavigationCancelled);

    protected bool TryStart(UIElement target)
    {
        if (IsDisposed || IsStarting || Animation is not { } animation) return false;
        IsStarting = true;
        _completedDuringStart = false;
        var generation = Generation;
        try
        {
            // 抢跑失败后 Loaded 还会再试一次；同一动画只订阅一次完成事件。
            if (_completed is null)
            {
                var subscribed = false;
                _completed = (_, _) =>
                {
                    if (!subscribed || IsDisposed || generation != Generation || !ReferenceEquals(Animation, animation)) return;
                    // 先等 TryStart 返回，拒绝启动或切页后不能再报完成。
                    if (IsStarting) _completedDuringStart = true;
                    else if (Started) OnCompleted();
                };
                try
                {
                    animation.Completed += _completed;
                    subscribed = true;
                }
                catch (Exception)
                {
                    try { animation.Completed -= _completed; }
                    catch (Exception) { /* 未生效的回调没有结算资格。 */ }
                    _completed = null;
                    return false;
                }
            }
            Lifecycle.StartAttempt();
            if (!animation.TryStart(target) || IsDisposed || generation != Generation || !ReferenceEquals(Animation, animation)) return false;
            Lifecycle.StartSucceeded();
            return true;
        }
        catch (Exception) { return false; } // 无法启动交由调用方重试或回退普通导航。
        finally { IsStarting = false; }
    }

    protected void ReportStarted()
    {
        var generation = Generation;
        Report(true, completed: false, ConnectedMotionReason.None, terminal: false);
        if (_completedDuringStart && !IsDisposed && generation == Generation && Animation is not null) OnCompleted();
    }

    protected void Resolve(bool started, ConnectedMotionReason reason)
    {
        if (IsDisposed || IsResolved) return;
        IsResolved = true;
        Started = started;
        DetachTargetWait();
        StopTimeout();
        if (!started) StopAnimation();
        BrowsePresentation.ResolveConnectedMotion(Frame, started);
        if (started)
        {
            BeginTimeout(1200, OnCompletionTimeout);
            ReportStarted();
        }
        else
        {
            Report(false, completed: false, reason, terminal: true);
            CancelCurrent(reason);
        }
    }

    protected void Report(bool started, bool completed, ConnectedMotionReason reason, bool terminal)
    {
        if (Lifecycle.Report(started, completed, reason, terminal) is not { } state || Observed is not { } observers) return;
        var receipt = Receipt(state);
        foreach (Action<TReceipt> observer in observers.GetInvocationList())
            try { observer(receipt); }
            catch (Exception) { /* 可选诊断不能影响导航或原生清理。 */ }
    }

    protected void BeginTimeout(int milliseconds, Action expired)
    {
        StopTimeout();
        _timeout.Interval = TimeSpan.FromMilliseconds(milliseconds);
        // 已排队的 Tick 在退订后仍可能到达；只允许当前登记的委托结算。
        void Tick(object? sender, object args)
        {
            if (IsDisposed || _timedOut != Tick) return;
            StopTimeout();
            expired();
        }
        _timedOut = Tick;
        _timeout.Tick += _timedOut;
        _timeout.Start();
    }

    protected void StopTimeout()
    {
        _timeout.Stop();
        if (_timedOut is not null) _timeout.Tick -= _timedOut;
        _timedOut = null;
    }

    protected void StopAnimation()
    {
        var releaseSource = _releaseSource;
        _releaseSource = null;
        Picture = null;
        try { releaseSource?.Invoke(); }
        catch (Exception) { /* 来源已撤销保留资格；释放失败不能阻断原生取消。 */ }
        if (Animation is not { } animation) return;
        Animation = null;
        var completed = _completed;
        _completed = null;
        try { if (completed is not null) animation.Completed -= completed; }
        catch (Exception) { /* 本地引用已撤销，平台退订失败也必须继续取消。 */ }
        try { animation.Cancel(); }
        catch (Exception) { /* 页面继续按静态内容呈现。 */ }
    }

    protected void WatchPreferences()
    {
        if (_preferenceChanged is not null) return;
        var generation = ++_preferenceGeneration;
        void CancelDisabled()
        {
            if (!IsDisposed && generation == _preferenceGeneration)
                CancelCurrent(ConnectedMotionReason.Disabled);
        }
        _preferenceChanged = () =>
        {
            if (!HomeMotion.ConnectedAnimationsEnabled) CancelDisabled();
        };
        _systemPreferenceChanged = (sender, _) =>
        {
            if (IsDisposed || generation != _preferenceGeneration || sender.AnimationsEnabled) return;
            if (Frame.DispatcherQueue.HasThreadAccess) CancelDisabled();
            else Frame.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, CancelDisabled);
        };
        HomeMotion.LevelChanged += _preferenceChanged;
        _settings.AnimationsEnabledChanged += _systemPreferenceChanged;
    }

    protected void StopWatchingPreferences()
    {
        if (_preferenceChanged is null) return;
        ++_preferenceGeneration;
        HomeMotion.LevelChanged -= _preferenceChanged;
        _preferenceChanged = null;
        var systemChanged = _systemPreferenceChanged;
        _systemPreferenceChanged = null;
        try { _settings.AnimationsEnabledChanged -= systemChanged; }
        catch (Exception) { /* 先撤销本地回调资格，平台退订失败不阻断动画清理。 */ }
    }

    public void Dispose() => Dispose(ConnectedMotionReason.NavigationCancelled);

    internal void Dispose(ConnectedMotionReason reason)
    {
        if (IsDisposed) return;
        IsDisposed = true;
        Generation++;
        Frame.NavigationStopped -= OnNavigationStopped;
        Frame.NavigationFailed -= OnNavigationFailed;
        DetachTargetWait();
        DetachReturnWait();
        StopTimeout();
        Frame.Unloaded -= OnFrameUnloaded;
        StopAnimation();
        StopWatchingPreferences();
        BrowsePresentation.ResolveConnectedMotion(Frame, Started);
        Report(Started, completed: false, reason, terminal: true);
        Observed = null;
    }
}

/// <summary>媒体库票据只补账号和图片版本；原生寿命由共享表面票据管理。</summary>
internal abstract class ConnectedMotionTicket<TReceipt> : ConnectedSurfaceTicket<TReceipt>
{
    private readonly string _identity;
    private readonly object _owner;

    protected ConnectedMotionTicket(string surface, Frame frame, EmbyItem item, ArtworkRef artwork, BitmapSource picture,
        ConnectedAnimation animation, Action releaseSource, TimeProvider clock, long preparedTimestamp)
        : base(surface, frame, picture, animation, releaseSource, clock, preparedTimestamp)
    {
        Item = item;
        Artwork = artwork;
        _identity = item.IdentityKey;
        _owner = item.Source!.UserStateOwner;
    }

    protected EmbyItem Item { get; }
    internal ArtworkRef Artwork { get; }
    protected abstract bool SourceAvailable { get; }
    internal bool Matches(EmbyItem item) => !IsDisposed && SourceAvailable
        && ReferenceEquals(_owner, item.Source?.UserStateOwner) && _identity == item.IdentityKey;
}
