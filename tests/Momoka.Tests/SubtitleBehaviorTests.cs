using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class SubtitleBehaviorTests
{
    public static void Register()
    {
        Test("字幕颜色：所有字节精确下发，不经过三位小数舍入", () =>
        {
            for (var channel = 0; channel <= 255; channel++)
            {
                var rgb = $"#{channel:X2}{(255 - channel):X2}56";
                Assert.Equal("#FF" + rgb[1..], MpvOutputOptions.ToMpvColor(rgb, 100));
            }
            Assert.Equal("#00123456", MpvOutputOptions.ToMpvColor("#123456", -1));
            Assert.Equal("#66AC5D5D", MpvOutputOptions.ToMpvColor("#AC5D5D", 40));
            Assert.Equal("#FFFE0102", MpvOutputOptions.ToMpvColor("#FE0102", 101));
            Assert.Null(MpvOutputOptions.ToMpvColor("", 100));
        });

        Test("字幕预览：百分比缩放同步放大字号、描边与阴影", () =>
        {
            foreach (var percent in new[] { 50, 100, 200, 300 })
            {
                var settings = new PlaybackSettings { SubtitleScalePercent = percent };
                var plan = SubtitlePreviewPlan.Plan(settings, 1.3, "两行\n字幕");
                Assert.Equal(65.0 * percent / 100, plan.FontSize);
                Assert.True(Math.Abs(plan.Layers[0].X - 0.65 * percent / 100) < 0.001);
            }
        });

        Test("字幕底板：未指定颜色仍应用透明度，预览与 mpv 参数一致", () =>
        {
            foreach (var opacity in new[] { 0, 40, 100 })
            {
                var settings = new PlaybackSettings
                {
                    SubtitleBackColor = "",
                    SubtitleBackOpacity = opacity,
                    SubtitleBackStyle = "background-box"
                };
                var plan = SubtitlePreviewPlan.Plan(settings, 1, "两行\n字幕");
                Assert.Equal(opacity / 100.0, plan.PlateOpacity);
                Assert.Equal("#000000", plan.PlateColor);
                var options = MpvOutputOptions.SubtitleAppearance(settings).ToDictionary(pair => pair.Key, pair => pair.Value);
                Assert.Equal($"#{(int)Math.Round(opacity * 255.0 / 100):X2}000000", options["sub-back-color"]);
            }
        });

        Test("字幕外语模式：兜底项不是听得懂的语言", () =>
        {
            var source = Source(Audio(1, "jpn"), Subtitle(2, "chi"));
            var settings = new PlaybackSettings
            {
                SubtitleMode = SubtitleMode.ForeignAudioOnly,
                SubtitleLanguages = ["中文", TrackLanguagePriority.Any]
            };
            Assert.Equal(2, TrackSelection.Resolve(settings, source).Subtitle.Stream?.Index);
            source.MediaStreams[0].Language = "chi";
            Assert.True(TrackSelection.Resolve(settings, source).Subtitle.Disabled);
        });

        Test("自动字幕：按最终手选音轨判断外语，两个方向都正确", () =>
        {
            var source = Source(Audio(1, "chi"), Audio(2, "jpn"), Subtitle(3, "chi"));
            source.DefaultAudioStreamIndex = 1;
            var settings = new AppSettings();
            settings.Playback.SubtitleMode = SubtitleMode.ForeignAudioOnly;
            settings.Playback.SubtitleLanguages = ["中文"];
            settings.Shaders.Enabled = false;
            var planner = new PlaybackPlanner(settings, new ShaderGroupResolver(settings.Shaders));
            var ticket = new PlaybackTicket
            {
                Item = new EmbyItem { Id = "fixture", Name = "字幕夹具" },
                Source = source,
                AudioStreamIndex = 2
            };
            var connection = new EmbyConnection(new Uri("http://192.0.2.1/emby/"), "placeholder", "u", "u", "fixture",
                DeviceIdentity.Create("fixture", "0.0.0"));
            var foreign = planner.Plan(ticket, connection);
            Assert.Equal(2, foreign.AudioStreamIndex);
            Assert.Equal(3, foreign.SubtitleStreamIndex);
            Assert.False(foreign.SubtitlesDisabled);

            source.DefaultAudioStreamIndex = 2;
            var native = planner.Plan(ticket with { AudioStreamIndex = 1 }, connection);
            Assert.True(native.SubtitlesDisabled);
            var explicitSubtitle = planner.Plan(ticket with { AudioStreamIndex = 1, SubtitleStreamIndex = 3 }, connection);
            Assert.Equal(3, explicitSubtitle.SubtitleStreamIndex);
            Assert.False(explicitSubtitle.SubtitlesDisabled);
            Assert.True(planner.Plan(ticket with { SubtitlesDisabled = true }, connection).SubtitlesDisabled);
        });

        Test("字幕下拉：自动项随显式音轨变化，手动字幕仍可选", () =>
        {
            var source = Source(Audio(1, "chi"), Audio(2, "jpn"), Subtitle(3, "chi"));
            source.DefaultAudioStreamIndex = 1;
            var settings = new PlaybackSettings { SubtitleMode = SubtitleMode.ForeignAudioOnly, SubtitleLanguages = ["中文"] };
            Assert.Contains("不显示", ItemDetail.SubtitleRows(settings, source)[0].Text);
            Assert.DoesNotContain("不显示", ItemDetail.SubtitleRows(settings, source, source.MediaStreams[1])[0].Text);
            Assert.Equal(3, ItemDetail.SubtitleRows(settings, source)[2].Stream?.Index);
        });

        // 2026-11-16 用户令「该回去原来怎么显示的就怎么显示，去掉前面的自动」：商店那一行收起时
        // 仍是原来的完整轨道名，只是不带「自动 · 」前缀；展开列表里那一截还在。
        Test("商店收起态：完整轨道名去掉自动前缀，其余照旧", () =>
        {
            var source = Source(Audio(1, "jpn"), Subtitle(2, "chi"));
            source.MediaStreams[0].DisplayLanguage = "Japanese";
            source.MediaStreams[0].DisplayTitle = "Japanese AAC stereo (默认)";
            source.MediaStreams[1].DisplayLanguage = "Chinese Simplified";
            source.MediaStreams[1].DisplayTitle = "Chinese Simplified (默认 SUBRIP)";
            var settings = new PlaybackSettings();

            var audio = ItemDetail.AudioRows(settings, source)[0];
            Assert.Equal("自动 · Japanese AAC stereo (默认)", audio.Text);
            Assert.Equal("Japanese AAC stereo (默认)", audio.ShortText);

            var subtitle = ItemDetail.SubtitleRows(settings, source)[0];
            Assert.Equal("自动 · Chinese Simplified (默认 SUBRIP)", subtitle.Text);
            Assert.Equal("Chinese Simplified (默认 SUBRIP)", subtitle.ShortText);

            // 显式轨道和不使用字幕本来就没有前缀，收起态与列表同一份字。
            Assert.Equal("Japanese AAC stereo (默认)", ItemDetail.AudioRows(settings, source)[1].ShortText);
            Assert.Equal("Chinese Simplified (默认 SUBRIP)", ItemDetail.SubtitleRows(settings, source)[2].ShortText);
            Assert.Equal("不使用字幕", ItemDetail.SubtitleRows(settings, source)[1].ShortText);
        });

        // 2026-11-19 用户报「音频和字幕，选择栏展开后显示不全，缺少Title」，附的是 Emby 自己的下拉：
        // 第一行「Chinese (ASS)」、第二行「chs[Sakurato]」。Momoka 从前只画第一行（DisplayTitle 非空就照抄），
        // 几条简繁字幕在展开列表里长得一模一样，分不出哪条是哪条。
        Test("轨道行：展开列表的第二行带上被 DisplayTitle 挡掉的标题", () =>
        {
            var simplified = Subtitle(1, "chi");
            (simplified.DisplayTitle, simplified.Title) = ("Chinese (ASS)", "chs[Sakurato]");
            var traditional = Subtitle(2, "chi");
            (traditional.DisplayTitle, traditional.Title) = ("Chinese (ASS)", "cht[Sakurato]");
            var audio = Audio(3, "jpn");
            (audio.DisplayTitle, audio.Title) = ("Japanese AAC stereo (默认)", "国语");
            var source = Source(audio, simplified, traditional);
            var settings = new PlaybackSettings();

            var subtitles = ItemDetail.SubtitleRows(settings, source);
            Assert.Equal("Chinese (ASS)", subtitles[2].Text);
            Assert.Equal("chs[Sakurato]", subtitles[2].Title);
            Assert.Equal("cht[Sakurato]", subtitles[3].Title);
            // 自动与不使用字幕没有轨道，第二行留空（那一行在列表里仍是单行）。
            Assert.Equal("", subtitles[0].Title);
            Assert.Equal("", subtitles[1].Title);

            Assert.Equal("国语", ItemDetail.AudioRows(settings, source)[1].Title);
        });

        // 第一行已经写着标题时不写第二遍：自己拼的轨道名里那截标题是翻译过的（Traditional → 繁体）。
        Test("轨道行：第一行已带标题时第二行留空", () =>
        {
            var traditional = Subtitle(1, "chi");
            traditional.Title = "Traditional";
            var plain = Subtitle(2, "eng");
            var source = Source(traditional, plain);
            var rows = ItemDetail.SubtitleRows(new PlaybackSettings(), source);

            Assert.Equal("中文 · 繁体 · SRT", rows[2].Text);
            Assert.Equal("", rows[2].Title);
            Assert.Equal("", rows[3].Title);
        });

        Test("字幕可用性：自动跳过外挂图形轨，详情下拉隐藏不可加载候选", () =>
        {
            var external = Subtitle(1, "chi");
            external.Codec = "pgs";
            external.IsExternal = true;
            var english = Subtitle(2, "eng");
            english.IsDefault = true;
            var source = Source(external, english);
            var settings = new PlaybackSettings { SubtitleLanguages = ["中文", TrackLanguagePriority.Any] };
            Assert.Equal(2, TrackSelection.Resolve(settings, source).Subtitle.Stream?.Index);
            Assert.False(ItemDetail.SubtitleRows(settings, source).Any(row => row.Stream?.Index == 1));
            Assert.Equal(3, ItemDetail.SubtitleRows(settings, source).Count);
            Assert.True(ItemDetail.SubtitleRows(settings, source).Single(row => row.Stream?.Index == 2).IsAvailable);
            Assert.True(TrackSelection.Resolve(settings, Source(external)).Subtitle.Disabled);
            external.IsExternal = false;
            Assert.Equal(1, TrackSelection.Resolve(settings, Source(external)).Subtitle.Stream?.Index,
                "内封图形字幕不受外挂接口限制");
        });

        Test("字幕回退：只使用明确默认轨，不再被标题候选替换", () =>
        {
            var source = Source(Subtitle(1, "eng"), Subtitle(2, "kor"));
            source.DefaultSubtitleStreamIndex = 1;
            source.MediaStreams[1].Title = "preferred";
            var settings = new PlaybackSettings
            {
                SubtitleLanguages = ["中文"],
                SubtitleTitleRules = [new("preferred", TitlePreference.Prefer)]
            };
            Assert.Equal(1, TrackSelection.Resolve(settings, source).Subtitle.Stream?.Index);
            settings.SubtitleFallbackToDefault = false;
            Assert.True(TrackSelection.Resolve(settings, source).Subtitle.Disabled);
            settings.SubtitleLanguages = [];
            Assert.Equal(1, TrackSelection.Resolve(settings, source).Subtitle.Stream?.Index,
                "未指定语言始终跟随默认，回退开关只管理有语言偏好的情况");
            source.DefaultSubtitleStreamIndex = null;
            Assert.True(TrackSelection.Resolve(settings, source).Subtitle.Disabled);
            settings.SubtitleLanguages = [TrackLanguagePriority.Any];
            Assert.Equal(2, TrackSelection.Resolve(settings, source).Subtitle.Stream?.Index,
                "任意轨兜底明确通过其他语言表达，标题规则在这里有效");
        });

        Test("字幕回退：默认轨仍须可播放并服从强制字幕模式", () =>
        {
            var source = Source(Subtitle(1, "eng"), Subtitle(2, "kor"));
            source.MediaStreams[0].IsDefault = true;
            source.MediaStreams[1].IsForced = true;
            var settings = new PlaybackSettings { SubtitleLanguages = ["中文"], SubtitleMode = SubtitleMode.ForcedOnly };
            Assert.True(TrackSelection.Resolve(settings, source).Subtitle.Disabled);
            source.MediaStreams[1].IsDefault = true;
            Assert.Equal(2, TrackSelection.Resolve(settings, source).Subtitle.Stream?.Index);
        });

        // 2026-10-22 用户报：简日双语与繁日双语两条字幕，Emby 都只报 Chinese（没有标题），默认播的是排在前面
        // 那条繁体。客户端手里两条都只标 chi、都没有标题，没有任何证据可依；容器里的 zh-Hans／zh-Hant 和
        // default 标记只有 mpv 看得见 —— 于是不按库序猜，把这条决定交回 mpv（不传 sid，只给 slang）。
        Test("字幕选择：两条中文轨都只有 chi、没有标题时不按库序猜，交给 mpv", () =>
        {
            var traditional = Subtitle(1, "chi");
            traditional.DisplayTitle = "Chinese (ASS)";
            var simplified = Subtitle(2, "chi");
            simplified.DisplayTitle = "Chinese (ASS)";
            var source = Source(traditional, simplified);
            source.DefaultSubtitleStreamIndex = null;
            var settings = new PlaybackSettings { SubtitleLanguages = ["简体中文", "中文"] };

            var choice = TrackSelection.Resolve(settings, source).Subtitle;
            Assert.Null(choice.Stream);
            Assert.False(choice.Disabled, "交给 mpv 不是「明确不要字幕」");

            // 强制字幕模式仍须落在一条 forced 轨上，那里不交给 mpv。
            simplified.IsForced = true;
            settings.SubtitleMode = SubtitleMode.ForcedOnly;
            Assert.Equal(2, TrackSelection.Resolve(settings, source).Subtitle.Stream?.Index);
        });

        Test("字幕选择：通用中文码配合简繁标题能区分轨道", () =>
        {
            var traditional = Subtitle(1, "chi");
            traditional.Title = "Traditional Chinese";
            var simplified = Subtitle(2, "chi");
            simplified.DisplayTitle = "Chinese Simplified";
            var source = Source(traditional, simplified);
            var settings = new PlaybackSettings { SubtitleLanguages = ["简体中文", "中文"] };

            Assert.Equal(2, TrackSelection.Resolve(settings, source).Subtitle.Stream?.Index);

            settings.SubtitleLanguages = ["繁体中文", "中文"];
            Assert.Equal(1, TrackSelection.Resolve(settings, source).Subtitle.Stream?.Index);
        });

        Test("字幕选择：标题分得开简繁时由客户端定，不看库序", () =>
        {
            var traditional = Subtitle(1, "chi");
            traditional.Title = "繁体中文 · 繁日双语";
            var simplified = Subtitle(2, "chi");
            simplified.Title = "简体中文 · 简日双语";
            var source = Source(traditional, simplified);
            var settings = new PlaybackSettings { SubtitleLanguages = ["简体中文", "中文"] };

            Assert.Equal(2, TrackSelection.Resolve(settings, source).Subtitle.Stream?.Index);
        });

        Test("字幕选择：语言字段缺失时用明确的简繁标题识别中文轨", () =>
        {
            var traditional = Subtitle(1, "");
            traditional.Title = "Traditional Chinese";
            var simplified = Subtitle(2, "");
            simplified.Title = "Chinese Simplified";
            var source = Source(traditional, simplified);
            var settings = new PlaybackSettings { SubtitleLanguages = ["简体中文", "中文"] };

            // 服务器缺失 Language / DisplayLanguage，但标题明确区分简繁；客户端应保留简体优先级。
            Assert.Equal(2, TrackSelection.Resolve(settings, source).Subtitle.Stream?.Index);

            // 标题不能推翻已知的非中文语言标记。
            traditional.Language = "eng";
            traditional.Title = "Chinese Simplified";
            Assert.Equal(2, TrackSelection.Resolve(settings, Source(traditional, simplified)).Subtitle.Stream?.Index);

            traditional.Language = "";
            traditional.DisplayLanguage = "eng";
            Assert.Equal(2, TrackSelection.Resolve(settings, Source(traditional, simplified)).Subtitle.Stream?.Index,
                "DisplayLanguage 的外语标记也必须优先于标题");

            traditional.Language = "chi";
            traditional.DisplayLanguage = "eng";
            Assert.Equal(2, TrackSelection.Resolve(settings, Source(traditional, simplified)).Subtitle.Stream?.Index,
                "通用中文码不能盖过另一个已知外语字段");
        });

        Test("字幕选择：Title 与 DisplayTitle 的简繁提示冲突时不猜版本", () =>
        {
            var conflicting = Subtitle(1, "chi");
            conflicting.Title = "Traditional Chinese";
            conflicting.DisplayTitle = "Chinese Simplified";
            var source = Source(conflicting);
            var settings = new PlaybackSettings { SubtitleLanguages = ["简体中文", "中文"] };

            var choice = TrackSelection.Resolve(settings, source).Subtitle;
            Assert.Null(choice.Stream, "矛盾标题不能被当作简体轨直接选中");
            Assert.False(choice.Disabled);

            (conflicting.Title, conflicting.DisplayTitle) = (conflicting.DisplayTitle, conflicting.Title);
            choice = TrackSelection.Resolve(settings, source).Subtitle;
            Assert.Null(choice.Stream, "反向矛盾同样交给 mpv");
            Assert.False(choice.Disabled);
        });

        // 2026-10-22 用户报的那一条原样复现：两条都写着双语，用户的「双语 → 候补」只压住了简体的「简日双语」，
        // 繁体的「繁日雙語」用「雙語」躲过这条规则，反而排到前面。点了简体中文，标题写着繁体的那条必须先让位。
        Test("字幕选择：点了简体中文时，繁体标题那条不让「双语」规则把它顶上去", () =>
        {
            var traditional = Subtitle(1, "chi");
            traditional.Title = "繁日雙語";
            var simplified = Subtitle(2, "chi");
            simplified.Title = "简日双语";
            var source = Source(traditional, simplified);
            var settings = new PlaybackSettings
            {
                SubtitleLanguages = ["简体中文", "中文"],
                SubtitleTitleRules = [new("双语", TitlePreference.Exclude), new("特效", TitlePreference.Prefer)]
            };

            Assert.Equal(2, TrackSelection.Resolve(settings, source).Subtitle.Stream?.Index,
                "「双语」匹配不到「雙語」，繁体不能因此躲过简繁这一关");

            // 排除是软的：整个文件只有繁体那条时照旧给它。
            var onlyTraditional = Source(traditional);
            Assert.Equal(1, TrackSelection.Resolve(settings, onlyTraditional).Subtitle.Stream?.Index);
        });

        // Emby 有时把两条都写成同一个具体码（例如都写 zh-Hans），客户端据此分不开 —— 这时同样交给 mpv，
        // 容器里的 zh-Hant 只有它看得见。
        Test("字幕选择：Emby 把两条都写成 zh-Hans 时，分不开就交给 mpv", () =>
        {
            var source = Source(Subtitle(1, "zh-Hans"), Subtitle(2, "zh-Hans"));
            var settings = new PlaybackSettings { SubtitleLanguages = ["简体中文", "中文"] };

            var choice = TrackSelection.Resolve(settings, source).Subtitle;
            Assert.Null(choice.Stream);
            Assert.False(choice.Disabled, "交给 mpv 不是「明确不要字幕」");
        });

        Test("字幕元数据未知：外语模式仍关闭已知母语的字幕，未知音轨仍交给内核", () =>
        {
            var settings = new PlaybackSettings { SubtitleMode = SubtitleMode.ForeignAudioOnly, SubtitleLanguages = ["中文"] };
            Assert.True(TrackSelection.Resolve(settings, Source(Audio(1, "chi"))).Subtitle.Disabled);
            Assert.False(TrackSelection.Resolve(settings, Source(Audio(1, "jpn"))).Subtitle.Disabled);
            Assert.False(TrackSelection.Resolve(settings, Source()).Subtitle.Disabled);
        });

        Test("同窗换片：完整字幕外观按新票重发，不继承尚未恢复的旧值", () =>
        {
            var appearance = MpvOutputOptions.SubtitleAppearance(new PlaybackSettings
            {
                SubtitleAssOverride = "force",
                SubtitleColor = "#FFFFFF",
                SubtitleBorderColor = "#123456"
            });
            var defaults = MpvOutputOptions.SubtitleStyleOptions.ToDictionary(name => name, _ => "default");
            var request = new PlaybackRequest { MediaUrl = new Uri("http://192.0.2.1/fixture"), Title = "fixture", PlayerOptions = appearance };
            var options = InlineSwitch.FilmScoped(defaults, request).ToDictionary(option => option.Key, option => option.Value);
            foreach (var name in MpvOutputOptions.SubtitleStyleOptions)
            {
                Assert.True(options.ContainsKey(name), name);
                Assert.Equal(appearance.LastOrDefault(option => option.Key == name).Value ?? "default", options[name], name);
            }
        });

        Test("同窗换片：主次字幕可见性、次字幕选择和临时参数全部复位", () =>
        {
            var defaults = new Dictionary<string, string>
            {
                ["sub-visibility"] = "yes",
                ["secondary-sid"] = "no",
                ["secondary-sub-visibility"] = "yes",
                ["secondary-sub-delay"] = "0",
                ["secondary-sub-pos"] = "0",
                ["secondary-sub-ass-override"] = "strip"
            };
            var request = new PlaybackRequest { MediaUrl = new Uri("http://192.0.2.1/fixture"), Title = "fixture" };
            var options = InlineSwitch.FilmScoped(defaults, request).ToDictionary(option => option.Key, option => option.Value);
            foreach (var (name, expected) in defaults)
            {
                Assert.True(InlineSwitch.PerFilmNames.Contains(name));
                Assert.Equal(expected, options[name]);
            }
        });
    }

    private static MediaSource Source(params MediaStream[] streams) =>
        new() { Id = "fixture", Container = "mkv", MediaStreams = [.. streams] };

    private static MediaStream Audio(int index, string language) =>
        new() { Index = index, Type = "Audio", Language = language, Codec = "aac" };

    private static MediaStream Subtitle(int index, string language) =>
        new() { Index = index, Type = "Subtitle", Language = language, Codec = "srt" };
}
