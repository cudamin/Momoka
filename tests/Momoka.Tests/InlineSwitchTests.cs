using Momoka.Configuration;
using Momoka.Mpv;
using Momoka.Playback;

namespace Momoka.Tests;

/// <summary>
/// 独占模式「同一个窗口换片」的判断（<see cref="InlineSwitch"/>，2026-09-19）。全部是纯数据：
/// 签名比什么、哪些属性要拨回去、这一票自己那几条怎么拼。执行只有 <c>LibMpvHandle.SwapToAsync</c>
/// 那几十行属性写，测试在这里把规则钉死 —— 换片错一位的代价是「新一集继承了上一集的宽高比/音量/
/// 字幕延迟」，屏上看不出来但下一集就是不对。
/// </summary>
internal static class InlineSwitchTests
{
    internal static void Register()
    {
        // 接管入口闸：交接（HandOver 完成旧收场信号）是快路的**正常入口** —— 那是叫醒监视去发停止
        // 上报，不是实例在收场。真正要挡的是用户叫停过、没交接但信号已完成、实例已销毁。从前这道
        // 闸把「已交接且信号已完成」也拒了，同窗换片整个被自己挡死。
        TestHarness.Test("换片接管：交接后照常接下一票，叫停与真收场才让位", () =>
        {
            Assert.True(InlineSwitch.CanTakeOver(stopRequested: false, handedOver: true, exitCompleted: true, destroyed: false),
                "已交接且旧信号完成 —— 正是快路的正常入口");
            Assert.True(InlineSwitch.CanTakeOver(stopRequested: false, handedOver: false, exitCompleted: false, destroyed: false),
                "正常播放中");
            Assert.False(InlineSwitch.CanTakeOver(stopRequested: true, handedOver: true, exitCompleted: true, destroyed: false),
                "用户叫停过，quit 在路上");
            Assert.False(InlineSwitch.CanTakeOver(stopRequested: false, handedOver: false, exitCompleted: true, destroyed: false),
                "没交接但信号完成 —— 文件真放完或报错，没有可接续的东西");
            Assert.False(InlineSwitch.CanTakeOver(stopRequested: false, handedOver: true, exitCompleted: true, destroyed: true),
                "实例已销毁");
            Assert.False(InlineSwitch.CanTakeOver(stopRequested: true, handedOver: false, exitCompleted: false, destroyed: false),
                "叫停优先于一切");
        });

        // 截图模板 2026-10-11 起是常量（MpvBaseline.ScreenshotTemplate）：片名由 mpv 在截图那一刻从
        // %{media-title} 展开，而 force-media-title 换片时照旧按新票重写 —— 所以模板没有随片的部分，
        // 不再出现在换片计划里，进启动基线也不会把集名不同的常规换集挡在签名那一步。
        TestHarness.Test("换片：截图模板不再随片重写，片名本体照旧", () =>
        {
            var withTemplate = Request() with
            {
                PlayerOptions =
                [
                    new("screenshot-directory", @"C:\shots"),
                    new("screenshot-format", "webp"),
                    new("screenshot-template", MpvBaseline.ScreenshotTemplate),
                ],
            };
            var perFile = InlineSwitch.PerFile(withTemplate).ToDictionary(entry => entry.Key, entry => entry.Value);
            Assert.False(perFile.ContainsKey("screenshot-template"),
                "模板是常量，没有随片的部分：换片不重写它，下一张截图的片名由 mpv 展开时取 force-media-title");
            Assert.True(perFile.ContainsKey("force-media-title"), "片名本体仍按新票重写，截图文件名跟着它走");

            var bare = InlineSwitch.PerFile(Request()).ToDictionary(entry => entry.Key, entry => entry.Value);
            Assert.False(bare.ContainsKey("screenshot-template"), "票里没有截图选项（功能没开）就更不该冒出模板");
        });

        // 签名逐项相等才允许同一个实例换片：管线、管线必需项、Lua UI 项、票里选项表的基线部分。
        // 任何一条不同都只能关窗重开 —— mpv 的启动选项在 initialize 之后改不动。
        TestHarness.Test("换片签名：四条全等才接，差一条就不接", () =>
        {
            var running = Signature(
                VideoPipelineKind.Standalone,
                [new("vo", "gpu-next"), new("hwdec", "d3d11va")],
                [new("osc", "no")],
                [new("osd-font", "sans-serif"), new("deband", "yes")]);

            Assert.True(InlineSwitch.SameSignature(running, running), "同样的签名必须相等");

            Assert.False(InlineSwitch.SameSignature(running, running with { Pipeline = VideoPipelineKind.Integrated }),
                "管线不同不接");
            Assert.False(InlineSwitch.SameSignature(running, running with { PipelineOptions = [new("vo", "gpu")] }),
                "管线必需项不同不接");
            Assert.False(InlineSwitch.SameSignature(running, running with { UiOptions = [new("osc", "yes")] }),
                "Lua UI 项不同不接");
            Assert.False(InlineSwitch.SameSignature(running, running with { BaselineOptions = [new("osd-font", "Arial")] }),
                "基线选项不同不接");
            Assert.False(InlineSwitch.SameSignature(running, running with
            {
                BaselineOptions = [new("deband", "yes"), new("osd-font", "sans-serif")],
            }), "顺序也算不同（mpv 按序解析重复选项）");
        });

        // 选项表里既不进签名的是两类：尾部那条着色器链（按票自带的条数掐掉），以及逐片运行期属性
        // （按名字摘掉）。链是运行期能改的（这个客户端本来就能在播时换档），deband 这类也是 —— 换片时
        // 按新票重写一遍即可。把它们算进去，「同一部剧里 720p 与 1080p 各一集」会白丢掉快路。
        TestHarness.Test("换片签名：链尾与逐片运行期属性都不算数", () =>
        {
            var options = new List<KeyValuePair<string, string>>
            {
                new("screenshot-template", MpvBaseline.ScreenshotTemplate),
                new("glsl-shaders", "a.hook"),
                new("deband", "yes"),
            };

            var baseline = LibMpvBackend.Baseline(options, chainOptions: 2);

            Assert.Equal(1, baseline.Count);
            Assert.Equal(("screenshot-template", MpvBaseline.ScreenshotTemplate), (baseline[0].Key, baseline[0].Value));

            // 链尾之外还剩截图模板与 deband；deband 跟着一集走，摘掉后只剩模板（它是常量，进基线）。
            var whole = LibMpvBackend.Baseline(options, chainOptions: 0);
            Assert.Equal(1, whole.Count);
            Assert.Equal("screenshot-template", whole[0].Key);
            Assert.Equal(0, LibMpvBackend.Baseline(options, chainOptions: 9).Count);
        });

        // 2026-11-29：同一部片的两个版本（4K HDR 2.39 ↔ 1080p SDR 16:9）与同剧规格不同的集数，
        // 差别全落在逐片输出项上（HDR 组、去色带参数、vf、裁切、插值/同步）。这些项换片时会重写，
        // 所以签名该相等、窗口不该重开 —— 生产签名的整链用例见 BackendLifecycleTests
        // 「换片签名：版本与片源规格差异不挡快路，启动项照旧挡」。

        // 「这一集改过、下一集不该继承」的名单必须盖住两类名字：画面菜单碰得到的属性，以及任何
        // 着色器链会碰的名字。少一个就是「上一集把画面拉成 16:9 / 加了滤镜 / 调了色，下一集照旧」。
        TestHarness.Test("跟着一集走的名字：菜单与着色器链碰过的都在名单里，位置类不在", () =>
        {
            foreach (var name in new[]
                     {
                         "video-aspect-override", "video-rotate", "video-zoom", "video-pan-x", "video-pan-y",
                         "panscan", "contrast", "brightness", "gamma", "saturation", "hue", "hwdec",
                         "interpolation", "deinterlace", "video-sync", "vf", "af", "audio-channels",
                         "sub-pos", "sub-scale", "sub-ass-override", "ab-loop-a", "ab-loop-b", "loop-file",
                         // 2026-11-29：随片源变化的输出项（版本切换/混规格集数靠它们复位）。
                         "tscale", "deband-threshold", "deband-range", "deband-grain",
                         "sub-hdr-peak", "image-subs-hdr-peak", "hdr-contrast-recovery",
                     })
                Assert.True(InlineSwitch.PerFilmNames.Contains(name), $"{name} 必须跟着一集走");

            foreach (var (name, _) in ShaderGroupCatalog.NeutralOptions)
                Assert.True(InlineSwitch.PerFilmNames.Contains(name), $"着色器链碰的 {name} 必须在名单里");

            // 位置类不是设置：换文件时 mpv 自己就拨回去了，写它反而把新片子拖到旧章节上。
            Assert.False(InlineSwitch.PerFilmNames.Contains("chapter"), "chapter 是位置不是设置");
            Assert.Equal(InlineSwitch.PerFilmNames.Count, InlineSwitch.PerFilmNames.Distinct().Count());

            // 启动签名用的就是这一批：名单上的名字一律不进签名。
            Assert.True(InlineSwitch.IsFilmScoped("deband"));
            Assert.True(InlineSwitch.IsFilmScoped("tscale"));
            Assert.False(InlineSwitch.IsFilmScoped("vo"));
            Assert.False(InlineSwitch.IsFilmScoped("profile"));
        });

        // 拨回去的值：新票说到的名字按新票（同一个名字出现多次取最后一次，与 mpv 解析重复选项一致），
        // 新票没说到就问 mpv 的出厂默认（选项在两集之间被改过时，下一集该跟上）；连 mpv 都没有默认值的
        // 那几个（实测：vf/af/glsl-shaders/cscale）兜空串 —— 漏了这一手，上一集的滤镜与着色器链会跟过来。
        TestHarness.Test("拨回原样：新票优先，其次是出厂默认，最后是空串兜底", () =>
        {
            var defaults = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["panscan"] = "0.0",
                ["sub-scale"] = "1",
                ["video-aspect-override"] = "no",
            };

            var next = Request() with
            {
                PlayerOptions =
                [
                    new("panscan", "1.0"),
                    new("sub-scale", "1.2"),
                    new("sub-scale", "1.5"),   // 最后一次出现才是 mpv 认的那个
                ],
            };

            var plan = InlineSwitch.FilmScoped(defaults, next).ToDictionary(entry => entry.Key, entry => entry.Value);

            Assert.Equal("1.0", plan["panscan"]);                       // 新票优先于出厂默认
            Assert.Equal("1.5", plan["sub-scale"]);                     // 重复项取最后一次
            Assert.Equal("no", plan["video-aspect-override"]);          // 新票没说 → 出厂默认
            Assert.Equal("", plan["glsl-shaders"]);                     // mpv 也没有默认值 → 空串（空链）
            Assert.Equal("", plan["vf"]);                               // 同上：没有滤镜
            Assert.Equal("", plan["cscale"]);                           // NeutralOptions 记的就是空串
            Assert.True(plan.ContainsKey("sub-delay"), "延迟这类固定名单上的名字也该有归属");
            Assert.Equal(InlineSwitch.PerFilmNames.Count, plan.Count);
        });

        // 2026-11-29：HDR 版本换到 SDR 版本（或反向）时，票里少掉/多出来的那一组必须显式拨回去 ——
        // 在新实例上「不发」= 保留上一版的值，HDR 直通会带到 SDR 片上，画面就偏了。
        TestHarness.Test("拨回原样：换到 SDR 版本时 HDR 与去色带参数回到出厂默认，反向按新票", () =>
        {
            var defaults = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["target-colorspace-hint"] = "auto",
                ["target-colorspace-hint-mode"] = "target",
                ["target-trc"] = "auto",
                ["target-prim"] = "auto",
                ["target-peak"] = "auto",
                ["tone-mapping"] = "auto",
                ["hdr-compute-peak"] = "auto",
                ["hdr-reference-white"] = "auto",
                ["sub-hdr-peak"] = "auto",
                ["image-subs-hdr-peak"] = "1000",
                ["hdr-contrast-recovery"] = "0",
                ["deband"] = "no",
                ["deband-threshold"] = "48",
                ["deband-range"] = "16",
                ["deband-grain"] = "32",
                ["tscale"] = "oversample",
                ["vf"] = "",
            };

            var sdr = Request() with { PlayerOptions = [new("deband", "no")] };
            var plain = InlineSwitch.FilmScoped(defaults, sdr).ToDictionary(entry => entry.Key, entry => entry.Value);
            Assert.Equal("auto", plain["target-colorspace-hint"]);
            Assert.Equal("target", plain["target-colorspace-hint-mode"]);
            Assert.Equal("auto", plain["target-trc"]);
            Assert.Equal("auto", plain["target-prim"]);
            Assert.Equal("auto", plain["target-peak"]);
            Assert.Equal("auto", plain["tone-mapping"]);
            Assert.Equal("1000", plain["image-subs-hdr-peak"]);
            Assert.Equal("0", plain["hdr-contrast-recovery"]);
            Assert.Equal("48", plain["deband-threshold"]);
            Assert.Equal("16", plain["deband-range"]);
            Assert.Equal("32", plain["deband-grain"]);
            Assert.Equal("oversample", plain["tscale"]);
            Assert.Equal("", plain["vf"]);

            var hdr = Request() with
            {
                PlayerOptions =
                [
                    new("target-colorspace-hint", "no"),
                    new("target-trc", "bt.1886"),
                    new("target-prim", "bt.709"),
                    new("tone-mapping", "bt.2390"),
                    new("deband", "yes"),
                    new("deband-threshold", "64"),
                ],
            };
            var tonemapped = InlineSwitch.FilmScoped(defaults, hdr).ToDictionary(entry => entry.Key, entry => entry.Value);
            Assert.Equal("no", tonemapped["target-colorspace-hint"]);
            Assert.Equal("bt.1886", tonemapped["target-trc"]);
            Assert.Equal("bt.709", tonemapped["target-prim"]);
            Assert.Equal("bt.2390", tonemapped["tone-mapping"]);
            Assert.Equal("64", tonemapped["deband-threshold"]);
            Assert.Equal("auto", tonemapped["target-peak"]);      // 这一版没指定峰值 → 出厂值，不是上一版的
        });

        TestHarness.Test("同窗换片：HDR 转 SDR 清掉目标和亮度残留，再换 HDR 重读全局偏好", () =>
        {
            var (item, connection) = HdrSourceTests.Movie();
            var settings = new AppSettings();
            settings.Mpv.Pipeline = VideoPipelineKind.Standalone;
            var video = settings.Video;
            video.HdrMode = "passthrough";
            video.IccProfileAuto = true;
            video.HdrPeakNits = 780;
            video.HdrReferenceWhiteNits = 185;
            video.HdrSubtitleNits = 150;
            video.HdrImageSubtitleNits = 225;
            var planner = new PlaybackPlanner(settings, new ShaderGroupResolver(settings.Shaders));
            var screen = new HdrDisplay("A", 1, true, true);
            PlaybackRequest Plan(string id) => planner.Plan(new PlaybackTicket
            {
                Item = item,
                Source = item.MediaSources.Single(source => source.Id == id)
            }, connection);
            PlaybackLaunchSignature Launch(PlaybackRequest request) =>
                Signature(settings.Mpv.Pipeline, [], [], LibMpvBackend.Baseline(request.PlayerOptions, request.ShaderOptionCount));
            var defaults = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["sub-hdr-peak"] = "auto",
                ["image-subs-hdr-peak"] = "1000"
            };
            var first = Plan("2");
            var live = InlineSwitch.FilmScoped(defaults, first).ToDictionary(pair => pair.Key, pair => pair.Value);
            // 独占窗口在起播时还没有屏幕读数。轨道解码后才有足够信息申请 PQ 目标。
            void Decoded(VideoRange range)
            {
                var output = HdrOutput.Decide(HdrPreferences.Capture(video), range, screen);
                foreach (var (key, value) in HdrOptions.TargetOptions(output)) live[key] = value;
            }

            Decoded(VideoRange.Pq);
            Assert.Equal("pq", live["target-trc"]);
            Assert.Equal("780", live["target-peak"]);
            Assert.Equal("185", live["hdr-reference-white"]);
            Assert.Equal("150", live["sub-hdr-peak"]);
            Assert.Equal("225", live["image-subs-hdr-peak"]);

            video.HdrReferenceWhiteNits = video.HdrSubtitleNits = video.HdrImageSubtitleNits = null;
            var next = Plan("1");
            Assert.True(InlineSwitch.SameSignature(Launch(first), Launch(next)));
            foreach (var (key, value) in InlineSwitch.FilmScoped(defaults, next)) live[key] = value;
            Assert.Equal("bt.1886", live["target-trc"]);
            Assert.Equal("bt.709", live["target-prim"]);
            Assert.Equal("no", live["target-colorspace-hint"]);
            Assert.Equal("auto", live["target-peak"]);
            Assert.Equal("auto", live["hdr-reference-white"]);
            Assert.Equal("auto", live["sub-hdr-peak"]);
            Assert.Equal("1000", live["image-subs-hdr-peak"]);
            Assert.Equal("yes", live["icc-profile-auto"]);

            var last = Plan("3");
            Assert.True(InlineSwitch.SameSignature(Launch(next), Launch(last)));
            foreach (var (key, value) in InlineSwitch.FilmScoped(defaults, last)) live[key] = value;
            Assert.Equal("bt.1886", live["target-trc"]);
            Assert.Equal("auto", live["target-peak"]);
            Assert.Equal("no", live["icc-profile-auto"]);
            Decoded(VideoRange.Hlg);
            Assert.Equal("pq", live["target-trc"]);
            Assert.Equal("bt.2020", live["target-prim"]);
            Assert.Equal("yes", live["target-colorspace-hint"]);
            Assert.Equal("target", live["target-colorspace-hint-mode"]);
            Assert.Equal("780", live["target-peak"]);
            Assert.Equal("no", live["icc-profile-auto"]);
        });

        // 这一票自己那几条：轨道是「显式写了就照写，没写就 auto」，外挂字幕是替换语义（上一集的
        // 外挂字幕不能跟过来），最后一定把 pause 放回 no（上一集是暂停着被换掉的）。
        TestHarness.Test("这一票自己的属性：轨道 auto/显式、字幕替换、pause 归位", () =>
        {
            var bare = InlineSwitch.PerFile(Request()).ToDictionary(entry => entry.Key, entry => entry.Value);

            Assert.Equal("auto", bare["aid"]);
            Assert.Equal("auto", bare["sid"]);
            Assert.Equal("", bare["sub-files"]);
            Assert.Equal("", bare["alang"]);
            Assert.Equal("", bare["slang"]);
            Assert.Equal("0", bare["start"]);
            Assert.Equal("no", bare["pause"]);

            var chosen = InlineSwitch.PerFile(Request() with
            {
                AudioId = 2,
                SubtitleId = 5,
                StartSeconds = 754.25,
                AudioLanguage = "jpn",
                SubtitleLanguage = "chi",
                ExternalSubtitles = [new Uri("http://server/a,b.srt"), new Uri("http://server/c.srt")],
            }).ToDictionary(entry => entry.Key, entry => entry.Value);

            Assert.Equal("2", chosen["aid"]);
            Assert.Equal("5", chosen["sid"]);
            Assert.Equal("754.25", chosen["start"]);                               // 小数点永远是点
            Assert.Equal("jpn", chosen["alang"]);
            Assert.Equal("chi", chosen["slang"]);
            // sub-files 是 file-list：分号分隔，逗号是路径里的普通字符（不转义、不切分）——
            // 对随包 libmpv 实测过。两条外挂字幕拼成分号分隔的一串。
            Assert.Equal("http://server/a,b.srt;http://server/c.srt", chosen["sub-files"]);
            Assert.Equal("no", chosen["pause"]);

            var muted = InlineSwitch.PerFile(Request() with { SubtitlesDisabled = true })
                .ToDictionary(entry => entry.Key, entry => entry.Value);
            Assert.Equal("no", muted["sid"]);                                      // 明确关字幕 ≠ 没表态
        });
    }

    private static PlaybackLaunchSignature Signature(
        VideoPipelineKind pipeline,
        IReadOnlyList<KeyValuePair<string, string>> pipelineOptions,
        IReadOnlyList<KeyValuePair<string, string>> uiOptions,
        IReadOnlyList<KeyValuePair<string, string>> baseline) =>
        new(pipeline, pipelineOptions, uiOptions, [], baseline);

    private static PlaybackRequest Request() => new()
    {
        MediaUrl = new Uri("http://server/emby/Videos/1/stream.mkv"),
        Title = "与你相恋到生命尽头 S01E08",
    };
}
