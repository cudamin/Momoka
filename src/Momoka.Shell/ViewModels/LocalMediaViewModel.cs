using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.LocalMedia;
using Momoka.Metadata;
using Momoka.MoviePilot;
using Momoka.Services;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

/// <summary>本机整理一次页面访问的草稿、读取和确认；外部数据与文件操作均交给 Core。</summary>
public sealed partial class LocalMediaViewModel : ObservableObject, IDisposable
{
    private ISettingsService? _settings;
    private ISecretProtector? _protector;
    private MoviePilotService? _moviePilot;
    private TmdbClient? _tmdb;
    private CancellationTokenSource? _operation;
    private Func<string, CancellationToken, Task<byte[]>>? _images;
    private int _revision;
    private bool _attached;
    private bool _loadingCorrection;
    private bool _searchingCorrection;
    private bool _proxyChangedWhileBusy;
    private readonly ObservableCollection<LocalMediaRow> _attentionRows = [];
    private readonly HashSet<LocalMediaRow> _readySelection = [];

    public ObservableCollection<LocalMediaRow> Rows { get; } = [];
    public ObservableCollection<LocalMediaRow> VisibleRows => AttentionOnly ? _attentionRows : Rows;
    public bool HasVisibleRows => VisibleRows.Count > 0;
    public ObservableCollection<LocalMediaCandidate> Candidates { get; } = [];
    public Func<string, Task<bool>>? Confirm { get; set; }
    internal Func<HttpMessageHandler>? TmdbTransport { get; set; }

    [ObservableProperty] public partial int ProviderIndex { get; set; }
    [ObservableProperty] public partial bool Busy { get; set; }
    [ObservableProperty] public partial bool AttentionOnly { get; set; }
    [ObservableProperty] public partial bool MpAvailable { get; set; }
    [ObservableProperty] public partial bool HasToken { get; set; }
    [ObservableProperty] public partial string Notice { get; set; } = "添加目录并保存媒体库后扫描；文件保持原位，元数据写入元数据目录。";
    [ObservableProperty] public partial LocalMediaRow? CurrentRow { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    [ObservableProperty] public partial int SearchTypeIndex { get; set; }
    [ObservableProperty] public partial string SeasonText { get; set; } = "";
    [ObservableProperty] public partial string EpisodeText { get; set; } = "";
    [ObservableProperty] public partial LocalMediaCandidate? Candidate { get; set; }

    public bool Editable => !Busy;
    public bool IsMoviePilot => ProviderIndex == 1;
    public bool IsMomoka => !IsMoviePilot;
    public bool ProviderReady => IsMoviePilot ? MpAvailable : HasToken;
    public bool CanScan => _attached && !Busy && ProviderReady && HasSavedLibrary && _coordinator?.LoadError.Length == 0;
    public bool CanApply => _attached && !Busy && ProviderReady && _coordinator?.LoadError.Length == 0
        && _readySelection.Count > 0;
    public bool CanCorrect => _attached && !Busy && ProviderReady && CurrentRow is { Attempted: false };
    public bool CanChooseCandidate => CanCorrect && Candidate is not null;
    public bool ShowCorrection => ProviderReady && CurrentRow is { Attempted: false };
    public string CurrentFileName => CurrentRow?.FileName ?? "";
    public bool ShowEpisodeFields => CurrentLibrary?.ContentType switch
    {
        LocalMediaLibraryType.Movies => false,
        LocalMediaLibraryType.Series => true,
        _ => SearchTypeIndex == 1
    };
    public bool CanChooseSearchType => CurrentLibrary?.ContentType == LocalMediaLibraryType.Mixed;
    private LocalMediaLibrarySettings? CurrentLibrary => _coordinator?.Libraries.FirstOrDefault(value => value.Id == CurrentRow?.LibraryId);
    public string TokenStatus => HasToken
        ? "已保存 API 读访问令牌；输入新值可替换。"
        : "填写 TMDB 网站上 API 设置中的 API 读访问令牌。";
    public string ApplyLabel => UiText.Format("确认入库选中项（{0}）", _readySelection.Count);

    internal void Attach(ISettingsService settings, ISecretProtector protector, MoviePilotService moviePilot)
    {
        _settings = settings;
        _protector = protector;
        _moviePilot = moviePilot;
        var saved = settings.Settings.LocalMedia;
        ProviderIndex = saved.Provider == "moviepilot" ? 1 : 0;
        MpAvailable = moviePilot.Available;
        OpenTmdb();
        if (!_attached) ShellPrefs.ProxyChanged += OnProxyChanged;
        _attached = true;
        Changed();
    }

    internal void RefreshAvailability()
    {
        MpAvailable = _moviePilot?.Available == true;
        if (IsMoviePilot) Invalidate("MoviePilot 连接已变化，请重新扫描或校正。", save: false);
        Changed();
    }

    public void SaveToken(string token)
    {
        if (!_attached || _settings is null || _protector is null || Busy) return;
        var settings = _settings.Settings.LocalMedia;
        var previous = settings.ProtectedTmdbToken;
        try
        {
            var encrypted = string.IsNullOrWhiteSpace(token) ? "" : _protector.Protect(token.Trim());
            if (token.Trim().Length > 0 && encrypted.Length == 0) throw new InvalidOperationException();
            settings.ProtectedTmdbToken = encrypted;
            if (!_settings.TrySave()) throw new IOException();
        }
        catch (Exception)
        {
            settings.ProtectedTmdbToken = previous;
            Notice = "无法保存 API 读访问令牌，请检查本机设置文件权限后重试。";
            return;
        }
        Invalidate("API 读访问令牌已保存，请重新扫描。", save: false);
        OpenTmdb();
        if (_coordinator is not null) _ = _coordinator.RecognitionChangedAsync(retryRecognition: true);
        Changed();
    }

    private void OpenTmdb()
    {
        _tmdb?.Dispose();
        _tmdb = null;
        string token;
        try { token = _protector?.Unprotect(_settings?.Settings.LocalMedia.ProtectedTmdbToken ?? "") ?? ""; }
        catch (Exception) { token = ""; }
        HasToken = !string.IsNullOrWhiteSpace(token);
        if (HasToken)
        {
            try { _tmdb = new(token, TmdbTransport?.Invoke(), ProxyEndpoint.CreateWebProxy(_settings?.Settings.Network.ProxyServer)); }
            catch (Exception) { HasToken = false; Notice = "已保存的 API 读访问令牌无效，请重新填写。"; }
        }
    }

    /// <summary>
    /// 设置页改了代理：换一个新的 TMDB 客户端，下一次搜索/扫描就走新代理。正在扫描时不打断它，
    /// 等这一轮收尾（<see cref="End"/>）再换 —— 中途 Dispose 正在用的 HttpClient 会让那一轮直接失败。
    /// </summary>
    private void OnProxyChanged(NetworkSettings network)
    {
        if (Busy) { _proxyChangedWhileBusy = true; return; }
        OpenTmdb();
    }

    public async Task ScanAsync()
    {
        if (!CanScan || _coordinator is null) return;
        var libraries = _coordinator.Libraries.Where(value => !string.IsNullOrWhiteSpace(value.SourceDirectory)).ToArray();
        if (libraries.Length == 0) { Notice = "请先添加并保存媒体库目录。"; return; }
        using var operation = Begin();
        var revision = _revision;
        ClearRows();
        try
        {
            _images = IsMoviePilot ? _moviePilot!.CaptureImageFetcher() : _tmdb!.FetchImageAsync;
            var files = new List<(LocalMediaLibrarySettings Library, LocalMediaSource Source)>();
            var scanFailures = new List<string>();
            var skippedAttempted = 0;
            foreach (var library in libraries)
            {
                operation.Token.ThrowIfCancellationRequested();
                Notice = $"正在扫描 {library.Name}…";
                try
                {
                    var sources = await Task.Run(() => LocalMediaOrganizer.Scan(library.SourceDirectory, library.Recursive, operation.Token), operation.Token);
                    foreach (var source in sources)
                    {
                        operation.Token.ThrowIfCancellationRequested();
                        if (_coordinator.HasWriteAttempt(library.Id, source.Path)) skippedAttempted++;
                        else files.Add((library, source));
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { scanFailures.Add(library.Name); }
            }
            foreach (var (library, source) in files)
            {
                var row = new LocalMediaRow(source, library.Id, library.Name) { ScanOrder = Rows.Count, PageEditable = Editable };
                row.PropertyChanged += RowChanged;
                Rows.Add(row);
                if (AttentionOnly) _attentionRows.Add(row);
            }
            OnPropertyChanged(nameof(HasVisibleRows));
            for (var index = 0; index < Rows.Count; index++)
            {
                operation.Token.ThrowIfCancellationRequested();
                var row = Rows[index];
                Notice = $"正在识别 {index + 1} / {Rows.Count}：{row.FileName}";
                try { await RecognizeRowAsync(row, revision, operation.Token, libraries.Single(value => value.Id == row.LibraryId)); }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) { if (revision == _revision) MarkRecognitionFailed(row, error); }
            }
            operation.Token.ThrowIfCancellationRequested();
            if (revision != _revision) return;
            Notice = scanFailures.Count > 0
                ? UiText.Format("扫描结束：{0} 个待处理文件，{1} 个可入库；{2} 个目录扫描失败：{3}。请检查目录是否在线及访问权限，再重新扫描。",
                    Rows.Count, Rows.Count(row => row.Ready), scanFailures.Count, string.Join("、", scanFailures))
                    + (skippedAttempted > 0 ? UiText.Format("已跳过 {0} 个已有入库回执的文件。", skippedAttempted) : "")
                : Rows.Count == 0
                ? skippedAttempted == 0 ? UiText.Translate("目录中没有可处理的视频文件。")
                    : UiText.Format("没有新的可识别视频；已跳过 {0} 个已有入库回执的文件。", skippedAttempted)
                : skippedAttempted > 0
                    ? UiText.Format("扫描完成：{0} 个待处理文件，{1} 个可入库，跳过 {2} 个已有入库回执的文件。",
                        Rows.Count, Rows.Count(row => row.Ready), skippedAttempted)
                    : UiText.Format("扫描完成：{0} 个待处理文件，{1} 个可入库。请核对后确认。", Rows.Count, Rows.Count(row => row.Ready));
        }
        catch (OperationCanceledException)
        {
            if (revision == _revision)
            {
                foreach (var row in Rows.Where(row => !row.Ready && !row.Attempted && !row.RetryAvailable))
                {
                    var active = row.Status == UiText.Translate("正在识别…");
                    row.Status = UiText.Translate(active ? "识别已停止，可单独重试" : "尚未识别，可单独重试");
                    row.Recognized = UiText.Translate(active ? "识别已停止" : "等待识别");
                    row.RetryAvailable = true;
                }
                Notice = UiText.Translate("扫描已停止；已完成的识别结果保留，当前文件可单独重试，其余文件尚未处理。未开始入库。");
            }
        }
        catch (Exception error) { if (revision == _revision) Notice = ErrorText(error); }
        finally { End(operation); }
    }

    /// <summary>只重新识别指定的失败文件；保留同批其他行与其已核对预览。</summary>
    public async Task RetryRecognitionAsync(LocalMediaRow row)
    {
        if (!_attached || Busy || _coordinator is null || !Rows.Contains(row) || !row.CanRetry || !ProviderReady) return;
        var library = _coordinator.Libraries.FirstOrDefault(value => value.Id == row.LibraryId);
        if (library is null) { Notice = UiText.Translate("媒体库已移除，请重新扫描。"); return; }
        using var operation = Begin();
        var revision = _revision;
        ClearPlan(row);
        row.ParsedMetadata = null;
        row.RetryAvailable = false;
        row.Status = UiText.Translate("正在识别…");
        row.Recognized = UiText.Translate("等待识别");
        try
        {
            _images = IsMoviePilot ? _moviePilot!.CaptureImageFetcher() : _tmdb!.FetchImageAsync;
            await RecognizeRowAsync(row, revision, operation.Token, library);
            Notice = UiText.Format("已重新识别 {0}；请核对预览后再确认入库。", row.FileName);
        }
        catch (OperationCanceledException)
        {
            if (revision == _revision && Rows.Contains(row))
            {
                row.Status = UiText.Translate("识别已停止，可单独重试");
                row.Recognized = UiText.Translate("识别已停止");
                row.RetryAvailable = true;
                Notice = UiText.Format("已停止识别 {0}；可再次重试。", row.FileName);
            }
        }
        catch (Exception error)
        {
            if (revision == _revision && Rows.Contains(row))
            {
                MarkRecognitionFailed(row, error);
                Notice = UiText.Format("重新识别 {0} 失败：{1}", row.FileName, row.Status);
            }
        }
        finally { End(operation); }
    }

    private async Task RecognizeRowAsync(LocalMediaRow row, int revision, CancellationToken token, LocalMediaLibrarySettings library)
    {
        row.Status = UiText.Translate("正在识别…");
        row.RetryAvailable = false;
        // 只发送相对目录文本，不将用户名和驱动器信息交给元数据服务。
        var context = Path.GetRelativePath(row.Source.RootPath, row.SourcePath);
        LocalLibraryContent.Validate(library.ContentType);
        if (IsMoviePilot)
        {
            var recognized = await _moviePilot!.RecognizeLocalFileAsync(context, token);
            await SetPlanAsync(row, FromMoviePilot(recognized), recognized.Detail.Media.ConnectionStamp, revision, token);
        }
        else
        {
            var parsed = LocalLibraryContent.Parse(context, library.ContentType);
            if (!string.IsNullOrWhiteSpace(parsed.Problem)) throw new InvalidOperationException(parsed.Problem);
            var match = await TmdbLocalMedia.MatchRequiredAsync(_tmdb!, parsed, token);
            var detail = await _tmdb!.DetailsAsync(match.Id, parsed.IsSeries, parsed.Season, parsed.Episode, token);
            await SetPlanAsync(row, FromTmdb(detail), "", revision, token);
        }
        row.RetryAvailable = false;
    }

    private void MarkRecognitionFailed(LocalMediaRow row, Exception error)
    {
        ClearPlan(row);
        row.ParsedMetadata = (error as MoviePilotLocalUnrecognizedException)?.ParsedMetadata;
        row.Status = UiText.Translate(ErrorText(error));
        row.Recognized = row.ParsedMetadata is { Title.Length: > 0 } parsed
            ? UiText.Format("已解析：{0}", parsed.Title) + (parsed.Year is { } year ? $" ({year})" : "")
                + (parsed.Season is { } season && parsed.Episode is { } episode ? $" · S{season:00}E{episode:00}" : "")
                + " · " + UiText.Translate("未匹配到媒体，需要校正")
            : UiText.Translate("需要校正");
        row.RetryAvailable = !row.Attempted;
        if (ReferenceEquals(CurrentRow, row)) OnCurrentRowChanged(row);
    }

    public async Task SearchAsync()
    {
        if (!CanCorrect || string.IsNullOrWhiteSpace(SearchText)) return;
        _loadingCorrection = true;
        Candidate = null;
        Candidates.Clear();
        _loadingCorrection = false;
        using var operation = Begin();
        _searchingCorrection = true;
        var revision = _revision;
        var query = SearchText;
        var series = ShowEpisodeFields;
        var unsupportedSeriesCandidates = false;
        var invalidIdentityCandidates = false;
        try
        {
            var library = CurrentLibrary ?? throw new InvalidOperationException("媒体库已移除，请重新扫描。");
            LocalLibraryContent.EnsureMatches(library.ContentType, series ? LocalMediaType.Episode : LocalMediaType.Movie);
            if (IsMoviePilot)
            {
                var results = await _moviePilot!.SearchAsync(query, operation.Token);
                if (revision != _revision) return;
                var typeMatches = results.Where(media => media.Type == (series ? "电视剧" : "电影")).ToArray();
                var candidates = typeMatches.Where(media => MoviePilotService.IsValidLocalMediaCandidate(media)
                    && (!series || string.Equals(media.MediaSource, "themoviedb", StringComparison.OrdinalIgnoreCase))).ToArray();
                invalidIdentityCandidates = typeMatches.Any(media => !MoviePilotService.IsValidLocalMediaCandidate(media));
                unsupportedSeriesCandidates = series && typeMatches.Any(media => MoviePilotService.IsValidLocalMediaCandidate(media)
                    && !string.Equals(media.MediaSource, "themoviedb", StringComparison.OrdinalIgnoreCase));
                foreach (var result in candidates)
                    Candidates.Add(new(result.Confirmation.Replace('\n', ' '), result.MediaId!, series) { MoviePilot = result });
                if (unsupportedSeriesCandidates || invalidIdentityCandidates)
                    Notice = UiText.Translate(unsupportedSeriesCandidates
                        ? candidates.Length == 0
                            ? "电视剧单集校验目前只支持有效的 TMDB 来源，请切换到可核验候选后校正。"
                            : "已隐藏无法核对单集或身份无效的候选；请从有效 TMDB 来源结果中选择并核对季集。"
                        : "已隐藏来源编号无效的候选；请从可核验的结果中选择。");
            }
            else
            {
                var (results, complete) = await _tmdb!.SearchAsync(query, series, null, operation.Token);
                if (revision != _revision) return;
                foreach (var result in results) Candidates.Add(new($"{result.Title} ({result.Year}) · TMDB {result.Id}", result.Id, series));
                if (!complete)
                {
                    Notice = UiText.Translate("TMDB 还有更多结果。请核对当前候选，或用更具体的标题重新搜索。");
                    return;
                }
            }
            if (!unsupportedSeriesCandidates && !invalidIdentityCandidates)
                Notice = Candidates.Count == 0 ? "没有匹配的作品，请换一个关键词。" : "请选择正确作品，核对季集，再更新预览。";
        }
        catch (OperationCanceledException) { if (revision == _revision) Notice = "搜索已停止。"; }
        catch (Exception error) { if (revision == _revision) Notice = ErrorText(error); }
        finally { _searchingCorrection = false; End(operation); }
    }

    public async Task CorrectAsync()
    {
        if (!CanChooseCandidate || CurrentRow is not { } row || Candidate is not { } candidate) return;
        var library = _coordinator?.Libraries.FirstOrDefault(value => value.Id == row.LibraryId);
        if (library is null) { Notice = "媒体库已移除，请重新扫描。"; return; }
        using var operation = Begin();
        var revision = _revision;
        ClearPlan(row);
        try
        {
            LocalLibraryContent.EnsureMatches(library.ContentType, candidate.Series ? LocalMediaType.Episode : LocalMediaType.Movie);
            var season = candidate.Series ? ReadNumber(SeasonText, 0, "季号") : (int?)null;
            var episode = candidate.Series ? ReadNumber(EpisodeText, 1, "集号") : (int?)null;
            if (IsMoviePilot)
            {
                var recognized = await _moviePilot!.ResolveLocalMediaAsync(candidate.MoviePilot!, season, episode, operation.Token);
                await SetPlanAsync(row, FromMoviePilot(recognized), recognized.Detail.Media.ConnectionStamp, revision, operation.Token);
                _images = _moviePilot.CaptureImageFetcher();
            }
            else
            {
                var detail = await _tmdb!.DetailsAsync(candidate.Id, candidate.Series, season, episode, operation.Token);
                await SetPlanAsync(row, FromTmdb(detail), "", revision, operation.Token);
                _images = _tmdb.FetchImageAsync;
            }
            Notice = "预览已更新，请核对新的目标。";
        }
        catch (OperationCanceledException) { Notice = "校正已停止。"; }
        catch (Exception error) { row.Status = ErrorText(error); Notice = row.Status; }
        finally { End(operation); }
    }

    private async Task SetPlanAsync(LocalMediaRow row, LocalMediaMetadata metadata, string stamp, int revision, CancellationToken token)
    {
        if (_coordinator is null) throw new InvalidOperationException("媒体库服务不可用。");
        var library = _coordinator.Libraries.FirstOrDefault(value => value.Id == row.LibraryId)
            ?? throw new InvalidOperationException("媒体库已移除，请重新扫描。");
        LocalLibraryContent.EnsureMatches(library.ContentType, metadata.MediaType);
        var metadataRoot = _coordinator.MetadataRoot;
        var plan = await Task.Run(() => LocalMediaOrganizer.Prepare(row.Source, metadataRoot, row.LibraryName, metadata, token), token);
        token.ThrowIfCancellationRequested();
        if (revision != _revision || IsMoviePilot && !_moviePilot!.IsCurrentConnection(stamp)) throw new OperationCanceledException();
        row.Plan = plan;
        row.ConnectionStamp = stamp;
        row.VideoPath = plan.VideoPath;
        row.Recognized = metadata.Title + (metadata.Year is { } year ? $" ({year})" : "")
            + (metadata.MediaType == LocalMediaType.Episode ? $" · S{metadata.Season:00}E{metadata.Episode:00}" : "")
            + $" · {metadata.MediaSource} {metadata.MediaId}";
        row.Status = "待确认（原文件不改动）";
        row.RetryAvailable = false;
        row.ParsedMetadata = null;
        row.Ready = row.Selected = true;
    }

    public async Task ApplyAsync()
    {
        if (!CanApply || Confirm is null || _images is null || _coordinator is null) return;
        var selected = Rows.Where(row => row.Ready && row.Selected && row.Plan is not null)
            .Select(row => (Row: row, Plan: row.Plan!)).ToArray();
        if (selected.Length == 0) return;
        var revision = _revision;
        using var operation = Begin();
        try
        {
            if (!CheckMetadataRoot()) return;
            const int previewLimit = 5;
            var text = UiText.Format("确认入库 {0} 个文件。", selected.Length) + "\n"
                + UiText.Format("文件保持原位：不改名、不移动、不创建硬链接或软链接。\n元数据目录：{0}", selected[0].Plan.MetadataRoot) + "\n\n"
                + string.Join("\n\n", selected.Take(previewLimit).Select(item => $"{item.Row.SourcePath}\n→ {item.Row.Recognized}\n{item.Plan.Sidecars.First().Path}"))
                + (selected.Length > previewLimit ? "\n\n" + UiText.Format("其余 {0} 个选中文件会一并入库。", selected.Length - previewLimit) : "")
                + "\n\n" + UiText.Translate("写入 NFO、海报与剧照；同名元数据不覆盖。");
            if (!await Confirm(text) || revision != _revision || operation.IsCancellationRequested) return;
            if (!CheckMetadataRoot()) return;
            foreach (var (row, plan) in selected)
            {
                operation.Token.ThrowIfCancellationRequested();
                if (!CheckMetadataRoot(plan)) return;
                row.Status = "正在入库…";
                LocalMediaResult result;
                try { result = await _coordinator.ExecuteManualAsync(row.LibraryId, plan, _images, operation.Token); }
                catch (Exception error)
                {
                    if (!CheckMetadataRoot(plan)) return;
                    ClearExecutedPlan(row, plan);
                    row.Status = error is OperationCanceledException
                        ? UiText.Translate("已停止后续处理，请核对列表中已经执行的结果。")
                        : UiText.Translate(ErrorText(error));
                    throw;
                }
                row.ImportSucceeded = result.Success;
                ClearExecutedPlan(row, plan);
                row.Results = result.Items;
                row.Status = result.Summary;
                row.ResultDetails = string.Join("\n", result.Items.Select(item => $"{(item.Success ? "完成" : "失败")} · {item.Path}\n{item.Message}"));
                if (result.Cancelled) break;
            }
            Notice = "本轮处理结束。逐项结果保留在列表中；已写入的元数据不会因取消而自动撤销。";
        }
        catch (OperationCanceledException) { Notice = "已停止后续处理，请核对列表中已经执行的结果。"; }
        catch (Exception error) { Notice = ErrorText(error); }
        finally { End(operation); }

        bool CheckMetadataRoot(LocalMediaPlan? currentPlan = null)
        {
            if (currentPlan is null ? selected.All(item => _coordinator.UsesCurrentMetadataRoot(item.Plan))
                : _coordinator.UsesCurrentMetadataRoot(currentPlan)) return true;
            Invalidate(UiText.Translate("元数据目录已变化，请重新扫描或校正后确认。"), save: false);
            return false;
        }

        void ClearExecutedPlan(LocalMediaRow row, LocalMediaPlan plan)
        {
            row.Attempted = _coordinator.HasPlanWriteAttempt(row.LibraryId, plan);
            row.Ready = row.Selected = false;
            row.Plan = null;
            row.RetryAvailable = !row.Attempted;
        }
    }

    private static LocalMediaMetadata FromMoviePilot(MoviePilotLocalRecognition value) => Services.LocalLibraryCoordinator.FromMoviePilot(value);

    private static LocalMediaMetadata FromTmdb(TmdbLocalMetadata value) => Services.LocalLibraryCoordinator.FromTmdb(value);
    private static int ReadNumber(string value, int minimum, string label) => int.TryParse(value, out var number) && number >= minimum
        ? number : throw new InvalidOperationException($"请填写有效的{label}（至少 {minimum}）。");
    private static string ErrorText(Exception error) => error is IOException or UnauthorizedAccessException or InvalidOperationException or MoviePilotException
        or TmdbException
        ? error.Message : "处理失败，请检查网络、目录权限及识别服务配置。";

    private CancellationTokenSource Begin()
    {
        var source = new CancellationTokenSource();
        _operation = source;
        Busy = true;
        Changed();
        return source;
    }
    private void End(CancellationTokenSource source)
    {
        if (ReferenceEquals(_operation, source)) _operation = null;
        Busy = false;
        if (_proxyChangedWhileBusy)
        {
            _proxyChangedWhileBusy = false;
            OpenTmdb();
        }
        Changed();
    }
    public void Stop() => _operation?.Cancel();
    private void RowChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not LocalMediaRow row || args.PropertyName is not (nameof(LocalMediaRow.Selected) or nameof(LocalMediaRow.Ready))) return;
        var changed = row.Ready && row.Selected ? _readySelection.Add(row) : _readySelection.Remove(row);
        if (changed) NotifySelectionChanged();
        if (!AttentionOnly || args.PropertyName != nameof(LocalMediaRow.Ready)) return;
        if (row.NeedsAttention)
        {
            var index = 0;
            while (index < _attentionRows.Count && _attentionRows[index].ScanOrder < row.ScanOrder) index++;
            if (index == _attentionRows.Count || !ReferenceEquals(_attentionRows[index], row))
                _attentionRows.Insert(index, row);
        }
        else
        {
            _attentionRows.Remove(row);
        }
        OnPropertyChanged(nameof(HasVisibleRows));
    }
    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(ApplyLabel));
    }
    partial void OnAttentionOnlyChanged(bool value)
    {
        _attentionRows.Clear();
        if (value)
            foreach (var row in Rows.Where(row => row.NeedsAttention)) _attentionRows.Add(row);
        OnPropertyChanged(nameof(VisibleRows));
        OnPropertyChanged(nameof(HasVisibleRows));
    }
    partial void OnBusyChanged(bool value)
    {
        foreach (var row in Rows) row.PageEditable = !value;
    }
    private void ClearRows()
    {
        foreach (var row in Rows) row.PropertyChanged -= RowChanged;
        Rows.Clear();
        _attentionRows.Clear();
        _readySelection.Clear();
        OnPropertyChanged(nameof(HasVisibleRows));
        NotifySelectionChanged();
        CurrentRow = null;
        Candidates.Clear();
    }
    private void Invalidate(string notice = "选项已变化，请重新扫描或校正。", bool save = true)
    {
        if (!_attached) return;
        _revision++;
        Stop();
        foreach (var row in Rows.Where(row => !row.Attempted))
        {
            row.Plan = null; row.ParsedMetadata = null; row.Ready = row.Selected = false; row.Status = "预览已失效";
        }
        Candidate = null;
        Candidates.Clear();
        Notice = notice;
        if (save && _settings is not null)
        {
            _settings.Settings.LocalMedia.Provider = IsMoviePilot ? "moviepilot" : "momoka";
            try { if (!_settings.TrySave()) throw new IOException(); }
            catch (Exception) { Notice = "选项已更改，但未保存成功，请检查本机设置文件权限。"; }
        }
        Changed();
    }
    private void Changed()
    {
        foreach (var name in new[] { nameof(Editable), nameof(IsMoviePilot), nameof(IsMomoka), nameof(ProviderReady), nameof(CanScan), nameof(CanApply), nameof(CanCorrect), nameof(CanChooseCandidate), nameof(ShowCorrection), nameof(ShowEpisodeFields), nameof(TokenStatus), nameof(ApplyLabel), nameof(CurrentFileName), nameof(CanChooseSearchType) })
            OnPropertyChanged(name);
        LibrariesStateChanged();
    }
    partial void OnProviderIndexChanged(int value)
    {
        if (!_attached) return;
        Invalidate();
        if (_coordinator is not null) _ = _coordinator.RecognitionChangedAsync(retryRecognition: true);
    }
    private void ClearPlan(LocalMediaRow row)
    {
        if (row.Attempted) return;
        row.Plan = null;
        row.ConnectionStamp = "";
        row.VideoPath = "";
        row.Ready = row.Selected = false;
        row.Status = "请更新预览后再确认";
        Changed();
    }
    private void CorrectionChanged()
    {
        if (!_loadingCorrection && CurrentRow is { } row)
        {
            _revision++;
            Stop();
            ClearPlan(row);
        }
    }
    partial void OnCandidateChanged(LocalMediaCandidate? value) { CorrectionChanged(); Changed(); }
    partial void OnSearchTypeIndexChanged(int value) { CorrectionChanged(); Candidate = null; Candidates.Clear(); Changed(); }
    partial void OnSearchTextChanged(string value) { CorrectionChanged(); Candidate = null; Candidates.Clear(); }
    partial void OnSeasonTextChanged(string value) => CorrectionChanged();
    partial void OnEpisodeTextChanged(string value) => CorrectionChanged();
    partial void OnCurrentRowChanged(LocalMediaRow? value)
    {
        if (_searchingCorrection)
        {
            _revision++;
            Stop();
        }
        _loadingCorrection = true;
        Candidate = null; Candidates.Clear();
        if (value is not null)
        {
            var name = LocalMediaName.Parse(Path.GetRelativePath(value.Source.RootPath, value.SourcePath));
            var parsed = value.ParsedMetadata;
            SearchText = parsed is { Title.Length: > 0 } ? parsed.Title : name.Title;
            SearchTypeIndex = CurrentLibrary?.ContentType switch
            {
                LocalMediaLibraryType.Movies => 0,
                LocalMediaLibraryType.Series => 1,
                _ => parsed?.MediaType switch { "电视剧" => 1, "电影" => 0, _ => name.IsSeries ? 1 : 0 }
            };
            SeasonText = (parsed is not null ? parsed.Season : name.Problem.Length == 0 ? name.Season : null)?.ToString(CultureInfo.InvariantCulture) ?? "";
            EpisodeText = (parsed is not null ? parsed.Episode : name.Problem.Length == 0 ? name.Episode : null)?.ToString(CultureInfo.InvariantCulture) ?? "";
        }
        _loadingCorrection = false;
        Changed();
    }
    public void Dispose()
    {
        _attached = false;
        _revision++;
        Stop();
        ShellPrefs.ProxyChanged -= OnProxyChanged;
        _tmdb?.Dispose();
        if (_coordinator is not null) _coordinator.Changed -= LibrariesChanged;
        foreach (var row in Rows) { row.Plan = null; row.Ready = false; row.PropertyChanged -= RowChanged; }
        Changed();
    }
}
