// Only the native frame, dispatcher, animation delivery and system preference are inert.
// Every navigation generation and image-gate decision comes from linked production source.
namespace Microsoft.UI.Dispatching
{
    public enum DispatcherQueuePriority { Low, Normal, High }
    public sealed class DispatcherQueue
    {
        private readonly Queue<Action> _pending = [];
        public bool Reject { get; set; }
        public bool HasThreadAccess { get; set; }
        public DispatcherQueuePriority? LastPriority { get; private set; }
        public bool TryEnqueue(Action action) => TryEnqueue(DispatcherQueuePriority.Normal, action);
        public bool TryEnqueue(DispatcherQueuePriority priority, Action action)
        {
            LastPriority = priority;
            if (Reject) return false;
            _pending.Enqueue(action);
            return true;
        }
        public void Drain()
        {
            while (_pending.TryDequeue(out var action)) action();
        }
    }
}

namespace Microsoft.UI.Xaml
{
    public sealed class RoutedEventArgs : EventArgs;
    public delegate void RoutedEventHandler(object sender, RoutedEventArgs args);
    public class DependencyObject
    {
        public DependencyObject? VisualParent { get; set; }
        public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new();
    }
    public class FrameworkElement : DependencyObject
    {
        private RoutedEventHandler? _loaded;
        private RoutedEventHandler? _unloaded;
        public bool IsLoaded { get; private set; }
        public object? XamlRoot { get; private set; }
        public double Opacity { get; set; } = 1;
        public Media.TranslateTransform? RenderTransform { get; set; }
        public int LoadedHandlers => _loaded?.GetInvocationList().Length ?? 0;
        public int UnloadedHandlers => _unloaded?.GetInvocationList().Length ?? 0;
        public event RoutedEventHandler Loaded { add => _loaded += value; remove => _loaded -= value; }
        public event RoutedEventHandler Unloaded { add => _unloaded += value; remove => _unloaded -= value; }
        public void Load()
        {
            IsLoaded = true;
            XamlRoot = new object();
            _loaded?.Invoke(this, new RoutedEventArgs());
        }
        public void Unload()
        {
            IsLoaded = false;
            XamlRoot = null;
            _unloaded?.Invoke(this, new RoutedEventArgs());
        }
        public Action LateLoad()
        {
            var callbacks = _loaded;
            return () => callbacks?.Invoke(this, new RoutedEventArgs());
        }
    }
}

namespace Microsoft.UI.Xaml.Navigation
{
    public enum NavigationMode { New, Back, Forward, Refresh }
}

namespace Microsoft.UI.Xaml.Controls
{
    public sealed class Page : Microsoft.UI.Xaml.FrameworkElement
    {
        public Frame? Frame { get; set; }
    }
    public sealed class Frame : Microsoft.UI.Xaml.FrameworkElement
    {
        public object? Content { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public sealed class TranslateTransform : Microsoft.UI.Xaml.DependencyObject;
    public static class VisualTreeHelper
    {
        public static int ParentReads { get; private set; }
        public static Microsoft.UI.Xaml.DependencyObject? GetParent(Microsoft.UI.Xaml.DependencyObject element)
        {
            ParentReads++;
            return element.VisualParent;
        }
    }
    public static class CompositionTarget
    {
        private static EventHandler<object>? _rendering;
        public static int HandlerCount => _rendering?.GetInvocationList().Length ?? 0;
        public static event EventHandler<object> Rendering { add => _rendering += value; remove => _rendering -= value; }
        public static void Render() => _rendering?.Invoke(null, EventArgs.Empty);
        public static Action LateRender()
        {
            var callbacks = _rendering;
            return () => callbacks?.Invoke(null, EventArgs.Empty);
        }
    }
}

namespace Microsoft.UI.Xaml.Media.Animation
{
    public sealed partial class Storyboard
    {
        private EventHandler<object>? _completed;
        public static List<Storyboard> Created { get; } = [];
        public static bool FailNextBegin { get; set; }
        public bool ThrowOnStop { get; set; }
        public Storyboard() => Created.Add(this);
        public bool IsRunning { get; private set; }
        public int Handlers => _completed?.GetInvocationList().Length ?? 0;
        public event EventHandler<object> Completed { add => _completed += value; remove => _completed -= value; }
        public void Begin()
        {
            if (FailNextBegin)
            {
                FailNextBegin = false;
                throw new InvalidOperationException("Controlled native animation failure");
            }
            IsRunning = true;
        }
        public void Stop()
        {
            if (ThrowOnStop) throw new InvalidOperationException("Controlled native Stop failure");
            IsRunning = false;
        }
        public void Complete() => _completed?.Invoke(this, EventArgs.Empty);
        public Action LateCompletion()
        {
            var callback = _completed;
            return () => callback?.Invoke(this, EventArgs.Empty);
        }
    }
}

namespace Windows.Foundation
{
    public delegate void TypedEventHandler<in TSender, in TArgs>(TSender sender, TArgs args);
}

namespace Windows.UI.ViewManagement
{
    public sealed class UISettingsAnimationsEnabledChangedEventArgs : EventArgs;
    public sealed class UISettings
    {
        public enum EventFailure { None, Before, After }
        public static EventFailure AddFailure { get; set; }
        public static EventFailure RemoveFailure { get; set; }
        private Windows.Foundation.TypedEventHandler<UISettings, UISettingsAnimationsEnabledChangedEventArgs>? _changed;
        public static List<UISettings> Created { get; } = [];
        public static bool Enabled { get; set; } = true;
        public UISettings() => Created.Add(this);
        public bool AnimationsEnabled => Enabled;
        public event Windows.Foundation.TypedEventHandler<UISettings, UISettingsAnimationsEnabledChangedEventArgs> AnimationsEnabledChanged
        {
            add
            {
                if (AddFailure == EventFailure.Before) throw new InvalidOperationException("System event pre-add failure");
                _changed += value;
                if (AddFailure == EventFailure.After) throw new InvalidOperationException("System event post-add failure");
            }
            remove
            {
                if (RemoveFailure == EventFailure.Before) throw new InvalidOperationException("System event pre-remove failure");
                _changed -= value;
                if (RemoveFailure == EventFailure.After) throw new InvalidOperationException("System event post-remove failure");
            }
        }
        public Action CaptureChange()
        {
            var callback = _changed;
            return () => callback?.Invoke(this, new());
        }
        public void ReleaseFaultEndpoint() => _changed = null;
        public int Handlers => _changed?.GetInvocationList().Length ?? 0;
        public void Change(bool enabled)
        {
            Enabled = enabled;
            _changed?.Invoke(this, new());
        }
    }
}

namespace Momoka.Shell.Views
{
    internal static class HomeMotion
    {
        public static bool PreferenceEnabled { get; private set; } = true;
        public static bool AnimationsEnabled => PreferenceEnabled && Windows.UI.ViewManagement.UISettings.Enabled;
        public const int ShortFadeMilliseconds = 100;
        public static bool IsReduced { get; private set; }
        public static event Action? LevelChanged;
        public static event Action? PreferenceChanged;
        public static void ChangeGpu() => PreferenceChanged?.Invoke();
        public static void ApplyPreference(bool enabled, bool reduced = false)
        {
            if (PreferenceEnabled == enabled && IsReduced == reduced) return;
            PreferenceEnabled = enabled;
            IsReduced = reduced;
            LevelChanged?.Invoke();
            PreferenceChanged?.Invoke();
        }
    }
}
