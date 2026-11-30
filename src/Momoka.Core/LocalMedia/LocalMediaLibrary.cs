using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Momoka.Infrastructure;

namespace Momoka.LocalMedia;

/// <summary>只从实际整理回执登记媒体；写入前落盘的防重记录不因重启或重新识别而解除。</summary>
public sealed class LocalMediaLibrary
{
    private readonly object _gate = new();
    private readonly Dictionary<string, LocalMediaLibraryEntry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Attempt> _attempts = new(StringComparer.Ordinal);
    // 已在库里、只是缺人物头像的条目：补写失败不升级成「待校正」，那一条本来就能播。
    private readonly HashSet<string> _upgradeOnly = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public LocalMediaLibrary(string filePath)
    {
        FilePath = LocalMediaFiles.FullPath(filePath);
        Document document;
        using (var files = new LocalMediaFiles())
        {
            files.Directories(Path.GetDirectoryName(FilePath)!, create: false);
            if (!LocalMediaFiles.Exists(FilePath)) return;
            using var stream = files.Read(FilePath);
            document = JsonSerializer.Deserialize<Document>(stream, JsonOptions)
                ?? throw new IOException("本地媒体库索引为空，未清空历史防重记录");
        }
        // Release index and directory handles before recovery atomically replaces the index.
        if (document.Version != 1) throw new IOException("本地媒体库索引版本不受支持，未清空历史防重记录");
        foreach (var entry in document.Entries)
        {
            if (string.IsNullOrWhiteSpace(entry.LibraryId) || entry.Id != Key(entry.LibraryId, entry.Source.Path))
                throw new IOException("本地媒体库索引身份无效，未清空历史防重记录");
            _entries.Add(entry.Id, entry with { Outputs = Array.AsReadOnly(entry.Outputs.ToArray()) });
        }
        foreach (var attempt in document.Attempts) _attempts.Add(Key(attempt.LibraryId, attempt.SourcePath), attempt);
        RecoverPendingDeletionsLocked();
    }

    public string FilePath { get; }
    public IReadOnlyList<LocalMediaLibraryEntry> Entries
    {
        get { lock (_gate) return Array.AsReadOnly(_entries.Values.OrderByDescending(entry => entry.AddedAt).ToArray()); }
    }
    public IReadOnlyList<LocalMediaLibraryIssue> Issues
    {
        get
        {
            lock (_gate) return Array.AsReadOnly(_attempts.Values.Where(attempt => attempt.Message.Length > 0)
                .Select(attempt => new LocalMediaLibraryIssue(attempt.LibraryId, attempt.SourcePath, attempt.Message, attempt.WriteAttempted, attempt.UpdatedAt)).ToArray());
        }
    }
    public event EventHandler? Changed;

    /// <summary>在用户确认前固定作品身份和源目录；不会修改索引、视频或元数据。</summary>
    public LocalMediaRemovalRequest PrepareRemoval(string libraryId, IReadOnlyList<LocalMediaLibraryEntry> confirmed,
        string? sourceRoot = null, bool deleteSourceFiles = false,
        LocalMediaRemovalScope scope = LocalMediaRemovalScope.Work)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryId);
        ArgumentNullException.ThrowIfNull(confirmed);
        if (confirmed.Count == 0) throw new ArgumentException("请选择要移出的作品。", nameof(confirmed));
        ValidateRemovalScope(scope, confirmed);
        var snapshots = new List<LocalMediaRemovalSnapshot>(confirmed.Count);
        lock (_gate)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? groupKey = null;
            foreach (var requested in confirmed)
            {
                if (!seen.Add(requested.Id) || requested.LibraryId != libraryId ||
                    !_entries.TryGetValue(requested.Id, out var current) || !current.IsInLibrary ||
                    !PathEquals(current.Source.Path, requested.Source.Path) || !SameRemovalIdentity(current, requested))
                    throw new InvalidOperationException("媒体库内容已变化，请重新选择后再移出。");
                var currentGroupKey = LocalMediaEntryArtwork.GroupKey(current);
                if (groupKey is not null && groupKey != currentGroupKey)
                    throw new InvalidOperationException("请选择同一部作品后再移出。");
                groupKey = currentGroupKey;
                var path = LocalMediaFiles.FullPath(current.Source.Path);
                var rootValue = string.IsNullOrWhiteSpace(current.Source.RootPath) ? sourceRoot : current.Source.RootPath;
                if (string.IsNullOrWhiteSpace(rootValue)) throw new IOException("媒体库目录信息缺失，请重新扫描后再移出。");
                var root = LocalMediaFiles.FullPath(rootValue);
                if (!string.IsNullOrWhiteSpace(sourceRoot) && !PathEquals(root, LocalMediaFiles.FullPath(sourceRoot)))
                    throw new IOException("媒体文件所属目录与当前媒体库不一致，已拒绝移出。");
                if (!IsWithin(path, root))
                    throw new IOException("媒体文件不在对应媒体库目录内，已拒绝移出。");
                LocalMediaFileIdentity? identity = deleteSourceFiles ? LocalMediaFiles.CaptureForDeletion(path, root) : null;
                snapshots.Add(new(current.Id, path, root, identity));
            }
            ValidateRemovalScope(scope, confirmed.Select(entry => _entries[entry.Id]).ToArray());
            if (scope == LocalMediaRemovalScope.Work)
            {
                var actual = _entries.Values.Where(entry => entry.LibraryId == libraryId && entry.IsInLibrary
                    && LocalMediaEntryArtwork.GroupKey(entry) == groupKey).Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
                if (!actual.SetEquals(seen)) throw new InvalidOperationException("作品内容已变化，请重新选择后再移出。");
            }
        }
        var entries = confirmed.Select(entry => string.IsNullOrWhiteSpace(entry.Source.RootPath) && !string.IsNullOrWhiteSpace(sourceRoot)
            ? entry with { Source = entry.Source with { RootPath = LocalMediaFiles.FullPath(sourceRoot) } }
            : entry).ToArray();
        return new(libraryId, entries, snapshots.ToArray(), deleteSourceFiles, scope);
    }

    /// <summary>执行已确认的媒体库移出。视频和元数据均保留；空消息防重记录阻止原文件被自动重新加入。</summary>
    public LocalMediaRemovalResult Remove(LocalMediaRemovalRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.DeleteSourceFiles) throw new InvalidOperationException("此请求包含永久删除操作，请使用文件删除执行入口。");
        if (request.Entries.Count == 0 || request.Entries.Count != request.Snapshots.Count)
            throw new InvalidOperationException("移出请求无效，请重新选择。");
        var snapshots = request.Snapshots.ToDictionary(item => item.EntryId, StringComparer.Ordinal);
        var removed = new List<LocalMediaLibraryEntry>(request.Entries.Count);
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var requested in request.Entries)
            {
                if (requested.LibraryId != request.LibraryId || !_entries.TryGetValue(requested.Id, out var current)
                    || !current.IsInLibrary || !PathEquals(current.Source.Path, requested.Source.Path) || !SameRemovalIdentity(current, requested))
                    throw new InvalidOperationException("媒体库内容已变化，请重新选择后再移出。");
                if (!snapshots.TryGetValue(requested.Id, out var snapshot)
                    || !PathEquals(snapshot.SourcePath, current.Source.Path)
                    || !IsWithin(LocalMediaFiles.FullPath(current.Source.Path), snapshot.RootPath)
                    || !string.IsNullOrWhiteSpace(current.Source.RootPath) && !PathEquals(current.Source.RootPath, snapshot.RootPath))
                    throw new IOException("媒体库内容或目录已变化，请重新选择后再移出。");
            }
            ValidateRemovalScope(request.Scope, request.Entries.Select(entry => _entries[entry.Id]).ToArray());
            var groupKey = LocalMediaEntryArtwork.GroupKey(_entries[request.Entries[0].Id]);
            if (request.Entries.Any(entry => LocalMediaEntryArtwork.GroupKey(_entries[entry.Id]) != groupKey))
                throw new InvalidOperationException("移出请求包含多个作品，请重新选择。");
            if (request.Scope == LocalMediaRemovalScope.Work)
            {
                var actual = _entries.Values.Where(entry => entry.LibraryId == request.LibraryId && entry.IsInLibrary
                    && LocalMediaEntryArtwork.GroupKey(entry) == groupKey).Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
                if (!actual.SetEquals(request.Entries.Select(entry => entry.Id)))
                    throw new InvalidOperationException("作品内容已变化，请重新选择后再移出。");
            }

            var previousAttempts = new Dictionary<string, Attempt?>(StringComparer.Ordinal);
            var upgraded = new HashSet<string>(StringComparer.Ordinal);
            foreach (var requested in request.Entries)
            {
                var current = _entries[requested.Id];
                var key = Key(request.LibraryId, current.Source.Path);
                previousAttempts[key] = _attempts.GetValueOrDefault(key);
                if (_upgradeOnly.Remove(key)) upgraded.Add(key);
                _entries.Remove(current.Id);
                _attempts[key] = new(request.LibraryId, current.Source.Path, current.TargetPath, true, "", DateTimeOffset.UtcNow);
                removed.Add(current);
            }
            try { SaveLocked(); }
            catch
            {
                foreach (var current in removed)
                {
                    var key = Key(request.LibraryId, current.Source.Path);
                    _entries[current.Id] = current;
                    if (previousAttempts[key] is { } attempt) _attempts[key] = attempt;
                    else _attempts.Remove(key);
                    if (upgraded.Contains(key)) _upgradeOnly.Add(key);
                }
                throw new IOException("索引未保存，作品仍留在媒体库中。");
            }
        }
        Notify();
        return new(removed.Select(entry => new LocalMediaRemovalItemResult(entry.Id, entry.Source.Path, true,
            "已从媒体库移出；视频和元数据均保留")).ToArray());
    }

    /// <summary>永久删除用户确认的源视频，并从本机索引移除；NFO、海报和其他元数据不动。</summary>
    public LocalMediaFileDeletionResult DeleteSourceFiles(LocalMediaRemovalRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.DeleteSourceFiles || request.Entries.Count == 0 || request.Entries.Count != request.Snapshots.Count)
            throw new InvalidOperationException("文件删除请求无效，请重新选择后确认。");
        var snapshots = request.Snapshots.ToDictionary(item => item.EntryId, StringComparer.Ordinal);
        var results = new List<LocalMediaFileDeletionItemResult>(request.Entries.Count);
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateRemovalGroupLocked(request, snapshots, requireIdentity: true);
            foreach (var requested in request.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var current = _entries[requested.Id];
                var snapshot = snapshots[requested.Id];
                var key = Key(request.LibraryId, current.Source.Path);
                var prior = _attempts.GetValueOrDefault(key);
                _attempts[key] = new(request.LibraryId, current.Source.Path, current.TargetPath, true,
                    "视频文件删除结果待核对", DateTimeOffset.UtcNow, DeletePending: true,
                    PendingRootPath: snapshot.RootPath);
                try { SaveLocked(); }
                catch
                {
                    RestoreAttempt(key, prior);
                    results.Add(new(current.Id, current.Source.Path, false, false, "删除前无法保存索引状态；视频文件未删除。"));
                    continue;
                }

                try
                {
                    LocalMediaFiles.DeleteForDeletion(current.Source.Path, snapshot.RootPath,
                        snapshot.FileIdentity ?? throw new IOException("确认时未记录视频身份，已拒绝删除。"));
                }
                catch (Exception error)
                {
                    RestoreAttempt(key, prior);
                    try { SaveLocked(); }
                    catch { /* 原有索引状态仍在内存；错误结果明确保留条目。 */ }
                    results.Add(new(current.Id, current.Source.Path, false, false, SafeMessage(error.Message)));
                    continue;
                }

                _entries.Remove(current.Id);
                _attempts[key] = _attempts[key] with { Message = "", DeletePending = true, UpdatedAt = DateTimeOffset.UtcNow };
                try
                {
                    // 先持久化条目移除，再清理恢复标记；崩溃时不会把已删视频当成仍在库内。
                    SaveLocked();
                    _attempts[key] = _attempts[key] with { DeletePending = false, UpdatedAt = DateTimeOffset.UtcNow };
                    SaveLocked();
                    results.Add(new(current.Id, current.Source.Path, true, true, "视频文件已永久删除；NFO、海报和其他元数据已保留。"));
                }
                catch (Exception error)
                {
                    results.Add(new(current.Id, current.Source.Path, true, false,
                        "视频文件已删除，但索引未能完全同步；请刷新或重启应用核对。" + SafeMessage(error.Message)));
                }
            }
        }
        Notify();
        return new(results);
    }

    private void ValidateRemovalGroupLocked(LocalMediaRemovalRequest request,
        IReadOnlyDictionary<string, LocalMediaRemovalSnapshot> snapshots, bool requireIdentity)
    {
        foreach (var requested in request.Entries)
        {
            if (requested.LibraryId != request.LibraryId || !_entries.TryGetValue(requested.Id, out var current)
                || !current.IsInLibrary || !PathEquals(current.Source.Path, requested.Source.Path) || !SameRemovalIdentity(current, requested))
                throw new InvalidOperationException("媒体库内容已变化，请重新选择后再删除。");
            if (!snapshots.TryGetValue(requested.Id, out var snapshot)
                || !PathEquals(snapshot.SourcePath, current.Source.Path)
                || !IsWithin(LocalMediaFiles.FullPath(current.Source.Path), snapshot.RootPath)
                || !string.IsNullOrWhiteSpace(current.Source.RootPath) && !PathEquals(current.Source.RootPath, snapshot.RootPath)
                || requireIdentity && snapshot.FileIdentity is null)
                throw new IOException("媒体库内容、目录或视频身份已变化，请重新选择后再删除。");
        }
        ValidateRemovalScope(request.Scope, request.Entries.Select(entry => _entries[entry.Id]).ToArray());
        var groupKey = LocalMediaEntryArtwork.GroupKey(_entries[request.Entries[0].Id]);
        if (request.Entries.Any(entry => LocalMediaEntryArtwork.GroupKey(_entries[entry.Id]) != groupKey))
            throw new InvalidOperationException("删除请求包含多个作品，请重新选择。");
        if (request.Scope == LocalMediaRemovalScope.Work)
        {
            var actual = _entries.Values.Where(entry => entry.LibraryId == request.LibraryId && entry.IsInLibrary
                && LocalMediaEntryArtwork.GroupKey(entry) == groupKey).Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
            if (!actual.SetEquals(request.Entries.Select(entry => entry.Id)))
                throw new InvalidOperationException("作品内容已变化，请重新选择后再删除。");
        }
    }

    private static void ValidateRemovalScope(LocalMediaRemovalScope scope, IReadOnlyList<LocalMediaLibraryEntry> entries)
    {
        if (scope == LocalMediaRemovalScope.Work) return;
        if (scope != LocalMediaRemovalScope.Episode || entries.Count != 1 || !IsEpisode(entries[0]))
            throw new InvalidOperationException("单集操作必须明确选择一个已入库的剧集文件。");
    }

    private static bool IsEpisode(LocalMediaLibraryEntry entry) => entry.IsInLibrary
        && entry.Metadata.MediaType == LocalMediaType.Episode && entry.Metadata.Season is >= 0 && entry.Metadata.Episode is > 0;

    private static bool SameRemovalIdentity(LocalMediaLibraryEntry current, LocalMediaLibraryEntry requested) =>
        LocalMediaEntryArtwork.GroupKey(current) == LocalMediaEntryArtwork.GroupKey(requested)
        && current.Metadata.MediaType == requested.Metadata.MediaType && current.Metadata.Season == requested.Metadata.Season
        && current.Metadata.Episode == requested.Metadata.Episode && current.Metadata.EpisodeId == requested.Metadata.EpisodeId;

    private void RestoreAttempt(string key, Attempt? prior)
    {
        if (prior is null) _attempts.Remove(key);
        else _attempts[key] = prior;
    }

    private void RecoverPendingDeletionsLocked()
    {
        var pending = _attempts.Where(pair => pair.Value.DeletePending).ToArray();
        if (pending.Length == 0) return;
        var changed = false;
        foreach (var (key, attempt) in pending)
        {
            var entryKey = Key(attempt.LibraryId, attempt.SourcePath);
            if (_entries.TryGetValue(entryKey, out var entry))
            {
                var root = string.IsNullOrWhiteSpace(entry.Source.RootPath) ? attempt.PendingRootPath : entry.Source.RootPath;
                if (root.Length == 0) continue;
                try { root = LocalMediaFiles.FullPath(root); }
                catch (IOException) { continue; } // 离线或失效共享保持待核对状态。
                if (!Directory.Exists(root)) continue;
                var exists = ExistingFileState(attempt.SourcePath);
                if (exists is null) continue;
                if (exists.Value) continue; // 同路径仍有文件，无法证明它就是删除前那一份。
                _entries.Remove(entryKey);
            }
            else if (ExistingFileState(attempt.SourcePath) is not false)
            {
                // 没有索引条目但路径仍存在（或暂时不可读）时，也无法证明
                // 删除的是原文件；保留待核对标记，禁止自动重新入库。
                continue;
            }
            _attempts[key] = attempt with { DeletePending = false, Message = "", UpdatedAt = DateTimeOffset.UtcNow };
            changed = true;
        }
        if (changed) SaveLocked();
    }

    private static bool? ExistingFileState(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (UnauthorizedAccessException) { return null; }
        catch (IOException) { return null; }
    }

    public async Task<LocalMediaResult> ExecuteAsync(string libraryId, LocalMediaPlan plan,
        Func<string, CancellationToken, Task<byte[]>> imageFetch, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryId);
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();
        var key = Key(libraryId, plan.Source.Path);
        lock (_gate)
        {
            if (WasAttemptedLocked(libraryId, plan.Source.Path, allowRecognitionRetry: true))
                return new([new(plan.VideoPath, LocalMediaOutputKind.Video, false, "此媒体库已尝试入库该文件，请先核对原结果，未重复写入")], false);
            _attempts[key] = new(libraryId, plan.Source.Path, plan.VideoPath, true, "入库已提交，完成状态待核对", DateTimeOffset.UtcNow);
            SaveLocked();
        }
        LocalMediaResult result;
        try { result = await LocalMediaOrganizer.ExecuteAsync(plan, imageFetch, cancellationToken).ConfigureAwait(false); }
        catch (Exception error)
        {
            lock (_gate)
            {
                _attempts[key] = _attempts[key] with { Message = "整理结果不明，请核对目标后手动处理。" + SafeMessage(error.Message) };
                SaveLocked();
            }
            Notify();
            throw;
        }
        lock (_gate)
        {
            _upgradeOnly.Remove(key);
            if (result.Cancelled && result.Items.Count == 0) _attempts.Remove(key);
            else
            {
                var video = result.Items.Any(item => item.Kind == LocalMediaOutputKind.Video && item.Success &&
                    PathEquals(item.Path, plan.VideoPath)) && File.Exists(plan.VideoPath);
                var nfoKind = plan.Metadata.MediaType == LocalMediaType.Movie ? LocalMediaOutputKind.MovieNfo : LocalMediaOutputKind.EpisodeNfo;
                var nfo = plan.Sidecars.Single(item => item.Kind == nfoKind);
                var inLibrary = video && result.Items.Any(item => item.Kind == nfoKind && item.Success && PathEquals(item.Path, nfo.Path)) && File.Exists(nfo.Path);
                if (video)
                {
                    // 重试补写会用这一轮的新元数据重建条目；已看与收藏是用户状态，必须跟着走。
                    _entries.TryGetValue(key, out var prior);
                    _entries[key] = new(key, libraryId, plan.Source, plan.VideoPath, WithoutRemoteUrls(plan.Metadata),
                        Array.AsReadOnly(result.Items.Select(item => item with { Message = SafeMessage(item.Message) }).ToArray()),
                        DateTimeOffset.UtcNow, inLibrary, inLibrary && result.Success)
                    {
                        Watched = prior?.Watched ?? false,
                        Favorite = prior?.Favorite ?? false
                    };
                }
                _attempts[key] = _attempts[key] with
                {
                    Message = result.Success ? "" : result.Cancelled ? "已取消后续入库，请核对已完成项，未自动重试"
                        : "入库部分失败或未完成，请核对目标后手动处理，未自动重试",
                    UpdatedAt = DateTimeOffset.UtcNow
                };
            }
            SaveLocked();
        }
        Notify();
        return result;
    }

    internal bool WasAttempted(string libraryId, string path)
    { lock (_gate) return WasAttemptedLocked(libraryId, path, allowRecognitionRetry: false); }

    /// <summary>手动重扫可重新识别失败的文件，但跳过已经开始写入或从库移出的文件。</summary>
    internal bool HasWriteAttempt(string libraryId, string path)
    {
        lock (_gate) return _attempts.Values.Any(attempt => attempt.LibraryId == libraryId && attempt.WriteAttempted
            && (PathEquals(attempt.SourcePath, path) || attempt.TargetPath.Length > 0 && PathEquals(attempt.TargetPath, path)));
    }

    private bool WasAttemptedLocked(string libraryId, string path, bool allowRecognitionRetry) =>
        _attempts.Values.Any(attempt => attempt.LibraryId == libraryId && (!allowRecognitionRetry || attempt.WriteAttempted) &&
            (PathEquals(attempt.SourcePath, path) || attempt.TargetPath.Length > 0 && PathEquals(attempt.TargetPath, path)));

    internal void RecognitionFailed(string libraryId, string path, string message)
    {
        lock (_gate)
        {
            var key = Key(libraryId, path);
            if (_attempts.TryGetValue(key, out var prior) && prior.WriteAttempted) return;
            var upgrade = _upgradeOnly.Remove(key);
            _attempts[key] = new(libraryId, path, "", false,
                upgrade ? "" : "待校正：" + SafeMessage(message), DateTimeOffset.UtcNow);
            SaveLocked();
        }
        Notify();
    }

    /// <summary>
    /// 上一版取图会把 TMDB 的 WebP 当成后缀不符拒写。这一版启动时自动放开这类条目一次，
    /// 让它们补上海报与背景图；其他失败仍留给用户按「重试未完成项」，不在后台反复打网络。
    /// </summary>
    internal void RetryBrokenArtwork(string libraryId)
    {
        lock (_gate)
        {
            var broken = _entries.Values
                .Where(entry => entry.LibraryId == libraryId && !IsDeletePendingLocked(entry.Id)
                    && !entry.Complete && entry.Outputs.Any(output =>
                    !output.Success && output.Kind is LocalMediaOutputKind.Poster or LocalMediaOutputKind.Backdrop or LocalMediaOutputKind.EpisodeImage
                    && output.Message.Contains("实际格式与预览目标后缀不一致", StringComparison.Ordinal)))
                .Select(entry => entry.Source.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (broken.Count == 0) return;
            var keys = _attempts
                .Where(pair => pair.Value.LibraryId == libraryId && !pair.Value.DeletePending && broken.Contains(pair.Value.SourcePath))
                .Select(pair => pair.Key)
                .ToArray();
            if (keys.Length == 0) return;
            foreach (var key in keys) _attempts.Remove(key);
            SaveLocked();
        }
        Notify();
    }

    /// <summary>
    /// 上一版只存了姓名和角色、没有 TMDB 人物编号与头像。启动时把这些条目放开一次，
    /// 让监控重新识别一遍并把头像补进元数据目录；补过之后人物带上编号，不会再放开。
    /// 只在 TMDB 识别方式下调用 —— MoviePilot 拿不到编号，放开也没用。
    /// </summary>
    internal void RetryMissingPeople(string libraryId)
    {
        lock (_gate)
        {
            var outdated = _entries.Values
                .Where(entry => entry.LibraryId == libraryId && !IsDeletePendingLocked(entry.Id)
                    && entry.Metadata.MediaSource is "themoviedb" or "tmdb"
                    && entry.Metadata.People.Any(person => person.Id.Length == 0))
                .Select(entry => entry.Source.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (outdated.Count == 0) return;
            foreach (var path in outdated) _upgradeOnly.Add(Key(libraryId, path));
            var keys = _attempts
                .Where(pair => pair.Value.LibraryId == libraryId && !pair.Value.DeletePending && outdated.Contains(pair.Value.SourcePath))
                .Select(pair => pair.Key)
                .ToArray();
            if (keys.Length == 0) return;
            foreach (var key in keys) _attempts.Remove(key);
            SaveLocked();
        }
        Notify();
    }

    /// <summary>
    /// 本机已看/收藏：默认按作品分组；明确单集编号时只改该集。只动本地索引，不碰任何服务器状态。
    /// </summary>
    internal bool SetUserState(string libraryId, string groupKey, bool? watched, bool? favorite, string? episodeEntryId = null)
    {
        if (string.IsNullOrWhiteSpace(libraryId) || string.IsNullOrWhiteSpace(groupKey)) return false;
        var updated = false;
        lock (_gate)
        {
            if (episodeEntryId is not null && (!_entries.TryGetValue(episodeEntryId, out var episode)
                || episode.LibraryId != libraryId || LocalMediaEntryArtwork.GroupKey(episode) != groupKey || !IsEpisode(episode)))
                return false;
            foreach (var pair in _entries.Where(pair => pair.Value.LibraryId == libraryId
                && (episodeEntryId is null || pair.Key == episodeEntryId)
                && string.Equals(LocalMediaEntryArtwork.GroupKey(pair.Value), groupKey, StringComparison.Ordinal)).ToArray())
            {
                var entry = pair.Value;
                _entries[pair.Key] = entry with
                {
                    Watched = watched ?? entry.Watched,
                    Favorite = favorite ?? entry.Favorite
                };
                updated = true;
            }
            if (updated) SaveLocked();
        }
        if (updated) Notify();
        return updated;
    }

    internal void RetryRecognition(string libraryId)
    {
        lock (_gate)
        {
            var keys = _attempts.Where(pair => pair.Value.LibraryId == libraryId && !pair.Value.WriteAttempted).Select(pair => pair.Key).ToArray();
            if (keys.Length == 0) return;
            foreach (var key in keys) _attempts.Remove(key);
            SaveLocked();
        }
        Notify();
    }

    /// <summary>
    /// 用户明确要求重试「已入库但附属文件未完成」的条目：只放开这些条目的防重记录，让下一轮扫描
    /// 重新识别并补写缺失的海报、剧照或 NFO；已经写好的同作品 NFO 由组织器核对身份后复用，不覆盖。
    /// </summary>
    internal void RetryIncomplete(string libraryId)
    {
        lock (_gate)
        {
            var incomplete = _entries.Values
                .Where(entry => entry.LibraryId == libraryId && !IsDeletePendingLocked(entry.Id) && !entry.Complete)
                .Select(entry => entry.Source.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (incomplete.Count == 0) return;
            var keys = _attempts
                .Where(pair => pair.Value.LibraryId == libraryId && !pair.Value.DeletePending && incomplete.Contains(pair.Value.SourcePath))
                .Select(pair => pair.Key)
                .ToArray();
            if (keys.Length == 0) return;
            foreach (var key in keys) _attempts.Remove(key);
            SaveLocked();
        }
        Notify();
    }

    // 迁移补齐或人工重试都不能解除删除结果未知项；只有恢复流程可核对并清除此标记。
    private bool IsDeletePendingLocked(string key) => _attempts.TryGetValue(key, out var attempt) && attempt.DeletePending;

    private void SaveLocked()
    {
        using var files = new LocalMediaFiles();
        files.Directories(Path.GetDirectoryName(FilePath)!, create: true);
        if (LocalMediaFiles.Exists(FilePath)) LocalMediaFiles.RequirePlain(FilePath, directory: false);
        var document = new Document { Entries = _entries.Values.ToList(), Attempts = _attempts.Values.ToList() };
        files.Recheck();
        AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(document, JsonOptions), new UTF8Encoding(false));
    }

    private void Notify()
    {
        if (Changed is not { } handlers) return;
        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            try { handler(this, EventArgs.Empty); }
            catch (Exception) { /* Presentation failure cannot replay a write. */ }
        }
    }

    private static LocalMediaMetadata WithoutRemoteUrls(LocalMediaMetadata metadata) => metadata with
    {
        PosterUrl = "",
        BackdropUrl = "",
        EpisodeImageUrl = "",
        People = metadata.People.Select(person => person with { ImageUrl = "" }).ToArray()
    };
    internal static string SafeMessage(string message) => Regex.Replace(message, @"https?://[^\s<>""']+", "[图片或服务地址]", RegexOptions.IgnoreCase);
    private static bool PathEquals(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    internal static bool IsWithin(string path, string root)
    {
        if (PathEquals(path, root)) return true;
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
    private static string Key(string libraryId, string path) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(libraryId + "\n" + path.ToUpperInvariant())));

    private sealed class Document
    {
        public int Version { get; set; } = 1;
        public List<LocalMediaLibraryEntry> Entries { get; set; } = [];
        public List<Attempt> Attempts { get; set; } = [];
    }
    // 字段名沿用旧索引的 TargetPath，读回旧文件的 Attempt 时不会得到 null；它现在记录的是原地入库的视频路径。
    private sealed record Attempt(string LibraryId, string SourcePath, string TargetPath, bool WriteAttempted, string Message,
        DateTimeOffset UpdatedAt, bool DeletePending = false, string PendingRootPath = "");
}
