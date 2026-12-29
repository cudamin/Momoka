using System.Text.Json;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Media;
using Momoka.Theming;
using Momoka.Updates;

namespace Momoka.Shell.ViewModels;

// 设置页工具：测连、打开目录、检查更新、图片缓存、备份恢复与自检探针。

public sealed partial class SettingsViewModel : PageViewModel
{
    /// <summary>
    /// 数一遍图片缓存，把读数写进「关于」卡的「图片缓存」行。非阻塞：缓存目录的大小要扫一遍磁盘，不值得
    /// 挡住整页；扫完之前那一行写「正在统计…」。
    /// </summary>
    private async Task MeasureImageCacheAsync()
    {
        if (_images is not { } images || _imageCache is not { } row) return;

        var usage = await images.MeasureAsync().ConfigureAwait(true);
        if (!ReferenceEquals(row, _imageCache)) return;
        row.Value = DescribeImageCache(usage, images.MaxBytes);
    }

    private Action? _clearHeroCache;

    internal void UseHeroCacheClear(Action clear) => _clearHeroCache = clear;

    /// <summary>
    /// 「关于」卡上那颗「清除」：删掉已下载的海报与缩略图。问一次 —— 删掉之后下次浏览要重新下载，网络慢的
    /// 服务器上这件事看得见。已解码的那些也要清，否则屏幕上正在显示的封面会继续从内存里画出来，而提示说已经清了。
    /// </summary>
    private async Task ClearImageCacheAsync()
    {
        if (_images is not { } images || _imageCache is not { } row) return;

        var confirmed = await ConfirmAsync(
            UiText.Translate("清除图片缓存"),
            UiText.Format("将删除已下载的海报与缩略图（{0}）。下次浏览会重新下载，不影响服务器、账号和任何设置。", row.Value),
            UiText.Translate("清除")).ConfigureAwait(true);
        if (!confirmed) return;

        row.Value = UiText.Translate("正在清除…");
        try
        {
            // Invalidate outstanding background tickets before the asynchronous disk clear begins.
            _clearHeroCache?.Invoke();
            var removed = await images.ClearAsync().ConfigureAwait(true);
            PosterCache.Clear();
            BannerBackdropCache.Clear();
            Notify(UiText.Translate("已清除图片缓存"), UiText.Format("删除了 {0:N0} 个文件。", removed), InfoBarSeverity.Success);
        }
        catch (Exception error)
        {
            Report(UiText.Translate("清除图片缓存失败"), error);
        }
        finally
        {
            await MeasureImageCacheAsync().ConfigureAwait(true);
        }
    }

    /// <summary>「上限」跟着读数走：1.1 GB 是多是少，要旁边那个预算才说得清。</summary>
    private static string DescribeImageCache(ImageCacheUsage usage, long max)
    {
        var limit = UiText.Format("上限 {0}", TimeFormat.FileSize(max));
        return usage.Files == 0
            ? UiText.Format("暂无缓存 · {0}", limit)
            : UiText.Format("{0} · {1:N0} 个文件 · {2}", TimeFormat.FileSize(usage.Bytes), usage.Files, limit);
    }

    /// <summary>
    /// 「恢复默认设置」确认对话框那两句话。提出来是因为自检要盯「按下之前把『服务器和账号不动』讲清楚」的那句话
    /// 还在不在 —— 「关于」卡上那颗「恢复默认」按钮没有 ToolTip（Fact 行也不给），对话框成了按下之前唯一把这件事
    /// 讲全的地方，所以自检改盯这两个常量（见 ShellSelfCheck.Settings）。
    /// </summary>
    internal const string ResetDialogTitle = "恢复默认设置";

    /// <summary>同 <see cref="ResetDialogTitle"/>；「不会退出登录」四个字是自检认它的记号，别改掉。</summary>
    internal const string ResetDialogMessage =
        "所有设置都会改回装机时的样子，这一步不能撤销。\n\n"
        + "服务器和账号不会动（不会退出登录），窗口位置和大小、各媒体库的排序筛选视图、播放器音量也都保留。";

    /// <summary>
    /// 「恢复配置」确认对话框那两句话。和恢复默认同一副骨架，把「服务器、账号、登录不动」讲清楚 —— 这一步同样
    /// 不能撤销，覆盖的是当前那一摊偏好。
    /// </summary>
    internal const string RestoreDialogTitle = "恢复配置";

    /// <summary>同 <see cref="RestoreDialogTitle"/>。</summary>
    internal const string RestoreDialogMessage =
        "将使用备份覆盖当前的播放、字幕、画质、音频、快捷键、主题、界面等设置。备份中缺少的偏好将使用默认值。此操作无法撤销。\n\n"
        + "服务器和账号不会动（不会退出登录），窗口位置和大小、各媒体库的排序筛选视图、播放器音量也都保留。";

    /// <summary>
    /// 「恢复默认设置」被按下之后的那一路（按钮住在「关于」卡上，见 <see cref="AboutCard"/>）。哪些回默认、哪些
    /// 不动由 Core 那一头判（<see cref="SettingsReset.Restore"/> → <see cref="SettingsPreferences"/>，单测钉着），
    /// 这里剩下的是「问一次」和「改完让屏上跟上」。<see cref="_restoring"/> 挡掉对话框还没合上时的第二次点击。
    /// 善后（重刷主题、喊 ShellPrefs、整页重建）和恢复配置共用 <see cref="ReapplyAndReloadAsync"/>，那一段说清了
    /// 三件为什么一件都不能少。
    /// </summary>
    private async Task RestoreDefaultsAsync()
    {
        if (_settings is null || _restoring) return;
        _restoring = true;
        try
        {
            var agreed = await ConfirmAsync(UiText.Translate(ResetDialogTitle), UiText.Translate(ResetDialogMessage), UiText.Translate("恢复默认")).ConfigureAwait(true);
            if (!agreed) return;

            SettingsReset.Restore(_settings.Settings);
            Save();

            // 顺带把「没动的是哪些」再讲一遍 —— 本来就都在默认值上的人按一下屏上什么都不变，一颗看起来没反应的
            // 按钮，下一步就是再按一遍。
            await ReapplyAndReloadAsync("设置已改回装机时的样子。服务器、账号、窗口位置和各媒体库的排序筛选都没有动。")
                .ConfigureAwait(true);
        }
        catch (Exception error)
        {
            Report(UiText.Translate("恢复默认设置失败"), error);
        }
        finally
        {
            _restoring = false;
        }
    }

    /// <summary>
    /// 「备份配置文件」：把偏好设置导出成用户选的一个文件。只含偏好，不含服务器、账号、令牌和窗口位置（判据在
    /// <see cref="SettingsPreferences"/>），所以这个文件可以安全带到别的机器。不问确认 —— 它不动现有的任何东西。
    /// 文件框由页面交进来（<see cref="UseFilePickers"/>）；没接上（没有页面的测试路径）就直接返回，不假装成功。
    /// </summary>
    private async Task BackupAsync()
    {
        if (_settings is null || _saveFile is null) return;

        try
        {
            var path = await _saveFile.Invoke($"Momoka-偏好设置-{DateTime.Now:yyyyMMdd-HHmmss}.json").ConfigureAwait(true);
            if (path is null) return;
            _settings.ExportPreferences(path);
            Notify(null, UiText.Format("偏好设置已备份到：{0}", path), InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception)
        {
            Notify(UiText.Translate("备份配置文件失败"), UiText.Translate("无法写入所选文件，请检查目标位置后重试。"), InfoBarSeverity.Error);
        }
    }

    /// <summary>
    /// 「恢复配置」：从备份文件读回偏好设置，盖掉当前这些偏好。服务器、账号、登录状态和窗口位置不受影响（同恢复
    /// 默认，判据在 <see cref="SettingsPreferences"/>）。不能撤销，所以<b>先读、确认是个有效备份、再问</b> —— 免得
    /// 用户点了「恢复」才发现挑错了文件。认不出来的文件在 <see cref="ISettingsService.ReadBackup"/> 里就抛了。
    /// 确认之后走的善后和恢复默认同一段（<see cref="ReapplyAndReloadAsync"/>）。
    /// </summary>
    private async Task RestoreFromFileAsync()
    {
        if (_settings is null || _openFile is null || _restoring) return;
        _restoring = true;
        try
        {
            AppSettings loaded;
            try
            {
                var path = await _openFile.Invoke().ConfigureAwait(true);
                if (path is null) return;
                loaded = _settings.ReadBackup(path);
            }
            catch (OperationCanceledException) { return; }
            // 解析异常可能包含备份内容，文件异常可能包含完整路径。只显示固定的恢复建议。
            catch (Exception error) when (error is JsonException or InvalidDataException)
            {
                Notify(UiText.Translate("这个文件不是有效的配置备份"),
                    UiText.Translate("当前设置未更改。请选择此版本的 Momoka 支持的备份文件。"), InfoBarSeverity.Warning);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Notify(UiText.Translate("无法读取配置备份"),
                    UiText.Translate("请确认文件存在且有读取权限，然后重试。"), InfoBarSeverity.Warning);
                return;
            }

            var agreed = await ConfirmAsync(UiText.Translate(RestoreDialogTitle), UiText.Translate(RestoreDialogMessage), UiText.Translate("恢复")).ConfigureAwait(true);
            if (!agreed) return;

            SettingsPreferences.Apply(_settings.Settings, loaded);
            Save();
            await ReapplyAndReloadAsync("已从备份恢复偏好设置。服务器、账号、登录状态和窗口位置都没有动。")
                .ConfigureAwait(true);
        }
        catch (Exception)
        {
            Notify(UiText.Translate("恢复配置失败"), UiText.Translate("请检查当前设置后再重试。"), InfoBarSeverity.Error);
        }
        finally
        {
            _restoring = false;
        }
    }
}
