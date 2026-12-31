using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Media;

namespace Momoka.Shell.Presentation;

public sealed partial class CardItem
{
    private string? _homeLibraryCoverPreset;
    private IReadOnlyList<ArtworkRef> _homeLibraryCoverArtwork = [];
    private readonly List<BitmapImage> _homeLibraryCoverImages = [];
    private readonly HashSet<ArtworkRef> _missingHomeLibraryCoverImages = [];

    /// <summary>
    /// 订阅入口这种导航卡的海报不在媒体服务器上，由主页按订阅列表取好再交进来。
    /// 预设开着时不再走导航卡自己的合成封面，免得把同一张合成图复制九份。
    /// </summary>
    private bool _homeLibraryCoverFromOwner;
    // 容器回收只清显示列表；属主交来的来源保留到关闭覆盖、换图或弃卡，供重入时恢复。
    private IReadOnlyList<BitmapImage> _homeLibraryCoverOwnerImages = [];

    public string? HomeLibraryCoverPreset => _homeLibraryCoverPreset;
    public IReadOnlyList<BitmapImage> HomeLibraryCoverImages => _homeLibraryCoverImages;

    // 按货架识别首页库入口。服务器可能省略分类，也可能只成功返回拼图的第二、三张。
    internal bool IsHomeLibrary { get; init; }
    internal BitmapImage? LibraryCoverTile => LibraryWall ? LibraryTile0 ?? LibraryTile1 ?? LibraryTile2 : null;
    private bool CanIllustrate => IsHomeLibrary || IsSubscriptionLibrary || Item.Type == EmbyItemType.Playlist;
    // WinUI 的函数绑定在参数变成 null 时会跳过重绘。用非空布尔值通知关闭预设和撤下原图。
    public bool NeedsLibraryIllustration => CanIllustrate
        && _homeLibraryCoverPreset is null && Poster is null && LibraryCoverTile is null;
    internal bool UsesLibraryPresentation => _homeLibraryCoverPreset is not null || IsSubscriptionLibrary
        || (IsHomeLibrary && NeedsLibraryIllustration);

    internal void ApplyHomeLibraryCover(string? preset, IReadOnlyList<ArtworkRef> artwork)
    {
        preset = preset is null ? null : HomeLibraryCoverPresets.Normalize(preset);
        if (_homeLibraryCoverPreset == preset && !_homeLibraryCoverFromOwner
            && _homeLibraryCoverArtwork.SequenceEqual(artwork)) return;
        // 先撤销旧需求，旧解码即使迟到也不能给新风格回填。
        _loading?.Cancel();
        _loading = null;
        _homeLibraryCoverFromOwner = false;
        _homeLibraryCoverOwnerImages = [];
        if (preset is not null)
        {
            Poster = null;
            ClearCollageTiles();
        }
        _homeLibraryCoverPreset = preset;
        _homeLibraryCoverArtwork = artwork.ToArray();
        _missingHomeLibraryCoverImages.Clear();
        _failedAt = default;
        ClearHomeLibraryCoverImages();
        Raise(nameof(HomeLibraryCoverPreset));
        if (preset is null) Raise(nameof(NeedsLibraryIllustration));
        RaiseImagePending();
        if (_wanted) _ = EnsurePosterAsync(_presentation);
    }

    /// <summary>
    /// 属主已经取好的一组封面海报（订阅入口的分类卡）。与服务器图片共用同一套预设绘制，
    /// 卡片本身不发图片请求。没有可用海报时由预设绘制分类插画。
    /// </summary>
    internal void ApplyHomeLibraryCoverImages(string? preset, IReadOnlyList<BitmapImage> images)
    {
        preset = preset is null ? null : HomeLibraryCoverPresets.Normalize(preset);
        if (_homeLibraryCoverPreset == preset && _homeLibraryCoverFromOwner
            && _homeLibraryCoverOwnerImages.SequenceEqual(images)
            && _homeLibraryCoverImages.SequenceEqual(images)) return;
        _loading?.Cancel();
        _loading = null;
        _homeLibraryCoverFromOwner = preset is not null;
        _homeLibraryCoverOwnerImages = preset is not null ? images.ToArray() : [];
        if (preset is not null)
        {
            Poster = null;
            ClearCollageTiles();
        }
        _homeLibraryCoverPreset = preset;
        _homeLibraryCoverArtwork = [];
        _missingHomeLibraryCoverImages.Clear();
        _failedAt = default;
        ClearHomeLibraryCoverImages();
        _homeLibraryCoverImages.AddRange(_homeLibraryCoverOwnerImages);
        Raise(nameof(HomeLibraryCoverPreset));
        Raise(nameof(HomeLibraryCoverImages));
        RaiseImagePending();
        if (_wanted) _ = EnsurePosterAsync(_presentation);
    }

    private async Task EnsureHomeLibraryCoverAsync(Task? presentation)
    {
        if (Scope is not { IsAvailable: true } scope || _loading is not null
            || _homeLibraryCoverImages.Count + _missingHomeLibraryCoverImages.Count >= _homeLibraryCoverArtwork.Count)
            return;
        if (_failedAt != default && !ImageCachePolicy.WorthRetrying(_failedAt, DateTime.UtcNow)) return;
        var preset = _homeLibraryCoverPreset;
        var artwork = _homeLibraryCoverArtwork;
        var loading = new CancellationTokenSource();
        _loading = loading;
        var width = HomeLibraryCoverPresets.TileWidth(preset, _width);
        // 先攒齐再一次性通知：逐张发布会让九宫格按当前张数把已就位的海报全部重排一遍。
        var arrived = new List<BitmapImage>();
        try
        {
            foreach (var picture in artwork)
            {
                if (_missingHomeLibraryCoverImages.Contains(picture)) continue;
                var key = PosterCache.Key(scope.Connection, picture.ItemId, picture.ImageType, picture.Tag, width);
                BitmapImage? bitmap;
                try
                {
                    if (!PosterCache.TryGet(key, out bitmap))
                    {
                        presentation ??= BrowsePresentation.WaitForImagesAsync();
                        _presentation = presentation;
                        if (!await WaitForPresentationAsync(loading, scope, presentation).ConfigureAwait(true)) return;
                        bitmap = await _images.GetDecodedAsync(scope, picture.ItemId, picture.ImageType, picture.Tag,
                            EmbyImageStore.RequestWidth(width), bytes => PosterLoader.DecodeAsync(bytes, width), loading.Token)
                            .ConfigureAwait(true);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    if (!Current()) return;
                    // 单张失败不挡住其余格子；下一次容器重入在原有冷却后重试。
                    _failedAt = DateTime.UtcNow;
                    continue;
                }
                if (!Current()) return;
                if (bitmap is null) { _missingHomeLibraryCoverImages.Add(picture); continue; }
                PosterCache.Remember(key, bitmap);
                if (!_homeLibraryCoverImages.Contains(bitmap) && !arrived.Contains(bitmap)) arrived.Add(bitmap);
            }
            if (!Current() || !_wanted || arrived.Count == 0) return;
            foreach (var bitmap in arrived)
                if (!_homeLibraryCoverImages.Contains(bitmap)) _homeLibraryCoverImages.Add(bitmap);
            Raise(nameof(HomeLibraryCoverImages));
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_loading, loading)) _loading = null;
            loading.Dispose();
        }
        bool Current() => !loading.IsCancellationRequested && ReferenceEquals(_loading, loading)
            && scope.IsAvailable && preset == _homeLibraryCoverPreset && ReferenceEquals(artwork, _homeLibraryCoverArtwork);
    }

    private void RestoreHomeLibraryCoverImages()
    {
        if (_homeLibraryCoverImages.Count > 0 || _homeLibraryCoverOwnerImages.Count == 0) return;
        _homeLibraryCoverImages.AddRange(_homeLibraryCoverOwnerImages);
        Raise(nameof(HomeLibraryCoverImages));
    }

    private void ClearHomeLibraryCoverImages()
    {
        if (_homeLibraryCoverImages.Count == 0) return;
        _homeLibraryCoverImages.Clear();
        Raise(nameof(HomeLibraryCoverImages));
    }

    internal void ReleaseHomeLibraryCover()
    {
        if (_homeLibraryCoverPreset is null) return;
        _wanted = false;
        _resizeWanted = false;
        _loading?.Cancel();
        _loading = null;
        ClearHomeLibraryCoverImages();
    }
}
