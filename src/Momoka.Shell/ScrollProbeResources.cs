using System.Diagnostics;

namespace Momoka.Shell;

/// <summary>仅在滚动区间两端读进程计数，逐帧记录在内存中，结束后才序列化。</summary>
internal sealed class ScrollProbeResources : IDisposable
{
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly ProcessThread _ui;
    private readonly TimeSpan _startCpu;
    private readonly TimeSpan _startUi;
    private readonly TimeSpan _pause;
    private readonly int _gen0;
    private readonly int _gen2;
    private readonly long _allocated;
    private readonly long _uiAllocated;

    internal ScrollProbeResources()
    {
        _ui = _process.Threads.Cast<ProcessThread>().Single(thread => thread.Id == Interop.Native.GetCurrentThreadId());
        _startCpu = _process.TotalProcessorTime;
        _startUi = _ui.TotalProcessorTime;
        _pause = GC.GetTotalPauseDuration();
        _gen0 = GC.CollectionCount(0);
        _gen2 = GC.CollectionCount(2);
        _allocated = GC.GetTotalAllocatedBytes(true);
        _uiAllocated = GC.GetAllocatedBytesForCurrentThread();
    }

    internal object Snapshot(int requests)
    {
        var uiAllocated = GC.GetAllocatedBytesForCurrentThread() - _uiAllocated;
        var allocated = GC.GetTotalAllocatedBytes(true) - _allocated;
        var uiMs = (_ui.TotalProcessorTime - _startUi).TotalMilliseconds;
        _process.Refresh();
        return new
        {
            allocated,
            uiAllocated,
            pauseMs = (GC.GetTotalPauseDuration() - _pause).TotalMilliseconds,
            gen0 = GC.CollectionCount(0) - _gen0,
            gen2 = GC.CollectionCount(2) - _gen2,
            uiMs,
            cpuMs = (_process.TotalProcessorTime - _startCpu).TotalMilliseconds,
            workingSet = _process.WorkingSet64,
            privateBytes = _process.PrivateMemorySize64,
            requests
        };
    }

    public void Dispose()
    {
        _ui.Dispose();
        _process.Dispose();
    }
}
