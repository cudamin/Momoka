// Only XAML/UI APIs and the external page/VM owner are substitutes. Search.cs is linked whole.
namespace Windows.Foundation
{
    public readonly record struct Point(double X = 0, double Y = 0);
}

namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public enum FocusState { Unfocused, Programmatic, Pointer, Keyboard }
    public sealed class XamlRoot;
    public sealed class RoutedEventArgs;

    public class DependencyObject
    {
        private readonly Dictionary<DependencyProperty, object> _values = [];
        private readonly Dictionary<DependencyProperty, Action<DependencyObject, DependencyProperty>> _callbacks = [];
        public void RegisterPropertyChangedCallback(DependencyProperty property, Action<DependencyObject, DependencyProperty> callback) =>
            _callbacks.Add(property, callback);
        public object GetValue(DependencyProperty property) => _values.GetValueOrDefault(property, property.Metadata.DefaultValue);
        public void SetValue(DependencyProperty property, object value)
        {
            _values[property] = value;
            property.Metadata.Changed(this, new());
            if (_callbacks.TryGetValue(property, out var callback)) callback(this, property);
        }

        public List<DependencyObject> Children { get; } = [];
        public DependencyObject? Parent { get; set; }
    }

    public sealed record PropertyMetadata(object DefaultValue, Action<DependencyObject, DependencyPropertyChangedEventArgs> Changed);
    public sealed record DependencyProperty(PropertyMetadata Metadata)
    {
        public static DependencyProperty Register(string name, Type propertyType, Type owner, PropertyMetadata metadata) => new(metadata);
    }
    public sealed class DependencyPropertyChangedEventArgs;
    public static class VisualStateManager
    {
        public static void GoToState(object owner, string state, bool useTransitions) { }
    }

    public class FrameworkElement : DependencyObject
    {
        public object? DataContext { get; set; }
        public string Name { get; set; } = "";
        public double ActualHeight { get; set; } = 40;
        public double Top { get; set; }
        public Visibility Visibility { get; set; } = Visibility.Visible;
        public bool IsLoaded { get; set; } = true;
        public XamlRoot? XamlRoot { get; set; } = new();
        public int LayoutCalls { get; private set; }
        public Action? Layout { get; set; }
        public void UpdateLayout() { LayoutCalls++; Layout?.Invoke(); }
        public Media.GeneralTransform TransformToVisual(FrameworkElement _) => new(Top);
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public sealed class GeneralTransform(double top)
    {
        public Windows.Foundation.Point TransformPoint(Windows.Foundation.Point point) => new(point.X, point.Y + top);
    }

    public static class CompositionTarget
    {
        public static int Subscribers { get; private set; }
        public static event EventHandler<object> Rendering
        {
            add
            {
                Subscribers++;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1);
                    value(null, new());
                    await Task.Delay(1);
                    value(null, new());
                });
            }
            remove { Subscribers--; }
        }
    }

    public static class VisualTreeHelper
    {
        public static int GetChildrenCount(Xaml.DependencyObject root) => root.Children.Count;
        public static Xaml.DependencyObject GetChild(Xaml.DependencyObject root, int index) => root.Children[index];
        public static Xaml.DependencyObject? GetParent(Xaml.DependencyObject root) => root.Parent;
    }
}

namespace Microsoft.UI.Xaml.Input
{
    public sealed class KeyboardAccelerator;
    public sealed class KeyboardAcceleratorInvokedEventArgs
    {
        public bool Handled { get; set; }
    }
    public static class FocusManager
    {
        public static object? Current { get; set; }
        public static object? GetFocusedElement(Xaml.XamlRoot _) => Current;
    }
}

namespace Microsoft.UI.Dispatching
{
    public enum DispatcherQueuePriority { Low }
    public sealed class DispatcherQueue
    {
        private readonly Queue<Action> _callbacks = [];
        public bool Accept { get; set; } = true;
        public int Count => _callbacks.Count;
        public bool TryEnqueue(DispatcherQueuePriority _, Action callback)
        {
            if (!Accept) return false;
            _callbacks.Enqueue(callback);
            return true;
        }
        public void RunOne() => _callbacks.Dequeue()();
        public void Drain() { while (_callbacks.Count > 0) RunOne(); }
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public class Control : FrameworkElement
    {
        public bool IsTabStop { get; set; } = true;
        public bool IsEnabled { get; set; } = true;
        public bool AcceptFocus { get; set; } = true;
        public int FocusCalls { get; private set; }
        public Action? Focused { get; set; }
        public FocusState FocusState { get; protected set; }
        public bool Focus(FocusState state)
        {
            FocusCalls++;
            if (!AcceptFocus) return false;
            FocusState = state;
            Focused?.Invoke();
            return true;
        }
    }

    public sealed class ItemsControl : FrameworkElement
    {
        public object? ItemsSource { get; set; }
        public Dictionary<object, DependencyObject> Containers { get; } = [];
        public DependencyObject? ContainerFromItem(object? item) => item is not null && Containers.TryGetValue(item, out var value) ? value : null;
    }

    public sealed class AutoSuggestBox : Control
    {
        public string Text { get; set; } = "";
        public bool IsSuggestionListOpen { get; set; }
    }
    public sealed class AutoSuggestBoxTextChangedEventArgs;
    public sealed class AutoSuggestBoxQuerySubmittedEventArgs
    {
        public object? ChosenSuggestion { get; init; }
    }

    public sealed class ScrollViewerViewChangedEventArgs(bool intermediate) : EventArgs
    {
        public bool IsIntermediate { get; } = intermediate;
    }
    public sealed record ScrollRequest(int CorrelationId, double X, double Y, bool DisableAnimation);
    public sealed class ScrollViewer : FrameworkElement
    {
        private EventHandler<ScrollViewerViewChangedEventArgs>? _changed;
        private int _request;
        public double ExtentHeight { get; set; } = 2000;
        public double ScrollableHeight => Math.Max(0, ExtentHeight - ActualHeight);
        public double VerticalOffset { get; set; }
        public bool BringIntoViewOnFocusChange { get; set; } = true;
        public int Subscribers { get; private set; }
        public List<ScrollRequest> Requests { get; } = [];
        public Action<ScrollRequest>? OnScroll { get; set; }
        public bool NoOperation { get; set; }
        public bool Reject { get; set; }
        public event EventHandler<ScrollViewerViewChangedEventArgs> ViewChanged
        {
            add { _changed += value; Subscribers++; }
            remove { _changed -= value; Subscribers--; }
        }
        public bool ChangeView(double? x, double? y, float? zoom, bool disableAnimation)
        {
            var request = new ScrollRequest(++_request, x ?? 0, y ?? VerticalOffset, disableAnimation);
            Requests.Add(request);
            OnScroll?.Invoke(request);
            if (NoOperation) VerticalOffset = Math.Clamp(request.Y, 0, ScrollableHeight);
            return !NoOperation && !Reject;
        }
        public void Complete(int requestId)
        {
            if (Requests.LastOrDefault(request => request.CorrelationId == requestId) is { } request)
                VerticalOffset = Math.Clamp(request.Y, 0, ScrollableHeight);
            _changed?.Invoke(this, new(false));
        }
        public void RaiseViewChanged(double offset, bool intermediate)
        {
            VerticalOffset = offset;
            _changed?.Invoke(this, new(intermediate));
        }
    }

}

namespace Momoka.Diagnostics
{
    public static class Log
    {
        public static List<Exception> Warnings { get; } = [];
        public static void Warn(string _, string __, Exception error) => Warnings.Add(error);
    }
}

namespace Momoka.Shell.ViewModels
{
    public sealed class SettingRow;
    public sealed class SettingSection
    {
        public List<SettingRow> Rows { get; } = [];
    }
    public sealed record SettingsSearchResult(string Label, string Location, string CategoryKey,
        SettingSection? Section = null, SettingRow? Row = null);

    // The VM owns acceptance/category selection. Tests supply the acceptance outcome, not its algorithm.
    public sealed class SettingsViewModel
    {
        internal event Action<SettingRow>? EditedShortcutLeaving;
        public void RemoveShortcut(SettingRow row) => EditedShortcutLeaving?.Invoke(row);
        public Command ClearShortcutSearchCommand { get; } = new();
        public sealed class Command
        {
            public Action? Invoked { get; set; }
            public void Execute(object? parameter) => Invoked?.Invoke();
        }
        public string SelectedCategory { get; set; } = "old";
        public List<SettingsSearchResult> SettingsSearchResults { get; } = [];
        public bool Accept { get; set; } = true;
        public int SelectionCalls { get; private set; }
        public Action? Selected { get; set; }
        public bool SelectSettingsSearchResult(SettingsSearchResult result)
        {
            SelectionCalls++;
            if (!Accept) return false;
            SelectedCategory = result.CategoryKey;
            Selected?.Invoke();
            return true;
        }
    }
}

namespace Momoka.Shell.Views
{
    internal sealed class SettingsSearchMarker
    {
        internal Microsoft.UI.Xaml.FrameworkElement? Target { get; private set; }
        internal void Show(Microsoft.UI.Xaml.FrameworkElement target) => Target = target;
        internal void Stop() => Target = null;
    }

    public sealed partial class SettingsPage : IDisposable
    {
        private const string Category = "Settings";
        private readonly ActivityOwner _activity = new();
        private CancellationToken _activityToken;
        public ViewModels.SettingsViewModel ViewModel { get; } = new();
        public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new();
        public Microsoft.UI.Xaml.FrameworkElement SettingsContent { get; } = new();
        public Microsoft.UI.Xaml.FrameworkElement SettingsCardsContent { get; } = new() { ActualHeight = 2000 };
        public Microsoft.UI.Xaml.FrameworkElement SettingsSections { get; } = new();
        public Microsoft.UI.Xaml.Controls.ScrollViewer SettingsScroll { get; } = new() { ActualHeight = 400 };
        public Microsoft.UI.Xaml.Controls.AutoSuggestBox SettingsSearchBox { get; } = new();
        public Microsoft.UI.Xaml.Controls.AutoSuggestBox ShortcutSearchBox { get; } = new();
        public void ClearShortcutFilters() => OnClearShortcutFilters(this, new());
        public void LoadShortcutSearch() => OnShortcutSearchLoaded(ShortcutSearchBox, new());
        public void UnloadShortcutSearch() => OnShortcutSearchUnloaded(ShortcutSearchBox, new());
        public void RemovingShortcut(ViewModels.SettingRow row) => ViewModel.RemoveShortcut(row);
        public bool Pending => HasPendingSearchNavigation;
        public bool HasPendingOwner => _pendingSearchNavigation is not null;
        public void ReturnToSearch() => OnSettingsSearchFocus(SettingsSearchBox, new());
        public void NotifySearchText() => OnSettingsSearchChanged(SettingsSearchBox, new());
        public SettingsPage() => _activityToken = _activity.Begin();
        public void Release() => _activity.Cancel();
        public void Reenter() => _activityToken = _activity.Begin();
        public void Submit(Microsoft.UI.Xaml.Controls.AutoSuggestBox box, object? suggestion) =>
            OnSettingsSearchSubmitted(box, new() { ChosenSuggestion = suggestion });
        public bool InvokeFind()
        {
            var args = new Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs();
            CtrlF_Invoked(new(), args);
            return args.Handled;
        }
        public void Dispose() => _activity.Dispose();
    }

    // This is an external activity owner boundary, not a reproduction of search navigation logic.
    internal sealed class ActivityOwner : IDisposable
    {
        private CancellationTokenSource _current = new();
        public CancellationToken Begin()
        {
            _current.Cancel();
            _current.Dispose();
            _current = new();
            return _current.Token;
        }
        public bool IsCurrent(CancellationToken token) => !_current.IsCancellationRequested && _current.Token == token;
        public void Cancel() => _current.Cancel();
        public void Dispose() { _current.Cancel(); _current.Dispose(); }
    }
}
