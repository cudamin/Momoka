#if CARD_IMAGE_RESIZE_FIXTURE
using System.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Media;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class BannerCacheTests
{
    private static void RegisterCarouselRendering()
    {
        foreach (var extended in new[] { false, true })
        {
            Case($"轮播成品：扩边={extended}，冷读、重入和暖构造的图与代表色一致", async () =>
            {
                var http = new RecoveryHttp();
                using var fixture = new BannerFixture(http);
                BannerPictureLoader.UseFullSizePixels = true;
                var slide = fixture.Slide("color");
                slide.SetLeftExtension(extended);
                var published = new List<CarouselInk>();
                slide.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(slide.Picture) && slide.Picture is not null) published.Add(slide.Ambient);
                };
                await slide.EnsureAsync();
                var first = slide.Picture;
                Assert.Equal(extended ? 1472 : 1280, first!.PixelWidth);
                Assert.Equal(720, first.PixelHeight);
                var expected = new CarouselInk((byte)'r', 64, 32);
                Assert.Equal(expected, slide.Ambient);
                slide.Release();
                await slide.EnsureAsync();
                Assert.True(ReferenceEquals(first, slide.Picture));
                Assert.True(published.SequenceEqual(new[] { expected, expected }));
                var rebuilt = fixture.Slide("color");
                rebuilt.SetLeftExtension(extended);
                Assert.True(ReferenceEquals(first, rebuilt.Picture));
                Assert.Equal(expected, rebuilt.Ambient);
                Assert.Equal((1, 1, 1), (http.Requests, BannerPictureLoader.Decodes, BannerPictureLoader.Renders));
            });
        }

        foreach (var reason in new[] { "切版式", "释放", "撤销来源", "清缓存", "重复进入" })
            Case($"轮播成品：渲染在途{reason}，不响应取消的解码器也不能污染新结果", async () =>
            {
                var http = new RecoveryHttp();
                using var fixture = new BannerFixture(http);
                var slide = fixture.Slide("pending");
                var missing = 0;
                slide.PictureUnavailable += (_, _) => missing++;
                BannerPictureLoader.IdentifyExtension = true;
                BannerPictureLoader.IgnoreRenderCancellation = true;
                var started = BannerPictureLoader.Rendering = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var blocked = BannerPictureLoader.HoldRender = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var pending = slide.EnsureAsync();
                try
                {
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    BannerPictureLoader.HoldRender = null;
                    switch (reason)
                    {
                        case "切版式":
                            slide.SetLeftExtension(false);
                            await slide.EnsureAsync();
                            Assert.Equal("recovered|original", slide.Picture!.FixtureImage);
                            break;
                        case "释放": slide.Release(); break;
                        case "撤销来源": fixture.Revoke(); break;
                        case "清缓存": BannerBackdropCache.Clear(); break;
                        case "重复进入": await slide.EnsureAsync(); break;
                    }
                }
                finally
                {
                    blocked.TrySetResult(true);
                    await pending;
                }
                Assert.Equal(0, missing);
                var expected = reason switch
                {
                    "释放" or "撤销来源" => null,
                    "切版式" => "recovered|original",
                    _ => "recovered|extended"
                };
                Assert.Equal(expected, slide.Picture?.FixtureImage);
                Assert.Equal(1, http.Requests);
                Assert.Equal(reason == "切版式" ? 2 : 1, BannerPictureLoader.Renders);
                if (reason == "清缓存") Assert.Equal(0L, BannerBackdropCache.Bytes);
                if (reason is "释放" or "切版式" or "撤销来源" or "清缓存")
                    Assert.False(BannerBackdropCache.Find(Key(slide, true)) is BannerBackdropCache.Rendered);
            });

        Case("轮播成品：渲染失败保留有效解码，下次重入恢复且不重复请求", async () =>
        {
            var http = new RecoveryHttp();
            using var fixture = new BannerFixture(http);
            BannerPictureLoader.RenderFails = true;
            var first = fixture.Slide("retry");
            int missing = 0;
            first.PictureUnavailable += (_, _) => missing++;
            await first.EnsureAsync();
            Assert.Null(first.Picture);
            Assert.Equal(1, missing);
            BannerPictureLoader.RenderFails = false;
            first.Release();
            await first.EnsureAsync();
            Assert.Equal("recovered", first.Picture!.FixtureImage);
            Assert.Equal(1, missing);
            Assert.Equal((1, 1, 2), (http.Requests, BannerPictureLoader.Decodes, BannerPictureLoader.Renders));
        });

        Case("轮播成品：渲染器自行取消不能让当前无图项卡住，重入复用解码", async () =>
        {
            var http = new RecoveryHttp();
            using var fixture = new BannerFixture(http);
            var cancelled = BannerPictureLoader.HoldRender = new(TaskCreationOptions.RunContinuationsAsynchronously);
            cancelled.TrySetCanceled();
            var first = fixture.Slide("cancelled");
            var missing = 0;
            first.PictureUnavailable += (_, _) => missing++;
            await first.EnsureAsync();
            Assert.Null(first.Picture);
            Assert.Equal(1, missing);
            BannerPictureLoader.HoldRender = null;
            first.Release();
            await first.EnsureAsync();
            Assert.Equal("recovered", first.Picture!.FixtureImage);
            Assert.Equal((1, 1, 2), (http.Requests, BannerPictureLoader.Decodes, BannerPictureLoader.Renders));
        });

        Case("轮播成品：另一份同时等待入场，首个成品到达后复用同一位图", async () =>
        {
            var http = new RecoveryHttp();
            using var fixture = new BannerFixture(http);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = fixture.Slide("same");
            var first = fixture.Slide("same");
            var waiting = pending.EnsureAsync(gate.Task);
            try
            {
                await first.EnsureAsync();
                Assert.NotNull(first.Picture);
            }
            finally { gate.TrySetResult(); }
            await waiting;
            Assert.True(ReferenceEquals(first.Picture, pending.Picture));
            Assert.Equal((1, 1, 1), (http.Requests, BannerPictureLoader.Decodes, BannerPictureLoader.Renders));
        });

        Case("轮播成品：同键迟到的解码不能取代已经发布的位图和颜色", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("slow", "test");
            var pending = fixture.Slide("slow");
            var first = fixture.Slide("slow");
            var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            BannerPictureLoader.HoldDecodeByExtension = _ => { started.TrySetResult(); return hold.Task; };
            var slow = pending.EnsureAsync();
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
                BannerPictureLoader.HoldDecodeByExtension = null;
                await first.EnsureAsync();
                Assert.NotNull(first.Picture);
            }
            finally { hold.TrySetResult(); }
            await slow;
            Assert.True(ReferenceEquals(first.Picture, pending.Picture));
            Assert.True(ReferenceEquals(first.Picture, fixture.Slide("slow").Picture));
            Assert.Equal(1, BannerPictureLoader.Renders);
        });

        Case("轮播成品：回填通知中同步切换版式，旧请求不报告缺图，也不清除新请求", async () =>
        {
            using var fixture = new BannerFixture();
            fixture.Seed("change", "entry");
            var slide = fixture.Slide("change");
            BannerPictureLoader.IdentifyExtension = true;
            var missing = 0;
            Task? next = null;
            slide.PictureUnavailable += (_, _) => missing++;
            slide.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(slide.Picture) || slide.Picture?.FixtureImage != "entry|extended") return;
                slide.SetLeftExtension(false);
                next = slide.EnsureAsync();
            };
            await slide.EnsureAsync();
            Assert.NotNull(next);
            await next!;
            Assert.Equal("entry|original", slide.Picture!.FixtureImage);
            Assert.Equal(0, missing);
        });

        Case("轮播缓存实测：十张 1280×720 剧照依次进入和返回，磁盘、渲染与缓存计数", async () =>
        {
            var http = new RecoveryHttp();
            using var fixture = new BannerFixture(http);
            BannerPictureLoader.UseFullSizePixels = true;
            var labels = Enumerable.Range(0, 10).Select(i => $"slide-{i}").ToArray();
            var allocated = GC.GetTotalAllocatedBytes(true);
            var clock = Stopwatch.StartNew();
            for (var pass = 0; pass < 2; pass++)
            {
                foreach (var tag in labels)
                {
                    var slide = fixture.Slide(tag);
                    slide.SetLeftExtension(false);
                    await slide.EnsureAsync();
                    Assert.Equal("114", slide.Picture!.FixtureImage);
                    Assert.Equal(new CarouselInk(114, 64, 32), slide.Ambient);
                    slide.Release();
                }
                Console.WriteLine($"轮播样本 pass={pass} elapsedMs={clock.Elapsed.TotalMilliseconds:F2} allocated={GC.GetTotalAllocatedBytes(true) - allocated} cache={BannerBackdropCache.Bytes} requests={http.Requests} decoded={BannerPictureLoader.Decodes} rendered={BannerPictureLoader.Renders}");
                Assert.True(BannerBackdropCache.Bytes <= BannerBackdropCache.BudgetBytes);
                Assert.Equal(labels.Length, http.Requests);
                Assert.Equal(labels.Length, BannerPictureLoader.Decodes);
                Assert.Equal(labels.Length, BannerPictureLoader.Renders);
                Assert.Equal(1280L * 720 * 4 * labels.Length, BannerBackdropCache.Bytes);
            }
        });
    }
}
#endif
