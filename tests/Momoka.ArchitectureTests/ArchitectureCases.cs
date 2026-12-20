using Mono.Cecil;
using NetArchTest.Rules;

namespace Momoka.Tests;

/// <summary>
/// 把 CLAUDE.md 里「Core 不依赖 UI 框架」「Shell 的服务层/媒体层/窗口层/视图模型不回头摸视图」这些句子
/// 变成一扫就红的东西。
///
/// 每条规则都先在这棵树上跑过：当前全部通过，不是照搬别人的架构模板。规则只收真实存在、并且有明确
/// 反例方向的东西。
///
/// 失败信息必须能直接干活：类型全名 + NetArchTest 给出的依赖解释，而不是只说「有条规则没过」。
/// </summary>
internal static class ArchitectureCases
{
    private static readonly string[] PlannerRuntimeDependencies =
    [
        "System.Diagnostics.Process", "System.Net.Http", "System.Net.Sockets",
        "Momoka.Playback.IPlaybackBackend", "Momoka.Playback.LibMpvBackend",
        "Momoka.Playback.IPlaybackHandle", "Momoka.Playback.MpvProcessBackend",
        "Momoka.Playback.PlaybackService", "Momoka.Services.PlaybackBackendFactory",
    ];

    public static void Register(string corePath, string shellPath)
    {
        var searchDirectories = new[] { Path.GetDirectoryName(shellPath)! };
        var core = Types.FromFile(corePath, searchDirectories);
        var shell = Types.FromFile(shellPath, searchDirectories);

        TestHarness.Test("架构：Core 不依赖 UI 技术栈（WinUI / WinRT / WinForms / System.Drawing）", () =>
            Pass("Core 依赖了 UI 技术栈",
                core.ShouldNot().HaveDependencyOnAny(
                    "Microsoft.UI", "Windows.UI", "Microsoft.Windows", "System.Windows", "System.Drawing")));

        TestHarness.Test("架构：Core 不依赖 Shell", () =>
            Pass("Core 依赖了 Shell",
                core.ShouldNot().HaveDependencyOnAny("Momoka.Shell")));

        TestHarness.Test("架构：PlaybackPlanner 不依赖进程、网络或播放器后端", () =>
            Pass("播放计划层依赖了进程、网络或播放器后端",
                PlannerBoundary(core, "Momoka.Playback.PlaybackPlanner"),
                requireSelection: true));

        TestHarness.Test("架构：Planner 依赖守卫识别实际调用并忽略字符串", () =>
        {
            var fixtures = Types.FromFile(typeof(ArchitectureCases).Assembly.Location, searchDirectories);
            foreach (var fixture in new[] { typeof(PlannerHttpFixture), typeof(PlannerProcessFixture), typeof(PlannerSocketFixture) })
            {
                var result = PlannerBoundary(fixtures, fixture.FullName!).GetResult();
                Assert.False(result.IsSuccessful, $"编译后的违规调用未被识别：{fixture.Name}");
            }
            Pass("字符串或同名前缀的其它类型被误判", PlannerBoundary(fixtures, typeof(PlannerDecisionFixture).FullName!),
                requireSelection: true);
        });

        TestHarness.Test("架构：Planner 的手写嵌套类型也不能依赖网络", () =>
        {
            var fixtures = Types.FromFile(typeof(ArchitectureCases).Assembly.Location, searchDirectories);
            var result = PlannerBoundary(fixtures, typeof(PlannerDecisionFixtureWithNetwork).FullName!).GetResult();
            Assert.False(result.IsSuccessful, "未识别嵌套类型中的 HTTP 依赖");
            Assert.True(result.FailingTypes?.Any(type => type.Name == "Helper") == true, "应定位到实际使用 HTTP 的嵌套类型");
        });

        TestHarness.Test("架构：Shell 不依赖任何测试程序集", () =>
            Pass("Shell 依赖了测试程序集",
                shell.ShouldNot().HaveDependencyOnAny("Momoka.Tests")));

        TestHarness.Test("架构：Shell.Services 不依赖 Views", () =>
            Pass("服务层依赖了视图",
                shell.That().ResideInNamespaceMatching("^Momoka\\.Shell\\.Services")
                    .ShouldNot().HaveDependencyOnAny("Momoka.Shell.Views"),
                requireSelection: true));

        TestHarness.Test("架构：Shell.Media 不依赖 Views", () =>
            Pass("媒体层依赖了视图",
                shell.That().ResideInNamespaceMatching("^Momoka\\.Shell\\.Media")
                    .ShouldNot().HaveDependencyOnAny("Momoka.Shell.Views"),
                requireSelection: true));

        TestHarness.Test("架构：Shell.Windowing 不依赖 Views", () =>
            Pass("窗口层依赖了视图",
                shell.That().ResideInNamespaceMatching("^Momoka\\.Shell\\.Windowing")
                    .ShouldNot().HaveDependencyOnAny("Momoka.Shell.Views"),
                requireSelection: true));

        TestHarness.Test("架构：Shell.ViewModels 不依赖 Views", () =>
            Pass("视图模型依赖了视图",
                shell.That().ResideInNamespaceMatching("^Momoka\\.Shell\\.ViewModels")
                    .ShouldNot().HaveDependencyOnAny("Momoka.Shell.Views"),
                requireSelection: true));

        TestHarness.Test("架构：Core 的程序集引用只有框架（没有第三方运行时包）", () =>
        {
            // NetArchTest 看的是类型依赖，这一条看的是程序集引用表：Core 的轻量是「不引 NuGet 运行时」
            // （见 Directory.Build.props 注释与 CLAUDE.md），只有引用表能证明它没被悄悄拖进一个包。
            using var assembly = AssemblyDefinition.ReadAssembly(corePath);
            var allowed = new[] { "System.", "Microsoft.Win32.Primitives", "netstandard", "mscorlib" };
            var offenders = assembly.MainModule.AssemblyReferences
                .Select(reference => reference.Name)
                .Where(name => !allowed.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
                .Order(StringComparer.Ordinal)
                .ToArray();
            Assert.True(offenders.Length == 0,
                "Core 出现了框架外的程序集引用：" + string.Join("、", offenders));
        });

        TestHarness.Test("架构：Core.Diagnostics 不依赖其他 Core 命名空间", () =>
            Pass("诊断层依赖了其他 Core 命名空间",
                core.That().ResideInNamespaceMatching("^Momoka\\.Diagnostics")
                    .ShouldNot().HaveDependencyOnAny(CoreDependencyPrefixes(corePath, "Momoka.Diagnostics")),
                requireSelection: true));

        TestHarness.Test("架构：Core.Infrastructure 仅允许依赖 Momoka 与 Core.Diagnostics", () =>
            Pass("基础设施层依赖了允许范围外的 Core 命名空间",
                core.That().ResideInNamespaceMatching("^Momoka\\.Infrastructure")
                    .ShouldNot().HaveDependencyOnAny(
                        CoreDependencyPrefixes(corePath, "Momoka.Infrastructure", "Momoka.Diagnostics", "Momoka")),
                requireSelection: true));

        TestHarness.Test("架构：Core.Emby 不依赖 FnNas/FnMusic/Plex 后端命名空间", () =>
            Pass("Emby 协议命名空间回头依赖了其他后端命名空间",
                core.That().ResideInNamespaceMatching("^Momoka\\.Emby$")
                    .ShouldNot().HaveDependencyOnAny("Momoka.FnNas", "Momoka.FnMusic", "Momoka.Plex"),
                requireSelection: true));

        TestHarness.Test("架构：Core.Danmaku 不反向依赖 mpv 或播放命名空间", () =>
            Pass("弹幕核心命名空间反向依赖了 mpv 或播放命名空间",
                core.That().ResideInNamespaceMatching("^Momoka\\.Danmaku($|\\.)")
                    .ShouldNot().HaveDependencyOnAny("Momoka.Mpv", "Momoka.Playback"),
                requireSelection: true));

        TestHarness.Test("架构：Core 命名空间双向环计数不超过基线（13）", () =>
        {
            var pairs = NamespaceCyclePairs(corePath);
            Assert.True(pairs.Count <= 13,
                "Core 命名空间双向环由基线 13 增至 " + pairs.Count + "："
                + string.Join("、", pairs.Select(pair => pair.First + " ↔ " + pair.Second)));
        });

        TestHarness.Test("架构：命名空间环检测识别双向依赖并忽略单向依赖", () =>
        {
            var pairs = NamespaceCyclePairs(typeof(ArchitectureCases).Assembly.Location);
            Assert.True(pairs.Contains((
                    "Momoka.ArchitectureTests.FixtureOne", "Momoka.ArchitectureTests.FixtureTwo")),
                "没有识别互指的两个命名空间");
            Assert.False(pairs.Any(pair =>
                    pair.First == "Momoka.ArchitectureTests.FixtureThree"
                    || pair.Second == "Momoka.ArchitectureTests.FixtureThree"),
                "把单向依赖误报成了双向环");
        });
    }

    private static string[] CoreDependencyPrefixes(string corePath, params string[] allowedNamespaces)
    {
        using var assembly = AssemblyDefinition.ReadAssembly(corePath);
        var allowed = new HashSet<string>(allowedNamespaces, StringComparer.Ordinal);
        var prefixes = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in assembly.MainModule.Types)
        {
            if (type.Name.StartsWith("<", StringComparison.Ordinal)) continue;
            var ns = type.Namespace ?? "";
            if (ns.Length == 0 || !ns.StartsWith("Momoka", StringComparison.Ordinal) || allowed.Contains(ns)) continue;
            if (ns == "Momoka")
            {
                // A bare "Momoka" prefix would also match Momoka.Diagnostics and other allowed namespaces.
                if (!allowed.Contains("Momoka")) prefixes.Add(type.FullName);
                continue;
            }
            prefixes.Add(ns);
        }
        return [.. prefixes];
    }

    private static List<(string First, string Second)> NamespaceCyclePairs(string assemblyPath)
    {
        using var assembly = AssemblyDefinition.ReadAssembly(assemblyPath);
        var module = assembly.MainModule;
        var edges = new HashSet<(string Source, string Target)>();
        foreach (var type in module.Types)
        {
            var typeNamespace = type.Namespace ?? "";
            if (type.Name == "<Module>" || type.Name.StartsWith("<PrivateImplementationDetails>", StringComparison.Ordinal)
                || typeNamespace.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)
                || typeNamespace.StartsWith("System.Runtime.CompilerServices", StringComparison.Ordinal)) continue;
            var source = typeNamespace;
            if (source.Length == 0) continue;
            var references = new List<TypeReference>();
            CollectMemberReferences(type, references);
            foreach (var reference in references)
            {
                if (reference.Scope?.Name != module.Name && reference.Scope?.Name != assembly.Name.Name) continue;
                var target = RootNamespace(reference);
                if (target.Length == 0 || target == source) continue;
                edges.Add((source, target));
            }
        }
        return [.. edges
            .Where(edge => edge.Source.CompareTo(edge.Target) < 0 && edges.Contains((edge.Target, edge.Source)))
            .Select(edge => (edge.Source, edge.Target))
            .OrderBy(pair => pair.Source, StringComparer.Ordinal)
            .ThenBy(pair => pair.Target, StringComparer.Ordinal)];
    }

    private static string RootNamespace(TypeReference reference)
    {
        var current = reference;
        while (current.DeclaringType is { } parent) current = parent;
        return current.Namespace ?? "";
    }

    private static void CollectTypeReferences(TypeReference? reference, List<TypeReference> bag)
    {
        switch (reference)
        {
            case null:
                return;
            case GenericInstanceType generic:
                bag.Add(generic.ElementType);
                foreach (var argument in generic.GenericArguments) CollectTypeReferences(argument, bag);
                return;
            case ArrayType array:
                CollectTypeReferences(array.ElementType, bag);
                return;
            case ByReferenceType byReference:
                CollectTypeReferences(byReference.ElementType, bag);
                return;
            case PointerType pointer:
                CollectTypeReferences(pointer.ElementType, bag);
                return;
            case OptionalModifierType optional:
                CollectTypeReferences(optional.ElementType, bag);
                CollectTypeReferences(optional.ModifierType, bag);
                return;
            case RequiredModifierType required:
                CollectTypeReferences(required.ElementType, bag);
                CollectTypeReferences(required.ModifierType, bag);
                return;
            case PinnedType pinned:
                CollectTypeReferences(pinned.ElementType, bag);
                return;
            case GenericParameter:
                return;
            default:
                bag.Add(reference);
                return;
        }
    }

    private static void CollectMemberReferences(TypeDefinition type, List<TypeReference> bag)
    {
        CollectTypeReferences(type.BaseType, bag);
        foreach (var implementation in type.Interfaces) CollectTypeReferences(implementation.InterfaceType, bag);
        foreach (var parameter in type.GenericParameters)
            foreach (var constraint in parameter.Constraints) CollectTypeReferences(constraint.ConstraintType, bag);
        foreach (var attribute in type.CustomAttributes)
        {
            CollectTypeReferences(attribute.AttributeType, bag);
            foreach (var argument in attribute.ConstructorArguments)
            {
                CollectTypeReferences(argument.Type, bag);
                if (argument.Value is TypeReference value) CollectTypeReferences(value, bag);
            }
        }
        foreach (var field in type.Fields)
        {
            CollectTypeReferences(field.FieldType, bag);
            foreach (var attribute in field.CustomAttributes) CollectTypeReferences(attribute.AttributeType, bag);
        }
        foreach (var property in type.Properties)
        {
            CollectTypeReferences(property.PropertyType, bag);
            foreach (var attribute in property.CustomAttributes) CollectTypeReferences(attribute.AttributeType, bag);
        }
        foreach (var @event in type.Events) CollectTypeReferences(@event.EventType, bag);
        foreach (var method in type.Methods)
        {
            CollectTypeReferences(method.ReturnType, bag);
            foreach (var parameter in method.Parameters) CollectTypeReferences(parameter.ParameterType, bag);
            foreach (var parameter in method.GenericParameters)
                foreach (var constraint in parameter.Constraints) CollectTypeReferences(constraint.ConstraintType, bag);
            foreach (var attribute in method.CustomAttributes) CollectTypeReferences(attribute.AttributeType, bag);
            if (!method.HasBody) continue;
            foreach (var variable in method.Body.Variables) CollectTypeReferences(variable.VariableType, bag);
            foreach (var handler in method.Body.ExceptionHandlers) CollectTypeReferences(handler.CatchType, bag);
            foreach (var instruction in method.Body.Instructions)
            {
                switch (instruction.Operand)
                {
                    case TypeReference typeReference:
                        CollectTypeReferences(typeReference, bag);
                        break;
                    case MethodReference methodReference:
                        CollectTypeReferences(methodReference.DeclaringType, bag);
                        CollectTypeReferences(methodReference.ReturnType, bag);
                        foreach (var parameter in methodReference.Parameters)
                            CollectTypeReferences(parameter.ParameterType, bag);
                        if (methodReference is GenericInstanceMethod genericMethod)
                            foreach (var argument in genericMethod.GenericArguments)
                                CollectTypeReferences(argument, bag);
                        break;
                    case FieldReference fieldReference:
                        CollectTypeReferences(fieldReference.DeclaringType, bag);
                        CollectTypeReferences(fieldReference.FieldType, bag);
                        break;
                    case CallSite callSite:
                        CollectTypeReferences(callSite.ReturnType, bag);
                        foreach (var parameter in callSite.Parameters) CollectTypeReferences(parameter.ParameterType, bag);
                        break;
                }
            }
        }
        foreach (var nested in type.NestedTypes) CollectMemberReferences(nested, bag);
    }

    private static ConditionList PlannerBoundary(Types types, string rootTypeName) =>
        types.That().MeetCustomRule(type =>
        {
            // NetArchTest 已检查编译器生成的闭包和状态机，手写嵌套类型需要显式选中。
            while (type.DeclaringType is { } parent) type = parent;
            return type.FullName == rootTypeName;
        }).ShouldNot().HaveDependencyOnAny(PlannerRuntimeDependencies);

    private static void Pass(string what, ConditionList conditions, bool requireSelection = false)
    {
        var result = conditions.GetResult();
        var selected = result.SelectedTypesForTesting?.Count() ?? 0;
        // 命名空间拼错时 NetArchTest 会「成功地」检查 0 个类型；这不是通过，是规则失效。
        Assert.True(!requireSelection || selected > 0, $"{what}：规则选中的类型数为 0，先检查命名空间条件。");
        if (result.IsSuccessful) return;

        var failing = (result.FailingTypes ?? [])
            .Select(type => "  · " + type.FullName + (type.Explanation is { } explanation ? " —— " + explanation : ""))
            .ToArray();
        var detail = string.Join("\n", failing.Take(20));
        if (failing.Length > 20) detail += $"\n  ……另有 {failing.Length - 20} 个";
        throw new AssertionException($"{what}（共 {failing.Length} 个类型）：\n{detail}");
    }
}

// These method bodies supply compiled references. No fixture method is invoked.
internal static class PlannerHttpFixture
{
    public static string Create()
    {
        using var client = new System.Net.Http.HttpClient();
        return client.DefaultRequestVersion.ToString();
    }
}

internal static class PlannerProcessFixture
{
    public static int ReadId()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return process.Id;
    }
}

internal static class PlannerSocketFixture
{
    public static bool ReadConnected()
    {
        using var socket = new System.Net.Sockets.TcpClient();
        return socket.Connected;
    }
}

internal static class PlannerDecisionFixture
{
    public static string Label() => "System.Net.Http.HttpClient";
}

internal static class PlannerDecisionFixtureWithNetwork
{
    public static string Label() => Helper.Read();

    private static class Helper
    {
        public static string Read()
        {
            using var client = new System.Net.Http.HttpClient();
            return client.Timeout.ToString();
        }
    }
}
