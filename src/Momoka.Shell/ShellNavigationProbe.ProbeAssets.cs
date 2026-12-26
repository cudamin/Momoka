using System.Globalization;
using Momoka.Emby;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    internal const string ProbeAssetFolder = "ProbeAssets";
    internal const string ProbeAssetEnvironment = "MOMOKA_PROBE_ASSETS";

    // 仅接匿名千片库的单项补读。不能拿列表、图片、越界或额外路径伪造一次成功的预览。
    internal static EmbyItem? MotionDetail(string path, int total)
    {
        const string prefix = "/media/emby/Users/user/Items/motion-";
        if (!path.StartsWith(prefix, StringComparison.Ordinal)
            || !int.TryParse(path.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            || index >= total || path != prefix + index.ToString(CultureInfo.InvariantCulture)) return null;
        var name = $"匿名影片 {index + 1}";
        return new EmbyItem
        {
            Id = $"motion-{index}",
            Name = name,
            Type = EmbyItemType.Movie,
            ImageTags = new() { ["Primary"] = "motion" },
            Overview = $"{name}讲述一场穿越山谷的旅程。",
            Genres = ["冒险"],
            CommunityRating = 8.6f,
            LocalTrailerCount = 0
        };
    }

    /// <summary>
    /// Finds an anonymous probe fixture. A probe/dev build copies it to ProbeAssets next to the
    /// executable; Release and publish outputs deliberately ship no test fixture, so the probe
    /// falls back to MOMOKA_PROBE_ASSETS or the repository's tests/fixtures directory above the
    /// executable, and fails with an actionable message instead of treating the run as passed.
    /// </summary>
    internal static string ResolveProbeAsset(string fileName) =>
        ResolveProbeAsset(fileName, AppContext.BaseDirectory,
            Environment.GetEnvironmentVariable(ProbeAssetEnvironment));

    internal static string ResolveProbeAsset(string fileName, string baseDirectory, string? configuredAssets)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (fileName.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0
            || fileName is "." or "..")
            throw new ArgumentException("探针夹具只接受文件名，不接受相对或绝对路径。", nameof(fileName));
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);

        var besideExecutable = Path.Combine(baseDirectory, ProbeAssetFolder, fileName);
        if (File.Exists(besideExecutable)) return Path.GetFullPath(besideExecutable);

        if (!string.IsNullOrWhiteSpace(configuredAssets))
        {
            var configuredPath = Path.Combine(configuredAssets, fileName);
            if (File.Exists(configuredPath)) return Path.GetFullPath(configuredPath);
        }

        for (var directory = new DirectoryInfo(baseDirectory); directory is not null; directory = directory.Parent)
        {
            var repositoryFixture = Path.Combine(directory.FullName, "tests", "fixtures", fileName);
            if (File.Exists(repositoryFixture)) return repositoryFixture;
        }

        throw new FileNotFoundException(
            $"找不到匿名探针夹具 {fileName}。请用探测/开发配置构建（Debug 或 -p:MomokaProbeAssets=true），" +
            $"或设置 {ProbeAssetEnvironment} 指向 tests/fixtures；发布件不携带测试夹具。");
    }
}
