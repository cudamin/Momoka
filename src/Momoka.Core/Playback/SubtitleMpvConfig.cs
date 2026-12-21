using Momoka.Configuration;

namespace Momoka.Playback;

/// <summary>
/// 由当前字幕设置推导出的一套 mpv 字幕识别配置：语言匹配顺序（<c>slang</c>）、操作系统语言自动匹配开关
/// （<c>subs-match-os-language</c>）、同语音轨自动配字幕开关（<c>subs-with-matching-audio</c>）与没有匹配
/// 语言时的回退策略（<c>subs-fallback</c> / <c>subs-fallback-forced</c>）。
/// <para>
/// 客户端能按语言字段和标题规则明确选出一条轨道时照旧显式指定；分不开、或本地文件这类没有元数据的场景才把
/// 决定交给 mpv（容器里的 <c>zh-Hans</c>／<c>zh-Hant</c> 与 default/forced 标记只有它看得见）。交给它的时候
/// 不能只丢一个 <c>slang</c> 然后让其余设置停在 mpv 出厂值：出厂值会悄悄把系统语言混进来，或在没有匹配语言时
/// 回退到默认轨甚至异语强制轨。这份配置把用户的语言优先级、字幕显示模式与「没有匹配语言时使用默认字幕」开关
/// 一起翻译成 mpv 自己的选项，内置 libmpv、外部 mpv.exe、本地文件规划与同窗换片消费同一份结果。
/// </para>
/// <para>
/// 已知 mpv 能力边界：
/// <list type="bullet">
/// <item>语言码展开沿用 <see cref="TrackLanguagePriority.FromTokens"/>：按用户勾选的顺序逐项展开候选码，未知名称
/// 原样透传，「其他语言」本身不产生语言码而只影响回退策略。mpv 只有单层 <c>slang</c> 与全局
/// <c>subs-fallback</c>，表达不了「先任意语言再某个具体语言」这种排序——把「其他语言」排在具体语言之前时，
/// 客户端选轨按列表顺序截断（任意轨先命中），mpv 侧仍按具体语言码优先匹配、无匹配时再接受任意剩余轨道。</item>
/// <item>BCP-47 简繁子标签：容器里同时有 <c>zh-Hans</c> 与 <c>zh-Hant</c> 时 mpv 能精确区分；但仅存在一条
/// <c>zh-Hant</c> 时，<c>slang=zh-Hans</c> 仍会按主语言子标签 <c>zh</c> 前缀命中（异语如 <c>eng</c> 才会被
/// <c>subs-fallback=no</c> 拒绝）。</item>
/// <item>仅强制模式：<c>subs-fallback-forced=always</c> 仅在同语同时存在普通轨与强制轨时优先强制轨，无法阻止
/// mpv 选中仅有普通轨且匹配 <c>slang</c> 的字幕；因此缺元数据的服务器流与无元数据的本地文件仍由规划层保守关闭
/// （<c>--sid=no</c>）。</item>
/// </list>
/// </para>
/// </summary>
public sealed record SubtitleMpvConfig
{
    /// <summary>mpv 语言匹配列表（逗号分隔的语言码）；语言优先级为空或只含「其他语言」时为 null。</summary>
    public const string SlangOption = "slang";

    /// <summary>是否让 mpv 把操作系统区域语言追加进字幕语言匹配。</summary>
    public const string MatchOsLanguageOption = "subs-match-os-language";

    /// <summary>音轨语言与字幕语言一致时是否仍自动选择字幕：<c>yes</c>、<c>forced</c> 或 <c>no</c>。</summary>
    public const string WithMatchingAudioOption = "subs-with-matching-audio";

    /// <summary>没有匹配语言时的回退策略：<c>no</c>、<c>default</c> 或 <c>yes</c>。</summary>
    public const string FallbackOption = "subs-fallback";

    /// <summary>回退时是否接受非匹配语言的强制字幕轨：<c>no</c>、<c>yes</c> 或 <c>always</c>。</summary>
    public const string FallbackForcedOption = "subs-fallback-forced";

    /// <summary>中文显示的目标：空语言列表对应「默认字幕」，仅「其他语言」或它排首位对应「任意语言」。</summary>
    public const string DefaultTarget = "默认字幕";

    /// <summary>「其他语言」作为目标的显示文字，不写成「其他语言」避免与「自动 · 其他语言」歧义。</summary>
    public const string AnyTarget = "任意语言";

    private const string Yes = "yes";
    private const string No = "no";

    /// <summary>交给 mpv 时按用户排序展开的语言码列表；null 表示没有可下发的语言码。</summary>
    public string? LanguageList { get; init; }

    /// <summary>
    /// 始终显式关闭操作系统语言自动匹配。用户已配置语言时它会在 <c>slang</c> 之外隐式追加操作系统区域语言
    /// （Windows 中文系统下只选日语/繁体也受干扰）；语言列表为空时它更会顶替「跟随文件默认字幕」。
    /// </summary>
    public string MatchOsLanguage { get; init; } = No;

    /// <summary>
    /// 「音轨为外语时显示字幕」模式下关闭同语自动字幕（<c>no</c>），其余模式保持 <c>yes</c>，避免本地文件等
    /// 无元数据场景下中文音轨仍被 mpv 自动挂上中文字幕。
    /// </summary>
    public string WithMatchingAudio { get; init; } = Yes;

    /// <summary>没有匹配语言时的回退策略；取值见 mpv <c>subs-fallback</c>。</summary>
    public string Fallback { get; init; } = "default";

    /// <summary>回退时强制字幕的态度；取值见 mpv <c>subs-fallback-forced</c>。</summary>
    public string FallbackForced { get; init; } = Yes;

    /// <summary>字幕显示模式为「只显示强制字幕」时，仅考虑强制轨。</summary>
    public bool ForcedOnly { get; init; }

    /// <summary>交给 mpv 时界面与日志上说的目标语言/策略：具体语言名、默认字幕或任意语言。</summary>
    public string TargetLabel { get; init; } = DefaultTarget;

    /// <summary>所有不属于启动签名、换片时按新票重写或拨回 mpv 出厂默认的选项名。</summary>
    public static IReadOnlyList<string> OptionNames { get; } =
        [MatchOsLanguageOption, WithMatchingAudioOption, FallbackOption, FallbackForcedOption];

    /// <summary>下发给两条播放管线的普通选项（不含单独走 <c>--slang</c> 的语言列表）。</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Options =>
    [
        new(MatchOsLanguageOption, MatchOsLanguage),
        new(WithMatchingAudioOption, WithMatchingAudio),
        new(FallbackOption, Fallback),
        new(FallbackForcedOption, FallbackForced),
    ];

    /// <summary>按当前字幕设置推导识别配置。</summary>
    public static SubtitleMpvConfig From(PlaybackSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var languages = TrackLanguagePriority.CleanList(settings.SubtitleLanguages);
        var forcedOnly = settings.SubtitleMode == SubtitleMode.ForcedOnly;
        var includesAny = languages.Contains(TrackLanguagePriority.Any, StringComparer.Ordinal);

        string fallback;
        string fallbackForced;
        if (forcedOnly)
        {
            // 只显示强制字幕：关闭普通字幕回退并把强制回退设为 always（同语同时有普通轨与强制轨时优先强制轨）。
            // 但 mpv 不会因此拒绝「仅有普通轨且匹配 slang」的字幕，缺元数据的服务器流与无元数据本地文件仍由
            // 规划层保守关闭（--sid=no）。
            fallback = No;
            fallbackForced = "always";
        }
        else if (languages.Count == 0)
        {
            // 未指定语言＝跟随文件默认字幕，不受「没有匹配语言时使用默认字幕」开关关闭影响。
            fallback = "default";
            fallbackForced = Yes;
        }
        else if (includesAny)
        {
            // 「其他语言」：所选语言都不匹配时接受任意语言的剩余轨道（客户端按排序已在前面截断）。
            fallback = Yes;
            fallbackForced = Yes;
        }
        else if (settings.SubtitleFallbackToDefault)
        {
            // 只肯回退到文件标记为默认的轨道；出厂偏好下强制轨也只在回退范围内被考虑。
            fallback = "default";
            fallbackForced = Yes;
        }
        else
        {
            // 不允许任何非匹配语言回退；mpv 出厂 subs-fallback-forced=yes 仍会在 slang 不匹配时挑异语强制轨，
            // 这里必须一并关掉，否则关掉回退开关也挡不住别的语言。
            fallback = No;
            fallbackForced = No;
        }

        return new SubtitleMpvConfig
        {
            LanguageList = TrackLanguagePriority.FromTokens(languages),
            MatchOsLanguage = No,
            WithMatchingAudio = settings.SubtitleMode == SubtitleMode.ForeignAudioOnly ? No : Yes,
            Fallback = fallback,
            FallbackForced = fallbackForced,
            ForcedOnly = forcedOnly,
            TargetLabel = TargetLabelFromCleaned(languages),
        };
    }

    /// <summary>语言列表在界面与日志上的目标文字（会对原始输入先做去重、去空白与旧值规范化）。</summary>
    public static string TargetLabelFor(IReadOnlyList<string> languages)
    {
        ArgumentNullException.ThrowIfNull(languages);
        return TargetLabelFromCleaned(TrackLanguagePriority.CleanList(languages));
    }

    private static string TargetLabelFromCleaned(IReadOnlyList<string> languages)
    {
        if (languages.Count == 0) return DefaultTarget;
        var first = languages[0];
        return first == TrackLanguagePriority.Any ? AnyTarget : TrackLanguagePriority.Describe(first);
    }

    /// <summary>起播日志用的摘要：目标语言与兜底策略，方便起播后回看 mpv 收到了什么。</summary>
    public string Summary =>
        $"目标 {TargetLabel}，{SlangOption}={LanguageList ?? "空"}，{MatchOsLanguageOption}={MatchOsLanguage}，" +
        $"{WithMatchingAudioOption}={WithMatchingAudio}，{FallbackOption}={Fallback}，{FallbackForcedOption}={FallbackForced}";
}
