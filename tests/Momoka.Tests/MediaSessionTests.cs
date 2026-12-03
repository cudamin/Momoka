using Momoka.Emby;
using Momoka.Music;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// The system media session is decided here, not in the WinRT wrapper: what title/artist/album
/// belongs in the flyout, which buttons are honest at this moment, and where the seek bar may point.
/// </summary>
internal static class MediaSessionTests
{
    public static void Register()
    {
        Test("SMTC 音乐：标题、艺术家、专辑与随机循环进入快照", () =>
        {
            var item = Song("夜曲", "周杰伦", "十一月的萧邦");
            var snapshot = MediaSessionSnapshot.Create(item,
                new PlayerStatus { Position = 42, Duration = 180, Loaded = true },
                audioOnly: true, isPlaying: true, canNext: true, canPrevious: false,
                shuffle: true, repeat: MusicRepeat.All);

            Assert.Equal(MediaSessionKind.Music, snapshot.Kind);
            Assert.Equal("夜曲", snapshot.Title);
            Assert.Equal("周杰伦", snapshot.Artist);
            Assert.Equal("十一月的萧邦", snapshot.Album);
            Assert.Equal(MediaSessionState.Playing, snapshot.State);
            Assert.Equal(42d, snapshot.Position);
            Assert.Equal(180d, snapshot.Duration);
            Assert.True(snapshot.HasTimeline);
            Assert.Equal(42d, snapshot.ClampedPosition);
            Assert.True(snapshot.CanPlay);
            Assert.True(snapshot.CanPause);
            Assert.True(snapshot.CanStop);
            Assert.True(snapshot.CanSeek);
            Assert.True(snapshot.CanNext);
            Assert.False(snapshot.CanPrevious);
            Assert.True(snapshot.Shuffle);
            Assert.Equal(MusicRepeat.All, snapshot.Repeat);
        });

        Test("SMTC 音乐：没有曲目艺术家时退到专辑艺术家", () =>
        {
            var item = Song("夜曲", "", "十一月的萧邦");
            item.Artists.Clear();
            item.AlbumArtists = [new EmbyNamedId { Name = "周杰伦" }, new EmbyNamedId { Name = "方文山" }];
            var snapshot = MediaSessionSnapshot.Create(item, new PlayerStatus { Loaded = true }, true, true);
            Assert.Equal("周杰伦 / 方文山", snapshot.Artist);
        });

        Test("SMTC 视频：单集标题带剧名与集号，随机循环不进入视频", () =>
        {
            var item = new EmbyItem
            {
                Id = "episode",
                Name = "第一集",
                Type = EmbyItemType.Episode,
                SeriesName = "剧名",
                ParentIndexNumber = 1,
                IndexNumber = 1
            };
            var snapshot = MediaSessionSnapshot.Create(item,
                new PlayerStatus { Position = 10, Duration = 1400, Loaded = true },
                audioOnly: false, isPlaying: true, canNext: true, canPrevious: true,
                shuffle: true, repeat: MusicRepeat.One);

            Assert.Equal(MediaSessionKind.Video, snapshot.Kind);
            Assert.Equal("剧名 S01E01 第一集", snapshot.Title);
            Assert.Equal("", snapshot.Artist);
            Assert.Equal("", snapshot.Album);
            Assert.Equal(MediaSessionState.Playing, snapshot.State);
            Assert.True(snapshot.CanNext);
            Assert.True(snapshot.CanPrevious);
            Assert.False(snapshot.Shuffle);
            Assert.Equal(MusicRepeat.None, snapshot.Repeat);
        });

        Test("SMTC 暂停：时间线保留，播放与暂停都可用", () =>
        {
            var snapshot = MediaSessionSnapshot.Create(Song("夜曲", "周杰伦", "十一月的萧邦"),
                new PlayerStatus { Position = 42, Duration = 180, Paused = true, Loaded = true },
                audioOnly: true, isPlaying: true);
            Assert.Equal(MediaSessionState.Paused, snapshot.State);
            Assert.True(snapshot.CanPlay);
            Assert.True(snapshot.CanPause);
            Assert.True(snapshot.HasTimeline);
        });

        Test("SMTC 未知时间线不造 0 秒进度，超出时长的位置夹到末端", () =>
        {
            var unknown = MediaSessionSnapshot.Create(Song("夜曲", "周杰伦", "十一月的萧邦"),
                new PlayerStatus { Position = -1, Duration = 0 }, true, true);
            Assert.False(unknown.HasTimeline);
            Assert.Equal(0d, unknown.ClampedPosition);
            Assert.False(unknown.CanSeek);

            var past = MediaSessionSnapshot.Create(Song("夜曲", "周杰伦", "十一月的萧邦"),
                new PlayerStatus { Position = 240, Duration = 180 }, true, true);
            Assert.Equal(180d, past.ClampedPosition);
        });

        Test("SMTC 停止与空条目都收起会话", () =>
        {
            var stopped = MediaSessionSnapshot.Create(Song("夜曲", "周杰伦", "十一月的萧邦"),
                new PlayerStatus { Position = 42, Duration = 180 }, true, isPlaying: false, canNext: true);
            Assert.Equal(MediaSessionState.Stopped, stopped.State);
            Assert.False(stopped.CanPlay);
            Assert.False(stopped.CanNext);

            Assert.Equal(MediaSessionState.Closed, MediaSessionSnapshot.Create(null, new PlayerStatus(), true, true).State);
        });

        Test("SMTC 同一表面不因每一格进度重写系统卡片", () =>
        {
            var first = MediaSessionSnapshot.Create(Song("夜曲", "周杰伦", "十一月的萧邦"),
                new PlayerStatus { Position = 10, Duration = 180 }, true, true, canNext: true);
            var second = first with { Position = 11 };
            var changed = second with { CanNext = false };
            Assert.True(first.HasSameSurface(second));
            Assert.False(first.HasSameSurface(changed));
        });

        Test("音乐队列：顺序播放只在两端之外给出上一首/下一首", () =>
        {
            var queue = Queue(3, 0, MusicRepeat.None);
            Assert.True(queue.HasNext);
            Assert.False(queue.HasPrevious);

            queue.Select(2);
            Assert.False(queue.HasNext);
            Assert.True(queue.HasPrevious);

            queue = Queue(1, 0, MusicRepeat.None);
            Assert.False(queue.HasNext);
            Assert.False(queue.HasPrevious);
        });

        Test("音乐队列：列表循环在两端回绕，单曲循环不冒充可切歌", () =>
        {
            var all = Queue(3, 2, MusicRepeat.All);
            Assert.True(all.HasNext);
            Assert.True(all.HasPrevious);

            var one = Queue(3, 2, MusicRepeat.One);
            Assert.False(one.HasNext);
            Assert.True(one.HasPrevious);
        });

        Test("音乐队列：随机播放可换一首，返回过的那一首算上一首", () =>
        {
            var queue = Queue(2, 0, MusicRepeat.None);
            queue.Shuffle = true;
            Assert.True(queue.HasNext);
            Assert.False(queue.HasPrevious);

            queue.Select(1);
            Assert.True(queue.HasPrevious);
            Assert.Equal(0, queue.Previous());
        });
    }

    private static EmbyItem Song(string name, string artist, string album) => new()
    {
        Id = name,
        Name = name,
        Type = EmbyItemType.Audio,
        Artists = string.IsNullOrWhiteSpace(artist) ? [] : [artist],
        Album = album,
        AlbumArtists = string.IsNullOrWhiteSpace(artist)
            ? []
            : [new EmbyNamedId { Name = artist }]
    };

    private static MusicQueue Queue(int count, int index, MusicRepeat repeat)
    {
        var queue = new MusicQueue { Repeat = repeat };
        queue.Replace(Enumerable.Range(0, count)
            .Select(number => new EmbyItem { Id = $"song-{number}", Name = $"歌{number}", Type = EmbyItemType.Audio }), index);
        return queue;
    }
}
