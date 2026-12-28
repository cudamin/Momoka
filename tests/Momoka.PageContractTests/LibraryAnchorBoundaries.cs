namespace Windows.Foundation
{
    public readonly record struct Point(double X, double Y);
}

namespace Microsoft.UI.Dispatching
{
    public enum DispatcherQueuePriority { Low }
    public sealed class DispatcherQueue
    {
        public static DispatcherQueue GetForCurrentThread() => Current;
        public static DispatcherQueue Current { get; } = new();
        public Queue<Action> Pending { get; } = new();
        public bool TryEnqueue(Action callback) { Pending.Enqueue(callback); return true; }
        public bool TryEnqueue(DispatcherQueuePriority _, Action callback) { Pending.Enqueue(callback); return true; }
        public void Drain()
        {
            var count = 0;
            while (Pending.TryDequeue(out var callback))
            {
                if (++count > 100) throw new InvalidOperationException("Anchor queue did not settle");
                callback();
            }
        }
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public sealed class BringIntoViewOptions
    {
        public bool AnimationDesired { get; set; }
        public double HorizontalAlignmentRatio { get; set; }
        public double VerticalAlignmentRatio { get; set; }
        public double VerticalOffset { get; set; }
    }
    public enum ScrollingAnimationMode { Disabled }
    public sealed class ScrollingScrollOptions
    {
        public ScrollingScrollOptions(ScrollingAnimationMode _) { }
    }
}

namespace Momoka.Shell.Views
{
    public sealed class LibraryRequest
    {
        public (string Identity, bool Keyboard)? OpenedCard { get; set; }
        public string? AnchorIdentityKey { get; set; }
        public int AnchorIndex { get; set; }
        public double AnchorY { get; set; }
    }
    public sealed class LibraryVmBoundary
    {
        private CancellationTokenSource _query = new();
        public List<CardItem> Cards { get; } = [];
        public bool WindowEligible => true;
        public bool HasPrevious { get; set; } = true;
        public int Previous { get; private set; }
        public int Next { get; private set; }
        public Task LoadPreviousAsync() { Previous++; return Task.CompletedTask; }
        public void LoadMore() => Next++;
        public bool HasSavedAnchor => Request.AnchorIdentityKey is not null;
        public int WindowStart { get; set; } = 1500;
        public int GridColumns => 4;
        public LibraryRequest Request { get; } = new();
        public CancellationToken QueryToken => _query.Token;
        public bool QueryCurrent(CancellationToken token) => token == _query.Token && !token.IsCancellationRequested;
        public void CaptureAnchor(int local, double y, int _)
        {
            Request.AnchorIdentityKey = Cards[local].Item.IdentityKey;
            Request.AnchorIndex = WindowStart + local;
            Request.AnchorY = y;
        }
        public void ChangeQuery() { _query.Cancel(); _query = new(); }
    }
    public sealed partial class LibraryPage
    {
        private bool _released;
        private bool _removingCard = false;
        public void ScrollChanged() => OnViewChanged(_scroll!, new object());
        private int _navigation = 1;
        private Microsoft.UI.Xaml.Controls.ScrollView? _scroll = new();
        private readonly LibraryRequest? _request;
        private double? _pendingScroll;
        private Momoka.Diagnostics.NavigationTimingRun? _timing;
        public LibraryVmBoundary ViewModel { get; } = new();
        public Microsoft.UI.Xaml.Controls.ItemsView CardWall { get; } = new();
        public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new();
        public int AlphaSyncs { get; private set; }
        public LibraryPage() { _request = ViewModel.Request; _released = false; _pendingScroll = null; _timing = null; }
        internal void LoadWall() => ConnectWallScroll();
        internal void UnloadWall() => DisconnectWallScroll();
        private void SyncAlphaFromScroll() => AlphaSyncs++;
        private static T? Find<T>(Microsoft.UI.Xaml.DependencyObject node) where T : Microsoft.UI.Xaml.FrameworkElement =>
            DescendantsOf(node).OfType<T>().FirstOrDefault();
        private static IEnumerable<Microsoft.UI.Xaml.DependencyObject> DescendantsOf(Microsoft.UI.Xaml.DependencyObject node)
        {
            yield return node;
            if (node is not Microsoft.UI.Xaml.FrameworkElement element) yield break;
            foreach (var child in element.Children)
                foreach (var descendant in DescendantsOf(child)) yield return descendant;
        }
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public sealed class ItemsRepeater : FrameworkElement
    {
        public Dictionary<int, ItemContainer> Items { get; } = [];
        public ItemContainer? TryGetElement(int index) => Items.GetValueOrDefault(index);
        public int GetElementIndex(ItemContainer row) => Items.First(pair => ReferenceEquals(pair.Value, row)).Key;
    }
}

namespace Microsoft.UI.Xaml.Input
{
    public static class FocusManager
    {
        public static object? Current { get; set; }
        public static object? GetFocusedElement(object root) => Current;
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public static class CompositionTarget
    {
        public static event EventHandler<object>? Rendering;
        public static int Listeners => Rendering?.GetInvocationList().Length ?? 0;
        public static void Render(int count = 1)
        {
            for (int frame = 0; frame < count; frame++) Rendering?.Invoke(null, new());
        }
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public sealed class Frame
    {
        public object? XamlRoot { get; set; } = new();
        public object? Content { get; set; }
        public event Action<object, Navigation.NavigationEventArgs>? Navigated;
        public event RoutedEventHandler? Unloaded;
        public void Navigate(object page)
        {
            Content = page;
            Navigated?.Invoke(this, new(null));
        }
        public void Unload() => Unloaded?.Invoke(this, new());
        public int Listeners => (Navigated?.GetInvocationList().Length ?? 0) + (Unloaded?.GetInvocationList().Length ?? 0);
    }
}

namespace Momoka.Shell.Presentation
{
    internal sealed record DetailRequest(Momoka.Emby.EmbyItem Item);
}

namespace Momoka.Shell.Views
{
    internal sealed class DetailPage
    {
        public object? NavigationRequest { get; set; }
        public bool IsLoaded { get; set; }
        public event Microsoft.UI.Xaml.RoutedEventHandler? Loaded;
        public int Listeners => Loaded?.GetInvocationList().Length ?? 0;
        public int FocusCount { get; private set; }
        public void Load()
        {
            IsLoaded = true;
            Loaded?.Invoke(this, new());
        }
        public void FocusFromCard()
        {
            FocusCount++;
            Microsoft.UI.Xaml.Input.FocusManager.Current = this;
        }
    }
}
