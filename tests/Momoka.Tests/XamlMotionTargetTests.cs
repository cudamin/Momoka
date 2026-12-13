using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>Source contract for Storyboard target names and x:Load deferral; native probes still own rendered motion.</summary>
internal static class XamlMotionTargetTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static void Register()
    {
        Test("XAML 动效目标：TargetName 必须可解析，且不能指向 x:Load 延迟元素", () =>
        {
            var root = Path.Combine(Root(), "src", "Momoka.Shell");
            var count = 0;
            foreach (var file in Directory.GetFiles(root, "*.xaml", SearchOption.AllDirectories)
                         .Where(file => !Generated(file)))
            {
                Validate(XDocument.Load(file), Path.GetRelativePath(Root(), file));
                count++;
            }
            Assert.True(count > 50, $"扫描到的 XAML 太少：{count}");
        });

        Test("XAML 动效目标：缺失名与延迟元素会被检查拒绝", () =>
        {
            var missing = XDocument.Parse("""
                <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <Grid.Resources>
                    <Storyboard x:Key="S"><DoubleAnimation Storyboard.TargetName="Nope" /></Storyboard>
                  </Grid.Resources>
                </Grid>
                """);
            Assert.Throws<AssertionException>(() => Validate(missing, "missing.xaml"));

            var deferred = XDocument.Parse("""
                <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <Border x:Name="Badge" x:Load="False" />
                  <Grid.Resources>
                    <Storyboard x:Key="S"><DoubleAnimation Storyboard.TargetName="Badge" /></Storyboard>
                  </Grid.Resources>
                </Grid>
                """);
            Assert.Throws<AssertionException>(() => Validate(deferred, "deferred.xaml"));
        });
    }

    private static void Validate(XDocument doc, string label)
    {
        // Duplicate names are legal in separate templates in one file; this check is file-level, not namescope-aware.
        var named = doc.Descendants()
            .Where(element => element.Attribute(Xaml + "Name") is not null)
            .GroupBy(element => element.Attribute(Xaml + "Name")!.Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var target in Targets(doc))
        {
            Assert.True(named.ContainsKey(target), $"{label} 的 Storyboard.TargetName「{target}」没有同名 x:Name");
            Assert.False(named[target].Attribute(Xaml + "Load") is not null,
                $"{label} 的「{target}」被 x:Load 延迟，Storyboard 开始播放时不在名称域");
        }
    }

    private static IEnumerable<string> Targets(XDocument doc) =>
        doc.Descendants()
            .SelectMany(element => element.Attributes())
            .Where(attribute => attribute.Name.LocalName == "Storyboard.TargetName")
            .Select(attribute => attribute.Value)
            .Concat(doc.Descendants()
                .Where(element => element.Name.LocalName == "Setter")
                .Where(element => element.Attribute("Property")?.Value == "Storyboard.TargetName")
                .Select(element => element.Attribute("Value")?.Value)
                .OfType<string>());

    private static bool Generated(string file) => Path.GetRelativePath(Root(), file).Split(Path.DirectorySeparatorChar)
        .Any(part => part is "bin" or "obj");

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("本树源码缺失");
    }
}
