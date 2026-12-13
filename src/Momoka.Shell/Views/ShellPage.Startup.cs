using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Diagnostics;
using Momoka.Theming;

namespace Momoka.Shell.Views;

public sealed partial class ShellPage
{
    private MotionPreferenceWatch? _startupPreferences;
    private SurfaceMotion? _startupFade;
    private Storyboard? _orbits;
    private long _startupDeadline;
    private bool Starting => StartupCover.Visibility == Visibility.Visible;

    // 只在创建主窗口时调用。账号切换、返回主页和再次激活都不重播。
    internal void ShowStartup(ImageSource icon)
    {
        StartupMark.Source = icon;
        StartupCover.Visibility = Visibility.Visible;
        SearchBackground.IsHitTestVisible = false;
        SyncMoviePilotSearchModal();
        _startupFade = new SurfaceMotion(StartupCover);
        _startupFade.Settle();
        StartupCover.Loaded += OnStartupLoaded;
    }

    private void OnStartupLoaded(object sender, RoutedEventArgs args)
    {
        StartupCover.Loaded -= OnStartupLoaded;
        if (!Starting) return;
        ThemeHost.Changed += PaintStartupGlow;
        PaintStartupGlow(ThemeHost.Current);
        _startupPreferences = new MotionPreferenceWatch(StartupCover, UpdateStartupMotion);
        _startupPreferences.Start();
        UpdateStartupMotion();
    }

    private void PaintStartupGlow(UiTheme theme)
    {
        var accent = ThemeHost.ToColor(theme.Colors.Accent);
        StartupGlow.GradientStops.Clear();
        StartupGlow.GradientStops.Add(new GradientStop { Color = accent });
        accent.A = 0;
        StartupGlow.GradientStops.Add(new GradientStop { Color = accent, Offset = 1 });
    }

    private void UpdateStartupMotion()
    {
        _orbits?.Stop();
        _orbits = null;
        if (_startupPreferences?.AnimationsEnabled != true) return;

        var board = new Storyboard();
        AddOrbit(StartupOrbit, 360, 2200);
        AddOrbit(StartupInnerOrbit, -360, 1500);
        try
        {
            board.Begin();
            _orbits = board;
        }
        catch (Exception error) { Log.Warn(Category, "启动动画不可用，保留静态标志", error); }

        void AddOrbit(RotateTransform orbit, double angle, int milliseconds)
        {
            var turn = new DoubleAnimation
            {
                From = 0,
                To = angle,
                Duration = TimeSpan.FromMilliseconds(milliseconds),
                RepeatBehavior = RepeatBehavior.Forever
            };
            Storyboard.SetTarget(turn, orbit);
            Storyboard.SetTargetProperty(turn, nameof(RotateTransform.Angle));
            board.Children.Add(turn);
        }
    }

    private void RevealStartupPage()
    {
        if (!Starting || _closing) return;
        // 目录已返回，主页仍可能只有空布局。等首批条目或空态/错误，不为慢来源一直挡住导航。
        _startupDeadline = Environment.TickCount64 + 3000;
        CompositionTarget.Rendering += OnStartupRendering;
    }

    private void OnStartupRendering(object? sender, object args)
    {
        if (!SignInVisible && ContentFrame.Content is HomePage { IsReady: false, LoadedCount: 0 }
            && Environment.TickCount64 < _startupDeadline) return;
        CompositionTarget.Rendering -= OnStartupRendering;
        // Rendering 在提交之前触发。低优先级回调让本帧和积压的指针事件先走完，禁动画时也一样。
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (Starting && !_closing) _startupFade?.Exit(offset: 0, landed: StopStartup);
        })) StopStartup();
    }

    private void OnStartupUnloaded(object sender, RoutedEventArgs args) => StopStartup();

    private void StopStartup()
    {
        if (!Starting) return;
        CompositionTarget.Rendering -= OnStartupRendering;
        StartupCover.Loaded -= OnStartupLoaded;
        ThemeHost.Changed -= PaintStartupGlow;
        _startupPreferences?.Stop();
        _startupPreferences = null;
        _orbits?.Stop();
        _orbits = null;
        _startupFade?.Collapse();
        _startupFade = null;
        StartupCover.Visibility = Visibility.Collapsed;
        if (_closing) return;
        SearchBackground.IsHitTestVisible = true;
        SyncMoviePilotSearchModal();
        if (SignInVisible && IsLoaded) SignIn.FocusNextInput();
    }
}
