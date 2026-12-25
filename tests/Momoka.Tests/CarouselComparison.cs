using System.Diagnostics;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

namespace Momoka.Tests;

/// <summary>离线比较本树归档的两份 Core。首次调用也计时，对照图的生成不预热其中任何一版。</summary>
internal static class CarouselComparison
{
    private delegate (byte[] Pixels, int Width) Extend(ReadOnlySpan<byte> pixels, int width, int height, CancellationToken token);
    private delegate void Blur(byte[] pixels, int width, int height, double sigma, CancellationToken token);

    internal static int Run(string before, string after, bool firstOnly = false)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
        if (directory is null || !Environment.Is64BitProcess) return 2;
        var root = Path.Combine(directory.FullName, "artifacts");
        if (CorePath(root, before) is not { } first || CorePath(root, after) is not { } second) return 2;
        var paths = new[] { first, second };
        var hashes = paths.Select(path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))).ToArray();
        if (hashes[0] == hashes[1]) return 2;
        var variants = paths.Select((path, index) =>
        {
            var assembly = new AssemblyLoadContext(index.ToString()).LoadFromAssemblyPath(path);
            return (extend: assembly.GetType("Momoka.Emby.CarouselBackdrop", throwOnError: true)!
                    .GetMethod("ExtendLeft")!.CreateDelegate<Extend>(),
                blur: assembly.GetType("Momoka.Emby.GaussianBackdrop", throwOnError: true)!
                    .GetMethod("Apply")!.CreateDelegate<Blur>());
        }).ToArray();
        using var process = Process.GetCurrentProcess();
        var random = new Random(56201);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            hashes,
            cpu = Environment.ProcessorCount,
            runtime = Environment.Version.ToString(),
            lanes = System.Numerics.Vector<double>.Count,
            firstOnly
        }));
        foreach (var (width, height, sigma) in new[]
        {
            (1280, 720, 0), (600, 338, 0), (1279, 721, 0), (1, 1, 0), (19, 17, 0), (1280, 720, 12), (1280, 720, 24)
        })
        {
            var input = new byte[width * height * 4];
            random.NextBytes(input);
            var saved = input.ToArray();
            byte[]? expected = null;
            var name = sigma == 0 ? "carousel" : $"sigma{sigma}";
            for (int i = -6; i < (width > 100 ? 40 : 2); i++)
            {
                for (int order = 0; order < 2; order++)
                {
                    int index = (i + order) & 1;
                    var variant = variants[index];
                    if (sigma != 0) saved.CopyTo(input, 0);
                    var cpu = process.TotalProcessorTime;
                    int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
                    var pauseStart = GC.GetTotalPauseDuration();
                    var allocation = GC.GetTotalAllocatedBytes(true);
                    var start = Stopwatch.GetTimestamp();
                    (byte[] Pixels, int Width) result;
                    if (sigma == 0) result = variant.extend(input, width, height, default);
                    else
                    {
                        variant.blur(input, width, height, sigma, default);
                        result = (input, width);
                    }
                    var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    var bytes = GC.GetTotalAllocatedBytes(true) - allocation;
                    var pause = (GC.GetTotalPauseDuration() - pauseStart).TotalMilliseconds;
                    var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                    var collections = new[] { GC.CollectionCount(0) - gen0, GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2 };
                    expected ??= result.Pixels.ToArray();
                    if (result.Pixels.Length != checked(result.Width * height * 4) || !result.Pixels.AsSpan().SequenceEqual(expected)
                        || (sigma == 0 && !input.AsSpan().SequenceEqual(saved)))
                        throw new InvalidOperationException($"{name} 像素或输入改变 {width}×{height}，第 {i} 轮");
                    Console.WriteLine(JsonSerializer.Serialize(new { width, height, i, order, index, name, ms, bytes, pause, cpuMs, collections }));
                }
                if (firstOnly) return 0;
            }
        }
        return 0;
    }

    internal static string? CorePath(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = Path.GetFullPath(path);
            if (full.StartsWith(@"\", StringComparison.Ordinal) || Path.GetFileName(full) != "Momoka.Core.dll"
                || !full.StartsWith(root + Path.DirectorySeparatorChar,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return null;
            var entry = Path.GetPathRoot(full)!;
            foreach (var part in full[entry.Length..].Split(Path.DirectorySeparatorChar))
            {
                entry = Path.Combine(entry, part);
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0) return null;
            }
            return File.Exists(full) ? full : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
