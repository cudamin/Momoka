using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Momoka.Infrastructure;

/// <summary>先在同目录写完整临时文件，再替换目标；可将被替换的原件同时保留为备份。</summary>
public static class AtomicFile
{
    private static readonly object CommitGate = new();

    public static void WriteAllText(string path, string contents, System.Text.Encoding encoding, string? backupPath = null) =>
        Write(path, temporary => File.WriteAllText(temporary, contents, encoding), backupPath);

    public static void WriteAllBytes(string path, byte[] contents) =>
        Write(path, temporary => File.WriteAllBytes(temporary, contents), null);

    private static void Write(string path, Action<string> write, string? backupPath)
    {
        path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            write(temporary);
            lock (CommitGate)
            {
                if (backupPath is not null && File.Exists(path))
                    ReplaceWithBackup(temporary, path, Path.GetFullPath(backupPath));
                else
                    MoveCompletedFile(temporary, path);
            }
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static void ReplaceWithBackup(string source, string destination, string backup)
    {
        if (File.Exists(backup))
        {
            // ReplaceFile deletes an existing backup with legacy semantics and, on newer Windows
            // builds, can leave that backup inaccessible after rejecting a Delete-shared reader.
            // Keep the old backup untouched until the primary commit succeeds, then publish its
            // complete predecessor with the same reader-safe rename used for files without a backup.
            using var backupLease = OpenForRename(backup);
            var attributes = File.GetAttributes(backup);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                throw new UnauthorizedAccessException("备份文件为只读，未替换主文件");
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("备份必须是普通文件，未替换主文件");

            // Requesting DELETE before committing the primary also rejects existing readers that
            // deny Delete sharing and stops new such readers from racing the backup publication.
            CommitWithIsolatedBackup(source, destination, backup, ReplaceByMoveAside);
            return;
        }
        File.Replace(source, destination, backup);
    }

    private static void CommitWithIsolatedBackup(string source, string destination, string backup,
        Action<string, string> publishBackup)
    {
        var predecessor = backup + $".{Guid.NewGuid():N}.tmp";
        File.Replace(source, destination, predecessor);
        try
        {
            publishBackup(predecessor, backup);
        }
        catch (Exception publicationError)
        {
            try
            {
                // The predecessor may still have Delete-shared readers. ReplaceFile would reopen
                // it without sharing and reject an otherwise valid rollback; restore it without
                // reopening it exclusively, moving the failed new target aside when it exists.
                if (File.Exists(destination)) ReplaceByMoveAside(predecessor, destination);
                else File.Move(predecessor, destination, overwrite: false);
            }
            catch (Exception rollbackError)
            {
                // A real lock/permission failure must not delete the complete recovery file.
                var failure = new AggregateException("备份发布失败且主文件回滚失败；保留完整前值以供恢复",
                    publicationError, rollbackError);
                failure.Data["RecoveryPath"] = predecessor;
                throw failure;
            }
            throw;
        }
    }

    private static void MoveCompletedFile(string source, string destination)
    {
        if (File.Exists(destination) && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393))
        {
            // ReplaceFile keeps existing Delete-shared readers on the complete old file and
            // publishes the replacement at the destination. Prefer it while the target exists:
            // newer Windows builds reject both MoveFileEx and handle POSIX rename with a shared
            // reader, and a rejected MoveFileEx can also make an immediate ReplaceFile fail.
            try
            {
                File.Replace(source, destination, null, ignoreMetadataErrors: true);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Fall through to MoveFile or the handle rename; a real readonly/deny-Delete
                // rejection is preserved by those operations without ignoring attributes or ACLs.
            }
        }
        try
        {
            File.Move(source, destination, overwrite: true);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393))
        {
            if (File.Exists(destination)) ReplaceByMoveAside(source, destination);
            else RenameWithSharedReaders(source, destination);
        }
    }

    private static void ReplaceByMoveAside(string source, string destination)
    {
        // Current Windows builds can reject ReplaceFile when the source is still held by a
        // Delete-shared reader, even though moving such a source to a free name is allowed.
        // Move the old destination aside first, publish the source at the real name, then delete
        // the replaced file (which may stay delete-pending until its old readers close).
        var attributes = File.GetAttributes(destination);
        if ((attributes & FileAttributes.ReadOnly) != 0)
            throw new UnauthorizedAccessException(new Win32Exception(5).Message);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("目标不是普通文件，未替换");
        var aside = destination + $".{Guid.NewGuid():N}.replaced.tmp";
        File.Move(destination, aside, overwrite: false);
        try
        {
            File.Move(source, destination, overwrite: false);
        }
        catch
        {
            try
            {
                if (!File.Exists(destination)) File.Move(aside, destination, overwrite: false);
            }
            catch (Exception rollbackError)
            {
                var failure = new AggregateException("替换失败且旧目标无法恢复", rollbackError);
                failure.Data["RecoveryPath"] = aside;
                throw failure;
            }
            throw;
        }
        TryDelete(aside);
    }

    private static void RenameWithSharedReaders(string source, string destination)
    {
        const int FileRenameInfoEx = 22;
        const int ReplaceIfExistsAndPosixSemantics = 0x00000003;

        using var handle = OpenForRename(source);

        // FILE_RENAME_INFO has pointer-aligned RootDirectory followed by a byte count and UTF-16
        // filename. Preserve raw UTF-16 code units, including valid Windows names with lone surrogates.
        // Compute offsets for both x86 and x64 rather than assuming the process bitness.
        var rootOffset = IntPtr.Size == 8 ? 8 : 4;
        var lengthOffset = rootOffset + IntPtr.Size;
        var nameOffset = lengthOffset + sizeof(int);
        var name = ExtendedWindowsPath(destination).ToCharArray();
        var nameBytes = checked(name.Length * sizeof(char));
        var size = checked(nameOffset + nameBytes + sizeof(char));
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.Copy(new byte[size], 0, buffer, size);
            Marshal.WriteInt32(buffer, ReplaceIfExistsAndPosixSemantics);
            Marshal.WriteIntPtr(buffer, rootOffset, IntPtr.Zero);
            Marshal.WriteInt32(buffer, lengthOffset, nameBytes);
            Marshal.Copy(name, 0, IntPtr.Add(buffer, nameOffset), name.Length);
            if (!SetFileInformationByHandle(handle, FileRenameInfoEx, buffer, (uint)size))
                ThrowCommitError();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static SafeFileHandle OpenForRename(string path)
    {
        const uint DeleteAccess = 0x00010000;
        const uint ShareReadWriteDelete = 0x00000007;
        const uint OpenExisting = 3;
        const uint OpenReparsePoint = 0x00200000;
        var handle = CreateFile(ExtendedWindowsPath(path), DeleteAccess, ShareReadWriteDelete,
            IntPtr.Zero, OpenExisting, OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            ThrowCommitError(error);
        }
        return handle;
    }

    private static string ExtendedWindowsPath(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal)
            || path.StartsWith(@"\\.\", StringComparison.Ordinal)
            || path.StartsWith(@"\??\", StringComparison.Ordinal) ? path
            : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..]
                : @"\\?\" + path;

    private static void ThrowCommitError() => ThrowCommitError(Marshal.GetLastPInvokeError());

    private static void ThrowCommitError(int error)
    {
        var message = new Win32Exception(error).Message;
        if (error == 5) throw new UnauthorizedAccessException(message);
        throw new IOException(message, unchecked((int)0x80070000) | error);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint attributes, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass,
        IntPtr information, uint size);

    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 清理失败不能掩盖原始错误。
        }
    }
}
