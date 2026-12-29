using Microsoft.UI;
using Momoka.Diagnostics;
using Momoka.Shell.ViewModels;
using Windows.Storage.Pickers;
using FileSavePicker = Microsoft.Windows.Storage.Pickers.FileSavePicker;

namespace Momoka.Shell.Views;

/// <summary>
/// 「备份配置文件」「恢复配置」那两颗按钮背后的文件框：一个存、一个开，以及拿回来的那个路径。
/// <para>
/// 保存框只返回路径，交给设置存储检查目标并原子写入。打开框沿用窗口句柄初始化。
/// </para>
/// </summary>
internal static class SettingsFile
{
    private const string Category = "设置";

    /// <summary>存文件框：取消返回 null，无法打开时由命令显示失败提示。</summary>
    internal static SettingsViewModel.SaveFileRequest SaveFor(FrameworkElement owner) =>
        suggestedName => SaveAsync(owner, suggestedName);

    /// <summary>开文件框：回来的是用户挑的那个文件的路径；取消或弹不出来都是 null。</summary>
    internal static SettingsViewModel.OpenFileRequest OpenFor(FrameworkElement owner) =>
        () => OpenAsync(owner);

    private static async Task<string?> SaveAsync(FrameworkElement owner, string suggestedName)
    {
        if (owner.XamlRoot?.ContentIslandEnvironment.AppWindowId is not { Value: not 0 } windowId)
            throw new InvalidOperationException("无法确定保存窗口");
        var picker = new FileSavePicker(windowId) { SuggestedFileName = suggestedName, DefaultFileExtension = ".json" };
        picker.FileTypeChoices.Add("Momoka 配置", new List<string> { ".json" });
        var file = await picker.PickSaveFileAsync();
        return file?.Path is { Length: > 0 } path ? path : null;
    }

    private static async Task<string?> OpenAsync(FrameworkElement owner)
    {
        if (HandleOf(owner) is not { } handle)
        {
            Log.Warn(Category, "拿不到这个页面所在的窗口，打开文件框弹不出来");
            return null;
        }

        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".json");

        WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);

        var file = await picker.PickSingleFileAsync();
        return file?.Path is { Length: > 0 } path ? path : null;
    }

    /// <summary>
    /// 这个页面所在窗口的句柄，同 <see cref="ArtworkFile"/> 里那一手（问「这个内容岛属于哪个窗口」）。窗口还没
    /// 画出来、或者根已经摘掉的时候是 null。
    /// </summary>
    private static IntPtr? HandleOf(FrameworkElement owner) =>
        owner.XamlRoot is { } root && root.ContentIslandEnvironment.AppWindowId is { Value: not 0 } id
            ? Win32Interop.GetWindowFromWindowId(id)
            : null;
}
