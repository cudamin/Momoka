using System.Globalization;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.LocalMedia;
using Momoka.Metadata;
using Momoka.MoviePilot;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Platform;

namespace Momoka.Shell.Services;

/// <summary>一份目录配置对应一个监控；应用持有，页面只编辑规则及读取状态。</summary>
public sealed class LocalLibraryCoordinator : IDisposable
{
    private readonly ISettingsService _settings;
    private readonly ISecretProtector _protector;
    private readonly MoviePilotService _moviePilot;
    private readonly IUiDispatcher? _dispatcher;
    private readonly AppPaths _paths;
    private readonly LocalMediaLibrary _library;
    private readonly SemaphoreSlim _changes = new(1, 1);
    private readonly Dictionary<string, RunningLibrary> _running = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _notices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ManualRun> _manual = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, LocalMediaMonitor> _mpMonitors = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _legacyArtworkAttempts = new(StringComparer.Ordinal);
    private bool _started;
    private bool _disposed;
    private long _mpGeneration;
    public event EventHandler? Changed;

    public LocalLibraryCoordinator(ISettingsService settings, ISecretProtector protector, MoviePilotService moviePilot,
        AppPaths paths, IUiDispatcher? dispatcher)
    {
        _settings = settings; _protector = protector; _moviePilot = moviePilot; _dispatcher = dispatcher; _paths = paths;
        LocalLibrarySettingsMigration.Normalize(settings.Settings.LocalMedia);
        _library = new(Path.Combine(paths.Root, "local-library.json"));
        _library.Changed += OnLibraryChanged;
        _moviePilot.AvailabilityChanged += OnAvailabilityChanged;
        // 代理改了：重开各库监控，让每一份 TmdbClient 拿到新的 HttpClient。设置页在另一个窗口，
        // 这根静态线就是它唯一能碰到这里的方式（同 ShellPrefs 的其它信号）。
        ShellPrefs.ProxyChanged += OnProxyChanged;
    }

    public IReadOnlyList<LocalMediaLibrarySettings> Libraries => _settings.Settings.LocalMedia.Libraries.Select(value => value.Copy()).ToArray();
    public string LoadError => UiText.Translate(_library.LoadError);

    public IReadOnlyList<LocalMediaLibraryEntry> EntriesFor(string libraryId)
    {
        var configuration = Libraries.SingleOrDefault(value => value.Id == libraryId);
        return configuration is null ? [] : _library.Entries.Where(entry => entry.LibraryId == libraryId
            && LocalMediaLibrary.BelongsToRoot(entry, configuration.SourceDirectory)).ToArray();
    }

    /// <summary>手动识别跳过已有写入回执的文件；只有识别失败且尚未写入的文件仍可重试。</summary>
    internal bool HasWriteAttempt(string libraryId, string sourcePath)
    {
        ThrowIfDisposed();
        EnsureIndexAvailable();
        var configuration = Libraries.SingleOrDefault(value => value.Id == libraryId)
            ?? throw new InvalidOperationException("媒体库已移除，请重新扫描。");
        var path = LocalMediaFiles.FullPath(sourcePath);
        var root = LocalMediaFiles.FullPath(configuration.SourceDirectory);
        if (!LocalMediaLibrary.IsWithin(path, root))
            throw new IOException("待识别文件不在当前媒体库目录内，请重新扫描。");
        return _library.HasWriteAttempt(libraryId, path);
    }

    internal bool HasPlanWriteAttempt(string libraryId, LocalMediaPlan plan) =>
        LoadError.Length == 0 && _library.HasWriteAttempt(libraryId, plan.Source.Path);

    /// <summary>元数据默认落点；界面用它显示「留空时保存在哪里」。</summary>
    public string DefaultMetadataDirectory => _paths.LocalMediaMetadataDirectory;

    /// <summary>当前实际使用的元数据根目录：自定义值优先，空串回落到默认目录。</summary>
    public string MetadataRoot => ResolveMetadataRoot(_settings.Settings.LocalMedia.MetadataDirectory);

    internal string ResolveMetadataRoot(string? configured)
    {
        var value = TypedPath.Clean(configured);
        if (value.Length == 0) return _paths.LocalMediaMetadataDirectory;
        try { return Path.GetFullPath(value); }
        catch (Exception) { return value; }
    }

    internal bool UsesCurrentMetadataRoot(LocalMediaPlan plan)
    {
        try { return SamePath(plan.MetadataRoot, MetadataRoot); }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException) { return false; }
    }

    public string StatusFor(string id)
    {
        if (LoadError.Length > 0) return LoadError;
        if (_notices.TryGetValue(id, out var notice)) return notice;
        var state = _running.TryGetValue(id, out var running) ? UiText.Translate(running.Monitor.Status.Message) : "自动监控未开启";
        var configuration = Libraries.SingleOrDefault(value => value.Id == id);
        if (configuration is null) return state;
        string root;
        try { root = LocalMediaFiles.FullPath(configuration.SourceDirectory); }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException) { return state; }
        var issues = _library.Issues.Where(issue => issue.LibraryId == id && LocalMediaLibrary.IsWithin(issue.SourcePath, root)).ToArray();
        return issues.Length == 0 ? state : state + $" · {issues.Length} 项需要处理\n" + string.Join("\n", issues.Take(5).Select(issue => Path.GetFileName(issue.SourcePath) + "：" + issue.Message));
    }

    public async Task StartAsync()
    {
        if (_disposed || _started) return;
        _started = true;
        await ReconcileAsync();
    }

    public async Task SaveAsync(LocalMediaLibrarySettings configuration, CancellationToken cancellationToken = default)
    {
        configuration = configuration.Copy();
        await _changes.WaitAsync(cancellationToken);
        var restorePrevious = false;
        try
        {
            ThrowIfDisposed();
            Validate(configuration);
            restorePrevious = _running.ContainsKey(configuration.Id);
            await StopLibraryAsync(configuration.Id);
            cancellationToken.ThrowIfCancellationRequested();
            var rows = _settings.Settings.LocalMedia.Libraries;
            var index = rows.FindIndex(value => value.Id == configuration.Id);
            var previous = index >= 0 ? rows[index] : null;
            var previousSelection = _settings.Settings.LocalMedia.SelectedLibraryId;
            if (index < 0) rows.Add(configuration.Copy()); else rows[index] = configuration.Copy();
            _settings.Settings.LocalMedia.SelectedLibraryId = configuration.Id;
            try
            {
                if (!_settings.TrySave()) throw new IOException();
            }
            catch
            {
                if (index < 0) rows.RemoveAll(value => value.Id == configuration.Id); else rows[index] = previous!;
                _settings.Settings.LocalMedia.SelectedLibraryId = previousSelection;
                throw new IOException(UiText.Translate("配置未保存成功，已保留原有配置。"));
            }
            restorePrevious = false;
            // 类型修正后重新识别先前未写入的失败项；已执行条目的防重记录继续保留。
            if (LoadError.Length == 0 && previous is not null && previous.ContentType != configuration.ContentType)
                _library.RetryRecognition(configuration.Id);
            if (_started) await StartLibraryAsync(configuration.Copy());
        }
        finally
        {
            try { if (restorePrevious) await RestoreMonitorAsync(configuration.Id); }
            finally { _changes.Release(); Notify(); }
        }
    }

    public async Task RemoveAsync(string id, CancellationToken cancellationToken = default)
    {
        await _changes.WaitAsync(cancellationToken);
        var restorePrevious = false;
        try
        {
            ThrowIfDisposed();
            restorePrevious = _running.ContainsKey(id);
            await StopLibraryAsync(id);
            cancellationToken.ThrowIfCancellationRequested();
            var previous = _settings.Settings.LocalMedia.Libraries.Select(value => value.Copy()).ToArray();
            _settings.Settings.LocalMedia.Libraries.RemoveAll(value => value.Id == id);
            try
            {
                if (!_settings.TrySave()) throw new IOException();
            }
            catch
            {
                _settings.Settings.LocalMedia.Libraries.Clear();
                _settings.Settings.LocalMedia.Libraries.AddRange(previous);
                throw new IOException("配置未保存成功，删除尚未落盘；没有删除任何媒体文件。");
            }
            restorePrevious = false;
        }
        finally
        {
            try { if (restorePrevious) await RestoreMonitorAsync(id); }
            finally { _changes.Release(); Notify(); }
        }
    }

    public Task RefreshAsync(string id)
    {
        if (_running.TryGetValue(id, out var running)) running.Monitor.Refresh();
        Notify();
        return Task.CompletedTask;
    }

    public LocalMediaRemovalRequest PrepareRemoval(string libraryId, IReadOnlyList<LocalMediaLibraryEntry> entries,
        bool deleteSourceFiles = false, LocalMediaRemovalScope scope = LocalMediaRemovalScope.Work)
    {
        ThrowIfDisposed();
        EnsureIndexAvailable();
        var configuration = Libraries.SingleOrDefault(value => value.Id == libraryId)
            ?? throw new InvalidOperationException("媒体库已移除，请重新打开。");
        if (entries.Count == 0 || entries.Any(entry => entry.LibraryId != libraryId
            || !LocalMediaLibrary.BelongsToRoot(entry, configuration.SourceDirectory)))
            throw new InvalidOperationException("作品已变化，请重新选择后再移除。");
        return _library.PrepareRemoval(libraryId, entries, configuration.SourceDirectory, deleteSourceFiles, scope);
    }

    public async Task<LocalMediaRemovalResult> RemoveAsync(LocalMediaRemovalRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _changes.WaitAsync(cancellationToken);
        try
        {
            ThrowIfDisposed();
            EnsureIndexAvailable();
            var configuration = Libraries.SingleOrDefault(value => value.Id == request.LibraryId)
                ?? throw new InvalidOperationException("媒体库已移除，请重新打开。");
            if (request.Entries.Count == 0 || request.Entries.Any(entry => entry.LibraryId != request.LibraryId)
                || request.Entries.Any(entry => !SamePath(entry.Source.RootPath, configuration.SourceDirectory)))
                throw new InvalidOperationException("媒体库内容已变化，请重新选择后再移除。");
            cancellationToken.ThrowIfCancellationRequested();
            await StopLibraryAsync(request.LibraryId);
            cancellationToken.ThrowIfCancellationRequested();
            return _library.Remove(request, cancellationToken);
        }
        finally
        {
            try { await RestoreMonitorAsync(request.LibraryId); }
            finally { _changes.Release(); Notify(); }
        }
    }

    public async Task<LocalMediaFileDeletionResult> DeleteSourceFilesAsync(LocalMediaRemovalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.DeleteSourceFiles) throw new InvalidOperationException("请求未确认删除本地视频文件。");
        await _changes.WaitAsync(cancellationToken);
        try
        {
            ThrowIfDisposed();
            EnsureIndexAvailable();
            var configuration = Libraries.SingleOrDefault(value => value.Id == request.LibraryId)
                ?? throw new InvalidOperationException("媒体库已移除，请重新打开。");
            if (request.Entries.Count == 0 || request.Entries.Any(entry => entry.LibraryId != request.LibraryId)
                || request.Entries.Any(entry => !SamePath(entry.Source.RootPath, configuration.SourceDirectory)))
                throw new InvalidOperationException("媒体库内容已变化，请重新选择后再删除。");
            cancellationToken.ThrowIfCancellationRequested();
            await StopLibraryAsync(request.LibraryId);
            cancellationToken.ThrowIfCancellationRequested();
            return _library.DeleteSourceFiles(request, cancellationToken);
        }
        finally
        {
            try { await RestoreMonitorAsync(request.LibraryId); }
            finally { _changes.Release(); Notify(); }
        }
    }

    /// <summary>按索引记录的作品和单集身份补齐副文件。</summary>
    public Task RetryIncompleteAsync(string id) => RetryIncompleteAsync(id, null, null, CancellationToken.None);

    internal Task<int> RetryIncompleteAsync(string id, string? groupKey, string? entryId, CancellationToken cancellationToken) =>
        RunWithoutMonitorAsync(id, async (configuration, token) =>
        {
            var entries = _library.IncompleteRetries(id)
                .Where(entry => LocalMediaLibrary.BelongsToRoot(entry, configuration.SourceDirectory)
                    && (groupKey is null || LocalMediaEntryArtwork.GroupKey(entry) == groupKey)
                    && (entryId is null || entry.Id == entryId)).ToArray();
            if (entries.Length == 0) return 0;

            var moviePilot = _settings.Settings.LocalMedia.Provider == "moviepilot";
            if (moviePilot && !_moviePilot.Available)
                throw new IOException(UiText.Translate("请先恢复 MoviePilot 连接后再补全本机元数据。"));
            var stamp = moviePilot ? _moviePilot.ConnectionStamp : "";
            using var tmdb = moviePilot ? null : CreateTmdb();
            if (!moviePilot && tmdb is null)
                throw new IOException(UiText.Translate("请先保存 TMDB API 读访问令牌后再补全本机元数据。"));
            Func<string, CancellationToken, Task<byte[]>> images = tmdb is null ? _moviePilot.CaptureImageFetcher() : tmdb.FetchImageAsync;
            var completed = 0;
            string? failure = null;
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var result = await RepairArtworkAsync(entry, tmdb, stamp, images, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (result.Success) completed++;
                    else failure ??= result.Items.FirstOrDefault(item => !item.Satisfied)?.Message ?? result.Summary;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error) { failure ??= SafeError(error); }
            }
            if (failure is not null)
                throw new IOException(UiText.Format("已补全 {0}/{1} 个条目的元数据。{2}",
                    completed, entries.Length, UiText.Translate(LocalMediaLibrary.SafeMessage(failure))));
            return completed;
        }, cancellationToken);

    /// <summary>已看/收藏写到本地索引，默认改作品分组，明确单集编号时只改该集。</summary>
    public bool SetLocalUserState(string libraryId, string groupKey, bool? watched, bool? favorite, string? episodeEntryId = null)
    {
        if (_disposed) return false;
        EnsureIndexAvailable();
        var configuration = Libraries.SingleOrDefault(value => value.Id == libraryId);
        if (configuration is null) return false;
        var updated = _library.SetUserState(libraryId, groupKey, watched, favorite, episodeEntryId, configuration.SourceDirectory);
        if (updated) Notify();
        return updated;
    }

    internal async Task RecognitionChangedAsync(bool retryRecognition = false)
    {
        try { if (_started && !_disposed) await ReconcileAsync(retryRecognition); }
        catch (Exception error) { Diagnostics.Log.Warn("本地媒体库", SafeError(error)); }
    }

    internal Task<LocalMediaResult> ExecuteManualAsync(string libraryId, LocalMediaPlan plan,
        Func<string, CancellationToken, Task<byte[]>> images, CancellationToken cancellationToken) =>
        RunWithoutMonitorAsync(libraryId, (configuration, token) =>
        {
            if (!SamePath(configuration.SourceDirectory, plan.Source.RootPath))
                throw new InvalidOperationException("媒体库目录已经改变，请重新预览。");
            if (!UsesCurrentMetadataRoot(plan))
                throw new InvalidOperationException(UiText.Translate("元数据目录已经改变，请重新预览。"));
            LocalLibraryContent.EnsureMatches(configuration.ContentType, plan.Metadata.MediaType);
            return _library.ExecuteAsync(libraryId, plan, images, token);
        }, cancellationToken);

    private async Task<TResult> RunWithoutMonitorAsync<TResult>(string libraryId,
        Func<LocalMediaLibrarySettings, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
    {
        await _changes.WaitAsync(cancellationToken);
        ManualRun run;
        LocalMediaLibrarySettings configuration;
        try
        {
            ThrowIfDisposed();
            EnsureIndexAvailable();
            configuration = Libraries.SingleOrDefault(value => value.Id == libraryId)
                ?? throw new InvalidOperationException("媒体库已移除，请重新打开。");
            if (_manual.ContainsKey(libraryId))
                throw new InvalidOperationException(UiText.Translate("这个媒体库已有本机整理任务正在运行，请等待完成。"));
            await StopLibraryAsync(libraryId);
            if (cancellationToken.IsCancellationRequested)
            {
                await RestoreMonitorAsync(libraryId);
                cancellationToken.ThrowIfCancellationRequested();
            }
            run = new(CancellationTokenSource.CreateLinkedTokenSource(cancellationToken));
            _manual[libraryId] = run;
        }
        finally { _changes.Release(); }
        try { return await Task.Run(() => operation(configuration, run.Cancellation.Token)); }
        finally
        {
            run.Completed.TrySetResult();
            await _changes.WaitAsync();
            try
            {
                var ownsSlot = _manual.TryGetValue(libraryId, out var current) && ReferenceEquals(current, run);
                if (ownsSlot) _manual.Remove(libraryId);
                run.Cancellation.Dispose();
                if (ownsSlot) await RestoreMonitorAsync(libraryId);
            }
            finally { _changes.Release(); Notify(); }
        }
    }

    public async Task StopAsync()
    {
        _started = false;
        foreach (var operation in _manual.Values) operation.Cancellation.Cancel();
        await _changes.WaitAsync();
        try
        {
            foreach (var operation in _manual.Values.ToArray()) await operation.Completed.Task;
            foreach (var id in _running.Keys.ToArray()) await StopLibraryAsync(id);
        }
        finally { _changes.Release(); }
    }

    private async Task ReconcileAsync(bool retryRecognition = false)
    {
        await _changes.WaitAsync();
        try
        {
            if (_disposed || !_started) return;
            var configurations = Libraries;
            foreach (var id in _running.Keys.ToArray()) await StopLibraryAsync(id);
            foreach (var configuration in configurations)
            {
                // 启动时共享可能暂时离线：让监控先跑起来按重新扫描间隔等待恢复，不把规则卡在错误里。
                try
                {
                    Validate(configuration, requireSource: false);
                    if (retryRecognition && LoadError.Length == 0) _library.RetryRecognition(configuration.Id);
                    await StartLibraryAsync(configuration);
                }
                catch (Exception error) { _notices[configuration.Id] = SafeError(error); }
            }
        }
        finally { _changes.Release(); Notify(); }
    }

    private async Task StartLibraryAsync(LocalMediaLibrarySettings configuration)
    {
        _notices.Remove(configuration.Id);
        if (LoadError.Length > 0 || !configuration.MonitorEnabled || _manual.ContainsKey(configuration.Id)) return;
        TmdbClient? tmdb = null;
        var mpGeneration = Interlocked.Read(ref _mpGeneration);
        var provider = _settings.Settings.LocalMedia.Provider == "moviepilot" ? "moviepilot" : "momoka";
        var stamp = "";
        Func<LocalMediaSource, CancellationToken, Task<LocalMediaMetadata>> recognize;
        Func<string, CancellationToken, Task<byte[]>> images;
        if (provider == "moviepilot")
        {
            if (!_moviePilot.Available) { _notices[configuration.Id] = "等待 MoviePilot 连接恢复"; return; }
            stamp = _moviePilot.ConnectionStamp;
            images = _moviePilot.CaptureImageFetcher();
            recognize = async (source, token) =>
            {
                if (mpGeneration != Interlocked.Read(ref _mpGeneration) || !_moviePilot.Available || !_moviePilot.IsCurrentConnection(stamp)) throw new OperationCanceledException(token);
                var result = await _moviePilot.RecognizeLocalFileAsync(Path.GetRelativePath(source.RootPath, source.Path), token);
                if (mpGeneration != Interlocked.Read(ref _mpGeneration) || !_moviePilot.Available || !_moviePilot.IsCurrentConnection(stamp) || result.Detail.Media.ConnectionStamp != stamp)
                    throw new OperationCanceledException(token);
                var metadata = FromMoviePilot(result);
                LocalLibraryContent.EnsureMatches(configuration.ContentType, metadata.MediaType);
                return metadata;
            };
        }
        else
        {
            tmdb = CreateTmdb();
            if (tmdb is null) { _notices[configuration.Id] = "请先保存 API 读访问令牌"; return; }
            var client = tmdb;
            images = client.FetchImageAsync;
            recognize = async (source, token) =>
            {
                var parsed = LocalLibraryContent.Parse(Path.GetRelativePath(source.RootPath, source.Path), configuration.ContentType);
                if (parsed.Problem.Length > 0) throw new InvalidOperationException(parsed.Problem);
                var selected = await TmdbLocalMedia.MatchRequiredAsync(client, parsed, token);
                return FromTmdb(await client.DetailsAsync(selected.Id, parsed.IsSeries, parsed.Season, parsed.Episode, token));
            };
        }
        var monitor = new LocalMediaMonitor(_library, recognize, images, async token =>
        {
            foreach (var entry in _library.LegacyArtworkRetries(configuration.Id, includePeople: tmdb is not null))
            {
                token.ThrowIfCancellationRequested();
                if (!LocalMediaLibrary.BelongsToRoot(entry, configuration.SourceDirectory)
                    || !_legacyArtworkAttempts.TryAdd(entry.Id, 0)) continue;
                try { await RepairArtworkAsync(entry, tmdb, stamp, images, token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    _legacyArtworkAttempts.TryRemove(entry.Id, out _);
                    throw;
                }
                catch (Exception error) { Diagnostics.Log.Warn("本地媒体库", SafeError(error)); }
            }
        });
        monitor.Updated += OnLibraryChanged;
        var state = new RunningLibrary(monitor, tmdb);
        _running[configuration.Id] = state;
        if (provider == "moviepilot") _mpMonitors[configuration.Id] = monitor;
        try
        {
            await monitor.StartAsync(new(configuration.Id, configuration.SourceDirectory, MetadataRoot, configuration.Name)
            { Recursive = configuration.Recursive, IncludeExisting = true, ProviderKey = provider });
            if (provider == "moviepilot" && mpGeneration != Interlocked.Read(ref _mpGeneration)) monitor.Cancel();
        }
        catch
        {
            _running.Remove(configuration.Id);
            _mpMonitors.TryRemove(configuration.Id, out _);
            monitor.Updated -= OnLibraryChanged;
            await monitor.DisposeAsync();
            tmdb?.Dispose();
            throw;
        }
    }

    private TmdbClient? CreateTmdb()
    {
        string credential;
        try { credential = _protector.Unprotect(_settings.Settings.LocalMedia.ProtectedTmdbToken); }
        catch (Exception) { return null; }
        return string.IsNullOrWhiteSpace(credential) ? null
            : new(credential, proxy: ProxyEndpoint.CreateWebProxy(_settings.Settings.Network.ProxyServer));
    }

    private async Task<LocalMediaResult> RepairArtworkAsync(LocalMediaLibraryEntry entry, TmdbClient? tmdb, string stamp,
        Func<string, CancellationToken, Task<byte[]>> images, CancellationToken token)
    {
        var saved = entry.Metadata;
        var series = saved.MediaType == LocalMediaType.Episode;
        LocalMediaMetadata refreshed;
        if (tmdb is not null)
        {
            if (saved.MediaSource is not ("themoviedb" or "tmdb"))
                throw new IOException(UiText.Translate("该条目使用非 TMDB 的作品编号，请切换到 MoviePilot 后重试。"));
            refreshed = FromTmdb(await tmdb.DetailsAsync(saved.MediaId, series, saved.Season, saved.Episode, token).ConfigureAwait(false));
        }
        else
        {
            if (!_moviePilot.Available || !_moviePilot.IsCurrentConnection(stamp))
                throw new IOException(UiText.Translate("MoviePilot 连接已失效，请恢复后重试。"));
            var known = new MoviePilotMedia
            {
                Title = saved.Title,
                Type = series ? "电视剧" : "电影",
                MediaSource = saved.MediaSource,
                MediaId = saved.MediaId,
                ConnectionStamp = stamp
            };
            refreshed = FromMoviePilot(await _moviePilot.ResolveLocalMediaAsync(known, saved.Season, saved.Episode, token).ConfigureAwait(false));
            if (!_moviePilot.Available || !_moviePilot.IsCurrentConnection(stamp))
                throw new IOException(UiText.Translate("MoviePilot 连接已失效，请恢复后重试。"));
        }
        token.ThrowIfCancellationRequested();
        return await _library.RetryIncompleteAsync(entry, refreshed, images, token).ConfigureAwait(false);
    }

    private async Task RestoreMonitorAsync(string id)
    {
        if (!_started || _disposed || _running.ContainsKey(id)) return;
        try
        {
            if (Libraries.SingleOrDefault(value => value.Id == id) is { } configuration)
                await StartLibraryAsync(configuration);
        }
        catch (Exception error) { _notices[id] = "自动监控恢复失败：" + SafeError(error); }
    }

    private async Task StopLibraryAsync(string id)
    {
        if (_manual.TryGetValue(id, out var manual))
        {
            manual.Cancellation.Cancel();
            await manual.Completed.Task;
            if (_manual.TryGetValue(id, out var current) && ReferenceEquals(current, manual)) _manual.Remove(id);
        }
        if (!_running.Remove(id, out var running)) return;
        _mpMonitors.TryRemove(id, out _);
        running.Monitor.Updated -= OnLibraryChanged;
        await running.Monitor.DisposeAsync();
        running.Tmdb?.Dispose();
    }

    private void Validate(LocalMediaLibrarySettings configuration, bool requireSource = true)
    {
        LocalLibraryContent.Validate(configuration.ContentType);
        if (string.IsNullOrWhiteSpace(configuration.Name) || string.IsNullOrWhiteSpace(configuration.SourceDirectory))
            throw new InvalidOperationException("请填写媒体库名称和目录。");
        if (string.IsNullOrWhiteSpace(configuration.Id))
            throw new InvalidOperationException("媒体库规则无效，请重新选择。");
        var root = LocalMediaFiles.FullPath(configuration.SourceDirectory);
        if (requireSource && !Directory.Exists(root)) throw new DirectoryNotFoundException("媒体库目录不存在或当前无法访问。");
        foreach (var other in Libraries.Where(value => value.Id != configuration.Id && !string.IsNullOrWhiteSpace(value.SourceDirectory)))
        {
            if (!string.IsNullOrWhiteSpace(other.Name)
                && string.Equals(LocalMediaOrganizer.LibraryDirectoryName(other.Name), LocalMediaOrganizer.LibraryDirectoryName(configuration.Name), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("媒体库名称不能重复，元数据按名称分目录保存。");
            var existing = LocalMediaFiles.FullPath(other.SourceDirectory);
            if (LocalMediaLibrary.IsWithin(existing, root) || LocalMediaLibrary.IsWithin(root, existing))
                throw new InvalidOperationException("媒体库目录不能重复或嵌套，请选择独立目录。");
        }
    }

    /// <summary>代理改了：重开所有监控，每一份 TmdbClient 都按新代理重建。不重开的话后台刮削会一直用旧连接。</summary>
    private void OnProxyChanged(NetworkSettings network)
    {
        if (!_started || _disposed) return;
        _ = RecognitionChangedAsync(retryRecognition: true);
    }

    private static bool SamePath(string first, string second) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase);
    private static string SafeError(Exception error) => error is IOException or InvalidOperationException or ArgumentException or TmdbException or MoviePilotException ? error.Message : "本地媒体库处理失败，请检查目录和识别配置。";
    private void OnLibraryChanged(object? sender, EventArgs args) => Notify();
    private void Notify()
    {
        if (_disposed) return;
        if (_dispatcher is null) { Changed?.Invoke(this, EventArgs.Empty); return; }
        _dispatcher.Post(() => { if (!_disposed) Changed?.Invoke(this, EventArgs.Empty); });
    }
    private void OnAvailabilityChanged(object? sender, EventArgs args)
    {
        Interlocked.Increment(ref _mpGeneration);
        if (!_started || _disposed) return;
        foreach (var monitor in _mpMonitors.Values) monitor.Cancel();
        if (_dispatcher is null) return;
        _dispatcher.Post(async () =>
        {
            try
            {
                await _changes.WaitAsync();
                try
                {
                    if (!_started || _disposed) return;
                    foreach (var configuration in Libraries.Where(value => _settings.Settings.LocalMedia.Provider == "moviepilot"))
                    {
                        await StopLibraryAsync(configuration.Id);
                        if (_moviePilot.Available && LoadError.Length == 0) _library.RetryRecognition(configuration.Id);
                        await StartLibraryAsync(configuration);
                    }
                }
                finally { _changes.Release(); Notify(); }
            }
            catch (Exception error) { Diagnostics.Log.Warn("本地媒体库", SafeError(error)); }
        });
    }
    private void ThrowIfDisposed() { if (_disposed) throw new ObjectDisposedException(nameof(LocalLibraryCoordinator)); }
    private void EnsureIndexAvailable()
    {
        if (LoadError.Length > 0) throw new IOException(LoadError);
    }
    public void Dispose()
    {
        _disposed = true; _started = false;
        _moviePilot.AvailabilityChanged -= OnAvailabilityChanged;
        _library.Changed -= OnLibraryChanged;
        ShellPrefs.ProxyChanged -= OnProxyChanged;
        foreach (var operation in _manual.Values) operation.Cancellation.Cancel();
        foreach (var running in _running.Values)
        {
            running.Monitor.Cancel();
            _ = DisposeRunningAsync(running);
        }
    }
    private static async Task DisposeRunningAsync(RunningLibrary running)
    {
        try { await running.Monitor.DisposeAsync(); }
        catch (Exception) { }
        finally { running.Tmdb?.Dispose(); }
    }
    private sealed record RunningLibrary(LocalMediaMonitor Monitor, TmdbClient? Tmdb);
    private sealed record ManualRun(CancellationTokenSource Cancellation)
    {
        internal TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal static LocalMediaMetadata FromMoviePilot(MoviePilotLocalRecognition value)
    {
        var media = value.Detail.Media;
        return new(media.Title, media.Year, media.Type == "电视剧" ? LocalMediaType.Episode : LocalMediaType.Movie, media.MediaSource!, media.MediaId!)
        {
            Season = value.Season,
            Episode = value.Episode,
            EpisodeId = value.EpisodeId ?? "",
            EpisodeTitle = value.EpisodeTitle ?? "",
            Overview = media.Overview ?? "",
            EpisodeOverview = value.EpisodeOverview ?? "",
            PosterUrl = media.PosterUrl ?? "",
            BackdropUrl = media.BackdropUrl ?? "",
            EpisodeImageUrl = value.EpisodeImageUrl ?? "",
            Tagline = MoviePilotSubscription.Text(value.Detail.Data, "tagline"),
            CommunityRating = media.Rating ?? (value.Detail.Vote is > 0 and var vote ? vote : null),
            Genres = MpGenres(value.Detail.Data),
            Studios = MpNames(value.Detail.Data, value.Detail.Media.Type == "电视剧" ? "networks" : "production_companies"),
            Premiered = Date(value.Detail.Text("release_date", "first_air_date")),
            EpisodeAired = Date(value.EpisodeAirDate),
            RuntimeMinutes = RuntimeMinutes(value.Detail.Data),
            People = value.People.Select(person => new LocalMediaPerson(person.Name,
                person.Character.Length > 0 ? person.Character : person.Job,
                string.Equals(person.Job, "Director", StringComparison.OrdinalIgnoreCase))
            {
                Id = person.Id,
                ImageUrl = person.ImageUrl
            }).ToArray()
        };
    }

    private static int? RuntimeMinutes(JsonElement data)
    {
        if (MoviePilotSubscription.Number(data, "runtime") is > 0 and var runtime) return runtime;
        if (MoviePilotSubscription.Member(data, "episode_run_time") is not { ValueKind: JsonValueKind.Array } times) return null;
        foreach (var item in times.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var number) && number > 0) return number;
            if (item.ValueKind == JsonValueKind.String
                && int.TryParse(item.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0) return parsed;
        }
        return null;
    }

    internal static LocalMediaMetadata FromTmdb(TmdbLocalMetadata value) => new(value.Title, value.Year > 0 ? value.Year : null,
        value.IsSeries ? LocalMediaType.Episode : LocalMediaType.Movie, "themoviedb", value.Id)
    {
        Season = value.Season,
        Episode = value.Episode,
        EpisodeId = value.EpisodeId,
        EpisodeTitle = value.EpisodeTitle,
        Overview = value.Overview,
        EpisodeOverview = value.EpisodeOverview,
        PosterUrl = value.PosterUrl,
        BackdropUrl = value.BackdropUrl,
        EpisodeImageUrl = value.EpisodeImageUrl,
        Tagline = value.Tagline,
        CommunityRating = value.Rating > 0 ? value.Rating : null,
        RuntimeMinutes = value.Runtime > 0 ? value.Runtime : null,
        Genres = value.Genres.ToArray(),
        Studios = value.Studios.ToArray(),
        People = value.People.Select(person => new LocalMediaPerson(person.Name, person.Role, person.Director)
        {
            Id = person.Id,
            ImageUrl = person.ImageUrl
        }).ToArray(),
        Premiered = Date(value.Premiered),
        EpisodeAired = Date(value.EpisodeAired)
    };
    private static string[] MpGenres(JsonElement data)
    {
        // 入库保留结构化原名；展示串会丢失名称边界，只对旧的整字段字符串沿用分隔规则。
        var genres = MoviePilotSubscription.Member(data, "genres");
        return genres.ValueKind == JsonValueKind.String ? SplitNames(genres.GetString() ?? "") : MpNames(data, "genres");
    }
    private static string[] SplitNames(string value) => string.IsNullOrWhiteSpace(value) ? [] : value
        .Split(['/', '、', ',', '，', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.Ordinal).ToArray();
    private static string[] MpNames(JsonElement data, string field)
    {
        if (MoviePilotSubscription.Member(data, field) is not { ValueKind: JsonValueKind.Array } array) return [];
        return array.EnumerateArray()
            .Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : MoviePilotSubscription.Text(item, "name"))
            .Select(name => name.Trim()).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
    }
    private static DateOnly? Date(string? value) => DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}
