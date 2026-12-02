namespace Momoka.Updates;

/// <summary>
/// 版本号怎么读、怎么比大小、怎么挑一版 —— 「启动时自动检查新版本」这件事的全部判据，也就是全部会悄悄错掉的地方。
/// <para>
/// 几条都错得起，而几条都不会在屏上报错。tag 认错了（发布页上的 tag 一律带一个 <c>v</c>，本地手上这一版不带），
/// 比出来的结果就是「没有新版本」，用户从此再也看不到更新，而界面上一切正常；比错了（<c>0.1.6</c> 与
/// <c>0.1.6.0</c> 在 <see cref="Version"/> 眼里是两个不同的版本，缺省的段是 -1 而不是 0），同一版会被当成新版本
/// 反复提示，用户按提示去下一遍，下回来的还是手上这一份；类型判反了，一版没做完的构建会在开机那一刻弹到用户脸上，
/// 或者反过来，正式版明明发了却永远不提示。所以这三件事住在 Core、由单测钉着，不在界面那一层现算。
/// </para>
/// </summary>
public static class UpdateVersion
{
    /// <summary>
    /// 从发布页的 tag 读出版本号与版本类型，认不出来返回 false。
    /// <para>
    /// <b>带后缀就是预发布。</b>发布页上可能有 <c>nightly</c>、<c>v0.1.6-beta.2</c>、<c>v0.2.0-rc1</c> 这类 tag：
    /// 前者根本不是版本号（跳过），后者是版本号但没转正 —— 分隔符（<c>-</c> 或 <c>+</c>）之后的东西一律不算正式版，
    /// 版本本体照读，好让设置页说得出「发现了 0.1.6 的预发布」。只有光秃秃的 <c>v0.1.6</c> 才可能是正式版，是真是假
    /// 还要和 GitHub 的正式版指针对一遍，见 <see cref="ApplyOfficial"/>。
    /// </para>
    /// </summary>
    public static bool TryReadTag(string? tag, out Version version, out ReleaseChannel channel)
    {
        version = new Version(0, 0);
        channel = ReleaseChannel.Stable;

        var text = tag?.Trim();
        if (string.IsNullOrEmpty(text)) return false;

        if (text[0] is 'v' or 'V') text = text[1..].Trim();

        // 先切后缀再看本体：`0.1.6-beta` 整体交给 Version.TryParse 是读不出来的。
        var cut = text.IndexOfAny(['-', '+']);
        var suffixed = cut >= 0;
        if (suffixed)
        {
            // `v0.1.6-` 只有分隔符、没有后缀：既不能说它是正式版，也没有类型可说，跳过。
            if (text[(cut + 1)..].Trim().Length == 0) return false;
            text = text[..cut].Trim();
        }

        // 至少要「主.次」两段：单独一个 `1` 也会被 Version.TryParse 收下（变成 1.0），那是另一个东西。
        if (!text.Contains('.') || !Version.TryParse(text, out var parsed)) return false;

        version = Normalize(parsed);
        channel = suffixed ? ReleaseChannel.Prerelease : ReleaseChannel.Stable;
        return true;
    }

    /// <summary>
    /// 补齐到四段。<see cref="Version"/> 缺省的那两段是 -1 而不是 0，于是 <c>0.1.6</c> 与 <c>0.1.6.0</c> 比出来
    /// 并不相等 —— 不补齐的话，同一版会被当成新版本反复提示，而且只在其中一边写成四段时才发作。
    /// </summary>
    public static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

    /// <summary>比大小，正数表示 <paramref name="left"/> 更新。</summary>
    public static int Compare(Version left, Version right) => Normalize(left).CompareTo(Normalize(right));

    /// <summary>
    /// 这份发布清单里比 <paramref name="current"/> 新的一版，没有就是 null。
    /// <para>
    /// <b>正式版优先。</b>只要有一版比手上新的正式版，就答它，哪怕同一份清单里还有一版号更大的预发布 ——
    /// 0.3.6 上的人该被提醒去下 0.3.7 正式版，而不是去下 0.4.0 的测试版。没有更新的正式版时才退到最高的那一版
    /// 预发布，此时 <see cref="AppRelease.IsStable"/> 是 false，自动提示那一路据此闭嘴（见 <c>ShellPage</c>）。
    /// </para>
    /// </summary>
    public static AppRelease? NewestNewer(IEnumerable<AppRelease> releases, Version current)
    {
        AppRelease? stable = null;
        AppRelease? prerelease = null;

        foreach (var release in releases)
        {
            if (Compare(release.Version, current) <= 0) continue;
            if (release.IsStable) stable = Higher(stable, release);
            else prerelease = Higher(prerelease, release);
        }

        return stable ?? prerelease;

        static AppRelease Higher(AppRelease? held, AppRelease candidate) =>
            held is null || Compare(candidate.Version, held.Version) > 0 ? candidate : held;
    }

    /// <summary>
    /// 把 GitHub 的「最新正式版」指针接到清单上：比它还高的版本一律按预发布算。
    /// <para>
    /// <b>为什么需要这一条。</b>本项目的发行习惯是 tag 一律不带上缀（<c>v0.3.5</c>），正式与否靠发布页那个
    /// pre-release 勾——从 v0.1.9 到 v0.3.5 的每一版都是这么发的。只看 tag 的话，一版勾着 pre-release 的
    /// <c>v0.3.7</c> 会被当成正式版，开机就弹到用户脸上。GitHub 的 <c>/releases/latest</c> 只指向最新的正式版，
    /// 于是「比它高」就等于「还没转正」，不必让发版的人多记一条规矩。
    /// </para>
    /// <para>
    /// 只管「更高」那一边：比指针低的一律照 tag 判断（历史条目里混着的旧预发布，只要有更新的正式版在，就轮不到它
    /// 被选中，见 <see cref="NewestNewer"/>）。tag 自带后缀的条目保持预发布 —— 带后缀的 tag 无论如何都不算正式版。
    /// 指针这一趟没拿到（没有正式版、网络断了）时传 null，退化成只看 tag。
    /// </para>
    /// </summary>
    public static IReadOnlyList<AppRelease> ApplyOfficial(IReadOnlyList<AppRelease> releases, Version? official)
    {
        if (official is null) return releases;

        var result = new AppRelease[releases.Count];
        for (var index = 0; index < releases.Count; index++)
        {
            var release = releases[index];
            result[index] = release.IsStable && Compare(release.Version, official) > 0
                ? release with { Channel = ReleaseChannel.Prerelease }
                : release;
        }

        return result;
    }
}
