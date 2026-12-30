namespace Microsoft.UI.Xaml.Media
{
    public sealed class ImageBrush : Microsoft.UI.Xaml.DependencyObject
    {
        public static Microsoft.UI.Xaml.DependencyProperty ImageSourceProperty { get; } = new();
        private readonly Dictionary<long, Action<Microsoft.UI.Xaml.DependencyObject, Microsoft.UI.Xaml.DependencyProperty>> _observers = [];
        private long _token;
        public int Observers => _observers.Count;
        public Microsoft.UI.Xaml.Media.Imaging.BitmapSource? ImageSource
        {
            get;
            set
            {
                if (ReferenceEquals(field, value)) return;
                field = value;
                foreach (var observer in _observers.Values.ToArray()) observer(this, ImageSourceProperty);
            }
        }
        public long RegisterPropertyChangedCallback(Microsoft.UI.Xaml.DependencyProperty property,
            Action<Microsoft.UI.Xaml.DependencyObject, Microsoft.UI.Xaml.DependencyProperty> callback)
        {
            _observers.Add(++_token, callback);
            return _token;
        }
        public void UnregisterPropertyChangedCallback(Microsoft.UI.Xaml.DependencyProperty property, long token) => _observers.Remove(token);
    }
}

namespace Momoka.MoviePilot
{
    public sealed record MoviePilotMedia
    {
        public string ConnectionStamp { get; init; } = "fixture";
        public string? MediaSource { get; init; } = "themoviedb";
        public string? MediaId { get; init; } = "42";
        public string? Type { get; init; } = "电影";
        public int? Season { get; init; }
        public string? PosterUrl { get; init; } = "https://fixture.invalid/poster";
    }
    public sealed record MoviePilotSubscription(MoviePilotMedia Media);
    public sealed class MoviePilotService
    {
        public string CurrentStamp { get; set; } = "fixture";
        public bool IsCurrentConnection(string stamp) => stamp.Length > 0 && stamp == CurrentStamp;
    }
}

namespace Momoka.Shell.Views
{
    internal static class ArtworkArrival
    {
        internal static List<Microsoft.UI.Xaml.FrameworkElement> Stopped { get; } = [];
        internal static void Stop(Microsoft.UI.Xaml.FrameworkElement element)
        {
            Stopped.Add(element);
            element.Opacity = 1;
        }
    }

    internal sealed record MoviePilotSubscriptionRequest(Momoka.MoviePilot.MoviePilotService Service,
        Momoka.MoviePilot.MoviePilotSubscription? Subscription = null, Momoka.MoviePilot.MoviePilotMedia? Media = null);

    public sealed class MoviePilotSubscriptionPage : Microsoft.UI.Xaml.Controls.Page
    {
        internal MoviePilotSubscriptionRequest? Request { get; set; }
        internal Microsoft.UI.Xaml.Controls.Border ConnectedPosterSurface { get; } = new();
        internal Microsoft.UI.Xaml.Media.Imaging.BitmapImage? Poster { get; set; }
        internal bool ArrivalSuppressed { get; private set; }
        internal Action? DuringLayout { get; set; }
        internal void SeedConnectedPoster(MoviePilotSubscriptionRequest request, Microsoft.UI.Xaml.Media.Imaging.BitmapImage picture)
        {
            ArrivalSuppressed = true;
            Poster ??= picture;
        }
        internal void ForceConnectedPosterLayout() => DuringLayout?.Invoke();
        internal bool IsConnectedPosterCurrent(MoviePilotSubscriptionRequest request, Momoka.MoviePilot.MoviePilotMedia media) =>
            ReferenceEquals(Request, request) && request.Service.IsCurrentConnection(media.ConnectionStamp) && Poster is not null;
    }
}
