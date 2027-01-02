using System.Text.Json;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class DetailLayoutTests
{
    public static void Register()
    {
        StoreDetailTailProbeEvidenceTests.Register();
        Test("订阅详情货架刷新后每组都要换首项，不能沿用旧的十二条", () =>
        {
            var cards = Enumerable.Range(0, 12).Select(_ => new object()).ToArray();
            var first = cards[0];
            Assert.False(SubscriptionShelfProbeEvidence.Fresh(cards, first));
            cards[0] = new object();
            Assert.False(SubscriptionShelfProbeEvidence.Fresh(cards[..11], first));
            Assert.True(SubscriptionShelfProbeEvidence.Fresh(cards, first));
        });
        Test("订阅详情宽窄首屏按索引验证到露出一部分的末卡，缺卡、回收及错位均拦截", () =>
        {
            var tiles = Enumerable.Range(0, 5).Select(i => new SubscriptionShelfProbeEvidence.Tile(i, i * 144, 128, 184, true)).ToArray();
            foreach (var width in new[] { 688, 600 })
            {
                var row = new SubscriptionShelfProbeEvidence(width, width, 0, 698, 1000, 1000, 12);
                Assert.Equal(5, row.VisibleCount);
                Assert.True(row.Ready(tiles));
                Assert.False(row.Ready(tiles[..1]));
                Assert.False(row.Ready(tiles[..4]));
                Assert.False(row.Ready([tiles[0], tiles[1], tiles[3], tiles[4]]));
                foreach (var bad in new[]
                {
                    tiles[2] with { Index = -1 }, tiles[2] with { Index = 3 }, tiles[2] with { Current = false },
                    tiles[2] with { Left = 260 }, tiles[2] with { Left = 305 }, tiles[2] with { Left = double.NaN },
                    tiles[2] with { Width = 124 }, tiles[2] with { ArtworkHeight = 0 }
                }) Assert.False(row.Ready([tiles[0], tiles[1], bad, tiles[3], tiles[4]]));
                foreach (var bad in new[]
                {
                    row with { InnerWidth = width + 2 }, row with { SourceCount = 11 }, row with { HorizontalOffset = 12 },
                    row with { Top = -2 }, row with { Bottom = 1002 }, row with { Bottom = row.Top },
                    row with { ViewportWidth = double.PositiveInfinity }, row with { ViewportHeight = double.NaN }
                }) Assert.False(bad.Ready(tiles));
            }
            var four = new SubscriptionShelfProbeEvidence(560, 560, 0, 0, 302, 1000, 12);
            Assert.True(four.Ready(tiles[..4]));
            Assert.False((four with { InnerWidth = 570, ViewportWidth = 570 }).Ready(tiles[..4]));
        });
        Test("商店剧情首行中线进入图底边缘渐变带即加宽，仍在图上或未排版时保持原宽", () =>
        {
            Assert.Equal(0.9, DetailHero.OverviewBackdropFadeFrom);
            // 图底 380：触发线 380 × 0.9 = 342，首行中线（top + 12）到达 342 即放宽。
            Assert.False(DetailHero.OverviewBelowBackdrop(329, 24, 380));
            Assert.True(DetailHero.OverviewBelowBackdrop(330, 24, 380));
            Assert.True(DetailHero.OverviewBelowBackdrop(331, 24, 380));
            // 1088／1024：首行 360 起排（中线 372）已进入各自图底的底部 10% 渐隐带。
            Assert.True(DetailHero.OverviewBelowBackdrop(360, 24, DetailHero.StoreBackdropHeight(1088, 520)));
            Assert.True(DetailHero.OverviewBelowBackdrop(360, 24, DetailHero.StoreBackdropHeight(1024, 520)));
            // 1240：图底约 428、触发线 385.2，中线 372 仍在图高约 87% 的清晰画面里，保持原宽。
            Assert.False(DetailHero.OverviewBelowBackdrop(360, 24, DetailHero.StoreBackdropHeight(1240, 520)));
            // 1500／2400：图高 517.5，触发线 465.75；中线 372 仍在图高 72% 的清晰画面里，保持原宽。
            Assert.False(DetailHero.OverviewBelowBackdrop(360, 24, DetailHero.StoreBackdropHeight(1500, 520)));
            Assert.False(DetailHero.OverviewBelowBackdrop(360, 24, DetailHero.StoreBackdropHeight(2400, 520)));
            // 760 窄窗图底 492、触发线 442.8，首行 344 起排（中线 356）仍保持原宽。
            Assert.False(DetailHero.OverviewBelowBackdrop(344, 24, DetailHero.StoreBackdropHeight(760, 492)));
            Assert.False(DetailHero.OverviewBelowBackdrop(370, 24, 0));
            Assert.False(DetailHero.OverviewBelowBackdrop(0, 24, 10));
            Assert.False(DetailHero.OverviewBelowBackdrop(double.NaN, 24, 380));
        });
        Test("商店内容留白：宽窄断点降到 921.6 和小窗回退", () =>
        {
            foreach (var width in new[] { double.NaN, 0, 360, 599 }) Assert.Equal(32d, DetailHero.StorePageInset(width));
            foreach (var width in new[] { 600d, 760, 921 }) Assert.Equal(56d, DetailHero.StorePageInset(width));
            foreach (var width in new[] { DetailHero.StoreWideFloor, 922d, 1024d, 1072, 1240, 1840, 2560 }) Assert.Equal(96d, DetailHero.StorePageInset(width));
            Assert.Equal(921.6d, DetailHero.StoreWideFloor);
        });
        Test("详情卡片与窗口的间距：1500 之后 170，2250 到 2K 最大化放大到 300，再宽保持 300", () =>
        {
            // 2026-11-17 用户令「订阅详情页的卡片和媒体详情页的卡片：窗口宽度大于 1500 时卡片和窗口的间距
            // 自动切换为 170，窗口大于 2250 时拉宽窗口不直接切换间距，而是跟随窗口大小调整」；
            // 2026-11-18 补「窗口最宽时卡片和侧边栏的间距为 300」，落点是 2K 最大化 2560。
            foreach (var width in new[] { double.NaN, 0, 360, 760, 1024, 1240, 1500 })
                Assert.Equal(0d, DetailHero.CardWindowGap(width));
            Assert.Equal(170d, DetailHero.CardWindowGap(1500.5));
            Assert.Equal(170d, DetailHero.CardWindowGap(1800));
            Assert.Equal(170d, DetailHero.CardWindowGap(2250));
            Assert.True(Math.Abs(DetailHero.CardWindowGap(2320)
                - (170d + (130d * 70 / 310))) < 1e-6);
            Assert.Equal(300d, DetailHero.CardWindowGap(2560));
            Assert.Equal(300d, DetailHero.CardWindowGap(3840));
            // 收窄量 = 目标间距 - 卡片原有页边留白；没到断点或原有留白更大时不动。
            Assert.Equal(0d, DetailHero.CardWindowGutter(1500, 96));
            Assert.Equal(0d, DetailHero.CardWindowGutter(1800, 200));
            Assert.Equal(74d, DetailHero.CardWindowGutter(1800, 96));
            Assert.Equal(152d, DetailHero.CardWindowGutter(1800, 18));
            Assert.Equal(204d, DetailHero.CardWindowGutter(2560, 96));
            Assert.Equal(204d, DetailHero.CardWindowGutter(3840, 96));
        });
        Test("商店头部上留白：窄档（亚克力）与左右留白相等，宽版式仍是 StoreHeroTop", () =>
        {
            // 2026-11-17 用户令「窄窗口出现亚克力背景时候组件整体向上移一点，左边跟上面的间距要一致」。
            foreach (var width in new[] { 360d, 599, 600, 760, 921 })
            {
                Assert.Equal(DetailHero.StorePageInset(width), DetailHero.StoreHeroInsetTop(width));
                Assert.True(DetailHero.StoreHeroInsetTop(width) < DetailHero.StoreHeroTop,
                    "窄档上留白没有收到左右留白那一档");
            }
            foreach (var width in new[] { double.NaN, 0, DetailHero.StoreWideFloor, 922d, 1024d, 1200d, 2400 })
                Assert.Equal(DetailHero.StoreHeroTop, DetailHero.StoreHeroInsetTop(width));
        });
        Test("商店片名栏：让位放不下时撑到保底宽度并压在剧照上，窗口再窄只收到页边", () =>
        {
            Assert.Equal(420d, DetailHero.StoreTextFloor);
            Assert.Equal(180d, DetailHero.StoreCoverColumn);
            static double Content(double width) => Math.Max(0, width - (2 * DetailHero.StorePageInset(width))
                - (width >= DetailHero.StoreWideFloor ? Math.Min(640, width * 0.46) + 28 : 0));

            // 1240：让位之后片名栏只剩两百四十来像素，撑到 420；头图那一行跟着长到 644，多出来的压在右侧剧照上。
            Assert.Equal(420d, DetailHero.StoreTextColumn(1240, Content(1240), 180, 22));
            Assert.Equal(644d, DetailHero.StoreHeroColumn(1240, Content(1240), 180, 22));
            // 2400：右侧剧照封顶 640 之后放得下，片名栏不再撑到保底，头图那一行仍是让位后的内容宽加两道路距。
            Assert.Equal(1338d, DetailHero.StoreTextColumn(2400, Content(2400), 180, 22));
            Assert.Equal(1562d, DetailHero.StoreHeroColumn(2400, Content(2400), 180, 22));
            // 1024：断点之内时内容宽只剩三百出头，保底宽度顶出去 —— 但不超过整幅内容宽。
            Assert.Equal(420d, DetailHero.StoreTextColumn(1024, Content(1024), 180, 22));
            Assert.Equal(644d, DetailHero.StoreHeroColumn(1024, Content(1024), 180, 22));
            // 922：新断点 921.6 之上仍是宽版式；内容宽已放得下保底 420，头图行跟着到 644。
            Assert.Equal(420d, DetailHero.StoreTextColumn(922, Content(922), 180, 22));
            Assert.Equal(644d, DetailHero.StoreHeroColumn(922, Content(922), 180, 22));
            // 窄档本来就把整幅宽度给内容：一个数都不动。
            Assert.Equal(424d, DetailHero.StoreTextColumn(760, Content(760), 180, 22));
            Assert.Equal(648d, DetailHero.StoreHeroColumn(760, Content(760), 180, 22));
            // 展开的侧栏能将实际页宽挤到 320。片名、播放键和三颗图标要能拿到封面下方的整行。
            Assert.Equal(296d, DetailHero.StoreTextColumn(360, Content(360), 180, 22));
            Assert.Equal(296d, DetailHero.StoreHeroColumn(360, Content(360), 180, 22));
            // 2026-12-07 用户令「加大片名压在背景图上的面积」：第三栏（右上角艺术图）在商店档收起，但
            // Grid.ColumnSpacing 仍留一格 —— 头图那一行要把两道路距都算进去，屏上的片名栏才真的等于保底宽。
            Assert.Equal(DetailHero.StoreTextFloor, DetailHero.StoreHeroColumn(1240, Content(1240), 180, 22) - 180 - 44);
        });
        Test("商店封面：高跟右栏徽标到播放键下沿，宽按图比例且不超过 260，没量到时仍是 180×270", () =>
        {
            // 2026-11-17 用户令「把商店模式下媒体详情页左上角的封面放大一点，让它上方和徽标上方平行，
            // 下方和播放按钮下方平行」：高由视图实测的 coverRoom 给，兜底是原来的 180×270。
            Assert.Equal(180d, DetailHero.StoreStillWidth);
            Assert.Equal(270d, DetailHero.StoreStillHeight);
            Assert.Equal(260d, DetailHero.StoreStillMaxWidth);

            // 还没量到、或者播放键下沿比兜底还高：不缩，仍是 180×270。
            foreach (var room in new[] { 0d, 200, 270, double.NaN, double.PositiveInfinity, -1 })
                Assert.Equal((180d, 270d), DetailHero.StoreStillBox(1000, 1500, room));

            // 没图时按 180:270 的同形空框，量到多少就长到多少。
            Assert.Equal((205d, 307d), DetailHero.StoreStillBox(0, 0, 307));

            // 2:3 海报由高收住、宽随比例；横图按 260 的宽收住，不会被这一段高拉成通栏。
            Assert.Equal((205d, 307d), DetailHero.StoreStillBox(1000, 1500, 307));
            Assert.Equal((260d, 146d), DetailHero.StoreStillBox(1920, 1080, 307));
            // 竖长图（1:2）仍由高收住。
            Assert.Equal((154d, 307d), DetailHero.StoreStillBox(500, 1000, 307));
        });
        Test("商店预告背景：只占顶部右侧，保持16:9且异常尺寸回退", () =>
        {
            // 2026-12-03 用户令「降低一点背景图自动缩小的阈值，窗口需要更窄才会开始缩小」：
            // 保持 920 到窗口 1500，窄过它才按窗口缩；1280 时是 920 × 1280 ÷ 1500。
            Assert.Equal(920d, TrailerPreview.BackgroundWidth(1500));
            Assert.True(TrailerPreview.BackgroundWidth(1499) < 920);
            Assert.Equal(920d * 1280 / 1500, TrailerPreview.BackgroundWidth(1280));
            Assert.Equal(441.6d, TrailerPreview.BackgroundHeight(1280));
            Assert.Equal(920d, TrailerPreview.BackgroundWidth(2400));
            Assert.Equal(517.5d, TrailerPreview.BackgroundHeight(2400));
            foreach (var width in new[] { 360d, 760d, 1280d, 2400d })
            {
                Assert.True(TrailerPreview.BackgroundWidth(width) < width);
                Assert.Equal(9d / 16, TrailerPreview.BackgroundHeight(width) / TrailerPreview.BackgroundWidth(width));
            }
            foreach (var width in new[] { 0d, -1, double.NaN, double.PositiveInfinity })
                Assert.Equal(441.6d, TrailerPreview.BackgroundHeight(width));
        });
        Test("商店预告控制排随实测高度留在画框右下角，未排版与极矮画面有界", () =>
        {
            foreach (var height in new[] { 0d, 30, 48, 60, 318.75, 441.6, 517.5 })
                foreach (var measured in new[] { double.NaN, 0d, 39.75, 40, 48, 64, 600 })
                    foreach (var margin in new[] { -8d, 0, 16, 44.8, 250.25 })
                    {
                        var (top, right) = DetailHero.StoreTrailerControlsOffset(height, measured, margin);
                        Assert.Equal(Math.Max(0, height - (measured > 0 ? measured : 48) - 12), top);
                        Assert.Equal(margin + 12, right);
                    }
        });
        Test("商店预告网页：拒绝HTML注入，关闭嵌入控件和键盘，单视频循环并保留宿主消息", () =>
        {
            var html = Momoka.Shell.Views.StoreTrailerDocument.Build("Abc_123-xyz");
            foreach (var setting in new[] { "controls=0", "disablekb=1", "fs=0", "loop=1", "playlist=Abc_123-xyz",
                "pointer-events:none", "tabindex=\"-1\"", "p.pauseVideo()", "p.playVideo()", "p.mute()", "p.unMute()",
                "p.getOption('captions','tracklist')", "p.setOption('captions','track'", "onApiChange", "postMessage('paused')",
                "postMessage('error:'+e.data)" })
                Assert.Contains(setting, html);
            Assert.DoesNotContain("showinfo", html);
            Assert.Contains("https://www.youtube.com/embed/Abc_123-xyz", html);
            Assert.DoesNotContain("youtube-nocookie.com", html);
            foreach (var id in new[] { "short", "Abc_123-xy<", "Abc_123-xy\"" })
            {
                var rejected = false;
                try { Momoka.Shell.Views.StoreTrailerDocument.Build(id); }
                catch (ArgumentException) { rejected = true; }
                Assert.True(rejected, "预告网页接受了未验证ID");
            }
        });
        Test("YouTube 预告：条目自身媒体地址、远程链接与登录判定", () =>
        {
            var direct = new EmbyItem
            {
                Type = EmbyItemType.Trailer,
                MediaSources = [new MediaSource { Path = "https://www.youtube.com/watch?v=Ysd138zfJoM" }]
            };
            Assert.Equal("Ysd138zfJoM", TrailerPreview.YouTubeId(direct));
            Assert.Equal("Ysd138zfJoM", TrailerPreview.YouTubeId(direct.DefaultMediaSource?.Path));
            Assert.Null(TrailerPreview.YouTubeId(new EmbyItem
            {
                Type = EmbyItemType.Movie,
                MediaSources = [new MediaSource { Path = "https://www.youtube.com/watch?v=Ysd138zfJoM" }]
            }));
            Assert.Equal("dQw4w9WgXcQ", TrailerPreview.YouTubeId(new EmbyItem
            {
                Type = EmbyItemType.Movie,
                RemoteTrailers = [new MediaTrailerUrl { Url = "https://youtu.be/dQw4w9WgXcQ" }]
            }));
            Assert.True(YouTubeTrailer.HasSession(["__Secure-3PSID"]));
            Assert.True(YouTubeTrailer.HasSession(["SAPISID", "PREF"]));
            Assert.False(YouTubeTrailer.HasSession(["PREF", "VISITOR_INFO1_LIVE"]));
            Assert.False(YouTubeTrailer.HasSession([]));
        });
        Test("商店宽窗：剧照固定使用预告视口，内容高度和非法宽度不改变画幅", () =>
        {
            foreach (var width in new[] { 921.6, 1200, 1499, 1500, 2400, 3840 })
            {
                var pictureWidth = DetailHero.StoreBackdropWidth(width);
                Assert.True(pictureWidth < width);
                Assert.Equal(TrailerPreview.BackgroundWidth(width), pictureWidth);
                foreach (var hero in new[] { -1d, 0, 300, 420, 520, 780, double.NaN, double.PositiveInfinity })
                {
                    var height = DetailHero.StoreBackdropHeight(width, hero);
                    Assert.True(height <= 520);
                    Assert.Equal(9d / 16, height / pictureWidth);
                    Assert.Equal(TrailerPreview.BackgroundHeight(width), height);
                }
            }
            Assert.Equal(441.6d, DetailHero.StoreBackdropHeight(0, 270));
            Assert.Equal(441.6d, DetailHero.StoreBackdropHeight(double.NaN, 700));
            Assert.Equal(345d, DetailHero.StoreBackdropHeight(1000, 0));
        });

        Test("商店窄窗背景：921.6断点切换，亚克力区域覆盖晚到内容且不依赖原图比例", () =>
        {
            foreach (var width in new[] { 360d, 760d, 921d })
            {
                Assert.Equal(width, DetailHero.StoreBackdropWidth(width));
                Assert.Equal(420d, DetailHero.StoreBackdropHeight(width, 270));
                Assert.Equal(700d, DetailHero.StoreBackdropHeight(width, 700));
                Assert.Equal(420d, DetailHero.StoreBackdropHeight(width, double.NaN));
            }
            foreach (var width in new[] { DetailHero.StoreWideFloor, 922d, 1024d, 1025d, 1072d, 1100d, 1840d })
            {
                Assert.Equal(TrailerPreview.BackgroundWidth(width), DetailHero.StoreBackdropWidth(width));
                Assert.Equal(TrailerPreview.BackgroundHeight(width), DetailHero.StoreBackdropHeight(width, 700));
            }
        });

        Test("商店视口右沿：与窗口右边缘的空隙随窗口变宽而加大，画面本身不放大", () =>
        {
            // 2026-11-17 用户令「加大背景图和右边窗口边缘之间的间距，跟随窗口不断变宽」，
            // 随后「全屏应再向左移动 200」「全屏挡再加 50」「再加 25」：窄档保持 16；
            // 宽版式按窗口宽 3.5%，1920→2560 再让出 425，封顶 545；画面尺寸仍按内容列那两支。
            // 2026-11-24 用户令「背景图与边框的最大间距增加150（最大化时／窗口宽度占满屏幕两边时候与窗口
            // 右侧的间距增加150，2k屏幕下）」：全屏那一段由 275 加到 425、封顶由 395 加到 545，
            // 2K 最大化（2560）364.6 → 514.6，正好多 150。
            // 2026-12-24 中宽左移收拢：1023–1921 段抬升脱离右沿（1920 旧斜率折角同步抹平），
            // 2240 收敛点及以上（含紧凑／展开侧栏的 2K 最大化）逐像素回到原曲线。
            Assert.Equal(16d, DetailHero.StorePreviewEdgeGap(0));
            Assert.Equal(16d, DetailHero.StorePreviewEdgeGap(double.NaN));
            Assert.Equal(16d, DetailHero.StorePreviewEdgeGap(921));
            Assert.True(Math.Abs(DetailHero.StorePreviewEdgeGap(DetailHero.StoreWideFloor) - 921.6 * 0.035) < 1e-6);
            Assert.True(Math.Abs(DetailHero.StorePreviewEdgeGap(1023) - 39.67207719295392) < 1e-6);
            Assert.True(Math.Abs(DetailHero.StorePreviewEdgeGap(1240) - 76.22143960607553) < 1e-6);
            Assert.True(Math.Abs(DetailHero.StorePreviewEdgeGap(1840) - 208.7115779384397) < 1e-6);
            Assert.True(Math.Abs(DetailHero.StorePreviewEdgeGap(1920) - 210.8984847147366) < 1e-6);
            Assert.True(Math.Abs(DetailHero.StorePreviewEdgeGap(2240) - 290.9) < 1e-6);
            Assert.True(Math.Abs(DetailHero.StorePreviewEdgeGap(2560) - 514.6) < 1e-6);
            // 2560 之后额外那 425 已经给满；再宽只涨比例部分，封顶 545。
            Assert.True(Math.Abs(DetailHero.StorePreviewEdgeGap(3840) - 545) < 1e-6);
            Assert.Equal(545d, DetailHero.StorePreviewEdgeGap(6000));
            // 画面还是按内容列的 60%、封顶 920 —— 不跟着窗口放大。
            Assert.Equal(920d, DetailHero.StoreBackdropWidth(2560));
            Assert.Equal(TrailerPreview.BackgroundWidth(1240), DetailHero.StoreBackdropWidth(1240));
            // 相对内容列右沿的 margin：不超宽时就是那道缝；超宽时减掉右半边 bleed。
            Assert.True(Math.Abs(DetailHero.StorePreviewRightMargin(1240, 1240) - 76.22143960607553) < 1e-6);
            Assert.True(Math.Abs(DetailHero.StorePreviewRightMargin(2560, 1840) - (514.6 - 360)) < 1e-6);
            Assert.Equal(16d, DetailHero.StorePreviewRightMargin(0, 0));
        });

        Test("商店视口中宽定位：中等窗口左移收拢不贴右沿，随窗宽平滑右移靠拢，最大化位置不变且无跳变", () =>
        {
            // 匿名几何输入：以内容区宽（Body.ActualWidth，即 WindowWidth）为自变量核对视口落点。
            static double LegacyEdgeGap(double width)
            {
                var ramp = Math.Clamp((width - 1920) / (2560 - 1920), 0, 1) * 425;
                return Math.Min(545, (width * 0.035) + ramp);
            }

            static double ViewportLeft(double width) =>
                width - DetailHero.StorePreviewEdgeGap(width) - DetailHero.StoreBackdropWidth(width);

            // 窄档（整幅背景 + 亚克力）与未量到／非法输入保持 16。
            foreach (var width in new[] { double.NaN, double.PositiveInfinity, 0, -100, 360, 760, 921 })
            {
                Assert.Equal(16d, DetailHero.StorePreviewEdgeGap(width));
            }

            // 中等窗口不要始终贴靠窗口右侧：右隙明显大于旧贴边缝，把画面拉近左侧内容。
            // 截图实测内容区宽约 1921（整窗约 1977 减紧凑侧栏 56），旧右隙只有 67.9、清晰画面离左侧太远。
            Assert.True(DetailHero.StorePreviewEdgeGap(1088) - LegacyEdgeGap(1088) >= 6, "1088 右隙抬升不足");
            Assert.True(DetailHero.StorePreviewEdgeGap(1240) - LegacyEdgeGap(1240) >= 20, "1240 右隙抬升不足");
            Assert.True(DetailHero.StorePreviewEdgeGap(1500) - LegacyEdgeGap(1500) >= 60, "1500 右隙抬升不足");
            Assert.True(DetailHero.StorePreviewEdgeGap(1740) - LegacyEdgeGap(1740) >= 110, "1740 右隙抬升不足");
            Assert.True(DetailHero.StorePreviewEdgeGap(1840) - LegacyEdgeGap(1840) >= 120, "1840 右隙抬升不足");
            Assert.True(DetailHero.StorePreviewEdgeGap(1921) - LegacyEdgeGap(1921) >= 110, "1921 右隙抬升不足");
            Assert.True(ViewportLeft(1921) < (1921 - LegacyEdgeGap(1921) - DetailHero.StoreBackdropWidth(1921)) - 110,
                "1921 视口左沿没有向左侧内容收拢");
            Assert.True(DetailHero.StorePreviewEdgeGap(1921) > 150, "1921 视口仍紧贴窗口右沿");

            // 随窗口宽度增加逐渐向右靠拢：视口左沿在内容区坐标系里向右推进、不回退（宽断点之上）。
            var floor = DetailHero.StoreWideFloor;
            for (var width = floor; width < 2600; width += 0.5)
            {
                var here = ViewportLeft(width);
                var next = ViewportLeft(width + 0.5);
                Assert.True(next >= here - 1e-6, $"视口左沿在页宽 {width:0.#} 处向左回退：{here} -> {next}");
            }

            // 右隙本身仍随窗宽单调加大（保留「窗口越宽右侧留得越多」）。
            for (var width = floor; width < 6000; width += 1)
            {
                Assert.True(DetailHero.StorePreviewEdgeGap(width + 1) >= DetailHero.StorePreviewEdgeGap(width) - 1e-9,
                    $"右隙在页宽 {width} 处减小");
            }

            // 最大化位置不变：2K 最大化紧凑侧栏 Body 宽 2504、展开侧栏 Body 宽 2304，2240 以上全段与原曲线一致。
            foreach (var width in new[] { 2240d, 2304d, 2400d, 2504d, 2560d, 3000d, 3840d, 6000d })
            {
                Assert.True(Math.Abs(DetailHero.StorePreviewEdgeGap(width) - LegacyEdgeGap(width)) < 1e-9,
                    $"{width} 处未保持原位置");
            }
            for (var width = 2240d; width <= 2600d; width += 1)
            {
                Assert.True(Math.Abs(DetailHero.StorePreviewEdgeGap(width) - LegacyEdgeGap(width)) < 1e-9,
                    $"最大化区间 {width} 处与原曲线不一致");
            }

            // 宽版式内部位置连续无跳变（从断点本身起算，不跨窄宽版式切换断点）。
            for (var width = floor; width < 3000; width += 0.5)
            {
                Assert.True(
                    Math.Abs(DetailHero.StorePreviewEdgeGap(width + 0.5) - DetailHero.StorePreviewEdgeGap(width)) <= 0.5,
                    $"右隙在页宽 {width:0.#} 处位置跳变");
            }
            // 宽版式内部一阶平滑：1500 视口宽封顶、1920 旧坡道起点、收敛点都不留斜率折角。
            for (var width = floor + 2; width <= 2500; width += 1)
            {
                var secondDifference = DetailHero.StorePreviewEdgeGap(width - 1)
                    - (2 * DetailHero.StorePreviewEdgeGap(width))
                    + DetailHero.StorePreviewEdgeGap(width + 1);
                Assert.True(Math.Abs(secondDifference) < 0.05,
                    $"右隙曲线在页宽 {width:0.#} 处出现折角（二阶差分 {secondDifference:0.####}）");
            }
            foreach (var seam in new[] { 1500d, 1740d, 1920d, 2240d })
            {
                var leftSlope = (DetailHero.StorePreviewEdgeGap(seam) - DetailHero.StorePreviewEdgeGap(seam - 2)) / 2;
                var rightSlope = (DetailHero.StorePreviewEdgeGap(seam + 2) - DetailHero.StorePreviewEdgeGap(seam)) / 2;
                Assert.True(Math.Abs(rightSlope - leftSlope) < 0.01,
                    $"接缝 {seam} 处左右斜率不一致：{leftSlope} vs {rightSlope}");
            }

            // StorePreviewRightMargin 同步联动，bleed 补偿规则不变。
            Assert.True(Math.Abs(DetailHero.StorePreviewRightMargin(1240, 1240) - DetailHero.StorePreviewEdgeGap(1240)) < 1e-9);
            Assert.True(Math.Abs(DetailHero.StorePreviewRightMargin(1240, 1000)
                - (DetailHero.StorePreviewEdgeGap(1240) - 120)) < 1e-9);
        });

        Test("商店卡片封顶：上限与主页轮播同一条 1860，超过才收、没超过不动", () =>
        {
            // 2026-11-24 用户令「媒体详情页和订阅详情页的卡片最大宽度，要和主页轮播图的最大宽度一致」：
            // 卡片的自然宽 = 页宽 − 2 ×（页边留白 + 170／300 那一档）；超过 1860 时两侧平分多出来的部分居中，
            // 没超过时这一笔是 0，原来的间距规则一个像素都不动。
            Assert.Equal(1860d, DetailHero.StoreCardMaxWidth);

            // 无侧栏的 2K 最大化（整窗 2560）：自然宽 1960 → 每侧再收 50，合起来 350，卡片正好 1860。
            var cap2K = DetailHero.StoreCardCapGutter(2560, DetailHero.StorePageInset(2560), 2560);
            Assert.Equal(50d, cap2K);
            Assert.Equal(1860d, 2560 - (2 * (DetailHero.StorePageInset(2560) + DetailHero.CardWindowGutter(2560, 96) + cap2K)));

            // 商店模式展开侧栏（整窗 2560、内容区 2304）：自然宽 1704，还不到上限，版面照旧 300。
            Assert.Equal(0d, DetailHero.StoreCardCapGutter(2304, DetailHero.StorePageInset(2304), 2560));
            Assert.Equal(1704d, 2304 - (2 * (DetailHero.StorePageInset(2304) + DetailHero.CardWindowGutter(2560, 96))));

            // 4K 一类的宽窗：两侧一起收，卡片停在 1860 并居中，左右外沿与轮播的同一条线。
            var cap4K = DetailHero.StoreCardCapGutter(3584, DetailHero.StorePageInset(3584), 3840);
            var inset4K = DetailHero.StorePageInset(3584) + DetailHero.CardWindowGutter(3840, 96) + cap4K;
            Assert.Equal(862d, inset4K);
            Assert.Equal((3584d - 1860) / 2, inset4K);

            // 还没量到、坏数：不封顶（第一帧按未封顶版面排）。
            Assert.Equal(0d, DetailHero.StoreCardCapGutter(0, 96, 0));
            Assert.Equal(0d, DetailHero.StoreCardCapGutter(double.NaN, 96, 2560));
            Assert.Equal(0d, DetailHero.StoreCardCapGutter(2560, double.NaN, 2560));
            Assert.Equal(0d, DetailHero.StoreCardCapGutter(2560, 96, 0));
            Assert.Equal(0d, DetailHero.StoreCardCapGutter(2560, 96, double.PositiveInfinity));
        });

        Test("商店尾部下限：下方卡片排在剧照与右沿空隙之后，不再替预告控制排让位", () =>
        {
            // 内容高过画面：一个像素都不多占。
            Assert.Equal(0d, DetailHero.StoreTailHeight(418, 520, 16));
            // 内容比画面矮：差额补在尾部，卡片从画面和 16 的空隙下面开始。
            // 2026-11-18 用户令「放预告片的时候下面会出现大片空位」：控制排进了画框，尾部只剩画面与空隙两项 ——
            // 从前「预告在播」还要再加 72，现在这一支根本没有那个输入，同一组数不会再被预告推下去。
            Assert.Equal(34d, DetailHero.StoreTailHeight(418, 400, 16));
            // 没有画面、尺寸还没量到或坏数：不撑。
            Assert.Equal(0d, DetailHero.StoreTailHeight(0, 400, 16));
            Assert.Equal(0d, DetailHero.StoreTailHeight(double.NaN, 400, 16));
            // 头图比画面还高时也不会是负数。
            Assert.Equal(0d, DetailHero.StoreTailHeight(300, 900, 16));
        });

        Test("商店环境底：随剧照保留颜色，亮色柔和收敛、暗图不提亮，坏图回退", () =>
        {
            var fallback = Momoka.Theming.ThemeColor.Rgb(10, 15, 20);
            var paper = Momoka.Theming.ThemeColor.Rgb(0xF2, 0xF6, 0xFA);
            var red = new byte[] { 10, 20, 200, 255, 10, 20, 200, 255 };
            var saved = red.ToArray();
            var color = Momoka.Theming.ArtworkShade.Sample(red, 2, 1, fallback);
            Assert.True(color.R > color.B && color.R is > 100 and < 220, "红色剧照取色应清晰但不过亮");
            Assert.True(color.R - color.B > 70, "红色剧照的颜色特征没有保留下来");
            Assert.True(Momoka.Theming.ThemeColor.Contrast(paper, color) >= 4.5);
            Assert.True(red.SequenceEqual(saved));
            var blue = Momoka.Theming.ArtworkShade.Sample(new byte[] { 200, 20, 10, 255 }, 1, 1, fallback);
            Assert.True(blue.B > blue.R && blue.B > 100, "蓝色剧照取色被压得太暗");
            var white = Momoka.Theming.ArtworkShade.Sample(Enumerable.Repeat<byte>(255, 16).ToArray(), 2, 2, fallback);
            Assert.True(white.Luminance is > 0.06 and <= 0.095, "白色剧照没有柔和收敛到可见且可读的亮度");
            Assert.True(Momoka.Theming.ThemeColor.Contrast(paper, white) >= 4.5);
            var withOutlier = Enumerable.Range(0, 100).SelectMany(_ => new byte[] { 10, 20, 40, 255 })
                .Concat(new byte[] { 255, 255, 255, 255 }).ToArray();
            var robust = Momoka.Theming.ArtworkShade.Sample(withOutlier, 101, 1, fallback);
            Assert.True(robust.R > robust.B && robust.R < 100, "单个高亮点盖过了大面积暗红色");
            var opaqueOnly = Momoka.Theming.ArtworkShade.Sample([10, 20, 200, 255], 1, 1, fallback);
            var transparentNoise = Momoka.Theming.ArtworkShade.Sample([10, 20, 200, 255, 255, 255, 255, 0], 2, 1, fallback);
            Assert.Equal(opaqueOnly, transparentNoise);
            Assert.Equal(fallback, Momoka.Theming.ArtworkShade.Sample([], 2, 1, fallback));
            Assert.Equal(fallback, Momoka.Theming.ArtworkShade.Sample(new byte[4], 1, 1, fallback));
        });

        Test("商店艺术图取色：亮色保留色相且可读，原本较暗的颜色不再压黑", () =>
        {
            var fallback = Momoka.Theming.UiThemes.Default.Colors.Window;
            foreach (var (r, g, b) in new (byte, byte, byte)[]
                { (255, 255, 255), (210, 210, 210), (255, 240, 100), (100, 255, 120), (255, 40, 20), (20, 40, 255) })
            {
                var color = Momoka.Theming.ArtworkShade.Sample([b, g, r, 255], 1, 1, fallback);
                Assert.True(color.Luminance <= 0.095, $"取色对比度不足：{color}");
                if (r > g && g > b) Assert.True(color.R > color.G && color.G > color.B, "暖色顺序丢失");
                if (b > g && g > r) Assert.True(color.B > color.G && color.G > color.R, "冷色顺序丢失");
                if (r == 255 && g == 40 && b == 20) Assert.True(color.R > 150, "高亮红色的可见颜色被压没");
                if (r == 20 && g == 40 && b == 255) Assert.True(color.B > 150, "高亮蓝色的可见颜色被压没");
            }
            Assert.Equal(Momoka.Theming.ThemeColor.Rgb(32, 32, 32),
                Momoka.Theming.ArtworkShade.Sample([32, 32, 32, 255], 1, 1, fallback));
        });

        Test("商店远程预告：YouTube白名单只保留11位视频ID，拒绝伪造来源与无效ID", () =>
        {
            Assert.Equal("Abc_123-xyz", TrailerPreview.YouTubeId([new() { Url = "https://www.youtube.com/watch?v=Abc_123-xyz&feature=share" }]));
            Assert.Equal("Abc_123-xyz", TrailerPreview.YouTubeId([new() { Url = "https://youtu.be/Abc_123-xyz" }]));
            Assert.Null(TrailerPreview.YouTubeId([new() { Url = "https://youtube.com.evil.invalid/watch?v=Abc_123-xyz" }]));
            Assert.Null(TrailerPreview.YouTubeId([new() { Url = "http://youtube.com/watch?v=Abc_123-xyz" }]));
            Assert.Null(TrailerPreview.YouTubeId([new() { Url = "https://youtube.com/watch?v=short" }]));
            Assert.Null(TrailerPreview.YouTubeId([new() { Url = "https://youtube.com/watch?v=Abc_123-xyz&v=Abc_123-xyz" }]));
        });

        Test("显示模式：沉浸总开关已退役，旧存档键忽略且不复活", () =>
        {
            Assert.Null(typeof(UiSettings).GetProperty("EnableImmersive"));
            var restored = SettingsMigration.FromJson(
                "{\"SchemaVersion\":28,\"Ui\":{\"EnableImmersive\":false,\"AlwaysImmersive\":true,\"BackdropTintOpacity\":37}}",
                PassthroughSecretProtector.Instance);
            Assert.Equal(37d, restored.Ui.BackdropTintOpacity);
            Assert.False(JsonSerializer.Serialize(restored).Contains("EnableImmersive", StringComparison.Ordinal));
            Assert.False(JsonSerializer.Serialize(restored).Contains("AlwaysImmersive", StringComparison.Ordinal));
            var enabled = SettingsMigration.FromJson(
                "{\"SchemaVersion\":28,\"Ui\":{\"EnableImmersive\":true}}", PassthroughSecretProtector.Instance);
            Assert.False(JsonSerializer.Serialize(enabled).Contains("EnableImmersive", StringComparison.Ordinal));
            var defaults = SettingsMigration.FromJson("{\"SchemaVersion\":27,\"Ui\":{}}",
                PassthroughSecretProtector.Instance);
            SettingsPreferences.Apply(defaults, enabled);
            Assert.False(JsonSerializer.Serialize(defaults).Contains("EnableImmersive", StringComparison.Ordinal));
            SettingsPreferences.Apply(defaults, new AppSettings());
            Assert.False(JsonSerializer.Serialize(defaults).Contains("EnableImmersive", StringComparison.Ordinal));
        });

        Test("详情控件：新建与缺键默认按当前外观，显式偏好仍保留", () =>
        {
            Assert.Equal(39.25, new UiSettings().ControlBackgroundOpacity);
            Assert.Equal(39.25, UiSettings.DefaultControlBackgroundOpacity);
            var ui = SettingsMigration.FromJson("{\"SchemaVersion\":27,\"Ui\":{\"ControlBackgroundOpacity\":0}}",
                PassthroughSecretProtector.Instance).Ui;
            Assert.Equal(0d, ui.ControlBackgroundOpacity);
            foreach (var value in new[] { 25d, 37.5, 100d })
            {
                var stored = JsonSerializer.Serialize(new AppSettings { Ui = new UiSettings { ControlBackgroundOpacity = value } });
                Assert.Equal(value, SettingsMigration.FromJson(stored, PassthroughSecretProtector.Instance).Ui.ControlBackgroundOpacity);
            }
        });


        Test("详情卡片：旧配置缺键保留三个页面的默认顺序与可见性", () =>
        {
            var ui = SettingsMigration.FromJson("{\"SchemaVersion\":27,\"Ui\":{}}",
                PassthroughSecretProtector.Instance).Ui;
            Assert.Equal("episodes,info,seasons,cast,similar", Keys(DetailLayout.For(ui, EmbyItemType.Series)));
            Assert.Equal("episodes,info,cast", Keys(DetailLayout.For(ui, EmbyItemType.Episode)));
            Assert.Equal("info,cast,similar", Keys(DetailLayout.For(ui, EmbyItemType.Movie)));
            Assert.True(DetailLayout.For(ui, EmbyItemType.Series).All(row => row.Visible));
            Assert.Equal(UiSettings.DefaultControlBackgroundOpacity, ui.ControlBackgroundOpacity);
            Assert.Equal(UiSettings.DefaultBackdropTintOpacity, ui.BackdropTintOpacity);
            Assert.Equal(UiSettings.DefaultBackdropTintLuminosityOpacity, ui.BackdropTintLuminosityOpacity);
        });

        Test("详情外观：v28 退役背景浓度与两支效果键，旧文件不报错也不留下幽灵值", () =>
        {
            foreach (var version in new[] { 26, 27, 28 })
            {
                var ui = SettingsMigration.FromJson(
                    "{\"SchemaVersion\":" + version + ",\"Ui\":{\"BackdropOpacity\":37,\"UseGaussianBackdrop\":true,\"UseAcrylicBackdrop\":true}}",
                    PassthroughSecretProtector.Instance).Ui;
                Assert.Equal(UiSettings.DefaultBackdropTintOpacity, ui.BackdropTintOpacity);
                Assert.Equal(UiSettings.DefaultBackdropTintLuminosityOpacity, ui.BackdropTintLuminosityOpacity);
                Assert.Equal(UiSettings.DefaultControlTintOpacity, ui.ControlTintOpacity);
                Assert.Equal(UiSettings.DefaultControlTintLuminosityOpacity, ui.ControlTintLuminosityOpacity);
            }
        });

        Test("详情卡片：重复和无效键不占位，补全遗漏且不改变用户隐藏状态", () =>
        {
            DetailCardSetting[] saved =
            [
                null!, new() { Key = null! }, new() { Key = "missing" },
                new() { Key = "cast", Visible = false }, new() { Key = "cast", Visible = true },
                new() { Key = "info", Visible = false }
            ];
            var plan = DetailLayout.Plan(EmbyItemType.Series, saved);
            Assert.Equal("cast,info,episodes,seasons,similar", Keys(plan));
            Assert.False(plan[0].Visible);
            Assert.False(plan[1].Visible);
            Assert.True(plan.Skip(2).All(row => row.Visible));
            Assert.Equal("演职人员", DetailLayout.Title(plan[0].Key));
        });

        Test("详情卡片：电影忽略集列表和剧季键，不产生不可用选项", () =>
        {
            var plan = DetailLayout.Plan(EmbyItemType.Movie,
            [new() { Key = "seasons", Visible = false }, new() { Key = "similar", Visible = false }, new() { Key = "episodes" }]);
            Assert.Equal("similar,info,cast", Keys(plan));
            Assert.False(plan[0].Visible);
            Assert.True(plan.Skip(1).All(row => row.Visible));
        });

        Test("详情卡片：集页没有更多类似，存档里的旧勾选被丢掉", () =>
        {
            // 2026-11-09 用户令「Emby、飞牛、Jellyfin 的集页面统一不显示更多类似」：目录里没有这一条，
            // 于是老 settings.json 里那份勾选不占位、设置页也不再列出来 —— 集页收尾的是演职人员。
            var plan = DetailLayout.Plan(EmbyItemType.Episode,
            [
                new() { Key = "episodes" }, new() { Key = "info" },
                new() { Key = "cast" }, new() { Key = "similar", Visible = true }
            ]);
            Assert.Equal("episodes,info,cast", Keys(plan));
            Assert.True(!plan.Any(row => row.Key == DetailLayout.Similar), "集页目录里还留着更多类似");

            // 剧页和电影页不受影响：那一排还在目录里，也还听用户的勾选。
            Assert.True(DetailLayout.For(new UiSettings(), EmbyItemType.Series).Any(row => row.Key == DetailLayout.Similar),
                "剧页的更多类似跟着集页一起没了");
            Assert.True(DetailLayout.For(new UiSettings(), EmbyItemType.Movie).Any(row => row.Key == DetailLayout.Similar),
                "电影页的更多类似跟着集页一起没了");
        });

        Test("详情卡片：季页和其他页面不继承任何自定义顺序或隐藏", () =>
        {
            var ui = Customized();
            foreach (var type in new[] { EmbyItemType.Season, EmbyItemType.Person, EmbyItemType.Video, "unknown", null! })
            {
                var plan = DetailLayout.For(ui, type);
                Assert.Equal("episodes,info,seasons,cast,similar", Keys(plan));
                Assert.True(plan.All(row => row.Visible));
                Assert.Equal("episodes,info,seasons,cast,similar", Keys(DetailLayout.Plan(type, ui.SeriesCards)));
            }
        });

        Test("详情卡片：三种页面偏好独立，归一化结果不引用存档中的可变对象", () =>
        {
            var ui = Customized();
            var series = DetailLayout.For(ui, EmbyItemType.Series);
            Assert.Equal("cast,episodes,info,seasons,similar", Keys(series));
            Assert.Equal("episodes,info,cast", Keys(DetailLayout.For(ui, EmbyItemType.Episode)));
            Assert.Equal("similar,info,cast", Keys(DetailLayout.For(ui, EmbyItemType.Movie)));
            series[0].Visible = true;
            series[0].Key = "info";
            Assert.Equal("cast", ui.SeriesCards[0].Key);
            Assert.False(ui.SeriesCards[0].Visible);
        });

        Test("详情卡片：JSON null 列表和行可恢复，保存后重读保持偏好", () =>
        {
            var settings = SettingsMigration.FromJson("""
                {
                  "SchemaVersion":27,
                  "Ui": {
                    "SeriesCards":null,
                    "EpisodeCards":[null,{"Key":"cast","Visible":false},{"Key":"cast"},{"Key":"bad"}],
                    "MovieCards":[{"Key":"similar","Visible":false}],
                    "ControlBackgroundOpacity":37.5,"BackdropTintOpacity":43,"AlwaysImmersive":true
                  }
                }
                """, PassthroughSecretProtector.Instance);
            Assert.Equal("episodes,info,seasons,cast,similar", Keys(settings.Ui.SeriesCards));
            Assert.Equal("cast,episodes,info", Keys(settings.Ui.EpisodeCards));
            Assert.False(settings.Ui.EpisodeCards[0].Visible);
            var restored = SettingsMigration.FromJson(JsonSerializer.Serialize(settings), PassthroughSecretProtector.Instance);
            Assert.Equal("similar,info,cast", Keys(restored.Ui.MovieCards));
            Assert.False(restored.Ui.MovieCards[0].Visible);
            Assert.Equal(37.5, restored.Ui.ControlBackgroundOpacity);
            Assert.Equal(43d, restored.Ui.BackdropTintOpacity);
            Assert.False(JsonSerializer.Serialize(restored).Contains("AlwaysImmersive", StringComparison.Ordinal));
        });

        Test("详情染色：超界夹取、非有限值回各自出厂，零和小数原样保留", () =>
        {
            foreach (var input in new[]
            {
                -1d, 101d, 0d, 37.5, 100d,
                double.NaN, double.PositiveInfinity, double.NegativeInfinity
            })
            {
                var settings = new AppSettings
                {
                    Ui = new UiSettings
                    {
                        ControlBackgroundOpacity = input,
                        BackdropTintOpacity = input,
                        BackdropTintLuminosityOpacity = input
                    }
                };
                SettingsMigration.Normalize(settings);
                Assert.Equal(Math.Clamp(double.IsFinite(input) ? input : 0, 0, 100), settings.Ui.ControlBackgroundOpacity);
                Assert.Equal(
                    double.IsFinite(input) ? Math.Clamp(input, 0, 100) : UiSettings.DefaultBackdropTintOpacity,
                    settings.Ui.BackdropTintOpacity);
                Assert.Equal(
                    double.IsFinite(input) ? Math.Clamp(input, 0, 100) : UiSettings.DefaultBackdropTintLuminosityOpacity,
                    settings.Ui.BackdropTintLuminosityOpacity);
                _ = JsonSerializer.Serialize(settings);
            }
        });

        Test("详情偏好：备份、导入和恢复默认包含新设置且保留窗口记录", () =>
        {
            var source = new AppSettings { Ui = Customized() };
            source.Ui.ControlBackgroundOpacity = 25;
            source.Ui.BackdropTintOpacity = 60;
            source.Ui.ControlTintLuminosityOpacity = 65;
            var backup = SettingsPreferences.ToBackupDocument(source);
            var live = new AppSettings();
            live.Ui.WindowWidth = 1500;
            live.Ui.WindowHeight = 900;
            SettingsPreferences.Apply(live, backup);
            Assert.Equal("cast,episodes,info,seasons,similar", Keys(live.Ui.SeriesCards));
            Assert.False(live.Ui.SeriesCards[0].Visible);
            Assert.Equal("episodes,info,cast", Keys(live.Ui.EpisodeCards));
            Assert.Equal("similar,info,cast", Keys(live.Ui.MovieCards));
            Assert.Equal(25d, live.Ui.ControlBackgroundOpacity);
            Assert.Equal(60d, live.Ui.BackdropTintOpacity);
            Assert.Equal(65d, live.Ui.ControlTintLuminosityOpacity);
            Assert.Equal(1500d, live.Ui.WindowWidth);
            SettingsPreferences.Apply(live, new AppSettings());
            Assert.Equal("episodes,info,seasons,cast,similar", Keys(live.Ui.SeriesCards));
            Assert.True(live.Ui.SeriesCards.All(row => row.Visible));
            Assert.Equal(UiSettings.DefaultControlBackgroundOpacity, live.Ui.ControlBackgroundOpacity);
            Assert.Equal(UiSettings.DefaultBackdropTintOpacity, live.Ui.BackdropTintOpacity);
            Assert.Equal(UiSettings.DefaultControlTintLuminosityOpacity, live.Ui.ControlTintLuminosityOpacity);
            Assert.Equal(1500d, live.Ui.WindowWidth);
            Assert.Equal(900d, live.Ui.WindowHeight);
        });

        foreach (var store in new[] { false, true })
        foreach (var selected in new[] { false, true })
        foreach (var wide in new[] { false, true })
        {
            Test($"详情装饰互斥：商店={store}、艺术图={selected}、宽窗={wide}，缺图、分批到达与恢复", () =>
            {
                foreach (var backdrop in new[] { false, true, false })
                foreach (var art in new[] { false, true, false })
                {
                    var picture = DetailHero.StoreBackdropShown(store, selected, backdrop);
                    var corner = DetailHero.StoreCornerArtShown(store, selected, wide, art);
                    Assert.False(picture && corner);
                    Assert.Equal(store && !selected && backdrop, picture);
                    Assert.Equal(store && selected && wide && art, corner);
                }
            });
        }

        foreach (var band in new[] { 0d, 180, 270, 331.5, 420, 428, 480, 520, 700, 1024, 1440, 2160 })
        {
            Test($"详情正文与尾部：头高 {band}，逐像素调整视口与晚到剧照不留下旧纸面空隙", () =>
            {
                for (var viewport = 200; viewport <= 2400; viewport++)
                    Assert.Equal(Math.Max(0, viewport - band), DetailHero.BodyHeight(viewport, band));
                foreach (var width in new[] { 360d, 819, 921.5, 921.6, 1200, 1500, 2560, 360 })
                {
                    var picture = DetailHero.StoreBackdropHeight(width, band);
                    Assert.Equal(Math.Max(0, Math.Round(picture + 16 - band)),
                        DetailHero.StoreTailHeight(picture, band, DetailHero.StorePreviewGap));
                    Assert.Equal(0d, DetailHero.StoreTailHeight(0, band, DetailHero.StorePreviewGap));
                }
            });
        }
    }

    private static string Keys(IEnumerable<DetailCardSetting> rows) => string.Join(',', rows.Select(row => row.Key));

    private static UiSettings Customized() => new()
    {
        SeriesCards = [new() { Key = "cast", Visible = false }],
        EpisodeCards = [new() { Key = "seasons", Visible = false }],
        MovieCards = [new() { Key = "similar", Visible = false }]
    };
}
