using System.Collections.Specialized;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Diagnostics;
using Momoka.Shell.ViewModels;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace Momoka.Shell.Views;

/// <summary>
/// 列表换位弹簧（设置页关键词表与服务器页共用）。只动画模板根的 TranslateTransform，不占用 WinUI
/// 管理的容器 visual。同一次换位让挪动项与让位项一起回弹；离树、快速换位、关闭动画都会清理旧行程。
/// </summary>
internal sealed class SettingsPriorityMotion
{
    internal const int DurationMs = 380;
    private readonly ListView _list;
    private readonly INotifyCollectionChanged _collection;
    private readonly Func<IEnumerable<object>> _items;
    private readonly Action _beginReorder;
    private readonly Action _endReorder;
    private readonly Func<FrameworkElement, bool> _isRoot;
    private readonly Func<object, bool> _isItem;
    private readonly SettingsMotionSubscription _systemMotion = new();
    private readonly Dictionary<FrameworkElement, SpringClock> _active = [];
    private readonly HashSet<FrameworkElement> _measuredRoots = [];
    private Dictionary<object, double> _positions = [];
    private Dictionary<object, double>? _before;
    private bool _dragging;
    private bool _queued;
    private bool _detached;
    private bool _suspended = true;
    private bool _watchingLayout;
    private bool _positionsDirty = true;
    private int _generation;

    internal SettingsPriorityMotion(ListView list, SettingTitleRulesRow row, bool suspended = false)
        : this(list, row.Rules, () => row.Rules.Cast<object>(), row.BeginReorder, row.EndReorder,
            element => element.Name == "PriorityRuleRoot", item => item is TitleRuleChoice, suspended)
    {
    }

    /// <summary>服务器页两层列表用的入口：集合、模板根判据与提交动作都由调用方给。</summary>
    internal SettingsPriorityMotion(ListView list, INotifyCollectionChanged collection,
        Func<IEnumerable<object>> items, Action beginReorder, Action endReorder,
        Func<FrameworkElement, bool> isRoot, Func<object, bool>? isItem = null, bool suspended = false)
    {
        _list = list;
        _collection = collection;
        _items = items;
        _beginReorder = beginReorder;
        _endReorder = endReorder;
        _isRoot = isRoot;
        _isItem = isItem ?? (_ => true);
        if (!suspended) Resume();
    }

    internal void Resume()
    {
        if (!_suspended || _detached) return;
        _suspended = false;
        _collection.CollectionChanged += OnChanged;
        HomeMotion.LevelChanged += OnPreferenceChanged;
        _systemMotion.Start(OnSystemPreferenceChanged);
        OnPreferenceChanged();
    }

    internal bool IsAnimating => _queued || _active.Count > 0;
    internal bool HasSpring => _active.Count > 0;
    private bool MotionEnabled => !_suspended && _systemMotion.IsWatching && HomeMotion.DecorativeAnimationsEnabled;

    private Dictionary<object, double> Measure()
    {
        var positions = new Dictionary<object, double>();
        var roots = new HashSet<FrameworkElement>();
        // Content coordinates keep the list's own scroll offset out of the reorder snapshot.
        // A short scroll can move the viewport without resizing or recycling any container.
        var coordinateRoot = (FrameworkElement?)_list.ItemsPanelRoot ?? _list;
        foreach (var item in _items())
        {
            if (Root(item) is not { } root) continue;
            roots.Add(root);
            if (root.ActualHeight <= 0) continue;
            positions[item] = root.TransformToVisual(coordinateRoot).TransformPoint(new Point()).Y;
        }
        foreach (var root in _measuredRoots)
            if (!roots.Contains(root)) root.SizeChanged -= OnSizeChanged;
        foreach (var root in roots)
            if (!_measuredRoots.Contains(root)) root.SizeChanged += OnSizeChanged;
        _measuredRoots.Clear();
        _measuredRoots.UnionWith(roots);
        _positionsDirty = false;
        return positions;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs args) => _positionsDirty = true;
    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args) => _positionsDirty = true;

    private void OnLayoutUpdated(object? sender, object args)
    {
        // LayoutUpdated is global; ancestor scrolling leaves positions inside this list unchanged.
        // Revisit containers only after a local size/data change or a canceled/completed motion.
        if (_suspended || (!_positionsDirty && !IsAnimating && _before is null) || _list.XamlRoot is null) return;
        if (!MotionEnabled)
        {
            if (IsAnimating || _before is not null) Stop();
            return;
        }
        if (!_queued && !_dragging && _active.Count == 0) _positions = Measure();
    }

    private void OnChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (_suspended) return;
        _positionsDirty = true;
        if (_dragging) return;
        if (!MotionEnabled || _list.XamlRoot is null)
        {
            Stop();
            return;
        }
        _before ??= _positions;
        QueueSettle();
    }

    internal void BeginDrag(DragItemsStartingEventArgs args)
    {
        if (_suspended || args.Items.Count != 1 || !_isItem(args.Items[0]))
        {
            args.Cancel = true;
            return;
        }
        BeginDrag();
    }

    // 原生 DragItemsStarting 与隔离探针共用同一套两阶段提交和动画快照。
    internal void BeginDrag()
    {
        if (_suspended) return;
        Stop();
        // 拖拽提交与动画快照是两件事：禁动画仍 Begin/EndReorder，但不测量无用的 before。
        _before = MotionEnabled ? Measure() : null;
        _dragging = true;
        _beginReorder();
    }

    internal void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        _endReorder();
        QueueSettle();
    }

    private void QueueSettle()
    {
        if (_suspended) return;
        if (!MotionEnabled || _list.XamlRoot is null)
        {
            Stop();
            return;
        }
        if (_queued) return;
        _queued = true;
        var generation = _generation;
        if (!_list.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            // Stop, a replacement drag or Detach may leave the delegate in the dispatcher queue.
            // An old delegate must not consume the new run's _queued flag or _before snapshot.
            if (generation != _generation) return;
            _queued = false;
            if (_suspended || _dragging || _list.XamlRoot is null || !MotionEnabled)
            {
                Stop();
                return;
            }
            var before = _before;
            Stop();
            var run = _generation;
            _list.UpdateLayout();
            if (run != _generation || _suspended || _dragging || _list.XamlRoot is null || !MotionEnabled) return;
            var after = Measure();
            _positions = after;
            if (before is null) return;
            try
            {
                foreach (var (rule, top) in after)
                {
                    if (run != _generation) return;
                    if (before.TryGetValue(rule, out var oldTop) && Root(rule) is { } root)
                        Spring(root, oldTop - top);
                }
            }
            catch (Exception error) when (error is COMException or ObjectDisposedException)
            {
                // 排序已经提交。任一行可能只启动了一半，本轮全部归位，下一次移动再尝试。
                if (run == _generation) Stop();
                Log.Warn("动效", $"{nameof(SettingsPriorityMotion)} 启动回弹时宿主不可用（{error.GetType().Name}）");
            }
        })) Stop();
    }

    private FrameworkElement? Root(object item) =>
        _list.ContainerFromItem(item) is DependencyObject container ? FindRoot(container) : null;

    private FrameworkElement? FindRoot(DependencyObject parent)
    {
        if (parent is FrameworkElement root && _isRoot(root)) return root;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            if (FindRoot(VisualTreeHelper.GetChild(parent, index)) is { } found) return found;
        return null;
    }

    private void Spring(FrameworkElement root, double distance)
    {
        if (Math.Abs(distance) < 0.5 || root.RenderTransform is not TranslateTransform drift) return;
        // 长距离拖动也不把浮层外的一整屏拉进来；回弹幅度独立限到 7 DIP，避免邻行文字打架。
        distance = Math.Clamp(distance, -160, 160);
        var rebound = Math.Sign(distance) * Math.Min(7, Math.Abs(distance) * 0.1);
        var frames = new DoubleAnimationUsingKeyFrames { Duration = new Duration(TimeSpan.FromMilliseconds(DurationMs)) };
        AddFrame(frames, 0, distance);
        AddFrame(frames, 230, -rebound);
        AddFrame(frames, 310, rebound * 0.3);
        AddFrame(frames, DurationMs, 0);
        Storyboard.SetTarget(frames, drift);
        Storyboard.SetTargetProperty(frames, "Y");
        var board = new Storyboard();
        board.Children.Add(frames);
        var generation = _generation;
        void OnCompleted(object? sender, object args)
        {
            if (generation != _generation || !_active.TryGetValue(root, out var current) || !ReferenceEquals(current.Board, board)) return;
            _active.Remove(root);
            current.Stop();
            _positionsDirty = true;
        }
        var clock = new SpringClock(board, drift, OnCompleted);
        _active.Add(root, clock);
        board.Completed += clock.Completed;
        drift.Y = distance;
        board.Begin();
    }

    private readonly record struct SpringClock(Storyboard Board, TranslateTransform Drift, EventHandler<object> Completed)
    {
        internal void Stop()
        {
            Board.Completed -= Completed;
            Board.StopForCleanup(nameof(SettingsPriorityMotion));
            Drift.Y = 0;
        }
    }

    private static void AddFrame(DoubleAnimationUsingKeyFrames frames, int milliseconds, double value) =>
        frames.KeyFrames.Add(new SplineDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(milliseconds)),
            Value = value,
            KeySpline = new KeySpline { ControlPoint1 = new Point(0.2, 0.8), ControlPoint2 = new Point(0.25, 1) }
        });

    private void OnPreferenceChanged()
    {
        if (_suspended || _watchingLayout == MotionEnabled) return;
        if (_watchingLayout)
        {
            Stop();
            StopWatchingLayout();
            return;
        }
        // 只有完整档需要换位前的位置。拖动及排序提交不依赖这些观察者。
        _watchingLayout = true;
        _positionsDirty = true;
        _list.LayoutUpdated += OnLayoutUpdated;
        _list.SizeChanged += OnSizeChanged;
        _list.ContainerContentChanging += OnContainerContentChanging;
        if (_dragging || _list.XamlRoot is null) return;
        _list.UpdateLayout();
        // 已排好版的列表不一定再次发出 LayoutUpdated。
        if (_positionsDirty && _watchingLayout && !_dragging && !IsAnimating && _list.XamlRoot is not null)
            _positions = Measure();
    }

    private void StopWatchingLayout()
    {
        if (!_watchingLayout) return;
        _watchingLayout = false;
        _list.LayoutUpdated -= OnLayoutUpdated;
        _list.SizeChanged -= OnSizeChanged;
        _list.ContainerContentChanging -= OnContainerContentChanging;
        foreach (var root in _measuredRoots) root.SizeChanged -= OnSizeChanged;
        _measuredRoots.Clear();
        _positions.Clear();
    }

    private void OnSystemPreferenceChanged(UISettings sender)
    {
        var generation = Volatile.Read(ref _generation);
        var disabled = !sender.AnimationsEnabled;
        void ApplyCurrentPreference()
        {
            // Windows 通知可能晚于 Stop、离页或新一趟拖拽；旧通知不能清掉新快照和时钟。
            if (_suspended || !_systemMotion.IsWatching) return;
            // 一次关闭通知只取消当时那趟。观察状态按当前偏好同步，即使排队时已关后又开。
            if (disabled && generation == _generation && MotionEnabled) Stop();
            OnPreferenceChanged();
        }
        if (_list.DispatcherQueue.HasThreadAccess) ApplyCurrentPreference();
        else _list.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, ApplyCurrentPreference);
    }

    internal void Stop()
    {
        _generation++;
        _positionsDirty = true;
        _queued = false;
        _before = null;
        foreach (var (_, clock) in _active) clock.Stop();
        _active.Clear();
    }

    // 缓存窗口隐藏时 ListView 仍然 Loaded。关闭旧回调后再完成一次尚未结束的排序提交。
    internal void Suspend()
    {
        if (_suspended) return;
        _suspended = true;
        _collection.CollectionChanged -= OnChanged;
        StopWatchingLayout();
        HomeMotion.LevelChanged -= OnPreferenceChanged;
        _systemMotion.Stop();
        EndDrag();
        Stop();
    }

    internal void Detach()
    {
        if (_detached) return;
        _detached = true;
        Suspend();
    }
}
