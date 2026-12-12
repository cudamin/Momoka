using System.Collections.Specialized;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Media;
using Momoka.Shell.Services;
using Momoka.Shell.Views;

namespace Momoka.Shell.ViewModels;

// 图像：剧集背景、海报/横幅解码、换集后的图像刷新。

public sealed partial class DetailViewModel : PageViewModel
{
    /// <summary>
    /// 集页背后那部剧。取图那一趟顺路取回来（右上角艺术图、页尾横幅和左上角封面都要借它的图），其他信息
    /// 那一行要的类型、工作室和刮削 id 也在这份条目上 —— 单集自己身上这三样都是空的，所以两处共用这一趟，
    /// 取回来以后记在 <see cref="_show"/>。同一页里只问一次；换集时 <see cref="Apply"/> 会把不属于这一集的清掉。
    /// <para>
    /// 失败当「没有剧」处理，和原来取图那一头一样：少借几张图、少一行信息，不是这一页加载失败。
    /// </para>
    /// </summary>
    private async Task<EmbyItem?> LoadShowAsync(EmbyItem item, CancellationTokenSource art)
    {
        if (!Attached || item.Type != EmbyItemType.Episode || item.SeriesId is not { Length: > 0 } series)
            return null;

        if (_show is { } cached && cached.Id == series) return cached;

        try
        {
            var show = await _scope!
                .ExecuteAsync((client, ct) => client.GetItemAsync(series, ct), art.Token).ConfigureAwait(true);
            if (!Fresh(art, item)) return show;

            _show = show;
            RefreshOtherInfo();
            return show;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"取剧集那一层失败（{item.Name}）：{error.Message}");
            return null;
        }
    }

    private async Task LoadArtworkAsync(EmbyItem item, CancellationTokenSource art)
    {
        if (!Attached) return;
        // 封面那一格从第一帧就站住（底下一道光，见 StillPending）：图到了换成画面，空手回来就收起。
        // 摆在等首帧之前是有意的 —— 摆在那句后面的话，这一格会等页面画完才冒出来，片名那一栏跟着再挪一次。
        StillPending = true;
        try
        {
            await LoadArtworkCoreAsync(item, art).ConfigureAwait(true);
        }
        finally
        {
            // 不管从哪条路出去（成、缺、取消、离树、代次过期），只要没有更新的一趟接手（_art 换了），
            // 或者页面已经扔了（Dispose 把 _art 归空），就把这一格收掉。收在 finally 里而不是结尾那一句：
            // 早退的那两条也是收尾，从前只靠「下次进入会重来」兜着，等于把一条永不消失的光押在别处。
            if (_art is null || ReferenceEquals(art, _art)) StillPending = false;
        }
    }

    private async Task LoadArtworkCoreAsync(EmbyItem item, CancellationTokenSource art)
    {
        var presentation = _imagePresentation;
        // 文字与主体 GET 继续先行；缓存命中的图片也等这次页面首帧之后再开始解码/回填。
        try
        {
            await presentation.WaitAsync(art.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!Attached || !Fresh(art, item)) return;
        NavigationTiming.Mark("art-load-begin");
        _heroTiming = NavigationTiming.Capture();

        // 左上角那一格封面（「集页面的封面改用剧页面的封面」，2026-09-12）：集页取剧集那一层的 Primary ——
        // 就是剧页面上那张 2:3 海报，借的也是同一条路（show 在 WhenAll 外头就已经在路上了）。2026-11-09 用户令
        // 「统一使用剧封面，不要用集封面」之后这一格只有这一个来源：没有 SeriesId、服务器没应答、或者剧自己连
        // 一张封面都没有时它空着，不再退回本集自己的剧照。其余页面照旧取自己的 Primary / Thumb。
        // 集页简洁宽窗不铺背景图，沉浸宽窗与紧凑版式铺图；取图不看这一页这次铺不铺：
        // 窗口从宽拉窄跨过紧凑断点的那一下答案就从不要翻成要，图已经在手，画面就地出来，不用再等一趟往返
        // （2026-10-13「再给集页面的窄窗口加背景图」）。集页多问的倒是另一趟：剧集那一层的条目。右上角那张
        // 艺术图（<see cref="ItemArtwork.Corner"/>）、页尾那张横幅（<see cref="ItemArtwork.Footer"/>）和左上角
        // 这张封面都可能要借它的 —— 服务器不下发 ParentArt / ParentBanner，剧集那个条目只有自己取到才借得成。
        // 一趟往返三处共用；电影和剧自己就是答案，不用问。取回来的那一份也缓存进 _show —— 其他信息那一行要的
        // 类型、工作室和刮削 id 也在这份条目上，两处共用这一趟。
        var show = LoadShowAsync(item, art);

        var plate = ItemArtwork.Plate(item);

        try
        {
            // 四张图分头去取。以前是一张接一张：名牌回来了才开始要头图，头图回来了才开始要剧照 —— 三次往返
            // 排成一队，慢的那一张拖住后面两张。它们之间没有任何依赖，谁先回来谁先显示，版面不看先后。
            await Task.WhenAll(
                    Paint(DecodeFirstAsync(Refs(plate), PlateDecodeWidth, art.Token),
                        picture => PlateImage = picture),
                    HeroAsync(item, art.Token),
                    Paint(CornerAsync(item, show, art.Token), ShowCorner),
                    Paint(FooterAsync(item, show, art.Token), picture => FooterImage = picture),
                    Paint(StillAsync(item, show, art.Token), ShowStill),
                    PaintStillColor(StillColorAsync(item, show, art.Token)))
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            // A missing picture is not worth a notice bar; the page reads perfectly well without one.
            Log.Debug(Category, $"加载详情图片失败：{error.Message}");
        }

        // 图都落定了（成的成、缺的缺、取消的取消）：空框由外层 finally 收 —— 有图的档由 StillImage 自己撑着。
        NavigationTiming.Mark("art-load-end");

        // Every one of the four ends the same way: show it if it arrived and if this page is still the
        // page that asked. Both halves of that check matter — see Fresh.
        async Task Paint(Task<BitmapImage?> decode, Action<BitmapImage> assign)
        {
            var picture = await decode.ConfigureAwait(true);
            if (Attached && Fresh(art, item) && picture is not null)
            {
                assign(picture);
                NavigationTiming.Mark("image-assign");
            }
        }

        // 封面取色那一趟（2026-11-17 用户令「参考上图使用封面颜色加个渐变」）：解成像素后交给页面做
        // 艺术图那一档的环境底。和上面四张图同一套归属检查 —— 旧的一趟回来不许盖新的一页。
        async Task PaintStillColor(Task<HeroPictureLoader.HeroPixels?> decode)
        {
            var pixels = await decode.ConfigureAwait(true);
            if (Attached && Fresh(art, item) && pixels is not null) RememberStillColor(pixels);
        }

        // 封面这一次的取图来源和 StillAsync 完全同一条：集页取剧集那一层的 Primary，其余页面取自己的；
        // 没有 Primary 再退 Thumb。只是这里要的是像素，不是位图。
        async Task<HeroPictureLoader.HeroPixels?> StillColorAsync(
            EmbyItem page, Task<EmbyItem?> show, CancellationToken token)
        {
            var owner = page.Type == EmbyItemType.Episode ? await show.ConfigureAwait(true) : page;
            return owner is null
                ? null
                : await DecodeFirstPixelsAsync(owner, [EmbyImageStore.Primary, EmbyImageStore.Thumb], token)
                    .ConfigureAwait(true);
        }

        // 电影和剧的头图：解到像素存起来（_heroPixels —— 裁切模糊的原料），按当前的模糊档位渲染上屏，自己
        // 完成上屏（不经 Paint：它要多带一个生代号，重糊那一头比它新就不许盖上去）。「当窗口拉宽导致背景图
        // 下方被裁切的时候，触发背景图模糊，裁切越多越模糊」：半径由 DetailHero.PictureCrop ×
        // BackdropBlur.CropRadius 算（电影和剧没有基础半径，裁多少加多少；量化成档，拖窗口不为一个像素重糊），
        // 档位换了由 UpdateHeroBlur 用同一批像素重糊。集页的宽版式不画这一张（紧凑版式画），所以那一页上这一
        // 路解出来的东西多数时候躺在 _heroPixels 里等一次窗口变窄。
        // 头图多带一个数上屏：这张图自己的高÷宽（ShowHero）——紧凑版式的带高和背景盒高都按它算
        // （DetailHero.CompactHeight / PictureHeight）；量不成话（0 或负）就不动兜底的那 0.5625。
        async Task HeroAsync(EmbyItem page, CancellationToken token)
        {
            var cache = _heroCache;
            var cacheGeneration = cache?.Generation;
            var scope = _scope!;
            DetailHeroCache.Ticket? selectedTicket = null;
            var source = await ArtworkCandidates.FirstAsync<ArtworkRef, HeroPictureLoader.HeroPixels>(
                ItemArtwork.Hero(page), async (picture, candidateToken) =>
                {
                    candidateToken.ThrowIfCancellationRequested();
                    scope.ThrowIfNotAvailable();
                    var ticket = cache?.Begin(scope, picture, HeroDecodeWidth, cacheGeneration);
                    HeroPictureLoader.HeroPixels? decoded;
                    if (ticket is not null && cache!.TryGetPixels(ticket, out var kept))
                    {
                        decoded = kept;
                        NavigationTiming.Mark("hero-pixels-hit", 1);
                    }
                    else
                    {
                        decoded = await _images!.GetDecodedAsync(scope, picture.ItemId, picture.ImageType, picture.Tag,
                            EmbyImageStore.RequestWidth(HeroDecodeWidth),
                            bytes => HeroPictureLoader.DecodePixelsAsync(bytes, HeroDecodeWidth, candidateToken), candidateToken)
                            .ConfigureAwait(true);
                    }
                    candidateToken.ThrowIfCancellationRequested();
                    scope.ThrowIfNotAvailable();
                    if (decoded is not null)
                    {
                        selectedTicket = ticket;
                        if (ticket is not null) cache!.RememberPixels(ticket, decoded);
                    }
                    return decoded;
                }, token).ConfigureAwait(true);
            if (source is null || !Attached || !Fresh(art, page)) return;

            // 先用解码后的真实比例排图，再算可见下沿；初次加载不能沿用16:9兜底。
            HeroHeightRatio = source.Height / (double)source.Width;
            _heroPixels = source;
            _heroCacheTicket = selectedTicket;
            var radius = HeroBlurTarget;
            var generation = ++_heroBlurGeneration;
            _heroBlurRadius = radius;
            _heroRendering = true;

            var rendered = await RenderHeroAsync(source, radius, token, selectedTicket, _heroTiming).ConfigureAwait(true);
            if (rendered is null || !Attached || !Fresh(art, page) || generation != _heroBlurGeneration) return;
            _heroRendering = false;
            ShowHero(rendered);
            NavigationTiming.Mark("hero-image-assign", 1);
        }

        // 头图多带一个数上屏：这张图自己的高÷宽。紧凑版式的带高和背景那张的盒高都按它算
        // （DetailHero.CompactHeight / PictureHeight —— 「窗口收窄时背景图要等比例缩放」），解出来的是
        // 什么形状就照什么形状缩；量不成话（0 或负）就不动兜底的那 0.5625。集页的宽版式不画这张图，所以这一手
        // 在那一页上多数时候白跑一趟 —— 而它算的正是窗口变窄之后要用的那个数，那一趟不能省。
        void ShowHero(BitmapImage picture)
        {
            if (picture.PixelWidth > 0 && picture.PixelHeight > 0)
                HeroHeightRatio = picture.PixelHeight / (double)picture.PixelWidth;
            HeroImage = picture;
        }

        // 左上角那格封面：集页取剧集那一层的 Primary（「集页面的封面改用剧页面的封面」—— 剧页面上那张 2:3
        // 海报），其余页面取自己的。剧那一层取不到时这一格就空着，**不再退回本集自己的那几张** —— 2026-11-09
        // 用户令「Emby、飞牛、Jellyfin 的集页面左上角统一使用剧封面，不要用集封面」：本集那张 16:9 的剧照正是
        // 「集封面」，摆在这一格说的就是另一件事（从前「有一张剧照总比空着一格强」那一版到这里作废）。
        async Task<BitmapImage?> StillAsync(EmbyItem page, Task<EmbyItem?> show, CancellationToken token)
        {
            if (page.Type != EmbyItemType.Episode)
            {
                return await DecodeFirstAsync(
                    page, [EmbyImageStore.Primary, EmbyImageStore.Thumb], StillDecodeWidth, token)
                    .ConfigureAwait(true);
            }

            var series = await show.ConfigureAwait(true);

            return series is null
                ? null
                : await DecodeFirstAsync(
                    series, [EmbyImageStore.Primary, EmbyImageStore.Thumb], StillDecodeWidth, token)
                    .ConfigureAwait(true);
        }

        // 右上角那张艺术图（「给集页面右上角添加艺术图」）：哪一张归这儿由 <see cref="ItemArtwork.Corner"/> 定 ——
        // 这一集自己的，没有就借剧集那一层的（show 在 WhenAll 外头就已经在路上了，这里等它回来再问一次标签）。
        // 电影和剧取自身艺术图，集页保留借父剧的路径；三页在两种模式下都摆这一角（2026-11-08），所以这里不看
        // 这一页这次走哪套版式 —— 翻模式时图已经在手，不用再等一趟往返。
        async Task<BitmapImage?> CornerAsync(EmbyItem page, Task<EmbyItem?> show, CancellationToken token)
        {
            if (page.Type is not (EmbyItemType.Episode or EmbyItemType.Movie or EmbyItemType.Series)) return null;

            var pick = ItemArtwork.Corner(page,
                page.Type == EmbyItemType.Episode ? await show.ConfigureAwait(true) : null);

            return await DecodeFirstAsync(Refs(pick), CornerDecodeWidth, token).ConfigureAwait(true);
        }

        // 页尾那张横幅：一集自己几乎不会有横幅图（服务器把它挂在剧集那一层，同徽标），借哪一张等 show 回来
        // 一并问 <see cref="ItemArtwork.Footer"/>。它误不了任何一件正事 —— 那张图在整页最底下、滑到底才看得见，
        // 问失败就是那儿空着（ShowAsync 自己把错吞了）。
        async Task<BitmapImage?> FooterAsync(EmbyItem page, Task<EmbyItem?> show, CancellationToken token)
        {
            var pick = ItemArtwork.Footer(page, await show.ConfigureAwait(true));

            // 记下这一次取的是哪一张，给自检读（见 FooterPick）。图解不出来也照记：那时候「规矩说该有一张、屏上
            // 没画」是一句准确的读数，而记成 null 会把它说成「本来就没有」。
            if (Fresh(art, page)) FooterPick = pick;

            return await DecodeFirstAsync(Refs(pick), FooterDecodeWidth, token).ConfigureAwait(true);
        }

        // 一张图或者一张都没有，都写成那个重载要的那一串。null 就是「服务器上没有这一张」，走的是同一条空路 ——
        // 空串取不到东西，那个位置就一直空着。从前还有一档「这一页不摆这一张」，那是名牌按页面的种类分角的年代。
        static IReadOnlyList<ArtworkRef> Refs(ArtworkRef? one) => one is { } single ? [single] : [];
    }

    /// <summary>
    /// 封面到了：连它该画多大一起换上 —— 「海报下方会被裁切，要能看到完整的海报」。
    /// <para>
    /// 那一格原来是写死的 210×300、图按 <c>UniformToFill</c> 铺满它，而服务器上的海报是 2:3，于是上下各裁掉七八
    /// 个像素。现在那一格按这张图自己的形状收窄（<see cref="DetailHero.StillBox"/>），一个像素都不裁。
    /// 集页上这一张是剧的那张海报（「集页面的封面改用剧页面的封面」），取图那头已经换过源头了（见
    /// <c>StillAsync</c>），这里四种页面同一套：按图装进自己那一格定值的上限盒（<see cref="FitStill"/>）。
    /// </para>
    /// <para>
    /// 换尺寸和换图是同一拍里的两件事，顺序也就要紧：先尺寸再图。反过来的那一版会先按上一档尺寸画一帧、再收窄，
    /// 屏上是海报出现之后抖一下。而在这之前这一格整个是收着的（<see cref="StillVisibility"/> 问的就是有没有图），
    /// 所以这一拍之前那个尺寸谁也没看见。
    /// </para>
    /// </summary>
    private void ShowStill(BitmapSource picture)
    {
        _stillPixels = (picture.PixelWidth, picture.PixelHeight);
        RefitArtwork();
        StillImage = picture;
    }

    /// <summary>沿用 Gallery 先填目标再启动的顺序；网络高清图继续加载，首帧先接住实际源图。</summary>
    internal bool UseConnectedPoster(EmbyItem item, BitmapSource picture)
    {
        if (!Attached || _detail is not { } current || current.IdentityKey != item.IdentityKey
            || !ReferenceEquals(current.Source?.UserStateOwner, item.Source?.UserStateOwner)) return false;
        ShowStill(picture);
        return true;
    }

    /// <summary>
    /// 剧名上方那枚徽标也接住悬停面板里已经解好的那一张（2026-11-16）：飞进来的徽标得在第一帧就有图，
    /// 不能等详情页自己那一趟。身份对不上就不接，页面照常等自己的图。之后高清那张到了照常替换。
    /// </summary>
    internal bool UseConnectedPlate(EmbyItem item, BitmapImage picture)
    {
        if (!Attached || _detail is not { } current || current.IdentityKey != item.IdentityKey
            || !ReferenceEquals(current.Source?.UserStateOwner, item.Source?.UserStateOwner)) return false;
        PlateImage = picture;
        return true;
    }

    /// <summary>
    /// 右上角那张艺术图到了：连它该画多大一起换上 —— 「放大集页面右侧的艺术图」（2026-09-12）。
    /// <para>
    /// 和剧照那一张同一套写法（<see cref="ShowStill"/>），只是量出来的高喂的是带子
    /// （<see cref="CornerHeight"/> → <see cref="HeroRoom"/>）：这一格顶对齐摆在这一格里，带子矮过它就是这张画
    /// 压在底下的音轨那一行上。180 那一档不用管这件事 —— 它比那一叠字键矮，压不着。
    /// </para>
    /// <para>
    /// 位图的尺寸不成话（没解出来、或者报的是 0）时那个高留在 0：这一格照旧按 <c>Uniform</c> 缩在上限盒子里，
    /// 带子不因此长高，而不是拿一个量错的数去撑开版面。
    /// </para>
    /// </summary>
    private void ShowCorner(BitmapImage picture)
    {
        _cornerPixels = (picture.PixelWidth, picture.PixelHeight);
        FitCorner();
        CornerImage = picture;
    }

    /// <summary>
    /// Whether this artwork request is still the newest one and still describes the item on screen. Two
    /// questions rather than one: a season switch leaves the artwork alone on purpose, so the token
    /// alone would let a stale picture through, and a reload replaces the item object, so the item alone
    /// would let a cancelled one through.
    /// <para>
    /// 第二问比的是「要画的还不还是这批图」而不是「还不还是同一个对象」（<c>ItemArtwork.SamePictures</c>）：
    /// 详情页现在先用点进来那张卡片起这一趟，完整条目回来时 <see cref="_detail"/> 换成了另一个对象，而要取的是同
    /// 一批文件 —— 按对象比就等于把卡片那一份起的解码全部丢掉，也就白起了。换条目、换季、服务器上换过图，这几种
    /// id 或者标签会变，照旧判 false。
    /// </para>
    /// </summary>
    private bool Fresh(CancellationTokenSource art, EmbyItem item) =>
        !art.IsCancellationRequested && ReferenceEquals(_art, art) && ItemArtwork.SamePictures(_detail, item);

    private async Task<BitmapImage?> DecodeFirstAsync(
        EmbyItem item, IReadOnlyList<string> types, int width, CancellationToken token)
    {
        if (!Attached) return null;

        return await ArtworkCandidates.FirstAsync<string, BitmapImage>(types, async (type, candidateToken) =>
        {
            var tag = EmbyImageStore.TagFor(item, type);
            if (tag is null || _images!.CaptureScope(item) is not { } scope) return null;
            return await _images.GetDecodedAsync(scope, EmbyImageStore.ImageItemId(item, type), type, tag,
                EmbyImageStore.RequestWidth(width), bytes => PosterLoader.DecodeAsync(bytes, width), candidateToken)
                .ConfigureAwait(true);
        }, token).ConfigureAwait(true);
    }

    /// <summary>
    /// 同 <see cref="DecodeFirstAsync(EmbyItem, IReadOnlyList{string}, int, CancellationToken)"/>，只是解成像素
    /// 而不是位图 —— 只服务封面取色（2026-11-17 用户令「参考上图使用封面颜色加个渐变」）。
    /// <para>
    /// 字节仍按封面那一档的宽度取（<see cref="StillDecodeWidth"/>）：和封面本身同一条缓存键，不会为取色再下载
    /// 一张图；像素宽度封到 <see cref="StillColorDecodeWidth"/>，解出来的只是几个色区，省下的是解码时间。
    /// </para>
    /// </summary>
    private async Task<HeroPictureLoader.HeroPixels?> DecodeFirstPixelsAsync(
        EmbyItem item, IReadOnlyList<string> types, CancellationToken token)
    {
        if (!Attached) return null;

        return await ArtworkCandidates.FirstAsync<string, HeroPictureLoader.HeroPixels>(types, async (type, candidateToken) =>
        {
            var tag = EmbyImageStore.TagFor(item, type);
            if (tag is null || _images!.CaptureScope(item) is not { } scope) return null;
            return await _images.GetDecodedAsync(scope, EmbyImageStore.ImageItemId(item, type), type, tag,
                EmbyImageStore.RequestWidth(StillDecodeWidth),
                bytes => HeroPictureLoader.DecodePixelsAsync(bytes, StillColorDecodeWidth, candidateToken), candidateToken)
                .ConfigureAwait(true);
        }, token).ConfigureAwait(true);
    }

    /// <summary>
    /// 同上，只是这一串图各有各的主人：谁的哪一种、按哪个标签取，都由 <see cref="ItemArtwork"/> 事先定好
    /// （<see cref="ItemArtwork.Hero"/>）。集页和季页头上那张图是剧集那一层的，标签属于剧集那一头的 id，按这一页
    /// 自己的 id 去取只会取回一个空答案 —— 那不是错误，是一页安静地不显示背景图。
    /// <para>
    /// 挨着往下退这件事两个重载是一样的：某一张取不回来或者解不出来（服务器上那一版是坏的、格式不认），换下一张，
    /// 而不是让整页退回没有图的那一档版面。
    /// </para>
    /// </summary>
    private async Task<BitmapImage?> DecodeFirstAsync(
        IReadOnlyList<ArtworkRef> pictures, int width, CancellationToken token)
    {
        if (!Attached) return null;

        return await ArtworkCandidates.FirstAsync<ArtworkRef, BitmapImage>(pictures, async (picture, candidateToken) =>
        {
            return await _images!.GetDecodedAsync(_scope!, picture.ItemId, picture.ImageType, picture.Tag,
                EmbyImageStore.RequestWidth(width), bytes => PosterLoader.DecodeAsync(bytes, width), candidateToken)
                .ConfigureAwait(true);
        }, token).ConfigureAwait(true);
    }

    // ---------------------------------------------------------------- 选择

    /// <summary>
    /// 季锚点换了：剧页改标题与定位，集页替换单季显示；均复用已读的全剧队列。
    /// 真正的滚动由页面在 <see cref="SelectEpisodeSeason"/> 返回索引后做
    /// （索引 0 也要滚到开头，而 <c>ShelfStrip.FocusIndex</c> 的 0 表示「别动」）。
    /// </summary>
    partial void OnSelectedSeasonChanged(EmbyItem? value)
    {
        if (!Attached || _syncingSeason || value is null) return;
        if (_detail?.Type is not (EmbyItemType.Series or EmbyItemType.Episode)) return;
        if (_episodes.Count == 0) return;
        if (ReferenceEquals(value, _loadedSeason)) return;

        _loadedSeason = value;
        if (_detail.Type == EmbyItemType.Episode && EpisodeShelf is { } shelf)
        {
            _shownEpisodes.Clear();
            _shownEpisodes.AddRange(ItemDetail.DisplaySeasonEpisodes(_episodes, Seasons, value));
            shelf.FillDeferred(_shownEpisodes, ItemDetail.EpisodeListInfo, _detail,
                ItemDetail.EpisodeRowTitle, ItemDetail.EpisodeListInfo);
            EpisodeFocus = 0;
        }
        UpdateEpisodeHeading(value);
        OnPropertyChanged(nameof(CanPickEpisodeSeason));
    }

    /// <summary>
    /// 换季锚点：剧页返回全剧列表中的季起点；集页换成单季列表并返回 0，空季返回 -1。
    /// 页面拿这个数把集带对到左边沿；返回 -1 就保持原位。
    /// </summary>
    /// <remarks>
    /// 屏上那颗季菜单 2026-11-08 已按用户令退役，这一条现在是自检与探针驱动的入口（集带翻过季界走的仍是
    /// <see cref="FollowEpisode"/>）。换季只改锚点与标题，不重读、不动播放落点 —— 那几条由两侧共同核对。
    /// </remarks>
    internal int SelectEpisodeSeason(EmbyItem season)
    {
        if (!Attached || !CanPickEpisodeSeason) return -1;

        SelectedSeason = season;
        return _detail?.Type == EmbyItemType.Episode
            ? _shownEpisodes.Count > 0 ? 0 : -1
            : ItemDetail.FirstEpisodeIndex(_shownEpisodes, season);
    }

    partial void OnSelectedSourceChanged(SourceRow? value)
    {
        if (_versions.FirstOrDefault(version => ReferenceEquals(version.Source, value?.Source)) is { } version)
            PlayTarget = version.Item;
        ShowSource(value?.Source);
    }

    private void OnEpisodeCardsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        OnPropertyChanged(nameof(EpisodeVisibility));

        // Both shapes, because both are 「is there anything」 as well as 「is this shape mine」: the block
        // going from empty to filled has to reveal one of the two, and it is the count that just changed.
        OnPropertyChanged(nameof(EpisodeListVisibility));
        OnPropertyChanged(nameof(EpisodeStripVisibility));
        OnPropertyChanged(nameof(CanPickEpisodeSeason));
    }

    private void OnCastCardsChanged(object? sender, NotifyCollectionChangedEventArgs args) =>
        OnPropertyChanged(nameof(CastVisibility));

    private void OnSeasonShelfChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        OnPropertyChanged(nameof(SeasonShelfVisibility));
        OnPropertyChanged(nameof(CanPickEpisodeSeason));
    }

    private void OnSimilarCardsChanged(object? sender, NotifyCollectionChangedEventArgs args) =>
        OnPropertyChanged(nameof(SimilarVisibility));

    /// <summary>
    /// 三个下拉里有一个换了选择 —— 那一个属性的通知，加上「这一行画不画」。两份都要喊：尾部那一份和片名那一栏
    /// 那一份是同一句判据的两半（见 <see cref="PickersVisibility"/>／<see cref="ColumnPickersVisibility"/>）。
    /// </summary>
    private void PickerChanged(string which)
    {
        OnPropertyChanged(which);
        OnPropertyChanged(nameof(PickersVisibility));
        OnPropertyChanged(nameof(ColumnPickersVisibility));

        // 「视频：…」那一句跟媒体源的下拉互斥（见 VideoShown）：源多起来它让位给下拉，两边都得重问一遍。
        OnPropertyChanged(nameof(VideoVisibility));
        OnPropertyChanged(nameof(VideoLineVisibility));
        OnPropertyChanged(nameof(ColumnVideoVisibility));
    }
}
