using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Diagnostics;
using Momoka.Shell.ViewModels;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace Momoka.Shell.Views;

/// <summary>
/// 设置行的显隐、补位和卡片高度共用一趟短动画，不借用无法调速的系统 Add/Delete 过渡。
/// Rows 当场更新；只有删除行的不可交互副本留到淡出结束，正常控件不搬树、不重建。
/// </summary>
internal sealed class SettingsRowsMotion : IDisposable
{
    internal const int DurationMs = 160;
    internal const int ReducedDurationMs = 100;
    private readonly ItemsControl _list;
    private readonly SettingSection _section;
    private readonly Border? _surface;
    private readonly SettingsMotionSubscription _systemMotion = new();
    private readonly List<(FrameworkElement Element, long Token)> _visibilitySubscriptions = [];
    private readonly Dictionary<SettingRow, RowFrame> _known = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<FrameworkElement, RowRestore> _animated = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<FrameworkElement> _measuredRows = new(ReferenceEqualityComparer.Instance);
    private Dictionary<FrameworkElement, object>? _waitingOpacity;
    private bool _rowsDirty = true;
    private bool _changedWhileStatic;
    private RowFrame[] _fromRows = [];
    private Storyboard? _board;
    private EventHandler<object>? _completed;
    private TurnFrame? _pendingTurn;
    private SettingsRowsLayout? _layout;
    private readonly SettingsRowsFades _fades = new();
    private int _duration;
    private Popup? _ghost;
    private Canvas? _ghostRows;
    private readonly List<(ContentPresenter Copy, Rect Bounds)> _ghostPositions = [];
    private bool _queued;
    private bool _waitingToBegin;
    private bool _arranging;
    private bool _handlingLayout;
    private Rect? _ghostBounds;
    private Point? _ghostOrigin;
    private bool _detached;
    private bool _suspended = true;
    private int _generation;
    private double _fromHeight;

    internal SettingsRowsMotion(ItemsControl list, SettingSection section, bool suspended = false)
    {
        _list = list;
        _section = section;
        _surface = VisualTreeHelper.GetParent(list) as Border;
        _list.Unloaded += OnUnloaded;
        if (!suspended) Resume();
    }

    internal void Resume()
    {
        if (!_suspended || _detached) return;
        _suspended = false;
        _section.Rows.CollectionChanged += OnChanged;
        _section.PropertyChanged += OnSectionChanged;
        _list.LayoutUpdated += OnLayoutUpdated;
        _list.SizeChanged += OnRowsSizeChanged;
        HomeMotion.LevelChanged += OnLevelChanged;
        _systemMotion.Start(OnSystemPreferenceChanged);
        if (_surface is not null) _surface.SizeChanged += OnSurfaceSizeChanged;
        foreach (var element in Ancestors())
            _visibilitySubscriptions.Add((element, element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, OnVisibilityChanged)));
        // 缓存期间模型可以变化，恢复时从现在的布局开始，不补播旧变化。
        _changedWhileStatic = false;
        ApplyPreference();
        RememberRows();
    }

    internal bool IsAnimating => _queued || _waitingToBegin || _board is not null || _pendingTurn?.Apply is not null;

    // 仅保留最后一次变更的回执。取证直接读取，不向 UI 线程增加心跳或逐帧日志。
    internal string LastPath { get; private set; } = "Static";
    internal string? LastFallbackReason { get; private set; }
    internal int LastTrackCount { get; private set; }
    internal int LastOpacityCount { get; private set; }
    internal int LastDurationMs { get; private set; }
    internal int LastGhostCount { get; private set; }
    internal CopyPreparation LastCopyPreparation { get; private set; }
    internal readonly record struct CopyPreparation(long StartedAt, long OpenedAt, long RealizedAt, long ReadyAt,
        int Elements, bool ExplicitLayout)
    {
        internal bool Within(long layout, long begin) => layout > 0 && layout <= StartedAt && StartedAt <= OpenedAt
            && OpenedAt <= RealizedAt && RealizedAt <= ReadyAt && ReadyAt <= begin && Elements > 0;
    }
    internal int LastMovedSections { get; private set; }
    internal double? AddedFromOpacity { get; private set; }
    internal double? RemovedAtReverseOpacity { get; private set; }
    internal long LastQueuedAt { get; private set; }
    internal long LastLayoutAt { get; private set; }
    internal long LastTurnAt { get; private set; }
    internal long LastPreparedAt { get; private set; }
    internal long LastReadyFrameAt { get; private set; }
    internal long LastBeganAt { get; private set; }
    internal long LastEndedAt { get; private set; }
    internal double VisibleHeight => _layout?.VisibleHeight(Remaining) ?? _surface?.ActualHeight ?? 0;

    // WinUI 的独立动画可以留在合成线程，依赖属性在 UI 线程上仍读到起点。
    // 只在反向和取证时读取本趟实际时钟，同步采样全部 CubicEase EaseOut 轨道。
    private double Remaining => _board is null ? 1 : RemainingAt(_board.GetCurrentTime());

    private double RemainingAt(TimeSpan elapsed)
    {
        var t = 1 - Math.Clamp(elapsed.TotalMilliseconds / _duration, 0, 1);
        return t * t * t;
    }

    private void ResetReceipt()
    {
        LastPath = "Static";
        LastFallbackReason = null;
        LastDurationMs = LastTrackCount = LastOpacityCount = LastGhostCount = LastMovedSections = 0;
        AddedFromOpacity = RemovedAtReverseOpacity = null;
        LastCopyPreparation = default;
        LastQueuedAt = LastTurnAt = LastLayoutAt = LastPreparedAt = LastReadyFrameAt = LastBeganAt = LastEndedAt = 0;
    }

    private void OnLevelChanged()
    {
        if (_detached || _suspended) return;
        if (IsAnimating) Stop();
        ApplyPreference();
    }

    // Kept for the page/probe's existing preference contract. This now means controllable row motion
    // is enabled, NOT that ItemContainerTransitions contains fixed-duration Windows transitions.
    internal bool HasTransitions => !_suspended && _systemMotion.IsWatching && HomeMotion.AnimationsEnabled;

    internal void ApplyPreference()
    {
        if (_suspended) return;
        _rowsDirty = true;
        if (_list.ItemContainerTransitions is not { Count: 0 }) _list.ItemContainerTransitions = new TransitionCollection();
        if (!HasTransitions) Stop();
        // 恢复通知后，设置模型可在同一调用栈插回从属行。先按当前行重建基准，不能等下一次布局通知。
        else if (_changedWhileStatic && CanAnimate) RememberRows();
    }

    private bool CanAnimate => HasTransitions && RowsVisible;

    private bool RowsVisible => _surface is not null && _list.IsLoaded && _list.XamlRoot is not null
        && _section.IsVisible && _section.Rows.Count > 0
        && Ancestors().All(element => element.Visibility == Visibility.Visible);

    private IEnumerable<FrameworkElement> Ancestors()
    {
        for (DependencyObject? owner = _list; owner is not null; owner = VisualTreeHelper.GetParent(owner))
            if (owner is FrameworkElement element) yield return element;
    }

    private void OnChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (!CanAnimate)
        {
            Stop();
            _changedWhileStatic = true;
            ResetReceipt();
            return;
        }
        if (_queued) return; // One UI turn, one final desired layout; Rows itself never waits for us.

        var remaining = Remaining;
        var from = _layout?.VisibleHeight(remaining) ?? _surface!.ActualHeight;
        var previousEnd = _layout?.VisibleHeight(0);
        var previousStart = LastBeganAt;
        var frames = _known.Values.Select(frame => frame with
        {
            Bounds = _animated.TryGetValue(frame.Target, out var restore) && restore.Distance != 0
                ? new Rect(frame.Bounds.X, frame.Bounds.Y + restore.Distance * remaining, frame.Bounds.Width, frame.Bounds.Height)
                : frame.Bounds,
            Opacity = _fades.ReadOpacity(frame.Target, remaining)
        }).Concat(_ghostPositions.Where(ghost => ghost.Copy.Content is SettingRow)
            .Select(ghost => new RowFrame((SettingRow)ghost.Copy.Content!, ghost.Copy, ghost.Bounds, _fades.ReadOpacity(ghost.Copy, remaining))))
            .ToArray();
        var reversing = frames.Length > _known.Count ? frames[_known.Count].Opacity : (double?)null;
        Stop();
        ResetReceipt();
        RemovedAtReverseOpacity = reversing;
        LastQueuedAt = Stopwatch.GetTimestamp();
        _fromHeight = from;
        _fromRows = frames;
        _queued = true;
        if (from > 0)
        {
            _surface!.Height = from;
            _surface.Clip = new RectangleGeometry { Rect = new Rect(0, 0, _surface.ActualWidth, from) };
        }
        var generation = _generation;
        if (previousEnd is { } end && previousStart != 0 && remaining > 0)
            WatchTurn(generation, previousStart, end, remaining);
        // 完整档反向收起时原行同样会立即离树，须在下一批常规布局前放好当前透明度的退出副本。
        // 同步的一组更改仍只排一次，系统关闭通知始终可优先中断。
        var priority = !HomeMotion.IsReduced && args.Action == NotifyCollectionChangedAction.Remove
            ? DispatcherQueuePriority.Normal : DispatcherQueuePriority.Low;
        if (!_list.DispatcherQueue.TryEnqueue(priority, () =>
        {
            if (generation == _generation) Animate(generation);
        })) Stop();
    }

    // 重建模板期间 UI 线程可能错过若干帧。旧的独立位移会继续，直到下一次绘制提交停止。
    // 只观察这个交接帧。若布局队列先执行，等退出模板准备完成再补读同一时钟。
    private void WatchTurn(int generation, long previousStart, double previousEnd, double remaining)
    {
        TryWatchFrame(generation, () =>
        {
            LastTurnAt = Stopwatch.GetTimestamp();
            var next = RemainingAt(Stopwatch.GetElapsedTime(previousStart, LastTurnAt));
            if (next >= remaining) return;
            var ratio = next / remaining;
            _fromHeight = previousEnd + (_fromHeight - previousEnd) * ratio;
            for (var index = 0; index < _fromRows.Length; index++)
            {
                var frame = _fromRows[index];
                // 仍在树上的行以前一趟终态为基准；移除副本保持位置，继续淡出。
                var known = _known.GetValueOrDefault(frame.Row);
                var opacity = known?.Opacity ?? 0;
                var bounds = frame.Bounds;
                var endY = known?.Bounds.Y ?? bounds.Y;
                _fromRows[index] = frame with
                {
                    Bounds = new Rect(bounds.X, endY + (bounds.Y - endY) * ratio, bounds.Width, bounds.Height),
                    Opacity = opacity + (frame.Opacity - opacity) * ratio
                };
            }
            RemovedAtReverseOpacity *= ratio;
            if (_arranging) return;
            HoldReturningRows();
            if (generation != _generation) return;
            _surface!.Height = _fromHeight;
            if (_surface.Clip is RectangleGeometry clip) clip.Rect = new Rect(0, 0, _surface.ActualWidth, _fromHeight);
        });
    }

    private bool TryWatchFrame(int generation, Action apply)
    {
        if (_pendingTurn is not null) return false; // 上一趟退订结果未知，不能再叠加一个观察者。
        var frameRequest = _pendingTurn = new TurnFrame();
        frameRequest.Apply = () =>
        {
            if (_generation != generation || _pendingTurn != frameRequest) return;
            StopWatchingTurn();
            if (!CanAnimate) { Stop(); return; }
            apply();
        };
        try
        {
            CompositionTarget.Rendering += frameRequest.OnRendering;
            return true;
        }
        catch (Exception error)
        {
            StopWatchingTurn();
            Log.Warn("设置", $"无法观察设置行绘制帧，沿用当前的动效进度 (TurnAttach, 0x{error.HResult:X8})");
            return false;
        }
    }

    private void StopWatchingTurn()
    {
        if (_pendingTurn is not { } frame) return;
        var active = frame.Apply is not null;
        frame.Apply = null;
        try
        {
            CompositionTarget.Rendering -= frame.OnRendering;
            _pendingTurn = null;
        }
        catch (Exception error)
        {
            if (active) Log.Warn("设置", $"无法确认交接帧已退订，旧回调已失效 (TurnDetach, 0x{error.HResult:X8})");
        }
    }

    private void Animate(int generation)
    {
        if (!CanAnimate)
        {
            Stop();
            return;
        }
        try
        {
            _arranging = true;
            ReleaseReturningRows();
            if (generation != _generation) return;
            _surface!.Height = double.NaN;
            _surface.Clip = null;
            _list.UpdateLayout();
            if (generation != _generation) return;
            LastLayoutAt = Stopwatch.GetTimestamp();
            if (!CanAnimate)
            {
                Stop();
                return;
            }
            var to = _surface.ActualHeight;
            var current = CurrentRows().ToArray();
            var reduced = HomeMotion.IsReduced;
            if (!reduced)
            {
                var removed = _fromRows.Where(old => !current.Any(frame => SameRow(old.Row, frame.Row))).ToArray();
                PrepareRemovedRows(removed);
                if (generation != _generation) return;
                LastGhostCount = _ghostPositions.Count;
            }
            // 退出副本的模板实现可能阻塞 UI。旧独立轨道在此期间仍可前进，必须在耗时准备后
            // 统一校准起点，再创建真实行、退出副本、裁切边和后续卡片的全部轨道。
            // 回调先退订，已经到达的交接帧或迟到回调都不能重复推进起点。
            _pendingTurn?.Apply?.Invoke();
            if (generation != _generation) return;
            _known.Clear();
            foreach (var frame in current) _known.Add(frame.Row, frame);
            // 焦点归还和反向交接已完成。旧模板与行只在本次准备期间使用，不能留到动画结束。
            var from = _fromRows;
            _fromRows = [];
            foreach (var old in from)
                if (!ReferenceEquals(_known.GetValueOrDefault(old.Row)?.Target, old.Target) && _measuredRows.Remove(old.Target))
                    old.Target.SizeChanged -= OnRowsSizeChanged;
            var board = new Storyboard();
            _duration = reduced ? ReducedDurationMs : DurationMs;
            if (_fromHeight > 0 && Math.Abs(to - _fromHeight) >= 0.5)
            {
                _layout = new SettingsRowsLayout(_surface, _fromHeight, to);
                _layout.Attach(board, _duration, Ancestors().FirstOrDefault(element => element is ScrollView or ScrollViewer));
                LastMovedSections = _layout.MovedSections;
            }

            foreach (var frame in current)
            {
                var previous = from.FirstOrDefault(old => SameRow(old.Row, frame.Row));
                var opacity = previous?.Opacity ?? 0;
                var distance = previous is null ? 0 : previous.Bounds.Y - frame.Bounds.Y;
                if (Math.Abs(distance) < 0.5 && Math.Abs(opacity - frame.Opacity) < 0.01) continue;
                var restore = new RowRestore(frame.Target.ReadLocalValue(UIElement.OpacityProperty),
                    frame.Target.ReadLocalValue(UIElement.RenderTransformProperty));
                _animated.Add(frame.Target, restore);
                if (Math.Abs(opacity - frame.Opacity) >= 0.01)
                {
                    frame.Target.Opacity = opacity;
                    AddedFromOpacity ??= opacity;
                    _fades.Add(frame.Target, opacity, frame.Opacity);
                }
                if (Math.Abs(distance) >= 0.5)
                {
                    var drift = new TranslateTransform { Y = distance };
                    restore.Distance = distance;
                    var transforms = new TransformGroup();
                    if (frame.Target.RenderTransform is { } original) transforms.Children.Add(original);
                    transforms.Children.Add(drift);
                    frame.Target.RenderTransform = transforms;
                    board.AddDouble(drift, "Y", distance, 0, _duration);
                }
            }

            if (!reduced)
            {
                for (var index = 0; index < _ghostPositions.Count; index++)
                {
                    var (copy, bounds) = _ghostPositions[index];
                    var previous = from.FirstOrDefault(old => copy.Content is SettingRow snapshot && SameRow(old.Row, snapshot));
                    if (previous is not null)
                    {
                        bounds = previous.Bounds;
                        copy.Opacity = previous.Opacity;
                        _ghostPositions[index] = (copy, bounds);
                    }
                    _layout?.ClipCopy(board, _duration, copy, bounds);
                    _fades.Add(copy, copy.Opacity, 0);
                }
                PositionRemovedRows();
            }
            // 完整档先把删除副本画在原位。Rendering 内直接 Begin 仍会把上一帧模板布局的
            // 耗时计入首跳，等回调退出再一次启动全部轨道。其间仍可立即反向或取消。
            LastPreparedAt = Stopwatch.GetTimestamp();
            _queued = false;
            if (LastGhostCount > 0 && _layout is not null && TryWatchFrame(generation, () => QueueBegin(generation, board))) return;
            Begin(generation, board);
        }
        catch (Exception error) { Fail(generation, error); }
        finally { _arranging = false; }
    }

    private void QueueBegin(int generation, Storyboard board)
    {
        // 这里只是 Rendering 回调进入时点，不能作为 DWM 已呈现或旧动画已停止的证据。
        LastReadyFrameAt = Stopwatch.GetTimestamp();
        _waitingToBegin = true;
        try
        {
            if (!_list.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
            {
                if (generation != _generation) return;
                _waitingToBegin = false;
                if (!CanAnimate) { Stop(); return; }
                Begin(generation, board);
            })) Stop();
        }
        catch (Exception error) { Fail(generation, error); }
    }

    private void Begin(int generation, Storyboard board)
    {
        try
        {
            _fades.Attach(board, _duration);
            if (board.Children.Count == 0)
            {
                Stop();
                return;
            }
            _board = board;
            _completed = (_, _) =>
            {
                // A posted Completed from a canceled run must not clear a replacement run.
                if (generation != _generation || !ReferenceEquals(_board, board)) return;
                Stop();
            };
            board.Completed += _completed;
            board.Begin();
            LastBeganAt = Stopwatch.GetTimestamp();
            LastOpacityCount = _fades.Count;
            LastTrackCount = board.Children.Count;
            LastPath = "Storyboard";
            LastDurationMs = _duration;
        }
        catch (Exception error) { Fail(generation, error); }
    }

    private void Fail(int generation, Exception error)
    {
        if (generation != _generation) return;
        var reason = LastLayoutAt == 0 ? "LayoutFailed" : "StoryboardFailed";
        LastFallbackReason = reason;
        Stop();
        Log.Warn("设置", $"设置行动画失败，直接显示内容 ({reason}, 0x{error.HResult:X8})");
    }

    private static bool SameRow(SettingRow first, SettingRow second) => ReferenceEquals(first, second)
        || first.Label == second.Label && first.GetType() == second.GetType();

    // 反向时模板可能先于动画队列进入画面。等候期间沿用离场透明度，防止新行先全亮再淡入。
    // 布局与交接帧可能先后到达，二者都只更新已实现的新模板，不动原有行或框架容器。
    private void HoldReturningRows()
    {
        if (_section.Rows.Count <= _known.Count || (_pendingTurn is null && LastTurnAt == 0)) return;
        foreach (var row in _section.Rows)
        {
            if (_known.ContainsKey(row) || RowTarget(row) is not { } target) continue;
            var opacity = _fromRows.FirstOrDefault(old => SameRow(old.Row, row))?.Opacity ?? 0;
            if (Math.Abs(target.Opacity - opacity) < 0.01) continue;
            _waitingOpacity ??= new(ReferenceEqualityComparer.Instance);
            _waitingOpacity.TryAdd(target, target.ReadLocalValue(UIElement.OpacityProperty));
            target.Opacity = opacity;
            if (!_queued) return;
        }
    }

    private void ReleaseReturningRows()
    {
        if (_waitingOpacity is not { } pending) return;
        _waitingOpacity = null;
        foreach (var (target, original) in pending) RestoreLocal(target, UIElement.OpacityProperty, original);
    }

    private FrameworkElement? RowTarget(SettingRow row) =>
        _list.ContainerFromItem(row) is FrameworkElement container && VisualTreeHelper.GetChildrenCount(container) > 0
            ? VisualTreeHelper.GetChild(container, 0) as FrameworkElement : null;

    private IEnumerable<RowFrame> CurrentRows()
    {
        foreach (var row in _section.Rows)
        {
            // Only the template root is ours to move, never the framework's layout container.
            if (RowTarget(row) is not { } target) continue;
            var bounds = target.TransformToVisual(_list).TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
            if (bounds.Width > 0 && bounds.Height > 0) yield return new RowFrame(row, target, bounds, target.Opacity);
        }
    }

    private void RememberRows()
    {
        if (_suspended || IsAnimating || _arranging || _list.XamlRoot is null) return;
        _changedWhileStatic = false;
        var previous = new HashSet<FrameworkElement>(_measuredRows, ReferenceEqualityComparer.Instance);
        _measuredRows.Clear();
        _known.Clear();
        foreach (var frame in CurrentRows())
        {
            _known.Add(frame.Row, frame);
            _measuredRows.Add(frame.Target);
            if (!previous.Remove(frame.Target)) frame.Target.SizeChanged += OnRowsSizeChanged;
        }
        foreach (var target in previous) target.SizeChanged -= OnRowsSizeChanged;
        // A first Loaded can precede container realization; retry until every row is measured.
        _rowsDirty = _known.Count != _section.Rows.Count;
    }

    private void OnRowsSizeChanged(object sender, SizeChangedEventArgs args) => _rowsDirty = true;

    private Canvas CreateGhostCanvas()
    {
        // A Popup avoids reparenting the live ItemsControl (and its focus/Loaded lifetime). These
        // presenters are disposable visual copies, not an ItemsSource or delayed availability state.
        // PositionRemovedRows 统一按视口写入第一组宽高和坐标，避免先布置整卡再覆盖。
        var canvas = _ghostRows = new Canvas { IsHitTestVisible = false, IsTabStop = false };
        _ghost = new Popup
        {
            XamlRoot = _list.XamlRoot,
            Child = canvas,
            IsHitTestVisible = false,
            IsTabStop = false,
            RequestedTheme = _list.ActualTheme
        };
        AutomationProperties.SetAccessibilityView(_ghost, AccessibilityView.Raw);
        return canvas;
    }

    private void PrepareRemovedRows(IReadOnlyList<RowFrame> removed)
    {
        if (removed.Count == 0 || _list.ItemTemplate is null && _list.ItemTemplateSelector is null) return;
        var startedAt = Stopwatch.GetTimestamp();
        Canvas? canvas = null;
        foreach (var old in removed)
        {
            if (old.Row.CreateExitSnapshot() is not { } snapshot) continue;
            canvas ??= CreateGhostCanvas();
            var copy = new ContentPresenter
            {
                Content = snapshot,
                ContentTemplate = _list.ItemTemplate,
                ContentTemplateSelector = _list.ItemTemplateSelector,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Top,
                Width = old.Bounds.Width,
                Height = old.Bounds.Height,
                Opacity = old.Opacity,
                IsHitTestVisible = false,
                IsTabStop = false,
                FlowDirection = _list.FlowDirection
            };
            canvas.Children.Add(copy);
            _ghostPositions.Add((copy, old.Bounds));
        }
        if (canvas is null) return;
        PositionRemovedRows();
        _ghost!.IsOpen = true;
        var openedAt = Stopwatch.GetTimestamp();
        if (!ReferenceEquals(canvas, _ghostRows)) return;
        canvas.UpdateLayout();
        var realizedAt = Stopwatch.GetTimestamp();
        if (!ReferenceEquals(canvas, _ghostRows)) return;
        var elements = DisableCopyTree(canvas);
        if (ReferenceEquals(canvas, _ghostRows))
            LastCopyPreparation = new(startedAt, openedAt, realizedAt, Stopwatch.GetTimestamp(), elements, true);
    }

    // 模板已实现，首帧前一次走完。每个节点只跨 WinRT 读一次子项数，不为每层创建迭代器。
    private static int DisableCopyTree(DependencyObject root)
    {
        var elements = 0;
        if (root is UIElement element)
        {
            element.IsHitTestVisible = false;
            element.IsTabStop = false;
            AutomationProperties.SetAccessibilityView(element, AccessibilityView.Raw);
            elements++;
        }
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
            elements += DisableCopyTree(VisualTreeHelper.GetChild(root, index));
        return elements;
    }

    private void PositionRemovedRows()
    {
        if (_ghost is null || _ghostRows is null || _surface is null) return;
        var origin = _list.TransformToVisual(null).TransformPoint(new Point());

        var bounds = new Rect(0, 0, _list.ActualWidth,
            Math.Max(0, _fromHeight - _surface.Padding.Top - _surface.Padding.Bottom
                - _surface.BorderThickness.Top - _surface.BorderThickness.Bottom));
        // Popups don't inherit the page ScrollView's clip. Keep the copies inside the same viewport
        // while scrolling or resizing; they must never paint over the navigation/next card.
        foreach (var ancestor in Ancestors().Where(element => element is ScrollView or ScrollViewer))
        {
            var viewport = ancestor.TransformToVisual(_list).TransformBounds(new Rect(0, 0, ancestor.ActualWidth, ancestor.ActualHeight));
            var left = Math.Max(bounds.Left, viewport.Left);
            var top = Math.Max(bounds.Top, viewport.Top);
            bounds = new Rect(left, top, Math.Max(0, Math.Min(bounds.Right, viewport.Right) - left),
                Math.Max(0, Math.Min(bounds.Bottom, viewport.Bottom) - top));
        }
        // Give the popup only the visible slice, not the whole old card. Otherwise its default
        // root-bounds constraint can relocate a partially offscreen card and misalign the copies.
        // LayoutUpdated is global. Rewriting identical bounds/clip there schedules another layout,
        // so stable geometry must be a genuine no-op (especially for hidden cached sections).
        if (_ghostBounds == bounds && _ghostOrigin == origin) return;
        _ghostBounds = bounds;
        _ghostOrigin = origin;
        _ghost.HorizontalOffset = origin.X + bounds.Left;
        _ghost.VerticalOffset = origin.Y + bounds.Top;
        _ghostRows.Width = bounds.Width;
        _ghostRows.Height = bounds.Height;
        _ghostRows.Clip = new RectangleGeometry { Rect = new Rect(0, 0, bounds.Width, bounds.Height) };
        foreach (var (copy, position) in _ghostPositions)
        {
            Canvas.SetLeft(copy, position.X - bounds.Left);
            Canvas.SetTop(copy, position.Y - bounds.Top);
        }
    }

    private void OnLayoutUpdated(object? sender, object args)
    {
        if (_arranging || _handlingLayout || _suspended) return;
        // LayoutUpdated covers the whole tree, including scrollbars and other cached pages.
        // Row coordinates relative to this list only change after a local layout change.
        if (!IsAnimating && !_rowsDirty) return;
        _handlingLayout = true;
        try
        {
            if (!CanAnimate)
            {
                if (IsAnimating || _ghost is not null || _layout is not null) Stop();
                _rowsDirty = false;
                // 静态档重新展开也会替换模板。仅在本卡布局失效时更新，供下次收起判断焦点归属。
                if (RowsVisible) RememberRows();
            }
            else if (_queued) HoldReturningRows();
            else if (IsAnimating) PositionRemovedRows();
            else RememberRows();
        }
        finally { _handlingLayout = false; }
    }

    private void OnSurfaceSizeChanged(object sender, SizeChangedEventArgs args)
    {
        _rowsDirty = true;
        if (!_arranging && IsAnimating && Math.Abs(args.NewSize.Width - args.PreviousSize.Width) >= 0.5) Stop();
    }

    private void OnSectionChanged(object? sender, PropertyChangedEventArgs args)
    {
        // SettingSection 先通知计数，再由 ItemsControl 回收容器。旧模板还在树上才能确认焦点归属。
        if (args.PropertyName == nameof(SettingSection.Count) && _section.Rows.Count < _known.Count)
            ReturnRemovedRowFocus();
        if (args.PropertyName != nameof(SettingSection.IsVisible)) return;
        _rowsDirty = true;
        if (!_section.IsVisible) Stop();
    }

    private void ReturnRemovedRowFocus()
    {
        if (_suspended || !_section.IsVisible || _section.Rows.Count == 0 || !_list.IsLoaded || _list.XamlRoot is not { } root) return;
        var removed = FocusedRow(FocusManager.GetFocusedElement(root) as DependencyObject);
        if (removed is null || _section.Rows.Contains(removed.Row)) return;
        // 只接回确实被移除的控件。邻卡、搜索框和仍可用的后续行保留原焦点。
        foreach (var prior in _known.Values.Where(frame => frame.Bounds.Y < removed.Bounds.Y).OrderByDescending(frame => frame.Bounds.Y))
            if (_section.Rows.Contains(prior.Row) && FocusManager.FindFirstFocusableElement(prior.Target) is Control control
                && control.Focus(FocusState.Keyboard)) return;
    }

    private RowFrame? FocusedRow(DependencyObject? focused)
    {
        for (var node = focused; node is not null && !ReferenceEquals(node, _list); node = VisualTreeHelper.GetParent(node))
            foreach (var frame in _known.Values)
                if (ReferenceEquals(frame.Target, node)) return frame;
        return null;
    }

    private void OnVisibilityChanged(DependencyObject sender, DependencyProperty property)
    {
        _rowsDirty = true;
        if (!CanAnimate) Stop();
    }

    private void OnSystemPreferenceChanged(UISettings sender)
    {
        if (_list.DispatcherQueue.HasThreadAccess)
        {
            ApplyPreference();
            return;
        }
        var generation = Volatile.Read(ref _generation);
        var disabled = !sender.AnimationsEnabled;
        _list.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () =>
        {
            // 排队期间可能已经重新开启。关闭只终止当时那一趟，恢复仍按当前行重建基准。
            if (_suspended) return;
            if (disabled && generation == _generation && HomeMotion.AnimationsEnabled) Stop();
            ApplyPreference();
        });
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (!_list.IsLoaded) Detach();
    }

    internal void Stop()
    {
        if (_detached) return;
        _rowsDirty = true;
        _generation++;
        _queued = false;
        _waitingToBegin = false;
        StopWatchingTurn();
        ReleaseReturningRows();
        var board = _board;
        _board = null;
        if (board is not null && _completed is not null) board.Completed -= _completed;
        _completed = null;
        board?.StopForCleanup(nameof(SettingsRowsMotion));
        _fades.Clear();
        _layout?.Dispose();
        _layout = null;
        foreach (var (target, restore) in _animated)
        {
            RestoreLocal(target, UIElement.OpacityProperty, restore.Opacity);
            RestoreLocal(target, UIElement.RenderTransformProperty, restore.Transform);
        }
        _animated.Clear();
        if (_ghost is not null)
        {
            _ghost.IsOpen = false;
            _ghost.Child = null;
        }
        _ghostRows?.Children.Clear();
        _ghostPositions.Clear();
        _ghost = null;
        _ghostRows = null;
        _ghostBounds = null;
        _ghostOrigin = null;
        if (_surface is not null)
        {
            if (!double.IsNaN(_surface.Height)) _surface.Height = double.NaN;
            if (_surface.Clip is not null) _surface.Clip = null;
        }
        _fromRows = [];
        if (LastQueuedAt != 0 && LastEndedAt == 0) LastEndedAt = Stopwatch.GetTimestamp();
    }

    private static void RestoreLocal(DependencyObject target, DependencyProperty property, object value)
    {
        if (ReferenceEquals(value, DependencyProperty.UnsetValue)) target.ClearValue(property);
        else target.SetValue(property, value);
    }

    // 独立窗口 Hide 后列表仍在树上。只保留 Unloaded，确保隐藏时真正离树也能永久释放。
    internal void Suspend()
    {
        if (_suspended) return;
        _suspended = true;
        Stop();
        _section.Rows.CollectionChanged -= OnChanged;
        _section.PropertyChanged -= OnSectionChanged;
        _list.LayoutUpdated -= OnLayoutUpdated;
        _list.SizeChanged -= OnRowsSizeChanged;
        HomeMotion.LevelChanged -= OnLevelChanged;
        _systemMotion.Stop();
        if (_surface is not null) _surface.SizeChanged -= OnSurfaceSizeChanged;
        foreach (var (element, token) in _visibilitySubscriptions)
            element.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token);
        _visibilitySubscriptions.Clear();
        foreach (var target in _measuredRows) target.SizeChanged -= OnRowsSizeChanged;
        _measuredRows.Clear();
        _known.Clear();
    }

    internal void Detach()
    {
        if (_detached) return;
        Suspend();
        _detached = true;
        _list.Unloaded -= OnUnloaded;
        _list.ItemContainerTransitions = new TransitionCollection();
    }

    public void Dispose() => Detach();

    // 原生事件拒绝退订也不能通过静态 Rendering 长期保留整个设置页。
    private sealed class TurnFrame
    {
        internal Action? Apply;
        internal void OnRendering(object? sender, object args) => Apply?.Invoke();
    }

    private sealed record RowFrame(SettingRow Row, FrameworkElement Target, Rect Bounds, double Opacity);
    private sealed class RowRestore(object opacity, object transform)
    {
        internal object Opacity { get; } = opacity;
        internal object Transform { get; } = transform;
        internal double Distance { get; set; }
    }
}
