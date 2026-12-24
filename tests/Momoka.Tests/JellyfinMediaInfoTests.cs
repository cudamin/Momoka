using System.Text.Json;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 「媒体信息」弹窗内容模型：对齐 jellyfin-web v10.10.7 / v12.4 <c>itemMediaInfo.js</c> 的字段顺序、
/// 流排序、两位版本差异（大小文案、帧率来源）与管理员路径门控；复制文本不含 URL/令牌。
/// </summary>
internal static class JellyfinMediaInfoTests
{
    public static void Register()
    {
        Test("Jellyfin 媒体信息：流排序按外挂/强制/默认/序号且跳过 Data", () =>
        {
            var streams = new[]
            {
                new MediaStream { Type = "Audio", Index = 3, IsDefault = true, IsExternal = false },
                new MediaStream { Type = "Data", Index = 0 },
                new MediaStream { Type = "Subtitle", Index = 2, IsForced = true },
                new MediaStream { Type = "Audio", Index = 1, IsDefault = true },
                new MediaStream { Type = "Audio", Index = 0, IsExternal = true, IsDefault = true },
                new MediaStream { Type = "EmbeddedImage", Index = 4 },
                new MediaStream { Type = "Subtitle", Index = 5, IsForced = true, IsDefault = true }
            };
            var ordered = JellyfinMediaInfo.SortedStreams(streams);
            Assert.Equal("Subtitle:5, Subtitle:2, Audio:1, Audio:3, Data:0, EmbeddedImage:4, Audio:0",
                string.Join(", ", ordered.Select(stream => $"{stream.Type}:{stream.Index}")));

            var item = new EmbyItem
            {
                Id = "movie",
                Name = "排序",
                Type = EmbyItemType.Movie,
                MediaType = "Video",
                MediaSources = [new MediaSource { Id = "v1", MediaStreams = [.. streams] }]
            };
            var report = JellyfinMediaInfo.Build(item, isAdministrator: false, usesJellyfin12Routes: true);
            var built = report.Sources.Single().Streams;
            Assert.Equal("Subtitle, Subtitle, Audio, Audio, EmbeddedImage, Audio",
                string.Join(", ", built.Select(stream => stream.Type)));
            Assert.Equal("字幕", built[0].TypeLabel);
            Assert.Equal("图片", built[4].TypeLabel);
        });

        Test("Jellyfin 媒体信息：视频流按网页端属性顺序输出全部字段", () =>
        {
            var source = new MediaSource
            {
                Name = "BluRay 1080p",
                Container = "mkv",
                Formats = ["mkv", "h264"],
                Path = "/media/movies/Movie.mkv",
                Size = 3L * 1024 * 1024 * 1024,
                Timestamp = "00:01:02",
                MediaStreams =
                [
                    new MediaStream
                    {
                        Index = 0, Type = "Video", DisplayTitle = "1080p H264", Language = "eng",
                        Codec = "h264", CodecTag = "avc1", IsAVC = true, Profile = "High", Level = 41,
                        Width = 1920, Height = 1080, AspectRatio = "16:9",
                        IsAnamorphic = false, IsInterlaced = true,
                        AverageFrameRate = 23.976, RealFrameRate = 24, ReferenceFrameRate = 23.976,
                        BitRate = 8_000_000, RefFrames = 4,
                        VideoRange = "SDR", VideoRangeType = "SDR",
                        VideoDoViTitle = "Dolby Vision Profile 8", DvVersionMajor = 1, DvVersionMinor = 0,
                        DvProfile = 8, DvLevel = 6, RpuPresentFlag = 1, ElPresentFlag = 0, BlPresentFlag = 1,
                        DvBlSignalCompatibilityId = 1,
                        ColorSpace = "bt709", ColorTransfer = "bt709", ColorPrimaries = "bt709",
                        PixelFormat = "yuv420p", Rotation = 0, NalLengthSize = "4"
                    }
                ]
            };
            var item = new EmbyItem { Id = "movie", Name = "影片", Type = EmbyItemType.Movie, MediaSources = [source] };
            var report = JellyfinMediaInfo.Build(item, isAdministrator: true, usesJellyfin12Routes: true);
            var info = report.Sources.Single();
            Assert.Equal("BluRay 1080p", info.Name);
            Assert.Equal("容器=容器: mkv | 格式=格式: mkv,h264 | 路径=路径: /media/movies/Movie.mkv", Initial(info));
            Assert.Equal("大小: 3.0 GB", $"{info.Rows[3].Label}: {info.Rows[3].Value}");
            var labels = string.Join(" | ", info.Streams.Single().Rows.Select(row => row.Label));
            Assert.Equal("标题 | 编解码器 | 编解码器标签 | AVC | 配置 | 级别 | 分辨率 | 宽高比 | 变形 | 隔行扫描 | 帧率 | 码率 | 视频范围 | 视频范围类型 | 杜比视界标题 | DoVi 主版本 | DoVi 次版本 | DoVi 配置 | DoVi 级别 | RPU 标志 | EL 标志 | BL 标志 | BL 信号兼容 ID | 色彩空间 | 色彩传输 | 色彩原色 | 像素格式 | 参考帧 | NAL | 时间戳", labels);
            var rows = info.Streams.Single().Rows.ToDictionary(row => row.Label, row => row.Value);
            Assert.Equal("H264", rows["编解码器"]);
            Assert.Equal("是", rows["AVC"]);
            Assert.Equal("1920x1080", rows["分辨率"]);
            Assert.Equal("否", rows["变形"]);
            Assert.Equal("是", rows["隔行扫描"]);
            Assert.Equal("23.976", rows["帧率"]);
            Assert.Equal("8000 kbps", rows["码率"]);
            Assert.Equal("4", rows["参考帧"]);
            Assert.Equal("00:01:02", rows["时间戳"]);
            Assert.False(rows.ContainsKey("语言"), "视频流不显示语言");
            Assert.False(rows.ContainsKey("默认"), "视频流不显示默认/强制/外部");
            Assert.False(rows.ContainsKey("旋转"), "Rotation=0 按网页端真值判断不显示");
            Assert.Contains("路径: /media/movies/Movie.mkv", info.CopyText);
            Assert.DoesNotContain("http", info.CopyText);
            Assert.DoesNotContain("Token", info.CopyText);
        });

        Test("Jellyfin 媒体信息：非管理员不显示路径，空字段不抛错且单值分辨率不省略", () =>
        {
            var source = new MediaSource
            {
                Container = "mp4",
                Path = "/secret/path.mp4",
                Size = 0,
                MediaStreams =
                [
                    new MediaStream { Type = "Audio", Index = 1, Language = "jpn", Codec = "aac", Channels = 2, ChannelLayout = "stereo",
                        SampleRate = 48000, BitDepth = 16, IsDefault = true, IsForced = false, IsExternal = true },
                    new MediaStream { Type = "Video", Index = 0, Width = 1280, Codec = "mjpeg", AspectRatio = "16:9" }
                ]
            };
            var item = new EmbyItem { Id = "e", Name = "缺字段", MediaSources = [source] };
            var report = JellyfinMediaInfo.Build(item, isAdministrator: false, usesJellyfin12Routes: true);
            var info = report.Sources.Single();
            Assert.Equal("容器=mp4", $"{info.Rows[0].Label}={info.Rows[0].Value}");
            Assert.Equal(1, info.Rows.Count);
            Assert.False(info.CopyText.Contains("/secret/path.mp4", StringComparison.Ordinal));

            var audio = info.Streams.Single(stream => stream.Type == "Audio");
            var audioRows = audio.Rows.ToDictionary(row => row.Label, row => row.Value);
            Assert.Equal("jpn", audioRows["语言"]);
            Assert.Equal("AAC", audioRows["编解码器"]);
            Assert.Equal("2 ch", audioRows["声道"]);
            Assert.Equal("stereo", audioRows["声道布局"]);
            Assert.Equal("48000 Hz", audioRows["采样率"]);
            Assert.Equal("16 bit", audioRows["位深"]);
            Assert.Equal("是", audioRows["默认"]);
            Assert.Equal("否", audioRows["强制"]);
            Assert.Equal("是", audioRows["外部"]);

            var video = info.Streams.Single(stream => stream.Type == "Video");
            var videoRows = video.Rows.ToDictionary(row => row.Label, row => row.Value);
            Assert.Equal("1280x", videoRows["分辨率"]);
            Assert.False(videoRows.ContainsKey("宽高比"), "mjpeg 不显示宽高比");
            Assert.Equal("否", videoRows["隔行扫描"], "IsInterlaced 为 null 时网页端按否显示");
            Assert.False(videoRows.ContainsKey("变形"), "IsAnamorphic 为 null 时省略");

            var minimal = new EmbyItem { Id = "x", Name = "全空", Type = EmbyItemType.Movie, MediaSources = [new MediaSource { Id = "v" }] };
            var empty = JellyfinMediaInfo.Build(minimal, isAdministrator: false, usesJellyfin12Routes: false).Sources.Single();
            Assert.Equal(0, empty.Rows.Count);
            Assert.Equal(0, empty.Streams.Count);
            Assert.Equal("", empty.CopyText);
        });

        Test("Jellyfin 媒体信息：10.10.7 与 12.x 的大小文案和帧率来源按版本分派", () =>
        {
            static EmbyItem Item() => new()
            {
                Id = "movie",
                Name = "版本",
                Type = EmbyItemType.Movie,
                MediaSources =
                [
                    new MediaSource
                    {
                        Name = "v", Size = 1572864000,
                        MediaStreams =
                        [
                            new MediaStream { Type = "Video", Index = 0, AverageFrameRate = 25, RealFrameRate = 30, ReferenceFrameRate = 23.976 }
                        ]
                    }
                ]
            };

            string Size(bool uses12) => JellyfinMediaInfo.Build(Item(), false, uses12).Sources[0].Rows.Single(row => row.Label == "大小").Value;
            Assert.Equal("1500 MB", Size(false));
            Assert.Equal("1.5 GB", Size(true));

            string? Rate(bool uses12) => JellyfinMediaInfo.Build(Item(), true, uses12).Sources[0].Streams[0].Rows
                .SingleOrDefault(row => row.Label == "帧率")?.Value;
            Assert.Equal("23.976", Rate(true));
            Assert.Equal("25", Rate(false), "10.x 用 AverageFrameRate 优先");

            var realOnly = Item();
            var stream = realOnly.MediaSources[0].MediaStreams[0];
            stream.AverageFrameRate = null;
            Assert.Equal("30", JellyfinMediaInfo.Build(realOnly, true, false).Sources[0].Streams[0].Rows
                .Single(row => row.Label == "帧率").Value, "10.x 退回 RealFrameRate");
            stream.RealFrameRate = null;
            Assert.False(JellyfinMediaInfo.Build(realOnly, true, false).Sources[0].Streams[0].Rows.Any(row => row.Label == "帧率"));
            stream.ReferenceFrameRate = null;
            Assert.False(JellyfinMediaInfo.Build(realOnly, true, true).Sources[0].Streams[0].Rows.Any(row => row.Label == "帧率"),
                "12.x 不退回旧帧率字段");
        });

        Test("Jellyfin 媒体信息：多版本顺序保留且复制文本按版本分块", () =>
        {
            var item = new EmbyItem
            {
                Id = "movie",
                Name = "多版本",
                Type = EmbyItemType.Movie,
                MediaSources =
                [
                    new MediaSource { Name = "4K", Container = "mkv", Path = "/a.mkv", MediaStreams = [new MediaStream { Type = "Subtitle", Index = 0 }] },
                    new MediaSource { Name = "1080p", Container = "mp4", Path = "/b.mp4" }
                ]
            };
            var report = JellyfinMediaInfo.Build(item, isAdministrator: true, usesJellyfin12Routes: true);
            Assert.Equal("多版本", report.ItemName);
            Assert.Equal("4K, 1080p", string.Join(", ", report.Sources.Select(source => source.Name)));
            Assert.Equal("4K\n容器: mkv\n路径: /a.mkv\n\n字幕\n默认: 否\n强制: 否\n外部: 否",
                report.Sources[0].CopyText);
            Assert.Equal("1080p\n容器: mp4\n路径: /b.mp4", report.Sources[1].CopyText);
        });

        Test("Jellyfin 媒体信息：反序列化补齐字段后可直接建模且旧响应缺字段为 null", () =>
        {
            const string json = """
                {
                  "Id": "movie", "Name": "JSON", "Type": "Movie", "MediaSources": [
                    { "Id": "v1", "Name": "Main", "Container": "mkv", "Path": "/p.mkv", "Size": 1073741824,
                      "Formats": ["mkv"], "Type": "Default", "Timestamp": "T0",
                      "MediaStreams": [
                        { "Index": 0, "Type": "Video", "Codec": "hevc", "CodecTag": "hvc1", "Level": 40,
                          "IsAVC": false, "Width": 3840, "Height": 2160, "ReferenceFrameRate": 59.94,
                          "IsAnamorphic": true, "IsInterlaced": false, "SampleRate": 90000,
                          "VideoDoViTitle": "Dolby Vision", "DvVersionMajor": 1, "DvVersionMinor": 0,
                          "DvProfile": 8, "DvLevel": 6, "RpuPresentFlag": 1, "ElPresentFlag": 0,
                          "BlPresentFlag": 1, "DvBlSignalCompatibilityId": 1, "ColorSpace": "bt2020nc",
                          "ColorTransfer": "smpte2084", "ColorPrimaries": "bt2020", "PixelFormat": "yuv420p10le",
                          "RefFrames": 5, "Rotation": 90, "NalLengthSize": "4" }
                      ] }
                  ]
                }
                """;
            var item = JsonSerializer.Deserialize<EmbyItem>(json, EmbyHttp.Json)!;
            var report = JellyfinMediaInfo.Build(item, isAdministrator: false, usesJellyfin12Routes: true);
            var info = report.Sources.Single();
            var rows = info.Streams.Single().Rows.ToDictionary(row => row.Label, row => row.Value);
            Assert.Equal("59.94", rows["帧率"]);
            Assert.Equal("90000 Hz", rows["采样率"]);
            Assert.Equal("90", rows["旋转"]);
            Assert.Equal("3840x2160", rows["分辨率"]);
            Assert.Equal("是", rows["变形"]);
            Assert.Equal("否", rows["隔行扫描"]);
            Assert.Equal("1x0", rows["DoVi 主版本"] + "x" + rows["DoVi 次版本"]);
            Assert.Equal("bt2020nc", rows["色彩空间"]);

            var legacy = JsonSerializer.Deserialize<EmbyItem>("""{"Id":"old","Name":"旧","Type":"Movie","MediaSources":[{"Id":"v","MediaStreams":[{"Index":0,"Type":"Video","AverageFrameRate":24,"RealFrameRate":25}]}]}""", EmbyHttp.Json)!;
            var oldRows = JellyfinMediaInfo.Build(legacy, false, false).Sources.Single().Streams.Single().Rows
                .ToDictionary(row => row.Label, row => row.Value);
            Assert.Equal("24", oldRows["帧率"]);
            Assert.False(oldRows.ContainsKey("宽高比"));
        });
    }

    private static string Initial(JellyfinMediaInfoSource info) =>
        string.Join(" | ", info.Rows.Take(3).Select(row => $"{row.Label}={row.Label}: {row.Value}"));
}
