using System.ComponentModel;
using System.Reflection;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class DetailActionReadinessTests
{
    private static void RegisterMeasuredLayoutTests(Assembly assembly, string root)
    {
        foreach (var shape in Enum.GetValues<Shape>())
        {
            Test($"详情实测尺寸：{shape} 的头部、正文、尾部与读色只跟随内容和当前版式", () =>
            {
                using var f = new Fixture(assembly, root, shape);
                Await(f.Load());
                Until(() => f.Get("StillPending") is false, shape + " 图片未收尾");
                var target = f.Get("PlayTarget");
                var requests = f.Transport.TotalRequests;
                SetCornerValue(f, "StoreDetailsRoom", 130d);
                foreach (var width in new[] { 360d, 547.5, 548, 599, 600, 819, 819.2, 921, 921.6, 1360, 2560, 360 })
                {
                    SetCornerValue(f, "PageWidth", width);
                    var stacked = width < 548;
                    var compact = shape == Shape.Episode && width < 819.2;
                    var top = width < 600 ? 32 : width < 921.6 ? 56 : 72;
                    Assert.Equal(compact, f.Get("IsCompact"));
                    Assert.Equal(!compact, f.Get("HeroCardShown"));
                    Assert.Equal(compact ? "Visible" : "Collapsed", f.Get("ScrimVisibility")!.ToString());
                    foreach (var pending in new[] { false, true, false })
                    foreach (var stack in new[] { 165d, 270, 456.5 })
                    {
                        SetCornerValue(f, "StillPending", pending);
                        SetCornerValue(f, "StackRoom", stack);
                        Assert.Equal(pending ? "Visible" : "Collapsed", f.Get("StillVisibility")!.ToString());
                        var content = stacked ? stack + (pending ? 286 : 0) : Math.Max(stack, 270);
                        var hero = top + content + 130;
                        foreach (var viewport in new[] { 0d, 200, 886.6, 1314, 2000, 2160 })
                        {
                            SetCornerValue(f, "Viewport", viewport);
                            Assert.Equal(hero, f.Get("HeroHeight"));
                            Assert.Equal(Math.Min(hero - 20, 440), f.Get("ScrimHeight"));
                            Assert.Equal(Math.Max(0, Math.Round(viewport) - hero), f.Get("BodyMinHeight"));
                            Assert.Equal(0d, f.Get("TailMinHeight"));
                            Assert.Equal(hero + 16, f.Get("StoreArtWashHeight"));
                            var background = width < 921.6 ? Math.Max(420, hero) : TrailerPreview.BackgroundHeight(width);
                            Assert.Equal(background, f.Get("StoreBackdropHeight"));
                            Assert.Equal(background, f.Get("StoreAmbientHeight"));
                        }
                    }
                }
                Assert.True(ReferenceEquals(target, f.Get("PlayTarget")));
                Assert.Equal(requests, f.Transport.TotalRequests);
            });
        }
    }

    private static void RegisterCornerLimitTests(Assembly assembly, string root)
    {
        Test("商店艺术图：原图宽高只决定画幅，窗口与版式反复变化不回写头部", () =>
        {
            foreach (var shape in Enum.GetValues<Shape>())
            {
                using var f = new Fixture(assembly, root, shape);
                Await(f.Load());
                var target = f.Get("PlayTarget");
                var requests = f.Transport.TotalRequests;
                var pixels = f.Vm.GetType().GetField("_cornerPixels", Members)!;
                foreach (var width in new[] { 1280d, 2560d, 820d, 819d, 360d, 1024d, 1280d })
                {
                    foreach (var name in new[] { "PageWidth", "WindowWidth", "FullWindowWidth" })
                        SetCornerValue(f, name, width);
                    var header = f.Get("HeroHeight");
                    var title = f.Get("StoreTextWidth");
                    var still = (double)f.Get("StillHeight")!;
                    foreach (var (w, h) in new[] { (1600, 900), (900, 1600), (1080, 1080), (0, 0) })
                    {
                        pixels.SetValue(f.Vm, (w, h));
                        f.Ui.StoreCornerArt = w != 0;
                        f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);
                        Assert.Equal(still, (double)f.Get("StoreArtHeight")!);
                        Assert.Equal(Math.Round(still * (w == 0 ? 16d / 9 : w / (double)h)), (double)f.Get("StoreArtWidth")!);
                        Assert.Equal(header, f.Get("HeroHeight"));
                        Assert.Equal(title, f.Get("StoreTextWidth"));
                        Assert.True(ReferenceEquals(target, f.Get("PlayTarget")));
                        Assert.Equal(requests, f.Transport.TotalRequests);
                    }
                }
            }
        });
        Test("艺术图通知：页宽跨紧凑断点后宽高绑定与头部高度同步", () =>
        {
            using var f = CornerFixture(assembly, root);
            foreach (var width in new[] { 820d, 819d, 1280d })
                CheckCornerChange(f, () => SetCornerValue(f, "PageWidth", width), "页宽 " + width);
        });
        Test("艺术图通知：整窗未测量时内容宽变化同步右沿，画幅保持与封面等高", () =>
        {
            using var f = CornerFixture(assembly, root);
            SetCornerValue(f, "FullWindowWidth", 0d);
            SetCornerValue(f, "WindowWidth", 2560d);
            CheckCornerChange(f, () => SetCornerValue(f, "WindowWidth", 1280d), "窗口宽回退");
            Assert.Equal(480d, (double)f.Get("StoreArtWidth")!);
            Assert.Equal(0d, (double)f.Get("ContentGutterWidth")!);
        });
        Test("艺术图通知：整窗还原时末次留白变化不会留下过渡窄盒", () =>
        {
            using var f = CornerFixture(assembly, root);
            SetCornerValue(f, "FullWindowWidth", 2560d);
            // 1280 宽正文尚未跟上整窗缩小，商店页每侧留白从 96 增至 300。
            Assert.Equal(204d, (double)f.Get("ContentGutterWidth")!);
            var narrow = (double)f.Get("StoreContentWidth")!;
            Assert.Equal(DetailHero.StoreTextFloor, (double)f.Get("StoreTextWidth")!);
            Assert.Equal(DetailHero.StorePageInset(1280) + 204, RightInset(f));
            CheckCornerChange(f, () => SetCornerValue(f, "FullWindowWidth", 1280d), "整窗还原");
            Assert.Equal(408d, (double)f.Get("StoreContentWidth")! - narrow);
            Assert.Equal(DetailHero.StoreTextFloor, (double)f.Get("StoreTextWidth")!);
            Assert.Equal(DetailHero.StorePageInset(1280), RightInset(f));
        });
        Test("艺术图通知：封面宽只改标题列，封面高度单独决定画幅", () =>
        {
            using var f = CornerFixture(assembly, root);
            SetCornerValue(f, "PageWidth", 1040d);
            var original = (double)f.Get("StoreTextWidth")!;
            CheckCornerChange(f, () => SetCornerValue(f, "StillWidth", 400d), "封面宽变化", "StoreTextWidth");
            Assert.True((double)f.Get("StoreTextWidth")! < original);
            CheckCornerChange(f, () => SetCornerValue(f, "StillHeight", 360d), "封面高变化", "StoreArtHeight");
            Assert.Equal(640d, (double)f.Get("StoreArtWidth")!);
        });
        Test("艺术图通知：最大化、还原与重复读数按实际窗口宽同步，旧倍率不会影响画幅", () =>
        {
            using var f = CornerFixture(assembly, root);
            foreach (var name in new[] { "CornerHeight", "CornerMaxWidth", "CornerMaxHeight" })
                Assert.Null(f.Vm.GetType().GetProperty(name, Members));
            Assert.Null(f.Vm.GetType().GetMethod("SetCornerViewport", Members));
            foreach (var width in new[] { 2560d, 2560d, 1280d })
            {
                // 与真实 OnBodySizeChanged 顺序相同；每次 setter 返回后分别核两个绑定缓存。
                foreach (var name in new[] { "PageWidth", "WindowWidth", "FullWindowWidth" })
                    CheckCornerChange(f, () => SetCornerValue(f, name, width), name + " → " + width,
                        (double)f.Get(name)! != width ? "StoreArtMargin" : null);
                Assert.Equal(480d, (double)f.Get("StoreArtWidth")!);
                Assert.Equal(270d, (double)f.Get("StoreArtHeight")!);
            }
        });
        Test("艺术图通知：退役背景标志不影响商店角图，刷新时仍成对通知", () =>
        {
            using var f = CornerFixture(assembly, root);
            SetCornerValue(f, "FullWindowWidth", 1600d);
            var width = (double)f.Get("StoreArtWidth")!;
            var height = (double)f.Get("StoreArtHeight")!;
            Assert.Null(f.Vm.GetType().GetProperty("HeroArt", Members));
            foreach (var tint in new[] { 0, 100, 45 })
            {
                f.Ui.BackdropTintOpacity = tint;
                f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null);
                Assert.Null(f.Vm.GetType().GetProperty("BackdropShown", Members));
                CheckCornerValues(f, width, height, "背景 " + tint);
            }
            CheckCornerChange(f, () => f.Vm.GetType().GetMethod("RefreshAppearance", Members)!.Invoke(f.Vm, null), "外观刷新");
        });
    }

    private static Fixture CornerFixture(Assembly assembly, string root)
    {
        var fixture = new Fixture(assembly, root, Shape.Episode);
        foreach (var item in fixture.Transport.Catalog.Values) item.BackdropImageTags.Add("fixture");
        Await(fixture.Load());
        foreach (var name in new[] { "PageWidth", "WindowWidth", "FullWindowWidth" })
            SetCornerValue(fixture, name, 1280d);
        fixture.Vm.GetType().GetField("_cornerPixels", Members)!.SetValue(fixture.Vm, (1600, 900));
        fixture.Ui.StoreCornerArt = true;
        return fixture;
    }

    private static void SetCornerValue(Fixture fixture, string name, object value) =>
        fixture.Vm.GetType().GetProperty(name, Members)!.SetValue(fixture.Vm, value);

    private static double RightInset(Fixture f)
    {
        var margin = f.Get("StoreArtMargin")!;
        return (double)margin.GetType().GetProperty("Right")!.GetValue(margin)!;
    }

    private static void CheckCornerChange(Fixture fixture, Action change, string step, string? expected = "StoreArtMargin")
    {
        var width = (double)fixture.Get("StoreArtWidth")!;
        var height = (double)fixture.Get("StoreArtHeight")!;
        var right = RightInset(fixture);
        var header = (double)fixture.Get("HeroHeight")!;
        var notices = new List<string>();
        PropertyChangedEventHandler handler = (_, args) =>
        {
            var name = args.PropertyName ?? "";
            notices.Add(name);
            if (name == "StoreArtWidth") width = (double)fixture.Get(name)!;
            if (name == "StoreArtHeight") height = (double)fixture.Get(name)!;
            if (name == "StoreArtMargin") right = RightInset(fixture);
            if (name == "HeroHeight") header = (double)fixture.Get(name)!;
        };
        var observable = (INotifyPropertyChanged)fixture.Vm;
        observable.PropertyChanged += handler;
        try
        {
            change();
            if (expected is null) Assert.Equal(0, notices.Count, step);
            else Assert.True(notices.Contains(expected), step + " 缺少通知 " + expected);
            Assert.False(notices.Any(name => name is "CornerMaxWidth" or "CornerMaxHeight" or "CornerHeight"));
            Assert.Equal(DetailHero.StorePageInset((double)fixture.Get("PageWidth")!)
                + (double)fixture.Get("ContentGutterWidth")!, right, step + " 右侧留白绑定停在旧值");
            Assert.Equal((double)fixture.Get("HeroHeight")!, header, step + " 头部高度绑定停在旧值");
            CheckCornerValues(fixture, width, height, step);
        }
        finally { observable.PropertyChanged -= handler; }
    }

    private static void CheckCornerValues(Fixture fixture, double boundWidth, double boundHeight, string step)
    {
        var width = (double)fixture.Get("StoreArtWidth")!;
        var height = (double)fixture.Get("StoreArtHeight")!;
        Assert.Equal(width, boundWidth, step + " 画幅宽度绑定停在旧值");
        Assert.Equal(height, boundHeight, step + " 画幅高度绑定停在旧值");
        Assert.Equal(Math.Round(height * (16d / 9)), width, step + " 原图比例");
        Assert.Equal((double)fixture.Get("StillHeight")!, height, step + " 装饰画应与封面等高");
    }
}
