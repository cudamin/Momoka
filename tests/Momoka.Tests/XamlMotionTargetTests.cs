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

        Test("XAML 动效目标：缺失名、延迟容器与跨模板同名都会被拒绝", () =>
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

            var deferredParent = XDocument.Parse("""
                <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <Border x:Load="False"><TextBlock x:Name="NestedBadge" /></Border>
                  <Grid.Resources>
                    <Storyboard x:Key="S"><DoubleAnimation Storyboard.TargetName="NestedBadge" /></Storyboard>
                  </Grid.Resources>
                </Grid>
                """);
            Assert.Throws<AssertionException>(() => Validate(deferredParent, "deferred-parent.xaml"));

            var wrongTemplateScope = XDocument.Parse("""
                <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <Grid.Resources>
                    <ControlTemplate x:Key="Other"><Border x:Name="TemplateBadge" /></ControlTemplate>
                    <Storyboard x:Key="S"><DoubleAnimation Storyboard.TargetName="TemplateBadge" /></Storyboard>
                  </Grid.Resources>
                </Grid>
                """);
            Assert.Throws<AssertionException>(() => Validate(wrongTemplateScope, "other-template-scope.xaml"));
        });

        Test("XAML 动效目标：不同模板可以各自使用同名目标", () =>
        {
            var templates = XDocument.Parse("""
                <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <Grid.Resources>
                    <DataTemplate x:Key="A"><Border x:Name="Badge" x:Load="False" /></DataTemplate>
                    <ControlTemplate x:Key="B">
                      <Border x:Name="Badge">
                        <Border.Resources>
                          <Storyboard x:Key="S"><DoubleAnimation Storyboard.TargetName="Badge" /></Storyboard>
                        </Border.Resources>
                      </Border>
                    </ControlTemplate>
                  </Grid.Resources>
                </Grid>
                """);
            Validate(templates, "two-templates.xaml");
        });
    }

    private static void Validate(XDocument doc, string label)
    {
        var named = doc.Descendants()
            .Where(element => element.Attribute(Xaml + "Name") is not null)
            .GroupBy(element => element.Attribute(Xaml + "Name")!.Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        foreach (var (target, anchor) in Targets(doc))
        {
            Assert.True(named.ContainsKey(target), $"{label} 的 Storyboard.TargetName「{target}」没有同名 x:Name");
            var scope = NameScope(anchor, doc);
            var scoped = named[target].Where(element => ReferenceEquals(NameScope(element, doc), scope)).ToArray();
            Assert.True(scoped.Length > 0,
                $"{label} 的 Storyboard.TargetName「{target}」只出现在其它模板名称域");
            Assert.True(scoped.Any(element => !IsDeferred(element)),
                $"{label} 的「{target}」自身或父容器被 x:Load 延迟，Storyboard 开始播放时不在名称域");
        }
    }

    private static XElement NameScope(XElement element, XDocument document) =>
        element.AncestorsAndSelf().FirstOrDefault(ancestor =>
            ancestor.Name.LocalName is "ControlTemplate" or "DataTemplate") ?? document.Root!;

    private static bool IsDeferred(XElement element) =>
        element.AncestorsAndSelf().Any(ancestor => ancestor.Attribute(Xaml + "Load") is not null);

    private static IEnumerable<(string Name, XElement Anchor)> Targets(XDocument doc) =>
        doc.Descendants()
            .SelectMany(element => element.Attributes()
                .Where(attribute => attribute.Name.LocalName == "Storyboard.TargetName")
                .Select(attribute => (Name: attribute.Value, Anchor: element)))
            .Concat(doc.Descendants()
                .Where(element => element.Name.LocalName == "Setter")
                .Where(element => element.Attribute("Property")?.Value == "Storyboard.TargetName")
                .Select(element => (Name: element.Attribute("Value")?.Value, Anchor: element))
                .Where(target => !string.IsNullOrWhiteSpace(target.Name))
                .Select(target => (Name: target.Name!, Anchor: target.Anchor)));

    private static bool Generated(string file) => Path.GetRelativePath(Root(), file).Split(Path.DirectorySeparatorChar)
        .Any(part => part is "bin" or "obj");

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("本树源码缺失");
    }
}
