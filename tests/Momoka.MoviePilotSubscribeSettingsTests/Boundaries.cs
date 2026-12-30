// Presentation and bitmap decode boundaries only. Actual Core service/client, complete VMs,
// Toolkit generators and dialog code execute; no real window, credentials IO or socket exists.
namespace Microsoft.UI.Dispatching
{
    public sealed class DispatcherQueue
    {
        public bool TryEnqueue(Action action) { action(); return true; }
    }
}

namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public enum ElementTheme { Default, Light, Dark }
    public readonly record struct Thickness(double Left, double Top, double Right, double Bottom)
    {
        public Thickness(double uniform) : this(uniform, uniform, uniform, uniform) { }
    }
    public sealed class XamlRoot;
    public sealed class ResourceDictionary : System.Collections.Generic.Dictionary<object, object>;
    public sealed class Application
    {
        public static Application? Current { get; set; }
        public ResourceDictionary Resources { get; } = new();
    }
    public class RoutedEventArgs : EventArgs;
    public sealed class ExceptionRoutedEventArgs : RoutedEventArgs;
    public delegate void RoutedEventHandler(object sender, RoutedEventArgs args);
    public delegate void ExceptionRoutedEventHandler(object sender, ExceptionRoutedEventArgs args);
    public class FrameworkElement
    {
        public object? Tag { get; set; }
        public XamlRoot? XamlRoot { get; set; } = new();
        public ElementTheme ActualTheme { get; set; }
        public ElementTheme RequestedTheme { get; set; }
        public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new();
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public class Brush;
}

namespace Microsoft.UI.Xaml.Media.Imaging
{
    public sealed class BitmapImage
    {
        public BitmapImage() { }
        public BitmapImage(Uri uri) { UriSource = uri; }
        private Uri? _uriSource;
        internal static Action<BitmapImage>? SourceAssigned { get; set; }
        public event Microsoft.UI.Xaml.RoutedEventHandler? ImageOpened;
        public event Microsoft.UI.Xaml.ExceptionRoutedEventHandler? ImageFailed;
        public Uri? Uri => UriSource;
        public Uri? UriSource
        {
            get => _uriSource;
            set
            {
                _uriSource = value;
                if (value is not null) SourceAssigned?.Invoke(this);
            }
        }
        public int DecodePixelWidth { get; set; }
        public int PixelWidth { get; set; }
        public int PixelHeight { get; set; }
        internal int OpenedListeners => ImageOpened?.GetInvocationList().Length ?? 0;
        internal int FailedListeners => ImageFailed?.GetInvocationList().Length ?? 0;
        internal void Complete() => CaptureOpened()();
        internal void Fail() => CaptureFailed()();
        internal Action CaptureOpened()
        {
            var callback = ImageOpened;
            return () =>
            {
                PixelWidth = DecodePixelWidth;
                PixelHeight = DecodePixelWidth * 3 / 2;
                callback?.Invoke(this, new());
            };
        }
        internal Action CaptureFailed()
        {
            var callback = ImageFailed;
            return () => callback?.Invoke(this, new());
        }
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public enum TextTrimming { None, CharacterEllipsis }
    public enum InfoBarSeverity { Informational, Success, Warning, Error }
    public enum ContentDialogResult { None, Primary, Secondary }
    public class ContentDialog : Microsoft.UI.Xaml.FrameworkElement
    {
        public static Func<ContentDialog, Task<ContentDialogResult>>? ShowEndpoint { get; set; }
        public static int Created { get; private set; }
        public static void Reset() { ShowEndpoint = null; Created = 0; }
        public ContentDialog() { Created++; }
        public bool Hidden { get; private set; }
        public Task<ContentDialogResult> ShowAsync() => ShowEndpoint?.Invoke(this) ?? Task.FromResult(ContentDialogResult.None);
        public void Hide() { Hidden = true; }
    }
    public sealed class ContentDialogButtonClickEventArgs : EventArgs
    {
        public bool Cancel { get; set; }
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Deferral GetDeferral() => new(() => Completion.TrySetResult());
    }
    public sealed class Deferral(Action complete) { public void Complete() => complete(); }
}

namespace Momoka.Shell.Media
{
    // Picker contracts do not decode backdrop pixels; fail closed if that boundary is reached.
    internal static class HeroPictureLoader
    {
        public sealed record HeroPixels(byte[] Pixels, int Width, int Height);
        internal static Func<byte[], int, CancellationToken, Task<HeroPixels?>>? DecodeEndpoint { get; set; }
        public static Task<HeroPixels?> DecodePixelsAsync(byte[] bytes, int maxWidth, CancellationToken token) =>
            DecodeEndpoint?.Invoke(bytes, maxWidth, token)
            ?? throw new InvalidOperationException("Subscription picker fixture must not decode backdrop pixels");
    }

    internal static class PosterLoader
    {
        internal static Action<int>? Decoding { get; set; }
        internal static Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> DecodeAsync(byte[] bytes, int width)
        {
            Decoding?.Invoke(width);
            return Task.FromResult<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?>(bytes.Length == 0 ? null : new() { DecodePixelWidth = width });
        }
    }
}

namespace Momoka.Shell.ViewModels
{
    // The media VM stores this existing detail-page host type but picker mode never uses it.
    public sealed class MoviePilotSubscriptionsViewModel { public string FileRemainder { get; set; } = ""; }
    public sealed class MoviePilotSubscriptionEpisodeRow;
}

namespace Momoka.Shell.Views
{
    public sealed partial class MoviePilotSeasonPicker
    {
        private void InitializeComponent() { }
    }
}
