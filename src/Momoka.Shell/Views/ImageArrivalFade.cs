using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Momoka.Shell.Views;

/// <summary>
/// 已在屏的图片绑定晚到时淡入。缓存位图不保证再发 ImageOpened，因此直接观察 Source；
/// 离树期间已到的图在 Loaded 时保持可见，同一 Source 不重复闪空。
/// </summary>
internal sealed class ImageArrivalFade : IDisposable
{
    internal const int DurationMs = 220;
    private readonly DependencyObject _target;
    private readonly DependencyProperty _sourceProperty;
    private readonly FrameworkElement _host;
    private readonly Image? _image;
    private readonly ImageBrush? _brush;
    private readonly double _finalOpacity;
    private readonly long _sourceToken;
    private readonly Func<object?>? _contentIdentity;
    private ImageSource? _seen;
    private object? _seenIdentity;
    private Storyboard? _board;
    private EventHandler<object>? _completed;
    private MotionPreferenceWatch? _preferences;
    private bool _disposed;
    private bool _suppressed;
    private bool _reduced;

    internal ImageArrivalFade(Image image)
        : this(image, null)
    {
    }

    internal ImageArrivalFade(Image image, Func<object?>? contentIdentity)
        : this(image, Image.SourceProperty, image, image.Opacity)
    {
        _image = image;
        _contentIdentity = contentIdentity;
        _seen = image.Source;
        _seenIdentity = contentIdentity?.Invoke();
        image.ImageFailed += OnImageFailed;
    }

    // The host contains only this picture; theme scrims must remain its siblings. Animating a
    // FrameworkElement keeps this on the established independent Opacity Storyboard path.
    internal ImageArrivalFade(ImageBrush brush, FrameworkElement lifetimeHost)
        : this(brush, lifetimeHost, null)
    {
    }

    // 同一内容重新解码（重读详情、换解码尺寸）时画刷会换成一张新位图；给了内容身份，就和图片版一样
    // 当作清晰度替换直接落定，不从透明重新淡入。
    internal ImageArrivalFade(ImageBrush brush, FrameworkElement lifetimeHost, Func<object?>? contentIdentity)
        : this(brush, ImageBrush.ImageSourceProperty, lifetimeHost, lifetimeHost.Opacity)
    {
        _brush = brush;
        _contentIdentity = contentIdentity;
        _seen = brush.ImageSource;
        _seenIdentity = contentIdentity?.Invoke();
        brush.ImageFailed += OnImageFailed;
    }

    private ImageArrivalFade(DependencyObject target, DependencyProperty sourceProperty, FrameworkElement host, double finalOpacity)
    {
        _target = target;
        _sourceProperty = sourceProperty;
        _host = host;
        _finalOpacity = finalOpacity;
        _sourceToken = target.RegisterPropertyChangedCallback(sourceProperty, OnSourceChanged);
        host.Unloaded += OnUnloaded;
    }

    internal bool IsRunning => _board is not null;
    internal Storyboard? CurrentBoard => _board;
    internal Func<bool>? IsUpdatingAnimatedFrame { get; set; }
    private ArtworkScroll? _scroll;
    internal bool LateOnly
    {
        get;
        init
        {
            field = value;
            if (value) _scroll = ArtworkScroll.Watch(_host);
        }
    }

    private void OnSourceChanged(DependencyObject sender, DependencyProperty property)
    {
        if (_disposed || IsUpdatingAnimatedFrame?.Invoke() == true) return;
        var source = _image is not null ? _image.Source : _brush?.ImageSource;
        if (ReferenceEquals(source, _seen)) return;
        var identity = _contentIdentity?.Invoke();
        // 同一张卡仅换解码尺寸时，旧图已经可见。高清替换直接落定；首次到图与容器换卡仍淡入。
        var replacesVisibleContent = source is not null && _seen is not null
            && (LateOnly || identity is not null && ReferenceEquals(identity, _seenIdentity));
        _seen = source;
        _seenIdentity = identity;
        Stop();
        if (_suppressed || replacesVisibleContent || source is null || _host.XamlRoot is null || !HomeMotion.AnimationsEnabled) return;
        if (LateOnly && (!_host.IsLoaded || (_scroll?.Recent() ?? HoverScrollGate.ScrollingRecently()) || ParentEntering())) return;

        // Repeater 的回收幻影可能把 IsLoaded 置为 false，但 XamlRoot 仍在、画面也仍在。
        var preferences = _preferences ??= new MotionPreferenceWatch(_host, ApplyPreference);
        preferences.Start();
        if (!preferences.AnimationsEnabled)
        {
            // 订阅失败时保持上方 Stop 恢复的原始透明度，也不留全局监听。
            preferences.Stop();
            return;
        }
        SetOpacity(0);
        var board = new Storyboard();
        _reduced = HomeMotion.IsReduced;
        board.AddDouble(_host, "Opacity", 0, _finalOpacity, _reduced ? HomeMotion.ShortFadeMilliseconds : DurationMs);
        _board = board;
        _completed = (_, _) =>
        {
            if (ReferenceEquals(_board, board)) Stop();
        };
        board.Completed += _completed;
        _scroll?.Started(this);
        try
        {
            board.Begin();
        }
        catch (Exception)
        {
            // 离树或应用关闭时平台可能拒绝启动；图片仍须恢复最终不透明度。
            Stop();
        }
    }

    private bool ParentEntering()
    {
        for (var parent = VisualTreeHelper.GetParent(_host); parent is FrameworkElement element;
             parent = VisualTreeHelper.GetParent(element))
            if (HomeMotion.CurrentBoard(element) is not null || VisibilityReveal.CurrentBoard(element) is not null)
                return true;
        return false;
    }

    internal void Stop()
    {
        var board = _board;
        _board = null;
        if (board is not null) _scroll?.Finished(this);
        if (board is not null && _completed is not null) board.Completed -= _completed;
        _completed = null;
        _preferences?.Stop();
        board?.Stop();
        SetOpacity(_finalOpacity);
    }

    // 关联封面本次停留始终连续呈现；高清替换不能再次从透明开始。
    internal void Suppress()
    {
        _suppressed = true;
        Stop();
    }

    private void SetOpacity(double value)
    {
        _host.Opacity = value;
    }

    private void OnImageFailed(object sender, ExceptionRoutedEventArgs args) => Stop();
    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (_host.XamlRoot is not null) return;
        Stop();
    }

    private void ApplyPreference()
    {
        if (!_disposed && (_preferences?.AnimationsEnabled != true || _reduced != HomeMotion.IsReduced)) Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _scroll?.Release();
        _scroll = null;
        _target.UnregisterPropertyChangedCallback(_sourceProperty, _sourceToken);
        _host.Unloaded -= OnUnloaded;
        if (_image is not null) _image.ImageFailed -= OnImageFailed;
        if (_brush is not null) _brush.ImageFailed -= OnImageFailed;
    }
}
