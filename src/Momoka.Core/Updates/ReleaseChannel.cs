namespace Momoka.Updates;

/// <summary>
/// 发布页上一版属于哪一类。启动时那一趟只对 <see cref="Stable"/> 弹提示，预发布只在设置页手动按的时候说一句。
/// <para>
/// 两类的来源是两条独立判据（见 <see cref="UpdateVersion.TryReadTag"/> 与 <see cref="UpdateVersion.ApplyOfficial"/>），
/// 任一条说是预发布就按预发布算：把一版没做完的构建推给用户，比少提示一次贵得多。
/// </para>
/// </summary>
public enum ReleaseChannel
{
    /// <summary>正式稳定版：tag 不带后缀，且不高于 GitHub 指向的最新正式版。</summary>
    Stable,

    /// <summary>预发布（测试版）：tag 带 <c>-beta</c> 一类后缀，或 GitHub 上还没有把它转正。</summary>
    Prerelease
}
