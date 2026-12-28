using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;

namespace Momoka.Shell.Views;

// 只模拟图源、XAML 控件、合成器和未参与测试的外部媒体。开合与图片回调由生产源码提供。
internal sealed partial class CardPreview : UserControl
{
    internal sealed class BitmapImage;
    internal sealed class Picture : FrameworkElement
    {
        public BitmapImage? Source { get; set; }
        public BitmapImage? OriginalSource => Source;
    }

    internal sealed class PreviewButton : FrameworkElement
    {
        internal event RoutedEventHandler? Click;
        // 已排队的按钮事件可以在退场后到达，不在测试控件这里过滤。
        internal void Invoke() => Click?.Invoke(this, new());
    }

    internal enum AnimationStopBehavior { LeaveCurrentValue }
    internal sealed class Spring(Exception? configurationFailure, Exception? disposeFailure) : IDisposable
    {
        public string Target
        {
            get;
            set
            {
                if (configurationFailure is not null) throw configurationFailure;
                field = value;
            }
        } = "";
        public float FinalValue { get; set; }
        public float DampingRatio { get; set; }
        public TimeSpan Period { get; set; }
        public AnimationStopBehavior StopBehavior { get; set; }
        public void Dispose()
        {
            if (disposeFailure is not null) throw disposeFailure;
        }
    }

    internal sealed class ProgressSet
    {
        internal Exception? CreateFailure { get; set; }
        internal Exception? ConfigurationFailure { get; set; }
        internal Exception? StartFailure { get; set; }
        internal Exception? DisposeFailure { get; set; }
        internal ProgressSet Compositor => this;
        internal Spring CreateSpringScalarAnimation() => CreateFailure is { } failure
            ? throw failure : new(ConfigurationFailure, DisposeFailure);
        internal Spring? Current { get; private set; }
        internal int Starts { get; private set; }
        internal int Stops { get; private set; }
        internal float Progress { get; private set; }
        internal void StartAnimation(string key, Spring spring)
        {
            if (key != "Progress" || key != spring.Target) throw new InvalidOperationException(key);
            Starts++;
            Current = spring;
            // 允许系统先接管属性，再以失败返回，调用方必须停掉已挂上的轨道。
            if (StartFailure is { } failure) throw failure;
        }
        internal void StopAnimation(string key)
        {
            if (key != "Progress") throw new InvalidOperationException(key);
            if (StopFailure is { } failure) throw failure;
            Stops++;
            Current = null;
        }
        internal Exception? StopFailure { get; set; }
        internal void InsertScalar(string key, float value)
        {
            if (key != "Progress" || Current is not null) throw new InvalidOperationException(key);
            Progress = value;
        }
    }

    private ProgressSet? _state = new();
    private object? _clip, _hitClip, _contentClip;
    internal ProgressSet State => _state ?? throw new InvalidOperationException("未准备合成状态");
    internal bool HasBindings => _state is not null || _clip is not null || _hitClip is not null || _contentClip is not null;
    internal Action? Preparing { get; set; }
    internal double MinHeight { get; set; }
    internal Windows.Foundation.Size DesiredSize { get; private set; }
    internal void SetSize(double width) => Width = width;
    internal void Measure(Windows.Foundation.Size size) => DesiredSize = new(size.Width, Math.Max(MinHeight, 310));
    internal void Prepare(Windows.Foundation.Rect source, double height)
    {
        _state ??= new();
        _clip ??= new();
        _hitClip ??= new();
        _contentClip ??= new();
        Preparing?.Invoke();
    }
    internal Grid Panel { get; } = new() { Visibility = Visibility.Collapsed };
    private Grid TransitionCover { get; } = new();
    internal Picture PreviewImage { get; } = new();
    internal Picture TransitionImage { get; } = new() { Opacity = 0 };
    private Picture LogoImage { get; } = new();
    private Picture _previewAnimation => PreviewImage;
    internal PreviewButton PlayButton { get; } = new();
    internal PreviewButton DetailsButton { get; } = new();
    internal PreviewButton EditSubscriptionButton { get; } = new();
    internal Grid EditSubscriptionSlot { get; } = new() { Visibility = Visibility.Collapsed };
    private ContentControl PreviewLibraryCoverHost { get; } = new();
    private Grid TrailerHost { get; } = new();
    private Storyboard? _trailerFade { get; set; }
    private object? _card { get; set; }
    private object? _subscription { get; set; }
    internal void BindSubscription() => _subscription = new object();
    private bool _album { get; set; }
    internal bool UsesLibraryPresentation { get; set; }
    private void OnTrailerPreferenceChanged(TrailerSettings preferences) { }
    private void StopTrailer() { }
    private void DetachLibraryCoverCard() { }

    internal CardPreview()
    {
        _preferences = new(this, OnMotionPreferenceChanged);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        PlayButton.Click += OnPlayClicked;
        DetailsButton.Click += OnDetailsClicked;
        EditSubscriptionButton.Click += OnEditSubscriptionClicked;
    }
}
