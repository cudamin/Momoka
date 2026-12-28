using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>播放栏与整页之间的小封面/大封面关联动画。</summary>
internal sealed class MusicArtworkTransition
{
    private ConnectedAnimation? _animation;
    private FrameworkElement? _source;
    private FrameworkElement? _target;
    private Image? _sourceImage;
    private Image? _targetImage;
    private Func<string?>? _identity;
    private string? _expectedIdentity;
    private DispatcherTimer? _timeout;
    private TypedEventHandler<ConnectedAnimation, object>? _completed;
    private MotionPreferenceWatch? _preferenceWatch;
    private long _targetSourceToken;
    private bool _watchingTarget;
    private bool _running;

    internal bool IsRunning => _running;
    private bool CanConnect => _preferenceWatch is { AnimationsEnabled: true } && HomeMotion.ConnectedAnimationsEnabled;

    internal bool Prepare(FrameworkElement source, Image sourceImage, FrameworkElement target, Image targetImage,
        string? identity, Func<string?> currentIdentity)
    {
        Cancel();
        if (!HomeMotion.ConnectedAnimationsEnabled || string.IsNullOrEmpty(identity) || target.Visibility != Visibility.Visible
            || source.XamlRoot is null || !ReferenceEquals(source.XamlRoot, target.XamlRoot)
            || source.Visibility != Visibility.Visible || source.ActualWidth <= 0 || source.ActualHeight <= 0
            || sourceImage.Source is null || !string.Equals(currentIdentity(), identity, StringComparison.Ordinal)) return false;

        ConnectedAnimation? animation = null;
        try
        {
            animation = ConnectedAnimationService.GetForCurrentView()
                .PrepareToAnimate("Momoka.MusicArtwork." + Guid.NewGuid().ToString("N"), source);
            if (_animation is not null || !HomeMotion.ConnectedAnimationsEnabled)
            {
                animation.Cancel();
                return false;
            }
            _animation = animation;
            _source = source;
            _target = target;
            _sourceImage = sourceImage;
            _targetImage = targetImage;
            _identity = currentIdentity;
            _expectedIdentity = identity;
            // Prepare 与 Start 之间会切换页面并重排播放栏。此时降档也必须废弃原图，恢复后不能补播。
            _preferenceWatch = new MotionPreferenceWatch(target, OnPreferenceChanged);
            _preferenceWatch.Start();
            if (!CanConnect)
            {
                Cancel();
                return false;
            }
            target.Unloaded += OnTargetUnloaded;
            ArmTimeout(900);
            return true;
        }
        catch (Exception)
        {
            if (ReferenceEquals(_animation, animation)) Cancel();
            return false;
        }
    }

    /// <summary>目标页或播放栏显示后调用；尝试接动画，最多等待 900ms 的图像与布局。</summary>
    internal void Start()
    {
        if (_animation is not { } animation || _target is not { } target || _targetImage is not { } image
            || _watchingTarget || _running) return;
        try
        {
            target.LayoutUpdated += OnLayoutUpdated;
            _targetSourceToken = image.RegisterPropertyChangedCallback(Image.SourceProperty, OnTargetSourceChanged);
            _watchingTarget = true;
            TryStart();
        }
        catch (Exception)
        {
            if (ReferenceEquals(_animation, animation)) Cancel();
        }
    }

    private void ArmTimeout(int milliseconds)
    {
        StopTimeout();
        _timeout = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        _timeout.Tick += OnTimeout;
        _timeout.Start();
    }

    private void OnLayoutUpdated(object? sender, object args) => TryStart();

    private void OnTargetSourceChanged(DependencyObject sender, DependencyProperty property) => TryStart();

    private void TryStart()
    {
        if (_completed is not null || _animation is not { } animation || _source is not { } source || _target is not { } target
            || _sourceImage is not { } sourceImage || _targetImage is not { } targetImage) return;
        if (!CanConnect
            || !string.Equals(_identity?.Invoke(), _expectedIdentity, StringComparison.Ordinal)
            || source.XamlRoot is null || !ReferenceEquals(source.XamlRoot, target.XamlRoot))
        {
            Cancel();
            return;
        }
        if (target.XamlRoot is null || target.Visibility != Visibility.Visible || target.ActualWidth <= 0 || target.ActualHeight <= 0
            || sourceImage.Source is null || targetImage.Source is null) return;

        _completed = (_, _) => Finish(animation);
        try
        {
            animation.Completed += _completed;
            var started = animation.TryStart(target);
            // 原生调用可能同步触发布局、完成、关闭动画或反向导航。
            if (!ReferenceEquals(_animation, animation)) return;
            if (!started)
            {
                Cancel();
                return;
            }
            _running = true;
            StopWaiting();
            ArmTimeout(1200);
        }
        catch (Exception)
        {
            if (ReferenceEquals(_animation, animation)) Cancel();
        }
    }

    private void OnPreferenceChanged()
    {
        if (!CanConnect) Cancel();
    }

    private void OnTargetUnloaded(object sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, _target)) Cancel();
    }

    private void OnTimeout(object? sender, object args)
    {
        if (ReferenceEquals(sender, _timeout)) Cancel();
    }

    private void Finish(ConnectedAnimation animation)
    {
        if (!ReferenceEquals(_animation, animation)) return;
        Reset();
    }

    internal void Cancel()
    {
        var animation = _animation;
        Reset();
        try { animation?.Cancel(); }
        catch (Exception) { /* 视图关闭后系统可能已回收关联动画。 */ }
    }

    private void Reset()
    {
        Detach();
        _animation = null;
        _source = null;
        _target = null;
        _sourceImage = null;
        _targetImage = null;
        _identity = null;
        _expectedIdentity = null;
        _running = false;
    }

    private void StopWaiting()
    {
        if (_target is { } target) target.LayoutUpdated -= OnLayoutUpdated;
        if (_watchingTarget && _targetImage is { } image)
        {
            image.UnregisterPropertyChangedCallback(Image.SourceProperty, _targetSourceToken);
            _watchingTarget = false;
        }
    }

    private void Detach()
    {
        StopWaiting();
        if (_target is { } target) target.Unloaded -= OnTargetUnloaded;
        if (_animation is { } animation && _completed is { } completed)
        {
            try { animation.Completed -= completed; }
            catch (Exception) { /* 视图可能已销毁，Finish 只认当前实例。 */ }
        }
        _completed = null;
        StopTimeout();
        _preferenceWatch?.Stop();
        _preferenceWatch = null;
    }

    private void StopTimeout()
    {
        if (_timeout is null) return;
        _timeout.Stop();
        _timeout.Tick -= OnTimeout;
        _timeout = null;
    }
}

/// <summary>换曲时保留上一张封面，待新图到达后淡出旧图。</summary>
internal sealed class MusicArtworkCrossfade : IDisposable
{
    internal const int DurationMilliseconds = 220;
    private const int AmbientMilliseconds = 500;
    private static readonly TimeSpan MissingArtworkGrace = TimeSpan.FromMilliseconds(1400);
    private readonly Image _current;
    private readonly Image _former;
    private readonly FrameworkElement _host;
    private readonly Func<string?> _identity;
    private readonly bool _ambient;
    private readonly long _sourceToken;
    private CardItem? _waitingFor;
    private DispatcherTimer? _arrivalTimeout;
    private Storyboard? _board;
    private EventHandler<object>? _completed;
    private MotionPreferenceWatch? _preferenceWatch;
    private string? _expectedIdentity;
    private bool _pending;
    private bool _disposed;

    internal MusicArtworkCrossfade(Image current, Image former, FrameworkElement host, Func<string?> identity, bool ambient = false)
    {
        _current = current;
        _former = former;
        _host = host;
        _identity = identity;
        _ambient = ambient;
        _sourceToken = current.RegisterPropertyChangedCallback(Image.SourceProperty, OnSourceChanged);
        _host.Unloaded += OnUnloaded;
        _former.Visibility = Visibility.Collapsed;
    }

    internal Storyboard? CurrentBoard => _board;
    private bool HostVisible => _host.IsLoaded && _host.Visibility == Visibility.Visible && _host.XamlRoot is not null;

    internal void TrackChanged(string? previousIdentity, string? nextIdentity)
    {
        if (_disposed) return;
        var previous = _current.Source ?? (_former.Opacity > 0 ? _former.Source : null);
        Cancel();
        if (string.IsNullOrEmpty(previousIdentity) || string.IsNullOrEmpty(nextIdentity)
            || previousIdentity == nextIdentity || previous is null || !HostVisible
            || !HomeMotion.AnimationsEnabled) return;

        _former.Source = previous;
        _former.Opacity = 1;
        _former.Visibility = Visibility.Visible;
        _expectedIdentity = nextIdentity;
        _pending = true;
        _preferenceWatch = new MotionPreferenceWatch(_host, OnPreferenceChanged);
        _preferenceWatch.Start();
        if (!_preferenceWatch.AnimationsEnabled)
        {
            Cancel();
            return;
        }
        if (!_ambient)
        {
            _arrivalTimeout = new DispatcherTimer { Interval = MissingArtworkGrace };
            _arrivalTimeout.Tick += OnArrivalTimeout;
            _arrivalTimeout.Start();
        }

        // CurrentKey 先于 SetArtwork 发出。等绑定更新 Source 后再比较新旧图片。
    }

    // 氛围图有实际的解码结束信号。慢图仍等解码，缺图或坏图立即放开旧图，露出主题底色。
    internal void WatchAmbientArrival(CardItem? card)
    {
        if (!_ambient || !_pending || _disposed) return;
        if (card is null || card.Item.IdentityKey != _expectedIdentity || !card.ImagePending)
        {
            Cancel();
            return;
        }
        _waitingFor = card;
        card.PropertyChanged += OnArtworkChanged;
    }

    private void OnArtworkChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(CardItem.ImagePending) && ReferenceEquals(sender, _waitingFor)
            && _waitingFor is { ImagePending: false, RowPoster: null }) Cancel();
    }

    private void OnSourceChanged(DependencyObject sender, DependencyProperty property)
    {
        if (!_pending || _disposed) return;
        if (!HostVisible || !string.Equals(_identity(), _expectedIdentity, StringComparison.Ordinal))
        {
            Cancel();
            return;
        }
        if (_current.Source is null) return;
        if (_ambient && (CardArtwork.GetItem(_current) is not { } card || card.Item.IdentityKey != _expectedIdentity
            || !ReferenceEquals(card.RowPoster, _current.Source)))
        {
            Cancel();
            return;
        }
        if (ReferenceEquals(_current.Source, _former.Source))
        {
            Cancel();
            return;
        }
        BeginFade();
    }

    private void BeginFade()
    {
        if (!_pending || _current.Source is null || _former.Source is null || _host.XamlRoot is null) return;
        if (!string.Equals(_identity(), _expectedIdentity, StringComparison.Ordinal) || !HomeMotion.AnimationsEnabled)
        {
            Cancel();
            return;
        }

        // 精简档也保留等待期间的上一张背景。新图身份核对完成即可交接，不再并行淡出两层。
        if (_ambient && HomeMotion.IsReduced)
        {
            Cancel();
            return;
        }
        StopWaiting();
        _pending = false;

        // 旧图已盖住画面，新图必须不透明。否则两层同时半透明时会透出底下的音符占位。
        if (!_ambient) CardArtwork.SettleCoveredArrival(_current);

        var duration = _ambient ? AmbientMilliseconds
            : HomeMotion.IsReduced ? HomeMotion.ShortFadeMilliseconds : DurationMilliseconds;
        var fade = new DoubleAnimation
        {
            From = _former.Opacity,
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(duration)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, _former);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var board = new Storyboard();
        board.Children.Add(fade);
        _board = board;
        _completed = (_, _) =>
        {
            if (ReferenceEquals(_board, board)) Cancel();
        };
        board.Completed += _completed;
        try { board.Begin(); }
        catch (Exception) { Cancel(); }
    }

    private void OnPreferenceChanged()
    {
        // 正在交接就落到新图。仍在等图时，完整与精简切换不提前抹掉上一张。
        if (_board is not null || _preferenceWatch is { AnimationsEnabled: false }) Cancel();
    }

    private void OnArrivalTimeout(object? sender, object args)
    {
        if (ReferenceEquals(sender, _arrivalTimeout)) Cancel();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args) => Cancel();

    internal void Cancel()
    {
        _pending = false;
        _expectedIdentity = null;
        StopWaiting();
        StopBoard();
        _preferenceWatch?.Stop();
        _preferenceWatch = null;
        _former.Source = null;
        _former.Opacity = 1;
        _former.Visibility = Visibility.Collapsed;
    }

    private void StopWaiting()
    {
        if (_waitingFor is not null) _waitingFor.PropertyChanged -= OnArtworkChanged;
        _waitingFor = null;
        if (_arrivalTimeout is null) return;
        _arrivalTimeout.Stop();
        _arrivalTimeout.Tick -= OnArrivalTimeout;
        _arrivalTimeout = null;
    }

    private void StopBoard()
    {
        var board = _board;
        _board = null;
        if (board is not null && _completed is not null) board.Completed -= _completed;
        _completed = null;
        board?.Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Cancel();
        _current.UnregisterPropertyChangedCallback(Image.SourceProperty, _sourceToken);
        _host.Unloaded -= OnUnloaded;
    }
}
