using CommunityToolkit.Mvvm.ComponentModel;
using Momoka.FnNas;

namespace Momoka.Shell.ViewModels;

/// <summary>恢复目录只为当前选择提供经确认的恢复入口。</summary>
public sealed partial class FnNasRemovedFilesViewModel : FnNasDirectoryViewModel
{
    private protected override bool AllFiles => false;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestore))]
    public partial FnNasRemovedFile? Selected { get; set; }
    public bool CanRestore => CanUse && Selected is { CanRestore: true };
    public string EmptyText => "此目录没有已移除项目。打开文件夹可查看里面的已移除文件。";

    internal Task RestoreSelectedAsync(bool confirmed) =>
        confirmed && Selected is { } selected ? RestoreAsync(selected) : Task.CompletedTask;

    private protected override void ClearSelection() => Selected = null;

    protected override void BusyChanged()
    {
        base.BusyChanged();
        OnPropertyChanged(nameof(CanRestore));
    }
}
