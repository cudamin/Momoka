using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class DanmakuTests
{
    private const string Search = """{"success":true,"errorCode":0,"animes":[{"animeId":23,"animeTitle":"测试作品","startDate":"2024-04-07","episodes":[{"episodeId":230001,"episodeTitle":"第1话"},{"episodeId":230002,"episodeTitle":"第2话"}]}]}""";
    private const string Comments = """{"count":3,"comments":[{"p":"12.5,1,16777215,user","m":"滚动测试"},{"p":"1,5,255,user","m":"顶部测试"},{"p":"2,4,16777215,user","m":"底部测试"}]}""";

    internal static void Register()
    {
#if DANMAKU_HEAT_RENDERING_FIXTURE
        DanmakuHeatRenderingTests.Register();
#endif
        Test("弹幕：新建、旧配置缺字段和恢复外观的默认速度为1，显式0.6仍保留", () =>
        {
            var defaults = new DanmakuSettings();
            Assert.Equal(1d, defaults.Speed);
            var missing = JsonSerializer.Deserialize<DanmakuSettings>("{}")!;
            missing.Normalize();
            Assert.Equal(1d, missing.Speed);
            using var defaultOptions = JsonDocument.Parse(MpvDanmaku.RenderOptions(missing, 0));
            Assert.Equal(1d, defaultOptions.RootElement.GetProperty("speed").GetDouble());

            var saved = JsonSerializer.Deserialize<DanmakuSettings>("""{"Speed":0.6}""")!;
            saved.Normalize();
            Assert.Equal(0.6, saved.Speed);
            using var savedOptions = JsonDocument.Parse(MpvDanmaku.RenderOptions(saved, 0));
            Assert.Equal(0.6, savedOptions.RootElement.GetProperty("speed").GetDouble());
            saved.RestoreAppearance();
            Assert.Equal(1d, saved.Speed);
            using var restoredOptions = JsonDocument.Parse(MpvDanmaku.RenderOptions(saved, 0));
            Assert.Equal(1d, restoredOptions.RootElement.GetProperty("speed").GetDouble());
        });

        Test("弹幕：新建和旧配置缺字段使用80%、微软雅黑半粗和重墨", () =>
        {
            var missing = JsonSerializer.Deserialize<DanmakuSettings>("{}")!;
            missing.Normalize();
            foreach (var settings in new[] { new DanmakuSettings(), missing })
            {
                using var options = JsonDocument.Parse(MpvDanmaku.RenderOptions(settings, 0));
                Assert.Equal(80d, options.RootElement.GetProperty("opacity").GetDouble());
                Assert.Equal("Microsoft YaHei Semibold", options.RootElement.GetProperty("fontFamily").GetString());
                Assert.False(options.RootElement.GetProperty("bold").GetBoolean());
                Assert.Equal(1, options.RootElement.GetProperty("borderStyle").GetInt32());
            }
        });

        Test("弹幕：显式保存的70%、常规微软雅黑和三种描边仍原样下发", () =>
        {
            for (var style = 0; style <= 2; style++)
            {
                var saved = JsonSerializer.Deserialize<DanmakuSettings>(
                    $$"""{"Opacity":70,"FontFamily":"Microsoft YaHei","BorderStyle":{{style}}}""")!;
                saved.Normalize();
                using var options = JsonDocument.Parse(MpvDanmaku.RenderOptions(saved, 0));
                Assert.Equal(70d, options.RootElement.GetProperty("opacity").GetDouble());
                Assert.Equal("Microsoft YaHei", options.RootElement.GetProperty("fontFamily").GetString());
                Assert.Equal(style, options.RootElement.GetProperty("borderStyle").GetInt32());
            }
        });

        Test("弹幕：新增外观字段从旧配置补齐，非法字体和档位不能进入渲染", () =>
        {
            var settings = JsonSerializer.Deserialize<DanmakuSettings>("""{"FontFamily":"bad\\\\font{tag}","BorderStyle":99,"DensityMode":-1}""")!;
            settings.Normalize();
            var json = JsonSerializer.SerializeToElement(settings);
            Assert.True(json.TryGetProperty("ScaleWithWindow", out var scale), "缺少随窗口缩放偏好");
            Assert.True(scale.GetBoolean());
            Assert.True(json.GetProperty("PreventOverlap").GetBoolean());
            Assert.True(json.GetProperty("SpeedSyncPlayback").GetBoolean());
            Assert.True(json.GetProperty("ShowHeatmap").GetBoolean());
            Assert.Equal("Microsoft YaHei Semibold", json.GetProperty("FontFamily").GetString());
            Assert.Equal(1, json.GetProperty("BorderStyle").GetInt32());
            Assert.Equal(0, json.GetProperty("DensityMode").GetInt32());
        });

        Test("弹幕：播放会话的时序归属随外观消息下发，普通会话默认不保留", () =>
        {
            var settings = new DanmakuSettings();
            using var ordinary = JsonDocument.Parse(MpvDanmaku.RenderOptions(settings, 0));
            Assert.False(ordinary.RootElement.GetProperty("preserveVideoSync").GetBoolean());
            Assert.False(ordinary.RootElement.GetProperty("windowFormBig").GetBoolean());
            Assert.Equal(0, ordinary.RootElement.GetProperty("monitorHeight").GetInt32());
            Assert.Equal(0L, ordinary.RootElement.GetProperty("windowRevision").GetInt64());
            using var svp = JsonDocument.Parse(MpvDanmaku.RenderOptions(settings, 0, preserveVideoSync: true));
            Assert.True(svp.RootElement.GetProperty("preserveVideoSync").GetBoolean());
            Assert.Equal(1d, svp.RootElement.GetProperty("speed").GetDouble());
            using var fullscreen = JsonDocument.Parse(MpvDanmaku.RenderOptions(settings, 0,
                preserveVideoSync: true, windowFormBig: true, monitorHeight: 1440, windowRevision: 2));
            Assert.True(fullscreen.RootElement.GetProperty("windowFormBig").GetBoolean());
            Assert.Equal(1440, fullscreen.RootElement.GetProperty("monitorHeight").GetInt32());
            Assert.Equal(2L, fullscreen.RootElement.GetProperty("windowRevision").GetInt64());
            using var fourK = JsonDocument.Parse(MpvDanmaku.RenderOptions(settings, 0, monitorHeight: 2160));
            Assert.Equal(2160, fourK.RootElement.GetProperty("monitorHeight").GetInt32());
        });

        Test("弹幕：字号缩放说明按显示器分辨率等比换算，旧配置和恢复外观沿用字号设置", () =>
        {
            var legacy = JsonSerializer.Deserialize<DanmakuSettings>("{}")!;
            legacy.Normalize();
            Assert.Equal(36d, legacy.FontSize);
            Assert.True(legacy.ScaleWithWindow);
            var settings = JsonSerializer.Deserialize<DanmakuSettings>("""{"FontSize":42,"ScaleWithWindow":false}""")!;
            settings.Normalize();
            using var fixedOptions = JsonDocument.Parse(MpvDanmaku.RenderOptions(settings, 0));
            Assert.Equal(42d, fixedOptions.RootElement.GetProperty("fontSize").GetDouble());
            Assert.False(fixedOptions.RootElement.GetProperty("scaleWithWindow").GetBoolean());
            settings.RestoreAppearance();
            Assert.Equal(36d, settings.FontSize);
            Assert.True(settings.ScaleWithWindow);

            var root = RepositoryRoot();
            var guide = File.ReadAllText(Path.Combine(root, "docs", "弹幕与快捷键.md"));
            Assert.Contains("字号随播放窗口所在显示器的分辨率等比换算", guide);
            Assert.Contains("1080p、1440p、4K 等屏幕都会自动适配", guide);
            Assert.Contains("普通窗口、最大化与全屏共用", guide);
            Assert.Contains("直接使用设置中的字号作为物理像素值", guide);
            Assert.DoesNotContain("以 2560×1440 显示器为字号基准", guide);
        });

        Test("弹幕：全屏缩放修复后的随包脚本摘要与固定批准清单一致", () =>
        {
            var root = RepositoryRoot();
            var scriptPath = Path.Combine(root, "assets", "mpv-ui", "scripts", "momoka_danmaku.lua");
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(
                root, "assets", "mpv-runtime", "approved-payload.json")));
            var entry = manifest.RootElement.GetProperty("files").EnumerateArray()
                .Single(file => file.GetProperty("path").GetString() == MpvDanmaku.ScriptRelativePath.Replace('\\', '/'));
            var bytes = File.ReadAllBytes(scriptPath);
            Assert.Equal(bytes.Length, entry.GetProperty("size").GetInt32());
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), entry.GetProperty("sha256").GetString());
        });

        Test("弹幕：只恢复显示外观，来源、启用、匹配和屏蔽词不改变", () =>
        {
            var settings = JsonSerializer.Deserialize<DanmakuSettings>("""{"Enabled":true,"Show":false,"Source":1,"DanmuApiBaseUrl":"http://127.0.0.1:9321","ProtectedDanmuApiToken":"cipher","AutoMatch":false,"BlockedWords":"spoiler","Opacity":20,"Bold":true,"FontFamily":"Arial","BorderStyle":2,"DensityMode":2}""")!;
            var restore = typeof(DanmakuSettings).GetMethod("RestoreAppearance");
            Assert.True(restore is not null, "缺少仅恢复外观的操作");
            restore!.Invoke(settings, null);
            var json = JsonSerializer.SerializeToElement(settings);
            Assert.True(settings.Enabled);
            Assert.False(settings.Show);
            Assert.False(settings.AutoMatch);
            Assert.Equal("spoiler", settings.BlockedWords);
            Assert.Equal("http://127.0.0.1:9321", settings.DanmuApiBaseUrl);
            Assert.Equal("cipher", settings.ProtectedDanmuApiToken);
            using var options = JsonDocument.Parse(MpvDanmaku.RenderOptions(settings, 0));
            Assert.Equal(80d, options.RootElement.GetProperty("opacity").GetDouble());
            Assert.False(options.RootElement.GetProperty("bold").GetBoolean());
            Assert.Equal("Microsoft YaHei Semibold", options.RootElement.GetProperty("fontFamily").GetString());
            Assert.Equal(1, options.RootElement.GetProperty("borderStyle").GetInt32());
            Assert.Equal(0, json.GetProperty("DensityMode").GetInt32());
        });

        Test("弹幕：外观消息把用户选择原样下发给独立叠加层，备份恢复也保留新偏好", () =>
        {
            var live = new AppSettings();
            live.Danmaku.ScaleWithWindow = false;
            live.Danmaku.AvoidSubtitles = true;
            live.Danmaku.PreventOverlap = false;
            live.Danmaku.SpeedSyncPlayback = false;
            live.Danmaku.FontFamily = "Arial";
            live.Danmaku.Bold = true;
            live.Danmaku.BorderStyle = 2;
            live.Danmaku.DensityMode = 1;
            var restored = new AppSettings();
            SettingsPreferences.Apply(restored, SettingsPreferences.ToBackupDocument(live));
            using var document = JsonDocument.Parse(MpvDanmaku.RenderOptions(restored.Danmaku, 2.5));
            var json = document.RootElement;
            Assert.False(json.GetProperty("scaleWithWindow").GetBoolean());
            Assert.True(json.GetProperty("avoidSubtitles").GetBoolean());
            Assert.False(json.GetProperty("preventOverlap").GetBoolean());
            Assert.False(json.GetProperty("speedSyncPlayback").GetBoolean());
            Assert.Equal("Arial", json.GetProperty("fontFamily").GetString());
            Assert.True(json.GetProperty("bold").GetBoolean());
            Assert.Equal(2, json.GetProperty("borderStyle").GetInt32());
            Assert.Equal(1, json.GetProperty("densityMode").GetInt32());
            Assert.Equal(2.5, json.GetProperty("delay").GetDouble());
        });

        Test("弹幕：旧设置无字段默认关闭，非法和非有限外观值归一化", () =>
        {
            var settings = SettingsMigration.Normalize(new AppSettings { Danmaku = null! });
            Assert.False(settings.Danmaku.Enabled);
            Assert.True(settings.Danmaku.AutoMatch);
            Assert.False(settings.Danmaku.ShowInput);
            settings.Danmaku.Opacity = double.NaN;
            settings.Danmaku.FontSize = double.PositiveInfinity;
            settings.Danmaku.Speed = -1;
            settings.Danmaku.Area = 200;
            settings.Danmaku.Density = 1000;
            settings.Danmaku.BlockedWords = new string('字', 4500);
            SettingsMigration.Normalize(settings);
            Assert.Equal(80d, settings.Danmaku.Opacity);
            Assert.Equal(36d, settings.Danmaku.FontSize);
            Assert.Equal(0.5, settings.Danmaku.Speed);
            Assert.Equal(100d, settings.Danmaku.Area);
            Assert.Equal(100, settings.Danmaku.Density);
            Assert.Equal(4000, settings.Danmaku.BlockedWords.Length);
        });

        Test("弹幕：旧配置里的自定义凭据字段读回后被忽略，不再影响可用性", () =>
        {
            // 2026-10-27 起应用凭据全部内置；旧 settings.json 里残留的 appId／protectedAppSecret／
            // credentialSource 不属于当前模型，反序列化时忽略，读回来也不能让服务变得可用。
            const string legacy = """
                {"SchemaVersion":2,"Danmaku":{"Enabled":true,"CredentialSource":2,"AppId":"legacy-app","ProtectedAppSecret":"legacy-secret","Opacity":35}}
                """;
            var settings = SettingsMigration.FromJson(legacy, new PrefixProtector());
            Assert.True(settings.Danmaku.Enabled);
            Assert.Equal(35d, settings.Danmaku.Opacity);
            Assert.True(DanmakuSourceRules.IsConfigured(settings));
            Assert.DoesNotContain("legacy-app", JsonSerializer.Serialize(settings));
            Assert.DoesNotContain("legacy-secret", JsonSerializer.Serialize(settings));
        });

        Test("弹幕：备份只带外观，启用开关不导出、不被恢复覆盖，也不换对象", () =>
        {
            var live = new AppSettings();
            live.Danmaku.Enabled = true;
            live.Danmaku.Opacity = 35;
            live.Danmaku.ShowInput = true;
            live.Danmaku.BlockedWords = "测试,spoiler";
            var reference = live.Danmaku;
            var backup = SettingsPreferences.ToBackupDocument(live);
            Assert.False(backup.Danmaku.Enabled);
            Assert.Equal(35d, backup.Danmaku.Opacity);
            Assert.True(backup.Danmaku.ShowInput);
            SettingsPreferences.Apply(live, new AppSettings());
            Assert.True(ReferenceEquals(reference, live.Danmaku));
            Assert.True(live.Danmaku.Enabled);
            Assert.Equal(80d, live.Danmaku.Opacity);
            Assert.False(live.Danmaku.ShowInput);
        });

        Test("弹幕：服务开启且内置后端即可用，外部后端与关闭都不算", () =>
        {
            var settings = new AppSettings();
            Assert.False(DanmakuSourceRules.IsConfigured(settings));
            Assert.True(DanmakuSourceRules.CanRender(settings.Mpv));
            settings.Danmaku.Enabled = true;
            foreach (var pipeline in new[] { VideoPipelineKind.Integrated, VideoPipelineKind.Standalone })
            {
                settings.Mpv.Pipeline = pipeline;
                Assert.True(DanmakuSourceRules.CanRender(settings.Mpv));
                Assert.True(DanmakuSourceRules.IsConfigured(settings));
            }

            settings.Mpv.Backend = MpvBackendKind.ExternalMpv;
            Assert.False(DanmakuSourceRules.CanRender(settings.Mpv));
            Assert.False(DanmakuSourceRules.IsConfigured(settings));
            settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv;
            settings.Danmaku.Enabled = false;
            Assert.True(DanmakuSourceRules.CanRender(settings.Mpv));
            Assert.False(DanmakuSourceRules.IsConfigured(settings));
        });

        Test("弹幕：参数只认有限时间、三种普通模式、24位颜色与限长文本", () =>
        {
            Assert.Equal(new DanmakuComment(1.5, 1, 0xFFFFFF, "你好"), DanmakuComments.Parse("1.5,1,16777215,user", "你好"));
            foreach (var value in new[] { "NaN,1,0,u", "Infinity,1,0,u", "-1,1,0,u", "86401,1,0,u", "1,7,0,u", "1,1,-1,u", "1,1,16777216,u", "bad", "1,1,x,u" })
                Assert.Null(DanmakuComments.Parse(value, "文字"), value);
            Assert.Null(DanmakuComments.Parse("1,1,0,u", "\r\n"));
            Assert.Equal(300, DanmakuComments.Parse("1,1,0,u", new string('字', 500))!.Text.Length);
            Assert.Equal("abc", DanmakuComments.Parse("1,1,0,u", "a\0b\nc")!.Text);
        });

        Test("弹幕：屏蔽词、颜色、模式、重复合并与时间排序共用一套规则", () =>
        {
            DanmakuComment C(double time, string text, int mode = 1, int color = 0xFFFFFF) => new(time, mode, color, text);
            var settings = new DanmakuSettings { BlockedWords = "剧透，SPOILER\n广告", Top = false, Bottom = false, Color = false };
            var comments = new[] { C(10, "正常"), C(1, "正常"), C(2, "spoiler!"), C(3, "剧透一行"), C(4, "顶", 5), C(5, "底", 4), C(6, "彩色", color: 1), C(11, "正常"), C(12, "另一句") };
            var result = DanmakuComments.Filter(comments, settings);
            Assert.Equal("1,11,12", string.Join(',', result.Select(comment => comment.Time)));
            settings.Deduplicate = false;
            Assert.Equal(4, DanmakuComments.Filter(comments, settings).Count);
            settings.Scroll = false;
            Assert.Equal(0, DanmakuComments.Filter(comments, settings).Count);
        });

        Test("弹幕：德语区域下合并不去重，去重忽略大小写且只在10秒内丢弃", () =>
        {
            DanmakuComment C(double time, string text) => new(time, 1, 0xFFFFFF, text);
            var originalCulture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                var merged = DanmakuComments.Combine(
                    [C(1, "Same"), C(1.5, "Same"), C(9.5, "same"), C(11, "Edge"), C(21, "Edge")],
                    [C(0.5, "later")]);
                Assert.True(new[] { 0.5, 1d, 1.5, 9.5, 11d, 21d }
                    .SequenceEqual(merged.Select(comment => comment.Time)),
                    "合并后的时间顺序须比较数值，不能依赖区域格式");
                Assert.Equal("later,Same,Same,same,Edge,Edge",
                    string.Join(',', merged.Select(comment => comment.Text)));

                var settings = new DanmakuSettings { Deduplicate = true };
                Assert.Equal("later,Same,Edge,Edge",
                    string.Join(',', DanmakuComments.Filter(merged, settings).Select(comment => comment.Text)));
                settings.Deduplicate = false;
                Assert.Equal(6, DanmakuComments.Filter(merged, settings).Count);
            }
            finally { CultureInfo.CurrentCulture = originalCulture; }
        });

        Test("弹幕：解析和筛选保留40,000条上限", () =>
        {
            var comments = Enumerable.Range(0, 41000).Select(index => new DanmakuComment(index, 1, 0xFFFFFF, $"评论{index}"));
            Assert.Equal(40000, DanmakuComments.Filter(comments, new DanmakuSettings()).Count);
        });

        Test("弹幕：后台过滤使用拍摄时的快照，不受后续设置修改影响", () =>
        {
            var settings = new DanmakuSettings { Scroll = false, Top = false, Bottom = false, Deduplicate = false };
            var filter = DanmakuFilter.From(settings);
            settings.Scroll = settings.Top = settings.Bottom = settings.Deduplicate = true;
            var comments = new[]
            {
                new DanmakuComment(1, 1, 0xFFFFFF, "滚动"),
                new DanmakuComment(2, 4, 0xFFFFFF, "底部"),
                new DanmakuComment(3, 5, 0xFFFFFF, "顶部"),
            };
            Assert.Equal(0, DanmakuComments.Filter(comments, filter).Count);
            Assert.Equal(3, DanmakuComments.Filter(comments, settings).Count);
        });

        Test("弹幕：推送分块使用宽松编码，中文原样下发", () =>
        {
            var chunk = MpvDanmaku.CommentChunk([new DanmakuComment(1.5, 1, 0xFFFFFF, "中文\"引号\"")]);
            Assert.Contains("中文", chunk);
            Assert.DoesNotContain("\\u4E2D", chunk);
            using var document = JsonDocument.Parse(chunk);
            Assert.Equal("中文\"引号\"", document.RootElement[0].GetProperty("text").GetString());
        });

        Test("弹幕：唯一精确标题可自动选中，续季按季标记核对，歧义和特别篇必须手选", () =>
        {
            var item = new EmbyItem { Type = EmbyItemType.Episode, SeriesName = "测试作品", Name = "第1集", IndexNumber = 1, ParentIndexNumber = 1 };
            var episode = new DandanPlayEpisode(230001, "测试作品", "第1话");
            Assert.Equal("测试作品", DanmakuMatchRules.Title(item));
            Assert.Equal("1", DanmakuMatchRules.EpisodeNumber(item));
            Assert.Equal(episode, DanmakuMatchRules.UniqueMatch(item, [episode]));
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [episode, episode with { EpisodeId = 230002 }]));
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [episode with { AnimeTitle = "测试作品第二季" }]));
            item.ParentIndexNumber = 2;
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [episode]));
            var sequel = episode with { AnimeTitle = "测试作品 第二季" };
            Assert.Equal(sequel, DanmakuMatchRules.UniqueMatch(item, [episode, sequel]));
            Assert.Equal(sequel, DanmakuMatchRules.UniqueMatch(item, [sequel]));
            Assert.Equal(sequel, DanmakuMatchRules.UniqueMatch(item, [sequel, episode with { AnimeTitle = "测试作品第三季" }]));
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [sequel, sequel with { EpisodeId = 230002 }]));
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [episode with { AnimeTitle = "测试作品第三季" }]));
            var named = new EmbyItem { Type = EmbyItemType.Episode, SeriesName = "测试作品 第二季", IndexNumber = 1, ParentIndexNumber = 2 };
            Assert.Equal(sequel, DanmakuMatchRules.UniqueMatch(named, [sequel]));
            var real = new EmbyItem { Type = EmbyItemType.Episode, SeriesName = "青之箱", IndexNumber = 6, ParentIndexNumber = 2 };
            var realMatch = new DandanPlayEpisode(192490006, "青之箱 第二季", "第6话 Christmas Eve");
            Assert.Equal(realMatch, DanmakuMatchRules.UniqueMatch(real,
                [realMatch, new DandanPlayEpisode(182780006, "蓝箱", "第6话 祝我好运"), new DandanPlayEpisode(163580006, "青之芦苇", "第6话 最初的粉丝")]));
            item.ParentIndexNumber = 0;
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [episode]));
            Assert.Null(DanmakuMatchRules.EpisodeNumber(item));
        });

        Test("弹幕：官方连载按篇章拆行时，唯一写出当前集号的篇章可自动选中", () =>
        {
            var item = new EmbyItem { Type = EmbyItemType.Episode, SeriesName = "凡人修仙传", Name = "第204集", IndexNumber = 204, ParentIndexNumber = 1 };
            var arc = new DandanPlayEpisode(200980028, "凡人修仙传 慕兰之战", "第204话");
            Assert.Equal(arc, DanmakuMatchRules.UniqueMatch(item, [arc]));
            // 两个篇章同集号、集号写错、没写集号或另起季号的候选都不接受。
            Assert.Null(DanmakuMatchRules.UniqueMatch(item,
                [arc, arc with { EpisodeId = 200980029, AnimeTitle = "凡人修仙传 星海飞驰篇" }]));
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [arc with { EpisodeTitle = "第203话" }]));
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [arc with { EpisodeTitle = "慕兰之战28" }]));
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [arc with { AnimeTitle = "凡人修仙传 第三季" }]));
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [arc with { AnimeTitle = "另一个作品 慕兰之战" }]));
            item.ParentIndexNumber = 2;
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [arc]));
        });

        Test("弹幕：作品标题的季集和零季标记不被篇章匹配剥掉", () =>
        {
            var item = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "山川纪行",
                Name = "第15集",
                IndexNumber = 15,
                ParentIndexNumber = 1
            };
            foreach (var title in new[]
            {
                "山川纪行S02E15",
                "山川纪行 S02E15山间篇",
                "山川纪行S02",
                "山川纪行 S02山间篇",
                "山川纪行S00",
                "山川纪行（S00）",
                "山川纪行 (Series 0)",
                "山川纪行 第0季",
                "山川纪行（第00季）"
            })
            {
                var candidate = new DandanPlayEpisode(15, title, "S01E15");
                Assert.Null(DanmakuMatchRules.UniqueMatch(item, [candidate], requireExplicitNumber: true));
                Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(item, [candidate], requireExplicitNumber: true));
                Assert.Equal(0, DanmakuMatchRules.ConfirmCandidates(item, [candidate], null, null, null).Rows.Count);
            }

            var continuousEpisode = new DandanPlayEpisode(55, "山川纪行 山间篇", "S7 山川纪行 Episode 15");
            Assert.Equal(continuousEpisode,
                DanmakuMatchRules.UniqueMatch(item, [continuousEpisode], requireExplicitNumber: true));
            Assert.Equal(continuousEpisode,
                DanmakuMatchRules.ConfirmCandidates(item, [continuousEpisode], null, null, null).Rows.Single());
        });

        Test("弹幕：紧邻汉字的季号完整保留片名并支持同季匹配", () =>
        {
            Assert.True(DanmakuMatchRules.TrySplitSeason("山川纪行S02", out var baseTitle, out var season));
            Assert.Equal("山川纪行", baseTitle);
            Assert.Equal(2, season);

            var item = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "山川纪行",
                Name = "第15集",
                IndexNumber = 15,
                ParentIndexNumber = 2
            };
            var candidate = new DandanPlayEpisode(22001, "山川纪行S02", "S02E15");
            Assert.Equal(candidate, DanmakuMatchRules.UniqueMatch(item, [candidate], requireExplicitNumber: true));
            Assert.True(DanmakuMatchRules.SameWork(item, candidate, null));
        });

        Test("弹幕：官方标题匹配的续季正式名不能绕过季集候选守卫", () =>
        {
            var item = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "原系列名",
                Name = "第15集",
                IndexNumber = 15,
                ParentIndexNumber = 2
            };
            foreach (var title in new[] { "山间篇（S00）", "山间篇（S03E15）" })
            {
                var invalid = new DandanPlayEpisode(22002, title, "S02E15");
                Assert.Null(DanmakuMatchRules.UniqueMatch(item, [invalid], seasonTitle: "山间篇"), title);
            }

            var valid = new DandanPlayEpisode(22003, "山间篇", "S02E15");
            Assert.Equal(valid, DanmakuMatchRules.UniqueMatch(item, [valid], seasonTitle: "山间篇"));
        });

        Test("弹幕：续季标记识别中文、英文与序数写法", () =>
        {
            Assert.Equal(2, DanmakuMatchRules.SeasonNumber("测试作品 第二季"));
            Assert.Equal(2, DanmakuMatchRules.SeasonNumber("测试作品 第2季"));
            Assert.Equal(2, DanmakuMatchRules.SeasonNumber("测试作品 Season 2"));
            Assert.Equal(2, DanmakuMatchRules.SeasonNumber("测试作品 2nd Season"));
            Assert.Equal(3, DanmakuMatchRules.SeasonNumber("测试作品 S3"));
            Assert.Equal(2, DanmakuMatchRules.SeasonNumber("测试作品 (Season 2)"));
            Assert.Equal(2, DanmakuMatchRules.SeasonNumber("测试作品 [S2]"));
            Assert.Equal(2, DanmakuMatchRules.SeasonNumber("测试作品（S2）"));
            Assert.Equal(2, DanmakuMatchRules.SeasonNumber("山川纪行S02"));
            Assert.Equal(2, DanmakuMatchRules.SeasonNumber("山川纪行S02山间篇"));
            Assert.Equal(12, DanmakuMatchRules.SeasonNumber("测试作品 第十二季"));
            Assert.Equal(20, DanmakuMatchRules.SeasonNumber("测试作品 第二十季"));
            Assert.Null(DanmakuMatchRules.SeasonNumber("测试作品"));
            Assert.Null(DanmakuMatchRules.SeasonNumber("测试作品 S01E05"));
            Assert.Null(DanmakuMatchRules.SeasonNumber("测试作品 S2E05"));
            Assert.Null(DanmakuMatchRules.SeasonNumber("86 -不存在的战区-"));
            Assert.Null(DanmakuMatchRules.SeasonNumber(""));
        });

        Test("弹幕：自动匹配到零弹幕时只改选同作品同集的来源行", () =>
        {
            var item = new EmbyItem { Type = EmbyItemType.Episode, SeriesName = "工作细胞", Name = "肺炎链球菌", IndexNumber = 1, ParentIndexNumber = 1 };
            var attempted = new DandanPlayEpisode(10842, "工作细胞(2018)【日番】from bilibili", "【bilibili1】 第1话 肺炎链球菌");
            var sameWork = new DandanPlayEpisode(10828, "工作细胞(2018)【动漫】from 360", "【bilibili1】 第1集");
            var alternatives = DanmakuMatchRules.Alternatives(item,
            [
                attempted,
                sameWork,
                sameWork with { EpisodeId = 10828 },
                new DandanPlayEpisode(10856, "工作细胞 第二季(2021)【日番】from bilibili", "【bilibili1】 第1话 肿包"),
                new DandanPlayEpisode(10866, "工作细胞BLACK(2021)【日番】from bilibili", "【bilibili1】 第1话 吸烟、细菌、终焉的开始"),
                new DandanPlayEpisode(10864, "工作细胞：细胞大作战(2020)【动画电影】from bilibili", "【bilibili1】 中文"),
                new DandanPlayEpisode(230001, "工作细胞(2018)【动漫】from 360", "第2集"),
                new DandanPlayEpisode(230002, "工作细胞(2024)【动漫】from 360", "第1集"),
            ], attempted.EpisodeId, 2018);
            Assert.Equal(1, alternatives.Count);
            Assert.Equal(10828L, alternatives[0].EpisodeId);
            Assert.Equal("工作细胞", DanmakuMatchRules.WorkTitle("工作细胞(2018)【日番】from bilibili"));

            var sequelItem = new EmbyItem { Type = EmbyItemType.Episode, SeriesName = "工作细胞", IndexNumber = 1, ParentIndexNumber = 2 };
            var sequel = new DandanPlayEpisode(10856, "工作细胞 第二季(2021)【日番】from bilibili", "第1话 肿包");
            Assert.Equal(1, DanmakuMatchRules.Alternatives(sequelItem, [sequel], 0, 2021).Count);
            Assert.Equal(0, DanmakuMatchRules.Alternatives(item, [sequel], 0, 2021).Count);
        });

        Test("弹幕：零弹幕兜底裸标题只认第一季，续季按同季标记与播出年核对", () =>
        {
            var sequelItem = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "工作细胞",
                IndexNumber = 1,
                ParentIndexNumber = 2,
                ProductionYear = 2022
            };
            // 裸标题只认第一季，S02E01 不能挂到第一季的来源行。
            var bare = new DandanPlayEpisode(10842, "工作细胞(2018)【日番】from bilibili", "第1话");
            Assert.Equal(0, DanmakuMatchRules.Alternatives(sequelItem, [bare], 0, 2018).Count);

            // 后续季允许晚于剧首播年，但不超过当前集的播出年。
            var sequel2022 = new DandanPlayEpisode(10857, "工作细胞 第二季(2022)【日番】from bilibili", "第1话 肿包");
            Assert.Equal(1, DanmakuMatchRules.Alternatives(sequelItem, [sequel2022], 0, 2018).Count);
            var sequel2023 = sequel2022 with { EpisodeId = 10858, AnimeTitle = "工作细胞 第二季(2023)【日番】from bilibili" };
            Assert.Equal(0, DanmakuMatchRules.Alternatives(sequelItem, [sequel2023], 0, 2018).Count);

            // 剧名本身带同季标记时，同季候选仍可共用裸标题比较。
            var named = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "工作细胞 第二季",
                IndexNumber = 1,
                ParentIndexNumber = 2
            };
            var namedBare = new DandanPlayEpisode(10859, "工作细胞 第二季(2022)【日番】from bilibili", "第1话");
            Assert.Equal(1, DanmakuMatchRules.Alternatives(named, [namedBare], 0, 2018).Count);
        });

        Test("danmu_api：完整搜索结果只允许同一作品同集的不同平台行", () =>
        {
            var item = new EmbyItem
            {
                Name = "本集",
                SeriesName = "河谷",
                Type = EmbyItemType.Episode,
                ParentIndexNumber = 1,
                IndexNumber = 4
            };
            var one = new DandanPlayEpisode(10, "河谷(2024)【纪录片】from a", "第4集");
            var two = new DandanPlayEpisode(20, "河谷(2024)【纪录片】from b", "Episode 4");
            var unknown = one with { AnimeTitle = "河谷" };
            Assert.Equal(2, DanmakuMatchRules.Alternatives(item, [one, two], 0, 2024).Count);
            Assert.Equal(0, DanmakuMatchRules.Alternatives(item, [one, one with { EpisodeId = 30 }], 0, 2024).Count);
            Assert.Equal(0, DanmakuMatchRules.Alternatives(item, [one, two with { AnimeTitle = "河谷(2025) from b" }], 0, null).Count);
            Assert.Equal(0, DanmakuMatchRules.Alternatives(item, [unknown, unknown with { EpisodeId = 20 }], 0, 2024).Count);
            Assert.Equal(0, DanmakuMatchRules.Alternatives(item, [one with { EpisodeTitle = "片花" }], 0, 2024).Count);
            Assert.Equal(0, DanmakuMatchRules.Alternatives(item, [one with { EpisodeTitle = "S02E04" }], 0, 2024).Count);
            Assert.Equal(0, DanmakuMatchRules.Alternatives(item, [one with { AnimeTitle = "同名系列(2024) from a" }], 0, 2024).Count);
            Assert.Equal(0, DanmakuMatchRules.Alternatives(item, [one], 0, 2024, hasMore: true).Count,
                "不完整的候选页不能证明备用平台唯一。");
            item.ParentIndexNumber = 2;
            item.ProductionYear = 2025;
            Assert.Equal(0, DanmakuMatchRules.Alternatives(item, [one], 0, 2024, seasonTitle: "河谷 Season 2").Count);
            var labeledSequel = one with { EpisodeTitle = "S02E04" };
            Assert.Equal(1, DanmakuMatchRules.Alternatives(item, [labeledSequel], 0, 2024).Count);
            Assert.Equal(0, DanmakuMatchRules.Alternatives(item,
                [labeledSequel with { AnimeTitle = "河谷(2026)" }], 0, null).Count);
        });

        Test("弹幕：零弹幕兜底按电影自身年份过滤同名不同年候选", () =>
        {
            var movie = new EmbyItem { Type = EmbyItemType.Movie, Name = "工作细胞：细胞大作战", ProductionYear = 2024 };
            var sameYear = new DandanPlayEpisode(3001, "工作细胞：细胞大作战(2024)【动画电影】from bilibili", "正片");
            var otherYear = sameYear with { EpisodeId = 3002, AnimeTitle = "工作细胞：细胞大作战(2020)【动画电影】from bilibili" };
            Assert.Equal(1, DanmakuMatchRules.Alternatives(movie, [sameYear], 0, null).Count);
            Assert.Equal(0, DanmakuMatchRules.Alternatives(movie, [otherYear], 0, null).Count);
        });

        Test("弹弹play：签名按官方串联顺序，不含查询参数", () =>
        {
            var actual = DandanPlayClient.Signature("fixture-app", "fixture-secret", 1735660800, "/api/v2/comment/123450001");
            var expected = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("fixture-app1735660800/api/v2/comment/123450001fixture-secret")));
            Assert.Equal(expected, actual);
        });

        Test("弹弹play：关闭服务或没有凭据来源时零HTTP请求", () =>
        {
            InFixture(fixture =>
            {
                fixture.Settings.Danmaku.Enabled = false;
                Assert.Throws<DandanPlayException>(() => fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult());
                Assert.Throws<DandanPlayException>(() => fixture.Client.SendCommentAsync(1, 0, "测试").GetAwaiter().GetResult());
                Assert.Equal(0, fixture.Transport.Requests.Count);
            });
            InFixture(fixture =>
            {
                var error = Assert.Catch<DandanPlayException>(() => fixture.Client.GetCommentsAsync(1, true).GetAwaiter().GetResult());
                Assert.Contains("内置弹幕凭据", error.Message);
                Assert.Equal(0, fixture.Transport.Requests.Count);
            }, withoutCredentials: true);
        });

        Test("弹弹play：搜索路径编码、集数、签名与平展剧集都按真实规格", () => InFixture(fixture =>
        {
            fixture.Transport.Response = _ => Reply(Search);
            var search = fixture.Client.SearchAsync("测试 / a&b", "2").GetAwaiter().GetResult();
            Assert.False(search.HasMore);
            var episodes = search.Episodes;
            Assert.Equal(2, episodes.Count);
            Assert.Equal(230001L, episodes[0].EpisodeId);
            Assert.Equal("测试作品 · 第1话", episodes[0].Label);
            var request = fixture.Transport.Requests.Single();
            Assert.Equal("/api/v2/search/episodes", request.Uri.AbsolutePath);
            Assert.Contains(Uri.EscapeDataString("测试 / a&b"), request.Uri.Query);
            Assert.Contains("&episode=2", request.Uri.Query);
            Assert.Equal("fixture-app", request.Headers["X-AppId"]);
            Assert.Equal(DandanPlayClient.Signature("fixture-app", "fixture-secret", fixture.Now.ToUnixTimeSeconds(), request.Uri.AbsolutePath), request.Headers["X-Signature"]);
            Assert.False(request.Headers.ContainsKey("X-AppSecret"));
            Assert.False(request.Headers.ContainsKey("Authorization"));
            Assert.DoesNotContain("fixture-secret", request.Uri.AbsoluteUri);
        }));

        Test("弹弹play：TMDB 编号搜索只带编号与类型，标题可为空", () => InFixture(fixture =>
        {
            fixture.Transport.Response = _ => Reply(Search);
            var tv = fixture.Client.SearchByTmdbAsync(new DandanPlayTmdbId(21832, IsMovie: false), "6")
                .GetAwaiter().GetResult();
            Assert.Equal(2, tv.Episodes.Count);
            var request = fixture.Transport.Requests.Single();
            Assert.Equal("/api/v2/search/episodes", request.Uri.AbsolutePath);
            Assert.Contains("tmdbId=21832", request.Uri.Query);
            Assert.Contains("tmdbIdType=0", request.Uri.Query);
            Assert.Contains("&episode=6", request.Uri.Query);
            Assert.DoesNotContain("anime=", request.Uri.Query);
            Assert.Equal("fixture-app", request.Headers["X-AppId"]);
            Assert.Equal(DandanPlayClient.Signature("fixture-app", "fixture-secret",
                fixture.Now.ToUnixTimeSeconds(), request.Uri.AbsolutePath), request.Headers["X-Signature"]);

            fixture.Transport.Requests.Clear();
            fixture.Client.SearchByTmdbAsync(new DandanPlayTmdbId(21832, IsMovie: true), null).GetAwaiter().GetResult();
            var movie = fixture.Transport.Requests.Single();
            Assert.Contains("tmdbIdType=1", movie.Uri.Query);
            Assert.DoesNotContain("episode=", movie.Uri.Query);

            Assert.Throws<DandanPlayException>(() =>
                fixture.Client.SearchByTmdbAsync(new DandanPlayTmdbId(0, IsMovie: false), null).GetAwaiter().GetResult());
            Assert.Equal(1, fixture.Transport.Requests.Count);
        }));

        Test("弹弹play：TMDB 编号接受不同译名，续季仍按季标记核对", () =>
        {
            var item = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "葬送的芙莉莲",
                IndexNumber = 6,
                ParentIndexNumber = 1
            };
            var localized = new DandanPlayEpisode(192490006, "Frieren - Beyond Journey's End", "第6话");
            Assert.Equal(localized, DanmakuMatchRules.UniqueTmdbMatch(item, [localized]));
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(item, [localized], hasMore: true));
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(item, [localized, localized with { EpisodeId = 2 }]));
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(item, [localized, localized with { AnimeTitle = "另一个作品" }]));
            item.ParentIndexNumber = 2;
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(item, [localized]));
            var sequel = localized with { AnimeTitle = "葬送的芙莉莲 第二季" };
            Assert.Equal(sequel, DanmakuMatchRules.UniqueTmdbMatch(item,
                [localized with { AnimeTitle = "第一季" }, sequel]));
            var inconsistent = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "葬送的芙莉莲 第二季",
                IndexNumber = 6,
                ParentIndexNumber = 1
            };
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(inconsistent, [sequel]));
            var special = new EmbyItem { Type = EmbyItemType.Episode, SeriesName = "测试", IndexNumber = 1, ParentIndexNumber = 0 };
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(special, [localized]));

            var movie = new EmbyItem { Type = EmbyItemType.Movie, Name = "测试电影" };
            var movieRow = new DandanPlayEpisode(42, "Test Movie", "正片");
            Assert.Equal(movieRow, DanmakuMatchRules.UniqueTmdbMatch(movie, [movieRow]));
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(movie, [movieRow, movieRow with { EpisodeId = 43 }]));
            var series = new EmbyItem { Type = EmbyItemType.Series, Name = "测试" };
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(series, [movieRow]));
        });

        Test("弹弹play：TMDB 候选按 AnimeId 归并平台行，不同作品不合并", () =>
        {
            var item = new EmbyItem { Type = EmbyItemType.Episode, SeriesName = "工作细胞", IndexNumber = 1, ParentIndexNumber = 1 };
            var row = new DandanPlayEpisode(10842, "工作细胞(2018)【日番】from bilibili", "第1话", AnimeId: 975);
            var mirror = row with { AnimeTitle = "工作细胞(2018)【动漫】from 360" };
            Assert.Equal(row, DanmakuMatchRules.UniqueTmdbMatch(item, [row, mirror]));

            // 去标点归一化会把《工作细胞》与《工作细胞!!》并成同名；AnimeId 不同时必须拒绝合并。
            var plain = row with { AnimeTitle = "工作细胞", AnimeId = 976 };
            var excl = plain with { AnimeTitle = "工作细胞!!", AnimeId = 977 };
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(item, [plain, excl]));

            // 缺失 AnimeId 的旧格式仍按完整标题分组，跨平台后缀不冒充同一行。
            var untagged = row with { AnimeId = 0 };
            var untaggedMirror = untagged with { AnimeTitle = "工作细胞(2018)【动漫】from 360" };
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(item, [untagged, untaggedMirror]));
        });

        Test("弹弹play：TMDB 编号只从电影自身和所属剧读取，非法值不采用", () =>
        {
            var movie = new EmbyItem { Type = EmbyItemType.Movie, ProviderIds = { ["tmdb"] = "21832" } };
            Assert.Equal(new DandanPlayTmdbId(21832, true), DanmakuMatchRules.MovieTmdb(movie));
            Assert.Null(DanmakuMatchRules.SeriesTmdb(movie));

            var series = new EmbyItem { Type = EmbyItemType.Series, ProviderIds = { ["Tmdb"] = "12345" } };
            Assert.Equal(new DandanPlayTmdbId(12345, false), DanmakuMatchRules.SeriesTmdb(series));
            Assert.Null(DanmakuMatchRules.MovieTmdb(series));

            var episode = new EmbyItem { Type = EmbyItemType.Episode, ProviderIds = { ["Tmdb"] = "999" } };
            Assert.Null(DanmakuMatchRules.MovieTmdb(episode));
            Assert.Null(DanmakuMatchRules.SeriesTmdb(episode));

            foreach (var value in new[] { "0", "-5", "abc", "", "21832.0", "99999999999" })
            {
                movie.ProviderIds.Clear();
                movie.ProviderIds["Tmdb"] = value;
                Assert.Null(DanmakuMatchRules.MovieTmdb(movie));
            }
        });

        Test("弹幕：季条目换名时按季名认作品，通用季名不算片名", () =>
        {
            Assert.True(DanmakuMatchRules.TrySeasonWorkTitle("青春猪头少年不会梦到圣诞服女郎", out var work));
            Assert.Equal("青春猪头少年不会梦到圣诞服女郎", work);
            Assert.True(DanmakuMatchRules.TrySeasonWorkTitle("青之箱 第二季", out var marked));
            Assert.Equal("青之箱", marked);
            foreach (var generic in new[] { "第 2 季", "第二季", "Season 2", "S2", "  ", "第2期" })
                Assert.False(DanmakuMatchRules.TrySeasonWorkTitle(generic, out _), generic);

            // 第 2 季换名（「圣诞服女郎」）：季条目的名字才认得出这一季，候选根本没有季号标记。
            var item = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "青春猪头少年不会梦到兔女郎学姐",
                IndexNumber = 1,
                ParentIndexNumber = 2,
                ProductionYear = 2025
            };
            var first = new DandanPlayEpisode(139000001, "青春猪头少年不会梦到兔女郎学姐", "第1话 学姐是兔女郎");
            var movie = new DandanPlayEpisode(143970001, "青春猪头少年不会梦到怀梦美少女", "第1话 青春笨蛋少年不做怀梦少女的梦");
            var sequel = new DandanPlayEpisode(183000001, "青春猪头少年不会梦到圣诞服女郎", "第1话 思春期不会结束");
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(item, [first, movie, sequel]));
            Assert.Equal(sequel, DanmakuMatchRules.UniqueTmdbMatch(item, [first, movie, sequel],
                seasonTitle: "青春猪头少年不会梦到圣诞服女郎"));
            Assert.Equal(sequel, DanmakuMatchRules.UniqueMatch(item, [first, movie, sequel],
                seriesTitle: "青春猪头少年不会梦到兔女郎学姐", seasonTitle: "青春猪头少年不会梦到圣诞服女郎"));
            // 通用季名照旧按季标记核对：三份候选都没有季号，仍然不猜。
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(item, [first, movie, sequel], seasonTitle: "第 2 季"));
            // 同名却分属两个弹幕库时仍不猜。
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(item,
                [sequel, sequel with { EpisodeId = 183000002 }],
                seasonTitle: "青春猪头少年不会梦到圣诞服女郎"));
        });

        Test("danmu_api：续季按季核对，第一季的候选不再当成续季", () =>
        {
            var item = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "青之箱",
                IndexNumber = 7,
                ParentIndexNumber = 2,
                ProductionYear = 2026
            };
            // danmu_api 的文件名匹配只认年份与集号：S02E07 会被配成第一季第七集。
            var seasonOne = new DandanPlayEpisode(10784, "青之箱(2024)【动漫】from 360",
                "【bilibili1】 第7集", AnimeId: 254428);
            var seasonTwo = new DandanPlayEpisode(11091, "青之箱 第二季(2026)【动画】from renren",
                "【renren】 第07集", AnimeId: 59105);
            Assert.True(DanmakuMatchRules.Accepts(item, seasonOne));
            Assert.False(DanmakuMatchRules.SameWork(item, seasonOne, 2024, "青之箱"));
            Assert.True(DanmakuMatchRules.SameWork(item, seasonTwo, 2024, "青之箱"));
            var candidates = DanmakuMatchRules.Alternatives(item, [seasonOne, seasonTwo, seasonTwo with { EpisodeId = 11091 }],
                0, 2024, "青之箱");
            Assert.Equal(1, candidates.Count);
            Assert.Equal(11091L, candidates[0].EpisodeId);
        });

        Test("danmu_api：续季正式名称匹配前先拒绝括号中的错误季号", () =>
        {
            var item = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "原系列名",
                IndexNumber = 7,
                ParentIndexNumber = 2,
                ProductionYear = 2026
            };
            const string seasonTitle = "续作正式名称";
            var correctSeason = new DandanPlayEpisode(21001,
                "续作正式名称 (Season 2) (2025)【动画】from fixture", "第7集", AnimeId: 2025);
            var wrongSeason = new DandanPlayEpisode(31001,
                "续作正式名称 (Season 3) (2025)【动画】from fixture", "第7集", AnimeId: 2026);
            var unmarkedSeasonTitle = new DandanPlayEpisode(21002,
                "续作正式名称 (2025)【动画】from fixture", "第7集", AnimeId: 2027);

            Assert.True(DanmakuMatchRules.SameWork(item, correctSeason, 2024, "原系列名", seasonTitle));
            Assert.False(DanmakuMatchRules.SameWork(item, wrongSeason, 2024, "原系列名", seasonTitle));
            Assert.True(DanmakuMatchRules.SameWork(item, unmarkedSeasonTitle, 2024, "原系列名", seasonTitle));
            Assert.Equal(0, DanmakuMatchRules.Alternatives(item, [wrongSeason], 0, 2024, "原系列名", seasonTitle).Count);
            Assert.Equal(1, DanmakuMatchRules.Alternatives(item, [correctSeason], 0, 2024, "原系列名", seasonTitle).Count);
            Assert.Equal(1, DanmakuMatchRules.Alternatives(item, [unmarkedSeasonTitle], 0, 2024, "原系列名", seasonTitle).Count);
        });

        Test("弹幕：合并后的匹配规则共用全半角、大小写与标点归一化", () =>
        {
            var item = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "测试作品：ＡＢＣ！",
                Name = "第1集",
                IndexNumber = 1,
                ParentIndexNumber = 1,
                ProductionYear = 2024
            };
            var candidate = new DandanPlayEpisode(1, "测试作品abc(2024) from fixture", "第1话");
            Assert.True(DanmakuMatchRules.SameWork(item, candidate, 2024));
            Assert.False(DanmakuMatchRules.SameWork(item,
                candidate with { AnimeTitle = "测试作品abd(2024) from fixture" }, 2024));
            Assert.Equal("测试作品abc", DanmakuMatchRules.WorkTitle(candidate.AnimeTitle));

            var movie = new EmbyItem { Type = EmbyItemType.Movie, Name = "Rｅ:Ｚｅｒｏ 异世界！" };
            var localized = new DandanPlayEpisode(2, "ｒｅ：ｚｅｒｏ异世界", "正片");
            Assert.Equal(localized, DanmakuMatchRules.UniqueMatch(movie, [localized]));
        });

        Test("弹幕：长篇篇章候选在合并规则中共用归一化、年份与单字系列名边界", () =>
        {
            EmbyItem Series(string name) => new()
            {
                Type = EmbyItemType.Episode,
                SeriesName = name,
                Name = "第15集",
                IndexNumber = 15,
                ParentIndexNumber = 1,
                ProductionYear = 2025
            };
            DandanPlayEpisode Arc(string animeTitle, string episodeTitle = "第15话 出发") =>
                new(20, animeTitle, episodeTitle);

            var item = Series("山川·纪行");
            var arc = Arc("山川纪行 山间篇(2024)【国漫】from bilibili");
            Assert.Equal(arc, DanmakuMatchRules.ConfirmCandidates(item, [arc], 2024, "山川纪行", null).Rows.Single());
            Assert.Equal(arc, DanmakuMatchRules.UniqueMatch(item, [arc], seriesTitle: "山川纪行"));

            // 缺剧名时借父剧名，两源仍共用同一份篇章前缀核对。
            var nameless = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                Name = "第15集",
                IndexNumber = 15,
                ParentIndexNumber = 1,
                ProductionYear = 2025
            };
            Assert.Equal(arc, DanmakuMatchRules.ConfirmCandidates(nameless, [arc], 2024, "山川纪行", null).Rows.Single());
            Assert.Equal(arc, DanmakuMatchRules.UniqueMatch(nameless, [arc], seriesTitle: "山川纪行"));

            // 年份证据只接受剧首播年到当前集播出年之间的篇章行。
            Assert.Equal(0, DanmakuMatchRules.ConfirmCandidates(item,
                [Arc("山川纪行 山间篇(2023)【国漫】from bilibili")], 2024, "山川纪行", null).Rows.Count);
            Assert.Equal(0, DanmakuMatchRules.ConfirmCandidates(item,
                [Arc("山川纪行 山间篇(2026)【国漫】from bilibili")], 2024, "山川纪行", null).Rows.Count);

            // 篇章前缀必须是归一化后的系列名加更长副标题；单字系列名不能把别的作品误挂成篇章。
            var singleChar = Series("山");
            Assert.Equal(0, DanmakuMatchRules.ConfirmCandidates(singleChar, [arc], 2024, "山", null).Rows.Count);
            Assert.Null(DanmakuMatchRules.UniqueMatch(singleChar, [arc], seriesTitle: "山"));
            var wrongEpisode = Arc("山川纪行 山间篇(2024)", "第16话 出发");
            Assert.Equal(0, DanmakuMatchRules.ConfirmCandidates(item, [wrongEpisode], 2024, "山川纪行", null).Rows.Count);
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [wrongEpisode], seriesTitle: "山川纪行"));
            var marked = Arc("山川纪行 山间篇 Season 2(2024)");
            Assert.Equal(0, DanmakuMatchRules.ConfirmCandidates(item, [marked], 2024, "山川纪行", null).Rows.Count);
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [marked], seriesTitle: "山川纪行"));
            var sequelSeries = Series("山川纪行 第二季");
            Assert.Equal(0, DanmakuMatchRules.ConfirmCandidates(sequelSeries, [arc], 2024, "山川纪行 第二季", null).Rows.Count);
            Assert.Null(DanmakuMatchRules.UniqueMatch(sequelSeries, [arc], seriesTitle: "山川纪行 第二季"));
        });

        Test("弹幕说明涵盖全剧目录、跨平台零条恢复、回执与手动入口", () =>
        {
            var root = RepositoryRoot();
            // 2026-12-10：`.agents/skills` 的分叉副本已删除，技能文档只认 `.claude/skills` 这一份。
            Assert.False(Directory.Exists(Path.Combine(root, ".agents", "skills")),
                "技能文档出现第二份副本：`.claude/skills` 才是唯一来源");
            var skillPath = Path.Combine(root, ".claude", "skills", "momoka-danmaku", "SKILL.md");
            var skill = File.ReadAllText(skillPath);
            Assert.Contains("SameWork` 先核对显式季标记，再清理括号标签", skill);
            Assert.Contains("全剧目录", skill);
            Assert.Contains("明确集号", skill);
            Assert.Contains("零条图层回执", skill);
            Assert.Contains("候选年份优先取作品标题括号内的年份", skill);
            Assert.Contains("季条目正式标题可确认未写季号的续季候选", skill);
            Assert.Contains("候选显式写出错误季号时必须拒绝", skill);
            Assert.Contains("年、月、日三格", skill);
            Assert.Contains("自动填充", skill);
            Assert.Contains("`autofill` 只写入三格草稿", skill);
            Assert.Contains("只写日志，不弹通知", skill);

            var featureDocs = File.ReadAllText(Path.Combine(root, "docs", "弹幕与快捷键.md"));
            Assert.True(featureDocs.Contains("候选明确写了错误季号时仍会拒绝", StringComparison.Ordinal));
            Assert.Contains("年、月、日三格", featureDocs);
            Assert.Contains("自动填充", featureDocs);
            Assert.Contains("全剧目录", featureDocs);
            Assert.Contains("连续编号第 55 集", featureDocs);
            Assert.Contains("普通视频、音乐视频、预告片与音频", featureDocs);
            Assert.Contains("其他平台", featureDocs);
            Assert.Contains("手动搜索入口", featureDocs);
        });

        Test("弹弹play：TMDB 编号通道搜索、匹配和读取弹幕可走完整流程", () => InFixture(fixture =>
        {
            var searches = 0;
            fixture.Transport.Response = request =>
            {
                if (request.Uri.AbsolutePath == "/api/v2/search/episodes")
                {
                    searches++;
                    return Reply("""{"success":true,"errorCode":0,"hasMore":false,"animes":[{"animeTitle":"Frieren - Beyond Journey's End","episodes":[{"episodeId":192490006,"episodeTitle":"第6话 送葬"}]}]}""");
                }
                return Reply(Comments);
            };
            var series = new EmbyItem { Type = EmbyItemType.Series, ProviderIds = { ["Tmdb"] = "209867" } };
            var item = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "葬送的芙莉莲",
                IndexNumber = 6,
                ParentIndexNumber = 1
            };
            var tmdb = DanmakuMatchRules.SeriesTmdb(series);
            Assert.NotNull(tmdb);
            var search = fixture.Client.SearchByTmdbAsync(tmdb!.Value, "6").GetAwaiter().GetResult();
            var match = DanmakuMatchRules.UniqueTmdbMatch(item, search.Episodes, search.HasMore);
            Assert.Equal(192490006L, match!.EpisodeId);
            var comments = fixture.Client.GetCommentsAsync(match.EpisodeId, false).GetAwaiter().GetResult();
            Assert.Equal(3, comments.Count);
            Assert.Equal(1, searches);
            Assert.Equal(2, fixture.Transport.Requests.Count);
            Assert.Contains("tmdbId=209867", fixture.Transport.Requests[0].Uri.Query);
            Assert.Equal("/api/v2/comment/192490006", fixture.Transport.Requests[1].Uri.AbsolutePath);
        }));

        Test("弹弹play：官方截断或本地上限都不把不完整候选认作唯一", () => InFixture(fixture =>
        {
            fixture.Transport.Response = _ => Reply("""{"success":true,"hasMore":true,"animes":[{"animeTitle":"测试作品","episodes":[{"episodeId":230001,"episodeTitle":"第1话"}]}]}""");
            var search = fixture.Client.SearchAsync("测试作品", "1").GetAwaiter().GetResult();
            Assert.True(search.HasMore);
            Assert.Equal(1, search.Episodes.Count);
            var item = new EmbyItem { Type = EmbyItemType.Movie, Name = "测试作品" };
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, search.Episodes, search.HasMore));
            Assert.True(fixture.Client.SearchAsync("测试作品", "1").GetAwaiter().GetResult().HasMore);
            Assert.Equal(1, fixture.Transport.Requests.Count);
            foreach (var count in new[] { 1000, 1001 })
            {
                fixture.Transport.Response = _ => Reply(JsonSerializer.Serialize(new
                {
                    hasMore = false,
                    animes = new[] { new { animeTitle = "测试作品", episodes = Enumerable.Range(1, count).Select(id => new { episodeId = id, episodeTitle = "第1话" }) } },
                }));
                search = fixture.Client.SearchAsync($"测试{count}", null).GetAwaiter().GetResult();
                Assert.Equal(1000, search.Episodes.Count);
                Assert.Equal(count > 1000, search.HasMore);
            }
        }));

        Test("弹弹play：官方鉴权错误只映射白名单，未知头不会回显", () => InFixture(fixture =>
        {
            foreach (var pair in new[]
            {
                ("Invalid Timestamp", "Windows 时间"), ("Invalid AppId", "内置应用凭据无效"),
                ("Invalid Signature", "内置密钥或签名无效"), ("Invalid AppSecret", "内置密钥或签名无效"),
                ("Missing Authentication Headers", "请求缺少应用认证头"), ("fixture-secret", "检查系统时间"),
            })
            {
                fixture.Transport.Response = _ =>
                {
                    var response = Reply("fixture-secret", HttpStatusCode.Forbidden);
                    response.Headers.Add("X-Error-Message", pair.Item1);
                    return response;
                };
                var error = Assert.Catch<DandanPlayException>(() => fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult());
                Assert.Contains(pair.Item2, error.Message);
                Assert.DoesNotContain("fixture-secret", error.Message);
            }
        }));

        Test("弹弹play：并发重复请求复用缓存，搜索和弹幕各只发一次", () => InFixture(fixture =>
        {
            fixture.Transport.Response = request => Reply(request.Uri.AbsolutePath.Contains("search", StringComparison.Ordinal) ? Search : Comments);
            using var ready = new CountdownEvent(8);
            using var release = new ManualResetEventSlim();
            var requests = Enumerable.Range(0, 8).Select(index => Task.Factory.StartNew(() =>
            {
                ready.Signal();
                release.Wait();
                if (index % 2 == 0) fixture.Client.SearchAsync("测试作品", "1").GetAwaiter().GetResult();
                else fixture.Client.GetCommentsAsync(230001, true).GetAwaiter().GetResult();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            try { Assert.True(ready.Wait(TimeSpan.FromSeconds(10))); }
            finally { release.Set(); }
            Task.WhenAll(requests).GetAwaiter().GetResult();
            Assert.Equal(2, fixture.Transport.Requests.Count);
        }));

        Test("弹弹play：非法关键词或集数在发请求前拒绝", () => InFixture(fixture =>
        {
            foreach (var title in new[] { "", "a", new string('a', 121) })
                Assert.Throws<DandanPlayException>(() => fixture.Client.SearchAsync(title, null).GetAwaiter().GetResult());
            foreach (var episode in new[] { "0", "-1", "a", "1&token=x", "1234567" })
                Assert.Throws<DandanPlayException>(() => fixture.Client.SearchAsync("测试", episode).GetAwaiter().GetResult());
            Assert.Equal(0, fixture.Transport.Requests.Count);
        }));

        Test("弹弹play：官方CDN跳转不传鉴权头，返回弹幕排序且含关联参数", () => InFixture(fixture =>
        {
            fixture.Transport.Response = request => request.Uri.Host == "api.dandanplay.net"
                ? Redirect("https://comment.dandanplay.net/fixture.json") : Reply(Comments);
            var comments = fixture.Client.GetCommentsAsync(230001, true).GetAwaiter().GetResult();
            Assert.Equal(3, comments.Count);
            Assert.Equal(1d, comments[0].Time);
            Assert.Contains("withRelated=true", fixture.Transport.Requests[0].Uri.Query);
            var second = fixture.Transport.Requests[1];
            Assert.False(second.Headers.ContainsKey("X-AppId"));
            Assert.False(second.Headers.ContainsKey("X-Timestamp"));
            Assert.False(second.Headers.ContainsKey("X-Signature"));
            Assert.False(second.Headers.ContainsKey("X-AppSecret"));
        }));

        Test("弹弹play：同源跳转重新按目标路径签名", () => InFixture(fixture =>
        {
            fixture.Transport.Response = request => request.Uri.AbsolutePath.StartsWith("/api/v2/", StringComparison.Ordinal)
                ? Redirect("/cache/fixture.json") : Reply(Comments);
            fixture.Client.GetCommentsAsync(230001, false).GetAwaiter().GetResult();
            var request = fixture.Transport.Requests[1];
            Assert.Equal(DandanPlayClient.Signature("fixture-app", "fixture-secret", fixture.Now.ToUnixTimeSeconds(), "/cache/fixture.json"), request.Headers["X-Signature"]);
        }));

        Test("弹弹play：阻止非官方、HTTP、用户名、非标准端口与相似域名跳转", () =>
        {
            foreach (var url in new[] { "http://comment.dandanplay.net/1", "https://dandanplay.net.evil.test/1", "https://evil.test/1", "https://user@api.dandanplay.net/1", "https://api.dandanplay.net:8443/1", "https://127.0.0.1/1" })
            {
                Assert.False(DandanPlayClient.SafeRedirect(new Uri(url)), url);
                InFixture(fixture =>
                {
                    fixture.Transport.Response = _ => Redirect(url);
                    Assert.Throws<DandanPlayException>(() => fixture.Client.GetCommentsAsync(1, true).GetAwaiter().GetResult());
                    Assert.Equal(1, fixture.Transport.Requests.Count);
                });
            }
        });

        Test("弹弹play：搜索不跟随跳转，弹幕跳转最多三次", () => InFixture(fixture =>
        {
            fixture.Transport.Response = _ => Redirect("https://comment.dandanplay.net/loop");
            Assert.Throws<DandanPlayException>(() => fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult());
            Assert.Equal(1, fixture.Transport.Requests.Count);
            fixture.Transport.Requests.Clear();
            Assert.Throws<DandanPlayException>(() => fixture.Client.GetCommentsAsync(1, true).GetAwaiter().GetResult());
            Assert.Equal(4, fixture.Transport.Requests.Count);
        }));

        Test("弹弹play：同关键词与弹幕库缓存两小时，过期与换凭据必须重取", () => InFixture(fixture =>
        {
            fixture.Transport.Response = request => Reply(request.Uri.AbsolutePath.Contains("search", StringComparison.Ordinal) ? Search : Comments);
            fixture.Client.SearchAsync("测试", "1").GetAwaiter().GetResult();
            fixture.Client.SearchAsync("测试", "1").GetAwaiter().GetResult();
            fixture.Client.GetCommentsAsync(230001, true).GetAwaiter().GetResult();
            fixture.Client.GetCommentsAsync(230001, true).GetAwaiter().GetResult();
            Assert.Equal(2, fixture.Transport.Requests.Count);
            fixture.Now = fixture.Now.AddHours(3);
            fixture.Client.SearchAsync("测试", "1").GetAwaiter().GetResult();
            Assert.Equal(3, fixture.Transport.Requests.Count);
            // 缓存按凭据身份隔离：端点换了一枚应用（或密钥）之后不能沿用上一份结果。
            fixture.Credentials.AppId = "other-fixture-app";
            fixture.Client.SearchAsync("测试", "1").GetAwaiter().GetResult();
            Assert.Equal(4, fixture.Transport.Requests.Count);
        }));

        Test("弹弹play：缓存损坏重取，磁盘结果数量有界且不含明文密钥", () => InFixture(fixture =>
        {
            fixture.Transport.Response = _ => Reply(Search);
            fixture.Client.SearchAsync("测试", "1").GetAwaiter().GetResult();
            var file = Directory.GetFiles(fixture.Cache).Single();
            Assert.DoesNotContain("fixture-secret", file);
            Assert.DoesNotContain("fixture-secret", File.ReadAllText(file));
            File.WriteAllText(file, "broken-json");
            File.SetLastWriteTimeUtc(file, fixture.Now.UtcDateTime);
            fixture.Client.SearchAsync("测试", "1").GetAwaiter().GetResult();
            Assert.Equal(2, fixture.Transport.Requests.Count);
            for (var index = 0; index < 20; index++) fixture.Client.SearchAsync($"测试{index}", null).GetAwaiter().GetResult();
            Assert.True(Directory.GetFiles(fixture.Cache).Length <= 16);
        }));

        Test("弹弹play：401、403、限额、业务错误与非法JSON不回显正文、不缓存失败", () => InFixture(fixture =>
        {
            foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests, HttpStatusCode.BadGateway })
            {
                fixture.Transport.Response = _ => Reply("fixture-secret", status);
                var error = Assert.Catch<DandanPlayException>(() => fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult());
                Assert.DoesNotContain("fixture-secret", error.Message);
            }
            foreach (var body in new[] { "invalid-json", "[]", """{"success":false,"errorMessage":"fixture-secret","animes":[]}""", """{"errorCode":42,"animes":[]}""" })
            {
                fixture.Transport.Response = _ => Reply(body);
                var error = Assert.Catch<DandanPlayException>(() => fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult());
                Assert.DoesNotContain("fixture-secret", error.Message);
            }
            Assert.False(Directory.Exists(fixture.Cache));
        }));

        Test("弹弹play：限长读取在超大声明前停止", () => InFixture(fixture =>
        {
            fixture.Transport.Response = _ =>
            {
                var response = Reply(Comments);
                response.Content.Headers.ContentLength = DandanPlayClient.MaximumResponseBytes + 1L;
                return response;
            };
            var error = Assert.Catch<DandanPlayException>(() => fixture.Client.GetCommentsAsync(1, true).GetAwaiter().GetResult());
            Assert.Equal("弹幕响应过大，已停止下载。", error.Message);
            Assert.False(Directory.Exists(fixture.Cache));
        }));

        Test("弹弹play：声明偏小的内置服务响应在超限后释放，重试仍可检索", () => InBuiltInFixture(fixture =>
        {
            using var body = new MemoryStream(new byte[DandanPlayBuiltIn.MaximumResponseBytes + 1]);
            fixture.Transport.Response = _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(body) { Headers = { ContentLength = 1 } }
            };
            var error = Assert.Catch<DandanPlayException>(() => fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult());
            Assert.Equal("内置弹幕凭据响应过大，已停止下载。", error.Message);
            Assert.False(body.CanRead);
            Assert.Equal(1, fixture.Transport.Requests.Count);
            Assert.False(Directory.Exists(fixture.Cache));
            fixture.Transport.Response = request => request.Uri.Host == "credential.test"
                ? CredentialReply("fixture-app", "fixture-secret", fixture.Now) : Reply(Search);
            fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult();
            Assert.Equal(3, fixture.Transport.Requests.Count);
        }));

        Test("弹弹play：失败分类区分限流、鉴权、超时、网络与其它", () => InFixture(fixture =>
        {
            void Kind(HttpStatusCode status, DandanPlayErrorKind expected)
            {
                fixture.Transport.Response = _ => Reply("fixture-secret", status);
                var error = Assert.Catch<DandanPlayException>(() => fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult());
                Assert.Equal(expected, error.Kind);
                Assert.DoesNotContain("fixture-secret", error.Message);
            }
            Kind(HttpStatusCode.Unauthorized, DandanPlayErrorKind.AuthFailed);
            Kind(HttpStatusCode.TooManyRequests, DandanPlayErrorKind.RateLimited);
            Kind(HttpStatusCode.BadGateway, DandanPlayErrorKind.Other);

            fixture.Transport.Response = _ => throw new TaskCanceledException("fixture");
            Assert.Equal(DandanPlayErrorKind.Timeout,
                Assert.Catch<DandanPlayException>(() => fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult()).Kind);

            fixture.Transport.Response = _ => throw new HttpRequestException("fixture");
            Assert.Equal(DandanPlayErrorKind.Network,
                Assert.Catch<DandanPlayException>(() => fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult()).Kind);

            UseDanmuApi(fixture);
            fixture.Transport.Response = _ => throw new HttpRequestException("fixture");
            Assert.Equal(DandanPlayErrorKind.Network,
                Assert.Catch<DandanPlayException>(() => fixture.Client.MatchAsync("测试作品 (2025) S01E01").GetAwaiter().GetResult()).Kind);
        }));

        Test("弹弹play：用户取消仍抛取消，不被翻译成网络错误", () => InFixture(fixture =>
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => fixture.Client.SearchAsync("测试", null, cancellation.Token).GetAwaiter().GetResult());
            Assert.Equal(0, fixture.Transport.Requests.Count);
        }));

        Test("弹弹play：无本机密钥时取内置凭据并签名，密钥不落明文", () => InBuiltInFixture(fixture =>
        {
            fixture.Transport.Response = request => request.Uri.Host == "credential.test"
                ? CredentialReply("builtin-app", "builtin-secret", fixture.Now) : Reply(Search);
            var search = fixture.Client.SearchAsync("测试", "1").GetAwaiter().GetResult();
            Assert.Equal(2, search.Episodes.Count);
            Assert.Equal(2, fixture.Transport.Requests.Count);
            Assert.Equal("credential.test", fixture.Transport.Requests[0].Uri.Host);
            var request = fixture.Transport.Requests[1];
            Assert.Equal("builtin-app", request.Headers["X-AppId"]);
            Assert.Equal(DandanPlayClient.Signature("builtin-app", "builtin-secret",
                fixture.Now.ToUnixTimeSeconds(), request.Uri.AbsolutePath), request.Headers["X-Signature"]);
            Assert.DoesNotContain("builtin-secret", request.Uri.AbsoluteUri);
            var credentialCache = Path.Combine(Path.GetDirectoryName(fixture.Cache)!, "builtin-credential.bin");
            Assert.True(File.Exists(credentialCache));
            Assert.DoesNotContain("builtin-secret", File.ReadAllText(credentialCache));
            Assert.DoesNotContain("builtin-secret", string.Join('\n', Directory.GetFiles(fixture.Cache).Select(Path.GetFileName)));
        }));

        Test("弹弹play：Worker 生成的密文能被客户端解密并使用", () => InBuiltInFixture(fixture =>
        {
            const long exp = 1_800_000_000;
            const string data = "83OQe7wrl+TN/WXfNXPCIDZ8wyHNtJoXD7Xanw3DVe/4iwz6UMo4HSVejwdiKk3HD0Gs3vo35V8A1s7IirYDFQ6nu3kvchzE9V5V/oHYBU1TrLpX3thJMMrSdDEBkVGEZw==";
            fixture.Now = DateTimeOffset.FromUnixTimeSeconds(exp - 3600);
            fixture.Transport.Response = request => request.Uri.Host == "credential.test"
                ? Reply(JsonSerializer.Serialize(new { v = 1, kid = "interop-kid", exp, data }))
                : Reply(Search);
            fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult();
            var api = fixture.Transport.Requests.Last();
            Assert.Equal("interop-app", api.Headers["X-AppId"]);
            Assert.Equal(DandanPlayClient.Signature("interop-app", "interop-secret",
                fixture.Now.ToUnixTimeSeconds(), api.Uri.AbsolutePath), api.Headers["X-Signature"]);
        }));

        Test("弹弹play：内置凭据缓存到期前不重取，到期后重取", () => InBuiltInFixture(fixture =>
        {
            var credentials = 0;
            fixture.Transport.Response = request =>
            {
                if (request.Uri.Host != "credential.test") return Reply(Search);
                credentials++;
                return CredentialReply("builtin-app", "builtin-secret", fixture.Now);
            };
            fixture.Client.SearchAsync("测试", "1").GetAwaiter().GetResult();
            fixture.Client.SearchAsync("测试", "1").GetAwaiter().GetResult();
            Assert.Equal(1, credentials);
            Assert.Equal(2, fixture.Transport.Requests.Count);
            fixture.Now = fixture.Now.AddDays(8);
            fixture.Client.SearchAsync("测试", "1").GetAwaiter().GetResult();
            Assert.Equal(2, credentials);
            Assert.Equal(4, fixture.Transport.Requests.Count);
        }));

        Test("弹弹play：内置凭据到期但端点失败时使用未过期缓存", () => InBuiltInFixture(fixture =>
        {
            var credentials = 0;
            fixture.Transport.Response = request =>
            {
                if (request.Uri.Host != "credential.test") return Reply(Search);
                credentials++;
                return credentials == 1
                    ? CredentialReply("builtin-app", "builtin-secret", fixture.Now,
                        expires: fixture.Now.AddHours(2).ToUnixTimeSeconds())
                    : Reply("down", HttpStatusCode.BadGateway);
            };
            fixture.Client.SearchAsync("测试", "1").GetAwaiter().GetResult();
            fixture.Now = fixture.Now.AddHours(1).AddMinutes(30);
            fixture.Client.SearchAsync("其他", "1").GetAwaiter().GetResult();
            Assert.Equal(2, credentials);
            Assert.Equal(4, fixture.Transport.Requests.Count);
        }));

        Test("弹弹play：内置凭据 401 换一份再试一次，发送不自动重试", () => InBuiltInFixture(fixture =>
        {
            var credentials = 0;
            var apiCalls = 0;
            fixture.Transport.Response = request =>
            {
                if (request.Uri.Host == "credential.test")
                {
                    credentials++;
                    return CredentialReply("builtin-app", credentials == 1 ? "secret-one" : "secret-two", fixture.Now);
                }
                apiCalls++;
                return apiCalls == 1 ? Reply("denied", HttpStatusCode.Unauthorized) : Reply(Search);
            };
            fixture.Client.SearchAsync("测试", "1").GetAwaiter().GetResult();
            Assert.Equal(2, credentials);
            Assert.Equal(2, apiCalls);
            var second = fixture.Transport.Requests.Last();
            Assert.Equal(DandanPlayClient.Signature("builtin-app", "secret-two",
                fixture.Now.ToUnixTimeSeconds(), second.Uri.AbsolutePath), second.Headers["X-Signature"]);

            fixture.Transport.Requests.Clear();
            var posts = 0;
            fixture.Transport.Response = request =>
            {
                if (request.Uri.Host == "credential.test")
                    return CredentialReply("builtin-app", "secret-three", fixture.Now);
                posts++;
                return Reply("denied", HttpStatusCode.Unauthorized);
            };
            Assert.Throws<DandanPlayException>(() => fixture.Client.SendCommentAsync(230001, 1, "测试").GetAwaiter().GetResult());
            Assert.Equal(1, posts);
        }));

        Test("R14-001：删除被拒的凭据缓存不复活，落盘失败仍使用新身份", () => InBuiltInFixture(fixture =>
        {
            var credentials = 0;
            fixture.Transport.Response = request => request.Uri.Host == "credential.test"
                ? CredentialReply("builtin-app", ++credentials == 1 ? "old-secret" : "new-secret", fixture.Now)
                : Reply(Search);
            Assert.Equal("old-secret", fixture.BuiltIn!.GetAsync().GetAwaiter().GetResult().Secret);
            var cache = Path.Combine(Path.GetDirectoryName(fixture.Cache)!, "builtin-credential.bin");
            using (var locked = new FileStream(cache, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                fixture.BuiltIn.Invalidate();
                Assert.True(File.Exists(cache));
                Assert.Equal("new-secret", fixture.BuiltIn.GetAsync().GetAwaiter().GetResult().Secret);
                Assert.Equal(2, credentials);
                Assert.Equal("new-secret", fixture.BuiltIn.GetAsync().GetAwaiter().GetResult().Secret);
                Assert.Equal(2, credentials);
            }
        }));

        Test("弹弹play：内置凭据端点失败时不请求弹幕接口", () => InBuiltInFixture(fixture =>
        {
            fixture.Transport.Response = request => request.Uri.Host == "credential.test"
                ? Reply("missing", HttpStatusCode.NotFound) : Reply(Search);
            var error = Assert.Catch<DandanPlayException>(() => fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult());
            Assert.Contains("内置弹幕凭据", error.Message);
            Assert.Equal(1, fixture.Transport.Requests.Count);
            Assert.Equal("credential.test", fixture.Transport.Requests[0].Uri.Host);
        }));

        Test("弹弹play：内置凭据错误密钥与过期都被拒绝，且都不发弹幕请求", () => InBuiltInFixture(fixture =>
        {
            fixture.Transport.Response = _ => CredentialReply("builtin-app", "builtin-secret", fixture.Now,
                key: "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=");
            var error = Assert.Catch<DandanPlayException>(() => fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult());
            Assert.Contains("无法解密", error.Message);
            Assert.Equal(1, fixture.Transport.Requests.Count);

            fixture.Transport.Requests.Clear();
            fixture.BuiltIn!.Invalidate();
            fixture.Transport.Response = _ => CredentialReply("builtin-app", "builtin-secret", fixture.Now,
                expires: fixture.Now.AddMinutes(-1).ToUnixTimeSeconds());
            error = Assert.Catch<DandanPlayException>(() => fixture.Client.SearchAsync("测试", null).GetAwaiter().GetResult());
            Assert.Contains("过期", error.Message);
            Assert.Equal(1, fixture.Transport.Requests.Count);
        }));

        Test("弹弹play：应用发送使用签名POST及官方字段，确认后清除两种关联缓存", () => InFixture(fixture =>
        {
            fixture.Transport.Response = request => Reply(request.Method == HttpMethod.Post ? """{"success":true,"errorCode":0,"cid":1234567890123}""" : Comments);
            fixture.Client.GetCommentsAsync(230001, false).GetAwaiter().GetResult();
            fixture.Client.GetCommentsAsync(230001, true).GetAwaiter().GetResult();
            var cid = fixture.Client.SendCommentAsync(230001, 12.5, " 中文测试 ").GetAwaiter().GetResult();
            Assert.Equal(1234567890123L, cid);
            Assert.Equal(0, Directory.GetFiles(fixture.Cache).Length);
            var request = fixture.Transport.Requests.Last();
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/v2/comment/230001/app", request.Uri.AbsolutePath);
            Assert.Equal("", request.Uri.Query);
            Assert.Equal(DandanPlayClient.Signature("fixture-app", "fixture-secret", fixture.Now.ToUnixTimeSeconds(), request.Uri.AbsolutePath), request.Headers["X-Signature"]);
            Assert.False(request.Headers.ContainsKey("Authorization"));
            using var body = JsonDocument.Parse(request.Body);
            Assert.Equal("中文测试", body.RootElement.GetProperty("comment").GetString());
            Assert.Equal(12.5, body.RootElement.GetProperty("time").GetDouble());
            Assert.Equal(1, body.RootElement.GetProperty("mode").GetInt32());
            Assert.Equal(16777215, body.RootElement.GetProperty("color").GetInt32());
            Assert.Equal("Momoka", body.RootElement.GetProperty("userName").GetString());
            Assert.DoesNotContain("fixture-secret", request.Body);
            fixture.Client.GetCommentsAsync(230001, true).GetAwaiter().GetResult();
            Assert.Equal(4, fixture.Transport.Requests.Count);
        }));

        Test("弹弹play：发送拒绝非法内容时间、未选库与已关闭服务", () => InFixture(fixture =>
        {
            foreach (var text in new[] { "", "   ", new string('字', 101), "一\n二" })
                Assert.Throws<DandanPlayException>(() => fixture.Client.SendCommentAsync(1, 0, text).GetAwaiter().GetResult());
            foreach (var time in new[] { -1d, double.NaN, double.PositiveInfinity, 86401d })
                Assert.Throws<DandanPlayException>(() => fixture.Client.SendCommentAsync(1, time, "测试").GetAwaiter().GetResult());
            Assert.Throws<DandanPlayException>(() => fixture.Client.SendCommentAsync(0, 1, "测试").GetAwaiter().GetResult());
            fixture.Settings.Danmaku.Enabled = false;
            Assert.Throws<DandanPlayException>(() => fixture.Client.SendCommentAsync(1, 1, "测试").GetAwaiter().GetResult());
            Assert.Equal(0, fixture.Transport.Requests.Count);
        }));

        Test("弹弹play：发送失败不跟随跳转、不重试且未知结果不伪装成功", () => InFixture(fixture =>
        {
            foreach (var response in new Func<HttpResponseMessage>[]
            {
                () => Redirect("https://comment.dandanplay.net/write"),
                () => Reply("fixture-secret", HttpStatusCode.BadGateway),
                () => Reply("fixture-secret", HttpStatusCode.TooManyRequests),
                () => Reply("""{"success":false,"errorCode":4,"errorMessage":"fixture-secret"}"""),
                () => Reply("""{"success":true,"errorCode":0}"""),
                () => Reply("""{"success":true,"errorCode":"bad","cid":1}"""),
                () => Reply("[]"),
                () => throw new HttpRequestException("fixture-secret"),
            })
            {
                fixture.Transport.Requests.Clear();
                fixture.Transport.Response = _ => response();
                var error = Assert.Catch<DandanPlayException>(() => fixture.Client.SendCommentAsync(1, 0, "测试").GetAwaiter().GetResult());
                Assert.DoesNotContain("fixture-secret", error.Message);
                Assert.Equal(1, fixture.Transport.Requests.Count);
            }
        }));

        Test("弹幕：发送时间扣除当前延迟，负位置保持未知", () =>
        {
            Assert.Equal(90d, DandanPlayClient.CommentTime(100, 10));
            Assert.Equal(110d, DandanPlayClient.CommentTime(100, -10));
            Assert.Equal(0d, DandanPlayClient.CommentTime(5, 10));
            Assert.True(double.IsNaN(DandanPlayClient.CommentTime(-1, 0)));
            Assert.True(double.IsNaN(DandanPlayClient.CommentTime(1, double.NaN)));
        });

        Test("弹弹play：超大发送回执提示结果未确认且不重试", () => InFixture(fixture =>
        {
            fixture.Transport.Response = _ =>
            {
                var response = Reply("{}");
                response.Content.Headers.ContentLength = DandanPlayClient.MaximumResponseBytes + 1L;
                return response;
            };
            var error = Assert.Catch<DandanPlayException>(() => fixture.Client.SendCommentAsync(1, 0, "测试").GetAwaiter().GetResult());
            Assert.Contains("结果未确认", error.Message);
            Assert.Equal(1, fixture.Transport.Requests.Count);
        }));

        Test("弹幕：原生发送消息严格校验长度和上下文，不执行文本中的命令", () =>
        {
            var payload = JsonSerializer.Serialize(new { context = new string('a', 32), requestId = "1", text = "中文; quit" });
            Assert.Equal("中文; quit", MpvDanmaku.ParseSend(payload)!.Text);
            var invalidText = JsonSerializer.Serialize(new { context = new string('a', 32), requestId = "recoverable", text = "bad\u0080" });
            Assert.Null(MpvDanmaku.ParseSend(invalidText));
            var parseEnvelope = typeof(MpvDanmaku).GetMethod("ParseSendEnvelope");
            Assert.NotNull(parseEnvelope);
            var envelope = parseEnvelope!.Invoke(null, [invalidText]);
            Assert.NotNull(envelope);
            Assert.NotNull(VideoWindowContract.Parse([MpvDanmaku.Send, payload]));
            foreach (var invalid in new[] { "[]", "{}", "bad", new string('a', 2049),
                JsonSerializer.Serialize(new { context = "old", requestId = "1", text = "测试" }),
                JsonSerializer.Serialize(new { context = new string('a', 32), requestId = "1", text = new string('字', 101) }) })
                Assert.Null(MpvDanmaku.ParseSend(invalid));
        });

        Test("弹幕：加载收据有文件序号、传输序号与条数，协议拒绝非法值", () =>
        {
            Assert.Equal(MpvDanmaku.Ready, VideoWindowContract.Parse([MpvDanmaku.Ready, "2"])?.Key);
            Assert.Equal(MpvDanmaku.Loaded, VideoWindowContract.Parse([MpvDanmaku.Loaded, "2:42:100"])?.Key);
            Assert.Null(VideoWindowContract.Parse([MpvDanmaku.Ready, "0"]));
            Assert.Null(VideoWindowContract.Parse([MpvDanmaku.Loaded, "2:-1:100"]));
            Assert.Null(VideoWindowContract.Parse([MpvDanmaku.Loaded, "2:42:x"]));
            Assert.Equal(MpvDanmaku.Menu, VideoWindowContract.Parse([MpvDanmaku.Menu, "open"])?.Key);
            Assert.Null(VideoWindowContract.Parse([MpvDanmaku.Menu, "anything"]));
        });

        Test("弹幕：脚本并入启动 scripts（与 uosc 合并），不再走异步 load-script", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), $"momoka-danmaku-scripts-{Guid.NewGuid():N}");
            try
            {
                var script = Path.Combine(root, "mpv-ui", "scripts", "momoka_danmaku.lua");
                Directory.CreateDirectory(Path.GetDirectoryName(script)!);
                File.WriteAllText(script, "");

                var ui = new List<KeyValuePair<string, string>>
                {
                    new("scripts", @"C:\app\mpv-ui\scripts\uosc"),
                    new("osc", "no")
                };
                var merged = LibMpvBackend.LaunchScripts(root, ui);
                Assert.Equal(1, merged.Count);
                Assert.Equal("scripts", merged[0].Key);
                Assert.Equal(@"C:\app\mpv-ui\scripts\uosc;" + script, merged[0].Value);

                var integrated = LibMpvBackend.LaunchScripts(root, null);
                Assert.Equal(1, integrated.Count);
                Assert.Equal(script, integrated[0].Value);

                // 装箱缺弹幕脚本时照旧只装 uosc；两者都缺就没有 scripts 项。
                File.Delete(script);
                var uiOnly = LibMpvBackend.LaunchScripts(root, ui);
                Assert.Equal(1, uiOnly.Count);
                Assert.Equal(@"C:\app\mpv-ui\scripts\uosc", uiOnly[0].Value);
                Assert.Equal(0, LibMpvBackend.LaunchScripts(root, null).Count);

                // 装配入口必须把弹幕脚本写进 initialize 之前的 scripts，而不是运行期 load-script。
                var directory = new DirectoryInfo(AppContext.BaseDirectory);
                while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                    directory = directory.Parent;
                Assert.NotNull(directory);
                var source = File.ReadAllText(Path.Combine(
                    directory!.FullName, "src", "Momoka.Core", "Playback", "LibMpvBackend.cs"));
                var coreDanmakuSession = File.ReadAllText(Path.Combine(directory.FullName,
                    "src", "Momoka.Core", "Danmaku", "DanmakuSession.Load.cs"));
                var coreDanmakuWire = File.ReadAllText(Path.Combine(directory.FullName,
                    "src", "Momoka.Core", "Mpv", "MpvDanmakuWire.cs"));
                var shellChrome = File.ReadAllText(Path.Combine(directory.FullName,
                    "src", "Momoka.Shell", "Views", "PlayerPage.Chrome.cs"));
                var shellPage = File.ReadAllText(Path.Combine(directory.FullName,
                    "src", "Momoka.Shell", "Views", "PlayerPage.xaml.cs"));
                var hostWindow = File.ReadAllText(Path.Combine(directory.FullName,
                    "src", "Momoka.Shell", "Windowing", "HostWindow.cs"));
                Assert.Contains("LaunchScripts(AppContext.BaseDirectory, uiOptions)", source);
                Assert.Contains("Signature(settings, playback, request, signatureUi)", source);
                Assert.Contains("Signature(settings, playback, next, signatureUi)", source);
                Assert.DoesNotContain("\"load-script\", MpvDanmaku", source);
                Assert.Contains("SetDanmakuWindowForm(fullscreen, _window?.MonitorSize().Height ?? 0);", shellChrome);
                Assert.Contains("SetDanmakuWindowForm(BigChrome, _window?.MonitorSize().Height ?? 0);", shellPage);
                Assert.Contains("case Native.WmMove:\n                var monitor = Native.MonitorFromWindow", hostWindow);
                Assert.Contains("case Native.WmDisplayChange:\n                GeometryChanged?.Invoke();", hostWindow);
                Assert.Contains("MpvDanmaku.WindowForm,", coreDanmakuWire);
                Assert.Contains("integrated ? _monitorHeight : 0", coreDanmakuSession);
                Assert.Contains("integrated ? _windowRevision : 0", coreDanmakuSession);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        });

        Test("弹幕：播放器视图模型只转发弹幕会话，不再持有匹配加载推送发送编排", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                directory = directory.Parent;
            Assert.NotNull(directory);
            var shell = Path.Combine(directory!.FullName, "src", "Momoka.Shell");
            var adapter = File.ReadAllText(Path.Combine(shell, "ViewModels", "PlayerViewModel.Danmaku.cs"));
            var player = File.ReadAllText(Path.Combine(shell, "ViewModels", "PlayerViewModel.cs"));
            var host = File.ReadAllText(Path.Combine(shell, "Services", "PlayerDanmakuHost.cs"));
            Assert.False(File.Exists(Path.Combine(shell, "ViewModels", "PlayerViewModel.DanmakuPanel.cs")));
            Assert.False(File.Exists(Path.Combine(shell, "ViewModels", "PlayerViewModel.DanmakuSend.cs")));
            Assert.Contains("new DanmakuSession(dandanPlay, Settings, _danmakuHost, _lifetime.Token, danmakuMatches)", player);
            Assert.Contains("_danmaku.PropertyChanged -= OnDanmakuPropertyChanged;", player);
            Assert.Contains("_danmaku.Dispose();", player);
            Assert.Contains("new PlayerDanmakuHost(", player);
            Assert.Contains("_danmaku.AutoMatchAsync(", adapter);
            Assert.Contains("_danmaku.ResetInput(", adapter);
            Assert.Contains("_danmaku.SendAsync()", adapter);
            Assert.Contains("_danmaku.Reset(item, item is null ? null : _parent)", adapter);
            Assert.Contains("_danmaku.HandlePanelRequestAsync(request)", adapter);
            Assert.DoesNotContain("SendCommentAsync(", adapter);
            Assert.DoesNotContain("_danmakuComments", adapter);
            Assert.DoesNotContain("MpvDanmaku.Begin", adapter);
            Assert.Contains("class PlayerDanmakuHost : IDanmakuPlaybackHost, IMpvDanmakuCommandReceiver", host);
            Assert.Contains("ShellPrefs.ApplyDanmaku", player);
        });

        Test("新增快捷键：旧用户自定义绑定优先，新增默认键不抢旧键", () =>
        {
            var bindings = new Dictionary<string, string> { ["toggle-mute"] = "D" };
            var resolved = ShortcutCatalog.Resolve(bindings);
            Assert.Equal("toggle-mute", ShortcutCatalog.Lookup(bindings, new("D", false, false, false)));
            Assert.True(resolved["toggle-danmaku"].IsEmpty);
            Assert.Equal(ShortcutCatalog.Actions.Count, resolved.Count);
            var rebound = ShortcutCatalog.Rebind(bindings, "toggle-danmaku", new("F12", true, true, true));
            Assert.Null(rebound.Conflict);
            Assert.Equal("toggle-danmaku", ShortcutCatalog.Lookup(rebound.Bindings, new("F12", true, true, true)));
            Assert.Equal("toggle-mute", ShortcutCatalog.Lookup(rebound.Bindings, new("D", false, false, false)));
        });

        Test("新增快捷键：两管线共用截图、轨道、逐帧与统计命令", () =>
        {
            Assert.Equal("screenshot,scaled+subtitles", string.Join(',', AdditionalShortcuts.Command("screenshot")!));
            Assert.Equal("cycle,sid,down", string.Join(',', AdditionalShortcuts.Command("subtitle-previous")!));
            Assert.Equal("cycle,aid", string.Join(',', AdditionalShortcuts.Command("audio-next")!));
            Assert.Equal("frame-back-step", AdditionalShortcuts.Command("frame-backward")![0]);
            Assert.Equal("seek,0,absolute+exact", string.Join(',', AdditionalShortcuts.Command("seek-start")!));
            Assert.Null(AdditionalShortcuts.Command("toggle-danmaku"));
            var native = VideoWindowShortcuts.Bindings(new Dictionary<string, string>());
            Assert.Equal("screenshot", native["s"]);
            Assert.Equal("frame-backward", native["E"]);
            Assert.Equal("toggle-danmaku", native["d"]);
            Assert.Equal("show-playback-info", native["Ctrl+i"]);
        });

        Test("弹幕：来源默认两个都用，未知值归一，地址与令牌限长", () =>
        {
            var settings = SettingsMigration.Normalize(new AppSettings { Danmaku = null! });
            Assert.Equal(DanmakuSourceMode.Both, settings.Danmaku.Source);
            Assert.Equal("", settings.Danmaku.DanmuApiBaseUrl);
            Assert.Equal("", settings.Danmaku.ProtectedDanmuApiToken);

            settings.Danmaku.Source = (DanmakuSourceMode)99;
            settings.Danmaku.DanmuApiBaseUrl = "  http://127.0.0.1:9321  ";
            settings.Danmaku.ProtectedDanmuApiToken = new string('x', 9000);
            SettingsMigration.Normalize(settings);
            Assert.Equal(DanmakuSourceMode.Both, settings.Danmaku.Source);
            Assert.Equal("http://127.0.0.1:9321", settings.Danmaku.DanmuApiBaseUrl);
            Assert.Equal(8192, settings.Danmaku.ProtectedDanmuApiToken.Length);
        });

        Test("弹幕：备份不导出 danmu_api 地址与令牌，恢复也不覆盖本机连接", () =>
        {
            var live = new AppSettings();
            live.Danmaku.Enabled = true;
            live.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            live.Danmaku.DanmuApiBaseUrl = "http://127.0.0.1:9321";
            live.Danmaku.ProtectedDanmuApiToken = "cipher-token";
            live.Danmaku.Opacity = 35;

            var backup = SettingsPreferences.ToBackupDocument(live);
            Assert.Equal(DanmakuSourceMode.Both, backup.Danmaku.Source);
            Assert.Equal("", backup.Danmaku.DanmuApiBaseUrl);
            Assert.Equal("", backup.Danmaku.ProtectedDanmuApiToken);
            Assert.Equal(35d, backup.Danmaku.Opacity);

            SettingsPreferences.Apply(live, new AppSettings());
            Assert.True(live.Danmaku.Enabled);
            Assert.Equal(DanmakuSourceMode.DanmuApi, live.Danmaku.Source);
            Assert.Equal("http://127.0.0.1:9321", live.Danmaku.DanmuApiBaseUrl);
            Assert.Equal("cipher-token", live.Danmaku.ProtectedDanmuApiToken);
            Assert.Equal(80d, live.Danmaku.Opacity);
        });

        Test("弹幕：来源包含关系、发送能力与可用性", () =>
        {
            Assert.True(DanmakuSourceRules.Includes(DanmakuSourceMode.DandanPlay, DanmakuSource.DandanPlay));
            Assert.False(DanmakuSourceRules.Includes(DanmakuSourceMode.DandanPlay, DanmakuSource.DanmuApi));
            Assert.True(DanmakuSourceRules.Includes(DanmakuSourceMode.DanmuApi, DanmakuSource.DanmuApi));
            Assert.True(DanmakuSourceRules.Includes(DanmakuSourceMode.Both, DanmakuSource.DandanPlay));
            Assert.True(DanmakuSourceRules.Includes(DanmakuSourceMode.Both, DanmakuSource.DanmuApi));
            Assert.True(DanmakuSourceRules.CanSend(DanmakuSourceMode.DandanPlay));
            Assert.False(DanmakuSourceRules.CanSend(DanmakuSourceMode.DanmuApi));
            Assert.True(DanmakuSourceRules.CanSend(DanmakuSourceMode.Both));

            var settings = new AppSettings();
            Assert.False(DanmakuSourceRules.IsAvailable(settings));
            settings.Danmaku.Enabled = true;
            settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            Assert.True(DanmakuSourceRules.IsAvailable(settings));
            settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            Assert.False(DanmakuSourceRules.IsAvailable(settings));
            settings.Danmaku.DanmuApiBaseUrl = "http://127.0.0.1:9321";
            Assert.True(DanmakuSourceRules.IsAvailable(settings));
            settings.Danmaku.Source = DanmakuSourceMode.Both;
            Assert.True(DanmakuSourceRules.IsAvailable(settings));
            settings.Danmaku.DanmuApiBaseUrl = "";
            Assert.True(DanmakuSourceRules.IsAvailable(settings));
            settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            Assert.False(DanmakuSourceRules.IsAvailable(settings));
            settings.Mpv.Backend = MpvBackendKind.ExternalMpv;
            settings.Danmaku.DanmuApiBaseUrl = "http://127.0.0.1:9321";
            Assert.False(DanmakuSourceRules.IsAvailable(settings));
        });

        Test("弹幕：danmu_api 地址只接受 http/https 完整地址，保留反代前缀", () =>
        {
            Assert.True(DanmuApiEndpoint.TryCreate("http://127.0.0.1:9321", out var baseUri, out var error), error);
            Assert.Equal("http://127.0.0.1:9321/", baseUri.AbsoluteUri);
            Assert.True(DanmuApiEndpoint.TryCreate("https://example.test/danmu", out baseUri, out error), error);
            Assert.Equal("https://example.test/danmu/", baseUri.AbsoluteUri);

            foreach (var bad in new[] { "", "127.0.0.1:9321", "ftp://host", "http://user:pass@host",
                "http://host/?q=1", "http://host/#frag", "http:///missing" })
                Assert.False(DanmuApiEndpoint.TryCreate(bad, out _, out _), bad);
        });

        Test("danmu_api：搜索走无令牌路径、不签名、不碰内置凭据", () => InFixture(fixture =>
        {
            UseDanmuApi(fixture);
            fixture.Transport.Response = _ => Reply(Search);
            var result = fixture.Client.SearchAsync("测试作品", "1", DanmakuSource.DanmuApi).GetAwaiter().GetResult();
            Assert.Equal(2, result.Episodes.Count);
            foreach (var episode in result.Episodes) Assert.Equal("2024-04-07", episode.AirDate);
            Assert.Equal(2, fixture.Transport.Requests.Count);
            var request = fixture.Transport.Requests[0];
            Assert.Equal("danmu.test", request.Uri.Host);
            Assert.Equal(9321, request.Uri.Port);
            Assert.Equal("/api/v2/search/episodes", request.Uri.AbsolutePath);
            Assert.Contains(Uri.EscapeDataString("测试作品"), request.Uri.Query);
            Assert.Contains("&episode=1", request.Uri.Query);
            var metadata = fixture.Transport.Requests[1];
            Assert.Equal("/api/v2/search/anime", metadata.Uri.AbsolutePath);
            Assert.Contains("keyword=" + Uri.EscapeDataString("测试作品"), metadata.Uri.Query);
            foreach (var entry in fixture.Transport.Requests)
            {
                Assert.False(entry.Headers.ContainsKey("X-AppId"));
                Assert.False(entry.Headers.ContainsKey("X-Timestamp"));
                Assert.False(entry.Headers.ContainsKey("X-Signature"));
                Assert.False(entry.Headers.ContainsKey("Authorization"));
                Assert.DoesNotContain("fixture-secret", entry.Uri.AbsoluteUri);
            }
        }));

        Test("danmu_api：按季筛选并带回首播日期", () => InFixture(fixture =>
        {
            UseDanmuApi(fixture);
            fixture.Transport.Response = request => request.Uri.AbsolutePath == "/api/v2/search/anime"
                ? Reply("""{"success":true,"errorCode":0,"animes":[{"animeId":23,"animeTitle":"测试作品","startDate":"2024-04-07"}]}""")
                : Reply(Search);
            var result = fixture.Client.SearchAsync("测试作品", "1", 2, new DanmakuAirDate(2024, 4, 7), DanmakuSource.DanmuApi)
                .GetAwaiter().GetResult();
            Assert.Equal(2, result.Episodes.Count);
            foreach (var episode in result.Episodes)
            {
                Assert.Equal(2, episode.Season);
                Assert.Equal("2024-04-07", episode.AirDate);
            }
            var metadata = fixture.Transport.Requests.Single(request => request.Uri.AbsolutePath == "/api/v2/search/anime");
            Assert.Contains("keyword=" + Uri.EscapeDataString("测试作品"), metadata.Uri.Query);
            Assert.Contains("season=2", metadata.Uri.Query);
        }));

        Test("danmu_api：首播日期按 startDate 过滤，筛空时忽略日期并说明", () => InFixture(fixture =>
        {
            UseDanmuApi(fixture);
            fixture.Transport.Response = request => request.Uri.AbsolutePath == "/api/v2/search/anime"
                ? Reply("""{"success":true,"errorCode":0,"animes":[{"animeId":23,"animeTitle":"测试作品","startDate":"2024-04-07"}]}""")
                : Reply(Search);
            // 自动填入的首播日期经常是整部剧的首播（第 2 季、剧场版都不在这一天）：筛空时退回不带日期，
            // 结果照给但标记出来，不能让面板看起来什么都没有。
            var mismatch = fixture.Client.SearchAsync("测试作品", null, null, new DanmakuAirDate(2025), DanmakuSource.DanmuApi)
                .GetAwaiter().GetResult();
            Assert.Equal(2, mismatch.Episodes.Count);
            Assert.True(mismatch.AirDateIgnored);
            var dayMismatch = fixture.Client.SearchAsync("测试作品", null, null, new DanmakuAirDate(2024, 4, 8), DanmakuSource.DanmuApi)
                .GetAwaiter().GetResult();
            Assert.Equal(2, dayMismatch.Episodes.Count);
            Assert.True(dayMismatch.AirDateIgnored);
            var match = fixture.Client.SearchAsync("测试作品", null, null, new DanmakuAirDate(2024, 4, 7), DanmakuSource.DanmuApi)
                .GetAwaiter().GetResult();
            Assert.Equal(2, match.Episodes.Count);
            Assert.False(match.AirDateIgnored);
            foreach (var episode in match.Episodes) Assert.Equal("2024-04-07", episode.AirDate);
            var yearOnly = fixture.Client.SearchAsync("测试作品", null, null, new DanmakuAirDate(2024), DanmakuSource.DanmuApi)
                .GetAwaiter().GetResult();
            Assert.Equal(2, yearOnly.Episodes.Count);
            Assert.False(yearOnly.AirDateIgnored);
            var invalid = Assert.Catch<DandanPlayException>(() =>
                fixture.Client.SearchAsync("测试作品", null, null, new DanmakuAirDate(2024, 13, 1), DanmakuSource.DanmuApi)
                    .GetAwaiter().GetResult());
            Assert.Contains("首播日期", invalid.Message);
        }));

        Test("danmu_api：弹幕不签名，缓存按来源与地址隔离", () => InFixture(fixture =>
        {
            UseDanmuApi(fixture);
            fixture.Settings.Danmaku.Source = DanmakuSourceMode.Both;
            fixture.Transport.Response = request => request.Uri.Host == "danmu.test"
                ? Reply("""{"count":1,"comments":[{"p":"1,1,0,[youku]","m":"来自 danmu_api"}]}""")
                : Reply(Comments);
            var dandan = fixture.Client.GetCommentsAsync(230001, false, DanmakuSource.DandanPlay).GetAwaiter().GetResult();
            var custom = fixture.Client.GetCommentsAsync(230001, false, DanmakuSource.DanmuApi).GetAwaiter().GetResult();
            Assert.Equal(3, dandan.Count);
            Assert.Equal("来自 danmu_api", custom.Single().Text);
            Assert.Equal(2, fixture.Transport.Requests.Count);
            Assert.True(fixture.Transport.Requests[0].Headers.ContainsKey("X-Signature"));
            Assert.False(fixture.Transport.Requests[1].Headers.ContainsKey("X-Signature"));
            fixture.Client.GetCommentsAsync(230001, false, DanmakuSource.DandanPlay).GetAwaiter().GetResult();
            fixture.Client.GetCommentsAsync(230001, false, DanmakuSource.DanmuApi).GetAwaiter().GetResult();
            Assert.Equal(2, fixture.Transport.Requests.Count);
            fixture.Settings.Danmaku.DanmuApiBaseUrl = "http://other.test:9321";
            fixture.Client.GetCommentsAsync(230001, false, DanmakuSource.DanmuApi).GetAwaiter().GetResult();
            Assert.Equal(3, fixture.Transport.Requests.Count);
        }));

        Test("danmu_api：地址无效、保存有旧令牌或来源未包含时不发请求", () => InFixture(fixture =>
        {
            fixture.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            var error = Assert.Catch<DandanPlayException>(() =>
                fixture.Client.SearchAsync("测试", null, DanmakuSource.DanmuApi).GetAwaiter().GetResult());
            Assert.Contains("服务地址", error.Message);
            Assert.Equal(0, fixture.Transport.Requests.Count);

            fixture.Settings.Danmaku.DanmuApiBaseUrl = "http://danmu.test:9321";
            fixture.Settings.Danmaku.ProtectedDanmuApiToken = "not-a-cipher";
            error = Assert.Catch<DandanPlayException>(() =>
                fixture.Client.SearchAsync("测试", null, DanmakuSource.DanmuApi).GetAwaiter().GetResult());
            Assert.Contains("清除", error.Message);
            Assert.Equal(0, fixture.Transport.Requests.Count);

            fixture.Settings.Danmaku.ProtectedDanmuApiToken = "";
            fixture.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            error = Assert.Catch<DandanPlayException>(() =>
                fixture.Client.SearchAsync("测试", null, DanmakuSource.DanmuApi).GetAwaiter().GetResult());
            Assert.Contains("来源", error.Message);
            Assert.Equal(0, fixture.Transport.Requests.Count);
        }));

        Test("danmu_api：旧令牌阻止搜索、匹配和读取，清除后只发无令牌请求", () => InFixture(fixture =>
        {
            UseDanmuApi(fixture);
            var danmaku = fixture.Settings.Danmaku;
            const string sentinel = "anonymous-danmu-regression";
            danmaku.ProtectedDanmuApiToken = fixture.Protector.Protect(sentinel);
            fixture.Transport.Response = _ => Reply(Search);

            foreach (var request in new Action[]
            {
                () => fixture.Client.SearchAsync("测试", null, DanmakuSource.DanmuApi).GetAwaiter().GetResult(),
                () => fixture.Client.MatchAsync("测试作品 S01E01").GetAwaiter().GetResult(),
                () => fixture.Client.GetCommentsAsync(1, false, DanmakuSource.DanmuApi).GetAwaiter().GetResult()
            })
            {
                var error = Assert.Catch<DandanPlayException>(request);
                Assert.Contains("清除", error.Message);
                Assert.DoesNotContain(sentinel, error.Message);
                Assert.Equal(0, fixture.Transport.Requests.Count);
            }
            Assert.False(DanmakuSourceRules.IsSourceReady(fixture.Settings, DanmakuSource.DanmuApi));
            danmaku.Source = DanmakuSourceMode.Both;
            Assert.True(DanmakuSourceRules.IsAvailable(fixture.Settings));
            Assert.Equal(DanmakuSource.DandanPlay, DanmakuSourceRules.AvailableSources(fixture.Settings).Single());

            danmaku.ProtectedDanmuApiToken = "";
            Assert.True(DanmakuSourceRules.IsSourceReady(fixture.Settings, DanmakuSource.DanmuApi));
            fixture.Client.SearchAsync("测试", null, DanmakuSource.DanmuApi).GetAwaiter().GetResult();
            var requestAfterClear = fixture.Transport.Requests[0];
            Assert.Equal("/api/v2/search/episodes", requestAfterClear.Uri.AbsolutePath);
            Assert.DoesNotContain(sentinel, requestAfterClear.Uri.AbsoluteUri);
            Assert.False(requestAfterClear.Headers.ContainsKey("Authorization"));
            var files = Directory.GetFiles(fixture.Cache);
            Assert.Equal(2, files.Length);
            foreach (var file in files)
            {
                Assert.DoesNotContain(sentinel, Path.GetFileName(file));
                Assert.DoesNotContain(sentinel, File.ReadAllText(file));
            }
        }));

        Test("danmu_api：401、403、404、限额与5xx只给来源提示，不回显正文", () => InFixture(fixture =>
        {
            UseDanmuApi(fixture);
            foreach (var (status, text) in new[]
            {
                (HttpStatusCode.Unauthorized, "鉴权"), (HttpStatusCode.Forbidden, "鉴权"),
                (HttpStatusCode.NotFound, "重新搜索"), (HttpStatusCode.TooManyRequests, "频繁"),
                (HttpStatusCode.BadGateway, "HTTP 502")
            })
            {
                fixture.Transport.Requests.Clear();
                fixture.Transport.Response = _ => Reply("fixture-secret", status);
                var error = Assert.Catch<DandanPlayException>(() =>
                    fixture.Client.SearchAsync("测试", null, DanmakuSource.DanmuApi).GetAwaiter().GetResult());
                Assert.Contains(text, error.Message);
                Assert.DoesNotContain("fixture-secret", error.Message);
                Assert.Equal(1, fixture.Transport.Requests.Count);
            }
        }));

        Test("danmu_api：弹幕请求不跟随跳转", () => InFixture(fixture =>
        {
            UseDanmuApi(fixture);
            fixture.Transport.Response = _ => Redirect("http://other.test/steal");
            Assert.Throws<DandanPlayException>(() =>
                fixture.Client.GetCommentsAsync(1, true, DanmakuSource.DanmuApi).GetAwaiter().GetResult());
            Assert.Equal(1, fixture.Transport.Requests.Count);
        }));

        Test("danmu_api：match 发送 fileName，保留全部待确认候选，未匹配返回空", () => InFixture(fixture =>
        {
            UseDanmuApi(fixture);
            fixture.Transport.Response = _ => Reply("""
                {"success":true,"errorCode":0,"isMatched":true,"matches":[
                  {"episodeId":10198,"animeTitle":"测试作品(2025)","episodeTitle":"第1集"},
                  {"episodeId":2,"animeTitle":"另一个","episodeTitle":"第1集"}]}
                """);
            var match = fixture.Client.MatchAsync("测试作品 (2025) S01E01").GetAwaiter().GetResult();
            Assert.True(match.Episodes.Select(row => row.EpisodeId).SequenceEqual([10198L, 2L]));
            Assert.Equal("测试作品(2025)", match.Episodes[0].AnimeTitle);
            Assert.False(match.HasMore);
            var request = fixture.Transport.Requests.Single();
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/v2/match", request.Uri.AbsolutePath);
            Assert.False(request.Headers.ContainsKey("X-AppId"));
            Assert.False(request.Headers.ContainsKey("X-Signature"));
            using (var body = JsonDocument.Parse(request.Body))
                Assert.Equal("测试作品 (2025) S01E01", body.RootElement.GetProperty("fileName").GetString());

            fixture.Transport.Requests.Clear();
            fixture.Transport.Response = _ => Reply("""{"success":true,"errorCode":0,"isMatched":false,"matches":[]}""");
            Assert.Equal(0, fixture.Client.MatchAsync("测试作品").GetAwaiter().GetResult().Episodes.Count);
            Assert.Equal(1, fixture.Transport.Requests.Count);
        }));

        Test("弹幕：danmu_api 自动匹配文件名带年份，续季按季集号匹配", () =>
        {
            var episode = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "凡人修仙传",
                IndexNumber = 1,
                ParentIndexNumber = 1,
                ProductionYear = 2020
            };
            Assert.True(DanmakuMatchRules.CanAutoMatch(episode));
            Assert.Equal("凡人修仙传 (2020) S01E01", DanmakuMatchRules.MatchFileName(episode));
            var noYear = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "凡人修仙传",
                IndexNumber = 2,
                ParentIndexNumber = 1
            };
            Assert.Equal("凡人修仙传 S01E02", DanmakuMatchRules.MatchFileName(noYear));

            var sequel = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "凡人修仙传",
                IndexNumber = 6,
                ParentIndexNumber = 2,
                ProductionYear = 2026
            };
            Assert.True(DanmakuMatchRules.CanAutoMatch(sequel));
            Assert.Equal("凡人修仙传 (2020) S02E06", DanmakuMatchRules.MatchFileName(sequel, 2020));

            var movie = new EmbyItem { Type = EmbyItemType.Movie, Name = "测试电影", ProductionYear = 2024 };
            Assert.True(DanmakuMatchRules.CanAutoMatch(movie));
            Assert.Equal("测试电影 (2024)", DanmakuMatchRules.MatchFileName(movie));

            Assert.Equal("测试电影", DanmakuMatchRules.WorkTitle(movie.Name));
            var standaloneVideoTypes = new[]
            {
                EmbyItemType.Video, EmbyItemType.MusicVideo, EmbyItemType.Trailer, EmbyItemType.Audio,
                EmbyItemType.Series, EmbyItemType.Season
            };
            foreach (var type in standaloneVideoTypes)
            {
                var unsupported = new EmbyItem { Type = type, Name = "电影" };
                Assert.False(DanmakuMatchRules.CanAutoMatch(unsupported), type);
                Assert.False(DanmakuMatchRules.Accepts(unsupported, new DandanPlayEpisode(1, "电影", "正片")), type);
                Assert.Equal(0, DanmakuMatchRules.Alternatives(unsupported,
                    [new DandanPlayEpisode(1, "电影", "正片")], 0, 2024).Count, type);
                Assert.Null(DanmakuMatchRules.UniqueMatch(unsupported,
                    [new DandanPlayEpisode(1, "电影", "正片")]));
                Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(unsupported,
                    [new DandanPlayEpisode(1, "电影", "正片")]));
            }
            var sequelEpisode = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "城际线",
                ParentIndexNumber = 2,
                IndexNumber = 7
            };
            var bareCollection = new DandanPlayEpisode(10, "城际线 Season 2", "全集合集");
            Assert.True(DanmakuMatchRules.CanAutoMatch(sequelEpisode));
            Assert.False(DanmakuMatchRules.Accepts(sequelEpisode, bareCollection, requireExplicitNumber: true));
            Assert.Null(DanmakuMatchRules.UniqueMatch(sequelEpisode, [bareCollection], requireExplicitNumber: true));
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(sequelEpisode, [bareCollection], requireExplicitNumber: true));
            Assert.Equal(0, DanmakuMatchRules.Alternatives(sequelEpisode, [bareCollection], 0, null).Count);
            var explicitEpisode = bareCollection with { EpisodeTitle = "S02E07" };
            Assert.True(DanmakuMatchRules.Accepts(sequelEpisode, explicitEpisode, requireExplicitNumber: true));
            Assert.Null(DanmakuMatchRules.UniqueMatch(sequelEpisode, [explicitEpisode], hasMore: true,
                requireExplicitNumber: true));
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(sequelEpisode, [explicitEpisode], hasMore: true,
                requireExplicitNumber: true));
            Assert.Equal(0, DanmakuMatchRules.Alternatives(sequelEpisode, [explicitEpisode], 0, null, hasMore: true).Count);

            foreach (var unavailable in new[]
            {
                new EmbyItem { Type = EmbyItemType.Episode, SeriesName = "测试", IndexNumber = 1, ParentIndexNumber = 0 },
                new EmbyItem { Type = EmbyItemType.Episode, SeriesName = "测试", ParentIndexNumber = 1 },
                new EmbyItem { Type = EmbyItemType.Series, Name = "测试" },
                new EmbyItem { Type = EmbyItemType.Season, Name = "测试" },
                new EmbyItem { Type = EmbyItemType.Video, Name = "测试" },
                new EmbyItem { Type = EmbyItemType.MusicVideo, Name = "测试" },
                new EmbyItem { Type = EmbyItemType.Trailer, Name = "测试" },
                new EmbyItem { Type = EmbyItemType.Audio, Name = "测试" }
            })
                Assert.False(DanmakuMatchRules.CanAutoMatch(unavailable), unavailable.Type);
        });

        Test("弹幕：danmu_api 自动匹配优先使用所属剧的年份", () =>
        {
            var episode = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "凡人修仙传",
                IndexNumber = 184,
                ParentIndexNumber = 1,
                ProductionYear = 2026
            };
            Assert.Equal("凡人修仙传 (2020) S01E184", DanmakuMatchRules.MatchFileName(episode, 2020));
            Assert.Equal("凡人修仙传 (2026) S01E184", DanmakuMatchRules.MatchFileName(episode));
            Assert.Equal("凡人修仙传 (2026) S01E184", DanmakuMatchRules.MatchFileName(episode, 0));

            var movie = new EmbyItem { Type = EmbyItemType.Movie, Name = "测试电影", ProductionYear = 2024 };
            Assert.Equal("测试电影 (2024)", DanmakuMatchRules.MatchFileName(movie, 2020));
        });

        Test("弹幕：TMDB 集号回退只接受明确集号且唯一的候选", () =>
        {
            var item = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "药屋少女的呢喃",
                IndexNumber = 55,
                ParentIndexNumber = 1
            };
            var target = new DandanPlayEpisode(55_055, "另译名 续篇", "S7 Maomao no Hitorigoto Episode 55", AnimeId: 7);
            var previous = target with { EpisodeId = 55_054, EpisodeTitle = "S6 Maomao no Hitorigoto Episode 54" };
            var unknown = target with { EpisodeId = 55_057, EpisodeTitle = "S8 The Bet" };
            DandanPlayEpisode? Match(params DandanPlayEpisode[] rows) =>
                DanmakuMatchRules.UniqueTmdbMatch(item, rows, requireExplicitNumber: true);
            Assert.Equal(target, Match(previous, target, unknown));
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(item, [target], hasMore: true, requireExplicitNumber: true));
            Assert.Null(Match(target, target with { EpisodeId = 75_055, AnimeId = 8 }));
            Assert.Null(Match(target with { AnimeTitle = "另译名 第二季" }));
            Assert.Null(Match(target with { EpisodeTitle = "S02E55 The Bet" }));
            Assert.Null(Match(previous, unknown));
            item.ParentIndexNumber = 2;
            var inlineSeason = target with { EpisodeTitle = "S02E55 The Bet" };
            Assert.Equal(inlineSeason, Match(inlineSeason));
            Assert.Null(Match(inlineSeason with { AnimeTitle = "另译名 第一季" }));
            Assert.Null(Match(target));
            var bare = target with { AnimeTitle = item.SeriesName! };
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(item, [bare], seasonTitle: item.SeriesName + " Season 2",
                requireExplicitNumber: true));
            Assert.Null(DanmakuMatchRules.UniqueMatch(item, [bare], seasonTitle: item.SeriesName + " Season 2",
                requireExplicitNumber: true));
            item.ParentIndexNumber = 0;
            Assert.Null(Match(target));
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(new EmbyItem { Type = EmbyItemType.Movie }, [target],
                requireExplicitNumber: true));
        });

        Test("弹幕：精确集号回退适配常见中英文剧集命名且拒绝错集", () =>
        {
            var item = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "测试作品",
                IndexNumber = 55,
                ParentIndexNumber = 1
            };
            foreach (var title in new[]
            {
                "【bilibili1】 第55集 赌注",
                "【renren】 第55话 赌局",
                "S01E55 The Bet",
                "Episode 55 The Bet",
                "EP55 The Bet"
            })
                Assert.Equal(55, DanmakuMatchRules.ExplicitEpisodeNumber(title), title);
            Assert.Null(DanmakuMatchRules.UniqueTmdbMatch(item,
                [new DandanPlayEpisode(7, "译名", "第7话 同名集")]));
            Assert.Null(DanmakuMatchRules.UniqueMatch(item,
                [new DandanPlayEpisode(7, "测试作品", "EP7 同名集")]));
        });

        Test("弹幕：danmu_api 文件名在单集缺剧名时借用所属剧名", () =>
        {
            // 飞牛单集详情可能只有集名；匹配要用所属剧名，不能拿「第 3 集」去搜。
            var episode = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                Name = "第 3 集",
                IndexNumber = 3,
                ParentIndexNumber = 1,
                ProductionYear = 2025
            };
            Assert.Equal("第 3 集 (2025) S01E03", DanmakuMatchRules.MatchFileName(episode));
            Assert.Equal("所属剧 (2020) S01E03", DanmakuMatchRules.MatchFileName(episode, 2020, "所属剧"));

            // 已有剧名时以条目自己的剧名为准，外部剧名不改写它。
            var named = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "原名",
                Name = "第 3 集",
                IndexNumber = 3,
                ParentIndexNumber = 1
            };
            Assert.Equal("原名 S01E03", DanmakuMatchRules.MatchFileName(named, null, "别的剧名"));

            // 电影没有所属剧，外部剧名不参与。
            var movie = new EmbyItem { Type = EmbyItemType.Movie, Name = "测试电影", ProductionYear = 2024 };
            Assert.Equal("测试电影 (2024)", DanmakuMatchRules.MatchFileName(movie, null, "所属剧"));
        });

        Test("弹幕：danmu_api 匹配结果核对显式集号", () =>
        {
            var episode = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "测试",
                IndexNumber = 1,
                ParentIndexNumber = 1
            };
            Assert.True(DanmakuMatchRules.Accepts(episode, new DandanPlayEpisode(1, "测试", "【youku】 第1集")));
            Assert.False(DanmakuMatchRules.Accepts(episode, new DandanPlayEpisode(1, "测试", "【bilibili1】 第22话 魔道争锋1")));
            Assert.True(DanmakuMatchRules.Accepts(episode, new DandanPlayEpisode(1, "测试", "第1话 标题")));
            Assert.True(DanmakuMatchRules.Accepts(episode, new DandanPlayEpisode(1, "测试", "魔道争锋1")));
            Assert.True(DanmakuMatchRules.Accepts(episode, new DandanPlayEpisode(1, "测试", "EP01 标题")));
            Assert.False(DanmakuMatchRules.Accepts(episode, null));
            Assert.Equal(22, DanmakuMatchRules.ExplicitEpisodeNumber("第22话 魔道争锋1"));
            Assert.Equal(1, DanmakuMatchRules.ExplicitEpisodeNumber("【youku】 第1集"));
            Assert.Equal(5, DanmakuMatchRules.ExplicitEpisodeNumber("S01E05 标题"));
            Assert.Equal(5, DanmakuMatchRules.ExplicitEpisodeNumber("s1e5 标题"));
            Assert.False(DanmakuMatchRules.Accepts(episode, new DandanPlayEpisode(1, "测试", "S01E05 标题")));
            episode.IndexNumber = 5;
            Assert.True(DanmakuMatchRules.Accepts(episode, new DandanPlayEpisode(1, "测试", "S01E05 标题")));
            Assert.Null(DanmakuMatchRules.ExplicitEpisodeNumber("2020年"));
            var movie = new EmbyItem { Type = EmbyItemType.Movie, Name = "测试" };
            Assert.True(DanmakuMatchRules.Accepts(movie, new DandanPlayEpisode(1, "测试", "第22话")));
        });

        Test("弹幕：预告、花絮和 PV 等非正片条目不能当成同集号正片", () =>
        {
            var episode = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "连载乙",
                IndexNumber = 110,
                ParentIndexNumber = 1
            };
            foreach (var extra in new[]
            {
                "【bilibili1】第110集预告",
                "【bilibili1】第110集 预告片",
                "【bilibili1】第110集 抢先看",
                "【bilibili1】第110集 花絮",
                "【bilibili1】第110集 彩蛋",
                "【bilibili1】第110集 PV1",
                "【预告】第110集",
                "【bilibili1】第58集预告",
            })
            {
                Assert.False(DanmakuMatchRules.Accepts(episode, new DandanPlayEpisode(1, "连载乙", extra)),
                    $"非正片条目不应通过集号校验：{extra}");
            }
            Assert.True(DanmakuMatchRules.Accepts(episode, new DandanPlayEpisode(1, "连载乙", "【bilibili1】第110集")));
            Assert.True(DanmakuMatchRules.Accepts(episode, new DandanPlayEpisode(1, "连载乙", "【bilibili1】第110话 决战28")));
            episode.IndexNumber = 10;
            Assert.True(DanmakuMatchRules.Accepts(episode, new DandanPlayEpisode(1, "怪盗作品", "【bilibili1】第10话 怪盗的预告信")));
            Assert.True(DanmakuMatchRules.Accepts(episode, new DandanPlayEpisode(1, "悬疑作品", "【bilibili1】第10话 幕后黑手")));
        });

        Test("danmu_api：按集数搜索返回错集或预告时回退完整目录按实际集号筛选", () => InFixture(fixture =>
        {
            UseDanmuApi(fixture);
            fixture.Transport.Response = request =>
            {
                if (request.Uri.AbsolutePath == "/api/v2/search/anime")
                    return Reply("""{"success":true,"errorCode":0,"animes":[{"animeId":101,"animeTitle":"连载甲：风起篇(2020)【国漫】from bilibili","startDate":"2020-01-01"},{"animeId":102,"animeTitle":"连载乙 年番1(2024)【国漫】from bilibili","startDate":"2024-01-01"},{"animeId":103,"animeTitle":"连载丙 篇章(2025)【国漫】from bilibili","startDate":"2025-01-01"}]}""");
                var query = request.Uri.Query;
                if (query.Contains(Uri.EscapeDataString("连载甲"), StringComparison.Ordinal))
                {
                    return query.Contains("episode=204", StringComparison.Ordinal)
                        ? Reply("""{"success":true,"errorCode":0,"animes":[{"animeId":101,"animeTitle":"连载甲：风起篇(2020)【国漫】from bilibili","episodes":[{"episodeId":101204,"episodeTitle":"【bilibili1】第156话 重返4"}]}]}""")
                        : Reply("""{"success":true,"errorCode":0,"animes":[{"animeId":101,"animeTitle":"连载甲：风起篇(2020)【国漫】from bilibili","episodes":[{"episodeId":101204,"episodeTitle":"【bilibili1】第156话 重返4"},{"episodeId":101301,"episodeTitle":"【bilibili1】第204话 决战28"},{"episodeId":101302,"episodeTitle":"【bilibili1】第204话预告"}]}]}""");
                }
                if (query.Contains(Uri.EscapeDataString("连载乙"), StringComparison.Ordinal))
                {
                    return query.Contains("episode=110", StringComparison.Ordinal)
                        ? Reply("""{"success":true,"errorCode":0,"animes":[{"animeId":102,"animeTitle":"连载乙 年番1(2024)【国漫】from bilibili","episodes":[{"episodeId":102110,"episodeTitle":"【bilibili1】第58集预告"}]}]}""")
                        : Reply("""{"success":true,"errorCode":0,"animes":[{"animeId":102,"animeTitle":"连载乙 年番1(2024)【国漫】from bilibili","episodes":[{"episodeId":102110,"episodeTitle":"【bilibili1】第58集预告"},{"episodeId":102219,"episodeTitle":"【bilibili1】第110集"},{"episodeId":102220,"episodeTitle":"【bilibili1】第110集预告"}]}]}""");
                }
                if (query.Contains(Uri.EscapeDataString("连载丙"), StringComparison.Ordinal))
                {
                    return query.Contains("episode=204", StringComparison.Ordinal)
                        ? Reply("""{"success":true,"errorCode":0,"animes":[]}""")
                        : Reply("""{"success":true,"errorCode":0,"animes":[{"animeId":103,"animeTitle":"连载丙 篇章(2025)【国漫】from bilibili","episodes":[{"episodeId":103028,"episodeTitle":"【bilibili1】第204话 终战"}]}]}""");
                }
                return Reply("""{"success":true,"errorCode":0,"animes":[{"animeId":104,"animeTitle":"未更新作品(2024) from bilibili","episodes":[{"episodeId":104058,"episodeTitle":"【bilibili1】第58集预告"}]}]}""");
            };

            var first = fixture.Client.SearchAsync("连载甲", "204", 1, null, DanmakuSource.DanmuApi).GetAwaiter().GetResult();
            Assert.Equal(1, first.Episodes.Count);
            Assert.Equal(101301L, first.Episodes[0].EpisodeId);
            Assert.Equal("【bilibili1】第204话 决战28", first.Episodes[0].EpisodeTitle);
            Assert.Equal(1, first.Episodes[0].Season);
            Assert.Equal("2020-01-01", first.Episodes[0].AirDate);

            var second = fixture.Client.SearchAsync("连载乙", "110", 1, null, DanmakuSource.DanmuApi).GetAwaiter().GetResult();
            Assert.Equal(1, second.Episodes.Count);
            Assert.Equal(102219L, second.Episodes[0].EpisodeId);
            Assert.Equal("【bilibili1】第110集", second.Episodes[0].EpisodeTitle);

            var splitArc = fixture.Client.SearchAsync("连载丙", "204", 1, null, DanmakuSource.DanmuApi).GetAwaiter().GetResult();
            Assert.Equal(1, splitArc.Episodes.Count);
            Assert.Equal(103028L, splitArc.Episodes[0].EpisodeId);

            var missing = fixture.Client.SearchAsync("未更新作品", "110", null, null, DanmakuSource.DanmuApi).GetAwaiter().GetResult();
            Assert.Equal(0, missing.Episodes.Count);
        }));

        Test("danmu_api：长篇连载带篇章或年番副标题时自动确认唯一正片候选并过滤预告", () =>
        {
            var itemA = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "连载甲",
                Name = "决战28",
                IndexNumber = 204,
                ParentIndexNumber = 1,
                ProductionYear = 2026
            };
            var matchedA = DanmakuMatchRules.Alternatives(itemA,
            [
                new DandanPlayEpisode(101204, "连载甲：风起篇(2020)【国漫】from bilibili", "【bilibili1】第156话 重返4"),
                new DandanPlayEpisode(101302, "连载甲：风起篇(2020)【国漫】from bilibili", "【bilibili1】第204话预告"),
                new DandanPlayEpisode(101301, "连载甲：风起篇(2020)【国漫】from bilibili", "【bilibili1】第204话 决战28"),
            ], 0, 2020);
            Assert.Equal(1, matchedA.Count);
            Assert.Equal(101301L, matchedA[0].EpisodeId);

            var itemB = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "连载乙",
                Name = "第110集",
                IndexNumber = 110,
                ParentIndexNumber = 1,
                ProductionYear = 2026
            };
            var matchedB = DanmakuMatchRules.Alternatives(itemB,
            [
                new DandanPlayEpisode(102110, "连载乙 年番1(2024)【国漫】from bilibili", "【bilibili1】第58集预告"),
                new DandanPlayEpisode(102219, "连载乙 年番1(2024)【国漫】from bilibili", "【bilibili1】第110集"),
                new DandanPlayEpisode(102220, "连载乙 年番1(2024)【国漫】from bilibili", "【bilibili1】第110集预告"),
            ], 0, 2024);
            Assert.Equal(1, matchedB.Count);
            Assert.Equal(102219L, matchedB[0].EpisodeId);

            // 两个不同篇章同集号、续季缺少季号、带错季号、以及早于剧首播或晚于本集播出年的衍生作都必须拒绝。
            Assert.Equal(0, DanmakuMatchRules.Alternatives(itemA,
            [
                new DandanPlayEpisode(101301, "连载甲：风起篇(2020)【国漫】from bilibili", "【bilibili1】第204话 决战28"),
                new DandanPlayEpisode(101399, "连载甲：星海篇(2020)【国漫】from youku", "【youku】第204话 决战28"),
            ], 0, 2020).Count);
            Assert.Equal(0, DanmakuMatchRules.Alternatives(itemA,
            [
                new DandanPlayEpisode(101301, "连载甲 第二季(2020)【国漫】from bilibili", "【bilibili1】第204话 决战28"),
            ], 0, 2020).Count);
            itemA.ParentIndexNumber = 2;
            Assert.Equal(0, DanmakuMatchRules.Alternatives(itemA,
            [
                new DandanPlayEpisode(101301, "连载甲：风起篇(2020)【国漫】from bilibili", "【bilibili1】第204话 决战28"),
            ], 0, 2020).Count);
            var spinOffItem = new EmbyItem
            {
                Type = EmbyItemType.Episode,
                SeriesName = "工作细胞",
                IndexNumber = 1,
                ParentIndexNumber = 1,
                ProductionYear = 2018
            };
            Assert.Equal(0, DanmakuMatchRules.Alternatives(spinOffItem,
            [
                new DandanPlayEpisode(10866, "工作细胞BLACK(2021)【日番】from bilibili", "【bilibili1】 第1话"),
            ], 0, 2018).Count);
        });

        Test("弹幕：合并两源按时间排序并保留四万条上限", () =>
        {
            var first = new[] { new DanmakuComment(10, 1, 0xFFFFFF, "A"), new DanmakuComment(30, 1, 0xFFFFFF, "C") };
            var second = new[] { new DanmakuComment(20, 1, 0xFFFFFF, "B"), new DanmakuComment(40, 1, 0xFFFFFF, "D") };
            var combined = DanmakuComments.Combine(first, second);
            Assert.Equal("10,20,30,40", string.Join(',', combined.Select(comment => comment.Time)));
            var many = Enumerable.Range(0, 50000).Select(index => new DanmakuComment(index, 1, 0xFFFFFF, $"C{index}"));
            Assert.Equal(40000, DanmakuComments.Combine(many).Count);
        });

        Test("弹幕：热力按秒聚合，超出时长和非法时间不进入统计", () =>
        {
            var comments = new[]
            {
                new DanmakuComment(0.2, 1, 0xFFFFFF, "a"),
                new DanmakuComment(0.8, 1, 0xFFFFFF, "b"),
                new DanmakuComment(1.1, 1, 0xFFFFFF, "c"),
                new DanmakuComment(9.5, 1, 0xFFFFFF, "d"),
                new DanmakuComment(10, 1, 0xFFFFFF, "late"),
                new DanmakuComment(11, 1, 0xFFFFFF, "later"),
                new DanmakuComment(-1, 1, 0xFFFFFF, "negative"),
                new DanmakuComment(double.NaN, 1, 0xFFFFFF, "nan"),
                new DanmakuComment(double.PositiveInfinity, 1, 0xFFFFFF, "infinity")
            };
            var heat = DanmakuHeat.Build(comments, 10);
            Assert.Equal(4, heat.Total);
            Assert.Equal(10d, heat.Duration);
            Assert.Equal(2, heat.PerSecond[0]);
            Assert.Equal(1, heat.PerSecond[1]);
            Assert.Equal(1, heat.PerSecond[9]);
            Assert.Equal(0, heat.PeakSecond);
            Assert.False(heat.IsEmpty);
        });

        Test("弹幕：热力切桶用95分位开方，尖峰不压平其他桶；5秒窗口按前后计数", () =>
        {
            var comments = new List<DanmakuComment>();
            for (var second = 0; second < 100; second++)
                for (var index = 0; index <= second % 10; index++)
                    comments.Add(new DanmakuComment(second + 0.5, 1, 0xFFFFFF, $"S{second}-{index}"));
            for (var index = 0; index < 1000; index++)
                comments.Add(new DanmakuComment(50.5, 1, 0xFFFFFF, $"P{index}"));

            var heat = DanmakuHeat.Build(comments, 100);
            Assert.Equal(1550, heat.Total);
            var levels = heat.Levels(100);
            Assert.Equal(100, levels.Length);
            Assert.True(levels.All(level => level is >= 0 and <= 1));
            Assert.Equal(1d, levels[50]);
            Assert.True(levels[9] > levels[0], "多弹幕的桶没有比少弹幕的桶高");
            Assert.True(levels[0] is > 0 and < 1, "95分位没有压住尖峰");
            Assert.Equal(1033, heat.CountAround(50, 5));
            Assert.Equal(0, heat.CountAround(0, 0));
        });

        Test("弹幕：没有弹幕、时长未知或非正数时热力为空", () =>
        {
            Assert.True(DanmakuHeat.Build([], 10).IsEmpty);
            Assert.True(DanmakuHeat.Build([new DanmakuComment(1, 1, 0xFFFFFF, "x")], 0).IsEmpty);
            Assert.True(DanmakuHeat.Build([new DanmakuComment(1, 1, 0xFFFFFF, "x")], -5).IsEmpty);
            Assert.True(DanmakuHeat.Build([new DanmakuComment(1, 1, 0xFFFFFF, "x")], double.NaN).IsEmpty);
            Assert.True(DanmakuHeat.Build([new DanmakuComment(1, 1, 0xFFFFFF, "x")], double.PositiveInfinity).IsEmpty);
            Assert.Equal(0, DanmakuHeat.Empty.Levels(10).Length);
            Assert.Equal(0, DanmakuHeat.Empty.CountAround(1, 5));
        });

        Test("弹幕：播放页热力层在滑杆之上、缓存之下，读数住在章节预览里", () =>
        {
            var xaml = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views", "PlayerPage.xaml"));
            var seek = xaml.IndexOf("x:Name=\"SeekSlider\"", StringComparison.Ordinal);
            var heat = xaml.IndexOf("x:Name=\"DanmakuHeat\"", StringComparison.Ordinal);
            var cache = xaml.IndexOf("x:Name=\"CacheBar\"", StringComparison.Ordinal);
            Assert.True(seek >= 0 && heat > seek && cache > heat, "热力层没有落在滑杆与缓存层之间");
            var peek = xaml.IndexOf("x:Name=\"ChapterPeek\"", StringComparison.Ordinal);
            var readout = xaml.IndexOf("x:Name=\"DanmakuHeatPeek\"", StringComparison.Ordinal);
            Assert.True(peek >= 0 && readout > peek, "热力读数没有放进章节预览");
        });

        Test("danmu_api 首播日期：完整日期、纯年份与本地校验", () =>
        {
            Assert.True(DanmakuAirDate.TryParse("2024-04-07", out var full));
            Assert.False(full.IsYearOnly);
            Assert.True(full.Matches("2024-04-07T00:00:00.000Z"));
            Assert.False(full.Matches("2024-04-08"));
            Assert.True(DanmakuAirDate.TryParse("2024/4/7", out var slashed));
            Assert.Equal(full, slashed);
            Assert.True(DanmakuAirDate.TryParse("2024", out var year));
            Assert.True(year.IsYearOnly);
            Assert.True(year.Matches("2024-04-07T00:00:00.000Z"));
            Assert.False(year.Matches("2025-04-07"));
            foreach (var invalid in new[] { "2024-13-01", "2024-02-30", "1700", "2101", "abc", "2024-04", "" })
                Assert.False(DanmakuAirDate.TryParse(invalid, out _));
        });

        Test("手动弹幕匹配缓存：跨实例读回、同媒体覆盖、来源身份不符不复用", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "momoka-danmaku-match-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = Path.Combine(root, "cache", "danmaku", "manual-matches.json");
                const string key = "server|episode|series:9|s1e2";
                var store = new DanmakuMatchStore(path);
                Assert.Null(store.Find(key));
                store.Save(new(key, DanmakuSource.DanmuApi, "http://danmu.test:9321/",
                    new DandanPlayEpisode(42, "作品", "第2话", 7, 1, "2024-04-07"), DateTimeOffset.UtcNow));
                var reopened = new DanmakuMatchStore(path);
                var found = reopened.Find(key);
                Assert.Equal(42, found!.Episode.EpisodeId);
                Assert.Equal(DanmakuSource.DanmuApi, found.Source);
                Assert.Equal(1, found.Episode.Season);
                Assert.Equal("2024-04-07", found.Episode.AirDate);
                Assert.Null(reopened.Find(key, DanmakuSource.DandanPlay, "dandanplay"));
                Assert.Null(reopened.Find("server|episode|series:9|s2e2"));

                reopened.Save(new(key, DanmakuSource.DandanPlay, "dandanplay",
                    new DandanPlayEpisode(43, "作品", "第2话"), DateTimeOffset.UtcNow));
                var replaced = new DanmakuMatchStore(path).Find(key);
                Assert.Equal(DanmakuSource.DandanPlay, replaced!.Source);
                Assert.Equal(43, replaced.Episode.EpisodeId);
                Assert.Null(new DanmakuMatchStore(path).Find(key, DanmakuSource.DanmuApi, "http://danmu.test:9321/"));

                File.WriteAllText(path, "{ broken");
                Assert.Null(new DanmakuMatchStore(path).Find(key));
                new DanmakuMatchStore(path).Save(new(key, DanmakuSource.DandanPlay, "dandanplay",
                    new DandanPlayEpisode(44, "作品", "第2话"), DateTimeOffset.UtcNow));
                Assert.Equal(44, new DanmakuMatchStore(path).Find(key)!.Episode.EpisodeId);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        });

        Test("手动弹幕匹配缓存：目录不存在时首次保存自动创建", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "momoka-danmaku-match-dir-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = Path.Combine(root, "cache", "danmaku", "manual-matches.json");
                const string key = "server|movie|tmdb:209867";
                new DanmakuMatchStore(path).Save(new(key, DanmakuSource.DandanPlay, "dandanplay",
                    new DandanPlayEpisode(45, "作品", "正片"), DateTimeOffset.UtcNow));
                Assert.True(File.Exists(path));
                Assert.Equal(45, new DanmakuMatchStore(path).Find(key)!.Episode.EpisodeId);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        });

        Test("手动弹幕匹配键：单集按剧与集号稳定，电影按 TMDB 共用", () =>
        {
            static EmbyItem Episode(string id, int season, int episode) => new()
            {
                Id = id,
                Type = EmbyItemType.Episode,
                SeriesId = "series-9",
                ParentIndexNumber = season,
                IndexNumber = episode,
            };
            Assert.Equal(DanmakuMatchKey.For(Episode("ep-1", 1, 2)), DanmakuMatchKey.For(Episode("ep-rencoded", 1, 2)));
            Assert.False(DanmakuMatchKey.For(Episode("ep-1", 1, 2)) == DanmakuMatchKey.For(Episode("ep-2", 2, 2)));
            static EmbyItem Movie(string id) => new()
            {
                Id = id,
                Type = EmbyItemType.Movie,
                Name = "作品",
                ProviderIds = { ["Tmdb"] = "209867" },
            };
            Assert.Equal(DanmakuMatchKey.For(Movie("movie-a")), DanmakuMatchKey.For(Movie("movie-b")));
            Assert.Equal("dandanplay", DanmakuMatchStore.SourceIdentity(DanmakuSource.DandanPlay, null));
            Assert.Equal("http://danmu.test:9321/",
                DanmakuMatchStore.SourceIdentity(DanmakuSource.DanmuApi, "http://danmu.test:9321"));
            Assert.Null(DanmakuMatchStore.SourceIdentity(DanmakuSource.DanmuApi, "not a url"));
        });
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return directory!.FullName;
    }

    private static HttpResponseMessage Reply(string body, HttpStatusCode code = HttpStatusCode.OK) => new(code)
    { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Redirect(string url)
    {
        var result = Reply("", HttpStatusCode.Redirect);
        result.Headers.Location = new Uri(url, UriKind.RelativeOrAbsolute);
        return result;
    }

    private static void UseDanmuApi(Fixture fixture, string address = "http://danmu.test:9321")
    {
        fixture.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
        fixture.Settings.Danmaku.DanmuApiBaseUrl = address;
    }

    private static void InFixture(Action<Fixture> action, bool withoutCredentials = false)
    {
        using var fixture = new Fixture(withoutCredentials: withoutCredentials);
        action(fixture);
    }

    private static void InBuiltInFixture(Action<Fixture> action) { using var fixture = new Fixture(builtIn: true); action(fixture); }

    private const string BuiltInKey = "yYvsbrP9o55bxzdEeh8kQVD9Gf25+rjX/BIndmDBcd8=";

    private static HttpResponseMessage CredentialReply(string appId, string secret, DateTimeOffset now,
        string key = BuiltInKey, string kid = "fixture-kid", long? expires = null)
    {
        var exp = expires ?? now.AddDays(7).ToUnixTimeSeconds();
        var plain = JsonSerializer.Serialize(new { appId, appSecret = secret, exp });
        var nonce = new byte[12];
        RandomNumberGenerator.Fill(nonce);
        var plainBytes = Encoding.UTF8.GetBytes(plain);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(Convert.FromBase64String(key), 16))
            aes.Encrypt(nonce, plainBytes, cipher, tag, Encoding.UTF8.GetBytes($"momoka-danmaku-credential-v1|{kid}|{exp}"));
        var data = Convert.ToBase64String([.. nonce, .. cipher, .. tag]);
        return Reply(JsonSerializer.Serialize(new { v = 1, kid, exp, data }));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "momoka-danmaku-tests-" + Guid.NewGuid().ToString("N"));
        public DateTimeOffset Now { get; set; } = new(2026, 10, 23, 0, 0, 0, TimeSpan.Zero);
        public AppSettings Settings { get; } = new();
        public Transport Transport { get; } = new();
        public string Cache => Path.Combine(_root, "cache");
        public FixedCredentialSource Credentials { get; } = new("fixture-app", "fixture-secret");
        public PrefixProtector Protector { get; } = new();
        public DandanPlayBuiltInCredentialSource? BuiltIn { get; }
        public DandanPlayClient Client { get; }

        /// <param name="builtIn">走真实的内置凭据来源（假端点），用于验证解密、换新与 401 重取。</param>
        /// <param name="withoutCredentials">不给任何凭据来源，用于验证「没有内置凭据」时的明确报错。</param>
        public Fixture(bool builtIn = false, bool withoutCredentials = false)
        {
            Settings.Danmaku.Enabled = true;
            if (builtIn)
                BuiltIn = new(Protector, Path.Combine(_root, "builtin-credential.bin"),
                    "https://credential.test/credential", BuiltInKey, Transport, () => Now);
            IDandanPlayCredentialSource? source = null;
            if (!withoutCredentials) source = BuiltIn is null ? Credentials : BuiltIn;
            Client = new(Settings, Cache, Transport, () => Now, source);
        }

        public void Dispose()
        {
            Client.Dispose();
            BuiltIn?.Dispose();
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
    }

    /// <summary>
    /// 固定凭据来源：产品里只有内置端点那一种实现，这里替掉它，好让签名、缓存与重定向的判据不被
    /// 「每条请求前先走一次假端点」带偏。
    /// </summary>
    private sealed class FixedCredentialSource(string appId, string secret) : IDandanPlayCredentialSource
    {
        public string AppId { get; set; } = appId;
        public string Secret { get; set; } = secret;
        public Task<DandanPlayCredential> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DandanPlayCredential(AppId, Secret, "fixture-kid"));
        public void Invalidate() { }
    }

    private sealed record Request(Uri Uri, IReadOnlyDictionary<string, string> Headers, HttpMethod Method, string Body);

    private sealed class Transport : HttpMessageHandler
    {
        public List<Request> Requests { get; } = [];
        public Func<Request, HttpResponseMessage> Response { get; set; } = _ => Reply(Search);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = new Request(request.RequestUri!, request.Headers.ToDictionary(pair => pair.Key, pair => string.Join(',', pair.Value), StringComparer.OrdinalIgnoreCase), request.Method, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            Requests.Add(snapshot);
            return Response(snapshot);
        }
    }

    private sealed class PrefixProtector : ISecretProtector
    {
        public string Protect(string plainText) => "cipher:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plainText));
        public string Unprotect(string cipherText) => Encoding.UTF8.GetString(Convert.FromBase64String(cipherText[7..]));
    }
}
