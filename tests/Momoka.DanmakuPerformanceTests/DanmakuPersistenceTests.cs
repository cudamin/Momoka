using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>手动匹配持久化的真实宿主流程：面板加载用的就是 LoadDanmakuAsync，下一次播放先查本机缓存。</summary>
internal static class DanmakuPersistenceTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    internal static void Register()
    {
        Test("Q-017 手动匹配持久化：下次播放直接复用已保存库，不再搜索或自动匹配", () => Run(async (fixture, storePath) =>
        {
            var item = Movie();
            fixture.Settings.Danmaku.AutoMatch = false;
            using (var first = NewModel(fixture, storePath))
            {
                first.SwitchForFixture(item);
                await first.LoadDanmakuAsync(new DandanPlayEpisode(77, "持久化作品", "正片", 7)).WaitAsync(Deadline);
                Assert.True(first.Fetched);
                Assert.True(first.Applied.Count > 0);
            }
            Assert.Equal(1, fixture.Transport.Paths.Count(path => path.Contains("/comment/", StringComparison.Ordinal)));

            fixture.Settings.Danmaku.AutoMatch = true;
            using var second = NewModel(fixture, storePath);
            second.SwitchForFixture(item);
            await second.WaitForDanmakuReadyAsync().WaitAsync(Deadline);
            Assert.True(second.Fetched);
            Assert.Equal(77, second.DandanEpisode!.EpisodeId);
            Assert.True(second.Applied.Count > 0);
            Assert.False(fixture.Transport.Paths.Any(path => path.Contains("/match", StringComparison.Ordinal)
                || path.Contains("/search/", StringComparison.Ordinal)), "已保存匹配复用时不应再发自动匹配或搜索");
        }));

        Test("Q-017 保存的连接身份不符或来源被排除时不复用", () => Run(async (fixture, storePath) =>
        {
            var item = Movie();
            new DanmakuMatchStore(storePath).Save(new(DanmakuMatchKey.For(item), DanmakuSource.DanmuApi,
                "http://old-danmaku.invalid/", new DandanPlayEpisode(88, "持久化作品", "正片"), DateTimeOffset.UtcNow));
            fixture.Settings.Danmaku.AutoMatch = false;
            fixture.Settings.Danmaku.Source = DanmakuSourceMode.DanmuApi;
            fixture.Settings.Danmaku.DanmuApiBaseUrl = "http://new-danmaku.invalid/";
            using var mismatch = NewModel(fixture, storePath);
            mismatch.SwitchForFixture(item);
            await Task.Delay(120).ConfigureAwait(true);
            Assert.False(mismatch.Fetched);
            Assert.Equal(0, fixture.Transport.Requests);
            Assert.NotNull(new DanmakuMatchStore(storePath).Find(DanmakuMatchKey.For(item)));

            fixture.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
            using var excluded = NewModel(fixture, storePath);
            excluded.SwitchForFixture(item);
            await Task.Delay(120).ConfigureAwait(true);
            Assert.False(excluded.Fetched);
            Assert.Equal(0, fixture.Transport.Requests);
        }));

        Test("Q-017 已保存的库失效时清除记录，不拿坏 ID 反复重试", () => Run(async (fixture, storePath) =>
        {
            var item = Movie();
            new DanmakuMatchStore(storePath).Save(new(DanmakuMatchKey.For(item), DanmakuSource.DandanPlay,
                "dandanplay", new DandanPlayEpisode(999, "持久化作品", "失效"), DateTimeOffset.UtcNow));
            fixture.Settings.Danmaku.AutoMatch = false;
            fixture.Transport.FailPathContains = "/comment/999";
            using var model = NewModel(fixture, storePath);
            model.SwitchForFixture(item);
            await model.WaitForDanmakuReadyAsync().WaitAsync(Deadline);
            Assert.False(model.Fetched);
            Assert.Contains("已清除", model.DanmakuStatus);
            Assert.Null(new DanmakuMatchStore(storePath).Find(DanmakuMatchKey.For(item)));
        }));

        Test("手动重选失败后，迟到的旧匹配恢复不能删除上一次成功记录", () => Run(async (fixture, storePath) =>
        {
            var item = Movie();
            using var model = NewModel(fixture, storePath);
            var store = new DanmakuMatchStore(storePath);
            store.Save(new(DanmakuMatchKey.For(item), DanmakuSource.DandanPlay, "dandanplay",
                new(77, "旧匹配", "正片"), DateTimeOffset.UtcNow));
            var release = new TaskCompletionSource();
            model.ClearHook = () => release.Task;
            model.SwitchForFixture(item);
            Assert.Contains("旧匹配", model.DanmakuStatus);
            model.ClearHook = null;
            fixture.Transport.FailPathContains = "/comment/999";
            await model.LoadDanmakuAsync(new(999, "重选", "失效")).WaitAsync(Deadline);
            Assert.False(model.Fetched);
            var message = model.DanmakuStatus;
            release.SetResult();
            await Task.Yield();
            Assert.Equal(77, store.Find(DanmakuMatchKey.For(item))?.Episode.EpisodeId);
            Assert.Equal(message, model.DanmakuStatus);
        }));

        Test("Q-017 手动重选失败不覆盖上一次可用匹配", () => Run(async (fixture, storePath) =>
        {
            var item = Movie();
            fixture.Settings.Danmaku.AutoMatch = false;
            var store = new DanmakuMatchStore(storePath);
            using (var first = NewModel(fixture, storePath))
            {
                first.SwitchForFixture(item);
                await first.LoadDanmakuAsync(new DandanPlayEpisode(77, "持久化作品", "正片", 7)).WaitAsync(Deadline);
                Assert.True(first.Fetched);
            }
            fixture.Transport.FailPathContains = "/comment/999";
            using var second = NewModel(fixture, storePath);
            second.SwitchForFixture(item);
            await second.WaitForDanmakuReadyAsync().WaitAsync(Deadline);
            await second.LoadDanmakuAsync(new DandanPlayEpisode(999, "持久化作品", "失效", 7)).WaitAsync(Deadline);
            Assert.False(second.Fetched);
            Assert.Equal(77, store.Find(DanmakuMatchKey.For(item))!.Episode.EpisodeId);
        }));
    }

    private static EmbyItem Movie() => new()
    {
        Id = "movie-persist",
        Name = "持久化作品",
        Type = EmbyItemType.Movie,
        ProductionYear = 2024,
    };

    private static DanmakuSessionTestFixture NewModel(DanmakuFixture fixture, string storePath) =>
        new(fixture.Client, fixture.Settings, new DanmakuMatchStore(storePath));

    private static void Run(Func<DanmakuFixture, string, Task> test)
    {
        using var context = new FifoContext();
        using var fixture = new DanmakuFixture(DanmakuFixture.Body(3));
        fixture.Settings.Danmaku.Enabled = true;
        fixture.Settings.Danmaku.Source = DanmakuSourceMode.DandanPlay;
        fixture.Settings.Danmaku.AutoMatch = false;
        var storePath = Path.Combine(Program.OutputRoot, "manual-match-" + Guid.NewGuid().ToString("N"),
            "manual-matches.json");
        context.InvokeAsync(async () =>
        {
            await test(fixture, storePath);
            return true;
        }).WaitAsync(Deadline).GetAwaiter().GetResult();
    }
}
