namespace Momoka.Infrastructure;

/// <summary>
/// 命令行上那几个开关怎么读。外壳只收开关和两个带值的（<c>--screen</c>、<c>--theme</c>），所以是自己这一小段
/// 而不是一张选项表；读出来的那份结果是外壳那边的 <c>StartupOptions</c>。
/// <para>
/// 放在这里而不放在 <c>Program</c> 里，是因为验证这件事整个吊在它身上：截图、自检、逐页拍照、换主题拍一张，
/// 每一条命令都要先经过这三个函数。它读错一个字，看到的就是「开关没生效」—— 而那时人多半会去改被验的那一头。
/// 偏偏最容易读错的几种写法在屏上一次也碰不到：<c>--theme --dump-ui</c>（值没给，下一个词是另一个开关）、
/// <c>--screen=</c>（等号后面空着）、<c>/screen 2</c>（斜杠起头，Windows 上的老写法）。
/// </para>
/// </summary>
public static class StartupArgs
{
    private const string StandalonePlaybackProbeFlag = "--probe-standalone-playback";
    private const string StandalonePlaybackProbeNextFlag = "--probe-standalone-playback-next";
    private const string SelfCheckFlag = "--self-check";
    private const string SelfCheckDataFlag = "--self-check-data";

    /// <summary>
    /// 这个开关在不在。前面的横线和斜杠都不算数，大小写也不算 —— <c>--dump-ui</c>、<c>-dump-ui</c>、
    /// <c>/Dump-UI</c> 是同一个开关。
    /// </summary>
    public static bool Has(string[] args, string flag) =>
        args.Any(argument => string.Equals(
            argument.TrimStart('-', '/'), flag.TrimStart('-'), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Self-check is a separate startup mode, including malformed requests. Validate before migration,
    /// probe dispatch or activation; unknown switches must never fall through to the normal client.
    /// </summary>
    public static bool RequestsSelfCheck(string[] args) => args.Any(argument =>
        argument.TrimStart('-', '/').Split('=')[0].Equals(SelfCheckFlag[2..], StringComparison.OrdinalIgnoreCase)
        || argument.TrimStart('-', '/').Split('=')[0].Equals(SelfCheckDataFlag[2..], StringComparison.OrdinalIgnoreCase));

    public static bool RequestsShellProbe(string[] args) => args.Any(argument =>
        argument.TrimStart('-', '/').Split('=', 2)[0].Equals("probe-shell", StringComparison.OrdinalIgnoreCase));

    /// <summary>Selected probe areas; null means the full shell probe.</summary>
    public static IReadOnlySet<string>? ShellProbeSectionFilter(string[] args)
    {
        var text = Text(args, "--probe-section");
        if (text is null) return null;
        return ShellProbeSectionValues(text)
            .Select(section => section.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);
    }

    public static void ValidateShellProbe(string[] args)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inspect = false;
        var sections = false;
        var chapterPointer = false;
        for (var index = 0; index < args.Length; index++)
        {
            var parts = args[index].TrimStart('-', '/').Split('=', 2);
            var name = parts[0].ToLowerInvariant();
            if (!seen.Add(name)) throw new ArgumentException("Shell 探针参数不能重复");
            switch (name)
            {
                case "probe-shell":
                    if (parts.Length == 2)
                    {
                        if (parts[1] != "inspect") throw new ArgumentException("Shell 探针只接受 inspect 模式");
                        inspect = true;
                    }
                    else if (index + 1 < args.Length && args[index + 1] == "inspect")
                    {
                        inspect = true;
                        index++;
                    }
                    break;
                case "probe-section":
                    sections = true;
                    var sectionText = parts.Length == 2 ? parts[1]
                        : index + 1 < args.Length ? args[++index] : null;
                    if (string.IsNullOrWhiteSpace(sectionText) || sectionText.StartsWith('-') || sectionText.StartsWith('/'))
                        throw new ArgumentException("Shell 探针分区缺少有效的值");
                    chapterPointer = ShellProbeSectionValues(sectionText)
                        .Contains(ShellProbeSections.ChapterPointer, StringComparer.OrdinalIgnoreCase);
                    break;
                case "screen":
                case "theme":
                    var inline = parts.Length == 2;
                    var value = inline ? parts[1]
                        : index + 1 < args.Length ? args[++index] : null;
                    // 负值只能写成等号形式（--screen=-2）；空格形式会把 -2 当成另一个开关。
                    if (string.IsNullOrWhiteSpace(value) || value.StartsWith('/')
                        || value.StartsWith('-') && !(name == "screen" && inline))
                        throw new ArgumentException("Shell 探针参数缺少值");
                    // 1 起是枚举序号；-2 是「按 IsPrimary 认的主屏」，探针门禁的默认值。
                    // -1（别在主屏）留给自检，不进实屏探针：2026-12-02 用户令以后测试都在主屏跑。
                    if (name == "screen" && (!int.TryParse(value, out var screen)
                        || screen != ScreenPlacement.Primary && screen < 1))
                        throw new ArgumentException("屏幕编号必须是 1 起的枚举序号，或 -2 表示主屏");
                    break;
                default:
                    throw new ArgumentException("Shell 探针不能与其他启动模式组合");
            }
        }
        if (!seen.Contains("probe-shell")) throw new ArgumentException("缺少 Shell 探针开关");
        if (inspect && sections) throw new ArgumentException("inspect 与探针分区不能同时使用");
        if (chapterPointer && Text(args, "--screen") != "-2")
            throw new ArgumentException("章节预览指针仅接受显式主屏 --screen=-2");
    }

    private static string[] ShellProbeSectionValues(string text)
    {
        var values = text.Split(',', StringSplitOptions.TrimEntries);
        if (values.Any(string.IsNullOrEmpty))
            throw new ArgumentException("Shell 探针分区不能为空");
        var unknown = values.Where(value => !ShellProbeSections.IsKnown(value)).ToArray();
        if (unknown.Length > 0)
            throw new ArgumentException($"未知的 Shell 探针分区：{string.Join(", ", unknown)}；可用：{ShellProbeSections.Usage}");
        if (values.Contains(ShellProbeSections.ChapterPointer, StringComparer.OrdinalIgnoreCase)
            && values.Any(value => !value.Equals(ShellProbeSections.ChapterPointer, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("章节预览指针必须单独执行");
        if (values.Any(value => value.Equals(ShellProbeSections.SearchPreview, StringComparison.OrdinalIgnoreCase))
            && values.Any(value => !value.Equals(ShellProbeSections.SearchPreview, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("搜索离线试用不能与自动探针分区组合");
        return values;
    }

    public static bool RequestsSubtitleProbe(string[] args) => args.Any(argument =>
        argument.TrimStart('-', '/').Split('=', 2)[0].Equals("probe-subtitles", StringComparison.OrdinalIgnoreCase));

    /// <summary>识别只能播放本地测试素材的独占原生探针。</summary>
    public static bool RequestsStandalonePlaybackProbe(string[] args) => args.Any(argument =>
        argument.TrimStart('-', '/').Split('=', 2)[0].Equals(StandalonePlaybackProbeFlag.TrimStart('-'), StringComparison.OrdinalIgnoreCase)
        || argument.TrimStart('-', '/').Split('=', 2)[0].Equals(StandalonePlaybackProbeNextFlag.TrimStart('-'), StringComparison.OrdinalIgnoreCase));

    /// <summary>解析两段测试素材并拒绝任何普通启动或副作用开关。</summary>
    public static (string FirstFile, string SecondFile) ValidateStandalonePlaybackProbe(string[] args)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < args.Length; index++)
        {
            var parts = args[index].TrimStart('-', '/').Split('=', 2);
            var name = parts[0].ToLowerInvariant();
            if (!seen.Add(name)) throw new ArgumentException("独占播放探针参数不能重复");
            if (name is "probe-standalone-playback" or "probe-standalone-playback-next")
            {
                var value = parts.Length == 2 ? parts[1] : index + 1 < args.Length
                    && !args[index + 1].StartsWith('-') && !args[index + 1].StartsWith('/')
                        ? args[++index] : null;
                if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("独占播放探针缺少本地素材路径");
                files.Add(name, value);
                continue;
            }
            throw new ArgumentException("独占播放探针不能与其他启动模式组合");
        }
        if (!files.TryGetValue("probe-standalone-playback", out var first)
            || !files.TryGetValue("probe-standalone-playback-next", out var second))
            throw new ArgumentException("独占播放探针需要两个本地素材路径");
        return (first, second);
    }

    public static void ValidateSubtitleProbe(string[] args)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < args.Length; index++)
        {
            var parts = args[index].TrimStart('-', '/').Split('=', 2);
            var name = parts[0].ToLowerInvariant();
            if (!seen.Add(name)) throw new ArgumentException("字幕探针参数不能重复");
            if (name == "probe-subtitles")
            {
                var mode = parts.Length == 2 ? parts[1]
                    : index + 1 < args.Length && args[index + 1] == "inspect" ? args[++index] : null;
                if (mode is not null && mode != "inspect") throw new ArgumentException("字幕探针只接受 inspect 模式");
                continue;
            }
            if (name is not ("screen" or "theme")) throw new ArgumentException("字幕探针不能与其他启动模式组合");
            var value = parts.Length == 2 ? parts[1] : index + 1 < args.Length ? args[++index] : null;
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith('-') || value.StartsWith('/'))
                throw new ArgumentException("字幕探针参数缺少值");
            if (name == "screen" && (!int.TryParse(value, out var screen) || screen < 1))
                throw new ArgumentException("屏幕编号必须从 1 开始");
        }
        if (!seen.Contains("probe-subtitles")) throw new ArgumentException("缺少字幕探针开关");
    }

    /// <summary>Returns the optional fresh data directory; throws for every unsupported combination.</summary>
    public static string? ValidateSelfCheck(string[] args)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? data = null;
        for (var index = 0; index < args.Length; index++)
        {
            var parts = args[index].TrimStart('-', '/').Split('=', 2);
            var name = parts[0].ToLowerInvariant();
            if (!seen.Add(name)) throw new ArgumentException("自检参数不能重复");
            if (name is "self-check" or "dump-ui")
            {
                if (parts.Length != 1) throw new ArgumentException("自检布尔开关不接受值");
                continue;
            }
            if (name is not ("self-check-data" or "screen" or "theme"))
                throw new ArgumentException("自检只允许 self-check、self-check-data、dump-ui、screen、theme");
            var value = parts.Length == 2 ? parts[1]
                : index + 1 < args.Length ? args[++index] : null;
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith('-') || value.StartsWith('/'))
                throw new ArgumentException("自检参数缺少有效的值");
            if (name == "screen" && (!int.TryParse(value, out var screen) || screen < 1))
                throw new ArgumentException("自检 screen 必须是从 1 开始的屏幕编号");
            if (name == "self-check-data") data = value;
        }
        if (!seen.Contains("self-check")) throw new ArgumentException("self-check-data 只能和 self-check 一起使用");
        return data;
    }

    /// <summary>
    /// 这个开关给的值，两种写法都认 —— <c>--theme misty</c> 或者 <c>--theme=misty</c>；开关没出现、或者后面
    /// 什么都没跟，就是 null。另起一个词但那个词自己也像开关的，不算值：<c>--theme --dump-ui</c> 读成「主题
    /// 开关没给值」，而不是一套叫 <c>--dump-ui</c> 的主题。
    /// </summary>
    public static string? Text(string[] args, string flag)
    {
        var name = flag.TrimStart('-');

        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index].TrimStart('-', '/');

            if (argument.StartsWith($"{name}=", StringComparison.OrdinalIgnoreCase))
                return Whole(argument[(name.Length + 1)..]);

            if (!string.Equals(argument, name, StringComparison.OrdinalIgnoreCase)) continue;

            if (index + 1 >= args.Length) return null;

            var next = args[index + 1];
            return next.StartsWith('-') || next.StartsWith('/') ? null : Whole(next);
        }

        return null;

        static string? Whole(string value) => value.Length == 0 ? null : value;
    }

    /// <summary>
    /// 这个开关给的数，两种写法都认 —— <c>--screen 2</c> 或者 <c>--screen=2</c>；开关没出现、或者后面跟的
    /// 不是个数，就是 null。不是数和没给这两件事在这里合成一件：两种情形下要的都是「照默认来」。
    /// </summary>
    public static int? Number(string[] args, string flag) =>
        int.TryParse(Text(args, flag), out var value) ? value : null;
}
