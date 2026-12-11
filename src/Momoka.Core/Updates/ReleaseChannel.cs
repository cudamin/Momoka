namespace Momoka.Updates;

/// <summary>
/// 发布页上一版所属的渠道。启动时只提示已确认的 <see cref="Stable"/>。
/// </summary>
public enum ReleaseChannel
{
    /// <summary>GitHub 的正式版指针指向的无后缀版本。</summary>
    Stable,

    /// <summary>带后缀的版本，或高于最新正式版的候选。</summary>
    Prerelease,

    /// <summary>尚不能确认渠道的无后缀候选。</summary>
    Unconfirmed
}
