using System.Collections;
using System.Collections.Specialized;
using System.Reflection;
using System.Runtime.Loader;
using Momoka.Configuration;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;

namespace Momoka.Tests;

/// <summary>
/// 正式测试开关显式加载本树当前 Shell Release；普通 Core 运行不自动登记本套件。
/// 真 SettingsViewModel、真卡片/行属性回调配假内存偏好与 Task 委托，不构造 WinUI 或读取颜色画刷。
/// 导入/默认覆盖是 Core Apply 后重建这些真卡，非完整恢复对话框或整页 Reload/UI 验证。
/// </summary>
internal static class SettingsApplicabilityTests
{
    private const string ShaderTitle = "画质与着色器";
    private const string HdrTitle = "HDR 与杜比视界";
    private const string HdrToggle = "播放 HDR 视频时临时开启 Windows HDR";
    private const string HdrRevoke = "临时开启 Windows HDR 的授权";
    private const string SubtitleTitle = "字幕";

    /// <summary>2026-10-27 起字幕分类拆成三张卡：字体、预览、底板那几行都在「字幕外观」这一张。</summary>
    private const string SubtitleAppearanceTitle = "字幕外观";
    private static readonly string[] ShaderDependents = ["显卡档位", "手动指定档位", "自动识别动画", "老片源修复", "8K 片源关闭着色器"];
    private static readonly string[] BackRows = ["底板颜色", "底板不透明度（%）"];

    internal static int Run(string shellAssemblyPath, string sourceRoot, bool videoOnly = false)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try
        {
            Register(shellAssemblyPath, sourceRoot, videoOnly);
            return TestHarness.Run();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    public static void Register(string shellAssemblyPath, string sourceRoot, bool videoOnly = false)
    {
        var shell = new ShellFixture(shellAssemblyPath, sourceRoot);
        RegisterWindowsHdr(shell);
        TestHarness.Test("R12-001 外部GPU隐藏专属HDR曲线和恢复项且不清偏好", () =>
        {
            var state = shell.Create(settings =>
            {
                settings.Mpv.Backend = Momoka.Configuration.MpvBackendKind.ExternalMpv;
                settings.Video.Renderer = "gpu";
                settings.Video.ToneMapping = "spline";
                settings.Video.HdrContrastRecovery = 0.7;
            });
            var choices = state.Get<IEnumerable>(state.Row(HdrTitle, "HDR 映射算法"), "Choices").Cast<object>()
                .Select(choice => state.Get<string>(choice, "Label")).ToArray();
            Assert.False(choices.Contains("Spline"));
            Assert.False(state.Labels(HdrTitle).Contains("HDR 对比度恢复"));
            Assert.False(state.Labels(HdrTitle).Contains("HDR 参考白亮度"));
            state.Settings.Settings.Video.Renderer = "gpu-next";
            state.Reenter();
            choices = state.Get<IEnumerable>(state.Row(HdrTitle, "HDR 映射算法"), "Choices").Cast<object>()
                .Select(choice => state.Get<string>(choice, "Label")).ToArray();
            Assert.True(choices.Contains("Spline"));
            Assert.True(state.Labels(HdrTitle).Contains("HDR 对比度恢复"));
            Assert.Equal("spline", state.Settings.Settings.Video.ToneMapping);
            Assert.Equal<double?>(0.7, state.Settings.Settings.Video.HdrContrastRecovery);
        });
        TestHarness.Test("适用性：视频输出初建与缓存重入保留相同的卡和显隐规则", () =>
        {
            var state = shell.Create(settings =>
            {
                settings.Video.Renderer = "gpu";
                settings.Shaders.Enabled = false;
            });
            state.List(state.Vm, "Sections").Clear();
            SettingsPageStateTests.ShellFixture.AddRegisteredSections(state.Vm, label => label == "视频输出");
            var shader = state.Card(ShaderTitle);
            var hdr = state.Card(HdrTitle);
            Assert.False(state.Labels(ShaderTitle).Contains("显卡档位"));
            Assert.False(state.Labels(HdrTitle).Contains("HDR 对比度恢复"));

            state.Toggle(ShaderTitle, "启用着色器", true);
            Assert.True(state.Labels(ShaderTitle).Contains("显卡档位"));
            state.Settings.Settings.Video.Renderer = "gpu-next";
            state.Reenter();
            Assert.True(state.Labels(HdrTitle).Contains("HDR 对比度恢复"));
            Assert.True(ReferenceEquals(shader, state.Card(ShaderTitle)));
            Assert.True(ReferenceEquals(hdr, state.Card(HdrTitle)));
        });
        TestHarness.Test("预告片设置：四项与悬停总开关收起从属行，恢复后保留原值", () =>
        {
            var state = shell.Create();
            Assert.Equal(4, state.Labels("预告片").Length);
            Assert.True(state.Labels("预告片").Contains("封面悬停自动播放"));
            Assert.True(state.Labels("预告片").Contains("悬停预告片静音"));
            Assert.True(state.Labels("预告片").Contains("悬停预告片循环"));
            Assert.True(state.Labels("预告片").Contains("详情页自动播放"));

            state.Toggle("预告片", "悬停预告片静音", false);
            state.Toggle("预告片", "封面悬停自动播放", false);
            Assert.False(state.Settings.Settings.Trailer.HoverAutoplay);
            Assert.False(state.Settings.Settings.Trailer.HoverMuted);

            var hidden = state.Labels("预告片");
            Assert.True(hidden.Contains("封面悬停自动播放"));
            Assert.True(hidden.Contains("详情页自动播放"));
            Assert.False(hidden.Contains("悬停预告片静音"), "总开关关着时静音行没有作用，应一起收起");
            Assert.False(hidden.Contains("悬停预告片循环"), "总开关关着时循环行没有作用，应一起收起");

            state.Toggle("预告片", "封面悬停自动播放", true);
            var restored = state.Labels("预告片");
            Assert.True(restored.Contains("悬停预告片静音"));
            Assert.True(restored.Contains("悬停预告片循环"));
            Assert.False(state.Get<bool>(state.Row("预告片", "悬停预告片静音"), "IsOn"),
                "关掉总开关不清偏好，重新打开仍是关闭前的值");
        });

        TestHarness.Test("R12-001 同目录重入保留HDR映射行与选项，真实选择仍写正确值", () =>
        {
            var state = shell.Create();
            var row = state.Row(HdrTitle, "HDR 映射算法");
            var choices = state.Get<IEnumerable>(row, "Choices").Cast<object>().ToArray();
            var changes = 0;
            ((INotifyCollectionChanged)state.Rows(state.Card(HdrTitle))).CollectionChanged += (_, _) => changes++;
            state.Reenter();
            Assert.True(ReferenceEquals(row, state.Row(HdrTitle, "HDR 映射算法")), "同目录不能更换控制行");
            Assert.True(choices.SequenceEqual(state.Get<IEnumerable>(row, "Choices").Cast<object>(), ReferenceEqualityComparer.Instance));
            Assert.Equal(0, changes, "同目录不能产生Replace通知");
            var spline = choices.Single(choice => state.Get<string>(choice, "Label") == "Spline");
            state.Set(row, "Selected", spline);
            Assert.Equal("spline", state.Settings.Settings.Video.ToneMapping);
        });
        TestHarness.Test("R12-001 同标签但实际选项值变化不能复用旧回调", () =>
        {
            var saved = HdrOptions.ToneMappings[0];
            var state = shell.Create();
            var before = state.Row(HdrTitle, "HDR 映射算法");
            try
            {
                HdrOptions.ToneMappings[0] = new MpvChoice("anonymous-new-value", saved.Label);
                state.Reenter();
                var row = state.Row(HdrTitle, "HDR 映射算法");
                Assert.False(ReferenceEquals(before, row), "值变而标签不变仍须更新实际命令");
                var choice = state.Get<IEnumerable>(row, "Choices").Cast<object>()
                    .Single(value => state.Get<string>(value, "Label") == saved.Label);
                state.Set(row, "Selected", choice);
                Assert.Equal("anonymous-new-value", state.Settings.Settings.Video.ToneMapping);
            }
            finally { HdrOptions.ToneMappings[0] = saved; }
        });
        TestHarness.Test("R9 平滑插值隐藏视频同步，退出模式恢复原偏好", () =>
        {
            var state = shell.Create(settings =>
            {
                settings.Video.VideoSync = "audio";
                settings.Video.FrameInterpolationMode = FrameInterpolationMode.Smooth;
            });
            Assert.False(state.Labels("基础输出").Contains("视频同步"));
            state.Settings.Settings.Video.FrameInterpolationMode = FrameInterpolationMode.MotionCompensated;
            state.Reenter();
            Assert.True(state.Labels("基础输出").Contains("视频同步"), "运动补偿可能因素材退出，保留同步选择");
            state.Settings.Settings.Video.FrameInterpolationMode = FrameInterpolationMode.Off;
            state.Reenter();
            Assert.True(state.Labels("基础输出").Contains("视频同步"));
            Assert.Equal("audio", state.Settings.Settings.Video.VideoSync);
        });
        if (videoOnly) return;
        RegisterShortcutConflicts(shell);
        TestHarness.Test("媒体库封面设置VM：总开关收起预设且保留选择，每次编辑只通知封面", () =>
        {
            var state = shell.Create(settings => settings.Ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.Gradient);
            var card = state.Card("媒体库封面");
            var rows = state.Rows(card);
            var toggle = state.Row("媒体库封面", "覆盖媒体库封面");
            Assert.Equal(1, rows.Count);
            Assert.Equal(0, state.Settings.Saves);

            var prefs = state.Vm.GetType().Assembly.GetType("Momoka.Shell.ShellPrefs", throwOnError: true)!;
            var coverEvent = prefs.GetEvent("HomeLibraryCoverChanged")!;
            var generalEvent = prefs.GetEvent("Changed")!;
            var notifications = 0;
            var generalNotifications = 0;
            Action<UiSettings> coverHandler = ui =>
            {
                Assert.True(ReferenceEquals(ui, state.Settings.Settings.Ui));
                notifications++;
            };
            Action<UiSettings> generalHandler = _ => generalNotifications++;
            coverEvent.AddEventHandler(null, coverHandler);
            generalEvent.AddEventHandler(null, generalHandler);
            try
            {
                state.Toggle("媒体库封面", "覆盖媒体库封面", true);
                Assert.Equal(2, rows.Count);
                var choice = state.Row("媒体库封面", "封面预设");
                Assert.Equal("纯文字渐变", state.SelectedLabel("媒体库封面", "封面预设"));
                var choices = state.Get<IEnumerable>(choice, "Choices").Cast<object>().ToArray();
                Assert.True(choices.Select(value => state.Get<string>(value, "Label"))
                    .SequenceEqual(new[] { "叠卡", "九宫格海报墙", "纯文字渐变", "动态 · 胶片流影", "动态 · 极光山海" }));
                state.Set(choice, "Selected", choices.Single(value => state.Get<string>(value, "Label") == "九宫格海报墙"));
                Assert.Equal(HomeLibraryCoverPresets.Wall, state.Settings.Settings.Ui.HomeLibraryCoverPreset);

                state.Toggle("媒体库封面", "覆盖媒体库封面", false);
                Assert.Equal(1, rows.Count);
                Assert.Equal(HomeLibraryCoverPresets.Wall, state.Settings.Settings.Ui.HomeLibraryCoverPreset);
                state.Toggle("媒体库封面", "覆盖媒体库封面", true);
                Assert.Equal("九宫格海报墙", state.SelectedLabel("媒体库封面", "封面预设"));
                Assert.True(ReferenceEquals(card, state.Card("媒体库封面")) && ReferenceEquals(rows, state.Rows(card)));
                Assert.True(ReferenceEquals(toggle, state.Row("媒体库封面", "覆盖媒体库封面")));
                choice = state.Row("媒体库封面", "封面预设");
                choices = state.Get<IEnumerable>(choice, "Choices").Cast<object>().ToArray();
                state.Set(choice, "Selected", choices.Single(value => state.Get<string>(value, "Label") == "动态 · 胶片流影"));
                Assert.Equal(HomeLibraryCoverPresets.FilmDrift, state.Settings.Settings.Ui.HomeLibraryCoverPreset);
                state.Set(choice, "Selected", choices.Single(value => state.Get<string>(value, "Label") == "动态 · 极光山海"));
                Assert.Equal(HomeLibraryCoverPresets.Aurora, state.Settings.Settings.Ui.HomeLibraryCoverPreset);
                Assert.Equal(6, state.Settings.Saves);
                Assert.Equal(6, notifications);
                Assert.Equal(0, generalNotifications, "改封面不触发整页查询通知");
            }
            finally
            {
                coverEvent.RemoveEventHandler(null, coverHandler);
                generalEvent.RemoveEventHandler(null, generalHandler);
            }
        });
        TestHarness.Test("媒体库封面设置VM：缓存重入、导入和恢复默认重新计算显隐且不额外保存", () =>
        {
            var state = shell.Create();
            var card = state.Card("媒体库封面");
            state.Settings.Settings.Ui.HomeLibraryCoverOverride = true;
            state.Settings.Settings.Ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.Gradient;
            state.Reenter();
            Assert.Equal("纯文字渐变", state.SelectedLabel("媒体库封面", "封面预设"));
            Assert.True(state.Get<bool>(state.Row("媒体库封面", "覆盖媒体库封面"), "IsOn"));
            Assert.True(ReferenceEquals(card, state.Card("媒体库封面")));

            var backup = new AppSettings();
            backup.Ui.HomeLibraryCoverOverride = true;
            backup.Ui.HomeLibraryCoverPreset = HomeLibraryCoverPresets.FilmDrift;
            SettingsPreferences.Apply(state.Settings.Settings, backup);
            state.Rebuild();
            card = state.Card("媒体库封面");
            Assert.Equal("动态 · 胶片流影", state.SelectedLabel("媒体库封面", "封面预设"));

            SettingsReset.Restore(state.Settings.Settings);
            state.Reenter();
            Assert.Equal(1, state.Rows(card).Count);
            Assert.False(state.Get<bool>(state.Row("媒体库封面", "覆盖媒体库封面"), "IsOn"));
            Assert.Equal(HomeLibraryCoverPresets.Stack, state.Settings.Settings.Ui.HomeLibraryCoverPreset);
            Assert.Equal(0, state.Settings.Saves);
        });
        TestHarness.Test("SVP 实际设置VM：缓存重入更新补帧及基础输出，偏好不被隐藏清空", () =>
        {
            var state = shell.Create(settings =>
            {
                settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv;
                settings.Mpv.SvpVapourSynthPath = "retained-anonymous-component";
                settings.Video.FrameInterpolationMode = FrameInterpolationMode.MotionCompensated;
                settings.Video.FrameInterpolationFps = 72;
            });
            var card = state.Card("补帧");
            var rows = state.Rows(card);
            state.Settings.Settings.Mpv.SvpEnabled = true;
            state.Reenter();
            Assert.False(state.Labels("补帧").Contains("模式"));
            Assert.True(state.Labels("补帧").Contains("VapourSynth 组件"));
            Assert.Equal("音频同步（SVP）", state.Get<string>(state.Row("基础输出", "视频同步"), "Value"));
            state.Settings.Settings.Mpv.SvpEnabled = false;
            state.Reenter();
            Assert.True(state.Labels("补帧").Contains("模式"));
            Assert.False(state.Labels("补帧").Contains("VapourSynth 组件"));
            Assert.Equal(72, state.Settings.Settings.Video.FrameInterpolationFps);
            Assert.Equal("retained-anonymous-component", state.Settings.Settings.Mpv.SvpVapourSynthPath);
            Assert.True(ReferenceEquals(card, state.Card("补帧")) && ReferenceEquals(rows, state.Rows(card)));
            Assert.Equal(0, state.Settings.Saves);
        });
        foreach (var enabled in new[] { false, true })
        {
            TestHarness.Test($"R-049 初建 shader={enabled} 的真实行集合/整行说明", () =>
            {
                var state = shell.Create(settings => settings.Shaders.Enabled = enabled);
                ShaderVisibility(state, enabled);
                Assert.Equal(0, state.Settings.Saves);
            });
        }
        TestHarness.Test("R-049 同页关→开→关→开只更新从属行，偏好/预设/集合保留", () => ShaderTransitions(shell));
        TestHarness.Test("R-049 总关时预设仍可编辑且只保存一次", () =>
        {
            var state = shell.Create(settings => settings.Shaders.Enabled = false);
            state.Choose(ShaderTitle, "画质预设", "high-quality");
            Assert.Equal("high-quality", state.Settings.Settings.Video.QualityPreset);
            ShaderVisibility(state, false);
            Assert.Equal(1, state.Settings.Saves);
            Assert.Equal(0, state.Pushes);
        });
        // 「新增功能开关，播放动漫时自动启用 anime4k」（用户的话，2026-10-27）。这一行只在「自动识别动画」
        // 打开时才有片源可选，所以跟着它收放；收起时不改存着的偏好，恢复后原值回来。
        TestHarness.Test("R-049 动画自动使用 Anime4K 跟随自动识别动画显隐，隐藏不清空偏好", () =>
        {
            var state = shell.Create(settings => settings.Shaders.AutoAnimeProfile = true);
            Assert.True(state.Labels(ShaderTitle).Contains("动画自动使用 Anime4K"));
            state.Toggle(ShaderTitle, "动画自动使用 Anime4K", true);
            Assert.True(state.Settings.Settings.Shaders.AutoAnime4K);

            state.Toggle(ShaderTitle, "自动识别动画", false);
            Assert.False(state.Labels(ShaderTitle).Contains("动画自动使用 Anime4K"),
                "识别关掉后这一行选不中任何片源，应当收起");
            Assert.True(state.Settings.Settings.Shaders.AutoAnime4K, "隐藏不清空偏好");

            state.Toggle(ShaderTitle, "自动识别动画", true);
            Assert.True(state.Labels(ShaderTitle).Contains("动画自动使用 Anime4K"));
            Assert.True(state.Get<bool>(state.Row(ShaderTitle, "动画自动使用 Anime4K"), "IsOn"),
                "条件恢复后重新显示原值");
            Assert.Equal(3, state.Settings.Saves);
        });

        foreach (var mode in new[] { "tonemap", "", "passthrough" })
        {
            TestHarness.Test($"R-050 初建 HDR mode={ModeName(mode)} 的真实峰值行集合", () =>
            {
                var state = shell.Create(settings => settings.Video.HdrMode = mode);
                HdrVisibility(state, mode != "tonemap");
                Assert.Equal(0, state.Settings.Saves);
            });
        }
        TestHarness.Test("R-050 同页 SDR→HDR→自动→SDR，旧手动峰值恢复且不多保存", () => HdrTransitions(shell));

        foreach (var style in new[] { "", "opaque-box", "background-box" })
            foreach (var shadow in new[] { "0", "0.5", "" })
            {
                TestHarness.Test($"R-055 初建 style={ModeName(style)} shadow={ModeName(shadow)} 的真实底板两行", () =>
                {
                    var state = shell.Create(settings =>
                    {
                        settings.Playback.SubtitleBackStyle = style;
                        settings.Playback.SubtitleShadowOffset = shadow;
                    });
                    BackVisibility(state, style == "background-box" || shadow != "0");
                    Assert.Equal(0, state.Settings.Saves);
                });
            }
        foreach (var style in new[] { "", "opaque-box" })
        {
            TestHarness.Test($"R-055 {ModeName(style)} 同页阴影0→正→0→正，颜色/透明度与草稿保留", () =>
                SubtitleTransitions(shell, style));
        }
        TestHarness.Test("R-055 零留白时普通→整体盒→逐行盒→整体盒，恢复入口与原值保留", () =>
        {
            var state = shell.Create(settings => settings.Playback.SubtitleShadowOffset = "0");
            var font = state.Row(SubtitleAppearanceTitle, "字体");
            state.Set(font, "BoxText", "未完成字体检索");
            foreach (var style in new[] { "background-box", "opaque-box", "background-box", "" })
            {
                state.Choose(SubtitleAppearanceTitle, "字幕底板", style);
                BackVisibility(state, style == "background-box");
                Assert.Equal("#123456", state.Settings.Settings.Playback.SubtitleBackColor);
                Assert.Equal(37, state.Settings.Settings.Playback.SubtitleBackOpacity);
                Assert.True(ReferenceEquals(font, state.Row(SubtitleAppearanceTitle, "字体")));
                Assert.Equal("未完成字体检索", state.Get<string>(font, "BoxText"));
            }
            Assert.Equal(4, state.Settings.Saves);
            Assert.Equal(4, state.Pushes);
        });
        TestHarness.Test("R-055 底板色空不隐藏透明度；正阴影切盒型更新在场真颜色行说明", () =>
        {
            var state = shell.Create(settings => settings.Playback.SubtitleBackColor = "");
            var color = state.Row(SubtitleAppearanceTitle, "底板颜色");
            var opacity = state.Row(SubtitleAppearanceTitle, "底板不透明度（%）");
            state.Choose(SubtitleAppearanceTitle, "字幕底板", "opaque-box");
            Assert.True(ReferenceEquals(color, state.Row(SubtitleAppearanceTitle, "底板颜色")));
            Assert.Contains("逐行盒", state.Get<string>(color, "Note"));
            state.Choose(SubtitleAppearanceTitle, "字幕底板", "background-box");
            Assert.True(ReferenceEquals(color, state.Row(SubtitleAppearanceTitle, "底板颜色")));
            Assert.Contains("所有文字行", state.Get<string>(color, "Note"));
            Assert.True(ReferenceEquals(opacity, state.Row(SubtitleAppearanceTitle, "底板不透明度（%）")));
            state.Set(opacity, "Value", 61d);
            Assert.Equal("", state.Settings.Settings.Playback.SubtitleBackColor);
            Assert.Equal(61, state.Settings.Settings.Playback.SubtitleBackOpacity);
            Assert.Equal(3, state.Settings.Saves);
            Assert.Equal(3, state.Pushes);
        });

        TestHarness.Test("三号：共享偏好改变后 cached 真 VM 入口重算，草稿/分类/集合保持", () => CachedReentry(shell));
        TestHarness.Test("三号：Core 假导入 Apply 后真卡重建并可恢复，非完整导入 UI", () => PreferencesRebuild(shell, defaults: false));
        TestHarness.Test("三号：Core 默认 Apply 后真卡重建，非完整恢复默认 UI", () => PreferencesRebuild(shell, defaults: true));
        foreach (var issue in new[] { "R-049", "R-050", "R-055" })
        {
            TestHarness.Test($"{issue} 假保存失败仍更新适用性且仅尝试保存一次", () =>
            {
                var state = shell.Create();
                state.Settings.SaveSucceeds = false;
                if (issue == "R-049") { state.Toggle(ShaderTitle, "启用着色器", false); ShaderVisibility(state, false); }
                else if (issue == "R-050") { state.Choose(HdrTitle, "HDR 处理", "tonemap"); HdrVisibility(state, false); }
                else { state.Shadow(0); BackVisibility(state, false); }
                Assert.Equal(1, state.Settings.Saves);
                Assert.True(state.Get<bool>(state.Vm, "HasUnsavedChanges"));
            });
        }
        TestHarness.Test("适用性：未 Attach/未建卡的 cached 入口安全无效", () =>
        {
            var vm = shell.NewViewModel();
            ((Task)shell.Invoke(vm, "RefreshAudioDevicesAsync")!).GetAwaiter().GetResult();
            shell.Invoke(vm, "SyncSaveState");
            Assert.Equal(0, shell.List(vm, "Sections").Count);
        });
    }

    private static void ShaderTransitions(ShellFixture shell)
    {
        var state = shell.Create();
        var card = state.Card(ShaderTitle);
        var rows = state.Rows(card);
        var preset = state.Row(ShaderTitle, "画质预设");
        var toggle = state.Row(ShaderTitle, "启用着色器");
        var preferences = state.Settings.Settings.Shaders.Snapshot();
        for (var step = 0; step < 4; step++)
        {
            var enabled = step % 2 != 0;
            state.Toggle(ShaderTitle, "启用着色器", enabled);
            ShaderVisibility(state, enabled);
            Assert.True(ReferenceEquals(card, state.Card(ShaderTitle)));
            Assert.True(ReferenceEquals(rows, state.Rows(card)));
            Assert.True(ReferenceEquals(preset, state.Row(ShaderTitle, "画质预设")));
            Assert.True(ReferenceEquals(toggle, state.Row(ShaderTitle, "启用着色器")));
            var actual = state.Settings.Settings.Shaders;
            Assert.Equal(preferences.Gpu, actual.Gpu);
            Assert.Equal(preferences.ManualGroup, actual.ManualGroup);
            Assert.Equal(preferences.AutoAnimeProfile, actual.AutoAnimeProfile);
            Assert.Equal(preferences.RestoreVintageSources, actual.RestoreVintageSources);
            Assert.Equal(preferences.DisableForUltraHighRes, actual.DisableForUltraHighRes);
            if (enabled)
            {
                Assert.Contains("高档", state.SelectedLabel(ShaderTitle, "显卡档位"));
                Assert.False(state.Get<bool>(state.Row(ShaderTitle, "自动识别动画"), "IsOn"));
                Assert.False(state.Get<bool>(state.Row(ShaderTitle, "老片源修复"), "IsOn"));
                Assert.False(state.Get<bool>(state.Row(ShaderTitle, "8K 片源关闭着色器"), "IsOn"));
            }
        }
        Assert.Equal(4, state.Settings.Saves);
        Assert.Equal(0, state.Pushes);
    }

    private static void HdrTransitions(ShellFixture shell)
    {
        var state = shell.Create(settings => settings.Video.HdrMode = "tonemap");
        var card = state.Card(HdrTitle);
        var rows = state.Rows(card);
        var referenceWhite = state.Row(HdrTitle, "HDR 参考白亮度");
        var contrast = state.Row(HdrTitle, "HDR 对比度恢复");
        state.Set(contrast, "Value", 0.71d); // Automatic 下未提交输入，应保留而非整卡重建。
        foreach (var mode in new[] { "passthrough", "", "tonemap", "passthrough", "tonemap" })
        {
            state.Choose(HdrTitle, "HDR 处理", mode);
            HdrVisibility(state, mode != "tonemap");
            Assert.Equal<double?>(731, state.Settings.Settings.Video.HdrPeakNits);
            Assert.True(ReferenceEquals(card, state.Card(HdrTitle)));
            Assert.True(ReferenceEquals(rows, state.Rows(card)));
            Assert.True(ReferenceEquals(referenceWhite, state.Row(HdrTitle, "HDR 参考白亮度")));
            Assert.True(ReferenceEquals(contrast, state.Row(HdrTitle, "HDR 对比度恢复")));
            Assert.Equal(0.71d, state.Get<double>(contrast, "Value"));
            Assert.Null(state.Settings.Settings.Video.HdrContrastRecovery);
            if (mode != "tonemap")
            {
                Assert.False(state.Get<bool>(state.Row(HdrTitle, "HDR 输出峰值亮度"), "Automatic"));
                Assert.Equal(731d, state.Get<double>(state.Row(HdrTitle, "HDR 输出峰值亮度"), "Value"));
            }
        }
        Assert.Equal(5, state.Settings.Saves);
        Assert.Equal(0, state.Pushes);
    }

    private static void SubtitleTransitions(ShellFixture shell, string style)
    {
        var state = shell.Create(settings => settings.Playback.SubtitleBackStyle = style);
        var card = state.Card(SubtitleAppearanceTitle);
        var rows = state.Rows(card);
        var font = state.Row(SubtitleAppearanceTitle, "字体");
        var preview = state.Row(SubtitleAppearanceTitle, "字幕示例");
        state.Set(font, "BoxText", "字体草稿未选定");
        var matches = state.List(font, "Matches");
        foreach (var shadow in new[] { 0d, 1d, 0d, 0.5d })
        {
            state.Shadow(shadow);
            BackVisibility(state, shadow > 0);
            Assert.True(ReferenceEquals(card, state.Card(SubtitleAppearanceTitle)));
            Assert.True(ReferenceEquals(rows, state.Rows(card)));
            Assert.True(ReferenceEquals(font, state.Row(SubtitleAppearanceTitle, "字体")));
            Assert.True(ReferenceEquals(preview, state.Row(SubtitleAppearanceTitle, "字幕示例")));
            Assert.True(ReferenceEquals(matches, state.List(font, "Matches")));
            Assert.Equal("字体草稿未选定", state.Get<string>(font, "BoxText"));
            Assert.Equal("#123456", state.Settings.Settings.Playback.SubtitleBackColor);
            Assert.Equal(37, state.Settings.Settings.Playback.SubtitleBackOpacity);
            if (shadow > 0)
            {
                Assert.Equal("#123456", state.Get<string>(state.Row(SubtitleAppearanceTitle, "底板颜色"), "Color"));
                Assert.Equal(37d, state.Get<double>(state.Row(SubtitleAppearanceTitle, "底板不透明度（%）"), "Value"));
            }
        }
        Assert.Equal(4, state.Settings.Saves);
        Assert.Equal(4, state.Pushes);
    }

    private static void CachedReentry(ShellFixture shell)
    {
        var state = shell.Create();
        var sections = state.List(state.Vm, "Sections");
        var cards = sections.Cast<object>().ToArray();
        var rows = cards.Select(state.Rows).ToArray();
        var categories = state.List(state.Vm, "Categories");
        state.Set(state.Vm, "SelectedCategory", SubtitleTitle);
        state.Set(state.Vm, "IsReady", true);
        var selected = state.Get<object>(state.Vm, "SelectedEntry");
        var font = state.Row(SubtitleAppearanceTitle, "字体");
        state.Set(font, "BoxText", "跨页仍未选定");
        state.Settings.Settings.Shaders.Enabled = false;
        state.Settings.Settings.Video.HdrMode = "tonemap";
        state.Settings.Settings.Playback.SubtitleShadowOffset = "0";
        state.Reenter();
        ShaderVisibility(state, false);
        HdrVisibility(state, false);
        BackVisibility(state, false);
        Assert.False(state.Get<Momoka.Playback.SubtitlePreviewPlan>(state.Row(SubtitleAppearanceTitle, "字幕示例"), "Model")
            .Layers.Any(layer => layer.Color == "#123456"), "共享阴影归零后，示意模型也不能保留旧阴影");
        Assert.True(ReferenceEquals(sections, state.List(state.Vm, "Sections")));
        Assert.True(sections.Cast<object>().SequenceEqual(cards, ReferenceEqualityComparer.Instance));
        Assert.True(cards.Select(state.Rows).SequenceEqual(rows, ReferenceEqualityComparer.Instance));
        Assert.True(ReferenceEquals(categories, state.List(state.Vm, "Categories")));
        Assert.True(ReferenceEquals(selected, state.Get<object>(state.Vm, "SelectedEntry")));
        Assert.Equal(SubtitleTitle, state.Get<string>(state.Vm, "SelectedCategory"));
        Assert.Equal("跨页仍未选定", state.Get<string>(font, "BoxText"));
        Assert.Equal(0d, state.Get<double>(state.Row(SubtitleAppearanceTitle, "阴影偏移 / 背景盒留白"), "Value"),
            "共享条件已变，重入控制入口不能仍显示旧阴影");
        var changes = 0;
        foreach (var list in rows) ((INotifyCollectionChanged)list).CollectionChanged += (_, _) => changes++;
        state.Reenter();
        Assert.Equal(0, changes, "条件没变，不制造重排");
        state.Settings.Settings.Shaders.Enabled = true;
        state.Settings.Settings.Video.HdrMode = "passthrough";
        state.Settings.Settings.Playback.SubtitleBackStyle = "background-box";
        state.Reenter();
        ShaderVisibility(state, true);
        HdrVisibility(state, true);
        BackVisibility(state, true);
        Assert.True(state.Get<Momoka.Playback.SubtitlePreviewPlan>(state.Row(SubtitleAppearanceTitle, "字幕示例"), "Model").Plate,
            "重入采用整体背景盒时，示意模型也须同步；不是实际 libass 渲染验收");
        Assert.Equal(MpvOutputOptions.SubtitleBackStyles.Single(option => option.Value == "background-box").Label,
            state.SelectedLabel(SubtitleAppearanceTitle, "字幕底板"), "恢复入口须显示共享偏好的当前模式");
        Assert.Equal(0, state.Settings.Saves);
        Assert.Equal(0, state.Pushes);
        Assert.Equal("跨页仍未选定", state.Get<string>(font, "BoxText"));
        // 重入同步不能把回调接到未采用的临时行：随后真实控制入口仍可恢复/关闭两行。
        state.Choose(SubtitleAppearanceTitle, "字幕底板", "");
        BackVisibility(state, false);
        state.Shadow(1);
        BackVisibility(state, true);
        Assert.Equal(2, state.Settings.Saves);
        Assert.Equal(2, state.Pushes);
        Assert.Equal(1d, state.Get<double>(state.Row(SubtitleAppearanceTitle, "阴影偏移 / 背景盒留白"), "Value"),
            "重入后真实滑块编辑应显示新值，不被旧重入值覆盖");
    }

    private static void PreferencesRebuild(ShellFixture shell, bool defaults)
    {
        var state = shell.Create();
        var live = state.Settings.Settings;
        var shaders = live.Shaders;
        var video = live.Video;
        var playback = live.Playback;
        var source = new AppSettings();
        if (!defaults)
        {
            source.Playback.SubtitleShadowOffset = "0";
            source.Playback.SubtitleBackStyle = "opaque-box";
            source.Playback.SubtitleBackColor = "#AC5D5D";
            source.Playback.SubtitleBackOpacity = 61;
            source.Video.HdrPeakNits = 823;
        }
        SettingsPreferences.Apply(live, source); // 只在内存应用假偏好文档，无读取/写入配置。
        state.Rebuild();
        ShaderVisibility(state, false);
        HdrVisibility(state, false);
        BackVisibility(state, defaults);
        Assert.True(ReferenceEquals(shaders, live.Shaders));
        Assert.True(ReferenceEquals(video, live.Video));
        Assert.True(ReferenceEquals(playback, live.Playback));
        Assert.Equal(0, state.Settings.Saves);
        if (!defaults)
        {
            state.Toggle(ShaderTitle, "启用着色器", true);
            state.Choose(HdrTitle, "HDR 处理", "passthrough");
            state.Shadow(1);
            Assert.Equal(823d, state.Get<double>(state.Row(HdrTitle, "HDR 输出峰值亮度"), "Value"));
            Assert.Equal("#AC5D5D", state.Get<string>(state.Row(SubtitleAppearanceTitle, "底板颜色"), "Color"));
            Assert.Equal(61d, state.Get<double>(state.Row(SubtitleAppearanceTitle, "底板不透明度（%）"), "Value"));
            Assert.Equal(3, state.Settings.Saves);
        }
    }

    private static void RegisterShortcutConflicts(ShellFixture shell)
    {
        TestHarness.Test("快捷键冲突：取消保留原键，确认后交换绑定并更新当前搜索和播放器映射", () =>
        {
            var state = Create();
            var pause = state.Row("播放与进度", "播放 / 暂停");
            var mute = state.Row("播放控制", "静音");
            state.Set(state.Vm, "ShortcutSearchQuery", "Ctrl+F9");
            var replace = false;
            var prompt = "";
            state.UseConfirm((_, message, _) =>
            {
                prompt = message;
                return Task.FromResult(replace);
            });
            shell.Invoke(pause, "OnCommitted", pause, "M");
            Assert.Contains("「M」已绑定到「静音」", prompt);
            Assert.Contains("「静音」将改用「Ctrl + F9」", prompt);
            Assert.Equal(0, state.Settings.Saves);
            Assert.True(ReferenceEquals(pause, state.Row("播放与进度", "播放 / 暂停")));
            Assert.Equal("Ctrl + F9", state.Get<string>(pause, "ComboText"));
            replace = true;
            shell.Invoke(pause, "OnCommitted", pause, "M");
            Assert.Equal(1, state.Settings.Saves);
            Assert.Equal(0, state.Labels("播放与进度").Length);
            Assert.True(ReferenceEquals(mute, state.Row("播放控制", "静音")));
            Assert.Equal("Ctrl + F9", state.Get<string>(mute, "ComboText"));
            var bindings = state.Settings.Settings.Shortcuts.Bindings;
            Assert.Equal("toggle-pause", ShortcutCatalog.Lookup(bindings, new KeyStroke("M", false, false, false)));
            Assert.Equal("toggle-mute", ShortcutCatalog.Lookup(bindings, new KeyStroke("F9", true, false, false)));
        });
        TestHarness.Test("快捷键冲突：清除后再抢占静音键，确认框说明静音将解绑并按提示执行", async () =>
        {
            var state = Create();
            var pause = state.Row("播放与进度", "播放 / 暂停");
            shell.Invoke(pause, "OnCommitted", pause, "");
            state.UseConfirm((_, message, _) =>
            {
                Assert.Contains("「静音」将解绑。", message);
                return Task.FromResult(true);
            });
            await (Task)shell.Invoke(state.Vm, "ApplyShortcutAsync", "toggle-pause", "M")!;
            var bindings = state.Settings.Settings.Shortcuts.Bindings;
            Assert.Equal("M", bindings["toggle-pause"]);
            Assert.Equal("", bindings["toggle-mute"]);
            Assert.Equal("未设置", state.Get<string>(state.Row("播放控制", "静音"), "ComboText"));
        });
        TestHarness.Test("快捷键冲突：等待确认时占用者换人，保留当前按键并提示重新录制", async () =>
        {
            var state = Create();
            var shortcuts = state.Settings.Settings.Shortcuts;
            await ConfirmAfter(state, "toggle-pause", "M", () =>
            {
                shortcuts.Bindings = new(shortcuts.Bindings) { ["toggle-fullscreen"] = "M" };
            });
            Assert.Equal(0, state.Settings.Saves);
            Assert.Equal("toggle-fullscreen", ShortcutCatalog.Lookup(shortcuts.Bindings, new("M", false, false, false)));
            Assert.Equal("Ctrl+F9", shortcuts.Bindings["toggle-pause"]);
            Assert.True(state.Get<bool>(state.Vm, "NoticeOpen"));
            Assert.Contains("重新录制", state.Get<string>(state.Vm, "NoticeMessage"));
        });
        TestHarness.Test("快捷键冲突：等待确认时修改无关按键，交换后保留新绑定且只保存一次", async () =>
        {
            var state = Create();
            var shortcuts = state.Settings.Settings.Shortcuts;
            await ConfirmAfter(state, "toggle-pause", "M", () =>
            {
                shortcuts.Bindings = new(shortcuts.Bindings) { ["toggle-fullscreen"] = "Ctrl+F8" };
            });
            Assert.Equal(1, state.Settings.Saves);
            Assert.Equal("Ctrl+F8", shortcuts.Bindings["toggle-fullscreen"]);
            Assert.Equal("M", shortcuts.Bindings["toggle-pause"]);
            Assert.Equal("Ctrl+F9", shortcuts.Bindings["toggle-mute"]);
            Assert.Equal("Ctrl + F8", state.Get<string>(state.Row("播放控制", "全屏切换"), "ComboText"));
        });
        TestHarness.Test("快捷键冲突：离页再返回后忽略旧确认，新确认仍可替换", async () =>
        {
            var state = Create();
            await LateConfirmation(state, "toggle-pause", () =>
            {
                shell.Invoke(state.Vm, "Cancel");
                shell.Invoke(state.Vm, "Activate");
            });
            var pause = state.Row("播放与进度", "播放 / 暂停");
            shell.Invoke(pause, "OnCommitted", pause, "M");
            Assert.Equal(1, state.Settings.Saves);
            Assert.Equal("M", state.Get<string>(pause, "ComboText"));
        });
        TestHarness.Test("快捷键冲突：销毁页面后忽略旧确认", async () =>
        {
            var state = Create();
            await LateConfirmation(state, "toggle-pause", () => shell.Invoke(state.Vm, "Dispose"));
        });
        TestHarness.Test("快捷键冲突：弹幕功能失效后双方的旧确认都作废，重新启用也保留原偏好", async () =>
        {
            foreach (var (action, key, restore) in new[]
            {
                ("toggle-danmaku", "M", false), ("toggle-pause", "D", false),
                ("toggle-danmaku", "M", true), ("toggle-pause", "D", true)
            })
            {
                var state = Create();
                Assert.NotNull(state.Row("弹幕", "弹幕显示开关"));
                await LateConfirmation(state, action, () =>
                {
                    state.Settings.Settings.Danmaku.Enabled = false;
                    shell.Invoke(state.Vm, "RefreshShortcutAvailability");
                    Assert.Equal(0, state.Labels("弹幕").Length);
                    if (!restore) return;
                    state.Settings.Settings.Danmaku.Enabled = true;
                    shell.Invoke(state.Vm, "RefreshShortcutAvailability");
                    Assert.NotNull(state.Row("弹幕", "弹幕显示开关"));
                }, key);
            }
        });

        State Create()
        {
            var state = shell.Create(settings =>
            {
                settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv;
                settings.Danmaku.Enabled = true;
                settings.Shortcuts.Bindings["toggle-pause"] = "Ctrl+F9";
            });
            var sections = state.List(state.Vm, "Sections");
            sections.Clear();
            foreach (var section in (IEnumerable)shell.Invoke(state.Vm, "ShortcutSections")!) sections.Add(section);
            state.Set(state.Vm, "SelectedCategory", "快捷键");
            return state;
        }

        async Task LateConfirmation(State state, string action, Action invalidate, string key = "M")
        {
            await ConfirmAfter(state, action, key, invalidate);
            Assert.Equal(0, state.Settings.Saves);
            var bindings = state.Settings.Settings.Shortcuts.Bindings;
            Assert.Equal(1, bindings.Count);
            Assert.Equal("Ctrl+F9", bindings["toggle-pause"]);
        }

        async Task ConfirmAfter(State state, string action, string key, Action duringConfirmation)
        {
            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            state.UseConfirm((_, _, _) => pending.Task);
            var task = (Task)shell.Invoke(state.Vm, "ApplyShortcutAsync", action, key)!;
            Assert.False(task.IsCompleted);
            duringConfirmation();
            pending.SetResult(true);
            await task;
        }
    }

    private static void RegisterWindowsHdr(ShellFixture shell)
    {
        var screen = new HdrDisplay("fixture-private-id", 7, true, false, true, 620, 203, 10);
        TestHarness.Test("Windows HDR：默认关闭，旧文档保留模式，授权保存往返", () =>
        {
            Assert.Equal("tonemap", new VideoSettings().HdrMode);
            var old = System.Text.Json.JsonSerializer.Deserialize<VideoSettings>("{\"HdrMode\":\"passthrough\"}")!;
            Assert.Equal("passthrough", old.HdrMode);
            Assert.False(old.TemporaryWindowsHdr);
            old.TemporaryWindowsHdr = true;
            var text = System.Text.Json.JsonSerializer.Serialize(old);
            Assert.True(System.Text.Json.JsonSerializer.Deserialize<VideoSettings>(text)!.TemporaryWindowsHdr);
        });
        TestHarness.Test("Windows HDR：明确确认才授权，隐藏保留，外部和自定义可撤销，旧开关失效", () =>
        {
            var state = Create();
            var current = screen;
            var confirmed = false;
            var revocations = 0;
            var requests = 0;
            var answer = new Func<string, string, string, Task<bool>>((_, warning, _) =>
            {
                Assert.Contains("其他应用", warning);
                Assert.Contains("短暂黑屏", warning);
                requests++;
                return Task.FromResult(confirmed);
            });
            state.UseConfirm(answer);
            Attach(state, () => Task.FromResult(current), () => revocations++);
            Assert.Equal("屏幕 7", Value(state, "当前播放屏幕"));
            Assert.Equal("支持 HDR", Value(state, "屏幕 HDR 支持情况"));
            Assert.Equal("关闭", Value(state, "Windows HDR 开关"));
            Assert.Contains("620 nits", Value(state, "Windows HDR 校准"));
            Assert.False(state.Labels(HdrTitle).Contains(HdrToggle));
            state.Choose(HdrTitle, "HDR 处理", "passthrough");
            var original = state.Row(HdrTitle, HdrToggle);
            state.Toggle(HdrTitle, HdrToggle, true);
            Assert.False(state.Get<bool>(original, "IsOn"));
            Assert.False(state.Settings.Settings.Video.TemporaryWindowsHdr);
            Assert.Equal(1, state.Settings.Saves);
            confirmed = true;
            current = screen with { Id = "different", Number = 8 };
            state.Toggle(HdrTitle, HdrToggle, true);
            Assert.False(state.Settings.Settings.Video.TemporaryWindowsHdr, "确认期间换屏不能顺带授权");
            Assert.Equal("屏幕 8", Value(state, "当前播放屏幕"));
            state.Toggle(HdrTitle, HdrToggle, true);
            Assert.True(state.Settings.Settings.Video.TemporaryWindowsHdr);
            Assert.Equal(3, requests);
            state.Choose(HdrTitle, "HDR 处理", "tonemap");
            Assert.False(state.Labels(HdrTitle).Contains(HdrToggle));
            Assert.True(state.Labels(HdrTitle).Contains(HdrRevoke));
            Assert.True(state.Settings.Settings.Video.TemporaryWindowsHdr);
            state.Choose(HdrTitle, "HDR 处理", "passthrough");
            Assert.True(state.Get<bool>(state.Row(HdrTitle, HdrToggle), "IsOn"));
            var mpv = state.Settings.Settings.Mpv;
            mpv.Pipeline = VideoPipelineKind.Standalone;
            mpv.CustomConfigEnabled = true;
            state.Reenter();
            Assert.False(state.Labels(HdrTitle).Contains(HdrToggle));
            Assert.True(state.Labels(HdrTitle).Contains(HdrRevoke));
            mpv.Backend = MpvBackendKind.ExternalMpv;
            state.Reenter();
            Assert.False(state.Labels(HdrTitle).Contains("当前播放屏幕"));
            Assert.True(state.Settings.Settings.Video.TemporaryWindowsHdr);
            state.Settings.SaveSucceeds = false;
            shell.Invoke(state.Row(HdrTitle, HdrRevoke), "Run");
            Assert.False(state.Settings.Settings.Video.TemporaryWindowsHdr);
            Assert.True(state.Get<bool>(state.Vm, "HasUnsavedChanges"));
            Assert.Equal(1, revocations);
            state.Set(original, "IsOn", false);
            state.Set(original, "IsOn", true);
            Assert.Equal(3, requests);
            Assert.False(state.Settings.Settings.Video.TemporaryWindowsHdr);
            Assert.Equal(5, state.Settings.Saves);
        });
        TestHarness.Test("Windows HDR：离页时等待中的确认不计为授权，回来后可重新确认", () =>
        {
            var state = Create();
            state.Settings.Settings.Video.HdrMode = "passthrough";
            var pending = new TaskCompletionSource<bool>();
            state.UseConfirm((_, _, _) => pending.Task);
            Attach(state, () => Task.FromResult(screen), () => throw new AssertionException("没有授权可撤销"));
            state.Toggle(HdrTitle, HdrToggle, true);
            Assert.False(state.Get<bool>(state.Row(HdrTitle, HdrToggle), "IsOn"));
            Assert.False(state.Settings.Settings.Video.TemporaryWindowsHdr);
            state.Set(state.Vm, "SelectedCategory", "播放器");
            state.Set(state.Vm, "SelectedCategory", "视频输出");
            pending.SetResult(true);
            Assert.False(state.Settings.Settings.Video.TemporaryWindowsHdr);
            Assert.Equal(0, state.Settings.Saves);
            state.Toggle(HdrTitle, HdrToggle, true);
            Assert.True(state.Settings.Settings.Video.TemporaryWindowsHdr);
            Assert.Equal(1, state.Settings.Saves);
        });
        TestHarness.Test("Windows HDR：未知、矛盾、仅广色域及权限不足均不授权，刷新和重入丢弃旧屏", async () =>
        {
            var state = Create();
            state.Settings.Settings.Video.HdrMode = "passthrough";
            var response = Task.FromResult(screen);
            Attach(state, () => response, () => throw new AssertionException("没有授权可撤销"));
            var mode = state.Row(HdrTitle, "HDR 处理");
            foreach (var invalid in new[] { screen with { Supported = false }, screen with { Enabled = null },
                screen with { Supported = false, Enabled = true }, screen with { WideColorOnly = true },
                screen with { Suspended = true }, screen with { Id = "" }, screen with { Number = 0 }, screen with { CanSwitch = false } })
            {
                response = Task.FromResult(invalid);
                await Refresh();
                Assert.False(state.Labels(HdrTitle).Contains(HdrToggle));
                if (invalid.WideColorOnly) Assert.Equal("仅支持广色域", Value(state, "屏幕 HDR 支持情况"));
            }
            response = Task.FromResult(screen with { UserEnabledButInactive = true, CanSwitch = false });
            await Refresh();
            Assert.Equal("屏幕 7", Value(state, "当前播放屏幕"));
            Assert.Equal("支持 HDR", Value(state, "屏幕 HDR 支持情况"));
            Assert.Equal("已选择开启，当前未生效", Value(state, "Windows HDR 开关"));
            Assert.False(state.Labels(HdrTitle).Contains(HdrToggle));
            response = Task.FromException<HdrDisplay>(new IOException(screen.Id));
            await Refresh();
            Assert.Equal("未知", Value(state, "当前播放屏幕"));
            Assert.Equal("未知", Value(state, "Windows HDR 开关"));
            var pending = new TaskCompletionSource<HdrDisplay>(TaskCreationOptions.RunContinuationsAsynchronously);
            response = pending.Task;
            var stale = Refresh();
            Assert.Equal("正在读取…", Value(state, "当前播放屏幕"));
            shell.Invoke(state.Vm, "Cancel");
            shell.Invoke(state.Vm, "Activate");
            response = Task.FromResult(screen with { Id = "new", Number = 2, Enabled = true, PeakNits = double.NaN });
            await Refresh();
            pending.SetResult(screen);
            await stale;
            Assert.Equal("屏幕 2", Value(state, "当前播放屏幕"));
            Assert.Equal("开启", Value(state, "Windows HDR 开关"));
            Assert.Contains("未知", Value(state, "Windows HDR 校准"));
            Assert.True(state.Labels(HdrTitle).Contains(HdrToggle));
            Assert.True(ReferenceEquals(mode, state.Row(HdrTitle, "HDR 处理")));
            Assert.Equal(0, state.Settings.Saves);
            Task Refresh() => (Task)shell.Invoke(state.Vm, "RefreshWindowsHdrAsync")!;
        });

        State Create() => shell.Create(settings => settings.Mpv.Backend = MpvBackendKind.BuiltInLibMpv);
        void Attach(State state, Func<Task<HdrDisplay>> read, Action revoke)
        {
            Assert.False(state.Labels(HdrTitle).Contains("当前播放屏幕"));
            Func<Task<bool>> noLaunch = () => throw new AssertionException("禁止启动工具");
            shell.Invoke(state.Vm, "AttachWindowsHdr", read, revoke, noLaunch, noLaunch);
            state.Set(state.Vm, "SelectedCategory", "视频输出");
        }
        static string Value(State state, string label) => state.Get<string>(state.Row(HdrTitle, label), "Value");
    }

    private static void ShaderVisibility(State state, bool enabled)
    {
        var labels = state.Labels(ShaderTitle);
        Assert.True(labels.Take(2).SequenceEqual(new[] { "画质预设", "启用着色器" }));
        foreach (var dependent in ShaderDependents) Assert.Equal(enabled, labels.Contains(dependent), dependent);
        Assert.Equal(enabled ? 7 : 2, labels.Length, "从属整行连同说明被移出 ItemsSource");
        Assert.Equal($"{labels.Length} 项", state.Get<string>(state.Card(ShaderTitle), "Count"));
    }

    private static void HdrVisibility(State state, bool visible)
    {
        Assert.Equal(visible, state.Labels(HdrTitle).Contains("HDR 输出峰值亮度"));
        Assert.NotNull(state.Row(HdrTitle, "HDR 处理"));
        Assert.NotNull(state.Row(HdrTitle, "HDR 参考白亮度"));
        Assert.Equal(visible ? 12 : 11, state.Labels(HdrTitle).Length);
    }

    private static void BackVisibility(State state, bool visible)
    {
        foreach (var row in BackRows) Assert.Equal(visible, state.Labels(SubtitleAppearanceTitle).Contains(row), row);
        Assert.NotNull(state.Row(SubtitleAppearanceTitle, "阴影偏移 / 背景盒留白"));
        Assert.NotNull(state.Row(SubtitleAppearanceTitle, "字幕底板"));
        // 字幕编码 2026-10-27 起在「编码与画面」那张卡上，不在外观卡里。
        Assert.NotNull(state.Row("编码与画面", "字幕编码"));
        // 外观卡：示例、外观应用范围、字体、字号、缩放、加粗、文字颜色、描边大小、描边颜色、阴影、字幕底板
        // = 11 行；底板打开时多出「底板颜色」「底板不透明度」两行。
        Assert.Equal(visible ? 13 : 11, state.Labels(SubtitleAppearanceTitle).Length);
    }

    private static string ModeName(string mode) => mode.Length == 0 ? "未指定" : mode;

    private sealed class FakeSettings : ISettingsService
    {
        public AppSettings Settings { get; } = new();
        public int Saves { get; private set; }
        public bool SaveSucceeds { get; set; } = true;
        public event EventHandler? SaveStateChanged { add { } remove { } }
        public bool HasUnsavedChanges { get; private set; }
        public bool TrySave() { Saves++; HasUnsavedChanges = !SaveSucceeds; return SaveSucceeds; }
        public void SaveDeferred() => TrySave();
        public void Save() => throw new InvalidOperationException("只允许假 TrySave");
        public ServerProfile ResolveServer(string url) => throw new InvalidOperationException("禁止登录路径");
        public AccountProfile ResolveAccount(ServerProfile server, string username) => throw new InvalidOperationException("禁止账号路径");
        public void ExportPreferences(string path) => throw new InvalidOperationException("禁止配置 IO");
        public AppSettings ReadBackup(string path) => throw new InvalidOperationException("禁止配置 IO");
    }

    private sealed class ShellFixture
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly Type _vm;
        public ShellFixture(string shellAssemblyPath, string sourceRoot)
        {
            var root = Path.GetFullPath(sourceRoot);
            var path = Path.GetFullPath(shellAssemblyPath);
            var release = Path.Combine(root, "src", "Momoka.Shell", "bin", "x64", "Release") + Path.DirectorySeparatorChar;
            if (!File.Exists(Path.Combine(root, "Momoka.sln")) || !path.StartsWith(release, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFileName(path), "Momoka.dll", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("只加载本树当前 x64 Release Shell 程序集");
            var directory = Path.GetDirectoryName(path)!;
            AssemblyLoadContext.Default.Resolving += (context, name) =>
            {
                var candidate = Path.Combine(directory, name.Name + ".dll");
                return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
            };
            var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            _vm = assembly.GetType("Momoka.Shell.ViewModels.SettingsViewModel", throwOnError: true)!;
        }
        public object NewViewModel() => Activator.CreateInstance(_vm)!;
        public object? Invoke(object target, string name, params object?[] args) =>
            (target.GetType().GetMethod(name, Members) ?? throw new AssertionException("缺入口 " + name)).Invoke(target, args);
        public T Get<T>(object target, string name) => (T)target.GetType().GetProperty(name, Members)!.GetValue(target)!;
        public void Set(object target, string name, object value) => target.GetType().GetProperty(name, Members)!.SetValue(target, value);
        public IList List(object target, string name) => Get<IList>(target, name);
        public State Create(Action<AppSettings>? configure = null) => new(this, configure);
        public string Builder(string applicable, string original) => _vm.GetMethod(applicable, Members) is not null ? applicable : original;
    }

    private sealed class State
    {
        private readonly ShellFixture _shell;
        public object Vm { get; }
        public FakeSettings Settings { get; } = new();
        public int Pushes { get; private set; }
        public State(ShellFixture shell, Action<AppSettings>? configure)
        {
            _shell = shell;
            var settings = Settings.Settings;
            settings.Shaders.Enabled = true;
            settings.Shaders.Gpu = GpuTier.High;
            settings.Shaders.ManualGroup = new ShaderStaging(settings).Catalog[1].Id;
            settings.Shaders.AutoAnimeProfile = false;
            settings.Shaders.RestoreVintageSources = false;
            settings.Shaders.DisableForUltraHighRes = false;
            settings.Video.HdrMode = "";
            settings.Video.HdrPeakNits = 731;
            settings.Playback.SubtitleBackColor = "#123456";
            settings.Playback.SubtitleBackOpacity = 37;
            settings.Mpv.Backend = MpvBackendKind.ExternalMpv; // 后端仅是假偏好，不起进程；避免构建无关自定义配置卡。
            configure?.Invoke(settings);
            Vm = shell.NewViewModel();
            var attach = Vm.GetType().GetMethod("Attach", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var args = attach.GetParameters().Select(parameter => parameter.Name switch
            {
                "settings" => (object)Settings,
                "shaders" => new ShaderStaging(settings),
                "pushSubtitleStyle" => (Func<Task>)(() => { Pushes++; return Task.CompletedTask; }),
                _ => null
            }).ToArray();
            shell.Invoke(Vm, "Attach", args);
            Rebuild();
        }
        public void Rebuild()
        {
            var sections = _shell.List(Vm, "Sections");
            sections.Clear();
            // 修前用原真实卡，修后使用 Reload 已接入的适用性卡；静态接线测试另外核对正式调用。
            foreach (var method in new[] { "VideoCard", _shell.Builder("ApplicableShaderCard", "ShaderCard"),
                _shell.Builder("ApplicableHdrCard", "HdrCard"), "FrameInterpolationCard", "TrailerCard" })
                sections.Add(_shell.Invoke(Vm, method)!);
            foreach (var section in (IEnumerable)_shell.Invoke(Vm, "HomeSections")!) sections.Add(section);
            // 字幕 2026-10-27 拆成三张卡，建卡入口返回一份列表，逐张加。
            foreach (var section in (IEnumerable)_shell.Invoke(Vm, "SubtitleSections")!) sections.Add(section);
        }
        public object Card(string title) => _shell.List(Vm, "Sections").Cast<object>().Single(card => Get<string>(card, "Title") == title);
        public IList Rows(object card) => _shell.List(card, "Rows");
        public object Row(string title, string label) => Rows(Card(title)).Cast<object>().Single(row => Get<string>(row, "Label") == label);
        public string[] Labels(string title) => Rows(Card(title)).Cast<object>().Select(row => Get<string>(row, "Label")).ToArray();
        public T Get<T>(object target, string name) => _shell.Get<T>(target, name);
        public void Set(object target, string name, object value) => _shell.Set(target, name, value);
        public IList List(object target, string name) => _shell.List(target, name);
        public void UseConfirm(Func<string, string, string, Task<bool>> answer)
        {
            var confirm = Vm.GetType().Assembly.GetType("Momoka.Shell.ViewModels.ConfirmRequest", true)!;
            _shell.Invoke(Vm, "UseConfirm", answer.Method.CreateDelegate(confirm, answer.Target));
        }
        public void Toggle(string title, string label, bool value) => Set(Row(title, label), "IsOn", value);
        public void Shadow(double value) => Set(Row(SubtitleAppearanceTitle, "阴影偏移 / 背景盒留白"), "Value", value);
        public string SelectedLabel(string title, string label) => Get<string>(Get<object>(Row(title, label), "Selected"), "Label");
        public void Choose(string title, string label, string value)
        {
            var row = Row(title, label);
            var options = label switch
            {
                "画质预设" => MpvOutputOptions.QualityPresets,
                "HDR 处理" => MpvOutputOptions.HdrModes,
                "字幕底板" => MpvOutputOptions.SubtitleBackStyles,
                _ => throw new AssertionException("未知选项组")
            };
            var choiceLabel = options.Single(option => option.Value == value).Label;
            var choice = Get<IEnumerable>(row, "Choices").Cast<object>().Single(choice => Get<string>(choice, "Label") == choiceLabel);
            Set(row, "Selected", choice);
        }
        public void Reenter() => ((Task)_shell.Invoke(Vm, "RefreshAudioDevicesAsync")!).GetAwaiter().GetResult();
    }
}
