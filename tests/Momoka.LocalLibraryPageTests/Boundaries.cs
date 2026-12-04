using System.Collections.Generic;
using Momoka.Configuration;
using Momoka.LocalMedia;
using Momoka.Shell.ViewModels;

namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public record struct Thickness(double Right);
    public enum FocusState { Keyboard, Programmatic, Pointer, Unfocused }
    public sealed class SizeChangedEventArgs : EventArgs;
    public sealed class Style;
    public sealed class Application
    {
        public static Application Current { get; } = new();
        public Dictionary<string, object> Resources { get; } = new() { ["EgLibraryTabStyle"] = new Style() };
    }
    public delegate void RoutedEventHandler(object sender, RoutedEventArgs args);
    public class RoutedEventArgs : EventArgs;
    public sealed class DependencyProperty;
    public delegate void DependencyPropertyChangedCallback(DependencyObject sender, DependencyProperty property);
    public class DependencyObject
    {
        internal DependencyObject? Parent { get; set; }
        private readonly Dictionary<long, (DependencyProperty Property, DependencyPropertyChangedCallback Callback)> _callbacks = [];
        private long _callbackId;
        public long RegisterPropertyChangedCallback(DependencyProperty property, DependencyPropertyChangedCallback callback)
        {
            var id = ++_callbackId;
            _callbacks.Add(id, (property, callback));
            return id;
        }
        public void UnregisterPropertyChangedCallback(DependencyProperty property, long id) => _callbacks.Remove(id);
        protected void NotifyChanged(DependencyProperty property)
        {
            foreach (var item in _callbacks.Values.ToArray())
                if (ReferenceEquals(item.Property, property)) item.Callback(this, property);
        }
    }
    public class XamlRoot;
    public class UIElement : DependencyObject
    {
        public Visibility Visibility { get; set; }
        public double Opacity { get; set; }
        public bool IsHitTestVisible { get; set; }
    }
    public class FrameworkElement : UIElement
    {
        public static DependencyProperty TagProperty { get; } = new();
        private object? _tag;
        public object? Tag
        {
            get => _tag;
            set { if (ReferenceEquals(_tag, value)) return; _tag = value; NotifyChanged(TagProperty); }
        }
        public XamlRoot? XamlRoot { get; set; }
        public bool IsLoaded { get; set; } = true;
        public event RoutedEventHandler? Unloaded;
        internal void RaiseUnloaded() { IsLoaded = false; Unloaded?.Invoke(this, new()); }
        internal Dictionary<string, object> Names { get; } = [];
        public object? FindName(string name) => Names.GetValueOrDefault(name);
    }
}

namespace Microsoft.UI.Xaml.Input
{
    public static class FocusManager
    {
        internal static Dictionary<Xaml.XamlRoot, object?> Focused { get; } = [];
        public static object? GetFocusedElement(Xaml.XamlRoot root) => Focused.GetValueOrDefault(root);
    }
    public class ContextRequestedEventArgs : Xaml.RoutedEventArgs
    {
        public bool Handled { get; set; }
    }
    public class PointerRoutedEventArgs : Xaml.RoutedEventArgs;
    public class TappedRoutedEventArgs : Xaml.RoutedEventArgs
    {
        public bool Handled { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public enum InfoBarSeverity { Informational, Success, Warning, Error }
    public class Control : Xaml.FrameworkElement
    {
        public bool IsEnabled { get; set; } = true;
        internal int FocusCalls { get; private set; }
        public bool Focus(Xaml.FocusState state)
        {
            if (!IsLoaded || !IsEnabled || XamlRoot is not { } root) return false;
            for (Xaml.DependencyObject? node = this; node is Xaml.UIElement element; node = node.Parent)
                if (element.Visibility == Xaml.Visibility.Collapsed) return false;
            FocusCalls++;
            Xaml.Input.FocusManager.Focused[root] = this;
            return true;
        }
    }
    public sealed class ItemContainer : Control;
    public sealed class Button : Control;
    public sealed class RadioButton : Control;
    public sealed class CheckBox : Control
    {
        public bool? IsChecked { get; set; }
    }
    public sealed class ItemsView : Xaml.FrameworkElement
    {
        public double ActualWidth { get; set; }
        public Xaml.Thickness Padding { get; set; }
    }
    public sealed class UniformGridLayout
    {
        public int MaximumRowsOrColumns { get; set; }
        public double MinItemWidth { get; set; }
        public double MinItemHeight { get; set; }
    }
    public sealed class ItemsViewItemInvokedEventArgs
    {
        public object? InvokedItem { get; set; }
    }
    public sealed class MenuFlyout
    {
        internal static MenuFlyout? LastShown { get; private set; }
        public IList<object> Items { get; } = new List<object>();
        public event EventHandler<object>? Closed;
        internal bool IsOpen { get; private set; }
        public void ShowAt(Xaml.FrameworkElement target) { LastShown = this; IsOpen = true; }
        public void Hide() { if (IsOpen) { IsOpen = false; Closed?.Invoke(this, EventArgs.Empty); } }
    }
    public class MenuFlyoutItem : Xaml.FrameworkElement
    {
        public string Text { get; set; } = "";
        public object? Icon { get; set; }
        public event Xaml.RoutedEventHandler? Click;
        internal void RaiseClick() => Click?.Invoke(this, new Xaml.RoutedEventArgs());
    }
    public sealed class RadioMenuFlyoutItem : MenuFlyoutItem
    {
        public string GroupName { get; set; } = "";
        public bool IsChecked { get; set; }
    }
    public sealed class MenuFlyoutSeparator : Xaml.FrameworkElement;
    public sealed class FontIcon : Xaml.FrameworkElement
    {
        public string Glyph { get; set; } = "";
    }
    public class Page : Xaml.FrameworkElement
    {
        public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new();
        protected virtual void OnNavigatedTo(Xaml.Navigation.NavigationEventArgs args) { }
        protected virtual void OnNavigatedFrom(Xaml.Navigation.NavigationEventArgs args) { }
    }
}

namespace Microsoft.UI.Xaml.Controls.Primitives
{
    public sealed class ToggleButton : Controls.Control
    {
        private bool? _isChecked;
        public object? Content { get; set; }
        public Xaml.Style? Style { get; set; }
        public bool? IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                if (value == true) Checked?.Invoke(this, new());
                else Unchecked?.Invoke(this, new());
            }
        }
        public event Xaml.RoutedEventHandler? Checked;
        public event Xaml.RoutedEventHandler? Unchecked;
    }
}

namespace Microsoft.UI.Xaml.Automation
{
    public static class AutomationProperties
    {
        public static void SetName(Xaml.DependencyObject sender, string name) { }
        public static void SetAutomationId(Xaml.DependencyObject sender, string id) { }
    }
}

namespace Microsoft.UI.Xaml.Navigation
{
    public sealed class NavigationEventArgs(object? parameter = null) : EventArgs
    {
        public object? Parameter { get; } = parameter;
    }
}

namespace Microsoft.UI.Dispatching
{
    public sealed class DispatcherQueue
    {
        public bool TryEnqueue(Action action) { action(); return true; }
    }
}

namespace Momoka.Shell.Views
{
    public sealed class WrapRow : Microsoft.UI.Xaml.FrameworkElement
    {
        public List<Microsoft.UI.Xaml.UIElement> Children { get; } = [];
    }

    internal static class ConfirmDialog
    {
        internal static Momoka.Shell.ViewModels.ConfirmRequest? Handler { get; set; }
        internal static Momoka.Shell.ViewModels.ConfirmRequest ForLibrary(Microsoft.UI.Xaml.FrameworkElement owner) =>
            (title, message, primary) => Handler?.Invoke(title, message, primary) ?? Task.FromResult(false);
    }

    public sealed partial class LocalLibraryPage
    {
        internal WrapRow LocalLibraryTabs { get; } = new();
        internal Microsoft.UI.Xaml.Controls.RadioButton LocalLibraryThumbnailImage { get; } = new();
        internal Microsoft.UI.Xaml.Controls.ItemsView LocalLibraryGroups { get; } = new();
        internal Microsoft.UI.Xaml.Controls.UniformGridLayout LocalLibraryGrid { get; } = new();
        private void InitializeComponent() { }
        internal void InvokeRetry() => OnRetryIncomplete(new Microsoft.UI.Xaml.Controls.Button(), new());
        internal void InvokeMore(LocalLibraryGroup group) => OnGroupMore(new Microsoft.UI.Xaml.FrameworkElement { Tag = group }, new());
        internal void InvokeMore(Microsoft.UI.Xaml.FrameworkElement anchor) => OnGroupMore(anchor, new());
        internal void InvokeGroupLoaded(Microsoft.UI.Xaml.FrameworkElement surface) => OnGroupLoaded(surface, new());
        internal void InvokeGroupUnloaded(Microsoft.UI.Xaml.FrameworkElement surface) => OnGroupUnloaded(surface, new());
        internal void InvokeGroupFocus(Microsoft.UI.Xaml.FrameworkElement surface) => OnGroupGotFocus(surface, new());
        internal void InvokeGroupLostFocus(Microsoft.UI.Xaml.FrameworkElement surface) => OnGroupLostFocus(surface, new());
        internal void InvokeGroupPointerEntered(Microsoft.UI.Xaml.FrameworkElement surface) => OnGroupPointerEntered(surface, new());
        internal void InvokeGroupPointerExited(Microsoft.UI.Xaml.FrameworkElement surface) => OnGroupPointerExited(surface, new());
        internal bool InvokeGroupContext(LocalLibraryGroup group)
        {
            var args = new Microsoft.UI.Xaml.Input.ContextRequestedEventArgs();
            OnGroupContextRequested(new Microsoft.UI.Xaml.FrameworkElement { Tag = group }, args);
            return args.Handled;
        }
    }
}

namespace Microsoft.UI.Xaml.Media.Imaging
{
    public sealed class BitmapImage;
}

namespace Microsoft.UI.Xaml.Media
{
    public static class VisualTreeHelper
    {
        public static Xaml.DependencyObject? GetParent(Xaml.DependencyObject target) => target.Parent;
    }
}

namespace Momoka.Shell.Media
{
    internal static class PosterLoader
    {
        internal static TaskCompletionSource<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?>? Pending { get; set; }
        public static Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> DecodeAsync(byte[] bytes, int logicalWidth)
            => Pending?.Task ?? Task.FromResult<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?>(null);
    }
}

namespace Momoka.Shell.Platform
{
    internal interface ISystemLauncher
    {
        void OpenFolder(string path);
        void OpenUrl(string url);
    }
}

namespace Momoka.Shell.Services
{
    internal sealed class LocalLibraryCoordinator
    {
        internal List<LocalMediaLibrarySettings> Configurations { get; } = [];
        internal List<LocalMediaLibraryEntry> Entries { get; } = [];
        public IReadOnlyList<LocalMediaLibrarySettings> Libraries => Configurations;
        public IReadOnlyList<LocalMediaLibraryEntry> EntriesFor(string id) => Entries.Where(entry => entry.LibraryId == id).ToArray();
        public event EventHandler? Changed;
        public string StatusFor(string id) => "后台监控已开启";
        internal Func<string, Task>? Refresh { get; set; }
        internal Func<string, Task>? RetryIncomplete { get; set; }
        internal Func<string, string?, string?, CancellationToken, Task<int>>? RetryEntryMetadata { get; set; }
        internal Func<string, string, bool?, bool?, string?, bool>? SetUserState { get; set; }
        internal Func<string, IReadOnlyList<LocalMediaLibraryEntry>, bool, LocalMediaRemovalScope, LocalMediaRemovalRequest>? PrepareRemovalHandler { get; set; }
        internal Func<LocalMediaRemovalRequest, CancellationToken, Task<LocalMediaRemovalResult>>? RemoveHandler { get; set; }
        internal Func<LocalMediaRemovalRequest, CancellationToken, Task<LocalMediaFileDeletionResult>>? DeleteHandler { get; set; }
        public Task RefreshAsync(string id) => Refresh?.Invoke(id) ?? Task.CompletedTask;
        public Task RetryIncompleteAsync(string id) => RetryIncomplete?.Invoke(id) ?? Task.CompletedTask;
        internal Task<int> RetryIncompleteAsync(string id, string? groupKey, string? entryId, CancellationToken cancellationToken) =>
            RetryEntryMetadata?.Invoke(id, groupKey, entryId, cancellationToken) ?? Task.FromResult(0);
        public bool SetLocalUserState(string libraryId, string groupKey, bool? watched, bool? favorite, string? episodeEntryId = null) =>
            SetUserState?.Invoke(libraryId, groupKey, watched, favorite, episodeEntryId) ?? true;
        public LocalMediaRemovalRequest PrepareRemoval(string libraryId, IReadOnlyList<LocalMediaLibraryEntry> entries,
            bool deleteSourceFiles = false, LocalMediaRemovalScope scope = LocalMediaRemovalScope.Work) =>
            PrepareRemovalHandler?.Invoke(libraryId, entries, deleteSourceFiles, scope)
                ?? throw new InvalidOperationException("测试边界未接入删除服务");
        public Task<LocalMediaRemovalResult> RemoveAsync(LocalMediaRemovalRequest request, CancellationToken cancellationToken = default) =>
            RemoveHandler?.Invoke(request, cancellationToken)
                ?? throw new InvalidOperationException("测试边界未接入删除服务");
        public Task<LocalMediaFileDeletionResult> DeleteSourceFilesAsync(LocalMediaRemovalRequest request, CancellationToken cancellationToken = default) =>
            DeleteHandler?.Invoke(request, cancellationToken)
                ?? throw new InvalidOperationException("测试边界未接入文件删除服务");
        internal void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
        internal int Subscribers => Changed?.GetInvocationList().Length ?? 0;
    }
}
