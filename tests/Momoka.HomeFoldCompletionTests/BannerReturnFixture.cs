using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Momoka.Shell.Views
{
    internal sealed partial class BannerReturnFixture
    {
        private readonly List<BannerSlide> _slides = [new("return")];
        private int _index;
        private bool _second;
        private bool _everLoaded;
        private bool _restoringEntry;
        private bool _paintingEntry;
        private readonly Layer LayerA = new();
        private readonly Layer LayerB = new();
        private readonly Layer LogoImage = new();
        private readonly Layer LogoRow = new();
        private readonly ShimmerBoundary PictureShimmer = new();
        private readonly TranslateTransform LogoShift = new();
        private static readonly TimeSpan CrossFade = TimeSpan.FromMilliseconds(520);
        private static readonly TimeSpan PageFade = TimeSpan.FromMilliseconds(360);
        private static readonly TimeSpan Lift = TimeSpan.FromMilliseconds(440);
        private const double TextDrop = 16;
        private int _direction;
        private Action? _settle;
        private (Layer Target, double From, double To)[] _imageTracks = [];
        internal double Bottom => LayerA.Opacity;
        internal double Top => LayerB.Opacity;
        internal double Coverage => Visible(LayerB) + (1 - Visible(LayerB)) * Visible(LayerA);
        private static double Visible(Layer layer) => layer.ImageSource is null ? 0 : layer.Opacity;
        internal void Sample(double progress)
        {
            foreach (var (target, from, to) in _imageTracks) target.Opacity = from + (to - from) * progress;
        }
        internal double Contribution(BitmapImage picture) =>
            ReferenceEquals(LayerB.ImageSource, picture) ? Top : ReferenceEquals(LayerA.ImageSource, picture) ? Bottom * (1 - Visible(LayerB)) : 0;
        internal object? Front => FrontPicture;
        internal TimeSpan Span { get; private set; }
        internal void Turn(BitmapImage? image, int direction, double top)
        {
            _direction = direction;
            LayerB.Opacity = top;
            Paint(image);
        }
        internal void Finish() => StopMotion("image");
        internal int Rises { get; private set; }
        internal int ImageFades { get; private set; }
        internal int LogoFades { get; private set; }
        internal Action? DuringShow { get; set; }
        internal double PictureOpacity => FrontLayer.Opacity;
        internal double LogoOpacity => LogoRow.Opacity;
        internal bool ShimmerActive => PictureShimmer.IsActive;
        internal int ShimmerStops => PictureShimmer.Stops;
        private Layer FrontLayer => _second ? LayerB : LayerA;
        private object? FrontPicture => Brush(FrontLayer).ImageSource;
        internal void Loaded() => PaintVisit();
        internal void RestoreImage() => Paint(new BitmapImage());
        internal void SetLoadingPicture() => Paint(null);
        internal void RestoreLogo()
        {
            _slides[0].Logo = new BitmapImage();
            PaintLogo(_slides[0]);
        }
        internal void Advance()
        {
            _restoringEntry = false;
            Show(0);
        }
        private void Show(int index, bool animate = true)
        {
            _index = index;
            if (animate) Rises++;
            DuringShow?.Invoke();
        }
        private void PaintBackdropShade() { }
        private void StopMotion(string channel)
        {
            if (channel != "image") return;
            _settle?.Invoke();
            _settle = null;
        }
        private void Play(Storyboard board, Action settle, string channel)
        {
            if (channel == "image")
            {
                ImageFades++;
                _settle = settle;
                Span = board.Children[0].Duration.TimeSpan;
                _imageTracks = board.Children.Select(track =>
                {
                    var target = (Layer)track.Target!;
                    return (target, target.Opacity, track.To!.Value);
                }).ToArray();
            }
            if (channel == "logo") LogoFades++;
        }
        private static DoubleAnimation FadeTo(DependencyObject target, double to, TimeSpan span, TimeSpan delay) =>
            new() { Duration = new Duration(span), Target = target, To = to };
        private static DoubleAnimation SlideTo(TranslateTransform target, double to, TimeSpan span, TimeSpan delay) => new();
        private static Layer Brush(Layer layer) => layer;
        private sealed class Layer : FrameworkElement
        {
            internal object? ImageSource { get; set; }
            internal object? Source { get; set; }
        }
    }
}

namespace Microsoft.UI.Xaml.Media.Imaging
{
    public sealed class BitmapImage;
}
