using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using System.Text.Json.Nodes;

namespace Momoka.Configuration;

/// <summary>
/// Reads any settings.json this app has ever written and returns the current shape.
/// Kept as a pure function over a JSON string so the migration paths are unit-testable
/// without touching the disk.
/// </summary>
public static class SettingsMigration
{
    public static AppSettings FromJson(string json, ISecretProtector protector)
    {
        if (string.IsNullOrWhiteSpace(json)) return NewDefaults();
        using var document = ParseDocument(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().All(p => IsEmptySection(p.Value)))
            return NewDefaults();
        return FromStartupDocument(root, ReadSchemaVersion(root), protector);
    }

    internal static JsonDocument ParseDocument(string json) => JsonDocument.Parse(json, new JsonDocumentOptions
    {
        AllowTrailingCommas = SettingsSerializer.ReadOptions.AllowTrailingCommas,
        CommentHandling = SettingsSerializer.ReadOptions.ReadCommentHandling
    });

    internal static AppSettings FromStartupDocument(JsonElement root, int? storedVersion, ISecretProtector protector)
    {
        var version = storedVersion ?? throw new InvalidDataException("无法确定设置文件版本");
        var settings = version >= 2 ? ReadForStartup(root) : ReadLegacy(root, protector);
        Repair(settings);
        return Migrate(root, version, settings);
    }

    /// <summary>自检和偏好导入只接受支持的已保存格式，不尝试迁移旧明文或修复错型字段。</summary>
    internal static AppSettings FromStrictJson(string json, string invalidFormatMessage, bool requirePreferences = false)
    {
        using var document = ParseDocument(json);
        var root = document.RootElement;
        if (ReadSchemaVersion(root) is not int version || version is < 2 or > AppSettings.CurrentSchemaVersion)
            throw new InvalidDataException(invalidFormatMessage);

        var settings = DeserializeCurrent(root);
        // Repair 会清除值为 null 的快捷键，并为缺失的 Ui 节补默认值。
        if (settings.Shortcuts?.Bindings is { } bindings) ShortcutCatalog.ValidateStoredBindings(bindings);
        if (requirePreferences && !HasPreferences(root, version)) throw new InvalidDataException(invalidFormatMessage);
        Repair(settings);
        UiAppearance.ValidateStored(settings.Ui);
        return Migrate(root, version, settings);
    }

    // 必须检查原始字段。反序列化后缺失的组已经带有装机值，单凭对象无法分辨空文档和完整的默认偏好。
    private static bool HasPreferences(JsonElement root, int version)
    {
        var options = SettingsSerializer.ReadOptions;
        foreach (var section in options.GetTypeInfo(typeof(AppSettings)).Properties)
        {
            if (!TryField(root, section.Name, out var group) || group.ValueKind != JsonValueKind.Object) continue;
            foreach (var field in options.GetTypeInfo(section.PropertyType).Properties)
            {
                if (field.Set is not null && SettingsPreferences.IsPreference(section.PropertyType, field.Name)
                    && HasValue(group, field)) return true;
            }

            // 已退役的字段只在对应版本仍能迁移时有效。
            if (section.Name == nameof(AppSettings.Video)
                && (ReadBool(group, "Deinterlace").HasValue
                    || version < 29 && ReadInt(group, "NetworkCacheMegabytes") > 0)) return true;
            if (section.Name == nameof(AppSettings.Shaders) && version < 7 && ReadBool(group, "ApplyToAllVideos").HasValue) return true;
            if (section.Name == nameof(AppSettings.Playback)
                && (version < 30 && ReadBool(group, "ActivationClickTogglesPlayback").HasValue
                    || version is >= 13 and < 18 && ReadBool(group, "SubtitleBold").HasValue
                    || version < 10 && ReadInt(group, "AudioTrack") == 1 && ReadString(group, "AudioLanguage") is { Length: > 0 }
                    || version < 4 && ReadString(group, "SubtitleFontPath") is { Length: > 0 }
                    || version < 3 && (ReadBool(group, "PreferForcedSubtitles") == true
                        || Tokens(ReadString(group, "SubtitleLanguagePriority")).Count > 0
                        || Tokens(ReadString(group, "PreferredSubtitleLanguage")).Count > 0
                        || Tokens(ReadString(group, "PreferredAudioLanguage")).Count > 0
                        || Tokens(ReadString(group, "AudioLanguagePriority")).Count > 0))) return true;
        }
        return false;

        // 外观一类嵌套配置也要有已知字段。空列表或空快捷键字典则可表示主动清空。
        bool HasValue(JsonElement parent, System.Text.Json.Serialization.Metadata.JsonPropertyInfo field)
        {
            if (!TryField(parent, field.Name, out var value) || value.ValueKind == JsonValueKind.Null) return false;
            if (value.ValueKind != JsonValueKind.Object) return true;
            var type = options.GetTypeInfo(field.PropertyType);
            return type.Kind != System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Object
                || type.Properties.Any(child => child.Set is not null && HasValue(value, child));
        }
    }

    private static AppSettings Migrate(JsonElement root, int version, AppSettings settings)
    {
        // v25 退役服务器的独占／聚合模式：ServerAccess 属性已删除，反序列化会丢掉整段旧键。
        // v26 把它作为用户可拨的「聚合模式」布尔键接回来，缺键读成关闭（装机默认）—— 升级后只恢复上次那一个来源，
        // 其余账号保留凭据与自动连接，用户打开开关或在服务器页登录时再上线。

        // 本机整理已从主线退役；旧 LocalMedia 段仅存档往返，不解释配置、解密令牌或操作媒体目录。

        // 与 ReadOptions 一致，字段名忽略大小写。只在尚无新字段的存档中迁移，重置后不能复活旧色板。
        if (TryField(root, "Ui", out var ui) && ui.ValueKind == JsonValueKind.Object)
        {
            bool Has(string name) => TryField(ui, name, out _);
            var legacy = Theming.UiThemes.Resolve(settings.Ui.Theme);
            if (!Has(nameof(UiSettings.AppearanceMode)) && legacy.FollowsSystem)
                settings.Ui.AppearanceMode = Theming.UiThemes.ModeSystem;
            if (!Has(nameof(UiSettings.Appearance))) settings.Ui.Appearance = UiAppearance.FromLegacy(legacy);
        }

        if (TryField(root, "Video", out var videoSection) && videoSection.ValueKind == JsonValueKind.Object
            && !TryField(videoSection, "DeinterlaceMode", out _)
            && TryField(videoSection, "Deinterlace", out var deinterlace))
            settings.Video.DeinterlaceMode = deinterlace.ValueKind == JsonValueKind.True ? "yes" : "no";

        // v2 stored the track languages as two typed-in priority strings. v3 keeps the subtitle
        // languages as an ordered multi-select and the audio language as a single choice, so the old
        // fields — which the current shape no longer has properties for — are read from the raw
        // document and translated here.
        if (version < 3) UpgradeTrackLanguages(settings, root);

        // v3 and earlier read the user's own mpv.conf and input.conf, so most picture and 字幕 fields
        // were left at 「不设置」 on purpose — the config file was doing the work. With those files no
        // longer read, an empty field would now mean mpv's bare default and the picture would visibly
        // change, so v4 fills each one in with what that config used to provide.
        if (version < 4) UpgradeToSelfContainedConfig(settings, root);

        // v5 states 色彩范围 instead of leaving it to the file's own flags. An install that never touched
        // the field gets PC range like a fresh one does; one that chose 电视（16-235） keeps it.
        //
        // v5 also drops Mpv.LibMpvPath and Mpv.ExtraArguments. Neither needs code here: the properties
        // are gone, and the deserializer ignores a key it has nowhere to put.
        if (version < 5 && string.IsNullOrWhiteSpace(settings.Video.OutputLevels)) settings.Video.OutputLevels = "full";

        // v6 is the first version in which anything reads the window size back. Up to v5 the three
        // Ui.Window* fields were written on every save and read by nobody — v1's WinForms shell restored
        // them, the WinUI shell never did — so whatever a v5 file holds is a number from a shell that no
        // longer exists, or v5's own default of 1360×860 that no window was ever that size for. Cleared
        // rather than carried over: 0 means 「never recorded」, so the first launch after the upgrade opens
        // at the computed default and starts remembering from there. Keeping them would restore a size the
        // user never chose and call it their preference.
        if (version < 6)
        {
            settings.Ui.WindowLeft = 0;
            settings.Ui.WindowTop = 0;
            settings.Ui.WindowWidth = 0;
            settings.Ui.WindowHeight = 0;
            settings.Ui.WindowMaximized = false;
        }

        // v7 replaces the four 着色器配置组 names and the two resolution thresholds with the 档位表: the chain
        // is now computed from the scale factor, the picture's kind and 显卡档. Those six keys need no code —
        // the properties are gone and the deserializer ignores a key it has nowhere to put — but the one
        // switch that does have a successor is carried over by hand: 「所有视频默认启用」 became 「启用着色器」,
        // and someone who had switched it off meant 「不要着色器」 both times.
        //
        // 两个方向都抄，不只是「关」那一个：装机默认 2026-09-05 从「开」改成了「关」，所以一份 v6 文件里明明
        // 开着的着色器要是不照抄过来，就会被那个新默认悄悄关掉 —— 而那个开关当年是他打开的。
        if (version < 7 && TryField(root, "Shaders", out var shaders)
            && shaders.ValueKind == JsonValueKind.Object
            && TryField(shaders, "ApplyToAllVideos", out var applyToAll)
            && applyToAll.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            settings.Shaders.Enabled = applyToAll.ValueKind is JsonValueKind.True;
        }

        // v8 moves 图形接口 to Vulkan. 「自动挑选」 and d3d11 are the same thing on Windows — mpv picks d3d11 for
        // auto — and on this machine that path runs ArtCNN's compute passes about five times slower: 2026-09-04,
        // same card, same film, same chain at 1080p→1440p, 8.7 fps against 45, where the film needs 24. Both of
        // those values are carried over rather than only the empty one, because nobody arrived at d3d11 by
        // choosing it: it was the shipped default. opengl is left alone — that one was picked.
        if (version < 8
            && (string.IsNullOrWhiteSpace(settings.Video.GpuApi) || settings.Video.GpuApi == "d3d11"))
        {
            settings.Video.GpuApi = MpvRenderCheck.PreferredApi;
        }

        // v9 turns 高帧率或高刷新率时使用音频同步 back on for anyone who had switched it off. Up to v8 that switch
        // only meant 「高帧率片源」, and on 2026-09-04 it grew a second half — 「屏幕超过 120Hz」 — so an off
        // stored before v9 is an answer about frame rates being read as an answer about screens, which it never
        // was. On this machine that silently declined the one rule measured to halve GPU load on the 144Hz panel
        // (24.7% against 50.1%), and nothing said so: the log only speaks when the rule fires.
        //
        // Same call as v8's 图形接口 move immediately above, for the same reason — a value nobody chose for the
        // meaning it now carries is not a preference. It runs exactly once: the settings row names both halves,
        // so switching it off from here on is a real choice and nothing touches it again.
        if (version < 9 && !settings.Video.HighFrameRateAudioSync) settings.Video.HighFrameRateAudioSync = true;

        // v10 turns the single 音轨语言 into a priority list, the way the subtitle side has always been. The
        // property it replaces is gone, so the stored value has to be read from the raw document — and the old
        // 「按语言挑 / 跟随默认」 mode has to be respected while doing it: a file can perfectly well hold a
        // leftover language alongside AudioTrack = ServerDefault, and that language was being ignored. Reviving
        // it here would silently change which track plays.
        if (version < 10) UpgradeAudioLanguage(settings, root);

        // v11 clears a stored 字幕编码 of gb18030. Naming any codepage switches mpv's own detection off,
        // and rendered side by side on 2026-09-05 a Big5 繁体 subtitle read as GB18030 comes out as
        // mojibake where mpv's auto reads it correctly — while a GBK 简体 file gave byte-identical frames
        // either way. So the old value bought nothing and cost the 繁体 half of the library.
        //
        // Same call as v8's 图形接口 and v9's 音频同步 immediately above: gb18030 was the shipped default,
        // never a choice, and this runs exactly once — the row still offers it for the file detection
        // gets wrong, and a value picked from here on is left alone. v4's step deliberately no longer
        // fills this field in, so this is the only place that decides it.
        if (version < 11 && settings.Playback.SubtitleCodepage == "gb18030") settings.Playback.SubtitleCodepage = "";

        // v13 carries the user's dictated 字幕外观 (2026-09-06, 「把默认字幕样式设置为…」) onto files that
        // predate it. Of the eight values he named, six were already the shipped defaults; these two were
        // not. 加粗 goes off, and 底板颜色 is pinned to black. Both old values are shipped defaults rather
        // than choices: bold was on because the client shipped it on (v4 even carried it in from the
        // mpv.conf era, and this dictation supersedes that too), and an empty colour is 「never picked
        // one」 — the old 「无背景」 carry included, since that choice meant no plate and no plate is
        // still what it gets: SubtitleBackStyle is a separate row and untouched. The colour test asks
        // whether the stored value is a colour at all rather than whether it is empty, because 「none」
        // only lands on empty inside Normalize, which runs after these steps. At v13 and above a stored
        // value is a decision and stays.
        // 加粗 is decided by the v18 step below (v18–v19 routed it through a three-step 字重; v20 folds it
        // back to the plain bool). What stays here is 底板颜色, still pinned to black for a pre-v13 file.
        if (version < 13)
        {
            if (Rgb(settings.Playback.SubtitleBackColor).Length == 0)
                settings.Playback.SubtitleBackColor = "#000000";
        }

        // v16 moves the short 快进/快退 跨度 from 10 秒 to 5 秒 (2026-09-20, 「新增键盘上的左和右设置为播放
        // 进度快退五秒和快进五秒」). 10 was the shipped default up to v15, so a file holding it under **both**
        // halves of the pair is a file where nobody ever picked one — the two rows have only ever moved
        // together, and this step only fires when they still agree. A file holding 10 under one of them and
        // something else under the other was typed in, and stays.
        //
        // v16 新增的那对大步跨度（↑ / ↓ 的 30 秒）在这里不用写一行：v15 的文件里根本没有这两个键，反序列化
        // 之后它们就是属性的初始值 30，和任何新加字段一样。
        if (version < 16
            && settings.Playback.SeekForwardSeconds == 10
            && settings.Playback.SeekBackwardSeconds == 10)
        {
            settings.Playback.SeekForwardSeconds = 5;
            settings.Playback.SeekBackwardSeconds = 5;
        }

        if (version < 18)
        {
            // 加粗 is only a real decision on a v13+ file — v13 forced the shipped-on default off and made a
            // later 「on」 a choice — so a pre-v13 加粗=on is not carried. v18–v19 folded this into a
            // three-step 字重; v20 (below) folds it straight back to this same bool, so this step lands on
            // SubtitleBold directly. The field is read from the raw document because a pre-v13 file that had
            // 加粗=on deserialized it into SubtitleBold already, and this must override that to off.
            var priorBold = version >= 13
                && TryField(root, "Playback", out var priorPlayback)
                && priorPlayback.ValueKind == JsonValueKind.Object
                && (ReadBool(priorPlayback, "SubtitleBold") ?? false);
            settings.Playback.SubtitleBold = priorBold;
        }

        // v12 方正、v14 雅黑、v17 Noto、v18 雅黑都在 v19 的迁移名单内。中间没有步骤读取字体，
        // 所以旧默认和已不随包分发的字体可以直接迁到 v19 的雅黑 UI 半粗。
        // 仅 v12 之前的 .Heiti J 是旧版误存的族名，之后写下的同名字体按用户选择保留。
        if (version < 19)
        {
            var storedFont = settings.Playback.SubtitleFontFamily.Trim();
            if (storedFont.Length == 0
                || (version < 12 && storedFont.Equals(".Heiti J", StringComparison.OrdinalIgnoreCase))
                || storedFont.Equals("Microsoft YaHei", StringComparison.OrdinalIgnoreCase)
                || storedFont.Equals("Noto Sans CJK SC", StringComparison.OrdinalIgnoreCase)
                || storedFont.Equals("方正中等线简体", StringComparison.Ordinal)
                || storedFont.Equals("FZZhongDengXian-Z07S", StringComparison.OrdinalIgnoreCase))
            {
                settings.Playback.SubtitleFontFamily = "Microsoft YaHei UI Semibold";
            }
        }

        // v20 drops the three-step 字重 and goes back to a plain 加粗 on/off (2026-09-22,
        // 「删掉字重选项，改为 sub-bold」). The 字重 only bought a working 细 on families with a real Light
        // face, which the v19 default does not have. A v18/v19 file stored SubtitleFontWeight (an int the
        // current model no longer has a property for), so it is read from the raw document: 粗 (≥ 550, the
        // old 粗 step) becomes 加粗=on, everything else off. A pre-v18 file has no SubtitleFontWeight; its
        // 加粗 was already decided by the v18 step above, so this leaves SubtitleBold as it stands.
        if (version < 20 && TryField(root, "Playback", out var weightHolder)
            && weightHolder.ValueKind == JsonValueKind.Object
            && ReadInt(weightHolder, "SubtitleFontWeight") is { } storedWeight)
        {
            settings.Playback.SubtitleBold = storedWeight >= 550;
        }

        // v28 retires the background-treatment格 altogether (2026-11-07, 「背景图和按钮新的亚克力改为三项可调，
        // 去掉高斯模糊和颜色遮罩」). 高斯模糊与颜色遮罩两个选项没了，背景固定走亚克力；那格
        // Ui.BackdropOpacity 与 UseGaussianBackdrop / UseAcrylicBackdrop 一起从模型里删掉，旧文件里留着的键
        // 反序列化时无声忽略（同 ShowWatchedIndicators 那条），没有需要换算的值。v27 曾经把旧增量换算成直接
        // 读数的那一段，随它服务的字段一起退役，不再执行。新增的四项染色参数（按钮与背景各两项）缺键读出来
        // 就是出厂 55%。

        // v29 把「网络缓冲（MB）」一行拆成「缓冲」卡上的内网、外网两组（大小 + 时长）。旧文件里那一个数是
        // 用户当年手调过的前向上限，照抄到两组 —— 他选的那个量级原样保留，只是从此内网、外网各能单独调。
        // 0 是「没填过」（那一行的出厂值），不是选择：留 0 等于让两组落到装机默认 256MB／30 秒，与任何新键
        // 一样走属性的初始值，这里不用写一行。旧键本身已从 VideoSettings 上删掉，反序列化时无声忽略。
        if (version < 29 && TryField(root, "Video", out var legacyVideo) && legacyVideo.ValueKind == JsonValueKind.Object
            && ReadInt(legacyVideo, "NetworkCacheMegabytes") is { } legacyCache && legacyCache > 0)
        {
            var megabytes = BufferSettings.ClampMegabytes(legacyCache);
            settings.Buffer.LanMegabytes = megabytes;
            settings.Buffer.WanMegabytes = megabytes;
        }

        // v30 把「窗口不在前台时单击画面播放/暂停」改名为「非前台窗口无法点击画面播放/暂停」（2026-12-11
        // 用户令），含义也跟着反过来：旧键 true＝允许第一下直接切，新键 true＝拦下第一下。旧键已从模型里删掉，
        // 只能从原始文档读；写着的每一档都按相反值搬过来，否则当初特意打开旧开关的人会在升级后被切回默认。
        // 旧文件没有这个键（装机默认）时新属性保持 true —— 与旧默认行为相同，这里不用写一行。
        if (version < 30 && TryField(root, "Playback", out var clickPlayback)
            && clickPlayback.ValueKind == JsonValueKind.Object
            && ReadBool(clickPlayback, "ActivationClickTogglesPlayback") is { } toggledDirectly)
        {
            settings.Playback.BlockInactiveClickPlayback = !toggledDirectly;
        }

        settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
        return Normalize(settings);
    }

    /// <summary>
    /// v9's <c>Playback.AudioLanguage</c> (one name) as v10's <c>AudioLanguages</c> (a priority list), but only
    /// when v9's <c>AudioTrack</c> said the language was in use at all — <c>1</c> was 「按语言挑」 and <c>0</c>
    /// 「跟随服务器默认」.
    /// </summary>
    private static void UpgradeAudioLanguage(AppSettings settings, JsonElement root)
    {
        if (settings.Playback.AudioLanguages.Count > 0) return;
        if (!TryField(root, "Playback", out var playback) || playback.ValueKind != JsonValueKind.Object) return;
        if ((ReadInt(playback, "AudioTrack") ?? 0) != 1) return;

        if (ReadString(playback, "AudioLanguage") is { Length: > 0 } language)
            settings.Playback.AudioLanguages = TrackLanguagePriority.CleanList([language]);
    }

    public static AppSettings NewDefaults()
    {
        var settings = new AppSettings();
        settings.Servers.Add(new ServerProfile { Name = ServerProfile.MigratedName });
        settings.LastServerId = settings.Servers[0].Id;
        return Normalize(settings);
    }

    /// <summary>
    /// Puts back anything the document said was <c>null</c>. Every section and every list here has a
    /// property initialiser, but <c>"Playback": null</c> in the file overwrites that initialiser with a
    /// real null — the deserializer sets what the JSON says.
    /// <para>
    /// <b>Without this, such a file stops the app from launching at all.</b> <see cref="Normalize"/> reads
    /// <c>settings.Playback.MarkWatchedPercent</c> two dozen lines in and throws a
    /// <see cref="NullReferenceException"/>, which is not one of the exceptions <see cref="SettingsStore"/>
    /// treats as a corrupt file — so the backup, the quarantine and the fall back to defaults were all
    /// skipped and the window never appeared. A hand-edited settings.json is a case this file already takes
    /// seriously (see <see cref="Normalize"/>'s summary); this is the same case one step earlier.
    /// </para>
    /// <para>
    /// Repairing rather than rejecting, because the rest of the file is still the user's: a null
    /// <c>Playback</c> section costs the playback defaults, not the server list and the saved token.
    /// </para>
    /// <para>
    /// <b>Two boundaries, both deliberate.</b> A list that came back null becomes an empty list rather than
    /// the shipped default: <c>null</c> and <c>[]</c> are indistinguishable once deserialized, and 「一个都
    /// 不选」 is a legitimate answer for every list here. And a null <em>field</em> inside a section — a
    /// server whose <c>Url</c> is null — is not repaired at all; that would mean listing every string
    /// property of every settings class, a list nothing keeps in step with new fields. Required profile
    /// identity and credential fields are validated below so they cannot escape Load and fail in its
    /// callers; other unrepairable fields land in <see cref="SettingsStore"/>'s corrupt-file path as before.
    /// </para>
    /// </summary>
    private static void Repair(AppSettings settings)
    {
        if (settings.Mpv is null) settings.Mpv = new MpvSettings();
        if (settings.Playback is null) settings.Playback = new PlaybackSettings();
        if (settings.Video is null) settings.Video = new VideoSettings();
        if (settings.Buffer is null) settings.Buffer = new BufferSettings();
        if (settings.Audio is null) settings.Audio = new AudioSettings();
        if (settings.Shaders is null) settings.Shaders = new ShaderAutomationSettings();
        if (settings.Ui is null) settings.Ui = new UiSettings();
        if (settings.Trailer is null) settings.Trailer = new TrailerSettings();
        if (settings.Network is null) settings.Network = new NetworkSettings();
        if (settings.Shortcuts is null) settings.Shortcuts = new ShortcutSettings();
        if (settings.Danmaku is null) settings.Danmaku = new DanmakuSettings();
        if (settings.SubtitleTranslation is null) settings.SubtitleTranslation = new SubtitleTranslationSettings();
        if (settings.MoviePilot is null) settings.MoviePilot = new MoviePilotSettings();
        // 与账号密文一致：显式 null 是损坏文档，不能当作未保存密码继续读入。
        // 缺键或合法空串仍由初始化器保留；Store 会保留坏主文件并尝试有效备份。
        if (settings.MoviePilot.ProtectedPassword is null)
            throw new InvalidDataException("MoviePilot 凭据字段不能为 null");

        if (settings.Playback.AudioLanguages is null) settings.Playback.AudioLanguages = [];
        if (settings.Playback.SubtitleLanguages is null) settings.Playback.SubtitleLanguages = [];
        // 标题规则整段是 JSON null 时（老文件根本没这个字段则由属性初始化器补上，不到这儿）：回到出厂那两条中立词。
        if (settings.Playback.SubtitleTitleRules is null)
            settings.Playback.SubtitleTitleRules = [new("双语", TitlePreference.Neutral), new("特效", TitlePreference.Neutral)];
        settings.Playback.SubtitleTitleRules.RemoveAll(rule => rule is null);
        // 视频文件名规则整段 null：出厂本来就是空的，回到空即可。
        if (settings.Playback.VideoFileRules is null) settings.Playback.VideoFileRules = [];
        settings.Playback.VideoFileRules.RemoveAll(rule => rule is null);
        // 音轨格式规则整段 null（老文件没这个字段则由属性初始化器补上，不到这儿）：回到出厂那几条中立词。
        if (settings.Playback.AudioFormatRules is null)
            settings.Playback.AudioFormatRules =
            [
                new("Atmos", TitlePreference.Neutral),
                new("TrueHD", TitlePreference.Neutral),
                new("DTS-HD", TitlePreference.Neutral),
                new("DTS", TitlePreference.Neutral),
                new("FLAC", TitlePreference.Neutral),
                new("7.1", TitlePreference.Neutral),
                new("5.1", TitlePreference.Neutral)
            ];
        settings.Playback.AudioFormatRules.RemoveAll(rule => rule is null);
        if (settings.Audio.PassthroughCodecs is null) settings.Audio.PassthroughCodecs = [];
        if (settings.Shaders.AnimeKeywords is null) settings.Shaders.AnimeKeywords = [];

        // A list may also hold nulls — `"Servers": [null]` — and one of those is an entry nothing can be
        // read off. Dropped rather than replaced with a blank: a profile with no URL and no account is not
        // a server anybody can pick, and Normalize would go on to name it 「Emby 服务器」.
        if (settings.Servers is null) settings.Servers = [];
        settings.Servers.RemoveAll(server => server is null);

        foreach (var server in settings.Servers)
        {
            if (server.Accounts is null) server.Accounts = [];
            server.Accounts.RemoveAll(account => account is null);

            // These nulls otherwise survive Load and fail later in account selection / HasSaved*.
            // Reject rather than invent an identity or clear a credential: Load can preserve the
            // original and use its backup. Missing keys and legitimate empty strings keep working.
            if (server.Id is null) throw new InvalidDataException("服务器档案 Id 不能为 null");
            foreach (var account in server.Accounts)
            {
                if (account.Id is null || account.Username is null || account.UserId is null
                    || account.ProtectedPassword is null || account.ProtectedAccessToken is null)
                    throw new InvalidDataException("账号身份或凭据字段不能为 null");
            }
        }

        if (settings.Ui.HomeRows is null) settings.Ui.HomeRows = [];
        settings.Ui.HomeRows.RemoveAll(row => row is null);
        if (settings.Ui.HomeLibraryEntries is null) settings.Ui.HomeLibraryEntries = [];
        settings.Ui.HomeLibraryEntries.RemoveAll(row => row is null);
        settings.Ui.HomeRowsIdentity ??= "";
        settings.Ui.HomeRowsByIdentity ??= new(StringComparer.Ordinal);
        DropNullValues(settings.Ui.HomeRowsByIdentity);
        foreach (var rows in settings.Ui.HomeRowsByIdentity.Values) rows.RemoveAll(row => row is null);

        if (settings.Ui.Sort is null) settings.Ui.Sort = new(StringComparer.Ordinal);
        if (settings.Ui.Filters is null) settings.Ui.Filters = new(StringComparer.Ordinal);
        if (settings.Ui.PlexFilters is null) settings.Ui.PlexFilters = new(StringComparer.Ordinal);
        if (settings.Ui.Views is null) settings.Ui.Views = new(StringComparer.Ordinal);
        if (settings.Ui.Display is null) settings.Ui.Display = new(StringComparer.Ordinal);

        // Only these two: Views holds an enum, so a null value there is a JsonException on the way in —
        // which SettingsStore already treats as a corrupt file.
        DropNullValues(settings.Ui.Sort);
        DropNullValues(settings.Ui.Filters);
        DropNullValues(settings.Ui.PlexFilters);
        foreach (var selection in settings.Ui.PlexFilters.Values)
        {
            selection.Type ??= "";
            selection.Values ??= new(StringComparer.Ordinal);
            DropNullValues(selection.Values);
        }
        DropNullValues(settings.Ui.Display);
        foreach (var display in settings.Ui.Display.Values)
            display.Fields ??= [.. LibraryDisplayCatalog.DefaultFields];

        // 快捷键那张 Id→token 表：null 的那份先扔掉（string 值，和 Sort/Filters 同一条规矩）。认不出的动作 Id、
        // 解析不了的写法，留给 Normalize 里的 ShortcutCatalog.Clean 收。
        if (settings.Shortcuts.Bindings is null) settings.Shortcuts.Bindings = new(StringComparer.Ordinal);
        DropNullValues(settings.Shortcuts.Bindings);
    }

    /// <summary>
    /// Drops the keys whose value came back null. A library id pointing at nothing is not a remembered
    /// choice, and the pages that read these dictionaries expect the object to be there.
    /// </summary>
    private static void DropNullValues<T>(Dictionary<string, T> map) where T : class
    {
        foreach (var key in map.Where(entry => entry.Value is null).Select(entry => entry.Key).ToList())
            map.Remove(key);
    }

    /// <summary>Clamps anything a hand-edited file could put out of range.</summary>
    public static AppSettings Normalize(AppSettings settings)
    {
        settings.Ui.RecentSearches ??= new(StringComparer.Ordinal);
        foreach (var (identity, entries) in settings.Ui.RecentSearches.ToArray())
        {
            var clean = (entries ?? []).Where(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Term)
                    && !string.IsNullOrWhiteSpace(entry.Name)
                    && (entry.ItemId is null || (entry.ItemId.Length > 0 && entry.ItemId.IndexOfAny(['/', '\\', '?', '#']) < 0)))
                .DistinctBy(entry => entry.Term, StringComparer.OrdinalIgnoreCase).Take(RecentSearch.Limit).ToList();
            if (clean.Count == 0) settings.Ui.RecentSearches.Remove(identity);
            else settings.Ui.RecentSearches[identity] = clean;
        }

        settings.EnsureDeviceId();

        // 侧边栏展开宽度（2026-11-14 用户令「拖动侧边栏边缘调整宽度」）：上下限与出厂值都在 UiSettings 上，
        // 拖动与这里读同一对常量。非有限值（手改文件、旧版本坏值）读成 256，不把 NaN 交给布局。
        settings.Ui.SidebarWidth = UiSettings.ClampSidebarWidth(settings.Ui.SidebarWidth);

        // 三页各自保存；null、重复或旧版不认识的卡片统一收口，缺项按当前目录恢复默认显示。
        settings.Ui.SeriesCards = [.. DetailLayout.Plan(EmbyItemType.Series, settings.Ui.SeriesCards)];
        settings.Ui.EpisodeCards = [.. DetailLayout.Plan(EmbyItemType.Episode, settings.Ui.EpisodeCards)];
        settings.Ui.MovieCards = [.. DetailLayout.Plan(EmbyItemType.Movie, settings.Ui.MovieCards)];
        settings.Ui.ControlBackgroundColor = HtmlColor.TryParse(settings.Ui.ControlBackgroundColor, out var controlColor)
            ? HtmlColor.Format(controlColor) : UiSettings.DefaultControlBackgroundColor;
        settings.Ui.BackdropColor = HtmlColor.TryParse(settings.Ui.BackdropColor, out var backdropColor)
            ? HtmlColor.Format(backdropColor) : UiSettings.DefaultBackdropColor;
        settings.Ui.ControlBackgroundOpacity = double.IsFinite(settings.Ui.ControlBackgroundOpacity)
            ? Math.Clamp(settings.Ui.ControlBackgroundOpacity, 0, 100) : 0;
        // 四项染色参数是百分比，0 与 100 都是有效档位；认不出来的数（手改、JSON 里写成字符串被当成默认除外）
        // 各回各的出厂值（2026-11-08 起四格不再共用一个数），而不是像浓度那样一律掉到 0 —— 对按钮那两格，
        // 0 会让质地整块消失，看起来像功能坏了；背景那两格的出厂本来就是 0/50。
        settings.Ui.ControlTintOpacity = Tint(settings.Ui.ControlTintOpacity, UiSettings.DefaultControlTintOpacity);
        settings.Ui.ControlTintLuminosityOpacity = Tint(settings.Ui.ControlTintLuminosityOpacity, UiSettings.DefaultControlTintLuminosityOpacity);
        settings.Ui.BackdropTintOpacity = Tint(settings.Ui.BackdropTintOpacity, UiSettings.DefaultBackdropTintOpacity);
        settings.Ui.BackdropTintLuminosityOpacity = Tint(settings.Ui.BackdropTintLuminosityOpacity, UiSettings.DefaultBackdropTintLuminosityOpacity);

        // 海报缓存的磁盘上限。范围和「MB 换字节」都在淘汰规则那一头（Emby.ImageCachePolicy），设置页那一行也读
        // 同一对常量 —— 一个比设置窄的框会显示一个文件里没有的数并在下次触碰时写回去，一个比设置宽的框会让人填进
        // 一个保存时被悄悄搬走的数。缺键（从旧版本升上来）读出来是 0，ClampMegabytes 把 0 当「按装机默认」。
        settings.Ui.ImageCacheMegabytes = Emby.ImageCachePolicy.ClampMegabytes(settings.Ui.ImageCacheMegabytes);

        // 轮播的四项（2026-09-13「新增在设置中设置轮播图要使用什么媒体，和要使用最近添加还是随机的还有数量
        // 的选项。还有封面的轮换的秒数」）。两个数夹进设置页那一行同样的范围 —— 常量都在 Emby.HomeCarousel
        // 上，三处同源；两个枚举存整数，认不出来的值拨回装机默认。
        settings.Ui.CarouselCount = Emby.HomeCarousel.ClampSlots(settings.Ui.CarouselCount);
        settings.Ui.CarouselSeconds = Math.Clamp(
            settings.Ui.CarouselSeconds, Emby.HomeCarousel.MinDwellSeconds, Emby.HomeCarousel.MaxDwellSeconds);
        if (!Enum.IsDefined(settings.Ui.CarouselSource)) settings.Ui.CarouselSource = Emby.CarouselSource.Recent;
        if (!Enum.IsDefined(settings.Ui.CarouselMedia)) settings.Ui.CarouselMedia = Emby.CarouselMediaType.All;
        // 轮播版式（2026-11-16「参考上图在设置中再添加一版轮播图」）。存整数，认不出来的值拨回 Full ——
        // 那是 2026-09-13 起一直有的整宽版式，也是缺键的旧设置文件读出来的那一档。
        if (!Enum.IsDefined(settings.Ui.CarouselLayout)) settings.Ui.CarouselLayout = Emby.CarouselLayout.Full;

        // 主页媒体库位置（设置 → 主页，2026-10-12 进设置、2026-10-16 挪进主页卡）。同样是存整数的枚举：认不出来的
        // 值拨回 Auto（装机默认，也是缺键的旧设置文件读出来的那一个），留着它屏上按哪一档走谁也说不清。
        if (!Enum.IsDefined(settings.Ui.HomeLibraryPlacement))
            settings.Ui.HomeLibraryPlacement = Emby.HomeLibraryPlacement.Auto;

        // 客户端封面预设无效时回到叠卡；不改变总开关或因为关闭而丢掉已选风格。
        settings.Ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.Normalize(settings.Ui.HomeLibraryCoverPreset);

        // 主题 id 不在目录里就写回默认那套，而不是留着一个认不出来的字符串：留着的话每次启动都要再判一次，
        // 而且设置里那个下拉框会显示成空的。这里换掉，用户下次保存就落盘成一个真的 id。
        settings.Ui.Theme = Theming.UiThemes.Resolve(settings.Ui.Theme).Id;

        // 选择模式（2026-11-16）：只认三个值，认不出来回深色（缺键旧文件的默认档）。
        settings.Ui.AppearanceMode = Theming.UiThemes.NormalizeMode(settings.Ui.AppearanceMode);
        settings.Ui.Appearance = settings.Ui.Appearance?.Normalize() ?? new();
        settings.Ui.Language = UiLanguages.Normalize(settings.Ui.Language);

        // 封面文字对齐（设置 → 界面，2026-11-28）：只认 center/left，认不出来回向左。缺键的旧文件也走这一档，
        // 与「向左对齐设为默认」之后的装机行为一致；此前的居中值仍按已存的选择保留，不替用户改。
        settings.Ui.CardCaptionAlignment = CardCaption.Normalize(settings.Ui.CardCaptionAlignment);

        // 代理服务器（设置 → 关于 → 网络，2026-11-18）：认得出的地址归一成 scheme://host:port，认不出的
        // 保留暂未写完整的值，用户可以继续编辑。消费者在地址无效或缺省时跟随系统代理。
        settings.Network.ProxyServer = ProxyEndpoint.Normalize(settings.Network.ProxyServer);

        // 记下来的窗口尺寸只做「不是垃圾数字」这一道校验，摆到哪块屏、要不要缩进工作区由
        // ScreenPlacement.Restore 在开窗那一刻定 —— 只有那时候才知道现在接着几块屏、各自多大。0 是
        // 「还没记过」，必须原样留着：夹成 400×300 就等于替用户宣布他拉过一个 400 宽的窗口。
        if (settings.Ui.WindowWidth != 0 || settings.Ui.WindowHeight != 0)
        {
            settings.Ui.WindowWidth = Math.Clamp(settings.Ui.WindowWidth, 400, 8000);
            settings.Ui.WindowHeight = Math.Clamp(settings.Ui.WindowHeight, 300, 8000);
        }

        settings.Playback.MarkWatchedPercent = Math.Clamp(settings.Playback.MarkWatchedPercent, 50, 100);
        // 国漫单独一档（用户令 2026-09-26），范围与全局那一档相同，见设置页那两行。
        settings.Playback.DonghuaMarkWatchedPercent = Math.Clamp(settings.Playback.DonghuaMarkWatchedPercent, 50, 100);

        settings.Playback.SeekForwardSeconds = Math.Clamp(settings.Playback.SeekForwardSeconds, 1, 600);
        settings.Playback.SeekBackwardSeconds = Math.Clamp(settings.Playback.SeekBackwardSeconds, 1, 600);
        settings.Playback.SeekForwardLongSeconds = Math.Clamp(settings.Playback.SeekForwardLongSeconds, 1, 600);
        settings.Playback.SeekBackwardLongSeconds = Math.Clamp(settings.Playback.SeekBackwardLongSeconds, 1, 600);
        settings.Playback.SeekBackwardHoldMultiplier = Math.Clamp(settings.Playback.SeekBackwardHoldMultiplier,
            PlaybackSettings.MinimumSeekHoldMultiplier, PlaybackSettings.MaximumSeekHoldMultiplier);
        settings.Playback.SeekForwardHoldMultiplier = Math.Clamp(settings.Playback.SeekForwardHoldMultiplier,
            PlaybackSettings.MinimumSeekHoldMultiplier, PlaybackSettings.MaximumSeekHoldMultiplier);
        settings.Playback.ResumeRewindSeconds = Math.Clamp(settings.Playback.ResumeRewindSeconds, 0, 120);
        settings.Playback.SubtitleBackOpacity = Math.Clamp(settings.Playback.SubtitleBackOpacity, 0, 100);
        settings.Playback.SubtitleScalePercent = Math.Clamp(settings.Playback.SubtitleScalePercent,
            PlaybackSettings.MinimumSubtitleScale, PlaybackSettings.MaximumSubtitleScale);

        // 截图画质（2026-10-11 用户令）：格式认不出回装机默认（候选目录里没有「不设置」——外置 mpv.exe 对
        // 认不出的格式值是拒绝起播；候选删掉 jxl/avif 后存过的值也从这里归回 png），几个数字夹进 mpv 自己的
        // 范围。范围常量与下发端（MpvBaseline.ScreenshotOptions.From）是同一套，存储端和下发端一个说法。
        settings.Mpv.ScreenshotFormat = MpvBaseline.ScreenshotOptions.NormalizeFormat(settings.Mpv.ScreenshotFormat);
        settings.Mpv.ScreenshotWebpQuality = Math.Clamp(settings.Mpv.ScreenshotWebpQuality,
            MpvBaseline.ScreenshotOptions.MinimumQuality, MpvBaseline.ScreenshotOptions.MaximumQuality);
        settings.Mpv.ScreenshotWebpCompression = Math.Clamp(settings.Mpv.ScreenshotWebpCompression,
            MpvBaseline.ScreenshotOptions.MinimumCompression, MpvBaseline.ScreenshotOptions.MaximumCompression);
        settings.Mpv.ScreenshotJpegQuality = Math.Clamp(settings.Mpv.ScreenshotJpegQuality,
            MpvBaseline.ScreenshotOptions.MinimumQuality, MpvBaseline.ScreenshotOptions.MaximumQuality);

        // The same rule the settings row applies as it is typed — see PlaybackSettings.ClampFontSize.
        settings.Playback.SubtitleFontSize = PlaybackSettings.ClampFontSize(settings.Playback.SubtitleFontSize);
        // 字幕加粗 is a bool now (v20) — nothing to clamp.
        // 网络缓冲两组四个数（v29）。范围常量与设置页那四行、下发端 NetworkBuffer 是同一套；0 或负数只是手改
        // 文件留下的越界值，夹回下限 —— 设置页上不存在 0，mpv 那一头也不需要「0 = 跟随默认」这个第三态。
        settings.Buffer.LanMegabytes = BufferSettings.ClampMegabytes(settings.Buffer.LanMegabytes);
        settings.Buffer.LanSeconds = BufferSettings.ClampSeconds(settings.Buffer.LanSeconds);
        settings.Buffer.WanMegabytes = BufferSettings.ClampMegabytes(settings.Buffer.WanMegabytes);
        settings.Buffer.WanSeconds = BufferSettings.ClampSeconds(settings.Buffer.WanSeconds);
        settings.Audio.DelayMilliseconds = Math.Clamp(settings.Audio.DelayMilliseconds, -5000, 5000);
        settings.Audio.Volume = Math.Clamp(settings.Audio.Volume, 0, AudioSettings.MaxVolume);

        // 显卡档位 is stored as a plain integer, so a hand-edited file can hold anything. Low rather than a
        // clamp to High: an unrecognised number means 「nobody chose」, and the cheap column is the safe
        // reading of that on a machine whose graphics nobody has vouched for.
        if (!Enum.IsDefined(settings.Shaders.Gpu)) settings.Shaders.Gpu = GpuTier.Low;

        if (!Enum.IsDefined(settings.Playback.SkipSections)) settings.Playback.SkipSections = SkipSectionMode.Ask;
        if (!Enum.IsDefined(settings.Playback.SubtitleMode)) settings.Playback.SubtitleMode = SubtitleMode.Always;

        // 媒体源排序（2026-09-24）。同上面两颗枚举一条规矩：手改的文件可能留下认不出来的整数，留着的话设置里
        // 那颗下拉不知道显示什么。拨回装机默认「新入库在前」—— 那也是这项设置出厂时的一切文件落到的档。
        if (!Enum.IsDefined(settings.Playback.MediaSourceOrder))
            settings.Playback.MediaSourceOrder = Emby.MediaSourceOrder.NewestFirst;

        settings.Playback.AudioLanguages = TrackLanguagePriority.CleanList(settings.Playback.AudioLanguages);
        settings.Playback.SubtitleLanguages = TrackLanguagePriority.CleanList(settings.Playback.SubtitleLanguages);
        settings.Playback.SubtitleTitleRules = CleanKeywordRules(settings.Playback.SubtitleTitleRules);
        settings.Playback.VideoFileRules = CleanKeywordRules(settings.Playback.VideoFileRules);
        settings.Playback.AudioFormatRules = CleanKeywordRules(settings.Playback.AudioFormatRules);
        settings.Audio.PassthroughCodecs = CleanCodecs(settings.Audio.PassthroughCodecs);

        // Every one of these reaches mpv as an option value, and mpv exits rather than plays when it
        // does not understand one. A hand-edited file may only pick from the lists the page offers.
        // 画质预设没有「不设置」档，首项 default 表示不套用预设。
        settings.Video.QualityPreset = Choice(MpvOutputOptions.QualityPresets, settings.Video.QualityPreset,
            MpvOutputOptions.QualityPresets[0].Value);
        settings.Video.Renderer = Choice(MpvOutputOptions.Renderers, settings.Video.Renderer);
        settings.Video.GpuApi = Choice(MpvOutputOptions.GpuApis, settings.Video.GpuApi);
        // 原「不指定」与关闭都是软解；合并后旧空值/未知值仍保持软解，并能在下拉中正确选中。
        settings.Video.HardwareDecoding = Choice(MpvOutputOptions.HardwareDecoders, settings.Video.HardwareDecoding, "no");
        settings.Video.OutputLevels = Choice(MpvOutputOptions.OutputLevels, settings.Video.OutputLevels);
        settings.Video.VideoSync = Choice(MpvOutputOptions.VideoSync, settings.Video.VideoSync);

        // 插值算法没有「不设置」档；未知值及精简时移除的 Catmull-Rom / Spline36 / Lanczos
        // 统一回到首项 oversample，保证旧设置、导入和播放与当前下拉选择一致。
        settings.Video.Tscale = Choice(MpvOutputOptions.InterpolationKernels, settings.Video.Tscale,
            MpvOutputOptions.InterpolationKernels[0].Value);

        // 补帧（2026-10-26）。和上面那两颗枚举同一条规矩：手改的文件可能留下认不出来的整数，留着的话设置页
        // 那颗下拉不知道显示什么 —— 模式回「关闭」、质量回「均衡」，都是这张卡出厂时的那一档。帧率夹回
        // 设置页那一对常量，用的是下发端同一个 ClampFps，存储与下发不会各说各话。
        settings.Mpv.SvpVapourSynthPath = TypedPath.Clean(settings.Mpv.SvpVapourSynthPath ?? "");

        if (!Enum.IsDefined(settings.Video.FrameInterpolationMode))
            settings.Video.FrameInterpolationMode = FrameInterpolationMode.Off;
        if (!Enum.IsDefined(settings.Video.FrameInterpolationQuality))
            settings.Video.FrameInterpolationQuality = FrameInterpolationQuality.Balanced;
        settings.Video.FrameInterpolationFps = FrameInterpolationOptions.ClampFps(settings.Video.FrameInterpolationFps);

        // 插值关闭阈值。0 是旧文件缺键（这个键 2026-09-10 才有），读成装机默认 120 —— 缺键升级的人行为一个数
        // 都不许变；其余夹回范围，上下限和设置页那一行是同一对常量（同图片缓存上限那条规矩）。
        settings.Video.HighRefreshRateLimitHz = settings.Video.HighRefreshRateLimitHz <= 0
            ? VideoSettings.DefaultHighRefreshRateLimitHz
            : Math.Clamp(settings.Video.HighRefreshRateLimitHz,
                VideoSettings.MinimumHighRefreshRateLimitHz, VideoSettings.MaximumHighRefreshRateLimitHz);
        settings.Video.Dither = Choice(MpvOutputOptions.Dithers, settings.Video.Dither);
        settings.Video.Deband = Choice(MpvOutputOptions.DebandModes, settings.Video.Deband);
        settings.Video.HdrMode = Choice(MpvOutputOptions.HdrModes, settings.Video.HdrMode);
        settings.Video.DeinterlaceMode = Choice(MpvOutputOptions.DeinterlaceModes, settings.Video.DeinterlaceMode, "no");
        settings.Video.DitherDepth = Choice(MpvOutputOptions.DitherDepths, settings.Video.DitherDepth, "auto");
        settings.Video.DebandStrength = Choice(MpvOutputOptions.DebandStrengths, settings.Video.DebandStrength, "low");
        settings.Video.ToneMapping = Choice(HdrOptions.ToneMappings, settings.Video.ToneMapping);
        settings.Video.HdrComputePeak = Choice(HdrOptions.PeakDetection, settings.Video.HdrComputePeak);
        settings.Video.HdrPeakNits = HdrOptions.ClampNits(settings.Video.HdrPeakNits);
        settings.Video.HdrReferenceWhiteNits = HdrOptions.ClampNits(settings.Video.HdrReferenceWhiteNits);
        settings.Video.HdrSubtitleNits = HdrOptions.ClampNits(settings.Video.HdrSubtitleNits);
        settings.Video.HdrImageSubtitleNits = HdrOptions.ClampNits(settings.Video.HdrImageSubtitleNits);
        settings.Video.HdrContrastRecovery = HdrOptions.Clamp(settings.Video.HdrContrastRecovery, 0, 2);
        settings.Audio.Channels = Choice(MpvOutputOptions.Channels, settings.Audio.Channels);
        settings.Audio.DynamicRange = Choice(MpvOutputOptions.DynamicRange, settings.Audio.DynamicRange);
        settings.Audio.VolumeNormalize = Choice(MpvOutputOptions.VolumeNormalizers, settings.Audio.VolumeNormalize);

        // 音频输出设备没有目录可比（存的是一串 GUID），可 mpv 自己那一项 auto 要归到空串上。设置里那一行提供的是
        // 「跟随系统默认设备」，存的就是空串，而 auto 已经不在下拉里了（AudioDeviceCatalogue.Selectable）——
        // 留着它的话这一行会走 Options 的「设置文件中的值」兜底分支，显示成「auto（设置文件中的值，这台机器上没
        // 找到）」，一句不实的话：auto 恰恰是永远找得到的那一个。0.0.1 那个版本的下拉里还并排放着英文的
        // 「Autoselect device」，点过它的设置文件里就存着这个值，所以这不是假想的状态。
        // JSON 的 null 也要拦：反序列化照单收下（string 属性允许 null），可下游 Device.Trim 会空引用，
        // 两端后端全都播不了（独立审查 2026-10-04）。空串就是「跟随系统默认」，null 归一过去。
        settings.Audio.Device = (settings.Audio.Device ?? "").Trim() is { Length: > 0 } trimmed
            ? string.Equals(trimmed, AudioDeviceCatalogue.AutoDevice, StringComparison.OrdinalIgnoreCase) ? "" : trimmed
            : "";
        settings.Playback.SubtitleCodepage = Choice(MpvOutputOptions.SubtitleCodepages, settings.Playback.SubtitleCodepage);
        settings.Playback.SubtitleAssOverride = Choice(MpvOutputOptions.SubtitleStyleScopes, settings.Playback.SubtitleAssOverride);

        // The three 字幕颜色 rows take any #RRGGBB since the HTML 颜色选择器 replaced their short preset
        // lists — the catalogue check below would have thrown away every colour that was not one of the
        // six presets, including the shipped white. A value that does not parse falls back to 「不设置」.
        settings.Playback.SubtitleColor = Rgb(settings.Playback.SubtitleColor);
        settings.Playback.SubtitleBorderColor = Rgb(settings.Playback.SubtitleBorderColor);
        settings.Playback.SubtitleBackColor = Rgb(settings.Playback.SubtitleBackColor);
        settings.Playback.SubtitleBorderSize = MpvOutputOptions.ClampSubtitleUnit(settings.Playback.SubtitleBorderSize);
        settings.Playback.SubtitleShadowOffset = MpvOutputOptions.ClampSubtitleUnit(settings.Playback.SubtitleShadowOffset);
        settings.Playback.SubtitleBackStyle = Choice(MpvOutputOptions.SubtitleBackStyles, settings.Playback.SubtitleBackStyle);

        // A hand-picked 档位 that this table no longer has would silently mean 「按自动挑」 anyway, but going
        // through here makes it so on the next save as well, and keeps the settings dropdown from showing a
        // selection nothing matches.
        settings.Shaders.ManualGroup = Chain(settings.Shaders.ManualGroup, settings.Shaders.Gpu);

        // 字幕字体 is a family name for mpv; a v3 file may still hold the path of a font file here.
        settings.Playback.SubtitleFontFamily = ResolveFontFamily(settings.Playback.SubtitleFontFamily);

        // 快捷键：认不出的动作 Id、解析不了的写法，都清掉并把写法规范化 —— 和上面
        // 每一项都被夹进合法范围是同一条规矩，手改的设置文件也拦得住。
        settings.Shortcuts.Bindings = ShortcutCatalog.Clean(settings.Shortcuts.Bindings);
        settings.Danmaku ??= new DanmakuSettings();
        settings.Danmaku.Normalize();
        settings.SubtitleTranslation ??= new SubtitleTranslationSettings();
        settings.SubtitleTranslation.Normalize();

        foreach (var server in settings.Servers)
        {
            server.Name = string.IsNullOrWhiteSpace(server.Name) ? "Emby 服务器" : server.Name.Trim();
            server.Url = server.Url.Trim();
        }

        // Keep the remembered pair consistent: the remembered account has to live on
        // the remembered server, or the login page opens on a mismatched selection.
        if (settings.LastAccountId is not null && settings.FindServer(settings.LastServerId)?.FindAccount(settings.LastAccountId) is null)
        {
            var owner = settings.Servers.FirstOrDefault(server => server.FindAccount(settings.LastAccountId) is not null);
            if (owner is not null) settings.LastServerId = owner.Id;
            else settings.LastAccountId = null;
        }

        if (settings.FindServer(settings.LastServerId) is null)
        {
            settings.LastServerId = settings.Servers.FirstOrDefault()?.Id;
            settings.LastAccountId = settings.ResolveLastAccount()?.Id;
        }

        return settings;

        // 染色参数是百分比，0/100 都是有效档位；认不出来的数回到该字段自己的出厂值，不一律落到 0。
        static double Tint(double value, double fallback) => double.IsFinite(value)
            ? Math.Clamp(value, 0, 100) : fallback;
    }

    private static AppSettings DeserializeCurrent(JsonElement root) =>
        root.Deserialize<AppSettings>(SettingsSerializer.ReadOptions) ?? throw new JsonException();

    private static AppSettings ReadForStartup(JsonElement root)
    {
        JsonObject? repaired = null;
        while (true)
        {
            try
            {
                return repaired is null
                    ? DeserializeCurrent(root)
                    : repaired.Deserialize<AppSettings>(SettingsSerializer.ReadOptions) ?? NewDefaults();
            }
            catch (JsonException error) when (error.Path?.Split('.') is ["$", var ui, var field, ..] path
                && ui.Equals(nameof(AppSettings.Ui), StringComparison.OrdinalIgnoreCase)
                && (field.Equals(nameof(UiSettings.Appearance), StringComparison.OrdinalIgnoreCase)
                    || field.Equals(nameof(UiSettings.AppearanceMode), StringComparison.OrdinalIgnoreCase)
                    || field.Equals(nameof(UiSettings.AnimationLevel), StringComparison.OrdinalIgnoreCase)
                    || field.Equals(nameof(UiSettings.GpuAnimationsEnabled), StringComparison.OrdinalIgnoreCase)
                    || field.Equals(nameof(UiSettings.UiAnimationHardwareAcceleration), StringComparison.OrdinalIgnoreCase)
                    || field.Equals(nameof(UiSettings.AnimationsEnabled), StringComparison.OrdinalIgnoreCase)
                        && HasValidAnimationLevel(root, ui)))
            {
                // 只在普通启动移除损坏字段后重读。旧开关损坏时必须有有效新档位才能忽略它。
                repaired ??= JsonObject.Create(root)!;
                JsonNode? parent = repaired;
                for (var i = 1; i < path.Length - 1; i++) parent = parent?[path[i]];
                if (parent is not JsonObject fields || !fields.Remove(path[^1])) throw;
                // 唯一字段损坏的档位视为缺失，继续由共用档补齐。
                if (path.Length == 5 && fields.Count == 0) fields.Parent!.AsObject().Remove(path[3]);
            }
        }

        static bool HasValidAnimationLevel(JsonElement root, string section) =>
            TryField(root, section, out var ui) && ui.ValueKind == JsonValueKind.Object
            && ui.EnumerateObject().Any(field => field.Name.Equals(nameof(UiSettings.AnimationLevel), StringComparison.OrdinalIgnoreCase)
                && field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out var level)
                && Enum.IsDefined((UiAnimationLevel)level));
    }

    /// <summary>
    /// Carries the v2 track-language settings over: the <c>&gt;</c>-separated subtitle priority string
    /// becomes the ordered list, the audio priority string becomes the audio list, and 「优先强制字幕」 becomes
    /// the forced-only mode.
    /// <para>
    /// The audio side used to keep only its first language, because v3 through v9 had a single slot for it.
    /// v10 made it a list again, so a v2 file's whole priority string now survives — which is what it always
    /// meant.
    /// </para>
    /// </summary>
    private static void UpgradeTrackLanguages(AppSettings settings, JsonElement root)
    {
        if (!TryField(root, "Playback", out var playback) || playback.ValueKind != JsonValueKind.Object) return;

        var subtitles = Tokens(ReadString(playback, "SubtitleLanguagePriority"));
        if (subtitles.Count == 0) subtitles = Tokens(ReadString(playback, "PreferredSubtitleLanguage"));
        if (subtitles.Count > 0) settings.Playback.SubtitleLanguages = subtitles;

        var audio = Tokens(ReadString(playback, "PreferredAudioLanguage"));
        if (audio.Count == 0) audio = Tokens(ReadString(playback, "AudioLanguagePriority"));
        if (audio.Count > 0) settings.Playback.AudioLanguages = audio;

        if (ReadBool(playback, "PreferForcedSubtitles") == true) settings.Playback.SubtitleMode = SubtitleMode.ForcedOnly;
    }

    /// <summary>
    /// v4 took over from the user's mpv.conf. Every setting a v3 file left at 「不设置」 is filled in
    /// with what that config used to supply, so the picture on screen after the upgrade is the one
    /// from before it. Anything the user had actually chosen is left alone: an explicit value always
    /// beat mpv.conf anyway, so it is already what they are seeing.
    /// <para>
    /// input.conf needs no migration at all. The embedded player has always run with
    /// <c>input-default-bindings=no</c> and the bundled libmpv is built without Lua, so none of those
    /// bindings or their uosc scripts were ever loaded — the file only ever applied to an mpv the user
    /// launched themselves, which is untouched by any of this.
    /// </para>
    /// </summary>
    private static void UpgradeToSelfContainedConfig(AppSettings settings, JsonElement root)
    {
        var video = settings.Video;
        Fill(value => video.Renderer = value, video.Renderer, "gpu-next");
        Fill(value => video.GpuApi = value, video.GpuApi, "d3d11");
        Fill(value => video.Dither = value, video.Dither, "fruit");
        Fill(value => video.Deband = value, video.Deband, MpvOutputOptions.Auto);
        Fill(value => video.HdrMode = value, video.HdrMode, "tonemap");

        var playback = settings.Playback;

        // 字幕编码 is deliberately not filled in here, and it is the one field of this list that is not:
        // mpv.conf did say gb18030, and v11 below is the step that says that value was wrong. Filling it
        // in only to clear it two steps later would leave a reader tracing a dance with no net effect.
        Fill(value => playback.SubtitleColor = value, playback.SubtitleColor, "#FFFFFF");
        Fill(value => playback.SubtitleBorderSize = value, playback.SubtitleBorderSize, "0.5");
        Fill(value => playback.SubtitleBorderColor = value, playback.SubtitleBorderColor, "#000000");
        Fill(value => playback.SubtitleShadowOffset = value, playback.SubtitleShadowOffset, "0.5");
        if (playback.SubtitleFontSize == 0) playback.SubtitleFontSize = 50;

        if (!TryField(root, "Playback", out var stored) || stored.ValueKind != JsonValueKind.Object) return;

        // 加粗 is no longer a field here: from v18 the 字重 is decided in the version step, where a pre-v13
        // file (this legacy path is one) always lands on 常规 — the same end state v13 forced 加粗 to.

        // 字幕字体 used to be the path of a font file, which mpv silently ignored.
        if (ReadString(stored, "SubtitleFontPath") is { Length: > 0 } fontPath)
            playback.SubtitleFontFamily = FontFamilies.FromFileName(fontPath) ?? FontFamilies.Default;

        static void Fill(Action<string> set, string current, string replacement)
        {
            if (string.IsNullOrWhiteSpace(current)) set(replacement);
        }
    }

    /// <summary>A v2 priority string as canonical language names, in order and without duplicates.</summary>
    private static List<string> Tokens(string? priority) => TrackLanguagePriority.ParseList(priority);

    /// <summary>Passthrough is a fixed set of codec names; anything else would be a fatal mpv option.</summary>
    private static List<string> CleanCodecs(List<string>? codecs)
    {
        var cleaned = new List<string>(codecs?.Count ?? 0);
        foreach (var choice in MpvOutputOptions.PassthroughCodecs)
        {
            if (codecs?.Contains(choice.Value, StringComparer.OrdinalIgnoreCase) == true) cleaned.Add(choice.Value);
        }

        return cleaned;
    }

    /// <summary>
    /// 关键词规则去空去重：修掉词两头的空白、丢掉空词，同一个词只留第一条（大小写不敏感），认不出来的态度落回默认。
    /// 手改的文件可能写重词或空词；设置页那两张表（字幕标题、视频文件名）也从这儿过一遍，存回去的就是屏上看到的样子。
    /// </summary>
    private static List<KeywordRule> CleanKeywordRules(List<KeywordRule>? rules)
    {
        var cleaned = new List<KeywordRule>(rules?.Count ?? 0);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules ?? [])
        {
            var term = (rule?.Term ?? "").Trim();
            if (term.Length == 0 || !seen.Add(term)) continue;
            var state = Enum.IsDefined(rule!.State) ? rule.State : TitlePreference.Neutral;
            cleaned.Add(new KeywordRule(term, state));
        }

        return cleaned;
    }

    /// <summary>返回目录中的规范拼写。空白或未知值按该项回退，未指定时为「不设置」。</summary>
    private static string Choice(IReadOnlyList<MpvChoice> choices, string? value, string fallback = "")
    {
        var trimmed = (value ?? "").Trim();
        if (trimmed.Length == 0) return fallback;

        foreach (var choice in choices)
        {
            if (string.Equals(choice.Value, trimmed, StringComparison.OrdinalIgnoreCase)) return choice.Value;
        }
        return fallback;
    }

    /// <summary>
    /// A stored 字幕颜色 as the <c>#RRGGBB</c> the picker writes, or 「不设置」 when it is not one.
    /// <para>
    /// A file written before 2026-09-05 can hold 「无背景」 here (the string "none"), which the old preset
    /// list carried and the picker does not: it fails this parse and lands on 「不设置」, and 底板 is off by
    /// default, so what that choice was really asking for — no plate — is what it still gets.
    /// </para>
    /// </summary>
    private static string Rgb(string? value) =>
        HtmlColor.TryParse(value, out var rgb) ? HtmlColor.Format(rgb) : "";

    /// <summary>
    /// A 着色器档位 id the shipped table actually has, or the empty string. Empty means 「自动按放大倍数挑」 —
    /// a real choice, and the one every install starts on, so it is never replaced by a fallback.
    /// </summary>
    private static string Chain(string? value, GpuTier gpu)
    {
        var trimmed = (value ?? "").Trim();
        if (trimmed.Length == 0) return "";

        return ShaderGroupCatalog.Find(trimmed, gpu)?.Id ?? "";
    }

    /// <summary>
    /// 字幕字体 as something mpv can look up. Empty falls back to the shipped default; a leftover font
    /// file path is mapped to the family it stands for; anything else is taken at its word, because a
    /// family this table has never heard of may still be installed.
    /// </summary>
    private static string ResolveFontFamily(string? value)
    {
        var trimmed = (value ?? "").Trim();
        if (trimmed.Length == 0) return FontFamilies.Default;

        var looksLikeFile = trimmed.Contains('\\') || trimmed.Contains('/')
            || trimmed.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith(".otf", StringComparison.OrdinalIgnoreCase);

        return looksLikeFile ? FontFamilies.FromFileName(trimmed) ?? FontFamilies.Default : trimmed;
    }

    /// <summary>
    /// v1 kept the signed-in server/user at the document root and, in later builds, also
    /// a <c>Servers</c> array. Prefer the array when present, otherwise synthesise one
    /// profile from the flat fields so the user does not have to re-enter anything.
    /// </summary>
    private static AppSettings ReadLegacy(JsonElement root, ISecretProtector protector)
    {
        var settings = new AppSettings
        {
            LastServerId = ReadString(root, "LastServerId"),
            LastAccountId = ReadString(root, "LastAccountId")
        };

        settings.Mpv.ExecutablePath = ReadString(root, "MpvPath") ?? settings.Mpv.ExecutablePath;
        // v1's MpvConfigPath / InputConfigPath are deliberately dropped: the client no longer reads
        // either file, so carrying the paths forward would only preserve a setting nothing consults.

        if (TryField(root, "Servers", out var servers) && servers.ValueKind == JsonValueKind.Array && servers.GetArrayLength() > 0)
        {
            foreach (var element in servers.EnumerateArray())
            {
                settings.Servers.Add(ReadLegacyServer(element, protector));
            }
        }
        else
        {
            var server = new ServerProfile
            {
                Name = ServerProfile.MigratedName,
                Url = ReadString(root, "ServerUrl") ?? "http://localhost:8096"
            };

            var username = ReadString(root, "Username");
            if (!string.IsNullOrWhiteSpace(username))
            {
                server.Accounts.Add(new AccountProfile
                {
                    Username = username.Trim(),
                    UserId = ReadString(root, "UserId") ?? "",
                    ProtectedAccessToken = ProtectPlainText(protector, ReadString(root, "AccessToken"))
                });
            }

            settings.Servers.Add(server);
        }

        settings.LastServerId ??= settings.Servers.FirstOrDefault()?.Id;
        settings.LastAccountId ??= settings.Servers.FirstOrDefault()?.Accounts.FirstOrDefault()?.Id;
        return settings;
    }

    private static ServerProfile ReadLegacyServer(JsonElement element, ISecretProtector protector)
    {
        var server = new ServerProfile
        {
            Name = ReadString(element, "Name") ?? "Emby 服务器",
            Url = ReadString(element, "Url") ?? "http://localhost:8096"
        };

        if (ReadString(element, "Id") is { Length: > 0 } id) server.Id = id;

        if (!TryField(element, "Accounts", out var accounts) || accounts.ValueKind != JsonValueKind.Array)
            return server;

        foreach (var item in accounts.EnumerateArray())
        {
            var account = new AccountProfile
            {
                Username = ReadString(item, "Username") ?? "",
                UserId = ReadString(item, "UserId") ?? "",
                // v1 already wrapped the password with the same DPAPI entropy, so it carries over as-is.
                ProtectedPassword = ReadString(item, "ProtectedPassword") ?? "",
                ProtectedAccessToken = ProtectPlainText(protector, ReadString(item, "AccessToken"))
            };

            if (ReadString(item, "Id") is { Length: > 0 } accountId) account.Id = accountId;
            account.RememberPassword = account.ProtectedPassword.Length > 0;
            server.Accounts.Add(account);
        }

        return server;
    }

    private static string ProtectPlainText(ISecretProtector protector, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        try
        {
            if (protector.Protect(value) is { Length: > 0 } cipher) return cipher;
        }
        catch (Exception)
        {
            // A protector's error can include the input. Only the fixed recovery message may escape.
            throw new LegacySettingsProtectionException();
        }
        throw new LegacySettingsProtectionException();
    }

    internal static int? ReadSchemaVersion(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        int? version = null;
        var invalid = false;
        foreach (var property in root.EnumerateObject())
        {
            if (!property.Name.Equals(nameof(AppSettings.SchemaVersion), StringComparison.OrdinalIgnoreCase)) continue;
            if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out var number) || number < 1)
            {
                invalid = true;
                continue;
            }
            // 任一新版本声明都必须触发防覆盖，即使另有同名旧值或错型值。
            if (number > AppSettings.CurrentSchemaVersion) return number;
            if (version.HasValue && version != number) invalid = true;
            version = number;
        }
        if (invalid) return null;
        if (version is >= 2) return version;

        // 只有旧式扁平字段或旧服务器列表可以省略版本。现代文档不能按 v1 丢弃整组偏好。
        if (root.EnumerateObject().Any(p => ModernSections.Contains(p.Name) && !IsEmptySection(p.Value))) return null;
        return version ?? (TryField(root, "ServerUrl", out _) || TryField(root, "MpvPath", out _)
            || TryField(root, "Username", out _) || TryField(root, "Servers", out _) ? 1 : null);
    }

    private static bool IsEmptySection(JsonElement value) => value.ValueKind == JsonValueKind.Null
        || value.ValueKind == JsonValueKind.Object && !value.EnumerateObject().Any();

    private static readonly HashSet<string> ModernSections = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(AppSettings.DeviceId), nameof(AppSettings.Mpv), nameof(AppSettings.Playback), nameof(AppSettings.Video),
        nameof(AppSettings.Buffer), nameof(AppSettings.Audio), nameof(AppSettings.Shaders), nameof(AppSettings.Ui),
        nameof(AppSettings.Trailer), nameof(AppSettings.Network), nameof(AppSettings.Shortcuts), nameof(AppSettings.Danmaku),
        nameof(AppSettings.SubtitleTranslation), nameof(AppSettings.MoviePilot), nameof(AppSettings.AggregateMode), "LocalMedia"
    };

    // 与反序列化一致，大小写不敏感，最后一个同名属性生效。版本号另行检查冲突。
    private static bool TryField(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        foreach (var property in element.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) value = property.Value;
        return value.ValueKind != JsonValueKind.Undefined;
    }

    private static string? ReadString(JsonElement element, string name) =>
        TryField(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? ReadInt(JsonElement element, string name) =>
        TryField(element, name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;

    private static bool? ReadBool(JsonElement element, string name) =>
        TryField(element, name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
}

internal sealed class LegacySettingsProtectionException()
    : IOException("无法加密旧版设置中的访问令牌，原文件已保留");
