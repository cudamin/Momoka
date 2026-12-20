using System.Security.Cryptography;
using System.Text;

namespace Momoka.Shell.Views;

/// <summary>测试侧计算生产页面证据；生产页面不再为夹具生成常量。</summary>
internal static class DashboardSourceEvidence
{
    internal const int VerbatimRegions = 5;

    internal static string Path
    {
        get
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
                if (File.Exists(System.IO.Path.Combine(directory.FullName, "Momoka.sln")))
                    return System.IO.Path.Combine(directory.FullName, "src", "Momoka.Shell", "Views", "DashboardPage.xaml.cs");
            throw new DirectoryNotFoundException("未找到当前工作树");
        }
    }

    internal static string Sha256 => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path)));

    internal static string Text => Encoding.UTF8.GetString(File.ReadAllBytes(Path)).Replace("\r\n", "\n");
}
