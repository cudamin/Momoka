using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;
using Momoka.Configuration;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 跨进程只传递同版本匿名探针从真实存档提取的四个标量。不能接收设置文件名、目录路径或整份配置。
    internal sealed record AnimationValues(UiAnimationLevel AnimationLevel, bool GpuAnimationsEnabled, bool AnimationsEnabled,
        bool UiAnimationHardwareAcceleration);
    internal sealed record AnimationSnapshot(int SchemaVersion, AnimationValues Ui);
    internal sealed record AnimationRestart(string Marker, Guid Build, string Run, int ProcessId, AnimationSnapshot[] States);
    internal const string RestartFile = "motion-preferences-restart.json";
    internal const string RestartMarker = "Momoka.ShellProbe/anonymous-motion-preferences/v2";
    internal static Guid RestartBuild => typeof(ShellNavigationProbe).Module.ModuleVersionId;
    private static readonly JsonSerializerOptions RestartOptions = new()
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    // LoadStrict 会把缺省字段映射成有效值。额外核实原始字段，防止把显式“完整、关”误判成恢复缺省。
    internal static void CheckAnimationResetArchive(string json, bool confirmed, bool appearanceSave,
        int saves, int preferences, int shell)
    {
        var changes = confirmed ? 1 : 0;
        if (confirmed && appearanceSave || saves != (appearanceSave ? 1 : changes) || preferences != changes || shell != changes)
            throw new InvalidDataException($"恢复通知次数异常，保存 {saves}、动效 {preferences}、全局 {shell}");
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("Ui", out var ui)
            || ui.ValueKind != JsonValueKind.Object || !ui.TryGetProperty(nameof(UiSettings.AnimationsEnabled), out var legacy)
            || legacy.ValueKind != JsonValueKind.True)
            throw new InvalidDataException("缺少正确的旧动画开关");
        var hasLevel = ui.TryGetProperty(nameof(UiSettings.AnimationLevel), out var level);
        var hasGpu = ui.TryGetProperty(nameof(UiSettings.GpuAnimationsEnabled), out var gpu);
        var hasHardware = ui.TryGetProperty(nameof(UiSettings.UiAnimationHardwareAcceleration), out var hardware);
        if (confirmed ? hasLevel || hasGpu || hasHardware : !hasLevel || level.ValueKind != JsonValueKind.Number
            || !level.TryGetInt32(out var value) || value != (int)UiAnimationLevel.Reduced || !hasGpu || gpu.ValueKind != JsonValueKind.True
            || !hasHardware || hardware.ValueKind != JsonValueKind.True)
            throw new InvalidDataException("档位或 GPU 兼容字段未维持期望的显式值或缺省状态");
    }

    internal static AnimationRestart ReadAnimationRestart(string probeRoot, string prior)
    {
        var current = new DirectoryInfo(probeRoot);
        if (current.Parent is not { } parent || !ProbeName(current.Name, out var currentId) || currentId != Environment.ProcessId
            || !ProbeName(prior, out var previousId) || previousId == currentId)
            throw new InvalidDataException("重启来源必须是其他进程的匿名 Shell 探针目录名");
        var logs = new DirectoryInfo(Path.Combine(parent.FullName, prior, "logs"));
        for (var directory = logs; directory is not null; directory = directory.Parent)
            if (!directory.Exists || directory.LinkTarget is not null || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("重启目录缺失或经过重定向");
        var file = new FileInfo(Path.Combine(logs.FullName, RestartFile));
        if (!file.Exists || file.LinkTarget is not null || file.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || file.Length is <= 0 or > 4096)
            throw new InvalidDataException("匿名动画快照缺失、过大或经过重定向");
        using var stream = file.OpenRead();
        if (stream.Length != file.Length || !GetFileInformationByHandle(stream.SafeFileHandle, out var info) || info.Links != 1)
            throw new InvalidDataException("无法确认匿名动画快照为独立文件");
        var source = JsonSerializer.Deserialize<AnimationRestart>(stream, RestartOptions);
        if (source is null || source.Marker != RestartMarker || source.Build != RestartBuild || source.Run != prior
            || source.ProcessId != previousId || source.States is not { Length: 12 }
            || !source.States.All(s => s?.Ui is { } ui && s.SchemaVersion == AppSettings.CurrentSchemaVersion
                && Enum.IsDefined(ui.AnimationLevel) && ui.AnimationsEnabled == (ui.AnimationLevel != UiAnimationLevel.Off))
            || source.States.Select(s => (s.Ui.AnimationLevel, s.Ui.GpuAnimationsEnabled, s.Ui.UiAnimationHardwareAcceleration)).Distinct().Count() != 12)
            throw new InvalidDataException("匿名标记、产物、进程、版本或十二组存档身份错误");
        return source;
    }

    private static bool ProbeName(string value, out int pid)
    {
        pid = 0;
        return value.Split('-') is ["shell", "probe", { Length: 8 } date, { Length: 9 } time, { Length: > 0 and <= 10 } id]
            && date.All(char.IsAsciiDigit) && time.All(char.IsAsciiDigit) && id.All(char.IsAsciiDigit) && id[0] != '0'
            && DateTime.TryParseExact(date + time, "yyyyMMddHHmmssfff", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            && int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out pid);
    }

    // BY_HANDLE_FILE_INFORMATION 的 nNumberOfLinks。读取前拒绝指向已有配置文件的硬链接。
    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct RestartFileInfo
    {
        [FieldOffset(40)] public uint Links;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out RestartFileInfo info);
}
