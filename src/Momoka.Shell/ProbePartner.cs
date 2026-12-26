using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Momoka.Shell;

/// <summary>桌面锁由主屏探针持有。仅允许它亲自启动并纳入本次作业的副屏进程共用该锁。</summary>
internal sealed partial class ProbePartner : IDisposable
{
    private const string PartnerVariable = "MOMOKA_PROBE_PARTNER";
    private const int ConnectTimeoutMs = 10000;
    private readonly Process? _child;
    private readonly SafeFileHandle? _job;
    private readonly DateTime _started;
    private bool _disposed;

    private ProbePartner(PipeStream pipe, int peerId, DateTime started, Process? child = null, SafeFileHandle? job = null)
    {
        Pipe = pipe;
        ProcessId = peerId;
        _started = started;
        _child = child;
        _job = job;
    }

    internal static bool IsChildRequest => Environment.GetEnvironmentVariable(PartnerVariable) is not null;
    internal PipeStream Pipe { get; }
    internal int ProcessId { get; }
    internal bool IsSecondary => _child is null;
    internal bool ChildExited => _child?.HasExited == true;
    internal string RunDirectory(int pid) => FormattableString.Invariant($"shell-probe-{_started:yyyyMMdd-HHmmssfff}-{pid}");

    internal static ProbePartner Start(string section)
    {
        var id = Guid.NewGuid();
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("无法定位探针程序"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "--probe-shell", "--probe-section", section, "--screen=-2" }
        };
        start.Environment.Remove("MOMOKA_PROBE_SECONDARY");
        start.Environment.Remove("MOMOKA_PROBE_DISPATCH");
        start.Environment[PartnerVariable] = FormattableString.Invariant($"{Environment.ProcessId}:{id:N}");
        // 两端会同时写入首帧信息，副屏也可能先完成。保证小消息无需等待另一端先发起读取。
        var pipe = new NamedPipeServerStream(PipeName(id), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous, inBufferSize: 4096, outBufferSize: 4096);
        var job = CreateJobObject(0, 0);
        Process? child = null;
        var assigned = false;
        try
        {
            var limits = new JobLimits { LimitFlags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (job.IsInvalid || !SetInformationJobObject(job, 9, in limits, (uint)Marshal.SizeOf<JobLimits>()))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "无法设置副屏探针退出保护");
            child = Process.Start(start) ?? throw new InvalidOperationException("副屏探针启动失败");
            if (!AssignProcessToJobObject(job, child.SafeHandle))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "无法将副屏探针加入本次作业");
            assigned = true;

            // 此时还没启动 WinUI。只有自己刚创建的 PID 可以收到开窗许可，父进程提前退出时管道断开。
            var connection = pipe.BeginWaitForConnection(null, null);
            using var connected = connection.AsyncWaitHandle;
            if (!connected.WaitOne(ConnectTimeoutMs)) throw new TimeoutException("副屏探针配对超时");
            pipe.EndWaitForConnection(connection);
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var client) || client != (uint)child.Id)
                throw new InvalidOperationException("副屏探针进程不匹配");
            var started = DateTime.UtcNow;
            pipe.Write(Encoding.UTF8.GetBytes(section + "\n"));
            pipe.Write(BitConverter.GetBytes(started.Ticks));
            return new ProbePartner(pipe, child.Id, started, child, job);
        }
        catch
        {
            // 未加入作业的子进程也必须等到许可才会开窗，断开管道让它按启动失败返回。
            pipe.Dispose();
            job.Dispose();
            try
            {
                if (assigned) child!.WaitForExit();
                else child?.WaitForExit(ConnectTimeoutMs);
            }
            finally { child?.Dispose(); }
            throw;
        }
    }

    private static string PipeName(Guid id) => $"Momoka.ProbePartner.{id:N}";

    internal static ProbePartner ConfirmParent(string section)
    {
        var value = Environment.GetEnvironmentVariable(PartnerVariable);
        Environment.SetEnvironmentVariable(PartnerVariable, null);
        if (value?.Split(':') is not [var pid, var nonce]
            || !int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out var parentId)
            || parentId <= 0 || parentId == Environment.ProcessId || !Guid.TryParseExact(nonce, "N", out var id))
            throw new InvalidOperationException("副屏探针缺少有效配对");

        using var parent = Process.GetProcessById(parentId);
        using var current = Process.GetCurrentProcess();
        if (parent.SessionId != current.SessionId || Environment.ProcessPath is not { } exe
            || !exe.Equals(parent.MainModule?.FileName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("副屏探针必须与主屏使用同一验证件");
        var pipe = new NamedPipeClientStream(".", PipeName(id), PipeDirection.InOut,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        try
        {
            pipe.Connect(ConnectTimeoutMs);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var server) || server != (uint)parentId)
                throw new InvalidOperationException("副屏探针配对来源不匹配");
            var expected = Encoding.UTF8.GetBytes(section + "\n");
            var actual = new byte[expected.Length];
            pipe.ReadExactly(actual);
            if (!actual.AsSpan().SequenceEqual(expected) || parent.HasExited)
                throw new InvalidOperationException("副屏探针分区或主进程不匹配");
            Span<byte> ticks = stackalloc byte[sizeof(long)];
            pipe.ReadExactly(ticks);
            return new ProbePartner(pipe, parentId, new DateTime(BitConverter.ToInt64(ticks), DateTimeKind.Utc));
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    internal int WaitForExit(bool windowsReady)
    {
        if (_child is null || _job is null) throw new InvalidOperationException("副屏不能等待主屏退出");
        // 给副屏全部获准分区及收尾留足时间。首帧配对失败时只需等待退出，不应继续长时间占用桌面。
        if (_child.WaitForExit(windowsReady ? 300_000 : 15_000)) return _child.ExitCode;
        Console.Error.WriteLine("[失败] 等待副屏结束超时，正在回收本次副屏作业");
        _job.Dispose();
        _child.WaitForExit();
        return _child.ExitCode == 0 ? 1 : _child.ExitCode;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Pipe.Dispose();
        if (_job is null || _child is null) return;
        _job.Dispose();
        try { _child.WaitForExit(); }
        finally { _child.Dispose(); }
    }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION，依次为基本限制、IO_COUNTERS 和四项内存限制。
    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        internal long ProcessTime, JobTime;
        internal uint LimitFlags;
        internal nuint MinWorkingSet, MaxWorkingSet;
        internal uint ActiveProcessLimit;
        internal nuint Affinity;
        internal uint PriorityClass, SchedulingClass;
        internal ulong Reads, Writes, Other, ReadBytes, WrittenBytes, OtherBytes;
        internal nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static partial SafeFileHandle CreateJobObject(nint attributes, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(SafeFileHandle job, int infoClass, in JobLimits limits, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
}
