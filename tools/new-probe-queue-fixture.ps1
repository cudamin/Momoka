[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory)

# Windows PowerShell 5.1 编译独立进程，模拟宿主的退出、日志和锁竞争，不启动应用或访问桌面。
$ErrorActionPreference = 'Stop'
$artifacts = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../artifacts'))
$directory = [IO.Path]::GetFullPath($Directory).TrimEnd('\')
if (-not $directory.StartsWith($artifacts + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw '排队夹具只能在本树 artifacts 子目录生成。'
}
for ($item = [IO.DirectoryInfo]::new($directory); $item; $item = $item.Parent) {
    if ($item.Exists -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw '排队夹具拒绝重解析路径。'
    }
    if ($item.FullName -eq $artifacts) { break }
}
[IO.Directory]::CreateDirectory($directory) | Out-Null
$exe = Join-Path $directory 'QueueFixture.exe'
$dll = [IO.Path]::ChangeExtension($exe, '.dll')
if ((Test-Path -LiteralPath $exe) -or (Test-Path -LiteralPath $dll)) { throw '请使用全新的夹具目录。' }

Add-Type -OutputAssembly $exe -OutputType ConsoleApplication -TypeDefinition @'
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
[assembly: AssemblyMetadata("Momoka.Probes", "1")]
[assembly: AssemblyMetadata("Momoka.DualScreen", "1")]
[assembly: AssemblyMetadata("Momoka.ProbeDispatch", "1")]
public static class QueueFixture {
    // 模拟同构建的父子进程。父进程接收排队请求，子进程自己生成报告及退出码。
    private static void Dispatch(string home, int pid, string mode) {
        var timer = Stopwatch.StartNew();
        Console.WriteLine("MOMOKA-READY");
        Console.Out.Flush();
        string ready = Path.Combine(home, mode + ".ready");
        File.WriteAllText(ready + ".tmp", pid.ToString());
        File.Move(ready + ".tmp", ready);
        while (File.Exists(Path.Combine(home, "dispatch.flag"))) {
            var input = Task.Factory.StartNew(() => Console.ReadLine());
            while (!input.Wait(25)) {
                if (!File.Exists(Path.Combine(home, "dispatch.flag"))) return;
                if (timer.ElapsedMilliseconds > 60000) throw new TimeoutException();
            }
            if (input.Result == null) return;
            string[] parts = input.Result.Split('|');
            Guid ticket;
            if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out ticket) ||
                (parts[1] != "plex-state" && parts[1] != "jellyfin-latest" && parts[1] != "shaders"))
                throw new InvalidOperationException("unexpected dispatch");
            if (mode == "decline") {
                File.WriteAllText(Path.Combine(home, mode + ".txt"), parts[1]);
                return;
            }
            Console.WriteLine("MOMOKA-ACCEPT " + parts[0]);
            Console.Out.Flush();
            if (mode == "no-frame") {
                File.WriteAllText(Path.Combine(home, mode + ".txt"), parts[1]);
                Console.WriteLine("MOMOKA-DECLINE " + parts[0]);
                Console.Out.Flush();
                return;
            }
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff");
            var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                "--probe-shell --probe-section " + parts[1] + " --screen=-2");
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.EnvironmentVariables.Remove("MOMOKA_PROBE_DISPATCH");
            start.EnvironmentVariables["QUEUE_SECONDARY"] = stamp;
            start.EnvironmentVariables["QUEUE_PRIMARY_PID"] = pid.ToString();
            var elapsed = Stopwatch.StartNew();
            using (var child = Process.Start(start)) {
                if (!child.WaitForExit(30000)) throw new TimeoutException();
                if (mode == "lost") return; // 已确认且已运行，模拟回执在传输时丢失。
                long ms = elapsed.ElapsedMilliseconds;
                Console.WriteLine("MOMOKA-RESULT " + parts[0] + " {\"primaryPid\":" + pid +
                    ",\"secondaryPid\":" + child.Id + ",\"secondaryDirectory\":\"shell-probe-" + stamp + "-" + child.Id +
                    "\",\"primaryDisplay\":\"101\",\"secondaryDisplay\":\"102\",\"secondaryExit\":" + child.ExitCode +
                    ",\"overlapMs\":" + (ms - 10) + ",\"executionMs\":" + ms + "}");
                Console.Out.Flush();
            }
        }
    }

    public static int Main(string[] args) {
        string home = AppDomain.CurrentDomain.BaseDirectory;
        string profile = Path.Combine(home, "profile");
        if (!String.Equals(Environment.GetEnvironmentVariable("LOCALAPPDATA"), profile, StringComparison.OrdinalIgnoreCase)) return 18;
        bool all = args.Length == 2;
        if ((!all && (args.Length != 4 || args[1] != "--probe-section")) || args[0] != "--probe-shell" ||
            args[args.Length - 1] != "--screen=-2") return 19;
        string sections = all ? "全量" : args[2];
        int pid = Process.GetCurrentProcess().Id;
        string busy = Path.Combine(home, "busy-once.txt");
        if (File.Exists(busy)) {
            File.WriteAllText(busy, pid.ToString());
            File.Move(busy, Path.Combine(home, "busy-seen.txt"));
            using (var error = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)))
                error.WriteLine("[失败] Shell 探针准备失败（InvalidOperationException）：另一个诊断正在使用桌面；未启动主程序");
            return 1;
        }

        string events = Path.Combine(home, "events.txt");
        string suffix = "|" + pid + "|" + sections + "\n";
        File.AppendAllText(events, "start" + suffix);
        string stamp = Environment.GetEnvironmentVariable("QUEUE_SECONDARY");
        bool secondary = stamp != null;
        if (secondary && !System.Text.RegularExpressions.Regex.IsMatch(stamp, @"^[0-9]{8}-[0-9]{9}\z")) return 21;
        string folder = "shell-probe-" + (stamp ?? DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")) + "-" + pid;
        string logs = Path.Combine(profile, "Momoka", "logs", folder, "logs");
        Directory.CreateDirectory(logs);
        if (secondary) {
            int primaryPid;
            if (!Int32.TryParse(Environment.GetEnvironmentVariable("QUEUE_PRIMARY_PID"), out primaryPid) ||
                primaryPid <= 0 || primaryPid == pid) return 22;
            File.WriteAllText(Path.Combine(logs, "probe-secondary.json"),
                "{\"isSecondary\":true,\"primaryPid\":" + primaryPid + ",\"secondaryPid\":" + pid + "}");
        }
        string screen = secondary ? "2 块屏幕（共 2 块，非主屏），夹具，显示器 102" : "1 块屏幕（共 2 块，主屏），夹具，显示器 101";
        if (Environment.GetEnvironmentVariable("QUEUE_SINGLE_MONITOR") == "1") screen = "1 块屏幕（共 1 块，主屏），夹具，显示器 101";
        File.WriteAllText(Path.Combine(logs, "app-fixture.log"), "[fixture] 主窗口开在第 " + screen + "\n");
        string mode = Environment.GetEnvironmentVariable("QUEUE_MODE");
        if (Environment.GetEnvironmentVariable("MOMOKA_PROBE_DISPATCH") == "1" &&
            (mode == "serve" || mode == "decline" || mode == "no-frame" || mode == "lost"))
            Dispatch(home, pid, mode);
        var timer = Stopwatch.StartNew();
        while (File.Exists(Path.Combine(home, "hold.flag"))) {
            if (timer.ElapsedMilliseconds > 20000) return 20;
            Thread.Sleep(25);
        }
        Thread.Sleep(400);
        if (secondary) File.WriteAllText(Path.Combine(logs, "fixture-render.png"), "fixture");
        File.WriteAllText(Path.Combine(logs, "shell-probe-scope.txt"), "执行区域：" + sections + "\n");
        bool fail = Array.IndexOf(sections.Split(','), "settings") >= 0 || (secondary && sections == "jellyfin-latest");
        string checks = "[{\"Name\":\"fixture A\",\"Passed\":true,\"Detail\":\"fixture\"},{\"Name\":\"fixture B\",\"Passed\":true,\"Detail\":\"fixture\"}";
        if (fail) checks += ",{\"Name\":\"fixture " + sections + "\",\"Passed\":false,\"Detail\":\"fixture\"}";
        File.WriteAllText(Path.Combine(logs, "shell-probe.json"), checks + "]\n");
        File.AppendAllText(events, "end" + suffix);
        return fail ? 1 : 0;
    }
}
'@
[IO.File]::Copy($exe, $dll)
