using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MenuDocumentationTests
{
    internal static void Register()
    {
        Test("菜单文档：Emby 现行规则记录单行观看、管理组删除和容器边界", () =>
        {
            var current = Current("Emby封面菜单.md", "### 9.2", "### 9.3");
            Require(current, "Played", "断点不增加第二行", "删除回到元数据管理组", "当前继续观看容器",
                "最新、搜索、收藏、普通库或详情", "追加到队尾", "下一项播放");
            Assert.DoesNotContain("删除单独放在末尾", current);
        });
        Test("菜单文档：Jellyfin 现行规则记录独立状态按钮与明确条目授权", () =>
        {
            var current = Current("Jellyfin封面菜单.md", "## 9.");
            Require(current, "v12.2", "v12.4", "56581F99740CD9F8D09B7DB783CE3EB21797906241E273697F5CD7255785A279",
                "更多菜单没有观看和收藏行", "独立悬浮按钮", "CanDownload=true", "CanDelete=true",
                "追加到队尾", "下一项播放", "详情主项", "随机播放", "播放列表视图入口已存在",
                "复制串流", "未连接真实 Jellyfin");
        });
        Test("菜单文档：飞牛区分当前适配基线与已有网页菜单证据", () =>
        {
            var current = Current("飞牛影视-更多菜单对照.md", "## 九、");
            Require(current, "Web 0.9.9", "0.8.46", "Web 0.9.8", "Dq", "Eq", "Gq", "Bhe",
                "普通卡更多菜单没有观看和收藏行", "移出、继续播放、重新播放、管理员删除",
                "当前继续观看容器", "不能触发进度归零", "缺少", "逐页菜单", "未连接真实飞牛");
        });
        Test("菜单文档：Plex 观看方向、详情过滤和未接续播移出有明确边界", () =>
        {
            var doc = Read("Plex支持.md");
            Require(doc, "4.163.0 / 8246fd2", "观看方向独立判断", "正进度", "不依赖总时长",
                "部分看完的剧／季", "详情主项不重复观看标记", "继续观看的移出动作尚未接入",
                "没有对任何真实 Plex 服务器做过核对");
        });
        Test("菜单文档：能力矩阵分别记录四端状态、跨页资格和保留入口", () =>
        {
            var doc = Read("后端能力矩阵.md");
            var row = doc.Split('\n').Single(line => line.StartsWith("| 影视更多菜单 |", StringComparison.Ordinal));
            Require(row, "单行观看", "普通菜单无观看及收藏", "允许双行观看");
            Assert.DoesNotContain("删除单独收尾", row);
            Require(doc, "继续观看资格来自当前容器", "详情主项另行过滤", "客户端从头开始",
                "MoviePilot／AniBT", "安全确认", "播放器自动下一集", "匿名夹具", "逐页验收");
            Require(doc, "观看状态", "空菜单隐藏", "退出多选后重新核对入口", "释放已离开视图的状态订阅");
        });
    }

    private static void Require(string text, params string[] terms)
    {
        foreach (var term in terms) Assert.Contains(term, text);
    }

    private static string Current(string name, string start, string? end = null)
    {
        var doc = Read(name);
        var first = doc.IndexOf(start, StringComparison.Ordinal);
        Assert.True(first >= 0, $"缺少现行规则段 {name} {start}");
        var last = end is null ? doc.Length : doc.IndexOf(end, first, StringComparison.Ordinal);
        Assert.True(last > first, $"现行规则段结束位置错误 {name}");
        return doc[first..last];
    }

    private static string Read(string name)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                return File.ReadAllText(Path.Combine(directory.FullName, "docs", name));
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }
}
