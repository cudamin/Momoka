namespace Momoka.Updates;

/// <summary>
/// 「发现新版本」这件事的几句措辞。放在 Core 而不是两个调用方各写一遍：启动时那一趟和设置页里手动按的那一下
/// 说的是同一件事，两处各写一份迟早一处改了另一处没跟上 —— 而两句话不一致时，屏上看起来都挺对。
/// <para>
/// 设置页按渠道显示正式版、预发布或发布类型待确认。
/// </para>
/// </summary>
public static class UpdateNotice
{
    /// <summary>横幅中直达对应版本发布页的链接。</summary>
    public const string OpenLabel = "打开下载页";

    /// <summary>设置页那一行「检查新版本」的标签，自检按它找这一行。</summary>
    public const string RowLabel = "检查新版本";

    /// <summary>「启动时自动检查新版本」那一格开关的标签，自检按它找这一格。</summary>
    public const string ToggleLabel = "启动时自动检查新版本";

    /// <summary>检查进行中，那一行读数。</summary>
    public const string Checking = "正在检查…";

    /// <summary>检查失败，那一行读数（具体原因由页面那条提示条说）。</summary>
    public const string Failed = "检查失败";

    /// <summary>横幅写清新版、当前版本和关闭自动提示的入口，链接由界面提供。</summary>
    public const string BannerFormat = "Momoka {0} 已发布，当前版本为 {1}。\n"
        + "可在「设置 → 关于」中关闭「" + ToggleLabel + "」。";

    public const string PrereleaseBannerFormat =
        "Momoka {0} 是预发布版本，当前版本为 {1}。仅供测试，启动时不会提示。";

    public const string UnconfirmedBannerFormat =
        "发现 Momoka {0}，当前版本为 {1}。暂未确认是正式版还是预发布版。";

    /// <summary>设置页那一行读数：有正式版。</summary>
    public const string FoundFormat = "发现新版本 {0}";

    /// <summary>设置页那一行读数：只有预发布。</summary>
    public const string PrereleaseFoundFormat = "发现预发布版本 {0}";

    public const string UnconfirmedFoundFormat = "发现版本 {0}，发布类型待确认";

    public static string BannerFormatOf(AppRelease release) => release.Channel switch
    {
        ReleaseChannel.Stable => BannerFormat,
        ReleaseChannel.Prerelease => PrereleaseBannerFormat,
        _ => UnconfirmedBannerFormat
    };

    public static string FoundFormatOf(AppRelease release) => release.Channel switch
    {
        ReleaseChannel.Stable => FoundFormat,
        ReleaseChannel.Prerelease => PrereleaseFoundFormat,
        _ => UnconfirmedFoundFormat
    };

    /// <summary>设置页那一行读数：已是最新。</summary>
    public static string UpToDate(Version current) => $"已是最新版本（{current.ToString(3)}）";
}
