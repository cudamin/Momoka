using System.Text;
using System.Text.Json;
using Momoka.Diagnostics;
using Momoka.Infrastructure;

namespace Momoka.Scrobbling;

public sealed partial class ScrobblingService
{
    public const int RecordLimitPerProvider = 100;

    // Covers both sites at capacity even with escaped Unicode in every title and detail.
    private const int MaxRecordFileBytes = 1024 * 1024;
    private static readonly UTF8Encoding RecordEncoding = new(encoderShouldEmitUTF8Identifier: false);
    private readonly object _recordsGate = new();
    private readonly List<ScrobblingRecord> _records = [];
    private readonly string? _recordsPath;
    private readonly string? _recordsBackupPath;
    private bool _recordsLoaded;
    private bool _hasValidRecordFile;

    public IReadOnlyList<ScrobblingRecord> GetRecords(ScrobblingProvider provider)
    {
        lock (_recordsGate) return _records.Where(record => record.Provider == provider).Reverse().ToArray();
    }

    public ScrobblingRecord? GetLatestRecord(ScrobblingProvider provider)
    {
        lock (_recordsGate) return _records.FindLast(record => record.Provider == provider);
    }

    private bool TryLoadRecords()
    {
        if (_recordsLoaded || _recordsPath is null || _recordsBackupPath is null) return true;
        try
        {
            var records = ReadRecords(_recordsPath);
            _hasValidRecordFile = records is not null;
            records ??= ReadRecords(_recordsBackupPath);
            if (records is not null)
            {
                // Results produced while the file was locked come after the recovered history.
                var pending = _records.ToArray();
                _records.Clear();
                foreach (var record in records)
                    AppendRecord(record with { Title = CleanRecordText(record.Title, 160), Detail = CleanRecordText(record.Detail, 240) });
                foreach (var record in pending) AppendRecord(record);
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

    private static ScrobblingRecord[]? ReadRecords(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaxRecordFileBytes) throw new InvalidDataException();
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            var records = JsonSerializer.Deserialize<ScrobblingRecord[]>(bytes);
            if (records is null || records.Any(record => record is null || record.At == default
                || !Enum.IsDefined(record.Provider) || !Enum.IsDefined(record.Outcome)
                || string.IsNullOrWhiteSpace(record.Title) || string.IsNullOrWhiteSpace(record.Detail)))
                throw new InvalidDataException();
            return records;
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

    private void AddRecord(ScrobblingProvider provider, string? title, int? episodeNumber,
        ScrobblingRecordOutcome outcome, string detail, int? seasonNumber = null)
    {
        var safeTitle = CleanRecordText(title, 160);
        var safeDetail = CleanRecordText(detail, 240);
        // Serialize the full snapshot under the same lock as the append, so concurrent results cannot overwrite one another.
        lock (_recordsGate)
        {
            AppendRecord(new(DateTimeOffset.UtcNow, provider, safeTitle, episodeNumber, outcome, safeDetail)
            {
                SeasonNumber = seasonNumber
            });
            SaveRecords();
        }
        SetStatus(ProviderName(provider) + "：" + safeDetail);
    }

    private void AppendRecord(ScrobblingRecord record)
    {
        _records.Add(record);
        if (_records.Count(item => item.Provider == record.Provider) <= RecordLimitPerProvider) return;
        var oldest = _records.FindIndex(item => item.Provider == record.Provider);
        _records.RemoveAt(oldest);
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
