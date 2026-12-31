using Momoka.Configuration;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Views;

/// <summary>搜索框与五个来源的显示文字。缩短显示名不改变来源、辅助功能名称或输入值。</summary>
internal static class SearchHeaderText
{
    public static string Placeholder(int source, bool extended, double inputWidth) => UiText.Translate(source switch
    {
        1 => inputWidth < 520 ? "搜索可订阅的影视" : "输入关键词，按回车搜索可订阅的影视",
        2 => inputWidth < 520 ? "搜索资源" : "输入资源关键词，按回车搜索",
        3 => inputWidth < 520 ? "输入片名" : "输入片名，按回车查找影片，再点一部查看字幕",
        4 => inputWidth < 520 ? "搜索番剧" : "输入番剧名称，按回车搜索 AniBT",
        _ => inputWidth < 520 ? "搜索媒体库" : extended
            ? "搜索影片、节目、人物、合集和播放列表" : "搜索媒体库中的影片、节目和单集"
    });

    public static string Label(int source, double formWidth)
    {
        // 英文完整名称超过 600 DIP 来源条的单格宽度，由读屏保留全名。
        var compact = formWidth < 520 || UiText.Language == UiLanguages.English;
        return UiText.Translate(source switch
        {
            1 => compact ? "MP 订阅" : "MoviePilot 订阅",
            2 => compact ? "MP 资源" : "MoviePilot 资源",
            3 => compact ? "MP 字幕" : "MoviePilot 字幕",
            4 => "AniBT",
            _ => "媒体库"
        });
    }
}
