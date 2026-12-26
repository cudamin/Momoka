using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Infrastructure;

namespace Momoka.Shell;

/// <summary>一轮 Shell 探针共用一次桌面互斥。只有收到主屏许可的副屏进程可以同时开窗。</summary>
internal sealed partial class DualScreenProbe(ProbePartner partner)
{
    private const string SecondaryVariable = "MOMOKA_PROBE_SECONDARY";
    private const string DispatchVariable = "MOMOKA_PROBE_DISPATCH";
    private static DualScreenProbe? _current;
    private static Dispatch? _dispatch;
    private ulong? _display;
    private ulong? _peerDisplay;
    private long _bothReady;

    internal static bool IsChildRequest => ProbePartner.IsChildRequest;
    internal static bool IsPaired => _current is not null || _dispatch is not null;
    internal static bool IsSecondary => _current?.OnSecondary == true;
    private bool OnSecondary => partner.IsSecondary;

    internal static int Run(string[] args, AppPaths paths)
    {
        var secondary = Environment.GetEnvironmentVariable(SecondaryVariable);
        var dispatch = Environment.GetEnvironmentVariable(DispatchVariable);
        HashSet<string>? primary = null;
        if (IsChildRequest || secondary is not null || dispatch is not null)
        {
            if (args is not ["--probe-shell", "--probe-section", var sections, "--screen=-2"])
                throw new ArgumentException("双屏仅支持指定分区并显式指定主屏的匿名 Shell 探针");
            if (dispatch is not null && (dispatch != "1" || IsChildRequest
                || !Console.IsInputRedirected || !Console.IsOutputRedirected))
                throw new ArgumentException("副屏调度需要主屏探针及重定向输入输出");
            if (IsChildRequest)
            {
                if (secondary is not null) throw new ArgumentException("副屏不能再指定副屏");
                ValidateSections(sections, secondary: true);
                using var parent = ProbePartner.ConfirmParent(sections);
                return new DualScreenProbe(parent).RunPaired(args, paths);
            }
            primary = ValidateSections(sections, secondary: false);
            if (secondary is not null && primary.Overlaps(ValidateSections(secondary, secondary: true)))
                throw new ArgumentException("主副屏探针不能重复执行同一分区");
            Environment.SetEnvironmentVariable(SecondaryVariable, null);
            Environment.SetEnvironmentVariable(DispatchVariable, null);
        }

        using var mutex = new Mutex(false, SelfCheckRun.MutexName);
        bool acquired;
        try { acquired = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) throw new InvalidOperationException("另一个诊断正在使用桌面");
        try
        {
            if (secondary is null)
            {
                var runPaths = new AppPaths(Path.Combine(paths.LogDirectory,
                    $"shell-probe-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}"));
                if (dispatch is not null) _dispatch = Dispatch.Open(primary!, runPaths.LogDirectory);
                return Program.Run(args, runPaths, migratedFrom: null, selfCheck: false);
            }

            using var child = ProbePartner.Start(secondary);
            return new DualScreenProbe(child).RunPaired(args, paths, dispatch is null ? null : primary);
        }
        finally
        {
            try { _dispatch?.Finish(); }
            finally
            {
                _dispatch = null;
                mutex.ReleaseMutex();
            }
        }
    }

    private static HashSet<string> ValidateSections(string value, bool secondary)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in value.Split(','))
        {
            var allowed = section is "plex-state" or "jellyfin-latest" or "shaders" or "person-layout" or "search-state"
                || (!secondary && section is "shell" or "accounts" or "jellyfin-upload" or "calendar" or "fnnas-menu"
                    or "jellyfin-card-menu" or "plex-menu" or "svp");
            if (!allowed || !result.Add(section)) throw new ArgumentException("双屏探针分区未获准并行或重复");
        }
        return result;
    }

    internal static void WindowClosed() => _dispatch?.StopAccepting();

    internal static Task WindowReadyAsync(string logDirectory, ulong displayId)
    {
        if (_current is { } current)
        {
            if (Directory.GetParent(logDirectory)?.Name != current.RunDirectory)
                throw new InvalidOperationException("双屏探针日志目录不匹配");
            return current.PairedReadyAsync(logDirectory, displayId);
        }
        _dispatch?.Start(logDirectory, displayId);
        return Task.CompletedTask;
    }

    private string RunDirectory => partner.RunDirectory(Environment.ProcessId);

    private async Task PairedReadyAsync(string logDirectory, ulong displayId)
    {
        await ExchangeAsync(displayId);
        _dispatch?.Start(logDirectory, displayId, partner);
    }

    // 双方都在可见首帧后调用。沿用启动时核验过两端 PID 的管道，交换固定长度的 PID、显示器和计时器读数。
    private async Task<bool> ExchangeAsync(ulong displayId, Dispatch? dispatch = null)
    {
        if (_display is not null) throw new InvalidOperationException("双屏探针重复就绪");
        _display = displayId;
        var ready = Stopwatch.GetTimestamp();
        var message = new byte[sizeof(int) + sizeof(ulong) + sizeof(long)];
        BinaryPrimitives.WriteInt32LittleEndian(message, Environment.ProcessId);
        BinaryPrimitives.WriteUInt64LittleEndian(message.AsSpan(4), displayId);
        BinaryPrimitives.WriteInt64LittleEndian(message.AsSpan(12), ready);
        var peer = new byte[message.Length];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            // 显式配对仍由双方先写。动态调度中，主屏的首帧回信同时是副屏开始执行用例的许可。
            if (dispatch is null) await partner.Pipe.WriteAsync(message, timeout.Token);
            await partner.Pipe.ReadExactlyAsync(peer, timeout.Token);
        }
        catch (OperationCanceledException error) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException("等待另一块屏幕显示探针窗口超时", error);
        }

        var peerId = BinaryPrimitives.ReadInt32LittleEndian(peer);
        _peerDisplay = BinaryPrimitives.ReadUInt64LittleEndian(peer.AsSpan(4));
        var peerReady = BinaryPrimitives.ReadInt64LittleEndian(peer.AsSpan(12));
        if (peerId != partner.ProcessId || _peerDisplay == displayId || peerReady <= 0)
            throw new InvalidOperationException("双屏探针进程或首帧不匹配，或两个窗口实际落在同一块屏幕");
        if (dispatch is not null && !dispatch.TryGrant(partner.Pipe, message)) return false;
        _bothReady = Math.Max(ready, peerReady);
        return true;
    }

    private int RunPaired(string[] args, AppPaths paths, HashSet<string>? dispatchSections = null)
    {
        var runPaths = new AppPaths(Path.Combine(paths.LogDirectory, RunDirectory));
        if (dispatchSections is not null) _dispatch = Dispatch.Open(dispatchSections, runPaths.LogDirectory);
        // 原始报告也有可能直接交给门禁。先落副屏身份，再允许生成任何可能被当成主屏实拍基线的检查结果。
        if (partner.IsSecondary)
        {
            Directory.CreateDirectory(runPaths.LogDirectory);
            File.WriteAllText(Path.Combine(runPaths.LogDirectory, "probe-secondary.json"), JsonSerializer.Serialize(new
            {
                isSecondary = true,
                primaryPid = partner.ProcessId,
                secondaryPid = Environment.ProcessId
            }));
        }
        _current = this;
        int exit;
        try { exit = Program.Run(args, runPaths, migratedFrom: null, selfCheck: false); }
        catch (Exception error)
        {
            Console.Error.WriteLine($"[失败] 双屏探针启动失败（{error.GetType().Name}）");
            exit = 1;
        }
        finally
        {
            _dispatch?.StopAccepting();
            _current = null;
        }

        var end = Stopwatch.GetTimestamp();
        if (partner.IsSecondary)
        {
            if (_bothReady == 0) return 1;
            partner.Pipe.Write(BitConverter.GetBytes(end));
            return exit;
        }

        var secondaryExit = partner.WaitForExit(_bothReady != 0);
        var overlapMs = OverlapMilliseconds(end);
        Directory.CreateDirectory(runPaths.LogDirectory);
        File.WriteAllText(Path.Combine(runPaths.LogDirectory, "dual-screen.json"), JsonSerializer.Serialize(new
        {
            primaryPid = Environment.ProcessId,
            secondaryPid = partner.ProcessId,
            secondaryDirectory = partner.RunDirectory(partner.ProcessId),
            primaryDisplay = _display?.ToString(CultureInfo.InvariantCulture),
            secondaryDisplay = _peerDisplay?.ToString(CultureInfo.InvariantCulture),
            primaryExit = exit,
            secondaryExit,
            overlapMs
        }));
        if (overlapMs == 0) Console.Error.WriteLine("[失败] 未取得两个探针窗口同时运行的证据");
        return exit == 0 && secondaryExit == 0 && overlapMs > 0 ? 0 : 1;
    }

    private long OverlapMilliseconds(long end)
    {
        if (_bothReady == 0) return 0;
        // Windows 的 Stopwatch 在同一台机器跨进程共用性能计数器。只计两端 Program.Run 的实际交集。
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        try { partner.Pipe.ReadExactly(bytes); }
        catch (IOException) { return 0; }
        var bothRunningUntil = Math.Min(end, BitConverter.ToInt64(bytes));
        return Math.Max(0, (long)Stopwatch.GetElapsedTime(_bothReady, bothRunningUntil).TotalMilliseconds);
    }
}
