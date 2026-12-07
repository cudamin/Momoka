using System.Collections.ObjectModel;
using System.Text.Json;
using System.ComponentModel;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;

namespace DanmakuReview;

internal static class Program
{
    private static async Task<int> Main()
    {
        var sendProbeFailures = await SendProbeTests.RunAsync();
        PrivacyTests.Register();
        Momoka.Tests.TestHarness.Test("R14-004 current panel refreshes sources after connection changes", () =>
        {
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.SeedForTest();
            endpoint.Sources = [new("danmu_api", DanmakuSource.DanmuApi)];
            endpoint.DanmakuConnectionVersion++;
            panel.ConnectionChanged();
            Momoka.Tests.Assert.Equal(DanmakuSource.DanmuApi, panel.SelectedSource);
            Momoka.Tests.Assert.Equal("搜索danmu_api", panel.SearchLabel);
        });
        Momoka.Tests.TestHarness.Test("R14-007 danmu_api 手动搜索把季与播出年份送到宿主", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint { Sources = [new("danmu_api", DanmakuSource.DanmuApi)] };
            var panel = new Panel(endpoint);
            panel.SeedForTest();
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.SeasonDateVisibility);
            panel.SetSearchFields("2", "2024");
            panel.StartSearch();
            Momoka.Tests.Assert.Equal(2, endpoint.SearchSeason);
            Momoka.Tests.Assert.Equal(2024, endpoint.SearchYear);
            endpoint.CompleteSearch(new DandanPlayEpisode(230001, "anonymous", "episode 1", Season: 2, AirDate: "2024-04-07"));
            context.Drain();
            Momoka.Tests.Assert.Equal(1, panel.Count);
        });
        Momoka.Tests.TestHarness.Test("R14-007 官方来源隐藏季与播出年份输入", () =>
        {
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.SeedForTest();
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.SeasonDateVisibility);
            panel.ChooseSource(DanmakuSource.DanmuApi);
            Momoka.Tests.Assert.Equal(Visibility.Visible, panel.SeasonDateVisibility);
            panel.ChooseSource(DanmakuSource.DandanPlay);
            Momoka.Tests.Assert.Equal(Visibility.Collapsed, panel.SeasonDateVisibility);
        });
        foreach (var valid in new[] { false, true })
            Momoka.Tests.TestHarness.Test("R14-006 missing custom endpoint hides dependent settings " + valid, () =>
            {
                var settings = Settings();
                settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
                settings.Danmaku.DanmuApiBaseUrl = valid ? "https://source.invalid/" : "";
                var labels = new SettingsRows(settings).Labels();
                Momoka.Tests.Assert.True(labels.Contains("启用弹幕") && labels.Contains("弹幕来源") && labels.Contains("danmu_api 地址"));
                Momoka.Tests.Assert.Equal(valid, labels.Contains("自动匹配弹幕"));
                Momoka.Tests.Assert.Equal(valid, labels.Contains("弹幕字体"));
            });
        Momoka.Tests.TestHarness.Test("R-003 旧令牌可以清除，保存失败时来源仍不可用", () =>
        {
            var settings = Settings();
            settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            settings.Danmaku.ProtectedDanmuApiToken = "anonymous-saved-value";
            var rows = new SettingsRows(settings) { CanSave = false };
            var clear = rows.ClearTokenRow();
            Momoka.Tests.Assert.True(rows.Labels().Contains("danmu_api 地址"));
            Momoka.Tests.Assert.False(rows.Labels().Contains("自动匹配弹幕"));
            clear.Run();
            Momoka.Tests.Assert.Equal("anonymous-saved-value", settings.Danmaku.ProtectedDanmuApiToken);
            Momoka.Tests.Assert.Equal(0, rows.Refreshes);
            Momoka.Tests.Assert.True(rows.Labels().Contains("danmu_api 旧令牌"));

            rows.CanSave = true;
            clear.Run();
            Momoka.Tests.Assert.Equal("", settings.Danmaku.ProtectedDanmuApiToken);
            Momoka.Tests.Assert.Equal(1, rows.Refreshes);
            Momoka.Tests.Assert.False(rows.Labels().Contains("danmu_api 旧令牌"));
            Momoka.Tests.Assert.True(rows.Labels().Contains("自动匹配弹幕"));
        });
        Momoka.Tests.TestHarness.Test("R14-005 closing an old panel does not cancel resident replacement search", () =>
        {
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.Close();
            Momoka.Tests.Assert.Equal(0, endpoint.Cancellations);
        });
        Momoka.Tests.TestHarness.Test("R14-005 close cancels only its own pending search token", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.StartSearch();
            panel.Close();
            Momoka.Tests.Assert.True(endpoint.SearchToken.IsCancellationRequested);
            Momoka.Tests.Assert.Equal(0, endpoint.Cancellations);
            endpoint.CompleteSearch(new(10001, "late", "one"));
            context.Drain();
            Momoka.Tests.Assert.Equal(0, panel.Count);
        });
        Momoka.Tests.TestHarness.Test("R14-003 service off/on keeps current draft while revoking send context", () =>
        {
            var settings = Settings();
            settings.Danmaku.AutoMatch = false;
            var host = new Host(settings);
            host.Seed(new(10001, "anonymous", "one"));
            host.DanmakuDraft = "draft";
            var original = host.InputContext;
            settings.Danmaku.Enabled = false;
            host.Change();
            Momoka.Tests.Assert.Equal("draft", host.DanmakuDraft);
            Momoka.Tests.Assert.True(original != host.InputContext);
            settings.Danmaku.Enabled = true;
            host.Change();
            Momoka.Tests.Assert.Equal("draft", host.DanmakuDraft);
            host.ResetForNewVideo();
            Momoka.Tests.Assert.Equal("", host.DanmakuDraft);
        });
        foreach (var switched in new[] { false, true })
            Momoka.Tests.TestHarness.Test($"danmaku source late search switched={switched}", () =>
            {
                using var context = new QueueContext();
                SynchronizationContext.SetSynchronizationContext(context);
                var endpoint = new PanelEndpoint();
                var panel = new Panel(endpoint);
                panel.ChooseSource(DanmakuSource.DanmuApi);
                panel.StartSearch();
                if (switched) panel.ChooseSource(DanmakuSource.DandanPlay);
                endpoint.CompleteSearch(new DandanPlayEpisode(230001, "anonymous custom result", "episode 1"));
                context.Drain();
                Momoka.Tests.Assert.Equal(switched ? 0 : 1, panel.Count);
                Momoka.Tests.Assert.True(panel.SearchEnabled);
                if (!switched)
                {
                    panel.LoadFirst();
                    Momoka.Tests.Assert.Equal(DanmakuSource.DanmuApi, endpoint.LoadSource!.Value);
                    Momoka.Tests.Assert.Equal(230001L, endpoint.LoadedId!.Value);
                }
            });
        Momoka.Tests.TestHarness.Test("danmaku rejects stale displayed instance result", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.StartSearch();
            endpoint.CompleteSearch(new DandanPlayEpisode(230001, "old instance", "episode 1"));
            context.Drain();
            endpoint.DanmakuConnectionVersion++;
            panel.LoadFirst();
            Momoka.Tests.Assert.Null(endpoint.LoadSource);
        });
        Momoka.Tests.TestHarness.Test("danmaku rejects in-flight changed instance response", () =>
        {
            using var context = new QueueContext();
            SynchronizationContext.SetSynchronizationContext(context);
            var endpoint = new PanelEndpoint();
            var panel = new Panel(endpoint);
            panel.StartSearch();
            endpoint.DanmakuConnectionVersion++;
            endpoint.CompleteSearch(new DandanPlayEpisode(230001, "old instance", "episode 1"));
            context.Drain();
            Momoka.Tests.Assert.Equal(0, panel.Count);
            Momoka.Tests.Assert.True(panel.SearchEnabled);
        });
        foreach (var change in new[] { "related", "address", "token" })
            foreach (var dandan in new[] { false, true })
                Momoka.Tests.TestHarness.Test($"danmaku reload identity {change} dandan={dandan}", () =>
                {
                    var settings = Settings();
                    settings.Danmaku.Source = dandan ? DanmakuSourceMode.Both : DanmakuSourceMode.DanmuApi;
                    var host = new Host(settings);
                    host.Seed(new DandanPlayEpisode(10002, "anonymous A result", "episode 1"));
                    if (dandan) host.SeedDandan(new DandanPlayEpisode(20001, "dandan result", "episode 1"));
                    if (change == "address") settings.Danmaku.DanmuApiBaseUrl = "https://source-b.invalid/";
                    else if (change == "token") settings.Danmaku.ProtectedDanmuApiToken = "different anonymous token";
                    else settings.Danmaku.WithRelated = !settings.Danmaku.WithRelated;
                    host.Change();
                    Momoka.Tests.Assert.Equal(change == "related", host.LoadSelections.Any(x => x.Source == DanmakuSource.DanmuApi));
                    Momoka.Tests.Assert.Equal(dandan, host.LoadSelections.Any(x => x.Source == DanmakuSource.DandanPlay));
                    Momoka.Tests.Assert.Equal(change == "address" && !dandan ? 1 : 0, host.AutoMatches);
                    Momoka.Tests.Assert.Equal((0, 0, "", ""), host.ResetSnapshot);
                });
        foreach (var original in new[] { DanmakuSourceMode.DandanPlay, DanmakuSourceMode.DanmuApi })
            foreach (var autoMatch in new[] { false, true })
                Momoka.Tests.TestHarness.Test($"DM-002 扩充来源保留原选择 original={original} auto={autoMatch}", () =>
                {
                    var settings = Settings();
                    settings.Danmaku.Source = original;
                    settings.Danmaku.AutoMatch = autoMatch;
                    var host = new Host(settings);
                    var custom = new DandanPlayEpisode(10002, "manual custom selection", "one");
                    var official = new DandanPlayEpisode(20001, "manual official selection", "one");
                    host.Seed(custom);
                    host.SeedDandan(official);
                    settings.Danmaku.Source = DanmakuSourceMode.Both;
                    host.Change();
                    var expected = original == DanmakuSourceMode.DandanPlay
                        ? (DanmakuSource.DandanPlay, official) : (DanmakuSource.DanmuApi, custom);
                    Momoka.Tests.Assert.Equal(autoMatch ? 1 : 0, host.AutoMatches);
                    var selections = autoMatch ? host.KeptSelections : host.LoadSelections;
                    Momoka.Tests.Assert.Equal(1, selections.Count);
                    Momoka.Tests.Assert.Equal(expected, selections[0]);
                });
        Momoka.Tests.TestHarness.Test("DM-002 缩减来源只重载保留选择，不再自动匹配", () =>
        {
            var settings = Settings();
            var host = new Host(settings);
            host.Seed(new(10002, "custom", "one"));
            var official = new DandanPlayEpisode(20001, "official", "one");
            host.SeedDandan(official);
            settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            host.Change();
            Momoka.Tests.Assert.Equal(0, host.AutoMatches);
            Momoka.Tests.Assert.Equal(1, host.LoadSelections.Count);
            Momoka.Tests.Assert.Equal((DanmakuSource.DandanPlay, official), host.LoadSelections[0]);
        });
        foreach (var pipeline in new[] { VideoPipelineKind.Integrated, VideoPipelineKind.Standalone })
            foreach (var source in new[] { DanmakuSourceMode.DandanPlay, DanmakuSourceMode.DanmuApi, DanmakuSourceMode.Both })
                Momoka.Tests.TestHarness.Test($"danmaku input preference {pipeline} {source}", () =>
                {
                    var settings = Settings();
                    settings.Danmaku.Source = source;
                    settings.Mpv.Pipeline = pipeline;
                    settings.Danmaku.ShowInput = true;
                    Momoka.Tests.Assert.Equal(DanmakuSourceRules.CanSend(source), new SettingsRows(settings).Labels().Contains("显示弹幕输入栏"));
                    settings.Danmaku.Show = false;
                    Momoka.Tests.Assert.False(new SettingsRows(settings).Labels().Contains("显示弹幕输入栏"));
                    settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
                    settings.Danmaku.Show = true;
                    Momoka.Tests.Assert.True(new SettingsRows(settings).Labels().Contains("显示弹幕输入栏"));
                    Momoka.Tests.Assert.True(settings.Danmaku.ShowInput);
                });
        Momoka.Tests.TestHarness.Test("review settings probe registration and restoration contract", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            Momoka.Tests.Assert.NotNull(root);
            var probe = File.ReadAllText(Path.Combine(root!.FullName, "src/Momoka.Shell/ShellNavigationProbe.ReviewSettings.cs"));
            var runner = File.ReadAllText(Path.Combine(root.FullName, "src/Momoka.Shell/ShellNavigationProbe.cs"));
            foreach (var width in new[] { 760, 1100 })
                Momoka.Tests.Assert.Contains($"ReviewSettingsAvailabilityAsync({width}), 60, section: ShellProbeSections.Settings", runner);
            foreach (var contract in new[] { "CreateMotionSettingsPage", "BeginSettingsFixtureVisit", "SelectRow", "AssertRow", "FrameInterpolationMode.Smooth",
                "FrameInterpolationMode.Off", "DanmakuSourceMode.DanmuApi", "DanmakuSourceMode.DandanPlay", "settings.Video.VideoSync == \"audio\"",
                "settings.Danmaku.ShowInput", "new RejectNetwork()", "SaveProbeScreenAsync", "page.Release()" })
                Momoka.Tests.Assert.Contains(contract, probe);
            Momoka.Tests.Assert.DoesNotContain("PlayAsync(", probe);
        });
        return Momoka.Tests.TestHarness.Run() == 0 && sendProbeFailures == 0 ? 0 : 1;
    }

    private static AppSettings Settings()
    {
        var settings = new AppSettings();
        settings.Danmaku.Enabled = true;
        settings.Danmaku.AutoMatch = true;
        settings.Danmaku.DanmuApiBaseUrl = "https://source-a.invalid/";
        return settings;
    }
}

internal sealed class QueueContext : SynchronizationContext, IDisposable
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();
    public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));
    internal void Drain() { while (_queue.TryDequeue(out var work)) work.Callback(work.State); }
    public void Dispose() => SynchronizationContext.SetSynchronizationContext(null);
}

internal enum Visibility { Visible, Collapsed }
internal sealed class RoutedEventArgs : EventArgs;
internal sealed class SelectionChangedEventArgs : EventArgs;
internal sealed class Control
{
    public bool IsEnabled { get; set; } = true;
    public Visibility Visibility { get; set; }
    public string Text { get; set; } = "anonymous title";
    public object? Content { get; set; }
    public object? SelectedItem { get; set; }
    public object? ItemsSource { get; set; }
    public string? DisplayMemberPath { get; set; }
    public int SelectedIndex { get; set; }
}

internal sealed class PanelEndpoint
{
    internal bool DanmakuShown => true;
    internal bool DanmakuAvailable => true;
    internal IReadOnlyList<DanmakuSourceOption> Sources { get; set; } = [new("弹弹play", DanmakuSource.DandanPlay)];
    internal IReadOnlyList<DanmakuSourceOption> DanmakuSearchSources() => Sources;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    private readonly TaskCompletionSource<DandanPlaySearchResult> _pending = new();
    internal int DanmakuConnectionVersion { get; set; }
    internal int DanmakuCandidatesVersion { get; set; }
    internal DanmakuSource SearchSource { get; private set; }
    internal int? SearchSeason { get; private set; }
    internal int? SearchYear { get; private set; }
    internal DanmakuSource? LoadSource { get; private set; }
    internal long? LoadedId { get; private set; }
    internal int Cancellations { get; private set; }
    internal CancellationToken SearchToken { get; private set; }
    internal Task<DandanPlaySearchResult> SearchDanmakuAsync(string title, string episode, int? season, int? year,
        DanmakuSource source, CancellationToken cancellationToken)
    { SearchSource = source; SearchSeason = season; SearchYear = year; SearchToken = cancellationToken; return _pending.Task; }
    internal Task LoadDanmakuAsync(DandanPlayEpisode episode, DanmakuSource source)
    { LoadSource = source; LoadedId = episode.EpisodeId; return Task.CompletedTask; }
    internal void CompleteSearch(DandanPlayEpisode episode) => _pending.SetResult(new([episode], false));
    internal void CancelDanmakuSearch() => Cancellations++;
}

internal sealed partial class Panel(PanelEndpoint endpoint)
{
    private readonly PanelEndpoint? _viewModel = endpoint;
    private readonly ObservableCollection<DandanPlayEpisode> _results = [];
    private bool _closed = false;
    private CancellationTokenSource? _searchCancellation;
    private bool _sourceSeeding = false;
    private void Seed() { }
    private void SeedSourceModes() { }
    private void SeedCandidates() { }
    internal void SeedForTest() => SeedSources(_viewModel!);
    internal void ConnectionChanged() => OnPlayerChanged(_viewModel, new(nameof(PanelEndpoint.DanmakuConnectionVersion)));
    internal DanmakuSource SelectedSource => _searchSource;
    internal string SearchLabel => SearchButton.Content?.ToString() ?? "";
    private int _searchRequest;
    private DanmakuSource _searchSource;
    private DanmakuSource? _resultsSource;
    private int _resultsConnectionVersion;
    private readonly Control SearchButton = new(), TitleBox = new(), EpisodeBox = new(),
        SeasonBox = new() { Text = "" }, DateBox = new() { Text = "" },
        SeasonDateRow = new(), SessionMessage = new(), Results = new(), LoadButton = new(), SourceBox = new();
    private bool Current() => !_closed;
    internal int Count => _results.Count;
    internal bool SearchEnabled => SearchButton.IsEnabled;
    internal int Version => _searchRequest;
    internal Visibility SeasonDateVisibility => SeasonDateRow.Visibility;
    internal void SetSearchFields(string season, string year) { SeasonBox.Text = season; DateBox.Text = year; }
    internal void StartSearch() => OnSearch(this, new());
    internal void ChooseSource(DanmakuSource source)
    { SourceBox.SelectedItem = new DanmakuSourceOption(source.ToString(), source); OnSourceChanged(this, new()); }
    internal void LoadFirst()
    { Results.SelectedItem = _results.Single(); OnLoad(this, new()); }
}

internal sealed partial class Host(AppSettings settings)
{
    private string _danmakuInputContext = "original";
    private readonly HashSet<string> _danmakuNativeRequests = [];
    private CancellationTokenSource? _danmakuSend;
    private bool _preserveDanmakuDraft;
    private bool DanmakuSending;
    internal string DanmakuDraft { get; set; } = "";
    private string DanmakuSendStatus = "";
    internal string InputContext => _danmakuInputContext;
    internal void ResetForNewVideo() => ResetDanmakuInput();
    private AppSettings Settings { get; } = settings;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly EmbyItem? _nowPlaying = new() { Type = EmbyItemType.Movie, Name = "anonymous movie" };
    private string _danmakuConnection = "";
    private string _danmuApiConnection = "";
    private DanmakuSourceMode _danmakuSourceMode = settings.Danmaku.Source;
    internal int DanmakuConnectionVersion { get; private set; }
    private DandanPlayEpisode? _danmakuEpisode;
    private DandanPlayEpisode? _danmakuDanmuApiEpisode;
    private IReadOnlyList<DanmakuComment> _danmakuComments = [];
    private bool _danmakuFetched;
    private int _danmakuDandanCount, _danmakuDanmuApiCount;
    private string _danmakuLabel = "", _danmakuWarning = "", _danmakuSourceSummary = "";
    private long _danmakuTransfer;
    private bool DanmakuAvailable => DanmakuSourceRules.IsAvailable(Settings);
    private string DanmakuStatus { get; set; } = "";
    private string DefaultDanmakuStatus => "anonymous default";
    internal IReadOnlyList<(DanmakuSource Source, DandanPlayEpisode Episode)> LoadSelections { get; private set; } = [];
    internal string? LoadEndpoint { get; private set; }
    internal int AutoMatches { get; private set; }
    internal IReadOnlyList<(DanmakuSource Source, DandanPlayEpisode Episode)> KeptSelections { get; private set; } = [];
    internal (int DandanCount, int CustomCount, string Label, string Warning) ResetSnapshot =>
        (_danmakuDandanCount, _danmakuDanmuApiCount, _danmakuLabel, _danmakuWarning);
    internal void Seed(DandanPlayEpisode episode)
    {
        _danmakuDanmuApiEpisode = DanmakuSourceRules.IncludesDanmuApi(Settings.Danmaku.Source) ? episode : null;
        _danmakuDandanCount = 2;
        _danmakuDanmuApiCount = 3;
        _danmakuLabel = "previous label";
        _danmakuWarning = "previous warning";
        _danmakuConnection = DanmakuConnection();
        _danmuApiConnection = DanmuApiConnection();
    }
    internal void SeedDandan(DandanPlayEpisode episode) =>
        _danmakuEpisode = DanmakuSourceRules.IncludesDandanPlay(Settings.Danmaku.Source) ? episode : null;
    internal void Change() => DanmakuSettingsChanged();
    private void RefreshDanmakuProperties() { }
    private void ClearDanmakuCandidates() { }
    private void RefreshDanmakuHeat() { }
    private void OnPropertyChanged(string name) { }
    private void CancelDanmakuRequests() { }
    private void RefreshDanmakuInput() { _ = DanmakuSending; _ = DanmakuSendStatus; _ = _preserveDanmakuDraft; }
    private Task ClearDanmakuAsync() => Task.CompletedTask;
    private Task PingDanmakuAsync() => Task.CompletedTask;
    private Task LoadSourcesAsync(IReadOnlyList<(DanmakuSource Source, DandanPlayEpisode Episode)> selections)
    { LoadSelections = selections; LoadEndpoint = Settings.Danmaku.DanmuApiBaseUrl; return Task.CompletedTask; }
    private Task AutoMatchDanmakuAsync(EmbyItem item,
        IReadOnlyList<(DanmakuSource Source, DandanPlayEpisode Episode)>? keep = null)
    { AutoMatches++; KeptSelections = keep ?? []; return Task.CompletedTask; }
    private Task ScheduleDanmakuPushAsync() => Task.CompletedTask;
    private Task PushDanmakuVisibilityAsync() => Task.CompletedTask;
}
