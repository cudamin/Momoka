namespace Momoka.Playback;

/// <summary>
/// 右键画面菜单「读数回来了，这一版要不要重建」的判据。
/// <para>
/// <b>为什么需要它。</b>菜单里的行由 <see cref="Mpv.PlayerMenuCatalog"/> 按 mpv 读回来的值筛：带
/// <c>${property}</c> 的行，读不到那个属性就不画。读数要一次 IPC 往返，而 <c>MenuFlyout</c> 的
/// <c>Opening</c> 里不能等 —— 于是刚进播放页（或者刚换完片）的第一次右键，建出来的那一版是「一条读数都
/// 没有」的：字幕栏只剩两行宿主入口（查看当前字幕内容、搜索与下载字幕），延迟、字号、兼容性全都不在。
/// 读数回来之后本来会重建，可原判据是「子菜单已经展开就不重建」（怕拆掉用户刚打开的那一层），于是这一版
/// 一直挂到菜单关掉为止 —— 2026-12-12 用户报「字幕栏偶发功能显示不全」「刚才还没有这些选项的，现有了」
/// 就是这个：第一次缺、第二次不缺。
/// </para>
/// <para>
/// 所以判据分两档：行集没变就不用重建；行集变了但用户已经钻进子菜单，也照旧不拆 —— <b>除非</b>这一版本来
/// 就是没读数建的。那种版本本来就是残的，拆掉重建无论如何都更好，且只可能发生一次（重建之后读数就在缓存
/// 里，下一版不再算「冷」）。
/// </para>
/// </summary>
public static class PlayerMenuRefresh
{
    /// <summary>
    /// 读数回来之后要不要重建菜单：行集变了才重建；行集变了但子菜单开着时，只有「这一版是冷建的」才重建。
    /// </summary>
    /// <param name="sameRows">这一版与按新读数算出来的行集是否一致。</param>
    /// <param name="submenuExpanded">此刻是否有子菜单开着（拆主菜单会把它一起收掉）。</param>
    /// <param name="builtWithoutReadings">这一版是不是在一条读数都没有的状态下建的。</param>
    public static bool ShouldRebuild(bool sameRows, bool submenuExpanded, bool builtWithoutReadings) =>
        !sameRows && (!submenuExpanded || builtWithoutReadings);
}
