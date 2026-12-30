using System.Reflection;

namespace Momoka.Configuration;

/// <summary>
/// 「偏好设置」到底是哪些字段 —— 一处定义，恢复默认、备份导出、恢复配置三处共用。
/// <para>
/// 这份文档里混着两类东西：一类是用户挑的（播放后端、字幕字号、主题、快捷键……），另一类是程序
/// 替他记的、外加身份那一摊（设备 id、服务器、账号、DPAPI 令牌、窗口拉到多大、上次看的哪个库、每个库各自的
/// 排序筛选视图、播放器音量、MoviePilot 连接）。**只有第一类是「偏好设置」**。三件事都只动第一类：「恢复默认」
/// 把它抄成装机值，「备份」把它导出成文件，「恢复配置」把文件里的它盖回来 —— 身份和记下来的那些一个字都不碰，
/// 所以按一下不会退出登录、不会把这台机器变成 Emby 眼里的新设备、不会把窗口挪回一个用户从没拉过的尺寸。
/// </para>
/// <para>
/// <b>判据是「设置页上有没有这一行」</b>，和 <see cref="SettingsReset"/> 从前独有的那份判据是同一个 —— 所以那份
/// 判据搬到了这里，恢复默认从此也走 <see cref="Apply"/>。分区只写一处的理由，正是那份文档里反复出现的坑：
/// 「列要清的」会漏掉以后新加的设置，「列要留的」会把新设置一起清掉；两处各写一份分区，迟早一处对一处错。
/// </para>
/// <para>
/// <b>就地覆盖，不换对象。</b>几个子对象被别处抓在手里（容器把 <c>Shaders</c> 交给单例、<c>AudioDeviceCatalogue</c>
/// 闭包着 <c>Mpv</c>、设置页每一行捕获的也是子对象本身），换成新对象那些手就还攥着旧的那一份 —— 屏上每行都成了
/// 默认值，真去放片子时着色器档位、libmpv 路径一个都没变。所以这里一个新的子对象都不往外交。
/// </para>
/// <para>
/// <b>音频和「界面」两组反着写：列的是留下来的，不是清掉的。</b>这两组混着偏好和「记下来的」，而两种写法今天
/// 等价、明天不等价 —— 以后往它们上加一项偏好，「列要留的」会把新偏好一起漏掉（漏一项就是功能悄悄不完整），
/// 「列要清的」顶多多留一件记下来的东西。所以默认当偏好、例外具名留下（音量、窗口几何、各库的排序筛选视图）。
/// </para>
/// </summary>
public static class SettingsPreferences
{
    /// <summary>
    /// 把 <paramref name="source"/> 的偏好部分就地抄进 <paramref name="live"/>，再归一化，交回同一个
    /// <paramref name="live"/>。身份、记下来的位置、音量、MoviePilot 连接配置保持原样。恢复默认（source 是全新对象）和
    /// 恢复配置（source 是从备份文件读出来的那一份）走的是同一段。落盘由调用方负责。
    /// </summary>
    public static AppSettings Apply(AppSettings live, AppSettings source)
    {
        CopyInto(live, source);

        // 归一化跟着跑一遍，好让这里交出去的和 Save 会写下去的完全一样（设备 id 补齐、记着的服务器和账号对得上）。
        // 偏好值本来就都在范围内，所以夹取那几句在这条路上不会动任何东西。
        return SettingsMigration.Normalize(live);
    }

    /// <summary>
    /// 一份只含偏好、身份全空的设置文档，序列化出去就是「备份文件」。
    /// <para>
    /// <b>只供立刻序列化用</b>：它的列表和字典是直接指向 <paramref name="settings"/> 那几份的（<see cref="CopyInto"/>
    /// 抄的是引用），序列化只读不改、读完就扔，所以活着的那份不受影响；但别拿它去改东西。<b>不归一化</b> ——
    /// 不归一化就不会顺手给它补出一个设备 id 来，身份那几栏因此老老实实是空的，备份文件里不带任何凭据。
    /// </para>
    /// </summary>
    public static AppSettings ToBackupDocument(AppSettings settings)
    {
        // SchemaVersion 默认就是当前版本；写下当前版本，读回来时按同一套迁移管线走。
        var document = new AppSettings();
        CopyInto(document, settings);
        return document;
    }

    /// <summary>
    /// 偏好部分就地覆盖：几组整组抄，音频除音量、界面除「记下来的那几项」，身份和连接配置保持原样。见类注释。
    /// </summary>
    private static void CopyInto(AppSettings destination, AppSettings source)
    {
        // 这几组整组都是设置页上的行，没有例外要留。快捷键整组回默认 ＝ 把用户改过的绑定清成空字典。
        // 缓冲（2026-11-17 拆成内网/外网两组）也是设置页上的四行，恢复默认与备份/恢复配置都要带上它 ——
        // 漏一组的坏法正是这类注释反复提醒的：新加的设置悄悄不在备份里，恢复默认也拨不动它。
        Overwrite(destination.Mpv, source.Mpv);
        Overwrite(destination.Playback, source.Playback);
        Overwrite(destination.Video, source.Video);
        // Only a local switch gesture grants permission to change a Windows display.
        destination.Video.TemporaryWindowsHdr = false;
        Overwrite(destination.Buffer, source.Buffer);
        Overwrite(destination.Shaders, source.Shaders);
        Overwrite(destination.Trailer, source.Trailer);
        // 代理服务器（2026-11-18，设置 → 关于 → 网络）也是设置页上的一行：备份带它、恢复默认把它清空。
        // 它没有凭据，也不指向任何账号，所以不是 MoviePilot / 弹幕那种「本机连接」的例外。
        Overwrite(destination.Network, source.Network);
        Overwrite(destination.Shortcuts, source.Shortcuts);

        Overwrite(destination.SubtitleTranslation, source.SubtitleTranslation);
        Overwrite(destination.Danmaku, source.Danmaku);
        Overwrite(destination.Audio, source.Audio);
        Overwrite(destination.MoviePilot, source.MoviePilot);
        Overwrite(destination.Ui, source.Ui);
        // 公开属性读取的是兼容旧开关后的档位。备份、恢复与全局重置还要保留“未选择过”。
        destination.Ui.CopyAnimationPreferencesFrom(source.Ui);
    }

    // 复制偏好和识别备份使用同一份分区。只有已知组可以提供偏好，身份、旧存档和连接不能触发恢复。
    internal static bool IsPreference(Type group, string field)
    {
        if (group == typeof(SubtitleTranslationSettings))
            return field is nameof(SubtitleTranslationSettings.SourceLanguage) or nameof(SubtitleTranslationSettings.TargetLanguage)
                or nameof(SubtitleTranslationSettings.FontSize) or nameof(SubtitleTranslationSettings.Position);
        if (group == typeof(MoviePilotSettings))
            return field is nameof(MoviePilotSettings.CalendarEnabled) or nameof(MoviePilotSettings.CalendarRefreshOnStartup)
                or nameof(MoviePilotSettings.DirectSearchWithDefaultSites);
        if (group == typeof(DanmakuSettings))
            return field is not (nameof(DanmakuSettings.Enabled) or nameof(DanmakuSettings.Source)
                or nameof(DanmakuSettings.DanmuApiBaseUrl) or nameof(DanmakuSettings.ProtectedDanmuApiToken));
        if (group == typeof(UiSettings))
            return field is not (nameof(UiSettings.WindowLeft) or nameof(UiSettings.WindowTop) or nameof(UiSettings.WindowWidth)
                or nameof(UiSettings.WindowHeight) or nameof(UiSettings.WindowMaximized) or nameof(UiSettings.LastLibraryId)
                or nameof(UiSettings.MusicPlaybackShuffle) or nameof(UiSettings.Sort) or nameof(UiSettings.Filters)
                or nameof(UiSettings.PlexFilters) or nameof(UiSettings.Views) or nameof(UiSettings.Display)
                or nameof(UiSettings.HomeRowsIdentity) or nameof(UiSettings.HomeRowsByIdentity) or nameof(UiSettings.RecentSearches));
        if (group == typeof(AudioSettings)) return field != nameof(AudioSettings.Volume);
        if (group == typeof(VideoSettings)) return field != nameof(VideoSettings.TemporaryWindowsHdr);
        return group == typeof(MpvSettings) || group == typeof(PlaybackSettings) || group == typeof(BufferSettings)
            || group == typeof(ShaderAutomationSettings) || group == typeof(TrailerSettings) || group == typeof(NetworkSettings)
            || group == typeof(ShortcutSettings);
    }

    /// <summary>
    /// 把 <paramref name="source"/> 上可读可写的公开偏好属性抄到 <paramref name="destination"/>。
    /// 抄值而不换对象，理由见类注释；列表和字典这类引用直接交过去 —— 恢复默认／恢复配置里 source 是抄完就扔的，
    /// 目的地从此独占那份；导出那条 source 是活着的设置，但导出只把结果读一遍就扔，不改它。
    /// <para>
    /// <see cref="BindingFlags.Instance"/> 写明了：不写的话静态属性也会被枚举到，而给静态属性赋值会绕过
    /// <paramref name="destination"/> 改掉整个类型上的那一份。这几个设置类今天都没有静态属性，这一句防的是以后。
    /// </para>
    /// </summary>
    private static void Overwrite<T>(T destination, T source) where T : class
    {
        if (ReferenceEquals(destination, source)) return;
        foreach (var property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property is { CanRead: true, CanWrite: true } && IsPreference(typeof(T), property.Name))
                property.SetValue(destination, property.GetValue(source));
        }
    }
}
