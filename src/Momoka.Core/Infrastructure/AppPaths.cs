using Momoka.Configuration;

namespace Momoka.Infrastructure;

/// <summary>
/// Every on-disk location the app owns, resolved from a single root so tests can
/// point the whole app at a temp directory.
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    public static AppPaths Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Momoka"));

    public string Root { get; }

    public string SettingsFile => Path.Combine(Root, "settings.json");

    public string SettingsBackupFile => Path.Combine(Root, "settings.backup.json");

    internal string SettingsLegacyRecoveryFile => Path.Combine(Root, "settings.legacy-recovery.json");

    public string ScrobblingRecordsFile => Path.Combine(Root, "scrobbling-records.json");

    public string ImageCacheDirectory => Path.Combine(Root, "cache", "images");

    /// <summary>
    /// MoviePilot 日历的本地缓存。放在数据目录的 cache 下，和海报、着色器缓存同级 —— 它同样是「删了自动重建」
    /// 的加速数据，不是设置或身份；写入时目录由 <see cref="AtomicFile"/> 按需创建。
    /// </summary>
    public string MoviePilotCalendarCacheFile => Path.Combine(Root, "cache", "moviepilot-calendar.json");

    /// <summary>手动弹幕匹配的本地缓存；删掉只会让下次播放重新搜索，不是设置或身份。</summary>
    public string DanmakuMatchCacheFile => Path.Combine(Root, "cache", "danmaku", "manual-matches.json");

    /// <summary>
    /// Where mpv keeps its compiled shader cache. It used to land in the mpv config directory via
    /// <c>gpu-shader-cache-dir="~~/cache/shaders_cache"</c>; with no config directory left, the client
    /// has to name a real one or every playback recompiles the whole chain.
    /// </summary>
    public string ShaderCacheDirectory => Path.Combine(Root, "cache", "shaders");

    public string LogDirectory => Path.Combine(Root, "logs");

    /// <summary>
    /// Where 截图 land.
    /// <para>
    /// This directory is the whole reason the client has a screenshot feature at all. The commands always
    /// worked; what was missing was somewhere to put the files — under <c>--no-config</c> mpv has no
    /// <c>screenshot-directory</c>, so they landed beside the executable and nobody was told where. Named
    /// here, next to the log and cache directories, and 设置 → 关于 shows the path with a button that opens it.
    /// </para>
    /// <para>
    /// <b>2026-09-29 起它还是兜底</b>：设置 → 播放行为的「截图保存目录」留空时，截图就落在这里 —— 裁决在
    /// <see cref="ResolveScreenshotDirectory"/>，填了的值从那一个函数过。
    /// </para>
    /// </summary>
    public string ScreenshotDirectory => Path.Combine(Root, "screenshots");

    /// <summary>
    /// 截图落点的最终裁决：设置里那行（设置 → 播放行为 → 截图保存目录）填了就用它，空着就是
    /// <paramref name="fallback"/> —— 容器交给 <see cref="Playback.PlaybackPlanner"/> 的装机落点。计划层、
    /// 关于卡和自检问的都是这一个函数，四处各抄一遍清洗规则就是这一类 bug 的老窝。
    /// <para>
    /// 清了两件事。<see cref="TypedPath.Clean"/> 掉引号和空白：资源管理器的「复制为路径」贴进来就带着一对
    /// 引号，而带引号的值会让每一条 <c>Path</c> 调用抛异常 —— <see cref="TypedPath"/> 自己的注释里记着那次。
    /// 相对路径展开成绝对：外置 mpv.exe 的工作目录是 mpv.exe 自己那层（<c>MpvProcessBackend</c> 起进程时
    /// 设的），内置 libmpv 用的是本进程的工作目录 —— 同一个「相对」在两个后端会落到两个地方，在计划层
    /// 钉死成一条，mpv 拿到的、关于卡显示的、自检比对的才是同一条路。
    /// </para>
    /// <para>
    /// 字符不合法（手误打进 <c>|</c> 之类）就没法展开：原样交回。mpv 会拒绝它、那一档截图存不出、菜单按
    /// 后端的回话说「未保存」，比在设置页里悄悄改成别的目录诚实。
    /// </para>
    /// </summary>
    public static string? ResolveScreenshotDirectory(string? configured, string? fallback)
    {
        var value = TypedPath.Clean(configured);
        if (value.Length == 0) return fallback;

        try { return Path.GetFullPath(value); }
        catch (Exception) { return value; }
    }

    /// <summary>
    /// Where the embedded Emby console's WebView2 keeps its profile. Named explicitly because a
    /// non-packaged app otherwise gets <c>&lt;exe&gt;.WebView2</c> beside the executable, which in the
    /// publish directory may not be writable — and because that profile holds Emby cookies and the web
    /// client's own localStorage, so it belongs with the rest of this app's data.
    /// <para>
    /// Deliberately not in <see cref="EnsureCreated"/>: most launches never open the console, and an
    /// empty profile directory would then be created for nothing. The page creates it when it needs it.
    /// </para>
    /// </summary>
    public string WebViewDirectory => Path.Combine(Root, "webview2");

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(ImageCacheDirectory);
        Directory.CreateDirectory(ShaderCacheDirectory);
        Directory.CreateDirectory(LogDirectory);

        // Created up front rather than on the first screenshot: mpv creates it itself if it can, but a
        // failure there is a warning in a log nobody is reading while a film plays — and the 关于 card's
        // 「打开」 button has to have somewhere to open from the first launch.
        Directory.CreateDirectory(ScreenshotDirectory);
    }

    /// <summary>
    /// Carries a previous release's data directory over to this one, once.
    /// <para>
    /// The app has shipped under three names before this one — EmbyMpvClient up to v2, EmbyGearless
    /// for v3 and EmbyNian for v4 — so everything a user cares about — server profiles, the
    /// DPAPI-wrapped password and access token, the persisted DeviceId that stops Emby registering a
    /// new device per launch, window geometry, mpv settings and the poster and shader caches — may sit
    /// under an older name. Without this the renamed build starts on an empty folder and silently
    /// looks like a fresh install.
    /// </para>
    /// <para>
    /// Raw copying is gated on <see cref="SettingsFile"/> being absent. Normal startup first uses
    /// <see cref="SettingsStore.PrepareStartupData"/> to preserve a readable current backup; this low-level
    /// copier does not decide whether a settings document is valid. Rather than testing the root itself:
    /// <see cref="EnsureCreated"/> runs while logging starts up, so by the time anything reads
    /// settings the new directory already exists. Copies rather than moves, so rolling back to the
    /// old build is still possible, and never throws — a failed migration must not stop startup.
    /// Source and destination must be separate directory trees. Links are skipped during optional
    /// data copying, and a linked root, ancestor or source settings file is ineligible.
    /// </para>
    /// </summary>
    /// <returns>The directory migrated from, or null when nothing was carried over.</returns>
    public string? MigrateFrom(string legacyRoot)
    {
        if (string.IsNullOrWhiteSpace(legacyRoot)) return null;

        try
        {
            legacyRoot = Path.GetFullPath(legacyRoot);
            if (IsWithinDirectory(Root, legacyRoot) || IsWithinDirectory(legacyRoot, Root)) return null;
            if (!IsOrdinaryDirectoryPath(legacyRoot, allowMissing: false)
                || !IsOrdinaryDirectoryPath(Root, allowMissing: true)) return null;
            if (File.Exists(SettingsFile)) return null;
            var sourceSettings = Path.Combine(legacyRoot, "settings.json");
            if ((File.GetAttributes(sourceSettings) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return null;

            Directory.CreateDirectory(Root);
            var temporary = SettingsFile + $".{Guid.NewGuid():N}.tmp";
            try
            {
                // Publish only a complete main file. A failed read must leave later candidates
                // eligible, and a profile created in the meantime must never be overwritten.
                File.Copy(sourceSettings, temporary);
                File.Move(temporary, SettingsFile);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* 保留主文件迁移结果。 */ }
            }

            // Cache/backup failures cannot undo a successfully committed main profile.
            try { CopyTree(legacyRoot, Root); }
            catch (Exception) { }
            return legacyRoot;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Carries a previous release's data over, from the first candidate that has any.
    /// <para>
    /// Order matters and is the caller's: <see cref="PriorRoots"/> puts the unpackaged build's directory
    /// first, because that is the one a user actually has data in today, and the older product names
    /// after it, newest first. The first candidate whose <c>settings.json</c> is completely copied wins;
    /// a failed main-file copy leaves later candidates eligible. Once the main file has been committed,
    /// <see cref="MigrateFrom"/> refuses the rest by itself, since it is gated on this root not having
    /// a settings file yet.
    /// </para>
    /// </summary>
    /// <returns>The directory migrated from, or null when nothing was carried over.</returns>
    public string? MigrateFromAny(IEnumerable<string> priorRoots)
    {
        foreach (var candidate in priorRoots)
            if (MigrateFrom(candidate) is { } migrated) return migrated;

        return null;
    }

    /// <summary>
    /// Every directory this install might inherit data from, best first.
    /// <para>
    /// The interesting one is the first: packaging the app as MSIX can move
    /// <see cref="Environment.SpecialFolder.LocalApplicationData"/> into the package's own
    /// <c>LocalCache\Local</c>, and then a user who has been running the loose build starts the packaged
    /// one on an empty folder — no servers, no saved password, a new device id registered with Emby.
    /// <see cref="UnvirtualizeLocalAppData"/> works out where the loose build's data is and it is tried
    /// first. When the app is not packaged, or the platform hands back the real path anyway, that
    /// candidate is simply absent and the list is what it always was.
    /// </para>
    /// </summary>
    public static IEnumerable<string> PriorRoots
    {
        get
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            if (UnvirtualizeLocalAppData(localAppData) is { } real)
                yield return Path.Combine(real, "Momoka");

            foreach (var name in (string[])["EmbyNian", "EmbyGearless", "EmbyMpvClient"])
                yield return Path.Combine(localAppData, name);
        }
    }

    /// <summary>
    /// Turns a packaged app's redirected LocalAppData back into the machine's real one, or returns null
    /// when the path was not redirected.
    /// <para>
    /// MSIX gives a package its own view at
    /// <c>&lt;LocalAppData&gt;\Packages\&lt;PackageFamilyName&gt;\LocalCache\Local</c>. Recognising it by
    /// that shape — the three fixed trailing segments and a <c>Packages</c> before the family name —
    /// rather than by asking for package identity keeps this a pure function: Core takes no Windows App
    /// SDK reference, and this is the one judgment in the migration that has a single right answer per
    /// input, so it is the part worth a test rather than a comment.
    /// </para>
    /// </summary>
    public static string? UnvirtualizeLocalAppData(string localAppData)
    {
        if (string.IsNullOrWhiteSpace(localAppData)) return null;

        var parts = Path.GetFullPath(localAppData)
            .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);

        // …\Packages\<family>\LocalCache\Local — five segments from the tail, and the real root is
        // whatever sat in front of them.
        if (parts.Length < 5) return null;
        if (!parts[^1].Equals("Local", StringComparison.OrdinalIgnoreCase)) return null;
        if (!parts[^2].Equals("LocalCache", StringComparison.OrdinalIgnoreCase)) return null;
        if (!parts[^4].Equals("Packages", StringComparison.OrdinalIgnoreCase)) return null;

        var real = string.Join(Path.DirectorySeparatorChar, parts[..^4]);
        // A rooted path lost its trailing separator to the split ("C:" is not "C:\").
        if (real.Length == 2 && real[1] == ':') real += Path.DirectorySeparatorChar;
        return real;
    }

    /// <summary>
    /// The data directory of the release this one was renamed from, used by <see cref="MigrateFrom"/>.
    /// Every earlier name is tried, newest first — v4 shipped as EmbyNian, v3 as EmbyGearless between
    /// it and the EmbyMpvClient v2 name — and the v2 name stays as the fallback for machines that ran
    /// none of the later ones.
    /// </summary>
    public static string LegacyDefaultRoot
    {
        get
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (var name in (string[])["EmbyNian", "EmbyGearless", "EmbyMpvClient"])
            {
                var candidate = Path.Combine(localAppData, name);
                if (Directory.Exists(candidate)) return candidate;
            }
            return Path.Combine(localAppData, "EmbyMpvClient");
        }
    }

    /// <summary>
    /// The directory whose <c>settings.json</c> is this machine's real profile — <see cref="Default"/>
    /// when it has one, otherwise the newest earlier name that does, otherwise <see cref="Default"/>.
    /// <para>
    /// <see cref="Default"/> on its own is not enough after a rename. A build that has just been renamed
    /// starts on a directory nobody has written to yet, while the server list, the DPAPI-wrapped token
    /// and the saved window geometry all sit under the name it used to have. Normal startup closes that
    /// gap by migrating (<see cref="MigrateFromAny"/>), but the desktop self-check deliberately does not
    /// migrate — it must never write to the production directory — so it has to <b>look for</b> the
    /// profile instead of assuming where it is.
    /// </para>
    /// <para>
    /// Getting this wrong is quiet rather than loud, which is why it is a named function with a test:
    /// the self-check falls back to fresh defaults, never signs in, and a hundred checks that need a
    /// session simply do not happen — the report still says "passed" about everything it did run.
    /// </para>
    /// </summary>
    public static AppPaths ResolveProfile() => ResolveProfile([Default.Root, .. PriorRoots]);

    /// <summary>
    /// The candidate list is a parameter so the choice can be tested without a machine that has been
    /// renamed; <see cref="ResolveProfile()"/> passes this install's own candidates in order.
    /// </summary>
    public static AppPaths ResolveProfile(IEnumerable<string> candidates)
    {
        AppPaths? first = null;

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;

            AppPaths paths;
            try { paths = new AppPaths(candidate); }
            catch (Exception) { continue; }

            first ??= paths;
            // Diagnostics must keep the current profile's recovery problem visible. Choosing an older
            // main file would bypass SelfCheckRun's strict "restore the current backup first" guard.
            if (File.Exists(paths.SettingsFile) || File.Exists(paths.SettingsBackupFile)
                || File.Exists(paths.SettingsLegacyRecoveryFile)) return paths;
        }

        return first ?? Default;
    }

    private static bool IsWithinDirectory(string path, string directory)
    {
        var relative = Path.GetRelativePath(directory, path);
        return !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static bool IsOrdinaryDirectoryPath(string path, bool allowMissing)
    {
        var components = new Stack<DirectoryInfo>();
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
            components.Push(directory);

        while (components.TryPop(out var directory))
        {
            var attributes = AttributesIfPresent(directory.FullName);
            if (attributes is null) return allowMissing;
            if (!IsOrdinaryDirectory(attributes.Value)) return false;
        }

        return true;
    }

    private static bool IsOrdinaryDirectory(FileAttributes attributes) =>
        (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;

    private static FileAttributes? AttributesIfPresent(string path)
    {
        try { return File.GetAttributes(path); }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static void CopyTree(string from, string to)
    {
        if (!IsOrdinaryDirectory(File.GetAttributes(from))) return;
        if (AttributesIfPresent(to) is { } destination && !IsOrdinaryDirectory(destination)) return;
        Directory.CreateDirectory(to);

        foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos())
        {
            var target = Path.Combine(to, entry.Name);
            try
            {
                var attributes = File.GetAttributes(entry.FullName);
                if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((attributes & FileAttributes.Directory) != 0)
                    CopyTree(entry.FullName, target);
                else if (AttributesIfPresent(target) is null)
                    File.Copy(entry.FullName, target);
            }
            // Optional entries can disappear, be unreadable or conflict with data already present.
            // Keep copying the remaining ordinary entries after an individual failure.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
