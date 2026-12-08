using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Momoka.Infrastructure;

namespace Momoka.LocalMedia;

/// <summary>只从实际整理回执登记媒体；写入前落盘的防重记录不因重启或重新识别而解除。</summary>
public sealed class LocalMediaLibrary
{
    private readonly object _gate = new();
    private readonly Dictionary<string, LocalMediaLibraryEntry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Attempt> _attempts = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private const string PendingWrite = "入库已提交，完成状态待核对";

    public LocalMediaLibrary(string filePath)
    {
        FilePath = filePath;
        try
        {
            FilePath = LocalMediaFiles.FullPath(filePath);
            Load();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            _entries.Clear();
            _attempts.Clear();
            LoadError = "无法读取本地媒体库索引。原文件已保留，请检查索引或还原备份后重启 Momoka。";
        }
    }

    private void Load()
    {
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
        if (document.Version != 1 || document.Entries is null || document.Attempts is null)
            throw new IOException("本地媒体库索引格式无效");
        foreach (var entry in document.Entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.LibraryId) || entry.Source is null ||
                string.IsNullOrWhiteSpace(entry.Source.Path) || entry.Source.RootPath is null || entry.TargetPath is null ||
                !HasReadableMetadata(entry.Metadata) ||
                entry.Outputs is null || entry.Outputs.Any(output => output is null || output.Path is null || output.Message is null) ||
                entry.Id != Key(entry.LibraryId, entry.Source.Path))
                throw new IOException("本地媒体库索引身份无效");
            _entries.Add(entry.Id, entry with { Outputs = Array.AsReadOnly(entry.Outputs.ToArray()) });
        }
        foreach (var attempt in document.Attempts)
        {
            if (attempt is null || string.IsNullOrWhiteSpace(attempt.LibraryId) || string.IsNullOrWhiteSpace(attempt.SourcePath) ||
                attempt.TargetPath is null || attempt.Message is null || attempt.PendingRootPath is null)
                throw new IOException("本地媒体库索引回执无效");
            _attempts.Add(Key(attempt.LibraryId, attempt.SourcePath), attempt);
        }
        RecoverPendingDeletionsLocked();
    }

    private static bool HasReadableMetadata(LocalMediaMetadata? metadata) =>
        metadata is
        {
            Title.Length: > 0, MediaSource.Length: > 0, MediaId.Length: > 0, Overview: not null,
            EpisodeId: not null, EpisodeTitle: not null, EpisodeOverview: not null,
            PosterUrl: not null, BackdropUrl: not null, EpisodeImageUrl: not null, Tagline: not null,
            Genres: not null, Studios: not null, People: not null
        }
        && Enum.IsDefined(metadata.MediaType)
        && metadata.Genres.All(genre => genre is not null) && metadata.Studios.All(studio => studio is not null)
        && metadata.People.All(person => person is { Name: not null, Role: not null, Id: not null, ImageUrl: not null, ImagePath: not null });

    public string FilePath { get; }
    public string LoadError { get; } = "";

    private void EnsureAvailable()
    {
        if (LoadError.Length > 0) throw new IOException(LoadError);
    }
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
        EnsureAvailable();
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
                var rootValue = string.IsNullOrWhiteSpace(sourceRoot) ? current.Source.RootPath : sourceRoot;
                if (string.IsNullOrWhiteSpace(rootValue)) throw new IOException("媒体库目录信息缺失，请重新扫描后再移出。");
                var root = LocalMediaFiles.FullPath(rootValue);
                if (!IsWithin(path, root))
                    throw new IOException("媒体文件不在对应媒体库目录内，已拒绝移出。");
                LocalMediaFileIdentity? identity = deleteSourceFiles ? LocalMediaFiles.CaptureForDeletion(path, root) : null;
                snapshots.Add(new(current.Id, path, root, identity));
            }
            ValidateRemovalScope(scope, confirmed.Select(entry => _entries[entry.Id]).ToArray());
            if (scope == LocalMediaRemovalScope.Work)
            {
                var root = snapshots[0].RootPath;
                var actual = _entries.Values.Where(entry => entry.LibraryId == libraryId && entry.IsInLibrary
                    && BelongsToRoot(entry, root) && LocalMediaEntryArtwork.GroupKey(entry) == groupKey)
                    .Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
                if (!actual.SetEquals(seen)) throw new InvalidOperationException("作品内容已变化，请重新选择后再移出。");
            }
        }
        var entries = confirmed.Select((entry, index) =>
            entry with { Source = entry.Source with { RootPath = snapshots[index].RootPath } }).ToArray();
        return new(libraryId, entries, snapshots.ToArray(), deleteSourceFiles, scope);
    }

    /// <summary>执行已确认的媒体库移出。视频和元数据均保留；空消息防重记录阻止原文件被自动重新加入。</summary>
    public LocalMediaRemovalResult Remove(LocalMediaRemovalRequest request, CancellationToken cancellationToken = default)
    {
        EnsureAvailable();
        ArgumentNullException.ThrowIfNull(request);
        if (request.DeleteSourceFiles) throw new InvalidOperationException("此请求包含永久删除操作，请使用文件删除执行入口。");
        if (request.Entries.Count == 0 || request.Entries.Count != request.Snapshots.Count)
            throw new InvalidOperationException("移出请求无效，请重新选择。");
        var snapshots = request.Snapshots.ToDictionary(item => item.EntryId, StringComparer.Ordinal);
        var removed = new List<LocalMediaLibraryEntry>(request.Entries.Count);
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateRemovalGroupLocked(request, snapshots, requireIdentity: false);

            var previousAttempts = new Dictionary<string, Attempt?>(StringComparer.Ordinal);
            foreach (var requested in request.Entries)
            {
                var current = _entries[requested.Id];
                var key = Key(request.LibraryId, current.Source.Path);
                previousAttempts[key] = _attempts.GetValueOrDefault(key);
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
        EnsureAvailable();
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
        if (!snapshots.TryGetValue(request.Entries[0].Id, out var first))
            throw new IOException("媒体库目录已变化，请重新选择后确认。");
        foreach (var requested in request.Entries)
        {
            if (requested.LibraryId != request.LibraryId || !_entries.TryGetValue(requested.Id, out var current)
                || !current.IsInLibrary || !PathEquals(current.Source.Path, requested.Source.Path) || !SameRemovalIdentity(current, requested))
                throw new InvalidOperationException("媒体库内容已变化，请重新选择后确认。");
            if (!snapshots.TryGetValue(requested.Id, out var snapshot)
                || !PathEquals(snapshot.SourcePath, current.Source.Path)
                || !PathEquals(first.RootPath, snapshot.RootPath)
                || !BelongsToRoot(current, snapshot.RootPath)
                || requireIdentity && snapshot.FileIdentity is null)
                throw new IOException("媒体库内容、目录或视频身份已变化，请重新选择后确认。");
        }
        ValidateRemovalScope(request.Scope, request.Entries.Select(entry => _entries[entry.Id]).ToArray());
        var groupKey = LocalMediaEntryArtwork.GroupKey(_entries[request.Entries[0].Id]);
        if (request.Entries.Any(entry => LocalMediaEntryArtwork.GroupKey(_entries[entry.Id]) != groupKey))
            throw new InvalidOperationException("请求包含多个作品，请重新选择。");
        if (request.Scope == LocalMediaRemovalScope.Work)
        {
            var actual = _entries.Values.Where(entry => entry.LibraryId == request.LibraryId && entry.IsInLibrary
                && BelongsToRoot(entry, first.RootPath) && LocalMediaEntryArtwork.GroupKey(entry) == groupKey)
                .Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
            if (!actual.SetEquals(request.Entries.Select(entry => entry.Id)))
                throw new InvalidOperationException("作品内容已变化，请重新选择后确认。");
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
                var root = string.IsNullOrWhiteSpace(attempt.PendingRootPath) ? entry.Source.RootPath : attempt.PendingRootPath;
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

    public Task<LocalMediaResult> ExecuteAsync(string libraryId, LocalMediaPlan plan,
        Func<string, CancellationToken, Task<byte[]>> imageFetch, CancellationToken cancellationToken)
        => ExecuteAsync(libraryId, plan, imageFetch, cancellationToken, retry: null);

    internal async Task<LocalMediaResult> RetryIncompleteAsync(LocalMediaLibraryEntry entry, LocalMediaMetadata refreshed,
        Func<string, CancellationToken, Task<byte[]>> imageFetch, CancellationToken cancellationToken)
    {
        EnsureAvailable();
        if (!IsSameMetadata(entry.Metadata, refreshed))
            throw new IOException("返回的元数据与原入库的作品或季集不一致，无法补写。");
        var plan = LocalMediaOrganizer.PrepareRetry(entry, refreshed, cancellationToken);
        return await ExecuteAsync(entry.LibraryId, plan, imageFetch, cancellationToken, entry).ConfigureAwait(false);
    }

    private async Task<LocalMediaResult> ExecuteAsync(string libraryId, LocalMediaPlan plan,
        Func<string, CancellationToken, Task<byte[]>> imageFetch, CancellationToken cancellationToken, LocalMediaLibraryEntry? retry)
    {
        EnsureAvailable();
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryId);
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();
        var key = Key(libraryId, plan.Source.Path);
        Attempt? previous;
        lock (_gate)
        {
            previous = _attempts.GetValueOrDefault(key);
            if (retry is not null)
            {
                if (!_entries.TryGetValue(key, out var current) || !current.IsInLibrary || !SameRemovalIdentity(current, retry) ||
                    current.Outputs != retry.Outputs || IsDeletePendingLocked(key) ||
                    previous?.Message == PendingWrite || current.Complete && !NeedsLegacyArtwork(current, includePeople: true))
                    throw new IOException("本机入库状态已经变化，请刷新后重试。");
            }
            else if (WasAttemptedLocked(libraryId, plan.Source.Path, allowRecognitionRetry: true))
                return new([new(plan.VideoPath, LocalMediaOutputKind.Video, false, "此媒体库已尝试入库该文件，请先核对原结果，未重复写入")], false);
            _attempts[key] = new(libraryId, plan.Source.Path, plan.VideoPath, true, PendingWrite, DateTimeOffset.UtcNow);
            try { SaveLocked(); }
            catch
            {
                RestoreAttempt(key, previous);
                throw;
            }
        }
        using var leases = new LocalMediaFiles();
        LocalMediaResult result;
        try { result = await LocalMediaOrganizer.ExecuteAsync(plan, imageFetch, leases, cancellationToken).ConfigureAwait(false); }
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
            var pending = _attempts[key];
            var prior = _entries.GetValueOrDefault(key);
            if (result.Cancelled && (result.Items.Count == 0 || retry is not null && !result.WriteStarted))
                RestoreAttempt(key, previous);
            else
            {
                var video = result.Items.Any(item => item.Kind == LocalMediaOutputKind.Video && item.Success &&
                    PathEquals(item.Path, plan.VideoPath)) && File.Exists(plan.VideoPath);
                var nfoKind = plan.Metadata.MediaType == LocalMediaType.Movie ? LocalMediaOutputKind.MovieNfo : LocalMediaOutputKind.EpisodeNfo;
                var nfo = plan.Sidecars.Single(item => item.Kind == nfoKind);
                var inLibrary = video && result.Items.Any(item => item.Kind == nfoKind && item.Success && PathEquals(item.Path, nfo.Path)) && File.Exists(nfo.Path);
                if (video)
                {
                    var outputs = retry is null ? result.Items : MergeOutputs(retry.Outputs, result.Items);
                    _entries[key] = new(key, libraryId, plan.Source, plan.VideoPath, WithoutRemoteUrls(plan.Metadata),
                        Array.AsReadOnly(outputs.Select(item => item with { Message = SafeMessage(item.Message) }).ToArray()),
                        retry?.AddedAt ?? DateTimeOffset.UtcNow, inLibrary, inLibrary && result.Success && outputs.All(item => item.Satisfied))
                    {
                        Watched = prior?.Watched ?? false,
                        Favorite = prior?.Favorite ?? false
                    };
                    if (retry is not null && !_entries[key].Complete && result.Success)
                        result = result with { Items = _entries[key].Outputs };
                }
                _attempts[key] = pending with
                {
                    Message = result.Success ? "" : result.Cancelled ? "已取消后续入库，请核对已完成项，未自动重试"
                        : "入库部分失败或未完成，请核对目标后手动处理，未自动重试",
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                if (!result.Success && !result.WriteStarted && !inLibrary)
                {
                    RestoreAttempt(key, previous);
                    if (!result.Cancelled && retry is null && previous?.WriteAttempted is not true)
                    {
                        var issue = result.Items.FirstOrDefault(item => !item.Satisfied);
                        if (issue is not null)
                            _attempts[key] = new(libraryId, plan.Source.Path, "", false, SafeMessage(issue.Message), DateTimeOffset.UtcNow);
                    }
                }
            }
            try { SaveLocked(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (prior is null) _entries.Remove(key);
                else _entries[key] = prior;
                RestoreAttempt(key, pending);
                throw new IOException("无法保存入库结果，请检查索引文件权限后重新核对。", error);
            }
        }
        Notify();
        return result;
    }

    private static IReadOnlyList<LocalMediaItemResult> MergeOutputs(IReadOnlyList<LocalMediaItemResult> prior,
        IReadOnlyList<LocalMediaItemResult> current)
    {
        var updated = current.ToList();
        foreach (var output in prior)
            if (!current.Any(item => item.Kind == output.Kind && PathEquals(item.Path, output.Path)))
                updated.Add(output);
        return updated;
    }

    private static bool IsSameMetadata(LocalMediaMetadata original, LocalMediaMetadata refreshed) =>
        original.MediaType == refreshed.MediaType && original.MediaId == refreshed.MediaId &&
        (original.MediaSource == refreshed.MediaSource ||
            original.MediaSource is "tmdb" or "themoviedb" && refreshed.MediaSource is "tmdb" or "themoviedb") &&
        original.Season == refreshed.Season && original.Episode == refreshed.Episode &&
        original.EpisodeId == refreshed.EpisodeId;

    internal bool WasAttempted(string libraryId, string path)
    { lock (_gate) return WasAttemptedLocked(libraryId, path, allowRecognitionRetry: false); }

    /// <summary>手动重扫可重新识别失败的文件，但跳过已经开始写入或从库移出的文件。</summary>
    internal bool HasWriteAttempt(string libraryId, string path)
    {
        lock (_gate) return WasAttemptedLocked(libraryId, path, allowRecognitionRetry: true);
    }

    private bool WasAttemptedLocked(string libraryId, string path, bool allowRecognitionRetry) =>
        (_attempts.TryGetValue(Key(libraryId, path), out var direct) && (!allowRecognitionRetry || direct.WriteAttempted)) ||
        _attempts.Values.Any(attempt => attempt.LibraryId == libraryId && (!allowRecognitionRetry || attempt.WriteAttempted)
            && !PathEquals(attempt.SourcePath, attempt.TargetPath) && PathEquals(attempt.TargetPath, path));

    internal void RecognitionFailed(string libraryId, string path, string message)
    {
        EnsureAvailable();
        lock (_gate)
        {
            var key = Key(libraryId, path);
            if (_attempts.TryGetValue(key, out var prior) && prior.WriteAttempted) return;
            _attempts[key] = new(libraryId, path, "", false, "待校正：" + SafeMessage(message), DateTimeOffset.UtcNow);
            SaveLocked();
        }
        Notify();
    }

    /// <summary>
    /// 本机已看/收藏：默认按作品分组；明确单集编号时只改该集。只动本地索引，不碰任何服务器状态。
    /// </summary>
    internal bool SetUserState(string libraryId, string groupKey, bool? watched, bool? favorite,
        string? episodeEntryId = null, string? sourceRoot = null)
    {
        EnsureAvailable();
        if (string.IsNullOrWhiteSpace(libraryId) || string.IsNullOrWhiteSpace(groupKey)) return false;
        lock (_gate)
        {
            if (episodeEntryId is not null && (!_entries.TryGetValue(episodeEntryId, out var episode)
                || episode.LibraryId != libraryId || LocalMediaEntryArtwork.GroupKey(episode) != groupKey || !IsEpisode(episode)))
                return false;
            var affected = _entries.Where(pair => pair.Value.LibraryId == libraryId
                && (episodeEntryId is null || pair.Key == episodeEntryId)
                && (sourceRoot is null || BelongsToRoot(pair.Value, sourceRoot))
                && string.Equals(LocalMediaEntryArtwork.GroupKey(pair.Value), groupKey, StringComparison.Ordinal)).ToArray();
            if (affected.Length == 0) return false;
            foreach (var (id, entry) in affected)
            {
                _entries[id] = entry with
                {
                    Watched = watched ?? entry.Watched,
                    Favorite = favorite ?? entry.Favorite
                };
            }
            try { SaveLocked(); }
            catch
            {
                foreach (var (id, entry) in affected) _entries[id] = entry;
                throw;
            }
        }
        Notify();
        return true;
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

    // 迁移补齐或人工重试都不能解除删除结果未知项；只有恢复流程可核对并清除此标记。
    private bool IsDeletePendingLocked(string key) => _attempts.TryGetValue(key, out var attempt) && attempt.DeletePending;

    internal IReadOnlyList<LocalMediaLibraryEntry> IncompleteRetries(string libraryId)
    {
        lock (_gate)
            return _entries.Values.Where(entry => entry.LibraryId == libraryId && entry.IsInLibrary &&
                !entry.Complete && !IsDeletePendingLocked(entry.Id)).ToArray();
    }

    internal IReadOnlyList<LocalMediaLibraryEntry> LegacyArtworkRetries(string libraryId, bool includePeople)
    {
        lock (_gate)
            return _entries.Values.Where(entry => entry.LibraryId == libraryId && entry.IsInLibrary && !IsDeletePendingLocked(entry.Id)
                && NeedsLegacyArtwork(entry, includePeople)).ToArray();
    }

    private static bool NeedsLegacyArtwork(LocalMediaLibraryEntry entry, bool includePeople) =>
        entry.Outputs.Any(output => !output.Success &&
            output.Kind is LocalMediaOutputKind.Poster or LocalMediaOutputKind.Backdrop or LocalMediaOutputKind.EpisodeImage &&
            output.Message.Contains("实际格式与预览目标后缀不一致", StringComparison.Ordinal))
        || includePeople && entry.Metadata.MediaSource is "tmdb" or "themoviedb"
            && entry.Metadata.People.Any(person => person.Id.Length == 0);

    private void SaveLocked()
    {
        EnsureAvailable();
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
    internal static bool BelongsToRoot(LocalMediaLibraryEntry entry, string root)
    {
        try { return IsWithin(LocalMediaFiles.FullPath(entry.Source.Path), LocalMediaFiles.FullPath(root)); }
        catch (IOException) { return false; }
    }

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
        [JsonRequired] public int Version { get; set; } = 1;
        [JsonRequired] public List<LocalMediaLibraryEntry> Entries { get; set; } = [];
        [JsonRequired] public List<Attempt> Attempts { get; set; } = [];
    }
    // 字段名沿用旧索引的 TargetPath，读回旧文件的 Attempt 时不会得到 null；它现在记录的是原地入库的视频路径。
    private sealed record Attempt(string LibraryId, string SourcePath, string TargetPath, bool WriteAttempted, string Message,
        DateTimeOffset UpdatedAt, bool DeletePending = false, string PendingRootPath = "");
}
