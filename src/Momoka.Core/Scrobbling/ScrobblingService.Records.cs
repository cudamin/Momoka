using System.Text;
using System.Text.Json;
using Momoka.Diagnostics;
using Momoka.Infrastructure;

namespace Momoka.Scrobbling;

public sealed partial class ScrobblingService
{
    public const int RecordLimit = 100;

    // Covers the site at capacity even with escaped Unicode in every title and detail.
    private const int MaxRecordFileBytes = 1024 * 1024;
    private static readonly UTF8Encoding RecordEncoding = new(encoderShouldEmitUTF8Identifier: false);
    private readonly object _recordsGate = new();
    private readonly List<ScrobblingRecord> _records = [];
    private readonly string? _recordsPath;
    private readonly string? _recordsBackupPath;
    private bool _recordsLoaded;
    private bool _hasValidRecordFile;

    public IReadOnlyList<ScrobblingRecord> GetRecords()
    {
        lock (_recordsGate) return _records.AsEnumerable().Reverse().ToArray();
    }

    public ScrobblingRecord? GetLatestRecord()
    {
        lock (_recordsGate) return _records.Count == 0 ? null : _records[^1];
    }

    private bool TryLoadRecords()
    {
        if (_recordsLoaded || _recordsPath is null || _recordsBackupPath is null) return true;
        try
        {
            var records = ReadRecords(_recordsPath, out var dropped);
            _hasValidRecordFile = records is not null;
            if (records is null) records = ReadRecords(_recordsBackupPath, out dropped);
            if (records is not null)
            {
                // Results produced while the file was locked come after the recovered history.
                var pending = _records.ToArray();
                _records.Clear();
                foreach (var record in records)
                    AppendRecord(record with { Title = CleanRecordText(record.Title, 160), Detail = CleanRecordText(record.Detail, 240) });
                foreach (var record in pending) AppendRecord(record);
                _recordsLoaded = true;
                if (dropped) SaveRecords(); // 旧版豆瓣记录已随功能删除，顺手把文件改写成只剩 Bangumi。
            }
            _recordsLoaded = true;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Warn("scrobbling", "暂时无法读取本机打格子同步记录");
            return false;
        }
    }

    private static ScrobblingRecord[]? ReadRecords(string path, out bool dropped)
    {
        dropped = false;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaxRecordFileBytes) throw new InvalidDataException();
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            var stored = JsonSerializer.Deserialize<StoredRecord[]>(bytes)
                ?? throw new InvalidDataException();
            var records = new List<ScrobblingRecord>(stored.Length);
            foreach (var record in stored)
            {
                if (record is null) throw new InvalidDataException();
                // 旧版两站共用这个文件：0 是 Bangumi，1 是豆瓣。豆瓣整站已删除，旧记录不再展示。
                if (record.Provider is 1) { dropped = true; continue; }
                if (record.Provider is not (null or 0)) throw new InvalidDataException();
                if (record.At == default || !Enum.IsDefined(record.Outcome)
                    || string.IsNullOrWhiteSpace(record.Title) || string.IsNullOrWhiteSpace(record.Detail))
                    throw new InvalidDataException();
                records.Add(new(record.At, record.Title, record.EpisodeNumber, record.Outcome, record.Detail));
            }
            return records.ToArray();
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            Log.Warn("scrobbling", "本机打格子同步记录文件损坏");
            return null;
        }
    }

    /// <summary>旧文件的列。Provider 与 SeasonNumber 只为读旧记录和剔除豆瓣记录而留，不在新写入里出现。</summary>
    private sealed record StoredRecord(DateTimeOffset At, string Title, int? EpisodeNumber,
        ScrobblingRecordOutcome Outcome, string Detail, int? Provider = null, int? SeasonNumber = null);

    private void AddRecord(string? title, int? episodeNumber,
        ScrobblingRecordOutcome outcome, string detail)
    {
        var safeTitle = CleanRecordText(title, 160);
        var safeDetail = CleanRecordText(detail, 240);
        // Serialize the full snapshot under the same lock as the append, so concurrent results cannot overwrite one another.
        lock (_recordsGate)
        {
            AppendRecord(new(DateTimeOffset.UtcNow, safeTitle, episodeNumber, outcome, safeDetail));
            SaveRecords();
        }
        SetStatus("Bangumi：" + safeDetail);
    }

    private void AppendRecord(ScrobblingRecord record)
    {
        _records.Add(record);
        if (_records.Count <= RecordLimit) return;
        _records.RemoveAt(0);
    }

    private void SaveRecords()
    {
        if (_recordsPath is null || !TryLoadRecords()) return;
        try
        {
            // Preserve the last readable backup until a valid main file is available again.
            AtomicFile.WriteAllText(_recordsPath, JsonSerializer.Serialize(_records), RecordEncoding,
                _hasValidRecordFile ? _recordsBackupPath : null);
            _hasValidRecordFile = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or AggregateException)
        {
            Log.Warn("scrobbling", "无法保存本机打格子同步记录，本次结果仍可在应用内查看");
        }
    }

    private static string CleanRecordText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return "未知作品";
        var clean = new string(value.Where(character => !char.IsControl(character)).ToArray()).Trim();
        if (clean.Length == 0) return "未知作品";
        if (clean.Length <= maxLength) return clean;
        var length = char.IsSurrogatePair(clean, maxLength - 1) ? maxLength - 1 : maxLength;
        return clean[..length];
    }
}
