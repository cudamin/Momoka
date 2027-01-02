// 提权后只做一件事：核对本机调度脚本的摘要，再用 Windows PowerShell 运行它。
// 不接受路径、命令或账号。程序集属性决定管理员提示里显示的名称。占位符由门禁在编译前替换。
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

[assembly: AssemblyTitle("Momoka 虚拟机探针")]
[assembly: AssemblyDescription("Momoka 虚拟机探针")]
[assembly: AssemblyProduct("Momoka")]
[assembly: AssemblyCompany("Momoka")]
[assembly: AssemblyCopyright("Momoka")]

public static class Program
{
    // 用法：Momoka虚拟机探针.exe -JobId <32 位小写十六进制> -RequestHash <64 位大写十六进制>
    public static int Main(string[] args)
    {
        if (args.Length != 4 || args[0] != "-JobId" || args[2] != "-RequestHash" ||
            !Regex.IsMatch(args[1], "^[a-f0-9]{32}$") || !Regex.IsMatch(args[3], "^[A-F0-9]{64}$")) return 2;
        string bridge = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA"), "MomokaProbeVM", "scripts", "probe-vm-host.ps1");
        if (!File.Exists(bridge)) return 2;
        using (SHA256 sha = SHA256.Create())
        {
            using (FileStream stream = File.OpenRead(bridge))
            {
                string actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                if (!String.Equals(actual, "__BRIDGE_SHA256__", StringComparison.Ordinal)) return 2;
            }
        }
        string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        ProcessStartInfo start = new ProcessStartInfo(powershell,
            "-NoProfile -File \"" + bridge + "\" -JobId " + args[1] + " -RequestHash " + args[3]);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.WorkingDirectory = Path.GetDirectoryName(bridge);
        using (Process process = Process.Start(start))
        {
            process.WaitForExit();
            return process.ExitCode;
        }
    }
}
