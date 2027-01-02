using System.ComponentModel;
using System.Reflection;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class DetailActionReadinessTests
{
    private static void RegisterShapeTests(Assembly assembly, string root)
    {
        RegisterCornerLimitTests(assembly, root);
        RegisterMeasuredLayoutTests(assembly, root);
        Test("详情动态帧只属于本次登录的电影、剧集或季，同键重新登录也不能复用", () =>
        {
            using var original = new Fixture(assembly, root, Shape.Movie);
            using var other = new Fixture(assembly, root, Shape.Movie);
            var key = original.Vm.GetType().GetMethod("FrameKey", BindingFlags.Static | BindingFlags.NonPublic)!;
            object? Read(EmbyItem item) => key.Invoke(null, [item]);
            foreach (var name in new[] { "movie", "series", "season", "episode" })
            {
                var item = original.Transport.Catalog[name];
                var replacement = other.Transport.Catalog[name];
                Assert.Equal(item.IdentityKey, replacement.IdentityKey);
                Assert.Null(Read(item));
                item.ImageTags[EmbyImageStore.Primary] = replacement.ImageTags[EmbyImageStore.Primary] = "same";
                if (name == "episode")
                {
                    Assert.Null(Read(item));
                    continue;
                }
                var first = Read(item);
                Assert.NotNull(first);
                Assert.Equal(first, Read(item));
                Assert.NotNull(Read(replacement));
                Assert.False(Equals(first, Read(replacement)));
            }
            Assert.Equal(0, original.Transport.TotalRequests + other.Transport.TotalRequests);
        });
        Test("播放和续播：宽窄共用同一目标与命令，目标失效收起，恢复后沿用断点", () =>
        {
            foreach (var shape in Enum.GetValues<Shape>())
            {
                using var f = new Fixture(assembly, root, shape);
                Await(f.Load());
                var command = f.Get("PlayCommand");
                var original = (EmbyItem)f.Get("PlayTarget")!;
                var property = f.Vm.GetType().GetProperty("PlayTarget")!;
                var requests = f.Transport.TotalRequests;
                foreach (var seconds in new[] { 0, 21, 0, 21 })
                {
                    property.SetValue(f.Vm, null);
                    Assert.False(f.Can("PlayCommand"));
                    Assert.Equal("Collapsed", f.Get("PlayVisibility")!.ToString());
                    Assert.Equal("Collapsed", f.Get("RestartVisibility")!.ToString());
                    original.UserData = new() { PlaybackPositionTicks = TimeSpan.FromSeconds(seconds).Ticks };
                    property.SetValue(f.Vm, original);
                    foreach (var width in new[] { 1320d, 819, 360, 820, 1320 })
                    {
                        f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, width);
                        Assert.Equal("Visible", f.Get("PlayVisibility")!.ToString());
                        Assert.Equal("Visible", f.Get("RestartVisibility")!.ToString());
                        Assert.Equal(seconds > 0 ? "Visible" : "Collapsed", f.Get("ResumePlay")!.ToString());
                        Assert.Equal(seconds == 0 ? "Visible" : "Collapsed", f.Get("NotResumePlay")!.ToString());
                        Assert.Equal(seconds > 0, ((string)f.Get("PlayText")!).Contains("0:21", StringComparison.Ordinal));
                        Assert.True(ReferenceEquals(original, f.Get("PlayTarget")));
                        Assert.True(ReferenceEquals(command, f.Get("PlayCommand")) && f.Can("PlayCommand"));
                        Assert.Equal(requests, f.Transport.TotalRequests);
                    }
                }
            }
        });
        Test("详情：旧染色设置不改变商店剧照、首卡让位和播放目标，也不重读图片", () =>
        {
            foreach (var shape in Enum.GetValues<Shape>())
            {
                using var f = new Fixture(assembly, root, shape);
                foreach (var item in f.Transport.Catalog.Values) item.BackdropImageTags.Add("anonymous");
                Await(f.Load());
                // ReloadAsync 等到详情就返回。等首批图片也完成，再区分首载请求和外观刷新引发的请求。
                Until(() => f.Get("StillPending") is false, shape + " 首批图片未收尾");
                var starts = f.Vm.GetType().GetField("_artStarts", Members)!;
                var initialLoads = (int)starts.GetValue(f.Vm)!;
                Assert.True(initialLoads > 0);
                var requests = f.Transport.TotalRequests;
                var target = f.Get("PlayTarget");
                var shelf = f.Get("EpisodeShelf");
                var width = f.Vm.GetType().GetProperty("PageWidth")!;
                var refresh = f.Vm.GetType().GetMethod("RefreshAppearance", Members)!;
                foreach (var size in new[] { 1440d, 760, 360, 820, 1280, 1440 })
                {
                    width.SetValue(f.Vm, size);
                    var before = Layout();
                    foreach (var tint in new[] { 45d, 0, 100, 45 })
                    {
                        f.Ui.BackdropTintOpacity = tint;
                        f.Ui.BackdropTintLuminosityOpacity = tint;
                        refresh.Invoke(f.Vm, null);
                        Assert.Equal(before, Layout(), $"{shape} {size} {tint}");
                        Assert.Equal(tint, f.Ui.BackdropTintOpacity);
                        Assert.Equal(tint, f.Ui.BackdropTintLuminosityOpacity);
                        Assert.True(ReferenceEquals(target, f.Get("PlayTarget")));
                        Assert.True(ReferenceEquals(shelf, f.Get("EpisodeShelf")));
                        Assert.Equal(initialLoads, (int)starts.GetValue(f.Vm)!);
                        Assert.False((bool)f.Get("StillPending")!);
                        Assert.Equal(requests, f.Transport.TotalRequests);
                    }
                }

                object Layout() => (f.Get("StoreBackdropWidth"), f.Get("StoreBackdropHeight"), f.Get("StoreArtSelected"),
                    f.Get("StoreBackdropVisibility"), f.Get("StoreAmbientHeight"), f.Get("TailMinHeight"),
                    f.Get("BodyMinHeight"), f.Get("HeroHeight"), f.Get("HeroImage"));
            }
        });
        Test("详情尾部：尺寸由控件直接排版，留白不依赖封面下沿、尾部尺寸和高度回写", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Episode);
            Await(f.Load());
            var model = f.Vm.GetType();
            foreach (var retired in new[] { "TailIntrinsic", "CoverBottom", "TailMargin" })
                Assert.Null(model.GetProperty(retired, Members));
            var notices = new List<string>();
            ((INotifyPropertyChanged)f.Vm).PropertyChanged += (_, e) => notices.Add(e.PropertyName ?? "");
            model.GetProperty("PageWidth")!.SetValue(f.Vm, 360d);
            Assert.True(notices.Contains("TailSpacing") && notices.Contains("TailPanelPadding"));
            notices.Clear();
            model.GetProperty("Viewport")!.SetValue(f.Vm, 635d);
            model.GetProperty("StackRoom")!.SetValue(f.Vm, 286d);
            Assert.True(notices.Contains("BodyMinHeight") && notices.Contains("HeroHeight"));
            foreach (var name in new[] { "TailSpacing", "TailPanelPadding", "TailInset", "HeroInset", "TailMargin" })
                Assert.False(notices.Contains(name), name);
        });
        Test("详情尾部：四类条目在首载、连续缩放和恢复后只按当前宽度排版，不重读服务器", () =>
        {
            foreach (var shape in Enum.GetValues<Shape>())
            {
                using var f = new Fixture(assembly, root, shape);
                var model = f.Vm.GetType();
                var width = model.GetProperty("PageWidth")!;
                var viewport = model.GetProperty("Viewport")!;
                var stack = model.GetProperty("StackRoom")!;
                var compactFloor = DetailHero.CompactFloor;
                foreach (var loaded in new[] { false, true })
                {
                    if (loaded) Await(f.Load());
                    var target = f.Get("PlayTarget");
                    var requests = f.Transport.TotalRequests;
                    foreach (var size in new[] { 0d, 1280, compactFloor, compactFloor - 1, 360, 1440, 1200, 1280 })
                    {
                        width.SetValue(f.Vm, size);
                        var compact = shape == Shape.Episode && size > 0 && size < compactFloor;
                        var ratio = !loaded && !compact && shape == Shape.Episode
                            ? Math.Round(DetailHero.Narrow(size), 2) : 0;
                        var spacing = compact ? 8 : 12 - 6 * ratio;
                        var padding = compact ? 8 : 24 - 16 * ratio;
                        foreach (var height in new[] { 450d, 2400, 450 })
                        {
                            viewport.SetValue(f.Vm, height);
                            stack.SetValue(f.Vm, height / 3);
                            Assert.Equal(compact, (bool)f.Get("IsCompact")!, $"{shape} {size} loaded={loaded}");
                            Assert.Equal(spacing, (double)f.Get("TailSpacing")!);
                            var panel = f.Get("TailPanelPadding")!;
                            foreach (var side in new[] { "Top", "Bottom", "Left", "Right" })
                                Assert.Equal(side is "Top" or "Bottom" ? padding : 24d,
                                    (double)panel.GetType().GetProperty(side)!.GetValue(panel)!);
                            Assert.True(ReferenceEquals(target, f.Get("PlayTarget")));
                        }
                    }
                    Assert.Equal(requests, f.Transport.TotalRequests);
                }
            }
        });
        Test("简洁详情：没有背景图时回退艺术图档，有图时等待解码且不改显式偏好", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie);
            Await(f.Load());
            var notices = Watch(f, "StoreCornerArtVisibility");
            var refresh = f.Vm.GetType().GetMethod("RefreshAppearance", Members)!;
            refresh.Invoke(f.Vm, null);
            Assert.True((bool)f.Get("StoreArtSelected")!, "没有背景候选时应自动选择艺术图档");
            Assert.False(f.Ui.StoreCornerArt, "自动回退不得写入全局设置");
            Assert.Equal("Collapsed", f.Get("StoreBackdropVisibility")!.ToString());
            Assert.True(notices.Count > 0, "条目应用时没有通知右上角显示绑定");

            // 候选由元数据判断，不能等解码结果：当前夹具的匿名图片请求返回 404，
            // 但有背景标签的条目仍保持原选择，不会因图片未到而短暂切成艺术图档。
            var item = f.Transport.Catalog["movie"];
            item.BackdropImageTags.Add("pending-backdrop");
            notices.Clear();
            Await(f.Load());
            Assert.False((bool)f.Get("StoreArtSelected")!, "背景图尚未解码时不应误触发回退");
            Assert.False(f.Ui.StoreCornerArt, "检测背景候选时偏好应保持关闭");
            Assert.True(notices.Count > 0, "重新应用条目时没有通知右上角显示绑定");

            item.BackdropImageTags.Clear();
            item.ImageTags["Thumb"] = "fallback-thumb";
            Await(f.Load());
            Assert.False((bool)f.Get("StoreArtSelected")!, "缩略图是背景候选，也应保留背景图/预告档");
            item.ImageTags.Remove("Thumb");

            // 单集/季的父级背景同样属于 Hero 候选；不要在其自身无标签时误判为缺图。
            var episode = f.Transport.Catalog["episode"];
            episode.ParentBackdropItemId = "series";
            episode.ParentBackdropImageTags = ["parent-backdrop"];
            f.Reattach(episode);
            Await(f.Load());
            Assert.False((bool)f.Get("StoreArtSelected")!, "剧集继承的背景候选也应保留背景图/预告档");
            Assert.False(f.Ui.StoreCornerArt, "父级背景判断不得改写用户设置");

            // 用户明确打开艺术图时，已有背景候选也不覆盖该设置。
            f.Ui.StoreCornerArt = true;
            f.Reattach(item);
            Await(f.Load());
            Assert.True((bool)f.Get("StoreArtSelected")!, "显式艺术图设置必须优先保留");
            Assert.True(f.Ui.StoreCornerArt, "显式艺术图选择被自动逻辑改写");
        });
        Test("详情首载、读预告和商店重排保留剧集、卡片与嵌套高度通知的先后次序", () =>
        {
            using var f = TrailersFixture(assembly, root);
            var notices = new List<string>();
            ((INotifyPropertyChanged)f.Vm).PropertyChanged += (_, args) => notices.Add(args.PropertyName ?? "");
            Await(f.Load());
            const string trailer = "TrailerVisibility,TailMinHeight,TrailerButtonVisibility";
            var initial = string.Join(",", notices);
            Assert.Contains(trailer + ",FavoriteActionVisibility,CanOpenGenre", initial);
            Assert.Contains("CardLayout,EpisodeVisibility,InfoVisibility,SeasonShelfVisibility,CastVisibility,SimilarVisibility", initial);
            Assert.Contains("EpisodeListVisibility,EpisodeStripVisibility,CanPickEpisodeSeason", initial);
            Assert.Contains("ColumnPickersVisibility,VideoLineVisibility,ColumnVideoVisibility,PickersVisibility", initial);

            notices.Clear();
            Assert.Equal(1, TrailerOptions(TrailerMenu(f)).Count);
            Assert.Equal(trailer, string.Join(",", notices));

            Assert.True((bool)f.Get("StoreMode")!, "详情页应固定为商店版式");
            Invoke(f.Vm, "RefreshAppearance");
            notices.Clear();
            var room = f.Vm.GetType().GetProperty("StoreDetailsRoom", Members)!;
            room.SetValue(f.Vm, 350d);
            Assert.Equal("StoreDetailsRoom,HeroContent,StoreBackdropHeight,StoreAmbientHeight,"
                + "HeroHeight,StoreArtWashHeight,BodyMinHeight,ScrimHeight,TailMinHeight",
                string.Join(",", notices));
            notices.Clear();
            room.SetValue(f.Vm, 350d);
            Assert.Equal(0, notices.Count);
        });
        Test("详情页宽与窗口宽分别通知预告边距，整窗宽只通知内容布局，同值不重发", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie);
            Await(f.Load());
            var notices = new List<string>();
            ((INotifyPropertyChanged)f.Vm).PropertyChanged += (_, args) => notices.Add(args.PropertyName ?? "");
            foreach (var name in new[] { "PageWidth", "WindowWidth", "FullWindowWidth" })
            {
                var property = f.Vm.GetType().GetProperty(name)!;
                foreach (var width in new[] { 1217d, 709d })
                {
                    notices.Clear();
                    property.SetValue(f.Vm, width);
                    var direct = notices.SkipWhile(value => value != name).ToList();
                    Assert.Equal(name == "FullWindowWidth" ? 0 : 1, direct.Count(value => value == "StorePreviewMargin"), name);
                    Assert.Equal(1, direct.Count(value => value == "StoreArtMargin"), name);
                    foreach (var height in new[] { "StoreAmbientHeight", "StoreBackdropHeight" })
                        Assert.Equal(name == "FullWindowWidth" ? 0 : 1, direct.Count(value => value == height), name);
                    notices.Clear();
                    property.SetValue(f.Vm, width);
                    Assert.Equal(0, notices.Count, name);
                }
            }
        });
        Test("详情在首载与切换外观时保持封面、背景和卡片的通知顺序", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie);
            var notices = new List<string>();
            ((INotifyPropertyChanged)f.Vm).PropertyChanged += (_, args) => notices.Add(args.PropertyName ?? "");
            Await(f.Load());
            CheckGroups();
            Assert.True((bool)f.Get("StoreMode")!, "详情页固定商店版式");
            notices.Clear();
            f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);
            CheckGroups();
            Assert.True((bool)f.Get("StoreMode")!);

            void CheckGroups()
            {
                var received = string.Join(",", notices);
                Assert.Contains("IsCompact,StillVisibility,CoverPlayVisibility,CoverShadeVisibility", received);
                Assert.Contains("StoreBackdropVisibility,StoreCornerArtVisibility,StoreArtHeight,StoreArtWidth,StoreArtMargin,StoreArtWashHeight", received);
                Assert.Contains("HeroCardShown,ScrimVisibility", received);
                Assert.False(notices.Any(name => name is "HeroCardVisibility" or "HeroPlainVisibility" or "HeroColumnHeight"));
            }
        });
        Test("商店操作块：四类页面宽窄常驻并使用已看文字列", () =>
        {
            foreach (var shape in new[] { Shape.Movie, Shape.Series, Shape.Season, Shape.Episode })
            {
                using var f = new Fixture(assembly, root, shape);
                Await(f.Load());
                var refresh = f.Vm.GetType().GetMethod("RefreshAppearance", Members)!;
                refresh.Invoke(f.Vm, null);
                foreach (var width in new[] { 1240d, 1024d, 760d, 360d })
                {
                    f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, width);
                    Assert.Equal("Visible", f.Get("StoreCoverActionsVisibility")!.ToString());
                    Assert.Equal("Collapsed", f.Get("ColumnWatchedLabelsVisibility")!.ToString());
                    foreach (var retired in new[] { "CompactVisibility", "ColumnActionsVisibility", "WideProgressVisibility" })
                        Assert.Null(f.Vm.GetType().GetProperty(retired, Members));
                    if (shape == Shape.Episode)
                        Assert.Equal(width < DetailHero.CompactFloor, (bool)f.Get("IsCompact")!, "单集背景紧凑判定不应被按钮行改变");
                }
                var notices = new List<string>();
                ((INotifyPropertyChanged)f.Vm).PropertyChanged += (_, args) => notices.Add(args.PropertyName ?? "");
                refresh.Invoke(f.Vm, null);
                Assert.Equal("Visible", f.Get("StoreCoverActionsVisibility")!.ToString());
                Assert.Equal("Collapsed", f.Get("ColumnWatchedLabelsVisibility")!.ToString());
                Assert.True(notices.Contains("StoreCoverActionsVisibility"), "外观刷新未通知封面操作块");
                // 已看文字列只依赖条目类型。换肤不改变它，重新加载条目时才要重新通知。
                Assert.False(notices.Contains("ColumnWatchedLabelsVisibility"));
                notices.Clear();
                Await(f.Load());
                Assert.True(notices.Contains("ColumnWatchedLabelsVisibility"));
            }
        });
        Test("商店模式：四类详情独立装饰背景，不增加正文占位，宽度与模式变化通知绑定", () =>
        {
            foreach (var shape in new[] { Shape.Movie, Shape.Series, Shape.Season, Shape.Episode })
            {
                using var f = new Fixture(assembly, root, shape);
                Await(f.Load());
                var target = f.Get("PlayTarget");
                var shelf = f.Get("EpisodeShelf");
                var notices = new List<string>();
                ((INotifyPropertyChanged)f.Vm).PropertyChanged += (_, args) => notices.Add(args.PropertyName ?? "");
                f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);
                Assert.True((bool)f.Get("StoreMode")!);
                Assert.Null(f.Vm.GetType().GetProperty("HeroCardVisibility", Members));
                Assert.Equal(180d, (double)f.Get("StillWidth")!);
                Assert.Equal(270d, (double)f.Get("StillHeight")!);
                Assert.Null(f.Vm.GetType().GetProperty("BackdropShown", Members));
                Assert.Equal("Collapsed", f.Get("StoreBackdropVisibility")!.ToString(), "无图时不得留下背景层");
                Assert.Equal("Collapsed", f.Get("StoreCornerArtVisibility")!.ToString(), "没选艺术图／没有艺术图时那一角收着");
                Assert.Null(f.Vm.GetType().GetProperty("CornerVisibility", Members));
                Assert.Equal(0d, (double)f.Get("TailMinHeight")!);
                Assert.Null(f.Vm.GetType().GetProperty("PaperMinHeight", Members));
                foreach (var name in new[] { "StoreBackdropVisibility", "StoreCornerArtVisibility", "StoreBackdropHeight", "StoreTextWidth", "StoreHeroWidth", "StoreArtMargin", "HeroContent" })
                    Assert.True(notices.Contains(name), "外观刷新缺少通知：" + name);
                foreach (var width in new[] { 360d, 760d, 921d, 921.6d, 922d, 1023d, 1024d, 1025d, 1072d, 1200d, 2400d, 760d })
                {
                    notices.Clear();
                    f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, width);
                    // 间距按整扇窗口（含侧栏）判；夹具没有侧栏，整窗宽与内容区宽取同一个数。
                    f.Vm.GetType().GetProperty("FullWindowWidth")!.SetValue(f.Vm, width);
                    var height = (double)f.Get("StoreBackdropHeight")!;
                    Assert.Equal(DetailHero.StoreBackdropHeight(width, (double)f.Get("HeroHeight")!), height);
                    // 2026-12-03 用户令「收窄窗口时，背景图下方的渐变太亮了」：环境底跟剧照盒同高，
                    // 不再按这一格内容撑高（1200/2400 这类宽档会因此比旧值矮）。
                    Assert.Equal(height, (double)f.Get("StoreAmbientHeight")!);
                    Assert.Equal(DetailHero.StoreBackdropWidth(width), (double)f.Get("StoreBackdropWidth")!);
                    Assert.True((double)f.Get("StillWidth")! > 0 && (double)f.Get("StillHeight")! > 0,
                        "商店窄窗仍把封面尺寸归零：" + shape);
                    Assert.True(notices.Contains("StoreBackdropHeight"));
                    var previewWidth = Math.Min(640, width * 0.46);
                    // 2026-11-17 用户令「窗口宽度大于 1500 时卡片和窗口的间距自动切换为 170，窗口大于 2250
                    // 时拉宽窗口不直接切换间距，而是跟随窗口大小调整」：内容列再按目标间距收窄一份。
                    var gutter = DetailHero.CardWindowGutter(width, DetailHero.StorePageInset(width));
                    // b0657d6（2026-11-24）：整列卡片自然宽超过 1860 时，两侧平分超出部分；未超限仍为 0。
                    // 独立按产品上限算期望，不能漏掉这一笔，也不读取视图模型的 ContentGutterWidth。
                    var naturalCardWidth = width - 2 * (DetailHero.StorePageInset(width) + gutter);
                    gutter += Math.Max(0, (naturalCardWidth - 1860d) / 2);
                    var contentWidth = width - (2 * gutter);
                    var leftWidth = Math.Max(0, width - 2 * (DetailHero.StorePageInset(width) + gutter)
                        - (width >= DetailHero.StoreWideFloor ? previewWidth + 28 : 0));
                    var stillWidth = (double)f.Get("StillWidth")!;
                    // 2026-11-16「位置不够时不要裁切，直接压在背景图上」：让位之后放不下内容时，
                    // 片名栏撑到 StoreTextFloor，头图那一行跟着长；超出部分压在右侧剧照上。
                    Assert.Equal(DetailHero.StoreTextColumn(contentWidth, leftWidth, stillWidth, 22), (double)f.Get("StoreTextWidth")!);
                    Assert.Equal(DetailHero.StoreHeroColumn(contentWidth, leftWidth, stillWidth, 22), (double)f.Get("StoreHeroWidth")!);
                    if (width == 2400d)
                    {
                        // 自然卡片宽 1934.1935 → 1860，每侧总边距 270；再让出预览 640 + 28、封面 180 + 两道路距 44。
                        Assert.True(Math.Abs(naturalCardWidth - 1934.1935483870968d) < 1e-6);
                        Assert.Equal(990d, (double)f.Get("StoreTextWidth")!);
                        Assert.Equal(1214d, (double)f.Get("StoreHeroWidth")!);
                    }
                    // 2026-11-17 用户令「高度要和左边的封面一样高，右边边缘不能超过下面的卡片」：艺术图
                    // 高跟封面一致、宽按图自己的比例（夹具没有图，按 16:9 兜底），上沿与封面同线、右沿贴内容右沿。
                    Assert.Equal(stillWidth > 0 ? (double)f.Get("StillHeight")! : 0d, (double)f.Get("StoreArtHeight")!);
                    Assert.Equal(480d, (double)f.Get("StoreArtWidth")!);
                    var storeArtMargin = f.Get("StoreArtMargin")!;
                    var marginType = storeArtMargin.GetType();
                    Assert.Equal(DetailHero.StoreHeroInsetTop(width),
                        (double)marginType.GetProperty("Top")!.GetValue(storeArtMargin)!);
                    Assert.Equal(DetailHero.StorePageInset(width) + gutter,
                        (double)marginType.GetProperty("Right")!.GetValue(storeArtMargin)!);
                    // 2026-11-17 用户令「面积不够大，要到卡片上方」：纯色底高＝头图 + 尾部那道 2 + 纸面 14 上留白。
                    var tailInset = f.Get("TailInset")!;
                    var sheetPadding = f.Get("SheetPadding")!;
                    Assert.Equal((double)f.Get("HeroHeight")!
                            + (double)tailInset.GetType().GetProperty("Top")!.GetValue(tailInset)!
                            + (double)sheetPadding.GetType().GetProperty("Top")!.GetValue(sheetPadding)!,
                        (double)f.Get("StoreArtWashHeight")!);
                    Assert.True(notices.Contains("StoreContentWidth"));
                    Assert.True(notices.Contains("StoreHeroWidth"));
                }
                notices.Clear();
                f.Vm.GetType().GetProperty("StoreDetailsRoom", Members)!.SetValue(f.Vm, 700d);
                Assert.True(notices.Contains("StoreBackdropHeight"), "详情晚到变高没有通知亚克力区域");
                Assert.True(notices.Contains("StoreArtWashHeight"), "详情晚到变高没有通知纯色底");
                Assert.Equal((double)f.Get("HeroHeight")!, (double)f.Get("StoreBackdropHeight")!);
                // 2026-11-17 用户令「商店模式新增去掉背景图、渐变，右上角改为显示艺术图的功能」：设置那一格
                // 翻了之后，两格显隐都要重算并通知 —— 这一份夹具没有图，两格都收着。
                notices.Clear();
                f.Ui.StoreCornerArt = true;
                f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);
                Assert.Equal("Collapsed", f.Get("StoreBackdropVisibility")!.ToString());
                Assert.Equal("Collapsed", f.Get("StoreCornerArtVisibility")!.ToString());
                Assert.True(notices.Contains("StoreBackdropVisibility"), "选艺术图没有通知背景层重算");
                Assert.True(notices.Contains("StoreCornerArtVisibility"), "选艺术图没有通知艺术图那一角重算");
                f.Ui.StoreCornerArt = false;
                f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);
                Assert.True((bool)f.Get("StoreMode")!);
                Assert.True(ReferenceEquals(target, f.Get("PlayTarget")));
                Assert.True(ReferenceEquals(shelf, f.Get("EpisodeShelf")));
            }
        });

        Test("详情整列收窄：窗口过 1500 后 170，2K 最大化 2560 时 300", () =>
        {
            // 2026-11-17 用户令「订阅详情页的卡片和媒体详情页的卡片：窗口宽度大于 1500 时卡片和窗口的间距
            // 自动切换为 170，窗口大于 2250 时拉宽窗口不直接切换间距，而是跟随窗口大小调整」；
            // 2026-11-18 补「窗口最宽时卡片和侧边栏的间距为 300」。
            using var f = new Fixture(assembly, root, Shape.Movie);
            Await(f.Load());
            double Left(string name)
            {
                var inset = f.Get(name)!;
                return (double)inset.GetType().GetProperty("Left")!.GetValue(inset)!;
            }
            void Resize(double width)
            {
                f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, width);
                f.Vm.GetType().GetProperty("WindowWidth")!.SetValue(f.Vm, width);
                // 夹具没有侧栏：整窗宽与内容区宽取同一个数。
                f.Vm.GetType().GetProperty("FullWindowWidth")!.SetValue(f.Vm, width);
            }
            void Refresh() => f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);

            Refresh();
            Resize(1240d);
            Assert.Equal(DetailHero.StorePageInset(1240d), Left("HeroInset"));
            Assert.Equal(DetailHero.StorePageInset(1240d), Left("SheetPadding") + 10);
            Resize(1600d);
            Assert.Equal(170d, Left("HeroInset"));
            Assert.Equal(170d, Left("SheetPadding") + 10);
            Assert.True(Math.Abs(Left("TailInset") + 24 - 170d) < 1e-6, "尾部没有跟头部、卡片一起收窄");
            Resize(2560d);
            Assert.Equal(300d, DetailHero.CardWindowGap(2560d));
            // 2026-11-24 用户令「媒体详情页和订阅详情页的卡片最大宽度，要和主页轮播图的最大宽度一致」：
            // 自然宽 1960 过了 1860 的上限，两侧各再收 50，卡片停在 1860 —— 与主页轮播同一条左右边界。
            var gap = DetailHero.CardWindowGap(2560d)
                + DetailHero.StoreCardCapGutter(2560d, DetailHero.StorePageInset(2560d), 2560d);
            Assert.Equal(350d, gap);
            Assert.Equal(DetailHero.StoreCardMaxWidth, 2560d - (2 * gap));
            Assert.True(Math.Abs(Left("HeroInset") - gap) < 1e-6);
            Assert.True(Math.Abs(Left("SheetPadding") + 10 - gap) < 1e-6);
            Assert.True(Math.Abs(Left("TailInset") + 24 - gap) < 1e-6);

            // 4K 一类：两侧一起收，卡片仍是 1860、在页里居中。
            Resize(3840d);
            Assert.Equal(1860d, 3840d - (2 * Left("HeroInset")));
        });
        Test("商店封面：按右栏徽标到播放键下沿实测放大，不足兜底不缩", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie);
            Await(f.Load());
            f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);
            f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, 1240d);

            // 还没量到：仍是原来的 180×270 兜底盒。
            Assert.Equal(180d, (double)f.Get("StillWidth")!);
            Assert.Equal(270d, (double)f.Get("StillHeight")!);

            // 视图量到「徽标上沿到主播放键下沿」307：封面跟着长，没图时按 180:270 同形。
            var room = f.Vm.GetType().GetProperty("StoreCoverRoom", Members)!;
            room.SetValue(f.Vm, 307d);
            Assert.Equal(307d, (double)f.Get("StillHeight")!);
            Assert.Equal(205d, (double)f.Get("StillWidth")!);

            // 不足兜底的高不缩，仍是 180×270。
            room.SetValue(f.Vm, 200d);
            Assert.Equal(270d, (double)f.Get("StillHeight")!);
            Assert.Equal(180d, (double)f.Get("StillWidth")!);
        });
        Test("商店窄列：等待封面时预留一行，缺图收起，恢复并排后不叠加高度", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Episode);
            Await(f.Load());
            var type = f.Vm.GetType();
            type.GetProperty("PageWidth")!.SetValue(f.Vm, 360d);
            type.GetProperty("StackRoom")!.SetValue(f.Vm, 292d);
            type.GetProperty("StoreDetailsRoom", Members)!.SetValue(f.Vm, 160d);
            var pending = type.GetProperty("StillPending")!;
            pending.SetValue(f.Vm, true);
            Assert.Equal(296d, (double)f.Get("StoreTextWidth")!);
            Assert.Equal(292d + 270 + DetailHero.StorePreviewGap + 160, (double)f.Get("HeroContent")!);
            pending.SetValue(f.Vm, false);
            Assert.Equal(292d + 160, (double)f.Get("HeroContent")!);
            pending.SetValue(f.Vm, true);
            type.GetProperty("PageWidth")!.SetValue(f.Vm, 760d);
            Assert.Equal(292d + 160, (double)f.Get("HeroContent")!);
        });
        Test("商店间距：带高回到内容本身，首卡离头部末沿只留 StorePreviewGap", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Episode);
            Await(f.Load());
            f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);
            f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, 1240d);
            f.Vm.GetType().GetProperty("StackRoom")!.SetValue(f.Vm, 200d);
            f.Vm.GetType().GetProperty("StoreDetailsRoom", Members)!.SetValue(f.Vm, 160d);
            // 没有封面图时商店档按 180×270 的兜底尺寸摆着；带高取两栏里高的那个，不多留「封面下常驻行」的 52。
            var still = (double)f.Get("StillHeight")!;
            Assert.Equal(270d, still);
            Assert.Equal(Math.Max(200d, still) + 160d, (double)f.Get("HeroContent")!);
            var padding = f.Get("SheetPadding")!;
            var top = (double)padding.GetType().GetProperty("Top")!.GetValue(padding)!;
            var left = (double)padding.GetType().GetProperty("Left")!.GetValue(padding)!;
            // 尾部的 TailInset 上留白还有 2，两者合起来是 StorePreviewGap 那 16。
            Assert.Equal(DetailHero.StorePreviewGap - 2, top);
            Assert.Equal(DetailHero.StorePageInset(1240d) - 10, left);
        });
        foreach (var version in new[] { "10.10.7", "12.4.0" })
        {
            Test($"Jellyfin {version} 剧情：详情返回和刷新保留预览已测得的两行截断状态", () =>
            {
                var overview = string.Concat(Enumerable.Repeat("这是一段超过两行的剧情简介。", 20));
                foreach (var shape in new[] { Shape.Movie, Shape.Series, Shape.Season, Shape.Episode })
                {
                    using var f = new Fixture(assembly, root, shape, kind: MediaServerKind.Jellyfin, version: version);
                    f.Seed.Overview = overview;
                    f.Transport.HoldDetail = true;
                    var load = f.Load();
                    f.Transport.WaitForDetail();
                    Assert.Equal(overview, f.Get("Overview"));
                    // 模拟预览排版时唯一一次 IsTextTrimmedChanged，详情回填后仍是两行省略。
                    f.Vm.GetType().GetProperty("OverviewTrimmed")!.SetValue(f.Vm, true);
                    f.Transport.DetailRelease.TrySetResult(true);
                    Await(load);
                    Assert.True((bool)f.Get("IsReady")!);
                    Assert.True((bool)f.Get("OverviewTrimmed")!, $"{shape} 同文回填丢失全文提示");

                    f.Transport.Catalog[f.Seed.Id].Overview = overview + "更新结尾。";
                    Await(f.Load());
                    Assert.Equal(overview + "更新结尾。", f.Get("Overview"));
                    Assert.True((bool)f.Get("OverviewTrimmed")!, $"{shape} 刷新长文丢失全文提示");
                }
            });
        }

        Test("商店剧情与剩余时间：固定两行提示，宽窄一致", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie);
            Await(f.Load());
            f.Vm.GetType().GetProperty("Expanded")!.SetValue(f.Vm, true);
            f.Vm.GetType().GetProperty("OverviewTrimmed")!.SetValue(f.Vm, true);
            f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);
            Assert.Equal(2, (int)f.Get("OverviewMaxLines")!);
            Assert.Equal("CharacterEllipsis", f.Get("OverviewTrimming")!.ToString());
            Assert.Equal("Collapsed", f.Get("ReadMoreVisibility")!.ToString());
            foreach (var retired in new[] { "RemainingTimeVisibility", "ResumeVisibility", "ResumeRemain", "ProgressValue" })
                Assert.Null(f.Vm.GetType().GetProperty(retired, Members));
            foreach (var width in new[] { 1240d, 760d, 360d, 1240d })
            {
                f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, width);
                Assert.Equal(2, (int)f.Get("OverviewMaxLines")!);
                Assert.Equal("Collapsed", f.Get("ReadMoreVisibility")!.ToString());
            }
            f.Vm.GetType().GetProperty("Overview")!.SetValue(f.Vm, "");
            Assert.Equal("Collapsed", f.Get("ReadMoreVisibility")!.ToString(), "空剧情不受旧裁切状态影响");
        });

        Test("P4 详情布局：请求在途跨真实断点，完整主体到达保留最新宽高和集合", () =>
        {
            foreach (var shape in new[] { Shape.Movie, Shape.Series, Shape.Season, Shape.Episode })
            {
                using var f = new Fixture(assembly, root, shape);
                f.Transport.HoldDetail = true;
                var load = f.Load();
                f.Transport.WaitForDetail();
                var shelf = f.Get("EpisodeShelf");
                var notices = new List<string>();
                ((INotifyPropertyChanged)f.Vm).PropertyChanged += (_, args) => notices.Add(args.PropertyName ?? "");
                foreach (var width in new[] { 600d, 760d, 819d, 820d, 821d, 1100d, 1280d, 819d, 821d })
                {
                    notices.Clear();
                    f.Vm.GetType().GetProperty("Viewport")!.SetValue(f.Vm, 560d);
                    f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, width);
                    Assert.Equal(shape == Shape.Episode && width < DetailHero.CompactFloor, (bool)f.Get("IsCompact")!, $"{shape} 在途宽 {width}");
                    Assert.Equal(width, (double)f.Get("HeroLayoutWidth")!);
                    foreach (var name in new[] { "IsCompact", "HeroLayoutWidth", "StoreCoverActionsVisibility", "ColumnPickersVisibility", "PickersVisibility" })
                        Assert.True(notices.Contains(name), "在途宽窄切换未通知：" + name);
                }
                f.Transport.DetailRelease.TrySetResult(true);
                Await(load);
                Assert.Equal(821d, (double)f.Get("PageWidth")!);
                Assert.Equal(560d, (double)f.Get("Viewport")!);
                Assert.False((bool)f.Get("IsCompact")!);
                Assert.True(ReferenceEquals(shelf, f.Get("EpisodeShelf")), "布局变化重建集带");
            }
        });

        Test("详情商店版式：宽窗保持卡面，窄窗电影剧季不收紧凑", () =>
        {
            foreach (var shape in new[] { Shape.Movie, Shape.Series, Shape.Season })
            {
                using var f = new Fixture(assembly, root, shape);
                foreach (var item in f.Transport.Catalog.Values) item.BackdropImageTags.Add("fixture");
                Await(f.Load());
                void Set(string name, object value) => f.Vm.GetType().GetProperty(name)!.SetValue(f.Vm, value);
                void Refresh() => f.Vm.GetType().GetMethod("RefreshAppearance", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(f.Vm, null);
                Set("PageWidth", 1200d);
                foreach (var height in new[] { 620d, 1120d, 2000d })
                {
                    Set("Viewport", height);
                    Refresh();
                    Assert.True((bool)f.Get("StoreMode")!, "详情页固定商店版式");
                    Assert.Null(f.Vm.GetType().GetProperty("BackdropShown", Members));
                    Assert.False((bool)f.Get("IsCompact")!);
                }
                Set("PageWidth", 760d);
                Assert.False((bool)f.Get("IsCompact")!);
                Assert.Null(f.Vm.GetType().GetProperty("BackdropShown", Members));
                Assert.True((bool)f.Get("HeroCardShown")!);
            }
        });

        Test("商店版式：电影剧季同页外观刷新保持卡面与播放目标", () =>
        {
            foreach (var shape in new[] { Shape.Movie, Shape.Series, Shape.Season })
            {
                using var f = new Fixture(assembly, root, shape);
                foreach (var item in f.Transport.Catalog.Values) item.BackdropImageTags.Add("fixture");
                Await(f.Load());
                void Set(string name, object value) => f.Vm.GetType().GetProperty(name)!.SetValue(f.Vm, value);
                void Refresh() => f.Vm.GetType().GetMethod("RefreshAppearance", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(f.Vm, null);
                Assert.Null(f.Ui.GetType().GetProperty("EnableImmersive"));
                Set("PageWidth", 1200d);
                Set("Viewport", 2000d);
                Refresh();
                var target = f.Get("PlayTarget");
                var notices = new List<string>();
                ((INotifyPropertyChanged)f.Vm).PropertyChanged += (_, args) => notices.Add(args.PropertyName ?? "");
                Assert.True((bool)f.Get("StoreMode")!);
                Refresh();
                Assert.Null(f.Vm.GetType().GetProperty("BackdropShown", Members));
                Assert.True((bool)f.Get("HeroCardShown")!);
                Assert.Equal("Collapsed", f.Get("ScrimVisibility")!.ToString());
                Assert.Equal(0d, (double)f.Get("TailMinHeight")!);
                foreach (var name in new[] { "HeroCardShown", "ScrimVisibility", "HeroInset", "TailInset", "TailSpacing", "TailPanelPadding", "HeroHeight", "SheetPadding", "ColumnVideoVisibility", "ColumnPickersVisibility" })
                    Assert.True(notices.Contains(name), "同页外观刷新没有通知：" + name);
                Assert.False(notices.Contains("TailMargin"), "不应再通知已经固定的尾部外边距");
                Assert.True(ReferenceEquals(target, f.Get("PlayTarget")), "外观刷新改变播放目标");
                Set("PageWidth", 760d);
                Assert.Null(f.Vm.GetType().GetProperty("BackdropShown", Members));
                Assert.True((bool)f.Get("HeroCardShown")!, "商店版式窄窗继续使用卡面");
                Assert.False((bool)f.Get("IsCompact")!);
                Set("PageWidth", 1200d);
                Assert.True((bool)f.Get("HeroCardShown")!);
            }
        });

        Test("详情封面：四类页面统一商店封面并保留原图比例", () =>
        {
            foreach (var shape in new[] { Shape.Movie, Shape.Series, Shape.Season, Shape.Episode })
            {
                using var f = new Fixture(assembly, root, shape);
                Await(f.Load());
                f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, 1200d);
                f.Vm.GetType().GetField("_stillPixels", Members)!.SetValue(f.Vm, (400, 600));
                f.Vm.GetType().GetMethod("FitStill", Members)!.Invoke(f.Vm, null);
                Assert.Equal(180d, (double)f.Get("StillWidth")!);
                Assert.Equal(270d, (double)f.Get("StillHeight")!);
            }
        });

        Test("商店模式：跨窄窗断点保留封面与双栏操作", () =>
        {
            foreach (var shape in new[] { Shape.Movie, Shape.Series, Shape.Season })
            {
                using var f = new Fixture(assembly, root, shape);
                Await(f.Load());
                f.Vm.GetType().GetField("_stillPixels", Members)!.SetValue(f.Vm, (400, 600));
                void Refresh() => f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);
                var notices = new List<string>();
                ((INotifyPropertyChanged)f.Vm).PropertyChanged += (_, args) => notices.Add(args.PropertyName ?? "");
                foreach (var width in new[] { 600d, 760d, 819d, 820d, 1200d })
                {
                    f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, width);
                    notices.Clear();
                    Refresh();
                    Assert.False((bool)f.Get("IsCompact")!);
                    Assert.True((bool)f.Get("HeroCardShown")!);
                    Assert.Equal(180d, (double)f.Get("StillWidth")!);
                    Assert.Equal(270d, (double)f.Get("StillHeight")!);
                    Assert.Equal("Visible", f.Get("StoreCoverActionsVisibility")!.ToString());
                    Assert.False(notices.Any(name => name is "CompactVisibility" or "ColumnActionsVisibility" or "WideProgressVisibility"));
                    foreach (var name in new[] { "IsCompact", "StillVisibility", "StoreCoverActionsVisibility", "StoreCornerArtVisibility", "ColumnPickersVisibility", "PickersVisibility" })
                        Assert.True(notices.Contains(name), "外观刷新缺少通知：" + name);
                }
            }
        });

        Test("商店模式：主体更正为单集时重新通知紧凑布局并保留封面", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie);
            f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, 760d);
            Await(f.Load());
            f.Vm.GetType().GetField("_stillPixels", Members)!.SetValue(f.Vm, (400, 600));
            f.Vm.GetType().GetMethod("FitStill", Members)!.Invoke(f.Vm, null);
            var notices = new List<string>();
            ((INotifyPropertyChanged)f.Vm).PropertyChanged += (_, args) => notices.Add(args.PropertyName ?? "");
            f.Seed.Type = EmbyItemType.Episode;
            Await(f.Load());
            Assert.True((bool)f.Get("IsCompact")!);
            Assert.Equal(270d, (double)f.Get("StillHeight")!);
            foreach (var name in new[] { "IsCompact", "StoreCoverActionsVisibility", "StillVisibility" })
                Assert.True(notices.Contains(name), "类型更正缺少布局通知：" + name);
        });

        Test("单集商店版式：宽窗卡面，窄窗切换紧凑并保留本集状态", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Episode);
            foreach (var item in f.Transport.Catalog.Values) item.BackdropImageTags.Add("fixture");
            Await(f.Load());
            void Set(string name, object value) => f.Vm.GetType().GetProperty(name)!.SetValue(f.Vm, value);
            void Refresh() => f.Vm.GetType().GetMethod("RefreshAppearance", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(f.Vm, null);
            Set("PageWidth", 1200d);
            Set("Viewport", 900d);
            Refresh();
            var target = f.Get("PlayTarget");
            var subline = f.Get("Subline");
            var shelf = f.Get("EpisodeShelf");
            Assert.True((bool)f.Get("StoreMode")!);
            Assert.Null(f.Vm.GetType().GetProperty("BackdropShown", Members));
            Assert.True((bool)f.Get("HeroCardShown")!);
            Assert.Null(f.Vm.GetType().GetProperty("ShowShelfLines", Members));
            Assert.Equal(180d, (double)f.Get("StillWidth")!);
            Assert.Equal(270d, (double)f.Get("StillHeight")!);
            foreach (var fixedLayout in new[] { "CoverAlignment", "HeroContentAlignment", "CornerVisibility", "CardTailGapHeight" })
                Assert.Null(f.Vm.GetType().GetProperty(fixedLayout, Members));
            var notices = new List<string>();
            ((INotifyPropertyChanged)f.Vm).PropertyChanged += (_, args) => notices.Add(args.PropertyName ?? "");
            Refresh();
            Assert.Equal("Visible", f.Get("StoreCoverActionsVisibility")!.ToString());
            Assert.True(f.Can("PlayCommand"));
            foreach (var name in new[] { "IsCompact", "StoreCoverActionsVisibility", "ColumnPickersVisibility" })
                Assert.True(notices.Contains(name), "外观刷新缺少通知：" + name);
            Set("PageWidth", 760d);
            Assert.True((bool)f.Get("IsCompact")!, "单集窄窗应切换紧凑版式");
            Assert.False((bool)f.Get("HeroCardShown")!);
            Assert.Null(f.Vm.GetType().GetProperty("BackdropShown", Members));
            Assert.Equal(180d, (double)f.Get("StillWidth")!);
            foreach (var width in new[] { 820d, 819d, 1200d }) Set("PageWidth", width);
            Assert.True((bool)f.Get("HeroCardShown")!);
            Assert.Equal(270d, (double)f.Get("StillHeight")!);
            Assert.True(ReferenceEquals(target, f.Get("PlayTarget")), "外观刷新不得换播放目标");
            Assert.Equal(subline, f.Get("Subline"));
            Assert.True(ReferenceEquals(shelf, f.Get("EpisodeShelf")), "外观刷新不得重建集列表");
        });

        Test("无图单集商店版式保留卡面", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Episode);
            Await(f.Load());
            f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, 1200d);
            f.Vm.GetType().GetMethod("RefreshAppearance", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(f.Vm, null);
            Assert.True((bool)f.Get("StoreMode")!);
            Assert.Null(f.Vm.GetType().GetProperty("BackdropShown", Members));
            Assert.True((bool)f.Get("HeroCardShown")!);
            Assert.Equal("Collapsed", f.Get("StoreBackdropVisibility")!.ToString());
            Assert.Equal("Collapsed", f.Get("StoreCornerArtVisibility")!.ToString());
            Assert.Equal(180d, (double)f.Get("StillWidth")!);
            Assert.Equal(270d, (double)f.Get("StillHeight")!);
        });

        foreach (var shape in new[] { Shape.Movie, Shape.Series, Shape.Season })
            Test($"详情 {shape} 商店版式：无图卡面，不启用整屏背景", () =>
            {
                using var f = new Fixture(assembly, root, shape);
                Await(f.Load());
                f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, 1200d);
                Assert.Null(f.Vm.GetType().GetProperty("HeroArt", Members));
                f.Vm.GetType().GetMethod("RefreshAppearance", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(f.Vm, null);
                Assert.True((bool)f.Get("StoreMode")!);
                Assert.Null(f.Vm.GetType().GetProperty("BackdropShown", Members));
                Assert.True((bool)f.Get("HeroCardShown")!);
            });
        Test("商店详情顶部留白：宽版式 StoreHeroTop，窄档与左右留白同值", () =>
        {
            foreach (var shape in new[] { Shape.Movie, Shape.Series, Shape.Season, Shape.Episode })
            {
                using var f = new Fixture(assembly, root, shape);
                foreach (var item in f.Transport.Catalog.Values) item.BackdropImageTags.Add("fixture");
                Await(f.Load());
                double Top()
                {
                    var inset = f.Get("HeroInset")!;
                    return (double)inset.GetType().GetProperty("Top")!.GetValue(inset)!;
                }
                void Refresh() => f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);
                // 2026-11-17 用户令「窄窗口出现亚克力背景时候左边跟上面的间距要一致」：宽版式仍是
                // StoreHeroTop，窄档（亚克力那一档）等于 StorePageInset。
                foreach (var width in new[] { 1200d, 360d })
                {
                    f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, width);
                    Refresh();
                    Assert.Equal(DetailHero.StoreHeroInsetTop(width), Top(),
                        shape + " 商店详情顶部留白不对");
                    if (width < DetailHero.StoreWideFloor)
                        Assert.Equal(DetailHero.StorePageInset(width), Top(),
                            shape + " 窄档顶部留白没有和左右留白同值");
                    else
                        Assert.Equal(DetailHero.StoreHeroTop, Top(), shape + " 宽版式顶部留白被窄档改动");
                }
            }
        });
        Test("单集唯一音轨固定显示并保留视频读数", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Episode);
            var source = f.Transport.Catalog["episode"].MediaSources[0];
            source.MediaStreams = [new() { Type = "Audio", Index = 1, Codec = "aac" }];
            source.Container = "mkv";
            Await(f.Load());
            f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, 1200d);
            Assert.Equal("Visible", f.Get("AudioVisibility")!.ToString());
            Assert.Equal("Visible", f.Get("ColumnPickersVisibility")!.ToString());
            Assert.Equal("Visible", f.Get("ColumnVideoVisibility")!.ToString());
        });



        foreach (var shape in new[] { Shape.Movie, Shape.Series, Shape.Season, Shape.Episode })
            Test($"详情 {shape} 零条、唯一与多条音轨固定显示，宽窄文件栏跟播放目标", () =>
            {
                using var f = new Fixture(assembly, root, shape);
                Await(f.Load());
                var source = f.Transport.Catalog[shape == Shape.Movie ? "movie" : "episode"].MediaSources[0];
                foreach (var count in new[] { 0, 1, 2, 0 })
                {
                    source.MediaStreams = Enumerable.Range(1, count).Select(index =>
                        new MediaStream { Type = "Audio", Index = index, Codec = "aac" }).ToList();
                    Await(f.Load());
                    Assert.NotNull(f.Get("PlayTarget"));
                    Assert.Equal(count + 1, ((System.Collections.IList)f.Get("AudioTracks")!).Count);
                    Assert.Equal("Visible", f.Get("AudioVisibility")!.ToString());
                    f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, 1200d);
                    Assert.Equal("Visible", f.Get("ColumnPickersVisibility")!.ToString());
                    Assert.Equal("Collapsed", f.Get("PickersVisibility")!.ToString());
                    f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, 760d);
                    var compact = shape == Shape.Episode;
                    Assert.Equal(compact ? "Collapsed" : "Visible", f.Get("ColumnPickersVisibility")!.ToString());
                    Assert.Equal(compact ? "Visible" : "Collapsed", f.Get("PickersVisibility")!.ToString());
                    f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);
                    Assert.Equal(compact, (bool)f.Get("IsCompact")!);
                    Assert.Equal(compact ? "Collapsed" : "Visible", f.Get("ColumnPickersVisibility")!.ToString());
                    Assert.Equal(compact ? "Visible" : "Collapsed", f.Get("PickersVisibility")!.ToString());
                    Assert.Equal("Visible", f.Get("AudioVisibility")!.ToString());
                }
                f.Vm.GetType().GetProperty("PlayTarget")!.SetValue(f.Vm, null);
                f.Vm.GetType().GetProperty("VideoLine")!.SetValue(f.Vm, "视频：1080p");
                foreach (var width in new[] { 1200d, 760d })
                {
                    f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, width);
                    Assert.Equal("Collapsed", f.Get("ColumnPickersVisibility")!.ToString());
                    Assert.Equal("Collapsed", f.Get("PickersVisibility")!.ToString(), "无播放目标时文件栏仍有入口");
                    f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);
                    Assert.Equal("Collapsed", f.Get("ColumnPickersVisibility")!.ToString(), "无播放目标时视频读数不能复活音频入口");
                }
            });

        foreach (var shape in new[] { Shape.Movie, Shape.Episode })
            Test($"详情 {shape} 缺少媒体源时音频显示未知，重读后恢复轨道名和选择状态", () =>
            {
                using var f = new Fixture(assembly, root, shape);
                var source = f.Seed.MediaSources.Single();
                source.MediaStreams = [new() { Type = "Audio", Index = 1, DisplayTitle = "国语 AAC", IsDefault = true }];
                f.Seed.MediaSources.Clear();
                Await(f.Load());
                Assert.NotNull(f.Get("PlayTarget"));
                Assert.Null(f.Get("SelectedAudio"));
                Assert.Equal(0, ((System.Collections.IList)f.Get("AudioTracks")!).Count);
                Assert.Equal("未知", f.Get("AudioText"));
                Assert.Equal("Visible", f.Get("AudioTextVisibility")!.ToString());
                Assert.Equal("Collapsed", f.Get("AudioPickerVisibility")!.ToString());
                Assert.Equal("Collapsed", f.Get("CompactAudioPickerVisibility")!.ToString());
                Assert.Equal("Visible", f.Get("CompactAudioTextVisibility")!.ToString());
                var language = assembly.GetType("Momoka.Shell.Localization.UiText", true)!.GetProperty("Language")!;
                var saved = language.GetValue(null);
                try
                {
                    language.SetValue(null, Momoka.Configuration.UiLanguages.English);
                    Assert.Equal("Unknown", f.Get("AudioText"));
                }
                finally { language.SetValue(null, saved); }

                var labels = Watch(f, "AudioText");
                var availability = Watch(f, "CompactAudioPickerVisibility");
                f.Seed.MediaSources.Add(source);
                Await(f.Load());
                Assert.True(labels.Count > 0 && availability.Count > 0, "媒体源恢复没有通知音频行");
                Assert.Equal("Visible", f.Get("CompactAudioPickerVisibility")!.ToString());
                Assert.Equal("Collapsed", f.Get("CompactAudioTextVisibility")!.ToString());
                Assert.Equal(((TrackRow)f.Get("SelectedAudio")!).ShortText, f.Get("AudioText"));
                Assert.Contains("国语 AAC", (string)f.Get("AudioText")!);
                f.Seed.MediaSources.Clear();
                Await(f.Load());
                Assert.Null(f.Get("SelectedAudio"));
                Assert.Equal("未知", f.Get("AudioText"));
                Assert.Equal("Collapsed", f.Get("CompactAudioPickerVisibility")!.ToString());
            });

        Test("人物详情不因固定音频栏显示文件选择入口", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie);
            f.Seed.Type = EmbyItemType.Person;
            f.Seed.MediaSources.Clear();
            Await(f.Load());
            Assert.Null(f.Get("PlayTarget"));
            foreach (var width in new[] { 1200d, 760d })
            {
                f.Vm.GetType().GetProperty("PageWidth")!.SetValue(f.Vm, width);
                Assert.Equal("Collapsed", f.Get("ColumnPickersVisibility")!.ToString());
                Assert.Equal("Collapsed", f.Get("PickersVisibility")!.ToString());
            }
        });

        foreach (var shape in new[] { Shape.Movie, Shape.Episode, Shape.Series, Shape.Season })
            Test($"P1 {shape}预览与完整主体同类型只通知一次版式", () =>
            {
                using var f = new Fixture(assembly, root, shape);
                f.Transport.HoldDetail = true;
                var notices = Watch(f, "FooterVisibility");
                var load = f.Load();
                f.Transport.WaitForDetail();
                Assert.Equal(1, notices.Count, "预览必须先确定版式");
                f.Transport.DetailRelease.TrySetResult(true);
                Await(load);
                Assert.Equal(1, notices.Count, "同类型完整主体不应重复宣布版式");
                Assert.True(f.Get("IsReady") is true);
                Assert.True(f.Can("PlayCommand"));
            });

        Test("P1 同类型刷新保留能力通知与内容更新", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie);
            Await(f.Load());
            var shape = Watch(f, "FooterVisibility");
            var affordance = Watch(f, "CanOpenGenre");
            f.Transport.Catalog["movie"].Name = "updated anonymous movie";
            f.Transport.Catalog["movie"].MediaSources.Clear();
            Await(f.Load());
            Assert.Equal(0, shape.Count, "同类型刷新不重新宣布版式");
            Assert.True(affordance.Count > 0, "能力仍需重新通知");
            Assert.Equal("updated anonymous movie", (string)f.Get("Title")!);
            Assert.Equal(0, ((System.Collections.ICollection)f.Get("Sources")!).Count);
        });

        Test("P1 存根首次主体仍通知版式", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie, stub: true);
            f.Transport.HoldDetail = true;
            var notices = Watch(f, "FooterVisibility");
            var load = f.Load();
            f.Transport.WaitForDetail();
            Assert.Equal(0, notices.Count, "存根不能冒充预览");
            f.Transport.DetailRelease.TrySetResult(true);
            Await(load);
            Assert.Equal(1, notices.Count);
            Assert.True(f.Get("CurrentItem") is EmbyItem { Type: EmbyItemType.Movie });
        });

        Test("P1 同一预览对象被更正类型仍通知新布局", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie);
            f.Transport.HoldDetail = true;
            var notices = Watch(f, "FooterVisibility");
            var load = f.Load();
            f.Transport.WaitForDetail();
            Assert.Equal(1, notices.Count);
            // Preview 持有的正是这个可变 DTO，比较 Apply 前后的对象属性会漏掉此更正。
            f.Seed.Type = EmbyItemType.Episode;
            f.Transport.DetailRelease.TrySetResult(true);
            Await(load);
            Assert.Equal(2, notices.Count);
            Assert.True(f.Get("CurrentItem") is EmbyItem { Type: EmbyItemType.Episode });
        });

        Test("P1 同类型重新Attach仍重建本访问版式", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie);
            Await(f.Load());
            f.Reattach(f.Seed);
            var notices = Watch(f, "FooterVisibility");
            Await(f.Load());
            Assert.Equal(1, notices.Count, "旧访问的通知不能代表新访问已就绪");
            Assert.True(f.Can("PlayCommand"));
        });

        Test("P1 版式通知中断后同类型重试必须补齐", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie);
            PropertyChangedEventHandler fail = (_, args) =>
            {
                if (args.PropertyName == "HeroHeight") throw new InvalidOperationException("anonymous notification failure");
            };
            var observable = (INotifyPropertyChanged)f.Vm;
            observable.PropertyChanged += fail;
            Await(f.Load());
            observable.PropertyChanged -= fail;
            Assert.True(f.Get("NoticeOpen") is true);
            var notices = Watch(f, "FooterVisibility");
            Await(f.Load());
            Assert.Equal(1, notices.Count, "失败的半批通知不能标记为已宣布");
            Assert.True(f.Can("PlayCommand"));
        });

        Test("P1 空类型主体不会命中未初始化的版式记录", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie, stub: true);
            f.Seed.Type = null!;
            var notices = Watch(f, "FooterVisibility");
            Await(f.Load());
            Assert.Equal(1, notices.Count);
        });

        Test("P1 更正类型通知中断后恢复旧类型也要补齐版式", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Movie);
            Await(f.Load());
            f.Seed.Type = EmbyItemType.Episode;
            PropertyChangedEventHandler fail = (_, args) =>
            {
                if (args.PropertyName == "HeroHeight") throw new InvalidOperationException("anonymous type correction failure");
            };
            var observable = (INotifyPropertyChanged)f.Vm;
            observable.PropertyChanged += fail;
            Await(f.Load());
            observable.PropertyChanged -= fail;
            Assert.True(f.Get("NoticeOpen") is true);
            f.Seed.Type = EmbyItemType.Movie;
            var notices = Watch(f, "FooterVisibility");
            Await(f.Load());
            Assert.Equal(1, notices.Count, "中途失败后即使恢复旧类型，也不能复用上一批记录");
            Assert.True(f.Can("PlayCommand"));
        });

        Test("P1 同类型剧集刷新仍通知清空与重填集带", () =>
        {
            using var f = new Fixture(assembly, root, Shape.Series);
            Await(f.Load());
            var shape = Watch(f, "FooterVisibility");
            var episodes = Watch(f, "EpisodeStripVisibility");
            f.Transport.Episodes.Clear();
            Await(f.Load());
            Assert.Equal(0, shape.Count);
            Assert.True(episodes.Count > 0);
            Assert.Equal("Collapsed", f.Get("EpisodeStripVisibility")!.ToString());
            Assert.False(f.Can("PlayCommand"));
        });
    }

    private static List<string?> Watch(Fixture fixture, string property)
    {
        var notices = new List<string?>();
        ((INotifyPropertyChanged)fixture.Vm).PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == property) notices.Add(args.PropertyName);
        };
        return notices;
    }
}
