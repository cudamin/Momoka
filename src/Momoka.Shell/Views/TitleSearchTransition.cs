using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Momoka.Shell.Views;

/// <summary>
/// 侧边栏模式下点标题栏正中那颗搜索框，框顺着关联动画移进搜索页内容区那只输入框（2026-11-14 用户令
/// 「新增动画，点击标题的搜索栏后自动移到内容区」）。搜索页开着的时候标题框收起，离开这一页再出现 ——
/// 屏上始终只有一只搜索框，它就是移下来的那一只。
/// <para>
/// 用平台自己的 <see cref="ConnectedAnimationService"/>，和海报进详情页那条是同一套机制：源元素由窗口服务
/// 暂时藏起、目标落定后 <c>TryStart</c> 接上，移动补间由系统画。这里只补三件窗口服务不管的事 ——
/// 哪一帧该接、接不上时把源元素还回去、动画偏好关掉或目标迟迟不来时放弃。放弃之后页面照常呈现
/// （<see cref="LibraryPage"/> 退回原来的淡入）。
/// </para>
/// <para>
/// 票据按 Frame 记账：一次点击只可能对应一次导航；再次点击、导航失败、帧离树都会把上一张票收掉。
/// </para>
/// </summary>
internal static partial class TitleSearchTransition
{
    private static readonly ConditionalWeakTable<Frame, Ticket> Tickets = new();

    /// <summary>自检与探针读的最后一趟结果（prepared／started／skipped）。</summary>
    internal static string LastOutcome { get; private set; } = "idle";

    internal static void ResetOutcome() => LastOutcome = "idle";

    static partial void ObservePrepared(Frame frame, ConnectedAnimation animation);

    /// <summary>在导航之前调用。返回 false 表示这次不播动画，调用方照常导航即可。</summary>
    internal static bool Prepare(Frame? frame, UIElement? source)
    {
        if (frame is null) return false;
        if (Tickets.TryGetValue(frame, out var previous)) previous.Finish();
        if (Tickets.TryGetValue(frame, out _) || !HomeMotion.ConnectedAnimationsEnabled || source?.XamlRoot is null
            || source is FrameworkElement { ActualWidth: <= 0 } or FrameworkElement { ActualHeight: <= 0 }) return false;
        ConnectedAnimation? animation = null;
        Ticket? ticket = null;
        try
        {
            animation = ConnectedAnimationService.GetForCurrentView()
                .PrepareToAnimate("Momoka.TitleSearch." + Guid.NewGuid().ToString("N"), source);
            // Direct 是直线补间：这一趟要读成「这一条从上面移到下面」，默认的 Gravity 会先往上提一下。
            animation.Configuration = new DirectConnectedAnimationConfiguration();
            // 平台准备期间可能已经切档或再次点击。外层只负责归还自己刚取得的来源。
            if (Tickets.TryGetValue(frame, out _) || !HomeMotion.ConnectedAnimationsEnabled)
            {
                CancelAnimation(animation);
                return false;
            }
            ticket = new Ticket(frame, animation);
            Tickets.Add(frame, ticket);
            if (!ticket.Watch()) return false;
            LastOutcome = "prepared";
            ObservePrepared(frame, animation);
            return true;
        }
        catch (Exception)
        {
            if (ticket is not null) ticket.Finish();
            else CancelAnimation(animation);
            return false;
        }
    }

    /// <summary>标题搜索移入或空搜索时聚焦输入框，带结果返回时保留原焦点。动画失败只回退到当前页。</summary>
    internal static void Attach(Frame? frame, FrameworkElement target, FrameworkElement surface, bool empty, Func<bool> isCurrent)
    {
        if (frame is not null && Tickets.TryGetValue(frame, out var ticket))
        {
            ticket.Attach(target, surface, isCurrent);
            if (isCurrent()) target.Focus(FocusState.Programmatic);
            return;
        }
        HomeMotion.Reveal(surface, 0, 220, 8);
        if (empty && isCurrent()) target.Focus(FocusState.Programmatic);
    }

    private static void CancelAnimation(ConnectedAnimation? animation)
    {
        try { animation?.Cancel(); }
        catch (Exception) { /* 视图销毁后仍须让搜索页正常呈现。 */ }
    }

    private static void Report(string outcome) => LastOutcome = outcome;

    private sealed class Ticket
    {
        private readonly Frame _frame;
        private readonly ConnectedAnimation _animation;
        private readonly MotionPreferenceWatch _preferences;
        private FrameworkElement? _target;
        private FrameworkElement? _surface;
        private Func<bool>? _isCurrent;
        private DispatcherQueueTimer? _timeout;
        private bool _starting;
        private bool _started;
        private bool _completedDuringStart;
        private bool _done;

        internal Ticket(Frame frame, ConnectedAnimation animation)
        {
            _frame = frame;
            _animation = animation;
            _preferences = new MotionPreferenceWatch(frame, OnPreferenceChanged);
        }

        internal bool Watch()
        {
            _frame.NavigationStopped += OnNavigationStopped;
            _frame.NavigationFailed += OnNavigationFailed;
            _frame.Unloaded += OnUnloaded;
            _preferences.Start();
            OnPreferenceChanged();
            if (_done) return false;
            ArmTimeout(900);
            return true;
        }

        private void ArmTimeout(int milliseconds)
        {
            StopTimeout();
            _timeout = _frame.DispatcherQueue.CreateTimer();
            _timeout.Interval = TimeSpan.FromMilliseconds(milliseconds);
            _timeout.IsRepeating = false;
            _timeout.Tick += OnTimeout;
            _timeout.Start();
        }

        private void StopTimeout()
        {
            if (_timeout is null) return;
            _timeout.Stop();
            _timeout.Tick -= OnTimeout;
            _timeout = null;
        }

        internal void Attach(FrameworkElement target, FrameworkElement surface, Func<bool> isCurrent)
        {
            if (_done || _target is not null) return;
            _target = target;
            _surface = surface;
            _isCurrent = isCurrent;
            target.LayoutUpdated += OnLayoutUpdated;
            target.Unloaded += OnUnloaded;
            TryStart();
        }

        private void OnLayoutUpdated(object? sender, object args) => TryStart();

        private void TryStart()
        {
            if (_done || _starting || _started || _target is not { } target) return;
            if (!HomeMotion.ConnectedAnimationsEnabled || _isCurrent?.Invoke() != true) { Finish(); return; }
            if (target.XamlRoot is null || !target.IsLoaded || target.ActualWidth <= 0 || target.ActualHeight <= 0) return;
            _starting = true;
            try
            {
                _animation.Completed += OnCompleted;
                if (!_animation.TryStart(target)) { Finish(); return; }
                if (_done) return;
                // 起跑后仍要响应切档和离页，但不能再给已可见的输入框叠加一次入场。
                _started = true;
                _surface = null;
                _isCurrent = null;
                target.LayoutUpdated -= OnLayoutUpdated;
                Report("started");
                if (_completedDuringStart) Finish(completed: true);
                else ArmTimeout(1200);
            }
            catch (Exception) { Finish(); }
            finally { _starting = false; }
        }

        private void OnCompleted(ConnectedAnimation sender, object args)
        {
            if (_started) Finish(completed: true);
            else if (_starting) _completedDuringStart = true;
        }

        private void OnPreferenceChanged()
        {
            if (!_preferences.AnimationsEnabled || !HomeMotion.ConnectedAnimationsEnabled) Finish();
        }

        private void OnNavigationStopped(object sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs args) => Finish();
        private void OnNavigationFailed(object sender, Microsoft.UI.Xaml.Navigation.NavigationFailedEventArgs args) => Finish();
        private void OnUnloaded(object sender, RoutedEventArgs args) => Finish();
        private void OnTimeout(object? sender, object args)
        {
            if (ReferenceEquals(sender, _timeout)) Finish();
        }

        internal void Finish(bool completed = false)
        {
            if (_done) return;
            _done = true;
            if (Tickets.TryGetValue(_frame, out var current) && ReferenceEquals(current, this)) Tickets.Remove(_frame);
            StopTimeout();
            _preferences.Stop();
            _frame.NavigationStopped -= OnNavigationStopped;
            _frame.NavigationFailed -= OnNavigationFailed;
            _frame.Unloaded -= OnUnloaded;
            if (_target is { } target)
            {
                target.LayoutUpdated -= OnLayoutUpdated;
                target.Unloaded -= OnUnloaded;
                _target = null;
            }
            try { _animation.Completed -= OnCompleted; }
            catch (Exception) { /* 已失效的回调不能再次结算。 */ }
            if (!_started) Report("skipped");
            if (!completed) CancelAnimation(_animation);
            var surface = _surface;
            var isCurrent = _isCurrent;
            _surface = null;
            _isCurrent = null;
            if (surface is not null && isCurrent?.Invoke() == true) HomeMotion.Reveal(surface, 0, 220, 8);
        }
    }
}
