using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Momoka.Tests;

/// <summary>异步用例的消息泵可能在夹具释放之前退出。正常释放过的目录再次 Dispose 不做任何操作。</summary>
internal sealed class FixtureDirectoryScope : IDisposable
{
    private readonly List<FixtureDirectory> _directories = [];

    public FixtureDirectory Create(string parent)
    {
        var directory = new FixtureDirectory(parent);
        _directories.Add(directory);
        return directory;
    }

    public void Dispose()
    {
        List<Exception>? failures = null;
        foreach (var directory in _directories)
        {
            try { directory.Dispose(); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        if (failures is not null) throw new AggregateException("未能收回本轮全部测试目录", failures);
    }
}

/// <summary>只拥有自己新建的随机子目录。清理失败时报告位置，绝不在原路径逐项删除。</summary>
internal sealed class FixtureDirectory : IDisposable
{
    private readonly DirectoryId _owner;
    private bool _disposed;

    internal string FullName { get; }

    internal FixtureDirectory(string? parent = null)
    {
        var directory = new DirectoryInfo(parent ?? Path.GetTempPath());
        if (OperatingSystem.IsWindows() && (directory.Root.FullName.Length != 3
            || directory.Root.FullName[1] != ':' || new DriveInfo(directory.Root.FullName).DriveType != DriveType.Fixed))
            throw new IOException("测试目录必须位于本地固定磁盘");
        CheckPath(directory);
        directory.Create();
        CheckPath(directory);
        FullName = Path.Combine(directory.FullName, Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
        {
            if (!CreateDirectory(FullName, 0)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        else
        {
            if (Path.Exists(FullName)) throw new IOException($"测试目录已存在：{FullName}");
            Directory.CreateDirectory(FullName);
        }
        _owner = GetId(FullName);
    }

    public void Dispose() => Cleanup(null);

    // 回归可在移动遇阻时释放句柄，或在移出后、删除前模拟 I/O 错误。
    internal void Cleanup(Action<string>? onStaged, Action? onMoveRetry = null)
    {
        if (_disposed) return;
        var source = new DirectoryInfo(FullName);
        CheckPath(source);
        if (GetId(FullName) != _owner) throw new InvalidOperationException($"测试目录已被替换：{FullName}");

        // 与 tools/remove-worktree.ps1 相同，Windows 上先整目录移动到本卷的用户暂存区。
        // 不调用 Shell 回收接口，不枚举或清理任何已有的回收站条目。
        var holding = FullName;
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User?.Value ?? throw new InvalidOperationException("不能确认测试用户");
            var staging = new DirectoryInfo(Path.Combine(source.Root.FullName, "$Recycle.Bin", sid));
            CheckPath(staging);
            staging.Create();
            CheckPath(staging);
            holding = Path.Combine(staging.FullName, "$RZZFIX_" + Guid.NewGuid().ToString("N"));
            const int AccessDenied = unchecked((int)0x80070005), SharingViolation = unchecked((int)0x80070020);
            var stagingId = GetId(staging.FullName);
            for (var retry = 0; ; retry++)
            {
                try
                {
                    Directory.Move(FullName, holding);
                    break;
                }
                // Windows 子文件暂未共享删除时，移动父目录可能返回拒绝访问或共享冲突。
                // 仅重试移出这一步。持续占用或权限不足时保留原目录并抛出最后一次错误。
                catch (IOException error) when (retry < 4 && error.HResult is AccessDenied or SharingViolation)
                {
                    onMoveRetry?.Invoke();
                    Thread.Sleep(25 << retry);
                    CheckPath(new DirectoryInfo(FullName));
                    CheckPath(new DirectoryInfo(staging.FullName));
                    if (GetId(FullName) != _owner || GetId(staging.FullName) != stagingId)
                        throw new InvalidOperationException($"测试目录或暂存目录已被替换：{FullName}", error);
                }
            }
        }
        try
        {
            if (holding != FullName)
            {
                onStaged?.Invoke(holding);
                if (GetId(holding) != _owner) throw new IOException($"暂存目录身份不符：{holding}");
            }
            Directory.Delete(holding, recursive: true);
            _disposed = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (holding != FullName && Directory.Exists(holding))
            {
                try { Directory.Move(holding, FullName); }
                catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"测试目录清理失败，剩余文件保留在 {holding}", new AggregateException(error, restore));
                }
            }
            throw new IOException($"测试目录清理失败：{FullName}", error);
        }
    }

    // 同名重建的目录可能沿用原来的创建时间。Windows 用卷号和文件 ID 核对归属。
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct DirectoryId(ulong Volume, Guid Index);

    private static DirectoryId GetId(string path)
    {
        if (!OperatingSystem.IsWindows()) return new((ulong)Directory.GetCreationTimeUtc(path).Ticks, Guid.Empty);
        const uint OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
        const int FileIdInfo = 18;
        using var handle = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete, 0,
            OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, FileIdInfo, out var id, Marshal.SizeOf<DirectoryId>()))
            throw new IOException($"无法确认测试目录身份：{path}", new Win32Exception(Marshal.GetLastPInvokeError()));
        return id;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateDirectory(string path, nint securityAttributes);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, nint security,
        uint disposition, uint attributes, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out DirectoryId id, int size);

    private static void CheckPath(DirectoryInfo directory)
    {
        for (var current = directory; current is not null; current = current.Parent)
            if (current.LinkTarget is not null || current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException($"拒绝经过目录链接清理测试文件：{current.FullName}");
    }
}
