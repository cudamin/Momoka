using Microsoft.UI.Xaml.Media.Imaging;
using System.ComponentModel;
using Momoka.Emby;
using Momoka.Shell.Views;

namespace Momoka.Shell.ViewModels
{
    // The complete LoadArtworkAsync/Fresh methods are generated from the current production file.
    // Only UI/decode/cache endpoints and the surrounding page lifetime are inert here.
    internal sealed partial class DetailArtworkFixture : CancelBoundary
    {
        private const string Category = "fixture";
        private const int PlateDecodeWidth = 240;
        private const int HeroDecodeWidth = 1920;
        private const int CornerDecodeWidth = 400;
        private const int FooterDecodeWidth = 760;
        private const int StillDecodeWidth = 260;
        private DetailHeroCache? _heroCache = null;
        private readonly FakeScope _scope = new();
        private readonly FakeImages _images;
        private CancellationTokenSource? _art;
        private EmbyItem? _detail;
        internal HeroPictureLoader.HeroPixels? BackdropPixels { get; private set; }
        public DetailArtworkFixture() => _images = new(this);
        private bool _active = true;
        private bool _actionsReady;
        private FakeSubjectCard? _subjectStateCard = null;
        private CancellationTokenSource? _versionLoad = null;
        private int _lifetime;
        private FakeShelf? EpisodeShelf => null;
        private bool Attached => _active;
        public int DecodeRequests { get; private set; }
        public int ShowRequests { get; private set; }
        public bool HoldDecode { get; set; }
        public TaskCompletionSource<BitmapImage?> DecodeRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public BitmapImage? PlateImage { get; private set; }
        public BitmapImage? HeroImage { get; private set; }
        public BitmapImage? FooterImage { get; private set; }
        public BitmapSource? StillImage { get; private set; }
        private (int Width, int Height)? _stillPixels;
        public (int Width, int Height)? RefittedPixels { get; private set; }
        public EmbyItem? CurrentItem => _detail;
        private void FitStill() => RefittedPixels = _stillPixels;
        public bool StillPending { get; private set; }
        public BitmapImage? CornerImage { get; private set; }
        public ArtworkRef? FooterPick { get; private set; }
        public string Title => _detail?.Name ?? "";
        internal bool ActionsReady => _actionsReady;
        public void Reactivate() => _active = true;
        public Task Start(EmbyItem item)
        {
            _detail = item;
            // Start 表示新图批次，执行 Apply 重读整批图片时的封面重置。
            ResetStillUnlessConnected(item);
            _art = new();
            return LoadArtworkAsync(item, _art);
        }
        public void DetachWithoutCancellingTransport() => _active = false;
        public void ReplaceOwner() => _art = new();
        private void BusyChanged() { }
        private void AnnounceAffordances() { }
        // Trailer loading is never initialized by this image fixture; the complete production Cancel
        // still calls its terminal reset dependency, without inventing a second trailer lifecycle.
        public int TrailerResets { get; private set; }
        private void ResetTrailers() => TrailerResets++;
        private void DetachBangumiRating() { }
        private void ResetExtras() { }
        private void OnSubjectStateChanged(object? sender, PropertyChangedEventArgs args) { }
        private Task<EmbyItem?> LoadShowAsync(EmbyItem item, CancellationTokenSource art)
        {
            ShowRequests++;
            return Task.FromResult<EmbyItem?>(item);
        }
        public int StillDecodeRequests { get; private set; }
        private Task<BitmapImage?> DecodeFirstAsync(EmbyItem item, IReadOnlyList<string> types, int width, CancellationToken token)
        {
            if (width == StillDecodeWidth) StillDecodeRequests++;
            return Decode(token);
        }
        private Task<BitmapImage?> DecodeFirstAsync(IReadOnlyList<ArtworkRef> refs, int width, CancellationToken token)
            => refs.Count == 0 ? Task.FromResult<BitmapImage?>(null) : Decode(token);
        /// <summary>封面取色那一趟（2026-11-17）：只验归属与交付，像素内容不进这一套。</summary>
        private Task<HeroPictureLoader.HeroPixels?> DecodeFirstPixelsAsync(EmbyItem item, IReadOnlyList<string> types,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            StillColorRequests++;
            return Task.FromResult<HeroPictureLoader.HeroPixels?>(new HeroPictureLoader.HeroPixels());
        }
        private void RememberStillColor(HeroPictureLoader.HeroPixels pixels) => StillColorPixels = pixels;
        public int StillColorRequests { get; private set; }
        public HeroPictureLoader.HeroPixels? StillColorPixels { get; private set; }
        private Task<BitmapImage?> Decode(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            DecodeRequests++;
            // Deliberately permit a late result after cancellation to exercise publication ownership.
            return HoldDecode ? DecodeRelease.Task : Task.FromResult<BitmapImage?>(new());
        }
        private void ShowCorner(BitmapImage picture) => CornerImage = picture;
        public TaskCompletionSource<BitmapImage?>? DeferredHero { get; set; }
        public List<int> HeroRadii { get; } = [];
        public CancellationToken HeroToken { get; private set; }
        internal Task<BitmapImage?> RenderAsync(int radius, CancellationToken token)
        {
            HeroRadii.Add(radius);
            HeroToken = token;
            // 故意让合成层在离页后仍可返回，验证生产代码在 await 后重新核对归属。
            return DeferredHero?.Task ?? Task.FromResult<BitmapImage?>(new());
        }
    }
    /// <summary>详情页抢排只读这两个数；真正的视图模型由生产工程编译。</summary>
    internal sealed class DetailViewModel
    {
        public double PageWidth { get; set; }

        public double WindowWidth { get; set; }
    }

    internal class CancelBoundary { public virtual void Cancel() { } }
    internal sealed class FakeShelf { public void Clear() { } }
    internal sealed class FakeSubjectCard
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Change() => PropertyChanged?.Invoke(this, new("fixture"));
    }
    internal sealed class FakeScope { public void ThrowIfNotAvailable() { } }
    internal sealed class FakeImages(DetailArtworkFixture owner)
    {
        public async Task<HeroPictureLoader.HeroPixels?> GetDecodedAsync(FakeScope scope, string itemId, string type, string? tag, int width,
            Func<byte[], Task<HeroPictureLoader.HeroPixels?>> decode, CancellationToken token)
        {
            var result = await decode([]);
            if (result is not null) result.Owner = owner;
            return result;
        }
    }
    internal sealed class DetailHeroCache
    {
        public sealed class Ticket;
        public int Generation => 0;
        public Ticket? Begin(FakeScope scope, ArtworkRef picture, int width, int? generation) => null;
        public bool TryGetPixels(Ticket ticket, out HeroPictureLoader.HeroPixels? pixels) { pixels = null; return false; }
        public void RememberPixels(Ticket ticket, HeroPictureLoader.HeroPixels pixels) { }
        public bool TryGetPicture(Ticket ticket, HeroPictureLoader.HeroPixels pixels, int radius, out BitmapImage picture)
        {
            picture = null!;
            return false;
        }
        public void RememberPicture(Ticket ticket, HeroPictureLoader.HeroPixels pixels, int radius, BitmapImage picture) { }
    }
    internal static class HeroPictureLoader
    {
        public sealed class HeroPixels
        {
            public int Width => 1920;
            public int Height => 1080;
            public DetailArtworkFixture? Owner { get; set; }
        }
        public static Task<BitmapImage?> RenderAsync(HeroPixels pixels, int radius, CancellationToken token, object? timing) =>
            pixels.Owner!.RenderAsync(radius, token);
        public static Task<HeroPixels?> DecodePixelsAsync(byte[] bytes, int width, CancellationToken token) => Task.FromResult<HeroPixels?>(new());
    }
}
