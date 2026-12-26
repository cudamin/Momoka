using System.Diagnostics;
using System.Text;
using Momoka.Shell;

namespace Momoka.Tests;

internal static partial class Program
{
    private static void RegisterProbePartner()
    {
        Test("paired-process-exchanges-identity-and-exits", () => RunAsync(["probe-partner-fixture", "plex-state"], 0));
        Test("paired-process-preserves-failure", () => RunAsync(["probe-partner-fixture", "jellyfin-latest"], 23));
        Test("paired-process-job-reclaims-pending-child", () => RunAsync(["probe-partner-fixture", "shaders"], 0));
        foreach (var marker in new[] { null, "invalid" })
            Test("paired-process-rejects-" + (marker ?? "missing"), () =>
                RunAsync(["--probe-shell", "--probe-section", "plex-state", "--screen=-2"], 2, marker));

        // 即使整套测试由 dotnet xxx.dll 启动，也用本树测试 exe 配对。两个角色都不经过 WinUI 或桌面锁。
        static async Task RunAsync(string[] arguments, int expected, string? marker = null)
        {
            var start = new ProcessStartInfo(Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            foreach (var item in arguments) start.ArgumentList.Add(item);
            start.Environment["MOMOKA_PROBE_PARTNER"] = marker;
            start.Environment["MOMOKA_PROBE_SECONDARY"] = "fixture";
            using var fixture = Process.Start(start) ?? throw new InvalidOperationException("test host failed to start");
            var diagnostic = fixture.StandardError.ReadToEndAsync();
            await fixture.WaitForExitAsync();
            Equal(expected, fixture.ExitCode, "paired process result " + await diagnostic);
        }
    }

    private static async Task<int> RunPartnerFixtureAsync(string section)
    {
        using var partner = ProbePartner.Start(section);
        using var process = Process.GetProcessById(partner.ProcessId);
        Ensure(!partner.IsSecondary && partner.ProcessId != Environment.ProcessId, "expected independent secondary process");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await partner.Pipe.WriteAsync(BitConverter.GetBytes(Environment.ProcessId), timeout.Token);
        var expected = partner.RunDirectory(partner.ProcessId);
        var identity = new byte[Encoding.UTF8.GetByteCount(expected)];
        await partner.Pipe.ReadExactlyAsync(identity, timeout.Token);
        Equal(expected, Encoding.UTF8.GetString(identity), "both sides agree on run directory and child PID");
        if (section == "shaders")
        {
            Ensure(!process.HasExited, "child is still waiting before job close");
            partner.Dispose();
            Ensure(process.HasExited, "closing this job reclaims the waiting child");
            return 0;
        }
        // 与生产相同，父进程先等退出再读末尾的 8 字节，子进程写入绝不能依赖父进程先读。
        var exit = partner.WaitForExit(windowsReady: true);
        var end = new byte[sizeof(long)];
        await partner.Pipe.ReadExactlyAsync(end, timeout.Token);
        Ensure(BitConverter.ToInt64(end) > 0, "received final timestamp after exit");
        return exit;
    }

    private static async Task<int> RunPartnerChildAsync(string section)
    {
        ProbePartner parent;
        try { parent = ProbePartner.ConfirmParent(section); }
        catch (InvalidOperationException) when (!ProbePartner.IsChildRequest) { return 2; }
        using (parent)
        {
            Ensure(parent.IsSecondary && !ProbePartner.IsChildRequest, "pairing marker is single use");
            Ensure(Environment.GetEnvironmentVariable("MOMOKA_PROBE_SECONDARY") is null, "secondary cannot start another pair");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var pid = new byte[sizeof(int)];
            await parent.Pipe.ReadExactlyAsync(pid, timeout.Token);
            Equal(parent.ProcessId, BitConverter.ToInt32(pid), "confirmed parent PID");
            await parent.Pipe.WriteAsync(Encoding.UTF8.GetBytes(parent.RunDirectory(Environment.ProcessId)), timeout.Token);
            if (section == "shaders") await Task.Delay(TimeSpan.FromSeconds(20));
            await parent.Pipe.WriteAsync(BitConverter.GetBytes(Stopwatch.GetTimestamp()), timeout.Token);
            return section == "jellyfin-latest" ? 23 : 0;
        }
    }
}
