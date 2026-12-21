using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// mpv 字幕识别配置（slang、subs-match-os-language、subs-with-matching-audio、subs-fallback、subs-fallback-forced）
/// 与详情页自动项文案、两条播放管线、本地文件规划和同窗换片的接线契约。全部是纯规则或假后端，不连服务器、不启动真实播放器。
/// </summary>
internal static class SubtitleMpvConfigTests
{
    public static void Register()
    {
        Test("字幕识别配置：默认简体中文+中文关闭操作系统语言并按默认轨兜底", () =>
        {
            var cfg = SubtitleMpvConfig.From(new PlaybackSettings());
            Assert.Equal(TrackLanguagePriority.ToMpvValue("简体中文,中文"), cfg.LanguageList);
            Assert.Equal("no", cfg.MatchOsLanguage);
            Assert.Equal("yes", cfg.WithMatchingAudio);
            Assert.Equal("default", cfg.Fallback);
            Assert.Equal("yes", cfg.FallbackForced);
            Assert.Equal("简体中文", cfg.TargetLabel);
            Assert.False(cfg.ForcedOnly);
            Assert.Equal(
                "subs-match-os-language=no|subs-with-matching-audio=yes|subs-fallback=default|subs-fallback-forced=yes",
                string.Join("|", cfg.Options.Select(option => $"{option.Key}={option.Value}")));
        });

        Test("字幕识别配置：仅简体或仅繁体随默认回退开关切换兜底策略", () =>
        {
            foreach (var language in new[] { "简体中文", "繁体中文" })
            {
                foreach (var fallback in new[] { true, false })
                {
                    var playback = new PlaybackSettings
                    {
                        SubtitleLanguages = [language],
                        SubtitleFallbackToDefault = fallback
                    };
                    var cfg = SubtitleMpvConfig.From(playback);
                    Assert.Equal(TrackLanguagePriority.ToMpvValue(language), cfg.LanguageList);
                    Assert.Equal(fallback ? "default" : "no", cfg.Fallback, $"{language} 回退开关 {fallback}");
                    Assert.Equal(fallback ? "yes" : "no", cfg.FallbackForced, $"{language} 强制回退 {fallback}");
                    Assert.Equal("no", cfg.MatchOsLanguage);
                    Assert.Equal(language, cfg.TargetLabel);
                    if (language == "简体中文")
                    {
                        Assert.DoesNotContain("zh-Hant", cfg.LanguageList!);
                        Assert.Contains("zh-Hans", cfg.LanguageList!);
                    }
                    else
                    {
                        Assert.DoesNotContain("zh-Hans", cfg.LanguageList!);
                        Assert.Contains("zh-Hant", cfg.LanguageList!);
                    }

                    var request = Plan(App(playback), Source());
                    AssertOption(request, "subs-match-os-language", "no");
                    AssertOption(request, "subs-fallback", fallback ? "default" : "no");
                    AssertOption(request, "subs-fallback-forced", fallback ? "yes" : "no");
                    Assert.Equal(cfg.LanguageList, request.SubtitleLanguage);
                }
            }
        });

        Test("字幕识别配置：空语言优先级视为跟随默认字幕，不受回退开关影响", () =>
        {
            foreach (var fallback in new[] { true, false })
            {
                var playback = new PlaybackSettings
                {
                    SubtitleLanguages = [],
                    SubtitleFallbackToDefault = fallback
                };
                var cfg = SubtitleMpvConfig.From(playback);
                Assert.Null(cfg.LanguageList);
                Assert.Equal("default", cfg.Fallback);
                Assert.Equal("yes", cfg.FallbackForced);
                Assert.Equal("no", cfg.MatchOsLanguage);
                Assert.Equal("默认字幕", cfg.TargetLabel);

                var app = App(playback);
                var request = Plan(app, Source());
                Assert.False(request.SubtitlesDisabled);
                Assert.Null(request.SubtitleLanguage);
                AssertOption(request, "subs-match-os-language", "no");
                AssertOption(request, "subs-fallback", "default");
                AssertOption(request, "subs-fallback-forced", "yes");
                Assert.DoesNotContain("--slang=", Line(Arguments(request)));

                var rows = ItemDetail.SubtitleRows(app.Playback, Source());
                Assert.Equal("自动 · 默认字幕", rows[0].Text);
                Assert.Equal("自动 · 默认字幕", rows[0].ShortText);
                Assert.DoesNotContain("由 mpv 决定", rows[0].Text);
            }
        });

        Test("字幕识别配置：其他语言排末尾允许任意兜底，仅其他语言或排首位显示任意语言", () =>
        {
            var trailing = SubtitleMpvConfig.From(new PlaybackSettings
            {
                SubtitleLanguages = ["简体中文", TrackLanguagePriority.Any]
            });
            Assert.Equal(TrackLanguagePriority.ToMpvValue("简体中文"), trailing.LanguageList);
            Assert.Equal("yes", trailing.Fallback);
            Assert.Equal("yes", trailing.FallbackForced);
            Assert.Equal("简体中文", trailing.TargetLabel);

            var onlyAny = SubtitleMpvConfig.From(new PlaybackSettings
            {
                SubtitleLanguages = [TrackLanguagePriority.Any]
            });
            Assert.Null(onlyAny.LanguageList);
            Assert.Equal("yes", onlyAny.Fallback);
            Assert.Equal("yes", onlyAny.FallbackForced);
            Assert.Equal("任意语言", onlyAny.TargetLabel);

            var anyFirst = SubtitleMpvConfig.From(new PlaybackSettings
            {
                SubtitleLanguages = [TrackLanguagePriority.Any, "英语"]
            });
            Assert.Equal(TrackLanguagePriority.ToMpvValue("英语"), anyFirst.LanguageList,
                "其他语言不产生语言码，只影响兜底策略与界面目标");
            Assert.Equal("yes", anyFirst.Fallback);
            Assert.Equal("任意语言", anyFirst.TargetLabel);

            var app = App(new PlaybackSettings { SubtitleLanguages = [TrackLanguagePriority.Any] });
            var rows = ItemDetail.SubtitleRows(app.Playback, Source());
            Assert.Equal("自动 · 任意语言", rows[0].Text);
            Assert.Equal("自动 · 任意语言", rows[0].ShortText);
            Assert.DoesNotContain("自动 · 其他语言", rows[0].Text);
            Assert.DoesNotContain("由 mpv 决定", rows[0].Text);

            // 客户端选轨仍按用户排序截断：其他语言排首位时先接受任意轨，排在后面时点名语言先胜出。
            var source = Source(Subtitle(1, "kor"), Subtitle(2, "eng"));
            source.DefaultSubtitleStreamIndex = 1;
            Assert.Equal(1, TrackSelection.Resolve(new PlaybackSettings
            {
                SubtitleLanguages = [TrackLanguagePriority.Any, "英语"]
            }, source).Subtitle.Stream?.Index);
            Assert.Equal(2, TrackSelection.Resolve(new PlaybackSettings
            {
                SubtitleLanguages = ["英语", TrackLanguagePriority.Any]
            }, source).Subtitle.Stream?.Index);
            Assert.Equal(1, TrackSelection.Resolve(new PlaybackSettings
            {
                SubtitleLanguages = ["简体中文", TrackLanguagePriority.Any]
            }, source).Subtitle.Stream?.Index,
                "排末尾的其他语言只在所选语言都不匹配后接手剩余轨道");
        });

        Test("字幕识别配置：未知原始语言码原样进入 slang 与界面目标", () =>
        {
            var unknown = SubtitleMpvConfig.From(new PlaybackSettings { SubtitleLanguages = ["xyz"] });
            Assert.Equal("xyz", unknown.LanguageList);
            Assert.Equal("default", unknown.Fallback);
            Assert.Equal("yes", unknown.FallbackForced);
            Assert.Equal("xyz", unknown.TargetLabel);

            var trailing = SubtitleMpvConfig.From(new PlaybackSettings { SubtitleLanguages = ["简体中文", "xyz"] });
            Assert.Equal(TrackLanguagePriority.ToMpvValue("简体中文,xyz"), trailing.LanguageList);
            Assert.Equal("简体中文", trailing.TargetLabel);

            var app = App(new PlaybackSettings { SubtitleLanguages = ["xyz"] });
            var rows = ItemDetail.SubtitleRows(app.Playback, Source());
            Assert.Equal("自动 · xyz", rows[0].Text);
            Assert.Equal("自动 · xyz", rows[0].ShortText);
            Assert.Equal("xyz", Plan(app, Source()).SubtitleLanguage);
        });

        Test("字幕识别配置：只显示强制字幕下发强制策略，服务器缺元数据与本地无元数据均保守关闭", () =>
        {
            var app = App(new PlaybackSettings
            {
                SubtitleMode = SubtitleMode.ForcedOnly,
                SubtitleLanguages = ["中文"],
                SubtitleFallbackToDefault = false
            });
            var cfg = SubtitleMpvConfig.From(app.Playback);
            Assert.Equal("yes", cfg.WithMatchingAudio);
            Assert.Equal("no", cfg.Fallback);
            Assert.Equal("always", cfg.FallbackForced);
            Assert.True(cfg.ForcedOnly);
            Assert.Equal("中文", cfg.TargetLabel);

            var missing = Plan(app, Source());
            Assert.True(missing.SubtitlesDisabled);
            Assert.Null(missing.SubtitleId);
            Assert.True(Arguments(missing).Contains("--sid=no"), "--sid=no 覆盖自动语言配置");
            AssertOption(missing, "subs-with-matching-audio", "yes");
            AssertOption(missing, "subs-fallback", "no");
            AssertOption(missing, "subs-fallback-forced", "always");
            Assert.Contains("不显示字幕", ItemDetail.SubtitleRows(app.Playback, Source())[0].Text);

            var mixed = Source(Subtitle(2), Subtitle(3, forced: true));
            var selected = Plan(app, mixed);
            Assert.False(selected.SubtitlesDisabled);
            Assert.Equal(3, selected.SubtitleStreamIndex);
            Assert.NotNull(selected.SubtitleId);
            AssertOption(selected, "subs-fallback", "no");
            AssertOption(selected, "subs-fallback-forced", "always");

            var local = PlanLocal(app);
            Assert.True(local.SubtitlesDisabled, "本地文件没有元数据且 mpv 无法阻止匹配 slang 的普通字幕，保守关闭");
            AssertOption(local, "subs-match-os-language", "no");
            AssertOption(local, "subs-with-matching-audio", "yes");
            AssertOption(local, "subs-fallback", "no");
            AssertOption(local, "subs-fallback-forced", "always");
            Assert.Equal("zh,chi,zho", local.SubtitleLanguage);
            Assert.True(Arguments(local).Contains("--sid=no"), "本地仅强制模式保守关闭字幕");
        });

        Test("字幕识别配置：从不显示在服务器与本地计划都明确关闭", () =>
        {
            var app = App(new PlaybackSettings
            {
                SubtitleMode = SubtitleMode.Off,
                SubtitleLanguages = ["简体中文", "中文"]
            });
            var source = Source(Subtitle(1, "chi"));
            var request = Plan(app, source);
            Assert.True(request.SubtitlesDisabled);
            Assert.Null(request.SubtitleId);
            Assert.True(Arguments(request).Contains("--sid=no"), "明确关闭字幕");
            var rows = ItemDetail.SubtitleRows(app.Playback, source);
            Assert.Equal("自动（不显示字幕）", rows[0].Text);
            Assert.Equal("自动（不显示字幕）", rows[0].ShortText);

            var local = PlanLocal(app);
            Assert.True(local.SubtitlesDisabled);
            Assert.True(Arguments(local).Contains("--sid=no"), "本地文件同样明确关闭字幕");
            AssertOption(local, "subs-match-os-language", "no");
            AssertOption(local, "subs-fallback", "default");
            AssertOption(local, "subs-fallback-forced", "yes");
        });

        Test("字幕识别配置：音轨为外语时显示字幕——母语关闭、外语沿用同一套语言配置", () =>
        {
            var app = App(new PlaybackSettings
            {
                SubtitleMode = SubtitleMode.ForeignAudioOnly,
                SubtitleLanguages = ["简体中文", "中文"]
            });

            var native = Source(Audio(1, "chi"), Subtitle(2, "chi"));
            Assert.True(Plan(app, native).SubtitlesDisabled, "音轨命中母语时明确关闭字幕");
            Assert.True(Arguments(Plan(app, native)).Contains("--sid=no"), "母语音轨明确关闭字幕");
            Assert.Equal("自动（不显示字幕）", ItemDetail.SubtitleRows(app.Playback, native)[0].Text);

            var foreign = Source(
                Audio(1, "jpn"),
                Subtitle(2, "chi", "字幕组A"),
                Subtitle(3, "chi", "字幕组B"));
            var request = Plan(app, foreign);
            Assert.False(request.SubtitlesDisabled);
            Assert.Null(request.SubtitleId, "两条中文轨客户端分不开，仍交给 mpv");
            Assert.Null(request.SubtitleStreamIndex);
            AssertOption(request, "subs-match-os-language", "no");
            AssertOption(request, "subs-with-matching-audio", "no");
            AssertOption(request, "subs-fallback", "default");
            AssertOption(request, "subs-fallback-forced", "yes");
            Assert.Equal(TrackLanguagePriority.ToMpvValue("简体中文,中文"), request.SubtitleLanguage);
            Assert.Equal("自动 · 简体中文", ItemDetail.SubtitleRows(app.Playback, foreign)[0].Text);
            var explicitAudio = ItemDetail.SubtitleRows(app.Playback, foreign, foreign.MediaStreams[0]);
            Assert.Equal("自动 · 简体中文", explicitAudio[0].Text);

            var local = PlanLocal(app);
            Assert.False(local.SubtitlesDisabled);
            Assert.Equal(request.SubtitleLanguage, local.SubtitleLanguage);
            AssertOption(local, "subs-with-matching-audio", "no");
            AssertOption(local, "subs-fallback", "default");
            AssertOption(local, "subs-fallback-forced", "yes");
            Assert.True(Arguments(local).Contains("--subs-with-matching-audio=no"), "本地文件外语模式关闭同语自动字幕");
        });

        Test("字幕识别配置：多条同语言字段、标题无法区分的中文轨仍交给 mpv 而不是按库序猜", () =>
        {
            var tracks = Enumerable.Range(1, 4)
                .Select(index => Subtitle(index, "chi", $"字幕组{index}"))
                .ToArray();
            foreach (var track in tracks) track.DisplayTitle = "Chinese (ASS)";
            var source = Source(tracks);
            source.DefaultSubtitleStreamIndex = 2;
            var app = App(new PlaybackSettings { SubtitleLanguages = ["简体中文", "中文"] });

            var auto = TrackSelection.Resolve(app.Playback, source).Subtitle;
            Assert.Null(auto.Stream);
            Assert.False(auto.Disabled);

            var request = Plan(app, source);
            Assert.False(request.SubtitlesDisabled);
            Assert.Null(request.SubtitleId);
            Assert.Null(request.SubtitleStreamIndex);
            Assert.False(Arguments(request).Contains("--sid=no"), "交给 mpv 不是明确关闭");
            Assert.False(Arguments(request).Any(argument => argument.StartsWith("--sid=", StringComparison.Ordinal)), "交给 mpv 不显式指定轨道");
            AssertOption(request, "subs-match-os-language", "no");
            AssertOption(request, "subs-fallback", "default");
            AssertOption(request, "subs-fallback-forced", "yes");
            Assert.Equal("auto", InlineSwitch.PerFile(request).First(pair => pair.Key == "sid").Value);

            var rows = ItemDetail.SubtitleRows(app.Playback, source);
            Assert.Equal("自动 · 简体中文", rows[0].Text);
            Assert.Equal("自动 · 简体中文", rows[0].ShortText);

            // 标题规则把候选筛到一条时，客户端明确选定那一条而不是继续交给 mpv。
            app.Playback.SubtitleTitleRules = [new("字幕组1", TitlePreference.Prefer)];
            var narrowed = Plan(app, source);
            Assert.False(narrowed.SubtitlesDisabled);
            Assert.Equal(1, narrowed.SubtitleStreamIndex);
            Assert.NotNull(narrowed.SubtitleId);
            Assert.True(Arguments(narrowed).Contains($"--sid={narrowed.SubtitleId}"), "标题筛出唯一候选时显式指定轨道");
            AssertOption(narrowed, "subs-fallback", "default");
        });

        Test("字幕识别配置：标题能区分简繁时仍显式选轨，切换语言设置同时改变选轨与配置", () =>
        {
            var traditional = Subtitle(1, "chi", "繁体中文 · 繁日双语");
            var simplified = Subtitle(2, "chi", "简体中文 · 简日双语");
            var source = Source(traditional, simplified);
            var app = App(new PlaybackSettings { SubtitleLanguages = ["简体中文", "中文"] });

            var simplifiedPlan = Plan(app, source);
            Assert.Equal(2, simplifiedPlan.SubtitleStreamIndex);
            Assert.NotNull(simplifiedPlan.SubtitleId);
            AssertOption(simplifiedPlan, "subs-fallback", "default");
            AssertOption(simplifiedPlan, "subs-fallback-forced", "yes");
            Assert.Equal("自动 · " + simplified.ToDisplayLabel(),
                ItemDetail.SubtitleRows(app.Playback, source)[0].Text);
            Assert.Equal(simplified.ToDisplayLabel(),
                ItemDetail.SubtitleRows(app.Playback, source)[0].ShortText);

            app.Playback.SubtitleLanguages = ["繁体中文", "中文"];
            app.Playback.SubtitleFallbackToDefault = false;
            var traditionalPlan = Plan(app, source);
            Assert.Equal(1, traditionalPlan.SubtitleStreamIndex);
            Assert.NotNull(traditionalPlan.SubtitleId);
            Assert.Equal(TrackLanguagePriority.ToMpvValue("繁体中文,中文"), traditionalPlan.SubtitleLanguage);
            AssertOption(traditionalPlan, "subs-match-os-language", "no");
            AssertOption(traditionalPlan, "subs-fallback", "no");
            AssertOption(traditionalPlan, "subs-fallback-forced", "no");
            Assert.Equal("自动 · " + traditional.ToDisplayLabel(),
                ItemDetail.SubtitleRows(app.Playback, source)[0].Text);
            Assert.True(Arguments(traditionalPlan).Contains($"--slang={traditionalPlan.SubtitleLanguage}"), "slang 随语言设置切换");
            Assert.True(Arguments(traditionalPlan).Contains("--subs-fallback=no"), "回退开关关闭时下发 no");
        });

        Test("字幕识别配置：手动选轨与不使用字幕优先于自动语言配置", () =>
        {
            var source = Source(Subtitle(1, "chi", "字幕组A"), Subtitle(2, "chi", "字幕组B"));
            var app = App(new PlaybackSettings { SubtitleLanguages = ["简体中文", "中文"] });

            var explicitTrack = Plan(app, source, explicitSubtitle: 1);
            Assert.False(explicitTrack.SubtitlesDisabled);
            Assert.Equal(1, explicitTrack.SubtitleStreamIndex);
            Assert.NotNull(explicitTrack.SubtitleId);
            Assert.True(Arguments(explicitTrack).Contains($"--sid={explicitTrack.SubtitleId}"), "手动轨道优先");
            Assert.False(Arguments(explicitTrack).Contains("--sid=no"), "手动轨道不是关闭");
            AssertOption(explicitTrack, "subs-fallback", "default");

            var disabled = Plan(app, source, subtitlesDisabled: true);
            Assert.True(disabled.SubtitlesDisabled);
            Assert.Null(disabled.SubtitleId);
            Assert.Null(disabled.SubtitleStreamIndex);
            Assert.True(Arguments(disabled).Contains("--sid=no"), "手动不使用字幕明确关闭");
            Assert.Equal("no", InlineSwitch.PerFile(disabled).First(pair => pair.Key == "sid").Value);
        });

        Test("字幕下拉：交给 mpv 时显示目标语言或策略，收起态一致且不出现由 mpv 决定", () =>
        {
            var cases = new (string[] Languages, bool Fallback, string Expected)[]
            {
                (["简体中文", "中文"], true, "自动 · 简体中文"),
                (["繁体中文"], true, "自动 · 繁体中文"),
                (["英语"], true, "自动 · 英语"),
                ([], false, "自动 · 默认字幕"),
                ([TrackLanguagePriority.Any], true, "自动 · 任意语言"),
                ([TrackLanguagePriority.Any, "英语"], true, "自动 · 任意语言"),
                (["xyz"], true, "自动 · xyz")
            };
            foreach (var (languages, fallback, expected) in cases)
            {
                var app = App(new PlaybackSettings
                {
                    SubtitleLanguages = [.. languages],
                    SubtitleFallbackToDefault = fallback
                });
                var rows = ItemDetail.SubtitleRows(app.Playback, Source());
                Assert.Equal(expected, rows[0].Text, string.Join(",", languages));
                Assert.Equal(expected, rows[0].ShortText, string.Join(",", languages) + " 收起态");
                Assert.DoesNotContain("由 mpv 决定", rows[0].Text);
                Assert.DoesNotContain("由 mpv 决定", rows[0].ShortText);
                Assert.Equal("不使用字幕", rows[1].Text);
            }

            // 音频自动行不受影响：仍沿用原有「由 mpv 决定」与轨道名逻辑。
            Assert.Equal("自动（由 mpv 决定）", ItemDetail.AutoLabel(null));
            Assert.Equal("自动 · 日语 · AAC", ItemDetail.AutoLabel("日语 · AAC"));
            var audioOnlyRows = ItemDetail.AudioRows(new PlaybackSettings(), Source());
            Assert.Equal("自动（由 mpv 决定）", audioOnlyRows[0].Text);
            Assert.Equal(1, audioOnlyRows.Count);
        });

        Test("字幕下拉：明确选出轨道时仍显示轨道名，收起态去掉自动前缀", () =>
        {
            var english = Subtitle(1, "eng");
            english.DisplayLanguage = "English";
            english.DisplayTitle = "English (SRT)";
            var source = Source(english);
            var app = App(new PlaybackSettings { SubtitleLanguages = ["英语"] });
            var rows = ItemDetail.SubtitleRows(app.Playback, source);
            Assert.Equal("自动 · English (SRT)", rows[0].Text);
            Assert.Equal("English (SRT)", rows[0].ShortText);
        });

        Test("字幕识别配置：TargetLabelFor 对未清洗输入与旧值做规范化", () =>
        {
            Assert.Equal("默认字幕", SubtitleMpvConfig.TargetLabelFor([" ", "\t"]));
            Assert.Equal("任意语言", SubtitleMpvConfig.TargetLabelFor([" 其他字幕 "]));
            Assert.Equal("简体中文", SubtitleMpvConfig.TargetLabelFor([" ", " 简体中文 ", "中文"]));
            Assert.Equal("xyz", SubtitleMpvConfig.TargetLabelFor([" xyz "]));
        });

        Test("字幕选项：内置 libmpv、外部 mpv 与本地文件规划收到同一套配置", () =>
        {
            var scenarios = new (string[] Languages, bool Fallback, SubtitleMode Mode)[]
            {
                (["简体中文", "中文"], true, SubtitleMode.Always),
                (["简体中文"], false, SubtitleMode.Always),
                (["繁体中文", "英语"], false, SubtitleMode.Always),
                ([TrackLanguagePriority.Any], true, SubtitleMode.Always),
                (["简体中文", TrackLanguagePriority.Any], true, SubtitleMode.Always),
                ([], true, SubtitleMode.Always),
                ([], false, SubtitleMode.Always),
                (["中文"], true, SubtitleMode.ForcedOnly),
                (["英语"], false, SubtitleMode.ForeignAudioOnly)
            };
            foreach (var (languages, fallback, mode) in scenarios)
            {
                var app = App(new PlaybackSettings
                {
                    SubtitleLanguages = [.. languages],
                    SubtitleFallbackToDefault = fallback,
                    SubtitleMode = mode
                });
                var server = Plan(app, Source());
                var local = PlanLocal(app);

                foreach (var request in new[] { server, local })
                {
                    var cfg = SubtitleMpvConfig.From(app.Playback);
                    Assert.Equal(cfg.LanguageList, request.SubtitleLanguage);
                    foreach (var (name, value) in cfg.Options)
                        AssertOption(request, name, value);

                    var arguments = Arguments(request);
                    foreach (var (name, value) in cfg.Options)
                    {
                        var expected = $"--{name}={value}";
                        Assert.Equal(1, arguments.Count(argument => argument == expected),
                            $"{string.Join(",", languages)}/{name} 应恰好下发一次");
                    }
                    if (cfg.LanguageList is null) Assert.DoesNotContain("--slang=", Line(arguments));
                    else Assert.True(arguments.Contains($"--slang={cfg.LanguageList}"), "外部参数带 slang");

                    foreach (var pipeline in new[] { VideoPipelineKind.Integrated, VideoPipelineKind.Standalone })
                    {
                        var contract = LibMpvPipelinePolicy.Build(pipeline, request.PlayerOptions, (1600, 900));
                        foreach (var (name, value) in cfg.Options)
                            Assert.Equal(value, contract.Single(option => option.Name == name).Value,
                                $"{pipeline} 契约应写入 {name}");
                    }
                }

                foreach (var (name, _) in SubtitleMpvConfig.From(app.Playback).Options)
                    Assert.Equal(Option(server, name), Option(local, name));
            }
        });

        Test("字幕选项：音轨模式（纯音乐）继续关闭字幕且不带识别配置", () =>
        {
            var app = App(new PlaybackSettings { SubtitleLanguages = ["简体中文", "中文"] });
            var request = new PlaybackPlanner(app, new ShaderGroupResolver(app.Shaders)).Plan(new PlaybackTicket
            {
                AudioOnly = true,
                Item = new EmbyItem { Id = "music", Name = "音乐", Type = EmbyItemType.Audio },
                Source = Source(Audio(1, "jpn"))
            }, Connection());
            Assert.True(request.SubtitlesDisabled);
            Assert.False(request.PlayerOptions.Any(option => SubtitleMpvConfig.OptionNames.Contains(option.Key)));
        });

        Test("字幕选项：同窗换片按新票重写识别配置，新票没有时恢复 mpv 出厂默认且不触发重开", () =>
        {
            var defaults = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["subs-match-os-language"] = "yes",
                ["subs-with-matching-audio"] = "yes",
                ["subs-fallback"] = "default",
                ["subs-fallback-forced"] = "yes"
            };
            foreach (var name in SubtitleMpvConfig.OptionNames)
            {
                Assert.True(InlineSwitch.PerFilmNames.Contains(name), name);
                Assert.True(InlineSwitch.IsFilmScoped(name), name);
            }

            var app = App(new PlaybackSettings { SubtitleLanguages = ["简体中文", "中文"] });
            var first = Plan(app, Source());
            var firstFilm = InlineSwitch.FilmScoped(defaults, first).ToDictionary(pair => pair.Key, pair => pair.Value);
            Assert.Equal("no", firstFilm["subs-match-os-language"]);
            Assert.Equal("yes", firstFilm["subs-with-matching-audio"]);
            Assert.Equal("default", firstFilm["subs-fallback"]);
            Assert.Equal("yes", firstFilm["subs-fallback-forced"]);

            app.Playback.SubtitleLanguages = ["繁体中文"];
            app.Playback.SubtitleFallbackToDefault = false;
            app.Playback.SubtitleMode = SubtitleMode.ForeignAudioOnly;
            var second = Plan(app, Source());
            var secondFilm = InlineSwitch.FilmScoped(defaults, second).ToDictionary(pair => pair.Key, pair => pair.Value);
            Assert.Equal("no", secondFilm["subs-match-os-language"]);
            Assert.Equal("no", secondFilm["subs-with-matching-audio"]);
            Assert.Equal("no", secondFilm["subs-fallback"]);
            Assert.Equal("no", secondFilm["subs-fallback-forced"]);
            var secondFile = InlineSwitch.PerFile(second).ToDictionary(pair => pair.Key, pair => pair.Value);
            Assert.Equal(TrackLanguagePriority.ToMpvValue("繁体中文"), secondFile["slang"]);
            Assert.Equal("auto", secondFile["sid"]);

            app.Playback.SubtitleMode = SubtitleMode.ForcedOnly;
            var forced = Plan(app, Source());
            var forcedFilm = InlineSwitch.FilmScoped(defaults, forced).ToDictionary(pair => pair.Key, pair => pair.Value);
            Assert.Equal("yes", forcedFilm["subs-with-matching-audio"]);
            Assert.Equal("no", forcedFilm["subs-fallback"]);
            Assert.Equal("always", forcedFilm["subs-fallback-forced"]);
            var forcedFile = InlineSwitch.PerFile(forced).ToDictionary(pair => pair.Key, pair => pair.Value);
            Assert.Equal("no", forcedFile["sid"]);

            var bare = new PlaybackRequest { MediaUrl = new Uri("http://192.0.2.1/fixture"), Title = "fixture" };
            var reset = InlineSwitch.FilmScoped(defaults, bare).ToDictionary(pair => pair.Key, pair => pair.Value);
            Assert.Equal("yes", reset["subs-match-os-language"]);
            Assert.Equal("yes", reset["subs-with-matching-audio"]);
            Assert.Equal("default", reset["subs-fallback"]);
            Assert.Equal("yes", reset["subs-fallback-forced"]);

            // 识别配置不进启动签名：换语言设置后两集仍可沿用同一个 mpv 实例。
            app.Playback.SubtitleMode = SubtitleMode.Always;
            app.Playback.SubtitleLanguages = ["简体中文", "中文"];
            app.Playback.SubtitleFallbackToDefault = true;
            var again = Plan(app, Source());
            var baseline = LibMpvBackend.Baseline(second.PlayerOptions, second.ShaderOptionCount);
            Assert.False(baseline.Any(option => SubtitleMpvConfig.OptionNames.Contains(option.Key)));
            var signatureFirst = LibMpvBackend.Signature(app.Mpv, app.Playback, first, []);
            var signatureSecond = LibMpvBackend.Signature(app.Mpv, app.Playback, second, []);
            var signatureAgain = LibMpvBackend.Signature(app.Mpv, app.Playback, again, []);
            Assert.True(InlineSwitch.SameSignature(signatureFirst, signatureSecond), "改字幕语言不应触发关窗重开");
            Assert.True(InlineSwitch.SameSignature(signatureSecond, signatureAgain), "改回字幕语言同样不触发关窗重开");
        });

        Test("字幕选项：起播日志写明显式轨道、关闭与 mpv 兜底的目标及策略", () =>
        {
            var sink = new RecordingLogSink();
            Log.UseSink(sink);
            try
            {
                var app = App(new PlaybackSettings { SubtitleLanguages = ["简体中文", "中文"] });
                Plan(app, Source(Subtitle(1, "chi", "字幕组A"), Subtitle(2, "chi", "字幕组B")));
                var fallback = sink.Entries.Last(entry => entry.Message.StartsWith("自动选轨", StringComparison.Ordinal)).Message;
                Assert.Contains("mpv 兜底", fallback);
                Assert.Contains("目标 简体中文", fallback);
                Assert.Contains("subs-with-matching-audio=yes", fallback);
                Assert.Contains("subs-fallback=default", fallback);
                Assert.Contains("subs-fallback-forced=yes", fallback);
                Assert.DoesNotContain("由 mpv 决定", fallback[fallback.IndexOf("字幕 ", StringComparison.Ordinal)..]);

                app.Playback.SubtitleLanguages = ["英语"];
                var english = Subtitle(3, "eng");
                english.DisplayLanguage = "English";
                Plan(app, Source(english));
                var explicitLog = sink.Entries.Last(entry => entry.Message.StartsWith("自动选轨", StringComparison.Ordinal)).Message;
                Assert.Contains(english.ToDisplayLabel(), explicitLog);
                Assert.DoesNotContain("mpv 兜底", explicitLog);

                app.Playback.SubtitleLanguages = ["简体中文"];
                app.Playback.SubtitleFallbackToDefault = false;
                Plan(app, Source(Subtitle(4, "kor")));
                var closed = sink.Entries.Last(entry => entry.Message.StartsWith("自动选轨", StringComparison.Ordinal)).Message;
                Assert.Contains("字幕 关闭", closed);
            }
            finally
            {
                Log.UseSink(NullLogSink.Instance);
            }
        });
    }

    private sealed class RecordingLogSink : ILogSink
    {
        public List<LogEntry> Entries { get; } = [];
        public void Write(in LogEntry entry) => Entries.Add(entry);
    }

    private static AppSettings App(PlaybackSettings playback)
    {
        var settings = new AppSettings();
        settings.Shaders.Enabled = false;
        settings.Playback.SubtitleLanguages = [.. playback.SubtitleLanguages];
        settings.Playback.SubtitleMode = playback.SubtitleMode;
        settings.Playback.SubtitleFallbackToDefault = playback.SubtitleFallbackToDefault;
        settings.Playback.SubtitleTitleRules = [.. playback.SubtitleTitleRules];
        settings.Playback.AudioLanguages = [.. playback.AudioLanguages];
        settings.Playback.ReportProgressToServer = false;
        settings.Playback.StopReportEnabled = false;
        settings.Playback.SubtitleAssOverride = "";
        return settings;
    }

    private static PlaybackPlanner Planner(AppSettings settings) => new(settings, new ShaderGroupResolver(settings.Shaders));

    private static PlaybackRequest Plan(AppSettings settings, MediaSource source,
        int? explicitSubtitle = null, bool subtitlesDisabled = false, int? audio = null) =>
        Planner(settings).Plan(Ticket(source) with
        {
            SubtitleStreamIndex = explicitSubtitle,
            SubtitlesDisabled = subtitlesDisabled,
            AudioStreamIndex = audio
        }, Connection());

    private static PlaybackRequest PlanLocal(AppSettings settings) => Planner(settings).PlanLocal(new LocalPlaybackTicket
    {
        Path = Path.Combine(Path.GetTempPath(), "momoka-subtitle-fixture.mkv"),
        Title = "本地字幕夹具",
        Item = new EmbyItem { Id = "local", Name = "本地字幕夹具", Type = EmbyItemType.Movie }
    });

    private static PlaybackTicket Ticket(MediaSource source) => new()
    {
        Item = new EmbyItem { Id = "fixture", Name = "fixture", Type = EmbyItemType.Movie },
        Source = source
    };

    private static MediaSource Source(params MediaStream[] streams) => new()
    {
        Id = "source",
        Container = "mkv",
        MediaStreams = [.. streams]
    };

    private static MediaStream Audio(int index, string language) => new()
    {
        Index = index,
        Type = "Audio",
        Language = language,
        Codec = "aac"
    };

    private static MediaStream Subtitle(int index, string language = "chi", string? title = null, bool forced = false) => new()
    {
        Index = index,
        Type = "Subtitle",
        Language = language,
        Codec = "ass",
        Title = title,
        IsForced = forced
    };

    private static EmbyConnection Connection() => new(new Uri("https://fixture.invalid/emby/"),
        "placeholder-only", "fixture", "fixture", "fixture", new DeviceIdentity("fixture", "fixture", "fixture", "0"));

    private static IReadOnlyList<string> Arguments(PlaybackRequest request) =>
        [.. MpvArgumentBuilder.Build(request, @"\\.\pipe\momoka-fixture")];

    private static string Line(IReadOnlyList<string> arguments) => string.Join(' ', arguments);

    private static string? Option(PlaybackRequest request, string name) =>
        request.PlayerOptions.LastOrDefault(pair => pair.Key == name).Value;

    private static void AssertOption(PlaybackRequest request, string name, string expected) =>
        Assert.Equal(expected, Option(request, name), name);
}
