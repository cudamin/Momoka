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
[assembly: AssemblyMetadata("Momoka.Probes", "1")]
public static class QueueFixture {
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
        var timer = Stopwatch.StartNew();
        while (File.Exists(Path.Combine(home, "hold.flag"))) {
            if (timer.ElapsedMilliseconds > 20000) return 20;
            Thread.Sleep(25);
        }
        Thread.Sleep(400);
        string folder = "shell-probe-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff") + "-" + pid;
        string logs = Path.Combine(profile, "Momoka", "logs", folder, "logs");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "app-fixture.log"), "[fixture] 主窗口开在第 1 块屏幕（共 1 块，主屏）\n");
        File.WriteAllText(Path.Combine(logs, "shell-probe-scope.txt"), "执行区域：" + sections + "\n");
        bool fail = Array.IndexOf(sections.Split(','), "settings") >= 0;
        string checks = "[{\"Name\":\"fixture A\",\"Passed\":true,\"Detail\":\"fixture\"},{\"Name\":\"fixture B\",\"Passed\":true,\"Detail\":\"fixture\"}";
        if (fail) checks += ",{\"Name\":\"fixture settings\",\"Passed\":false,\"Detail\":\"fixture\"}";
        File.WriteAllText(Path.Combine(logs, "shell-probe.json"), checks + "]\n");
        File.AppendAllText(events, "end" + suffix);
        return fail ? 1 : 0;
    }
}
'@
[IO.File]::Copy($exe, $dll)
