using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// 订阅详情「剧集组」那一节里的一张选项卡：一组的分季分集方案。
/// <para>
/// 与 <see cref="MoviePilotSubscriptionEpisodeRow"/> 同一路数 —— 只读快照 + 一条命令，命令的可用性由外层
/// （能不能管理、是不是当前项）决定，<c>Refresh</c> 由视图模型在忙碌状态变化时统一叫一遍。
/// </para>
/// </summary>
public sealed partial class MoviePilotEpisodeGroupRow(
    MoviePilotEpisodeGroup group, bool current, Func<bool> canSwitch, Func<MoviePilotEpisodeGroupRow, Task> switchGroup)
    : ObservableObject
{
    public MoviePilotEpisodeGroup Group { get; } = group;
    internal bool ForPicker { get; init; }
    public string Label => !ForPicker && Group.IsDefault && Group.Label == "默认" ? UiText.Translate("默认") : Group.Label;
    // 详情卡片每排三列，计数用紧凑格式。名称和分组编号始终来自原始选项。
    public string Summary => (Group.SeasonCount, Group.EpisodeCount) switch
    {
        ( <= 0, <= 0) => "",
        ( <= 0, 1) => UiText.Translate("1 集"),
        ( <= 0, var episodes) => UiText.Format("{0} 集", episodes),
        (1, <= 0) => UiText.Translate("1 季"),
        (var seasons, <= 0) => UiText.Format("{0} 季", seasons),
        (1, 1) => UiText.Translate("1 季 · 1 集"),
        (1, var episodes) => UiText.Format("1 季 · {0} 集", episodes),
        (var seasons, 1) => UiText.Format("{0} 季 · 1 集", seasons),
        (var seasons, var episodes) => UiText.Format("{0} 季 · {1} 集", seasons, episodes)
    };
    public string PickerSummary => Group.IsDefault ? $"{Group.SeasonCount} 季" : Group.Summary;
    public string PickerGlyph => Group.IsDefault ? "\uE81E" : "\uE8B7";

    /// <summary>服务器没给季数/集数时那一行不出现，卡片只剩名字 —— 不写「0 季 · 0 集」充数。</summary>
    public Visibility SummaryVisibility => Summary.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// 订阅现在用的就是这一组：卡片压一圈强调色、前面挂一颗对勾，键也按不动（点了等于没改，不该再走一趟写请求）。
    /// </summary>
    public bool IsCurrent { get; } = current;
    public Visibility CurrentVisibility => IsCurrent ? Visibility.Visible : Visibility.Collapsed;

    public bool CanSwitch => !IsCurrent && canSwitch();
    public string SwitchName => ForPicker ? (IsCurrent ? "当前剧集组 · " : "切换到剧集组 · ") + Label
        : UiText.Format(IsCurrent ? "当前剧集组 · {0}" : "切换到剧集组 · {0}", Label);
    public string SwitchHelp => UiText.Translate(IsCurrent ? "正在浏览这一组"
        : "查看这一剧集组的季和集；提交订阅时使用所选剧集组");

    internal void Refresh()
    {
        OnPropertyChanged(nameof(CanSwitch));
        SwitchCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanSwitch))]
    private Task SwitchAsync() => switchGroup(this);
}
