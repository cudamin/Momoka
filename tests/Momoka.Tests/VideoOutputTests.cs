using System.Text.Json;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class VideoOutputTests
{
    public static void Register()
    {
        HdrSourceTests.Register();

        Test("硬件解码：合并软件解码选项后旧空值与未知值仍关闭硬解", () =>
        {
            foreach (var stored in new[] { "", " ", "no", " NO ", "unknown-decoder" })
            {
                var settings = new AppSettings();
                settings.Video.HardwareDecoding = stored;
                SettingsMigration.Normalize(settings);
                Assert.Equal("no", settings.Video.HardwareDecoding);
                Assert.True(MpvOutputOptions.HardwareDecoders.Any(choice => choice.Value == settings.Video.HardwareDecoding));
                var output = Last(MpvOutputOptions.Build(settings.Video, settings.Audio));
                Assert.Equal("no", output.GetValueOrDefault("hwdec", ""));
                SettingsMigration.Normalize(settings);
                Assert.Equal("no", settings.Video.HardwareDecoding, "再次加载不能把软解换成新装默认的硬解");
            }
        });

        Test("硬件解码：去重保留独立解码模式与新装默认", () =>
        {
            Assert.False(MpvOutputOptions.HardwareDecoders.Any(choice => choice.Value.Length == 0), "不指定与关闭不再重复展示");
            Assert.Equal(1, MpvOutputOptions.HardwareDecoders.Count(choice => choice.Value == "no"));
            foreach (var choice in MpvOutputOptions.HardwareDecoders)
            {
                var settings = new AppSettings();
                settings.Video.HardwareDecoding = choice.Value.ToUpperInvariant();
                SettingsMigration.Normalize(settings);
                Assert.Equal(choice.Value, settings.Video.HardwareDecoding, "保留每种明确指定的硬解及复制模式");
                var output = Last(MpvOutputOptions.Build(settings.Video, settings.Audio));
                Assert.Equal(choice.Value, output.GetValueOrDefault("hwdec", ""));
            }
            Assert.Equal("auto-copy-safe", SettingsMigration.Normalize(new AppSettings()).Video.HardwareDecoding);
        });

        Test("视频设置：识别到的选项必须写成内核接受的规范大小写", () =>
        {
            var settings = new AppSettings();
            settings.Video.QualityPreset = " FAST ";
            settings.Video.Renderer = "GPU-NEXT";
            settings.Video.GpuApi = "D3D11";
            settings.Video.HardwareDecoding = "AUTO-SAFE";
            settings.Video.OutputLevels = "FULL";
            settings.Video.VideoSync = "DISPLAY-RESAMPLE";
            settings.Video.Tscale = "MITCHELL";
            settings.Video.Dither = "Fruit";
            settings.Video.Deband = "AUTO";
            settings.Video.HdrMode = "TONEMAP";
            settings.Video.DeinterlaceMode = "AUTO";
            settings.Video.DitherDepth = "AUTO";
            settings.Video.DebandStrength = "HIGH";
            settings.Video.ToneMapping = "Spline";
            settings.Video.HdrComputePeak = "YES";
            SettingsMigration.Normalize(settings);
            Assert.Equal("fast", settings.Video.QualityPreset);
            Assert.Equal("gpu-next", settings.Video.Renderer);
            Assert.Equal("d3d11", settings.Video.GpuApi);
            Assert.Equal("auto-safe", settings.Video.HardwareDecoding);
            Assert.Equal("full", settings.Video.OutputLevels);
            Assert.Equal("display-resample", settings.Video.VideoSync);
            Assert.Equal("mitchell", settings.Video.Tscale);
            Assert.Equal("fruit", settings.Video.Dither);
            Assert.Equal("auto", settings.Video.Deband);
            Assert.Equal("tonemap", settings.Video.HdrMode);
            Assert.Equal("auto", settings.Video.DeinterlaceMode);
            Assert.Equal("auto", settings.Video.DitherDepth);
            Assert.Equal("high", settings.Video.DebandStrength);
            Assert.Equal("spline", settings.Video.ToneMapping);
            Assert.Equal("yes", settings.Video.HdrComputePeak);
        });

        Test("视频设置：缺字段保留装机默认，空白和未知选项按各自规则回退并能保存重读", () =>
        {
            var root = Directory.CreateTempSubdirectory("video-options-");
            try
            {
                var store = new SettingsStore(new AppPaths(root.FullName), PassthroughSecretProtector.Instance);
                var file = store.Paths.SettingsFile;
                File.WriteAllText(file, """{"SchemaVersion":29,"Video":{"Deinterlace":true}}""");
                var legacy = store.LoadStrict().Video;
                Assert.Equal("auto-copy-safe", legacy.HardwareDecoding);
                Assert.Equal("yes", legacy.DeinterlaceMode);

                foreach (var stored in new[] { null, "", "  ", "unknown" })
                {
                    var video = new
                    {
                        QualityPreset = stored,
                        Tscale = stored,
                        HardwareDecoding = stored,
                        Renderer = stored,
                        DeinterlaceMode = stored,
                        DitherDepth = stored,
                        DebandStrength = stored,
                        Interpolation = true,
                        Dither = " FrUiT ",
                        Deband = " YES "
                    };
                    File.WriteAllText(file, JsonSerializer.Serialize(new { SchemaVersion = 29, Video = video }));
                    var loaded = store.LoadStrict();
                    Check(loaded);
                    store.Save(loaded);
                    Check(store.Load());
                    Check(store.ReadBackup(store.Paths.SettingsBackupFile));
                }
            }
            finally { root.Delete(recursive: true); }

            static void Check(AppSettings settings)
            {
                var video = settings.Video;
                Assert.Equal("default", video.QualityPreset);
                Assert.Equal("oversample", video.Tscale);
                Assert.Equal("no", video.HardwareDecoding);
                Assert.Equal("", video.Renderer);
                Assert.Equal("no", video.DeinterlaceMode);
                Assert.Equal("auto", video.DitherDepth);
                Assert.Equal("low", video.DebandStrength);
                var output = Last(MpvOutputOptions.Build(video, settings.Audio));
                Assert.False(output.ContainsKey("profile"));
                Assert.False(output.ContainsKey("deinterlace"));
                Assert.Equal("no", output["hwdec"]);
                Assert.Equal("oversample", output["tscale"]);
                Assert.Equal("fruit", output["dither"]);
                Assert.Equal("auto", output["dither-depth"]);
                Assert.Equal("1", output["deband-iterations"]);
            }
        });

        Test("插值：三档选择保留偏好并使用内核接受的大小写", () =>
        {
            Assert.Equal("oversample,mitchell,bicubic", string.Join(",", MpvOutputOptions.InterpolationKernels.Select(choice => choice.Value)));
            foreach (var kernel in new[] { "oversample", "mitchell", "bicubic" })
            {
                var settings = new AppSettings();
                settings.Video.Interpolation = true;
                settings.Video.Tscale = $" {kernel.ToUpperInvariant()} ";
                SettingsMigration.Normalize(settings);
                Assert.Equal(kernel, settings.Video.Tscale);
                var output = Last(MpvOutputOptions.Build(settings.Video, settings.Audio));
                Assert.Equal(kernel, output["tscale"]);
                Assert.Equal("yes", output["interpolation"]);
            }
        });

        Test("插值：移除的旧算法回到过采样且不改变插值开关", () =>
        {
            foreach (var stored in new[] { "catmull_rom", " CATMULL_ROM ", "spline36", " SPLINE36 ", "lanczos", " LANCZOS " })
            {
                foreach (var enabled in new[] { false, true })
                {
                    var settings = new AppSettings();
                    settings.Video.Interpolation = enabled;
                    settings.Video.Tscale = stored;
                    SettingsMigration.Normalize(settings);
                    Assert.Equal("oversample", settings.Video.Tscale);
                    Assert.Equal(enabled, settings.Video.Interpolation);
                    var output = Last(MpvOutputOptions.Build(settings.Video, settings.Audio));
                    Assert.Equal(enabled, output.ContainsKey("tscale"));
                    if (enabled) Assert.Equal("oversample", output["tscale"]);
                    SettingsMigration.Normalize(settings);
                    Assert.Equal("oversample", settings.Video.Tscale, "再次加载仍保留回退结果");
                }
            }
        });

        Test("视频设置：大小写变体归一后仍执行明确的 HDR 与去色带语义", () =>
        {
            var settings = new AppSettings();
            settings.Video.HdrMode = "TONEMAP";
            settings.Video.Deband = "YES";
            settings.Video.DeinterlaceMode = "YES";
            settings.Video.IccProfileAuto = true;
            SettingsMigration.Normalize(settings);
            var output = Last(MpvOutputOptions.Build(settings.Video, settings.Audio, source: new(3840, 2160, 10, 24, true)));
            Assert.Equal("bt.1886", output.GetValueOrDefault("target-trc", ""));
            Assert.Equal("bt.709", output.GetValueOrDefault("target-prim", ""));
            Assert.Equal("yes", output.GetValueOrDefault("deband", ""));
            Assert.Equal("yes", output.GetValueOrDefault("deinterlace", ""));
            Assert.False(output.ContainsKey("icc-profile-auto"));
        });

        Test("HDR 菜单：不能仅切标记却继续保留 SDR 目标", () =>
        {
            var hdr = PlayerMenuCatalog.Flatten(PlayerMenuCatalog.Root).Single(node => node.Label == "HDR 相关");
            var modes = hdr.Children.SingleOrDefault(node => node.Label == "输出模式");
            Assert.True(modes is not null, "应提供成套输出模式，而不是只 cycle 色彩空间标记");
            var current = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["target-trc"] = "bt.1886",
                ["target-prim"] = "bt.709",
                ["target-peak"] = "600",
                ["icc-profile-auto"] = "yes",
                ["target-colorspace-hint"] = "no"
            };
            var output = modes!.Children.Single(node => node.Label.StartsWith("HDR 输出", StringComparison.Ordinal));
            Apply(output, current);
            Assert.Equal("auto", current["target-trc"]);
            Assert.Equal("auto", current["target-prim"]);
            Assert.Equal("auto", current["target-peak"]);
            Assert.Equal("auto", current["target-colorspace-hint"]);
            Assert.Equal("target", current["target-colorspace-hint-mode"]);
            Assert.Equal("no", current["icc-profile-auto"]);
            Assert.False(current.ContainsKey("tone-mapping"), "不能强制截高光");
            Apply(modes.Children.Single(node => node.Label == "映射到 SDR"), current);
            Assert.Equal("bt.1886", current["target-trc"]);
            Assert.Equal("bt.709", current["target-prim"]);
            Assert.Equal("auto", current["target-peak"]);
            Assert.Equal("no", current["target-colorspace-hint"]);
        });

        Test("HDR：四个亮度必须归一为内核接受的整数，对比度保留小数", () =>
        {
            var settings = new AppSettings();
            settings.Video.HdrMode = "passthrough";
            settings.Video.HdrPeakNits = 650.5;
            settings.Video.HdrReferenceWhiteNits = 203.4;
            settings.Video.HdrSubtitleNits = 150.5;
            settings.Video.HdrImageSubtitleNits = 220.6;
            settings.Video.HdrContrastRecovery = 0.55;
            SettingsMigration.Normalize(settings);
            Assert.Equal(651d, settings.Video.HdrPeakNits);
            Assert.Equal(203d, settings.Video.HdrReferenceWhiteNits);
            Assert.Equal(151d, settings.Video.HdrSubtitleNits);
            Assert.Equal(221d, settings.Video.HdrImageSubtitleNits);
            Assert.Equal(0.55, settings.Video.HdrContrastRecovery);
        });

        Test("HDR：未经保存的手动亮度同样只向内核发送整数", () =>
        {
            var video = new VideoSettings
            {
                HdrMode = "passthrough",
                HdrPeakNits = 650.5,
                HdrReferenceWhiteNits = 203.4,
                HdrSubtitleNits = 150.5,
                HdrImageSubtitleNits = 220.6,
                HdrContrastRecovery = 0.55
            };
            var output = Last(HdrOptions.Build(video, new SourceProfile(3840, 2160, 10, 24, true)));
            Assert.Equal("651", output["target-peak"]);
            Assert.Equal("203", output["hdr-reference-white"]);
            Assert.Equal("151", output["sub-hdr-peak"]);
            Assert.Equal("221", output["image-subs-hdr-peak"]);
            Assert.Equal("0.55", output["hdr-contrast-recovery"]);
        });

        Test("HDR：四个亮度参数独立且不会挤进 SDR 的 HDR 峰值", () =>
        {
            var video = new VideoSettings
            {
                HdrMode = "passthrough",
                HdrPeakNits = 600,
                HdrReferenceWhiteNits = 180,
                HdrSubtitleNits = 150,
                HdrImageSubtitleNits = 220
            };
            var hdr = new SourceProfile(3840, 2160, 10, 24, true);
            var output = Last(HdrOptions.Build(video, hdr));
            Assert.Equal("600", output["target-peak"]);
            Assert.Equal("180", output["hdr-reference-white"]);
            Assert.Equal("150", output["sub-hdr-peak"]);
            Assert.Equal("220", output["image-subs-hdr-peak"]);
            video.HdrMode = "tonemap";
            output = Last(HdrOptions.Build(video, hdr));
            Assert.False(output.ContainsKey("target-peak"));
            Assert.Equal("180", output["hdr-reference-white"]);
            Assert.Equal("150", output["sub-hdr-peak"]);
            Assert.Equal("220", output["image-subs-hdr-peak"]);
        });

        Test("HDR 受管起播：峰值、参考白和两类字幕逐项独立，映射到 SDR 时清除 HDR 峰值并关闭 ICC", () =>
        {
            var (item, connection) = HdrSourceTests.Movie();
            var ticket = new PlaybackTicket { Item = item, Source = item.MediaSources.Single(source => source.Id == "2") };
            var settings = new AppSettings();
            var video = settings.Video;
            video.HdrMode = "passthrough";
            video.IccProfileAuto = true;
            var planner = new PlaybackPlanner(settings, new ShaderGroupResolver(settings.Shaders));
            var screen = new HdrDisplay("A", 1, true, true, PeakNits: 812.5, WhiteNits: 171.4);

            void Check(HdrDisplay display, string peak, string white, string? text, string? image)
            {
                var output = Last(planner.Plan(ticket, connection, display: display).PlayerOptions);
                Assert.Equal(peak, output["target-peak"]);
                Assert.Equal(white, output["hdr-reference-white"]);
                Assert.Equal(text, output.GetValueOrDefault("sub-hdr-peak"));
                Assert.Equal(image, output.GetValueOrDefault("image-subs-hdr-peak"));
                Assert.Equal("no", output["icc-profile-auto"]);
            }

            Check(screen, "813", "171", null, null);
            Check(screen with { PeakNits = 0, WhiteNits = double.NaN }, "auto", "auto", null, null);
            video.HdrSubtitleNits = 145.5;
            Check(screen, "813", "171", "146", null);
            video.HdrImageSubtitleNits = 237.4;
            Check(screen, "813", "171", "146", "237");
            video.HdrPeakNits = 650.5;
            Check(screen, "651", "171", "146", "237");
            video.HdrReferenceWhiteNits = 203.4;
            Check(screen, "651", "203", "146", "237");
            Check(screen with { Enabled = false }, "auto", "203", "146", "237");
            video.HdrMode = "tonemap";
            Check(screen, "auto", "203", "146", "237");
            video.HdrMode = "";
            video.HdrPeakNits = null;
            Check(screen, "813", "203", "146", "237");
            Assert.True(video.IccProfileAuto, "临时接管目标色彩空间不能覆盖 ICC 偏好");
        });

        Test("HDR：元数据八种组合只移除明确关闭的层", () =>
        {
            for (var mask = 0; mask < 8; mask++)
            {
                var video = new VideoSettings
                {
                    DolbyVisionMetadata = (mask & 1) == 0,
                    DolbyVisionEnhancementLayer = (mask & 2) == 0,
                    Hdr10PlusMetadata = (mask & 4) == 0
                };
                var output = Last(HdrOptions.Build(video, null));
                var filter = output.GetValueOrDefault("vf", "");
                Assert.Equal(mask != 0, output.ContainsKey("vf"));
                Assert.Equal((mask & 1) != 0, filter.Contains("dolbyvision=no", StringComparison.Ordinal));
                Assert.Equal((mask & 2) != 0, filter.Contains("enhancement-layer=no", StringComparison.Ordinal));
                Assert.Equal((mask & 4) != 0, filter.Contains("hdr10plus=no", StringComparison.Ordinal));
            }
        });

        Test("着色器：直接放到目标尺寸的链不能附带永不执行的 SSimSuperRes", () =>
        {
            foreach (var group in ShaderGroupCatalog.All.Where(group => group.Shaders.Contains(ShaderLibrary.RavuZoom)))
                Assert.False(group.Shaders.Contains(ShaderLibrary.SsimSuperRes), group.DisplayName);
            Assert.True(ShaderGroupCatalog.All.Any(group => group.Shaders.Contains(ShaderLibrary.SsimSuperRes)), "仍保留超过两倍时可执行的组合");
        });

        Test("着色器：播放快照不跟随以后修改的偏好或关键词", () =>
        {
            var settings = new ShaderAutomationSettings { Enabled = true, Gpu = GpuTier.High, AnimeKeywords = ["动画"] };
            var snapshot = settings.Snapshot();
            settings.Enabled = false;
            settings.Gpu = GpuTier.Low;
            settings.AnimeKeywords.Clear();
            Assert.True(snapshot.Enabled);
            Assert.Equal(GpuTier.High, snapshot.Gpu);
            Assert.Equal("动画", snapshot.AnimeKeywords.Single());
        });

        Test("着色器：运行期菜单不能打破当前链的前置条件", () =>
        {
            var vintage = ShaderGroupCatalog.For(GpuTier.Low, vintage: true)[1];
            var plain = ShaderGroupCatalog.For(GpuTier.Low)[1];
            Assert.True(ShaderChainRules.ConflictsWith(vintage, ["cycle", "deband"]));
            Assert.True(ShaderChainRules.ConflictsWith(vintage, ["set", "deband", "yes"]));
            Assert.False(ShaderChainRules.ConflictsWith(vintage, ["set", "deband", "no"]));
            Assert.False(ShaderChainRules.ConflictsWith(plain, ["cycle", "deband"]));
            Assert.False(ShaderChainRules.ConflictsWith(null, ["cycle", "deband"]));
            Assert.False(ShaderChainRules.ConflictsWith(vintage, ["add", "brightness", "1"]));
        });

        Test("着色器：名单 JSON 保留空列表、分号和反斜线，畸形输入不可冒充空", () =>
        {
            Assert.Equal(0, MpvListValue.ParseStrings("[]")!.Count);
            Assert.Null(MpvListValue.ParseStrings(null));
            Assert.Null(MpvListValue.ParseStrings("[\"one\",2]"));
            Assert.Null(MpvListValue.ParseStrings("{\"one\":2}"));
            var paths = MpvListValue.ParseStrings("""["C:/one;two.glsl","C:\\back\\name.glsl"]""")!;
            Assert.Equal("C:/one;two.glsl", paths[0]);
            Assert.Equal(@"C:\back\name.glsl", paths[1]);
            Assert.Equal(@"C:/one\;two.glsl;C:\back\name.glsl", MpvListValue.JoinFiles(paths));
        });

        Test("HDR：非有限亮度不发给内核，有限数值逐项夹紧", () =>
        {
            var settings = new AppSettings();
            settings.Video.HdrPeakNits = double.NaN;
            settings.Video.HdrReferenceWhiteNits = double.PositiveInfinity;
            settings.Video.HdrSubtitleNits = -1;
            settings.Video.HdrImageSubtitleNits = 20000;
            settings.Video.HdrContrastRecovery = 3;
            SettingsMigration.Normalize(settings);
            Assert.Null(settings.Video.HdrPeakNits);
            Assert.Null(settings.Video.HdrReferenceWhiteNits);
            Assert.Equal(10d, settings.Video.HdrSubtitleNits);
            Assert.Equal(10000d, settings.Video.HdrImageSubtitleNits);
            Assert.Equal(2d, settings.Video.HdrContrastRecovery);
        });
    }

    private static Dictionary<string, string> Last(IReadOnlyList<KeyValuePair<string, string>> pairs)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in pairs) result[name] = value;
        return result;
    }

    private static void Apply(PlayerMenuNode node, Dictionary<string, string> values)
    {
        foreach (var command in node.Commands)
        {
            Assert.Equal("set", command[0]);
            values[command[1]] = command[2];
        }
    }
}
