// Layout, input/row endpoints and a controlled Storyboard clock only; no production cancellation copy.
using System.Collections.ObjectModel;

namespace Windows.Foundation
{
    public readonly record struct Point(double X, double Y);
    public delegate void TypedEventHandler<in TSender, in TArgs>(TSender sender, TArgs args);
}

namespace Microsoft.UI.Dispatching
{
    public enum DispatcherQueuePriority { Low = -10, High = 10 }
    public sealed class DispatcherQueue
    {
        private readonly List<(DispatcherQueuePriority Priority, Action Callback)> _pending = [];
        public int PendingCount => _pending.Count;
        public bool HasThreadAccess { get; set; } = true;
        public bool RejectEnqueue { get; set; }
        public bool TryEnqueue(DispatcherQueuePriority priority, Action callback)
        {
            if (RejectEnqueue) return false;
            _pending.Add((priority, callback));
            return true;
        }
        public void DrainOne()
        {
            if (_pending.Count == 0) return;
            var next = _pending.OrderByDescending(item => item.Priority).First();
            _pending.Remove(next);
            var before = HasThreadAccess;
            HasThreadAccess = true;
            try { next.Callback(); }
            finally { HasThreadAccess = before; }
        }
        public void Drain()
        {
            for (var count = 0; _pending.Count > 0; count++)
            {
                if (count == 100) throw new InvalidOperationException("Unbounded queued work.");
                DrainOne();
            }
        }
    }
}

namespace Microsoft.UI.Xaml
{
    public readonly record struct Duration(TimeSpan TimeSpan);
    public delegate void SizeChangedEventHandler(object sender, SizeChangedEventArgs args);
    public class DependencyObject
    {
        public List<DependencyObject> Children { get; } = [];
        public DependencyObject? Parent { get; private set; }
        public void AddChild(DependencyObject child)
        {
            if (child.Parent is not null) throw new InvalidOperationException("Reparenting a live control.");
            Children.Add(child);
            child.Parent = this;
        }
    }
    public class FrameworkElement : DependencyObject
    {
        public static int TransformCalls { get; set; }
        public string Name { get; set; } = "";
        public object? XamlRoot { get; set; } = new();
        public double ActualHeight { get; set; } = 50;
        public double LayoutY { get; set; }
        public Microsoft.UI.Xaml.Media.TranslateTransform? RenderTransform { get; set; }
        public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new();
        public event EventHandler<object>? LayoutUpdated;
        public event SizeChangedEventHandler? SizeChanged;
        public int LayoutSubscriberCount => LayoutUpdated?.GetInvocationList().Length ?? 0;
        public int SizeSubscriberCount => SizeChanged?.GetInvocationList().Length ?? 0;
        public Action? LayoutReading { get; set; }
        public void UpdateLayout()
        {
            LayoutReading?.Invoke();
            LayoutUpdated?.Invoke(this, new());
        }
        public void Resize(double height)
        {
            if (ActualHeight == height) return;
            ActualHeight = height;
            SizeChanged?.Invoke(this, new());
        }
        private double OriginY()
        {
            var y = LayoutY + (RenderTransform?.Y ?? 0);
            for (var parent = Parent; parent is not null; parent = parent.Parent)
                if (parent is FrameworkElement element) y += element.LayoutY + (element.RenderTransform?.Y ?? 0);
            return y;
        }
        public Microsoft.UI.Xaml.Media.GeneralTransform TransformToVisual(FrameworkElement relative)
        {
            TransformCalls++;
            if (XamlRoot is null || relative.XamlRoot is null) throw new InvalidOperationException("Off-tree visual measurement.");
            return new(OriginY() - relative.OriginY());
        }
    }
    public sealed class SizeChangedEventArgs : EventArgs;
}

namespace Microsoft.UI.Xaml.Controls
{
    public class ListViewBase : Microsoft.UI.Xaml.FrameworkElement;
    public sealed class ContainerContentChangingEventArgs : EventArgs;
    public sealed class ListView : ListViewBase
    {
        public Microsoft.UI.Xaml.FrameworkElement? ItemsPanelRoot { get; set; }
        public int ContainerReads { get; private set; }
        public event Action<ListViewBase, ContainerContentChangingEventArgs>? ContainerContentChanging;
        public int ContainerSubscriberCount => ContainerContentChanging?.GetInvocationList().Length ?? 0;
        public void RaiseContainerChange() => ContainerContentChanging?.Invoke(this, new());
        public Dictionary<object, Microsoft.UI.Xaml.FrameworkElement> Containers { get; } = new(ReferenceEqualityComparer.Instance);
        public Microsoft.UI.Xaml.DependencyObject? ContainerFromItem(object item)
        {
            ContainerReads++;
            return Containers.GetValueOrDefault(item);
        }
    }
    public sealed class DragItemsStartingEventArgs
    {
        public List<object> Items { get; } = [];
        public bool Cancel { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public sealed class TranslateTransform : Microsoft.UI.Xaml.DependencyObject
    {
        private double _baseY;
        private (object Owner, double Value)? _animation;
        public double Y { get => _animation?.Value ?? _baseY; set => _baseY = value; }
        internal void Animate(object owner, double value) => _animation = (owner, value);
        internal void ClearAnimation(object owner)
        {
            if (ReferenceEquals(_animation?.Owner, owner)) _animation = null;
        }
    }
    public sealed class GeneralTransform(double y)
    {
        public Windows.Foundation.Point TransformPoint(Windows.Foundation.Point point) => new(point.X, point.Y + y);
    }
    public static class VisualTreeHelper
    {
        public static int GetChildrenCount(Microsoft.UI.Xaml.DependencyObject parent) => parent.Children.Count;
        public static Microsoft.UI.Xaml.DependencyObject GetChild(Microsoft.UI.Xaml.DependencyObject parent, int index) => parent.Children[index];
    }
}

namespace Microsoft.UI.Xaml.Media.Animation
{
    public readonly record struct KeyTime(TimeSpan TimeSpan)
    {
        public static KeyTime FromTimeSpan(TimeSpan time) => new(time);
    }
    public sealed class KeySpline
    {
        public Windows.Foundation.Point ControlPoint1 { get; set; }
        public Windows.Foundation.Point ControlPoint2 { get; set; }
    }
    public sealed class SplineDoubleKeyFrame
    {
        public KeyTime KeyTime { get; set; }
        public double Value { get; set; }
        public KeySpline? KeySpline { get; set; }
    }
    public sealed class DoubleAnimationUsingKeyFrames
    {
        public Microsoft.UI.Xaml.Duration Duration { get; set; }
        public List<SplineDoubleKeyFrame> KeyFrames { get; } = [];
        public Microsoft.UI.Xaml.DependencyObject? Target { get; internal set; }
        public string Property { get; internal set; } = "";
    }
    public sealed class Storyboard
    {
        private static readonly List<Storyboard> Running = [];
        private static double _now;
        private double _started;
        public List<DoubleAnimationUsingKeyFrames> Children { get; } = [];
        public static Action<Storyboard, bool>? OnBegin { get; set; }
        public Exception? StopFailure { get; set; }
        public event EventHandler<object>? Completed;
        public int CompletionSubscriberCount => Completed?.GetInvocationList().Length ?? 0;
        public static IReadOnlyList<Storyboard> Active => Running;
        public static List<Storyboard> Begun { get; } = [];
        public static void SetTarget(DoubleAnimationUsingKeyFrames animation, Microsoft.UI.Xaml.DependencyObject target) => animation.Target = target;
        public static void SetTargetProperty(DoubleAnimationUsingKeyFrames animation, string property) => animation.Property = property;
        public void Begin()
        {
            OnBegin?.Invoke(this, false);
            _started = _now;
            Running.Add(this);
            Begun.Add(this);
            Step();
            OnBegin?.Invoke(this, true);
        }
        public void Stop()
        {
            Running.Remove(this);
            foreach (var animation in Children)
                if (animation.Target is Microsoft.UI.Xaml.Media.TranslateTransform drift) drift.ClearAnimation(this);
            if (StopFailure is { } error) throw error;
        }
        public Action CapturePostedCompletion()
        {
            var posted = Completed;
            return () => posted?.Invoke(this, new());
        }
        private void Step()
        {
            var elapsed = _now - _started;
            var finished = true;
            foreach (var animation in Children)
            {
                if (elapsed < animation.Duration.TimeSpan.TotalMilliseconds) finished = false;
                var frames = animation.KeyFrames;
                var before = frames.LastOrDefault(frame => frame.KeyTime.TimeSpan.TotalMilliseconds <= elapsed) ?? frames.First();
                var after = frames.FirstOrDefault(frame => frame.KeyTime.TimeSpan.TotalMilliseconds >= elapsed) ?? frames.Last();
                var duration = after.KeyTime.TimeSpan.TotalMilliseconds - before.KeyTime.TimeSpan.TotalMilliseconds;
                var progress = duration <= 0 ? 1 : Math.Clamp((elapsed - before.KeyTime.TimeSpan.TotalMilliseconds) / duration, 0, 1);
                if (animation.Target is Microsoft.UI.Xaml.Media.TranslateTransform drift)
                    drift.Animate(this, before.Value + (after.Value - before.Value) * progress);
            }
            if (finished) Completed?.Invoke(this, new());
        }
        public static void Advance(int milliseconds)
        {
            _now += milliseconds;
            foreach (var board in Running.ToArray()) board.Step();
        }
        public static void Reset()
        {
            foreach (var board in Running.ToArray()) board.Stop();
            Begun.Clear();
            OnBegin = null;
            _now = 0;
        }
    }
}

namespace Momoka.Shell.ViewModels
{
    public sealed class TitleRuleChoice(string term)
    {
        public string Term { get; } = term;
    }
    public sealed class SettingTitleRulesRow
    {
        public ObservableCollection<TitleRuleChoice> Rules { get; } = [];
        public int BeginCalls { get; private set; }
        public int EndCalls { get; private set; }
        public void BeginReorder() => BeginCalls++;
        public void EndReorder() => EndCalls++;
    }
}

namespace Momoka.Shell.Views
{
    internal static class HomeMotion
    {
        private static Action? _changed;
        private static bool _preference = true;
        internal static bool AnimationsEnabled => _preference && Windows.UI.ViewManagement.UISettings.Enabled;
        internal static bool IsReduced { get; private set; }
        internal static bool DecorativeAnimationsEnabled => AnimationsEnabled && !IsReduced;
        internal static void SetReduced(bool reduced)
        {
            IsReduced = reduced;
            _changed?.Invoke();
        }
        private static Action? _preferenceChanged;
        internal static void ToggleGpu() => _preferenceChanged?.Invoke();
        internal static int GpuObservers => _preferenceChanged?.GetInvocationList().Length ?? 0;
        internal static int Subscribers => _changed?.GetInvocationList().Length ?? 0;
        internal static event Action? PreferenceChanged { add => _preferenceChanged += value; remove => _preferenceChanged -= value; }
        internal static event Action? LevelChanged { add => _changed += value; remove => _changed -= value; }
        internal static void ApplyPreference(bool enabled)
        {
            if (_preference == enabled) return;
            _preference = enabled;
            _changed?.Invoke();
        }
        internal static void Reset()
        {
            if (Subscribers != 0 || GpuObservers != 0) throw new InvalidOperationException("Preference subscription leak.");
            _preference = true;
            IsReduced = false;
        }
    }
}

namespace Windows.UI.ViewManagement
{
    public sealed class UISettingsAnimationsEnabledChangedEventArgs : EventArgs;
    public sealed class UISettings
    {
        public static bool Enabled { get; private set; } = true;
        private Windows.Foundation.TypedEventHandler<UISettings, UISettingsAnimationsEnabledChangedEventArgs>? _changed;
        public static List<UISettings> Created { get; } = [];
        public static bool ThrowOnAdd { get; set; }
        public static bool ThrowAfterAdd { get; set; }
        public static bool ThrowOnRemove { get; set; }
        public UISettings() => Created.Add(this);
        public bool AnimationsEnabled => Enabled;
        public int SubscriptionCount => _changed?.GetInvocationList().Length ?? 0;
        public event Windows.Foundation.TypedEventHandler<UISettings, UISettingsAnimationsEnabledChangedEventArgs>? AnimationsEnabledChanged
        {
            add
            {
                if (ThrowOnAdd) throw new InvalidOperationException("Registration rejected.");
                _changed += value;
                if (ThrowAfterAdd) throw new InvalidOperationException("Post-registration rejected.");
            }
            remove
            {
                if (ThrowOnRemove) throw new InvalidOperationException("Removal rejected.");
                _changed -= value;
            }
        }
        public static void SetAnimationsEnabled(bool enabled)
        {
            if (Enabled == enabled) return;
            Enabled = enabled;
            foreach (var settings in Created.ToArray()) settings._changed?.Invoke(settings, new());
        }
        public Action CapturePostedEvent()
        {
            var posted = _changed;
            return () => posted?.Invoke(this, new());
        }
        public static void Reset()
        {
            if (Created.Any(settings => settings.SubscriptionCount != 0))
                throw new InvalidOperationException("System preference subscription leak.");
            Created.Clear();
            Enabled = true;
            ThrowOnAdd = ThrowAfterAdd = ThrowOnRemove = false;
        }
        public static void EndFaultFixture()
        {
            foreach (var settings in Created) settings._changed = null;
            ThrowOnAdd = ThrowAfterAdd = ThrowOnRemove = false;
        }
    }
}
