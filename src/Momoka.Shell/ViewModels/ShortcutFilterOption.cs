using CommunityToolkit.Mvvm.ComponentModel;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

/// <summary>分区键保持原名，空串代表全部。选中事件才发起筛选，组内取消选中由目录同步。</summary>
public sealed partial class ShortcutFilterOption(string key, Action<string> select) : ObservableObject
{
    public string Key { get; } = key;
    public string Label => UiText.Translate(Key.Length == 0 ? "全部" : Key);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Checked))]
    public partial bool IsSelected { get; set; }

    public bool? Checked
    {
        get => IsSelected;
        set { if (value == true && !IsSelected) select(Key); }
    }
}
