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
        private readonly Layer LayerA = new();
        private readonly Layer LayerB = new();
        private readonly Layer LogoImage = new();
        private readonly Layer LogoRow = new();
        private readonly ShimmerBoundary PictureShimmer = new();
        private readonly TranslateTransform LogoShift = new();
        private readonly Dictionary<string, (Storyboard Board, Action Settle)> _motions = [];
        private readonly FrameworkElement TitleRow = new(), CaptionRow = new(), SynopsisRow = new(), Actions = new();
        private readonly TranslateTransform TitleShift = new(), CaptionShift = new(), SynopsisShift = new(), ActionsShift = new();
        private readonly FrameworkElement PrevButton = new() { Visibility = Visibility.Collapsed };
        private readonly FrameworkElement NextButton = new() { Visibility = Visibility.Collapsed };
        private readonly PreferenceBoundary _motion = new();
        private sealed class PreferenceBoundary
        {
            internal bool AnimationsEnabled => HomeMotion.AnimationsEnabled;
        }
        private bool _active = true;
        private readonly BannerViewportBoundary _bannerViewport = new();
        internal void SetVisible(bool visible) => _bannerViewport.IsVisible = visible;
        private bool _hover;
        private bool _focusWithin;
        private object? XamlRoot { get; set; } = new();
        internal int Running => _motions.Count;
        internal Storyboard? Board(string key) => _motions.TryGetValue(key, out var running) ? running.Board : null;
        internal void ChangeLevel() => OnAnimationPreferenceChanged();
        internal double LogoY => LogoShift.Y;
        internal bool Readable => Steps().All(step => step.Element.Opacity == 1 && step.Shift.X == 0 && step.Shift.Y == 0);
        internal bool ArrowsVisible => PrevButton.Visibility == Visibility.Visible && NextButton.Visibility == Visibility.Visible;
        internal void Arrows(bool hover, bool keyboard = false)
        {
            if (_slides.Count == 1) _slides.Add(new BannerSlide("next"));
            _hover = hover;
            _focusWithin = keyboard;
            SyncArrows();
        }
        private void CaptureImage(BitmapImage? image)
        {
            var previous = Board("image");
            Paint(image);
            if (Board("image") is not { } board || ReferenceEquals(board, previous)) return;
            ImageFades++;
            Span = board.Children[0].Duration.TimeSpan;
            _imageTracks = board.Children.Select(track =>
            {
                var target = (Layer)track.Target!;
                return (target, target.Opacity, track.To!.Value);
            }).ToArray();
        }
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
            CaptureImage(image);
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
        internal void RestoreImage() => CaptureImage(new BitmapImage());
        internal void SetLoadingPicture() => CaptureImage(null);
        internal void RestoreLogo()
        {
            _slides[0].Logo = new BitmapImage();
            PaintLogo(_slides[0]);
            if (Board("logo") is not null) LogoFades++;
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
