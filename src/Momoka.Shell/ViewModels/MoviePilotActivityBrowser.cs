using System.Collections.ObjectModel;
using Momoka.Diagnostics;
using Momoka.MoviePilot;

namespace Momoka.Shell.ViewModels;

/// <summary>Owns the activity dialog's calendar queries and independent day cursors.</summary>
internal sealed class MoviePilotActivityBrowser(
    MoviePilotService service, MoviePilotSubscription subscription, Func<bool> owns, bool history) : IDisposable
{
    private readonly SemaphoreSlim _reads = new(3);
    private int _loads;
    private CancellationTokenSource? _query;
    private int? _days;
    private DateOnly? _date;
    private string? _kind;
    private bool _legacy;
    private bool _expandAll;
    private bool _closed;
    private bool _refreshing;
    private DateOnly _today;

    internal ObservableCollection<Day> Days { get; } = [];
    internal bool Grouped => !_legacy && _days is not null && _date is null;
    internal string Notice { get; private set; } = "";
    internal event Action? Changed;
    internal bool Live => !_closed && service.Available && service.IsCurrentSubscription(subscription) && owns();

    internal Task SelectAsync(int? days, DateOnly? date, string? kind, DateOnly today)
    {
        if (!Live) return Task.CompletedTask;
        StopQuery();
        _query = new();
        _days = days;
        _date = date;
        _kind = kind;
        _today = today;
        _legacy = _expandAll = _refreshing = false;
        Notice = "";
        Days.Clear();
        if (Grouped) UpdateWindow();
        else Days.Add(new(_date) { Expanded = true });
        Changed?.Invoke();
        return LoadAsync(Days[0], ReadKind.First);
    }

    internal Task ExpandAsync(Day day, bool value)
    {
        if (!Live || !Days.Contains(day)) return Task.CompletedTask;
        if (!value) _expandAll = false;
        day.Expanded = value;
        Changed?.Invoke();
        return value && !day.Loaded && day.Failed is null ? LoadAsync(day, ReadKind.First) : Task.CompletedTask;
    }

    internal Task ExpandAllAsync(bool value)
    {
        if (!Live || !Grouped) return Task.CompletedTask;
        _expandAll = value;
        foreach (var day in Days) day.Expanded = value;
        Changed?.Invoke();
        return value ? Task.WhenAll(Days.Where(day => !day.Loaded && day.Failed is null).ToArray()
            .Select(day => LoadAsync(day, ReadKind.First))) : Task.CompletedTask;
    }

    internal Task MoreAsync(Day day) => LoadAsync(day, ReadKind.More);
    internal Task RetryAsync(Day day) => LoadAsync(day, day.Failed ?? ReadKind.First);

    internal async Task RefreshAsync(DateOnly today, bool quiet)
    {
        if (!Live || _query is null || _refreshing) return;
        var token = _query.Token;
        _refreshing = true;
        try
        {
            if (Grouped && _today != today)
            {
                _today = today;
                UpdateWindow();
                Changed?.Invoke();
            }

            var targets = Days.Where(day => (!quiet || day.Failed is null) &&
                (day.Expanded || (!quiet && (day.Date == _today || day.Loaded || day.Failed is not null))
                    || day.Items.Any(item => item.Status is "waiting" or "running")) &&
                (!quiet || !history || !day.Loaded || day.Items.Any(item => item.Status is "waiting" or "running"))).ToArray();
            await Task.WhenAll(targets.Select(day => LoadAsync(day, quiet ? ReadKind.Poll : ReadKind.Refresh)));
        }
        finally { if (Current(token)) _refreshing = false; }
    }

    internal async Task<string?> DetailsAsync(Day day, MoviePilotSubscriptionActivity item)
    {
        if (_query is null || !Live || !Days.Contains(day)) return null;
        var token = _query.Token;
        var detail = item.DetailsLoaded ? item
            : await service.SubscriptionActivityDetailAsync(subscription, item.EventId, token, history);
        // Details from an older revision of a running event cannot replace its new summary.
        return Current(token) && Days.Contains(day) && day.Items.Contains(item) ? detail.Details : null;
    }

    private void UpdateWindow()
    {
        var dates = Enumerable.Range(0, _days ?? 0).Select(offset => _today.AddDays(-offset)).ToArray();
        for (var index = Days.Count - 1; index >= 0; index--)
            if (!dates.Contains(Days[index].Date!.Value)) Days.RemoveAt(index);
        for (var index = 0; index < dates.Length; index++)
            if (index == Days.Count || Days[index].Date != dates[index])
                Days.Insert(index, new(dates[index]) { Expanded = index == 0 || _expandAll });
    }

    private async Task LoadAsync(Day day, ReadKind kind)
    {
        if (!Live || _query is null || !Days.Contains(day) || day.Busy
            || (kind == ReadKind.More && day.MoreCursor is null)) return;
        var token = _query.Token;
        var cursor = kind == ReadKind.More ? day.MoreCursor : null;
        var deferLegacy = false;
        _loads++;
        day.Busy = true;
        day.ShowLoading = kind != ReadKind.Poll;
        Changed?.Invoke();
        try
        {
            await _reads.WaitAsync(token);
            try
            {
                if (!Current(token) || !Days.Contains(day) || (kind == ReadKind.First && !day.Expanded)) return;
                var page = await service.SubscriptionActivityAsync(subscription, day.Date is null ? _days : null,
                    _kind, cursor, token, day.Date, history);
                if (!Current(token) || !Days.Contains(day)) return;
                if (day.Date is not null && !page.SupportsDateFilter)
                {
                    // An older server can ignore since/until and return other days' records.
                    if (_date is not null)
                    {
                        Notice = "当前 MoviePilot 版本不支持指定日期筛选。";
                        return;
                    }
                    deferLegacy = true;
                    return;
                }
                if (day.Date is { } exactDate &&
                    page.Items.Any(item => item.StartedAt is not { } time || DateOnly.FromDateTime(time.LocalDateTime) != exactDate))
                    throw new MoviePilotException("活动记录不在所选日期内，请重试。");
                if (cursor is not null) day.CheckCursor(cursor, page.NextCursor);
                day.Apply(page, kind);
            }
            finally { _reads.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!Current(token) || !Days.Contains(day)) return;
            Log.Warn("MoviePilot", "读取订阅活动失败", error);
            if (kind == ReadKind.Poll) return;
            day.Failed = kind;
            day.Error = Failure.Describe(error);
        }
        finally
        {
            _loads--;
            if (_closed && _loads == 0) _reads.Dispose();
            day.Busy = day.ShowLoading = false;
            if (Current(token))
            {
                if (deferLegacy) await UseLegacyAsync();
                else Changed?.Invoke();
            }
        }
    }

    private async Task UseLegacyAsync()
    {
        StopQuery();
        _query = new();
        _legacy = true;
        _refreshing = false;
        Notice = "当前 MoviePilot 版本不支持按天浏览，已显示时间范围内的活动。";
        Days.Clear();
        var day = new Day(null) { Expanded = true };
        Days.Add(day);
        Changed?.Invoke();
        await LoadAsync(day, ReadKind.First);
    }

    private bool Current(CancellationToken token) => Live && !token.IsCancellationRequested;

    private void StopQuery()
    {
        _query?.Cancel();
        _query?.Dispose();
        _query = null;
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        Changed = null;
        StopQuery();
        if (_loads == 0) _reads.Dispose();
    }

    internal enum ReadKind { First, More, Refresh, Poll }

    internal sealed class Day(DateOnly? date)
    {
        private string? _olderCursor;
        private string? _gapCursor;
        private HashSet<string>? _gapBoundary;
        private readonly HashSet<string> _olderCursors = new(StringComparer.Ordinal);
        private readonly HashSet<string> _gapCursors = new(StringComparer.Ordinal);

        internal DateOnly? Date { get; } = date;
        internal bool Expanded { get; set; }
        internal bool Busy { get; set; }
        internal bool ShowLoading { get; set; }
        internal bool Loaded { get; private set; }
        internal ReadKind? Failed { get; set; }
        internal string Error { get; set; } = "";
        internal IReadOnlyList<MoviePilotSubscriptionActivity> Items { get; private set; } = [];
        internal string? MoreCursor => _gapCursor ?? _olderCursor;

        internal void CheckCursor(string cursor, string? next)
        {
            var seen = _gapCursor is not null ? _gapCursors : _olderCursors;
            if (next is not null && (next == cursor || seen.Contains(next)))
                throw new MoviePilotException("活动分页标识无效，请重新读取");
            seen.Add(cursor);
        }

        internal void Apply(MoviePilotSubscriptionActivityPage page, ReadKind kind)
        {
            var known = Items.ToDictionary(item => item.EventId, StringComparer.Ordinal);
            var incoming = page.Items.Select(item =>
                known.TryGetValue(item.EventId, out var previous) && item == previous ? previous : item).ToArray();
            var incomingIds = incoming.Select(item => item.EventId).ToHashSet(StringComparer.Ordinal);
            if (!Loaded)
            {
                _olderCursor = page.NextCursor;
            }
            else if (kind is ReadKind.Poll or ReadKind.Refresh)
            {
                // If a poll found a full page with no overlap, keep access to the intervening
                // events as well as to the older pages already loaded before this refresh.
                if (page.NextCursor is null)
                {
                    _gapCursor = null;
                    _gapBoundary = null;
                    _gapCursors.Clear();
                    if (kind == ReadKind.Refresh)
                    {
                        _olderCursor = null;
                        _olderCursors.Clear();
                    }
                }
                else if (incoming.Length > 0 && !incomingIds.Overlaps(known.Keys))
                {
                    if (_gapCursor != page.NextCursor) _gapCursors.Clear();
                    _gapCursor = page.NextCursor;
                    _gapBoundary ??= known.Keys.ToHashSet(StringComparer.Ordinal);
                }
                else if (_gapBoundary is not null && incomingIds.Overlaps(_gapBoundary))
                {
                    _gapCursor = null;
                    _gapBoundary = null;
                    _gapCursors.Clear();
                }
            }
            else if (_gapCursor is not null)
            {
                _gapCursor = _gapBoundary is not null && !incomingIds.Overlaps(_gapBoundary) ? page.NextCursor : null;
                if (_gapCursor is null)
                {
                    _gapBoundary = null;
                    _gapCursors.Clear();
                }
            }
            else
            {
                _olderCursor = page.NextCursor;
            }

            var merge = kind == ReadKind.Refresh && page.NextCursor is null
                ? incoming
                : incoming.Concat(Items.Where(item => !incomingIds.Contains(item.EventId)))
                    .OrderByDescending(item => item.StartedAt).ThenByDescending(item => item.EventId, StringComparer.Ordinal).ToArray();
            Items = merge;
            Loaded = true;
            Failed = null;
            Error = "";
        }
    }
}
