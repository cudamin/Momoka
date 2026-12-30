using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Momoka.Shell.ViewModels;

namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public sealed class SizeChangedEventArgs : EventArgs { public (double Width, double Height) NewSize { get; set; } }
    public readonly record struct Thickness(double Left, double Top, double Right, double Bottom);
    public class FrameworkElement
    {
        public Visibility Visibility { get; set; }
        public Thickness Margin { get; set; }
        internal int Row { get; set; }
        internal int Column { get; set; }
        internal int ColumnSpan { get; set; } = 1;
        public void UpdateLayout() { }
        public object? Tag { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double ActualWidth { get; set; }
        public double ActualHeight { get; set; }
        public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new();
        public void StartBringIntoView() { }
        public void StartBringIntoView(BringIntoViewOptions options) { }
    }
    public sealed class BringIntoViewOptions
    {
        public bool AnimationDesired { get; set; }
        public double VerticalAlignmentRatio { get; set; }
        public double VerticalOffset { get; set; }
    }
    public sealed class Application { public static Application? Current => null; public Dictionary<string, object> Resources { get; } = []; }
}
namespace Microsoft.UI.Dispatching
{
    public sealed class DispatcherQueue
    {
        public bool TryEnqueue(Action callback) { callback(); return true; }
    }
}
namespace Microsoft.UI.Xaml.Media { public class Brush; }
namespace Microsoft.UI.Xaml.Media.Imaging { public class BitmapImage; }
namespace Microsoft.UI.Xaml.Controls
{
    public enum InfoBarSeverity { Informational, Success, Warning, Error }
    public class UserControl : Microsoft.UI.Xaml.FrameworkElement;
    public class StackPanel : FrameworkElement;
    public class Grid : FrameworkElement
    {
        public List<FrameworkElement> Children { get; } = [];
        public double RowSpacing { get; set; }
        public static int GetRow(FrameworkElement element) => element.Row;
        public static void SetRow(FrameworkElement element, int value) => element.Row = value;
        public static void SetColumn(FrameworkElement element, int value) => element.Column = value;
        public static void SetColumnSpan(FrameworkElement element, int value) => element.ColumnSpan = value;
    }
    public class Border : Microsoft.UI.Xaml.FrameworkElement;
    public class ComboBox : Microsoft.UI.Xaml.FrameworkElement { public int SelectedIndex { get; set; } }
    public class SelectionChangedEventArgs : EventArgs;
    public class ItemsRepeater { public object? ItemsSource { get; set; } public object GetOrCreateElement(int index) => new Microsoft.UI.Xaml.FrameworkElement(); }
    public class ItemsRepeaterElementPreparedEventArgs : EventArgs { public int Index { get; set; } }
}
namespace Momoka.Shell.Media
{
    internal static class PosterLoader
    {
        internal static Func<byte[], double, Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage>>? DecodeEndpoint { get; set; }
        internal static Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage> DecodeAsync(byte[] bytes, double width) =>
            DecodeEndpoint?.Invoke(bytes, width) ?? throw new InvalidOperationException("No image decoding in fixture");
    }
}
namespace Momoka.Shell.ViewModels
{
    // The media metadata owner is inert: the actual subscription VM and actual view own all tested control flow.
    public sealed partial class MoviePilotMediaViewModel : ObservableObject
    {
        public ObservableCollection<MoviePilotMediaSeasonRow> Seasons { get; } = [];
        public string GroupId { get; set; } = "";
        private Momoka.MoviePilot.MoviePilotMedia? _media;
        private Momoka.MoviePilot.MoviePilotService? _service;
        private readonly CancellationTokenSource _groupLoad = new();
        internal bool OldGroupCancelled => _groupLoad.IsCancellationRequested;
        internal bool Live { get; set; } = true;
        internal int Reloads { get; private set; }
        // Terminal property values only: the extracted event handler owns notification/source checks.
        public Microsoft.UI.Xaml.Visibility AniBtVisibility { get; } = Microsoft.UI.Xaml.Visibility.Collapsed;
        public bool CanSearchAniBt { get; }
        internal void Seed(Momoka.MoviePilot.MoviePilotSubscription subscription, Momoka.MoviePilot.MoviePilotService service)
        { _media = subscription.Media; GroupId = subscription.EpisodeGroup; _service = service; }
        internal void AvailabilityNotice(object sender) => OnAniBtAvailabilityChanged(sender, EventArgs.Empty);
        public Task ReloadAsync() { Reloads++; return Task.CompletedTask; }
    }
}
namespace Momoka.Shell.Views
{
    // 动画偏好边界：只给出读数，季视图「文件统计」滚入视野时据此决定要不要平滑滚动。
    internal static class HomeMotion { internal static bool AnimationsEnabled { get; set; } = true; }
    public sealed class InertBindings { public void Update() { } }
    public sealed partial class MoviePilotMediaSeasonsView
    {
        private InertBindings Bindings { get; } = new();
        private Microsoft.UI.Xaml.Controls.ItemsRepeater MediaSeasonList { get; } = new();
        private void InitializeComponent() { }
        internal void ResizeFileRow(Microsoft.UI.Xaml.Controls.Grid grid, double width)
        {
            grid.ActualWidth = width;
            OnFilesEpisodeSizeChanged(grid, new Microsoft.UI.Xaml.SizeChangedEventArgs { NewSize = (width, 0) });
        }
    }
}
