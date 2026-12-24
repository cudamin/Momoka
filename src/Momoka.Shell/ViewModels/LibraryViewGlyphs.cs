using Momoka.Emby;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// 七种视图形状的 Segoe Fluent 字形码位。独立于 <see cref="LibraryViewModel"/> 类型族（热点类型行数预算），
/// 只做视图枚举到码位的映射。
/// </summary>
internal static class LibraryViewGlyphs
{
    public static int Of(LibraryView view) => view switch
    {
        LibraryView.Thumb or LibraryView.ThumbCard => 0xE8A9,   // 网格（宽格）
        LibraryView.List => 0xE8FD,    // 列表
        LibraryView.Table => 0xE8FD,   // 表格
        LibraryView.Banner => 0xE7C4,  // 横幅
        LibraryView.Disc => 0xE958,    // 光盘
        LibraryView.Logo => 0xE8D2,    // 徽标
        _ => 0xE80A                    // 平铺（海报 / 海报卡片）
    };
}
