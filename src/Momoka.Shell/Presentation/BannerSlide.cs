using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Shell.Views;

namespace Momoka.Shell.Presentation;

/// <summary>
/// One slide of the home page's carousel: what it says, and the two pictures it says it over.
/// <para>
/// The same split as <see cref="CardItem"/>, and for the same reason — the control is one band that every
/// slide takes a turn in, so the artwork has to belong to the slide rather than to the band, or moving on
/// would drop whatever the previous slide had decoded. Two pictures rather than one, because this band is
/// both halves of 需求 4 at once: 背景图 behind it (<see cref="ItemArtwork.Banner"/>) and 徽标 on top of it
/// (<see cref="ItemArtwork.Plate"/>).
/// </para>
/// <para>
/// Public because <c>x:Bind</c> compiles against the type by name.
/// </para>
/// </summary>
public sealed class BannerSlide : INotifyPropertyChanged
{
    private const string Category = "主页轮播";

    /// <summary>
    /// What the picture is decoded at. 1280 is <see cref="EmbyImageStore.RequestWidth"/>'s own ceiling, so
    /// asking for more would only upscale a 1280-wide download — and this band is the width of the window,
    /// which on this machine is past that ceiling before it is maximised.
    /// </summary>
    private const int PictureWidth = 1280;

    /// <summary>Same as the detail page's name plate: the logo is drawn a few inches wide at most.</summary>
    private const int LogoWidth = 320;

    private readonly EmbyImageStore _images;
    private readonly ArtworkRef? _picture;
    private readonly ArtworkRef? _logo;

    /// <summary>
    /// 这张背景在内存缓存里的键。来源在构造时就不可用时留空 —— 不可用的来源既不该命中旧图，也不该写入。
    /// 扩边模式变化时按新规则重算（见 <see cref="SetLeftExtension"/>）。
    /// </summary>
    private string? _backdropKey;

    /// <summary>
    /// 解码时要不要走整宽版式的「左侧 15% 采色延长＋过渡高斯」。商店版式是原图本身（2026-11-16 用户令
    /// 「没必要加高斯模糊」）；两种模式在内存缓存里各占一把键。
    /// </summary>
    private bool _extendLeft = true;

    private CancellationTokenSource? _loading;
    private bool _asked;
    private BannerBackdropCache.Rendered? _backdrop;
    private BitmapImage? _logoImage;
    private readonly EmbySessionScope? _scope;

    // 代表色和成品一起交接。Picture 的监听器同步读到的一定是这张图的颜色。
    internal CarouselInk Ambient => _backdrop?.Ambient ?? CarouselInk.None;

    public BannerSlide(EmbyItem item, EmbyImageStore images)
    {
        Item = item;
        _images = images;
        _scope = images.CaptureScope(item);
        if (item.Source is null) _scope?.Bind(item);
        _picture = ItemArtwork.Banner(item);
        _logo = ItemArtwork.Plate(item);

        // 返回主页会重建一批幻灯片；同一来源、同一张图、同一套处理规则就不必再解一次。这里直接装进字段，
        // 不经过属性通知：构造期间还没有人订阅，而页面第一次 Show 会读到这张图并立即上屏。
        RestoreBackdrop();
        if (_backdrop is not null) NavigationTiming.Mark("banner-memory-hit", 1);
    }

    private void RestoreBackdrop()
    {
        _backdropKey = _picture is { } picture && _scope is { IsAvailable: true } scope
            ? BannerBackdropCache.Key(scope.Connection, picture, PictureWidth, _extendLeft)
            : null;
        _backdrop = BannerBackdropCache.Find(_backdropKey) as BannerBackdropCache.Rendered;
    }

    /// <summary>
    /// 切版式时告诉这张背景：整宽版式要左侧采色扩边，商店版式要原图（2026-11-16 用户令「没必要加高斯模糊」）。
    /// <para>
    /// 两种模式的像素和成品图不同，缓存键也不同。新模式已经缓存过就直接换过去；没有就把旧的放掉、标回未请求，
    /// 由下一趟 <see cref="EnsureAsync"/> 按新模式重读 —— 不拿旧模式的图冒充新模式。
    /// </para>
    /// </summary>
    internal void SetLeftExtension(bool enabled)
    {
        if (_extendLeft == enabled) return;

        _extendLeft = enabled;
        if (_scope?.IsAvailable != true) { Release(); return; }

        CancelLoad();
        RestoreBackdrop();
        Raise(nameof(Picture));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// 这一张真的取不到宽图：服务器没有、下载失败，或者解码解不出来。带子收到这一句就把这张从轮播里摘掉，
    /// 然后由页面把同一件从清单里也去掉 —— 「刚入库的资源如果没有背景图或可用于轮播图的图片就不要放到轮播
    /// 列表里」（2026-11-02 用户令）。
    /// <para>
    /// 只在图片这一趟走完之后报一次，徽标不算：它是角上一枚图章，没有徽标的那张照样是一条完整的幻灯片。
    /// 取消（离树、换批、换账号）不算失败，不会报。
    /// </para>
    /// </summary>
    public event EventHandler? PictureUnavailable;

    /// <summary>The item behind the slide, for whoever opens or plays it.</summary>
    public EmbyItem Item { get; }

    /// <summary>The show's name on an episode, which is where the reader thinks they are.</summary>
    public string Title => ItemDetail.Title(Item);

    public string Caption => HomeCarousel.Caption(Item);

    public string Synopsis => HomeCarousel.Synopsis(Item);

    /// <summary>「继续播放 12:34」 on a half-watched item, which is most of what this band holds.</summary>
    public string PlayText => DetailLabels.Play(Item);

    public Visibility CaptionVisibility => Show(Caption.Length > 0);

    public Visibility SynopsisVisibility => Show(Synopsis.Length > 0);

    /// <summary>What a reader who cannot see the band is told it is: 「打开 命运石之门」.</summary>
    public string OpenTip => UiText.Format("打开 {0}", Title);

    public BitmapImage? Picture => _backdrop?.Picture;

    private void SetBackdrop(BannerBackdropCache.Rendered? value)
    {
        if (ReferenceEquals(_backdrop, value)) return;
        _backdrop = value;
        Raise(nameof(Picture));
    }

    public BitmapImage? Logo
    {
        get => _logoImage;
        private set
        {
            if (ReferenceEquals(_logoImage, value)) return;
            _logoImage = value;
            Raise();
            Raise(nameof(LogoVisibility));
        }
    }

    public Visibility LogoVisibility => Show(_logoImage is not null);

    /// <summary>
    /// 这一张画出来的东西。整页重读会重建一批 <see cref="BannerSlide"/>，带子拿这个句子判断「还是同一张，
    /// 只是换了个对象」并沿用旧对象 —— 台上那张的图、字幕和倒计时因此不会因为一次刷新回到第一张
    /// （2026-11-02「进度条跑到一半回退」）。
    /// </summary>
    internal string Signature => string.Join('\u001f',
        Item.IdentityKey, Title, Caption, Synopsis, PlayText,
        _picture?.ItemId ?? "", _picture?.ImageType ?? "", _picture?.Tag ?? "",
        _logo?.ItemId ?? "", _logo?.ImageType ?? "", _logo?.Tag ?? "");

    /// <summary>
    /// Starts both loads if they have not been asked for. Idempotent and asked once per slide: the band calls
    /// this on the slide it is about to show and on its two neighbours, so a slide the reader is walking
    /// towards is already decoded when it arrives, and every slide is asked at most once no matter how many
    /// times the carousel comes back around to it.
    /// <para>
    /// The picture is the slide: when it cannot be had, <see cref="PictureUnavailable"/> says so and the band
    /// drops the slide. The logo is optional and is not part of that verdict.
    /// </para>
    /// </summary>
    public async Task EnsureAsync(Task? presentation = null)
    {
        // 来源已经失效：连构造时从缓存装进来的那张也不能继续画 —— 「不能沿用旧图」说的是这个。
        if (_scope?.IsAvailable != true)
        {
            SetBackdrop(null);
            Logo = null;
            return;
        }

        if (_asked) return;

        var cts = new CancellationTokenSource();
        _loading = cts;
        _asked = true;
        var unavailable = false;
        var cacheGeneration = BannerBackdropCache.Generation;

        try
        {
            // 重新上台先查成品。没有成品才等入场动画，且必须先有剧照再请求徽标。
            if (Picture is null && _backdropKey is { } key && _picture is { } reference)
            {
                var backdrop = BannerBackdropCache.Find(key) as BannerBackdropCache.Rendered;
                if (backdrop is null)
                {
                    presentation ??= BrowsePresentation.WaitForImagesAsync();
                    if (!await WaitForPresentationAsync(cts, presentation).ConfigureAwait(true)) return;
                    backdrop = await LoadBackdropAsync(reference, key, cts, cacheGeneration).ConfigureAwait(true);
                    if (!StillWanted(cts)) return;
                }
                SetBackdrop(backdrop);
                if (!StillWanted(cts)) return; // Picture 通知可以同步引发切版式或离树。
            }

            unavailable = Picture is null;
            if (!unavailable && _logo is not null && Logo is null)
            {
                presentation ??= BrowsePresentation.WaitForImagesAsync();
                if (!await WaitForPresentationAsync(cts, presentation).ConfigureAwait(true)) return;
                var logo = await DecodeAsync(_logo, LogoWidth, cts.Token).ConfigureAwait(true);
                if (!StillWanted(cts)) return;
                Logo = logo;
            }
        }
        catch (OperationCanceledException)
        {
            // 主动离树或切换版式不报告缺图。
        }
        catch (Exception error)
        {
            // 带 exception 而不只是 Message：这句文案（「没有检测到已安装的组件」）是 WinUI 的 0x800F1000
            // 误报 —— CBS 错误码和 XAML 撞了号，消息本身说不清是哪一层的事，只有堆栈说得清（2026-09-12 记）。
            Log.Warn(Category, $"加载轮播图片失败（{Item.Name}）：{error.Message}", error);

            // 图已经到手、只是徽标那一趟失败的不算：这张幻灯片照样站得住。
            unavailable = Picture is null && StillWanted(cts);
        }
        finally
        {
            if (ReferenceEquals(_loading, cts)) _loading = null;
            cts.Dispose();
        }

        if (unavailable) PictureUnavailable?.Invoke(this, EventArgs.Empty);
    }

    private async Task<BannerBackdropCache.Rendered?> LoadBackdropAsync(
        ArtworkRef reference, string key, CancellationTokenSource cts, long cacheGeneration)
    {
        // 等待入场期间，另一份同图请求可能已经解码或渲染完毕。
        var entry = BannerBackdropCache.Find(key);
        if (entry is BannerBackdropCache.Rendered ready) return ready;

        var pixels = (entry as BannerBackdropCache.DecodedPixels)?.Pixels;
        if (pixels is null)
        {
            var extendLeft = _extendLeft;
            pixels = await _images.GetDecodedAsync(_scope!, reference.ItemId, reference.ImageType, reference.Tag,
                EmbyImageStore.RequestWidth(PictureWidth),
                bytes => BannerPictureLoader.DecodePixelsAsync(bytes, PictureWidth, extendLeft, cts.Token), cts.Token).ConfigureAwait(true);
            if (!StillWanted(cts) || pixels is null) return null;
            if (BannerBackdropCache.Remember(key, new BannerBackdropCache.DecodedPixels(pixels), cacheGeneration) is { } cached)
                return cached;
        }

        // 渲染故障不属于下载损坏，不能让图片仓为此再发一次请求。
        BitmapImage? bitmap;
        try { bitmap = await BannerPictureLoader.RenderAsync(pixels, cts.Token).ConfigureAwait(true); }
        catch (OperationCanceledException) when (StillWanted(cts))
        {
            // 编码器自行取消时仍需摘下无图项。离树、换版式及撤销来源由上层静默结束。
            return null;
        }
        if (!StillWanted(cts) || bitmap is null) return null;
        var rendered = new BannerBackdropCache.Rendered(bitmap,
            CarouselAmbient.Sample(pixels.Pixels, pixels.Width, pixels.Height));
        return BannerBackdropCache.Remember(key, rendered, cacheGeneration) ?? rendered;
    }

    /// <summary>这一趟还是这一张在等：没被换下、没被取消，账号也还在。取消不是失败，不报。</summary>
    private bool StillWanted(CancellationTokenSource cts) =>
        ReferenceEquals(_loading, cts) && !cts.IsCancellationRequested && _scope?.IsAvailable == true;

    private async Task<bool> WaitForPresentationAsync(CancellationTokenSource loading, Task presentation)
    {
        using var demand = CancellationTokenSource.CreateLinkedTokenSource(loading.Token, _scope!.Lifetime);
        await presentation.WaitAsync(demand.Token).ConfigureAwait(true);
        return StillWanted(loading);
    }

    private void CancelLoad()
    {
        _loading?.Cancel();
        _loading = null;
        _asked = false;
    }

    /// <summary>
    /// Drops the decoded picture and the logo, and abandons anything in flight. Called on the slides the band
    /// has moved away from: a backdrop is a megabyte-scale surface, and eight of them held at once is the whole
    /// reason this is a method rather than a load that happens once and stays.
    /// <para>
    /// <see cref="_asked"/> is cleared too, so a slide that comes back around asks again — the decoded
    /// picture is in <see cref="BannerBackdropCache"/> by then, so the second ask is an in-memory lookup
    /// rather than another decode.
    /// </para>
    /// </summary>
    public void Release()
    {
        CancelLoad();
        SetBackdrop(null);
        Logo = null;
    }

    private async Task<BitmapImage?> DecodeAsync(ArtworkRef? artwork, int width, CancellationToken token)
    {
        if (artwork is not { } reference || _scope is not { IsAvailable: true } scope) return null;
        return await _images.GetDecodedAsync(scope, reference.ItemId, reference.ImageType, reference.Tag,
            EmbyImageStore.RequestWidth(width), bytes => PosterLoader.DecodeAsync(bytes, width), token).ConfigureAwait(true);
    }

    private void Raise([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property ?? string.Empty));

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
}
