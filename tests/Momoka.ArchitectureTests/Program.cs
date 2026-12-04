using System.Reflection;
using System.Text;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            if (args.Length != 1) throw new ArgumentException("请传入本次构建输出的 Shell DLL 路径。");
            var shell = Path.GetFullPath(args[0]);
            if (!File.Exists(shell)) throw new FileNotFoundException("找不到指定的 Shell DLL。", shell);
            var core = Path.Combine(Path.GetDirectoryName(shell)!, "Momoka.Core.dll");
            if (!File.Exists(core)) throw new FileNotFoundException("找不到 Shell 同目录的 Core DLL。", core);
            Console.WriteLine($"Core  ：{core}（{AssemblyName.GetAssemblyName(core).FullName}）");
            Console.WriteLine($"Shell ：{shell}（{AssemblyName.GetAssemblyName(shell).FullName}）");
            ArchitectureCases.Register(core, shell);
            return TestHarness.Run();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"架构检查启动失败：{error.GetType().FullName} HResult=0x{error.HResult:X8}");
            Console.Error.WriteLine(error);
            return 2;
        }
    }
}
