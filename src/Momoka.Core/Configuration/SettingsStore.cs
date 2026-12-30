using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Momoka.Diagnostics;
using Momoka.Infrastructure;

namespace Momoka.Configuration;

/// <summary>本次加载仍需保护的原件。只有重新加载才能解除，区别于可重试的普通写入失败。</summary>
public enum SettingsSavePause { None, OriginalUnavailable, LegacyProtection }

/// <summary>
/// Loads and saves settings.json. Load never throws: a corrupt file is preserved
/// under a new name and the app starts on defaults rather than refusing to launch.
/// </summary>
public sealed class SettingsStore(AppPaths paths, ISecretProtector protector)
{
    private const string Category = "settings";
    private static readonly UTF8Encoding SettingsEncoding = new(false);
    private readonly object _gate = new();
    private readonly Dictionary<string, LegacyRecoveryCopy> _legacyRecovery = new(StringComparer.Ordinal);
    // 编辑登记不能等待磁盘锁；滑块的热路径只递增代次，不快照、不做 IO。
    private readonly object _stateGate = new();
    private long _editVersion;
    private long _savedVersion;
    private bool _hasUnsavedChanges;
    private volatile SettingsSavePause _savePause;
    public SettingsSavePause SavePause => _savePause;

    /// <summary>包括会话直接保存的失败；所有页面读取同一份状态，而非各自记最后一次保存。</summary>
    public bool HasUnsavedChanges
    {
        get { lock (_stateGate) return _hasUnsavedChanges; }
    }

    public event EventHandler? SaveStateChanged;

    public AppPaths Paths { get; } = paths;

    private void PreserveUnreadableOriginal()
    {
        // 恢复副本也打不开时，仍优先提示旧版凭据保护失败。
        if (_savePause == SettingsSavePause.None) _savePause = SettingsSavePause.OriginalUnavailable;
    }

    /// <summary>普通启动先确定当前可恢复配置，再考虑旧产品数据目录；不用于只读自检。</summary>
    public string? PrepareStartupData(IEnumerable<string> priorRoots)
    {
        lock (_gate)
        {
            if (File.Exists(Paths.SettingsFile)) return null;
            // 只读检查当前恢复副本；旧凭据暂时无法保护时也保留其恢复优先级。
            if ((File.Exists(Paths.SettingsBackupFile)
                    && (TryRead(Paths.SettingsBackupFile, out _) || SavePause == SettingsSavePause.LegacyProtection))
                || (File.Exists(Paths.SettingsLegacyRecoveryFile) && TryRead(Paths.SettingsLegacyRecoveryFile, out _)))
                return null;
            return Paths.MigrateFromAny(priorRoots);
        }
    }

    public AppSettings Load()
    {
        lock (_gate)
        {
            _savePause = SettingsSavePause.None;
            _legacyRecovery.Clear();
            return LoadSettings();
        }
    }

    private AppSettings LoadSettings()
    {
        if (TryRead(Paths.SettingsFile, out var settings, out var mainVersion))
        {
            var backupVersion = ReadSchemaVersion(Paths.SettingsBackupFile);
            if (backupVersion is { } newerVersion
                && newerVersion > mainVersion
                && newerVersion <= AppSettings.CurrentSchemaVersion
                && TryRead(Paths.SettingsBackupFile, out var newerBackup))
            {
                Log.Warn(Category, $"主设置版本 {mainVersion} 低于备份版本 {newerVersion}，使用较新的备份恢复");
                return newerBackup;
            }

            return settings;
        }

        // 主文件缺失也走恢复路径：上次启动可能刚隔离坏文件，还没来得及重新保存就退出了。
        return LoadRecovery();
    }

    private AppSettings LoadRecovery()
    {
        if (TryRead(Paths.SettingsBackupFile, out var fromBackup))
            return fromBackup;

        if (TryRead(Paths.SettingsLegacyRecoveryFile, out var legacyRecovery))
        {
            Log.Warn(Category, "本机恢复备份不可用，已读取旧版设置的加密恢复副本");
            return legacyRecovery;
        }

        Log.Info(Category, "没有可用的设置文件，使用默认设置");
        return SettingsMigration.NewDefaults();
    }

    /// <summary>
    /// Loads only the copied, saved DPAPI-format document. Unlike ordinary startup, a diagnostic must
    /// fail rather than silently switch to backup/defaults or quarantine its input. No file writes.
    /// Legacy plaintext documents are deliberately not imported by self-check.
    /// </summary>
    public AppSettings LoadStrict() => SettingsMigration.FromStrictJson(
        File.ReadAllText(Paths.SettingsFile), "自检需要已保存的 DPAPI 格式设置，不导入旧明文设置或默认值");

    /// <summary>
    /// 把偏好设置导出成一个备份文件：只含偏好，不含身份和凭据（服务器、账号、令牌、设备 id 都不写；见
    /// <see cref="SettingsPreferences"/>），所以这个文件可以安全带到别的机器。写的是普通的 settings.json 形状，
    /// 自己也读得回来、也能手看。单独原子替换导出目标，绝不轮换本机设置和恢复副本。
    /// </summary>
    public void SaveBackup(string path, AppSettings settings)
    {
        var target = Path.GetFullPath(path);
        var normalized = BackupComparisonPath(target);
        if (new[] { Paths.SettingsFile, Paths.SettingsBackupFile, Paths.SettingsLegacyRecoveryFile }
            .Any(local => normalized.Equals(BackupComparisonPath(local), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("请选择本机设置和恢复文件之外的备份位置");
        // 只写用户选定的现有目录，不能让原子写入器重建已被移走的目录。
        if (!Directory.Exists(Path.GetDirectoryName(target))) throw new DirectoryNotFoundException("备份目录不存在");

        var document = SettingsPreferences.ToBackupDocument(settings);
        document.SchemaVersion = AppSettings.CurrentSchemaVersion;

        var json = JsonSerializer.Serialize(document, SettingsSerializer.WriteOptions);
        AtomicFile.WriteAllText(target, json, SettingsEncoding);
    }

    // 保存框可以经目录联接到达设置目录。逐级还原父目录，也保护暂时还不存在的恢复文件。
    private static string BackupComparisonPath(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            path = path.TrimEnd(' ', '.');
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
            else if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
                path = path[4..];
            // 普通 Win32 路径会展开已存在的短文件名。
            path = Path.GetFullPath(path);
        }
        var suffix = Path.GetFileName(path);
        for (var parent = Directory.GetParent(path); parent is not null; parent = parent.Parent)
        {
            if (parent.Exists && parent.Attributes.HasFlag(FileAttributes.ReparsePoint)
                && parent.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                return Path.Combine(target.FullName, suffix);
            suffix = Path.Combine(parent.Name, suffix);
        }
        return path;
    }

    /// <summary>
    /// 严格读取偏好备份。与 <see cref="LoadStrict"/> 一样，输入无效时抛出异常，原文件保持不变。
    /// </summary>
    public AppSettings ReadBackup(string path) => SettingsMigration.FromStrictJson(
        File.ReadAllText(path), "这个文件不是有效的 Momoka 配置备份", requirePreferences: true);

    internal long PendingVersion
    {
        get { lock (_stateGate) return _savedVersion < _editVersion ? _editVersion : 0; }
    }

    internal void RegisterDeferredChange()
    {
        lock (_stateGate) _editVersion++;
    }

    /// <summary>
    /// 必须由活设置的拥有线程调用。JsonElement 独立持有序列化结果；后台只读它，
    /// 不枚举 WinUI 正在绑定/编辑的对象或列表。捕获期间若有另一同步保存，旧代次作废。
    /// </summary>
    internal SettingsSaveSnapshot? CapturePendingSave(AppSettings settings)
    {
        var version = PendingVersion;
        if (version == 0) return null;
        try
        {
            var document = JsonSerializer.SerializeToElement(settings, SettingsSerializer.WriteOptions);
            return PendingVersion == version ? new(version, document) : null;
        }
        catch (Exception error)
        {
            RecordSaveFailure(version, error);
            throw;
        }
    }

    public void Save(AppSettings settings)
    {
        long version = 0;
        try
        {
            lock (_gate)
            {
                lock (_stateGate) version = ++_editVersion;
                // 原有同步调用者仍在调用线程捕获。只 Normalize 独立文档，不写回活设置。
                var document = JsonSerializer.SerializeToElement(settings, SettingsSerializer.WriteOptions);
                WriteSnapshot(new(version, document));
            }
            Log.Debug(Category, "设置已保存");
        }
        catch (Exception error)
        {
            RecordSaveFailure(version, error, notify: false);
            throw;
        }
        finally { NotifySaveStateChanged(); }
    }

    /// <summary>只提交稳定快照。与同步 Save 共用磁盘锁；晚来的旧快照不能覆盖新保存。</summary>
    internal bool TrySaveSnapshot(SettingsSaveSnapshot snapshot)
    {
        try
        {
            lock (_gate)
            {
                if (PendingVersion != snapshot.Version) return true;
                WriteSnapshot(snapshot);
            }
            Log.Debug(Category, "设置已保存");
            NotifySaveStateChanged();
            return true;
        }
        catch (Exception error)
        {
            RecordSaveFailure(snapshot.Version, error);
            return false;
        }
    }

    private void WriteSnapshot(SettingsSaveSnapshot snapshot)
    {
        // Saving a fallback from this run would replace the original even if protection now works.
        if (SavePause == SettingsSavePause.LegacyProtection) throw new LegacySettingsProtectionException();
        // 解锁不代表内存中的回退值已经追上原件。只有重新加载才能解除保护。
        if (SavePause != SettingsSavePause.None) throw new IOException("启动时无法读取原设置，已暂停保存。请确认文件可读后重启应用。");
        var document = snapshot.Document.Deserialize<AppSettings>(SettingsSerializer.ReadOptions)
            ?? throw new InvalidDataException("无法创建设置保存快照");
        var mainVersion = ReadSchemaVersion(Paths.SettingsFile);
        var backupVersion = ReadSchemaVersion(Paths.SettingsBackupFile);
        var savingVersion = document.SchemaVersion;
        EnsureNoNewerSchema(mainVersion, savingVersion);
        EnsureNoNewerSchema(backupVersion, savingVersion);
        SettingsMigration.Normalize(document);
        document.SchemaVersion = AppSettings.CurrentSchemaVersion;
        var json = JsonSerializer.Serialize(document, SettingsSerializer.WriteOptions);
        try
        {
            if (mainVersion is >= 2)
            {
                AtomicFile.WriteAllText(Paths.SettingsFile, json, SettingsEncoding, Paths.SettingsBackupFile);
            }
            else
            {
                PrepareProtectedRecoveryCopy(backupVersion, savingVersion);
                AtomicFile.WriteAllText(Paths.SettingsFile, json, SettingsEncoding);
            }
        }
        catch (LegacySettingsProtectionException)
        {
            _savePause = SettingsSavePause.LegacyProtection;
            throw;
        }
        _legacyRecovery.Clear();
        lock (_stateGate)
        {
            _savedVersion = Math.Max(_savedVersion, snapshot.Version);
            // 写盘期间的新编辑仍欠一次保存；旧成功不能清除较新的失败/欠项。
            if (_editVersion == snapshot.Version) _hasUnsavedChanges = false;
        }
    }

    private void PrepareProtectedRecoveryCopy(int? backupVersion, int savingVersion)
    {
        // Commit the protected predecessor before replacing the original. When a usable newer
        // backup won at startup, keep it in its recovery slot and retain the old main separately.
        var previousMain = ReadLegacyRecoveryCopy(Paths.SettingsFile, savingVersion);
        if (backupVersion is >= 2 && TryRead(Paths.SettingsBackupFile, out _))
        {
            if (previousMain is null || File.ReadAllText(Paths.SettingsBackupFile) == previousMain) return;
            WriteLegacyRecoveryCopy(previousMain, savingVersion);
            return;
        }

        // Preserve both inputs. If the main commit is interrupted, the regular backup must still
        // represent the old main so a restart restores the settings it used before the attempt.
        var previousBackup = ReadLegacyRecoveryCopy(Paths.SettingsBackupFile, savingVersion);
        if (previousBackup is not null && previousMain is not null)
            WriteLegacyRecoveryCopy(previousBackup, savingVersion);
        var previous = previousMain ?? previousBackup;
        if (previous is not null) AtomicFile.WriteAllText(Paths.SettingsBackupFile, previous, SettingsEncoding);
    }

    private void WriteLegacyRecoveryCopy(string protectedSettings, int savingVersion)
    {
        var recovery = Paths.SettingsLegacyRecoveryFile;
        EnsureNoNewerSchema(ReadSchemaVersion(recovery), savingVersion);
        AtomicFile.WriteAllText(recovery, protectedSettings, SettingsEncoding);
    }

    private string? ReadLegacyRecoveryCopy(string path, int savingVersion)
    {
        try
        {
            var json = File.ReadAllText(path);
            using var document = SettingsMigration.ParseDocument(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            var version = SettingsMigration.ReadSchemaVersion(document.RootElement);
            EnsureNoNewerSchema(version, savingVersion);
            if (version != 1) return null;
            var fingerprint = Fingerprint(json);
            if (_legacyRecovery.TryGetValue(path, out var cached) && cached.Fingerprint == fingerprint)
                return cached.ProtectedJson;

            var protectedSettings = SettingsMigration.FromStartupDocument(document.RootElement, version, protector);
            return JsonSerializer.Serialize(protectedSettings, SettingsSerializer.WriteOptions);
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (JsonException) { return null; }
    }

    private static string Fingerprint(string json) =>
        Convert.ToHexString(SHA256.HashData(SettingsEncoding.GetBytes(json)));

    private static void EnsureNoNewerSchema(int? version, int savingVersion)
    {
        if (version is { } number && number > savingVersion)
        {
            throw new InvalidDataException(
                $"设置文件版本 {number} 高于本次保存版本 {savingVersion}，拒绝覆盖以保护较新配置");
        }
    }

    private static int? ReadSchemaVersion(string path)
    {
        if (!File.Exists(path)) return null;

        try
        {
            using var document = SettingsMigration.ParseDocument(File.ReadAllText(path));
            return SettingsMigration.ReadSchemaVersion(document.RootElement);
        }
        catch (JsonException)
        {
            // A malformed backup must not stop a valid main file from loading or being repaired.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Let the normal read/atomic-write path report a transient sharing violation.
            // The ordinary loader owns permission-failure recovery and logging.
        }

        return null;
    }

    internal void ReportPendingSaveFailure(Exception error) => RecordSaveFailure(PendingVersion, error);

    private void RecordSaveFailure(long version, Exception error, bool notify = true)
    {
        lock (_stateGate)
        {
            if (version > _savedVersion) _hasUnsavedChanges = true;
        }
        Log.Error(Category, "保存设置失败", error);
        if (notify) NotifySaveStateChanged();
    }

    private void NotifySaveStateChanged()
    {
        // 不在文件锁内调用任意 UI 订阅者；一个坏订阅者也不能把已成功落盘改判为失败。
        foreach (var handler in SaveStateChanged?.GetInvocationList() ?? [])
        {
            try { ((EventHandler)handler)(this, EventArgs.Empty); }
            catch (Exception error) { Log.Warn(Category, "保存状态通知失败", error); }
        }
    }

    private bool TryRead(string path, [NotNullWhen(true)] out AppSettings? settings) => TryRead(path, out settings, out _);

    private bool TryRead(string path, [NotNullWhen(true)] out AppSettings? settings, out int? version)
    {
        version = null;
        try
        {
            var json = File.ReadAllText(path);
            using var document = SettingsMigration.ParseDocument(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("设置文件必须是 JSON 对象");
            version = SettingsMigration.ReadSchemaVersion(document.RootElement);
            EnsureNoNewerSchema(version, AppSettings.CurrentSchemaVersion);
            settings = SettingsMigration.FromStartupDocument(document.RootElement, version, protector);
            if (version == 1)
                _legacyRecovery[path] = new(Fingerprint(json), JsonSerializer.Serialize(settings, SettingsSerializer.WriteOptions));
            return true;
        }
        catch (LegacySettingsProtectionException error)
        {
            _savePause = SettingsSavePause.LegacyProtection;
            Log.Warn(Category, error.Message);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (error is not (FileNotFoundException or DirectoryNotFoundException))
            {
                PreserveUnreadableOriginal();
                Log.Warn(Category, "设置文件暂不可读，保留原件并暂停保存", error);
            }
        }
        // Deliberately every exception, not the three that used to be listed here (JSON, IO,
        // permissions). This class promises Load never throws, and the promise is what keeps the app
        // launchable: a file the migration cannot make sense of has to end up in the backup /
        // quarantine / defaults path, not on the way out of Main. The three-exception version let a
        // structurally odd document through — `{"Playback": null}` threw a NullReferenceException from
        // inside Normalize — and the window then never appeared at all.
        //
        // 代价说清楚：这一手也会把迁移代码自己的 bug 当成「文件坏了」，于是用户的设置被改名收起来、程序回到
        // 默认值。所以那一份**始终留在磁盘上**（Quarantine 只改名），异常整条写进日志。拿不准的时候，
        // 「打得开但设置回到默认」比「打不开」值钱。
        catch (Exception error)
        {
            Log.Warn(Category, $"读取 {path} 失败", error);
            if (path == Paths.SettingsFile && version is not > AppSettings.CurrentSchemaVersion)
                Quarantine(path);
        }

        settings = null;
        return false;
    }

    private void Quarantine(string path)
    {
        try
        {
            var target = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
            File.Move(path, target);
            Log.Warn(Category, $"已将损坏的设置文件保留为 {target}");
        }
        catch (Exception error)
        {
            PreserveUnreadableOriginal();
            Log.Warn(Category, "无法隔离损坏的设置文件，已暂停保存", error);
        }
    }

    private sealed record LegacyRecoveryCopy(string Fingerprint, string ProtectedJson);
}
