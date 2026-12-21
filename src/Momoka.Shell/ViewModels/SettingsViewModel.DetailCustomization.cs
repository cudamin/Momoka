using Momoka.Configuration;
using Momoka.Emby;

namespace Momoka.Shell.ViewModels;

public sealed partial class SettingsViewModel
{
    public List<SettingHomeLayoutRow> DetailCards { get; } = [];

    private SettingSection DetailAppearanceCard()
    {
        var ui = Settings.Ui;
        // 2026-12-21 用户令「移除沉浸模式和相关代码」：显示模式选择与只属于沉浸模式的按钮底色、背景亚克力
        // 参数行一并退役，商店模式成为唯一版式；「右上角显示」原样保留。
        // 2026-11-17 用户令「商店模式新增去掉背景图、渐变，右上角改为显示艺术图的功能。做个选择框，选择
        // 背景图/预告 或者 艺术图」：选艺术图时预告片卡里的「详情页自动播放」跟着收起
        // （RefreshTrailerApplicability）。
        var rows = new List<SettingRow>
        {
            Choice("右上角显示", new[] { ("背景图/预告", false), ("艺术图", true) },
                () => ui.StoreCornerArt, value => ui.StoreCornerArt = value,
                "宽版式的媒体详情页右上角：有背景图或缩略图时按此选择背景图/预告或艺术图；没有背景图来源时自动回退到艺术图，"
                    + "不改变设置。背景图/预告档有预告片时自动播放；窄窗口没有这一角。",
                after: () =>
                {
                    ShellPrefs.ApplyAppearance(ui);
                    RefreshTrailerApplicability();
                })
        };
        return new SettingSection("界面", "详情页外观",
            "调整媒体库详情页右上角的显示内容。", rows);
    }

    /// <summary>
    /// 详情页正文「显示什么」的那张卡 —— 「在设置中新增功能，隐藏没有封面的演职人员」（用户令 2026-11-09）。
    /// <para>
    /// 颜色和材质在「详情页外观」那张卡上，这里只管内容。演职人员那一排跟着这一项走的是三种服务器共用的
    /// <c>DetailPage</c>；MoviePilot 的影视详情页是另一套页面（那一排叫「演职员」，人名来自 TMDB），不在这条
    /// 开关名下。
    /// </para>
    /// </summary>
    private SettingSection DetailContentCard()
    {
        var ui = Settings.Ui;
        return new SettingSection("界面", "详情页内容", "控制详情页正文区块的显示方式；修改立即生效。",
        [
            Toggle("隐藏没有封面的演职人员",
                "演职人员那一排只列有头像的人；没有头像的人收起，一个都没有时这一块整块收起。关掉后照旧全部列出。"
                    + "改完立即生效，不用重开详情页。",
                () => ui.HideCastWithoutPortrait,
                value => ui.HideCastWithoutPortrait = value,
                after: () => ShellPrefs.ApplyDetailCast(ui))
        ]);
    }

    private IReadOnlyList<SettingSection> DetailLayoutCards()
    {
        var ui = Settings.Ui;
        DetailCards.Clear();
        return
        [
            Card("剧页面卡片", EmbyItemType.Series, value => ui.SeriesCards = value),
            Card("单集页面卡片", EmbyItemType.Episode, value => ui.EpisodeCards = value),
            Card("电影页面卡片", EmbyItemType.Movie, value => ui.MovieCards = value)
        ];

        SettingSection Card(string title, string type, Action<List<DetailCardSetting>> write)
        {
            SettingHomeLayoutRow? row = null;
            row = new SettingHomeLayoutRow("卡片排序与显示", "拖拽调整顺序，取消勾选隐藏；没有内容的卡片自动收起。",
                DetailLayout.For(ui, type).Select(card => new HomeRowChoice(card.Key, DetailLayout.Title(card.Key), card.Visible)),
                choices =>
                {
                    if (row is null || !DetailCards.Contains(row)) return;
                    write(DetailLayout.Plan(type, choices.Select(choice =>
                        new DetailCardSetting { Key = choice.Key, Visible = choice.Visible })).ToList());
                    Save();
                    ShellPrefs.ApplyDetailLayout(ui);
                }, enableSpring: true);
            DetailCards.Add(row);
            return new SettingSection("界面", title, "顺序与隐藏状态分别保存，修改后立即生效。", [row]);
        }
    }
}
