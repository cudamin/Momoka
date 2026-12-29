using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Momoka.Diagnostics;
using Momoka.Infrastructure;

namespace Momoka.Emby;

/// <summary>
/// How much disk the poster cache is holding, as <see cref="EmbyImageStore.Measure"/> found it.
/// <c>default</c> is an empty cache, which is also what a missing directory reports.
/// </summary>
public readonly record struct ImageCacheUsage(int Files, long Bytes);

/// <summary>
/// Disk-backed poster/backdrop store. v1 re-downloaded every image on every navigation;
/// caching by image tag means a re-visit is instant and a changed artwork still refreshes,
/// because Emby's tag is part of the cache key.
/// </summary>
public sealed class EmbyImageStore
{
    // A normal miss may join a recovery download whose original decoder subsequently cancels.
    // Weak keys label only those unpersisted byte arrays, without retaining image data or making
    // every successful ordinary cache hit reread/write its file.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], object> _recoveryBytes = new();
    private const string Category = "images";

    /// <summary>
    /// The one pattern that says which files here are ours. Named rather than repeated because
    /// <see cref="Clear"/> deletes what it matches: the cache lives under a folder this class made, but
    /// a wrong glob there is the difference between clearing artwork and clearing a folder.
    /// </summary>
    private const string Glob = "*.img";

    private readonly EmbySession _session;
    private readonly string _directory;
    private long _maxBytes;

    // Images reserve only half the transport's existing 12 HTTP connection slots; these are request
    // execution slots as well (including HTTP/2), not a claim that the old transport was unlimited.
    internal const int DownloadConcurrency = 6;
    internal const int DownloadQueueCapacity = 48;
    internal const int DownloadDemandCapacity = 128;
    /// <summary>Bounded aggregate demand; one waiter leaving never cancels the others, zero demand does.</summary>
    private readonly SharedWork<byte[]?> _downloads = new(DownloadConcurrency, DownloadQueueCapacity, DownloadDemandCapacity);
    private readonly object _cacheGate = new();

    public EmbyImageStore(EmbySession session, string directory, long maxBytes = 0)
    {
        _session = session;
        _directory = directory;

        // 0 表示「照装机那个数来」。上限是设置里的一行了（<c>UiSettings.ImageCacheMegabytes</c>），所以这里不再
        // 写死一个 400 —— 写死两处，改了设置页那一处就会有人以为默认值也跟着变了。
        _maxBytes = maxBytes > 0 ? maxBytes : ImageCachePolicy.BudgetBytes(ImageCachePolicy.DefaultMegabytes);

        try { Directory.CreateDirectory(directory); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 图片下载仍能使用，后续写缓存时 AtomicFile 会再次尝试创建目录。
            Log.Warn(Category, "暂时无法创建图片缓存目录", error);
        }
    }

    public const string Primary = "Primary";
    public const string Backdrop = "Backdrop";
    public const string Thumb = "Thumb";

    /// <summary>
    /// The three kinds nothing used to ask for. Emby holds five artworks per item and sends every tag it
    /// has in <see cref="EmbyItem.ImageTags"/>, so these need no new field in a query — only somewhere in
    /// the UI to belong, which is what <see cref="ItemArtwork"/> decides.
    /// </summary>
    public const string Logo = "Logo";

    public const string Banner = "Banner";

    public const string Art = "Art";

    /// <summary>
    /// 光盘封面 —— 印在实体碟片上的那一面，多数服务器上这个条目一种都没有。
    /// <para>
    /// 它和其他几种不一样：<b>这一版没有任何一处界面画它</b>。「修改媒体封面图」那张面板（2026-09-13）按服务器
    /// 的五种图各给了一格，而它列在这里是因为面板要「这一种图有没有」问得出来 —— 一台装了刮削插件的服务器上
    /// 是有的，而列不出来的话用户就只能看着参考图上那一格在自己机器上不存在。服务器那边叫 <c>Disc</c>，和
    /// <c>Primary</c>、<c>Logo</c> 一样是它自己的字段名，不是我们起的。
    /// </para>
    /// </summary>
    public const string Disc = "Disc";

    /// <summary>
    /// The width to ask the server for a control <paramref name="controlWidth"/> pixels wide: twice
    /// over, so the picture survives a high-DPI screen and a little growth, rounded up to a step.
    /// <para>
    /// The step is what keeps the cache honest. The width is part of the file name, so without it every
    /// intermediate width of a window drag became its own copy of every poster — this machine's cache
    /// holds the same artwork at 27 different widths — and each new one was a fresh download. A step of
    /// 80 collapses those to eight without asking for much more than is needed.
    /// </para>
    /// </summary>
    public static int RequestWidth(int controlWidth) =>
        Math.Clamp((int)Math.Ceiling(Math.Max(1, controlWidth) * 2 / 80.0) * 80, 160, 1280);

    /// <summary>
    /// Which tag identifies <paramref name="imageType"/> on this item, or null when it has none of that
    /// kind. Public because the poster the shelves keep in memory is keyed by it: the tag is what makes
    /// artwork replaced on the server a different picture rather than the same one, and the memory cache
    /// has to agree with the disk cache about that or a changed poster never comes back.
    /// </summary>
    public static string? TagFor(EmbyItem item, string imageType) => imageType switch
    {
        Primary => item.PrimaryImageTag,
        Thumb => item.ThumbImageTag,
        Backdrop => item.BackdropImageTags.FirstOrDefault(),
        _ => item.ImageTags.TryGetValue(imageType, out var value) ? value : null
    };

    /// <summary>
    /// 图片接口该向哪个条目要这一张图。文件夹的封面借自子条目（<see cref="EmbyItem.PrimaryImageItemId"/>），
    /// 其余图种仍属于条目自己。
    /// </summary>
    public static string ImageItemId(EmbyItem item, string imageType) =>
        imageType == Primary && item.PrimaryImageItemId is { Length: > 0 } owner ? owner : item.Id;

    /// <summary>
    /// 服务器明说没有这一张（404）时返回 null；取不到（超时、连不上、5xx）时按
    /// <see cref="ImageCachePolicy.RetryDelay"/> 重试几趟，表走完仍失败就把异常交给调用方 —— 「没有」和
    /// 「没取到」必须是两种答案：前者才值得被卡片永久记住，后者过一会儿就该再问。
    /// </summary>
    public Task<byte[]?> GetAsync(EmbyItem item, string imageType, int width, CancellationToken cancellationToken) =>
        TagFor(item, imageType) is { } tag
            ? GetAsync(_session.Capture(item), ImageItemId(item, imageType), imageType, tag, width, cancellationToken)
            : Task.FromResult<byte[]?>(null);

    public EmbySessionScope? CaptureScope(EmbyItem? item = null) =>
        item?.Source ?? (_session.IsSignedIn ? _session.Capture() : null);

    public Task<byte[]?> GetAsync(string itemId, string imageType, string tag, int width, CancellationToken cancellationToken) =>
        GetAsync(_session.Capture(), itemId, imageType, tag, width, cancellationToken);

    public Task<byte[]?> GetAsync(EmbySessionScope scope, string itemId, string imageType, string tag, int width,
        CancellationToken cancellationToken) =>
        Fetch(
            scope,
            CacheKey(scope.Connection, itemId, imageType, tag, width),
            (client, token) => client.GetImageBytesAsync(itemId, imageType, tag, width, token),
            $"{itemId}/{imageType}",
            cancellationToken);

    /// <summary>
    /// 解码在调用上下文执行。明确坏数据只失效相同字节的那个键；模糊错误无损重取一次。
    /// 重取字节在解码成功之前不写入，失败/取消不会覆盖可能已经更新的缓存。
    /// </summary>
    public async Task<TImage?> GetDecodedAsync<TImage>(EmbySessionScope scope, string itemId, string imageType,
        string tag, int width, Func<byte[], Task<TImage?>> decode, CancellationToken cancellationToken)
        where TImage : class
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(decode);
        var bytes = await GetAsync(scope, itemId, imageType, tag, width, cancellationToken).ConfigureAwait(true);
        if (bytes is null || bytes.Length == 0) return null;
        var rejected = bytes;
        var key = CacheKey(scope.Connection, itemId, imageType, tag, width);
        var path = Path.Combine(_directory, key);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                scope.ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();
                NavigationTiming.Mark("decode-begin");
                var image = await decode(bytes).ConfigureAwait(true);
                NavigationTiming.Mark("decode-end");
                scope.ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();
                if (image is not null && (attempt > 0 || _recoveryBytes.TryGetValue(bytes, out _)))
                    await UpdateRejectedCacheAsync(scope, path, rejected, bytes, cancellationToken).ConfigureAwait(true);
                scope.ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();
                return image;
            }
            catch (Exception error) when (ImageDecodeFailure.CanRefetch(error))
            {
                scope.ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();
                if (ImageDecodeFailure.ProvesInvalidData(error))
                    await UpdateRejectedCacheAsync(scope, path, bytes, replacement: null, cancellationToken).ConfigureAwait(true);
                if (attempt > 0) throw;
            }

            scope.ThrowIfUnavailable();
            cancellationToken.ThrowIfCancellationRequested();
            // Bypass the rejected disk value, but use the same in-flight table as a normal cache miss.
            // A caller arriving after invalidation must join this download, not start a duplicate GET.
            // Canceling one caller cancels only its wait; recovery bytes are persisted after decoding.
            using var demand = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, scope.Lifetime);
            bytes = await _downloads.RunAsync(key, shared => DownloadAsync(scope,
                (client, token) => client.GetImageBytesAsync(itemId, imageType, tag, width, token),
                $"{itemId}/{imageType}", path, shared, persist: false), demand.Token).ConfigureAwait(true);
            scope.ThrowIfUnavailable();
            cancellationToken.ThrowIfCancellationRequested();
            if (bytes is null || bytes.Length == 0) return null;
        }
    }

    private Task UpdateRejectedCacheAsync(EmbySessionScope scope, string path, byte[] rejected,
        byte[]? replacement, CancellationToken cancellationToken) => Task.Run(() =>
    {
        lock (_cacheGate)
        {
            scope.ThrowIfUnavailable();
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // Coordinate our own writers; stale decodes cannot delete a newer value or overwrite it
                // with a delayed recovery. Missing paths may receive only a successfully decoded value.
                if (File.Exists(path))
                {
                    var current = File.ReadAllBytes(path);
                    if (!current.AsSpan().SequenceEqual(rejected)) return;
                    scope.ThrowIfUnavailable();
                    cancellationToken.ThrowIfCancellationRequested();
                    if (replacement is null) File.Delete(path);
                    else AtomicFile.WriteAllBytes(path, replacement);
                }
                else if (replacement is not null) AtomicFile.WriteAllBytes(path, replacement);
                if (replacement is not null) CountCachedDownload();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Log.Debug(Category, "图片缓存恢复无法更新文件，将保留原件");
            }
        }
    }, cancellationToken);

    /// <summary>
    /// The still for one chapter, for the seek bar's hover preview. Cached exactly like a poster,
    /// which matters more here than for artwork: scrubbing a long episode walks over every chapter
    /// and would otherwise re-download the same frames on every pass.
    /// </summary>
    public Task<byte[]?> GetChapterAsync(string itemId, int index, string? tag, int width, CancellationToken cancellationToken)
        => GetChapterAsync(_session.Capture(), itemId, index, tag, width, cancellationToken);

    public Task<byte[]?> GetChapterAsync(EmbySessionScope scope, string itemId, int index, string? tag, int width,
        CancellationToken cancellationToken)
    {
        return Fetch(
            scope,
            CacheKey(scope.Connection, itemId, $"Chapter{index}", tag ?? "untagged", width),
            (client, token) => client.GetChapterImageBytesAsync(itemId, index, tag, width, token),
            $"{itemId}/Chapter/{index}",
            cancellationToken);
    }

    private async Task<byte[]?> Fetch(
        EmbySessionScope scope,
        string key,
        Func<EmbyClient, CancellationToken, Task<byte[]>> download,
        string description,
        CancellationToken cancellationToken)
    {
        scope.ThrowIfUnavailable();
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.Combine(_directory, key);

        // A hit is a file read, and it used to be a synchronous one — on the UI thread, because that is
        // who asks. A screen of forty cards therefore stopped forty times waiting on the disk, which is
        // exactly the stutter a fast scroll showed. Off the thread, the scroll keeps moving.
        if (await ReadCachedAsync(path, cancellationToken).ConfigureAwait(false) is { } cached)
        {
            NavigationTiming.Mark("image-hit");
            // 看过一眼就把这张的时间戳往前推 —— 淘汰按的就是这个时间（见 Prune）。不这么做的话「最旧」说的是
            // 「最早下载的」，于是天天看的那部剧的海报因为下得早，会先于上个月下过一次再没碰过的那张被删掉。
            //
            // **扔到线程池上，不等它。** 这一路是界面线程在走（要图的是卡片），而上面那句 ReadCachedAsync 之所以
            // 是异步的，正是因为「一屏四十张卡片各停一次等磁盘」就是快速滚动时那一下卡顿。`ConfigureAwait(false)`
            // 多数时候会把这里挪到池线程上，可那只是多数：一次同步完成的读会让下面这几句原地跑在界面线程上。推时
            // 间戳只影响淘汰次序，屏上没有任何东西等它，所以让它自己去跑。
            scope.ThrowIfUnavailable();
            _ = Task.Run(() => Touch(path));
            return cached;
        }

        // Collapse duplicate requests: a fast scroll asks for the same poster repeatedly. The shared
        // download belongs to nobody, so a caller that walks away no longer empties the answer the
        // caller beside it was waiting for.
        using var demand = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, scope.Lifetime);
        NavigationTiming.Mark("image-download");
        var bytes = await _downloads
            .RunAsync(key, shared => DownloadAsync(scope, download, description, path, shared), demand.Token)
            .ConfigureAwait(false);
        scope.ThrowIfUnavailable();
        cancellationToken.ThrowIfCancellationRequested();
        return bytes;
    }

    private async Task<byte[]?> DownloadAsync(
        EmbySessionScope scope,
        Func<EmbyClient, CancellationToken, Task<byte[]>> download,
        string description,
        string path,
        CancellationToken cancellationToken,
        bool persist = true)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                // This is the aggregate demand token, never the first caller's token. Zero demand ends
                // HTTP and retry delays; the existing transport deadline/lifetime protection still applies.
                cancellationToken.ThrowIfCancellationRequested();
                scope.ThrowIfUnavailable();
                var bytes = await scope.ExecuteAsync(download, cancellationToken).ConfigureAwait(false);
                scope.ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();

                if (bytes.Length == 0) return null;

                // A large response can be the original animated artwork. Keep the bytes intact so
                // the card can decode the animation, including when it comes from the disk cache.
                if (bytes.Length > 512 * 1024)
                    Log.Debug(Category, $"图片未被服务器缩放（{description}，{bytes.Length / 1024} KB）");

                if (persist)
                {
                    lock (_cacheGate)
                    {
                        scope.ThrowIfUnavailable();
                        cancellationToken.ThrowIfCancellationRequested();
                        try { AtomicFile.WriteAllBytes(path, bytes); }
                        catch (Exception error) { Log.Warn(Category, "写入图片缓存失败", error); }
                    }
                }

                if (persist) CountCachedDownload();
                else _recoveryBytes.GetValue(bytes, static _ => new object());

                return bytes;
            }
            catch (EmbyApiException error) when (error.StatusCode == HttpStatusCode.NotFound)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // 服务器明说没有这一张。这是终局答案，重试一万次也是 404 —— 交回去让卡片记住「没有」。
                Log.Debug(Category, $"服务器没有这张图（{description}）");
                return null;
            }
            catch (EmbyApiException error)
            {
                // 其余的失败（超时、连不上、5xx）都只算「这一趟没取到」：先按表重试，救不回来才把失败交出去。
                // 不能像从前那样吞成 null —— 那会让等着的卡片把一次网络打嗝读成「服务器没有这张图」并永久记住，
                // 封面就一直是灰的。需求/身份取消直接退出；只有网络失败按原期限与重试表恢复。
                cancellationToken.ThrowIfCancellationRequested();
                if (ImageCachePolicy.RetryDelay(attempt) is not { } delay)
                {
                    Log.Debug(Category, $"获取图片失败（{description}，重试 {attempt} 趟后放弃）：{error.Message}");
                    throw;
                }

                Log.Debug(Category, $"获取图片失败（{description}，第 {attempt + 1} 趟）：{error.Message}，隔 {delay.TotalSeconds:0} 秒再试");
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void CountCachedDownload()
    {
        // 普通下载和成功恢复都遵守同一预算；缓存命中或未验证的新字节不计为一次写入。
        if (Interlocked.Increment(ref _sincePrune) < PruneEvery) return;
        Interlocked.Exchange(ref _sincePrune, 0);
        PruneInBackground();
    }

    private static async Task<byte[]?> ReadCachedAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(path)) return null;

            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            return bytes.Length > 0 ? bytes : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// 把这一张的时间戳推到现在，让 <see cref="Prune"/> 眼里的「最旧」真的是「最久没看过的」。
    /// <para>
    /// 写的是最后修改时间而不是最后访问时间：Windows 从 Vista 起默认关掉 NTFS 的最后访问时间更新
    /// （<c>NtfsDisableLastAccessUpdate</c>），所以那个字段在多数机器上根本不动 —— 拿它当依据的淘汰规则会退化成
    /// 「随便删」。
    /// </para>
    /// <para>
    /// **只在这一张确实旧了的时候才写**（<see cref="ImageCachePolicy.WorthTouching"/>）。每次命中都写一次的话，
    /// 一次快速滚动就是几十次元数据写入，而滚动正是最不该多花时间的地方；隔一段才推一次，「最久没看过」这个次序
    /// 照样成立，代价却几乎是零。
    /// </para>
    /// </summary>
    private static void Touch(string path)
    {
        try
        {
            if (!ImageCachePolicy.WorthTouching(File.GetLastWriteTimeUtc(path), DateTime.UtcNow)) return;

            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 推不动就算了：淘汰次序差一点点，而这条路上没有任何东西值得为它失败。
        }
    }

    /// <summary>磁盘和解码缓存共用的身份键；令牌轮换不换图，服务器路径及账号必须区分。</summary>
    public static string CacheKey(EmbyConnection connection, string itemId, string imageType, string tag, int width)
    {
        var identity = JsonSerializer.Serialize(new[]
        {
            connection.ApiBase.AbsoluteUri, connection.UserId, itemId, imageType, tag,
            width.ToString(System.Globalization.CultureInfo.InvariantCulture)
        });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity))) + ".img";
    }

    /// <summary>
    /// The budget <see cref="PruneInBackground"/> trims back to. Shown beside the measured size, because
    /// 「1.1 GB」 on its own does not tell anyone whether the cache is misbehaving or working as asked.
    /// </summary>
    public long MaxBytes => _maxBytes;

    /// <summary>
    /// 换一个磁盘上限。返回「真的换了没有」—— 调用方据此决定要不要马上清一次。
    /// <para>
    /// 上限现在是设置里的一行（<c>UiSettings.ImageCacheMegabytes</c>），而设置页开在另一个窗口里，所以这个数会在
    /// 程序跑着的时候变。**调小之后必须当场削一次**：不削，下一次清理要等再下载 200 张才轮到，而用户刚把 4 GB
    /// 拖到 200 MB，看见的是「设置了但没用」。
    /// </para>
    /// <para>
    /// 相等就返回 false 而不是照样清一遍：这一句会跟着每一次界面设置改动被喊到（<c>ShellPrefs</c> 带的是整份
    /// <c>UiSettings</c>，换主题、收侧边栏都会喊），而一趟目录枚举加删文件不该由「用户点了别的开关」触发。
    /// </para>
    /// </summary>
    public bool Retarget(long maxBytes)
    {
        if (maxBytes <= 0 || maxBytes == _maxBytes) return false;

        _maxBytes = maxBytes;
        return true;
    }

    /// <summary>
    /// 距离上一次清理又下载了多少张就再清一次。**清理从前只在开机跑一次** —— 一次会话里连着刷两小时媒体库，缓存
    /// 就一路涨过预算，要等下次启动才收得回来。
    /// <para>
    /// 按下载张数而不是按时间：涨得快是因为在下载，闲着的会话不需要一遍遍去数一个没变过的目录。200 张海报大约
    /// 十几兆，也就是两次清理之间最多超出这么多；代价是每 200 次下载多走一趟目录枚举。
    /// </para>
    /// </summary>
    private const int PruneEvery = 200;

    private int _sincePrune;

    /// <summary>Trims the oldest files when the cache grows past its budget. Fire-and-forget at startup.</summary>
    public void PruneInBackground()
    {
        // VSTHRD110 留在 warning 的代价：刻意的放手要显式写成丢弃（与 SharedWork 里 _ = ContinueWith
        // 同一惯用式），否则构建门禁会把这条真信号淹没在已知命中里。用户原话「把你建议装的装上吧」
        // 2026-09-29：随 Threading.Analyzers 引入治理，行为零变化。
        _ = Task.Run(Prune);
    }

    /// <summary>Off the UI thread: a full cache is thousands of files, and the answer is only a caption.</summary>
    public Task<ImageCacheUsage> MeasureAsync() => Task.Run(() => Measure(_directory));

    /// <summary>Off the UI thread, same reason, and it reports how many files actually went.</summary>
    public Task<int> ClearAsync() => Task.Run(() => Clear(_directory));

    /// <summary>
    /// What the cache in <paramref name="directory"/> is holding.
    /// <para>
    /// Static and directory-shaped, so it can be exercised without a session, a server or a window. The
    /// arithmetic is not the interesting part — the glob is, and the only thing that proves
    /// <see cref="Clear"/> deletes artwork rather than whatever else shares the folder is a test that
    /// puts something else in there first.
    /// </para>
    /// </summary>
    public static ImageCacheUsage Measure(string directory)
    {
        try
        {
            var files = new DirectoryInfo(directory).GetFiles(Glob);
            return new ImageCacheUsage(files.Length, files.Sum(file => file.Length));
        }
        catch (DirectoryNotFoundException)
        {
            return default;
        }
        catch (Exception error)
        {
            Log.Warn(Category, "统计图片缓存失败", error);
            return default;
        }
    }

    /// <summary>
    /// Deletes every cached image and returns how many went. A file the UI is still reading stays, which
    /// is why the count is returned rather than assumed: 「已清除 0 个文件」 is worth seeing.
    /// <para>
    /// Nothing needs to be told about this. A card already on screen holds a decoded bitmap and keeps
    /// drawing it, and the next request for anything else finds no file and downloads it again.
    /// </para>
    /// </summary>
    public static int Clear(string directory)
    {
        var removed = 0;
        try
        {
            foreach (var file in new DirectoryInfo(directory).GetFiles(Glob))
            {
                try
                {
                    file.Delete();
                    removed++;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // 只计成功删除的文件。
                }
            }

            Log.Info(Category, $"图片缓存已清除 {removed} 个文件");
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception error)
        {
            Log.Warn(Category, "清除图片缓存失败", error);
        }

        return removed;
    }

    private void Prune()
    {
        try
        {
            var files = new DirectoryInfo(_directory).GetFiles(Glob);
            var total = files.Sum(file => file.Length);
            if (total <= _maxBytes) return;

            // 删哪几张由 Core 那一句说（ImageCachePolicy.Evict）：最久没看过的先走，删到降回预算的八成为止。
            // 「最久没看过」靠的是命中时把时间戳往前推，见 Touch。
            var doomed = ImageCachePolicy.Evict(
                files.Select(file => (file.FullName, file.Length, file.LastWriteTimeUtc)),
                total,
                _maxBytes);

            var removed = 0;
            var freed = 0L;
            foreach (var (path, length) in doomed)
            {
                try
                {
                    File.Delete(path);
                    removed++;
                    freed += length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // 留待下次清理。
                }
            }

            Log.Info(Category,
                $"图片缓存已清理 {removed} 个文件，腾出 {freed / (1024 * 1024)} MB"
                    + $"（清理前 {total / (1024 * 1024)} MB，预算 {_maxBytes / (1024 * 1024)} MB）");
        }
        catch (Exception error)
        {
            Log.Warn(Category, "清理图片缓存失败", error);
        }
    }
}
