using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main()
    {
        Test("图片父页Cancel保留预告终端重置调用", () =>
        {
            var vm = new DetailArtworkFixture();
            vm.Cancel();
            Assert.Equal(1, vm.TrailerResets);
        });
        Test("首帧门控前文字已可读且缓存命中的图片也不解码", () =>
        {
            var release = Gate();
            var vm = new DetailArtworkFixture();
            UseGate(vm, release.Task);
            var load = vm.Start(Item());
            Assert.Equal("文字先显示", vm.Title);
            Assert.Equal(0, vm.ShowRequests);
            Assert.Equal(0, vm.DecodeRequests);
            release.SetResult();
            Await(load);
            Assert.True(vm.DecodeRequests > 0);
            Assert.NotNull(vm.StillImage);
            // 2026-11-17 封面取色：同一趟门控之后才起，像素交回视图模型做艺术图那一档的环境底。
            Assert.True(vm.StillColorRequests > 0);
            Assert.NotNull(vm.StillColorPixels);
        });
        Test("详情头图只渲染原图一次，离页、换批或取消时丢弃合成层迟到的位图", () =>
        {
            foreach (var end in new[] { "正常", "离页", "换批", "取消", "失败" })
            {
                var release = new TaskCompletionSource<BitmapImage?>(TaskCreationOptions.RunContinuationsAsynchronously);
                var vm = new DetailArtworkFixture { DeferredHero = release };
                var item = Item();
                item.BackdropImageTags = ["first"];
                var load = vm.Start(item);
                Assert.True(vm.HeroRadii.SequenceEqual([0]) && !load.IsCompleted, end);
                Assert.Null(vm.HeroImage);
                if (end == "离页") vm.DetachWithoutCancellingTransport();
                if (end == "换批") vm.ReplaceOwner();
                if (end == "取消") vm.Cancel();
                Assert.Equal(end == "取消", vm.HeroToken.IsCancellationRequested);
                var rendered = new BitmapImage();
                if (end == "失败") release.SetException(new IOException("fixture"));
                else release.SetResult(rendered);
                Await(load);
                if (end == "正常") Assert.True(ReferenceEquals(rendered, vm.HeroImage));
                else Assert.Null(vm.HeroImage);
                Assert.True(vm.HeroRadii.SequenceEqual([0]), end);
                vm.Reactivate();
                vm.DeferredHero = null;
                Await(vm.Start(item));
                Assert.True(vm.HeroRadii.SequenceEqual([0, 0]) && vm.HeroImage is not null
                    && !ReferenceEquals(rendered, vm.HeroImage), $"{end}之后重新进入未得到新图");
            }
        });
        Test("同一条目的新图先到时旧图不能覆盖它", () =>
        {
            var release = new TaskCompletionSource<BitmapImage?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var vm = new DetailArtworkFixture { DeferredHero = release };
            var item = Item();
            item.BackdropImageTags = ["one"];
            var first = vm.Start(item);
            vm.DeferredHero = null;
            Await(vm.Start(item));
            var current = vm.HeroImage;
            Assert.NotNull(current);
            release.SetResult(new());
            Await(first);
            Assert.True(vm.HeroRadii.SequenceEqual([0, 0]) && ReferenceEquals(current, vm.HeroImage));
        });
        Test("门控前快速离页取消不启动图片请求", () =>
        {
            var release = Gate();
            var vm = new DetailArtworkFixture();
            UseGate(vm, release.Task);
            var load = vm.Start(Item());
            vm.Cancel();
            Await(load);
            release.SetResult();
            Assert.Equal(0, vm.ShowRequests);
            Assert.Equal(0, vm.DecodeRequests);
            Assert.Null(vm.StillImage);
            Assert.Equal(0, vm.StillColorRequests);
            Assert.Null(vm.StillColorPixels);
        });
        Test("门控放行时旧图片批次身份已变不发起请求", () =>
        {
            var release = Gate();
            var vm = new DetailArtworkFixture();
            UseGate(vm, release.Task);
            var load = vm.Start(Item());
            vm.ReplaceOwner();
            release.SetResult();
            Await(load);
            Assert.Equal(0, vm.ShowRequests);
            Assert.Equal(0, vm.DecodeRequests);
            Assert.Equal(0, vm.StillColorRequests);
            Assert.Null(vm.StillColorPixels);
        });
        Test("首帧门控前取消也把封面空框收掉", () =>
        {
            var release = Gate();
            var vm = new DetailArtworkFixture();
            UseGate(vm, release.Task);
            var load = vm.Start(Item());
            Assert.True(vm.StillPending, "空框没有在第一帧前站住");
            vm.Cancel();
            Await(load);
            Assert.False(vm.StillPending, "门控前取消后仍留着等待空框");
            release.SetResult();
        });
        Test("离树后迟到的图片收尾也把封面空框收掉", () =>
        {
            var vm = new DetailArtworkFixture { HoldDecode = true };
            var load = vm.Start(Item());
            Assert.True(vm.StillPending, "空框没有在第一帧前站住");
            vm.DetachWithoutCancellingTransport();
            vm.DecodeRelease.SetResult(new());
            Await(load);
            Assert.False(vm.StillPending, "离树后的收尾没有把空框收掉");
        });
        Test("旧批次收尾不按掉新一代的封面空框", () =>
        {
            var vm = new DetailArtworkFixture { HoldDecode = true };
            var first = vm.Start(Item());
            Assert.True(vm.StillPending, "第一代没有站住空框");
            var secondGate = Gate();
            UseGate(vm, secondGate.Task);
            var second = vm.Start(Item());
            vm.DecodeRelease.SetResult(new());
            Await(first);
            Assert.True(vm.StillPending, "旧批次收尾把新一代的空框按掉了");
            secondGate.SetResult();
            Await(second);
            Assert.False(vm.StillPending, "新一代收尾后空框还亮着");
        });
        Test("详情已捕获门控不借新环境或下一次门控提前放行", () =>
        {
            BrowsePresentation.Gate = Task.CompletedTask;
            var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var vm = new DetailArtworkFixture();
            UseGate(vm, first.Task);
            var load = vm.Start(Item());
            UseGate(vm, Task.CompletedTask);
            Assert.Equal("文字先显示", vm.Title);
            Assert.Equal(0, vm.DecodeRequests);
            first.SetResult();
            Await(load);
            Assert.True(vm.DecodeRequests > 0);
        });
        Test("没有显式页面门控的详情不受其它页面环境门控阻塞", () =>
        {
            BrowsePresentation.Gate = new TaskCompletionSource().Task;
            var vm = new DetailArtworkFixture();
            Await(vm.Start(Item()));
            Assert.True(vm.DecodeRequests > 0);
        });
        Test("实际Cancel清上一页门控，重新Attach后的默认加载不等旧Task", () =>
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var vm = new DetailArtworkFixture();
            UseGate(vm, gate.Task);
            var load = vm.Start(Item());
            vm.Cancel();
            Await(load);
            vm.Reactivate();
            BrowsePresentation.Gate = new TaskCompletionSource().Task;
            Await(vm.Start(Item()));
            Assert.True(vm.DecodeRequests > 0);
            Assert.False(gate.Task.IsCompleted);
        });
        Test("详情导航接线先Attach重置后捕获当前页面门控再Reload", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "global.json"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var page = File.ReadAllText(Path.Combine(directory!.FullName, "src", "Momoka.Shell", "Views", "DetailPage.xaml.cs"));
            var navigation = page[page.IndexOf("protected override void OnNavigatedTo", StringComparison.Ordinal)..];
            var attach = navigation.IndexOf("ViewModel.Attach(", StringComparison.Ordinal);
            var gate = navigation.IndexOf("ViewModel.UseImagePresentation(BrowsePresentation.WaitForImagesAsync(this));", StringComparison.Ordinal);
            var reload = navigation.IndexOf("ViewModel.ReloadAsync()", StringComparison.Ordinal);
            Assert.True(attach >= 0 && gate > attach && reload > gate);
            var vm = File.ReadAllText(Path.Combine(directory.FullName, "src", "Momoka.Shell", "ViewModels", "DetailViewModel.cs"));
            var start = vm.IndexOf("    internal void Attach(", StringComparison.Ordinal);
            var end = vm.IndexOf("    private new bool IsCurrent(", start, StringComparison.Ordinal);
            var body = vm[start..end];
            Assert.True(body.Contains("Cancel();", StringComparison.Ordinal));
            Assert.False(body.Contains("LoadArtworkAsync(", StringComparison.Ordinal), "Attach不能在门控设置前发起图片批次");
        });
        Test("慢图片晚于首屏但取消后的响应不能回填", () =>
        {
            BrowsePresentation.Gate = Task.CompletedTask;
            var vm = new DetailArtworkFixture { HoldDecode = true };
            var load = vm.Start(Item());
            Assert.Equal("文字先显示", vm.Title);
            Assert.True(vm.DecodeRequests > 0);
            Assert.Null(vm.StillImage);
            vm.Cancel();
            vm.DecodeRelease.SetResult(new());
            Await(load);
            Assert.Null(vm.StillImage);
            Assert.Null(vm.PlateImage);
        });
        Test("图片响应到达时页面已脱离不能回填", () =>
        {
            BrowsePresentation.Gate = Task.CompletedTask;
            var vm = new DetailArtworkFixture { HoldDecode = true };
            var load = vm.Start(Item());
            vm.DetachWithoutCancellingTransport();
            vm.DecodeRelease.SetResult(new());
            Await(load);
            Assert.Null(vm.StillImage);
            Assert.Null(vm.PlateImage);
        });
        foreach (var reduced in new[] { false, true })
        {
            Test($"迟到图的淡入时长跟随档位，单切 GPU 保持时钟，换档立即恢复原透明度，精简={reduced}", () =>
            {
                ResetUi();
                var image = new Image { Opacity = 0.76 };
                image.Load();
                using var fade = new ImageArrivalFade(image);
                try
                {
                    HomeMotion.SetMotion(reduced, false);
                    image.Source = new BitmapImage();
                    var first = Storyboard.Created.Single();
                    Assert.Equal(TimeSpan.FromMilliseconds(reduced ? 100 : 220), first.Children.Single().Duration.TimeSpan);
                    HomeMotion.SetMotion(reduced, true);
                    Assert.True(first.Running && ReferenceEquals(fade.CurrentBoard, first));
                    HomeMotion.SetMotion(!reduced, true);
                    Assert.False(first.Running);
                    Assert.Equal(0, first.CompletionSubscriptions);
                    Assert.Equal(0.76, image.Opacity);
                    Assert.Equal(0, HomeMotion.Subscriptions);
                    image.Source = new BitmapImage();
                    var next = Storyboard.Created.Last();
                    first.Finish();
                    Assert.True(next.Running && ReferenceEquals(fade.CurrentBoard, next));
                    Assert.Equal(TimeSpan.FromMilliseconds(reduced ? 220 : 100), next.Children.Single().Duration.TimeSpan);
                    HomeMotion.Change(false);
                    Assert.False(next.Running);
                    Assert.Equal(0.76, image.Opacity);
                    Assert.Equal(0, HomeMotion.Subscriptions);
                }
                finally
                {
                    HomeMotion.SetMotion(false, false);
                    HomeMotion.Change(true);
                }
            });
        }
        Test("已在树的Source绑定更新立即220ms淡入，不等待ImageOpened", () =>
        {
            ResetUi();
            var image = new Image();
            image.Load();
            using var fade = Fade(image);
            image.Source = new BitmapImage();
            Assert.Equal(0d, image.Opacity);
            var board = Storyboard.Created.Single();
            Assert.True(board.Running);
            Assert.Equal(1, board.Children.Count);
            Assert.Equal("Opacity", board.Children[0].Property);
            Assert.Equal(TimeSpan.FromMilliseconds(220), board.Children[0].Duration.TimeSpan);
            board.Finish();
            Assert.Equal(1d, image.Opacity);
            Assert.Equal(0, board.CompletionSubscriptions);
        });
        Test("补图只挂在相应页面的图片或单独画刷层上，不对文字、按钮或遮罩播放", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "global.json"))) directory = directory.Parent;
            Assert.NotNull(directory);
            System.Xml.Linq.XNamespace views = "using:Momoka.Shell.Views";
            foreach (var (page, count) in new[]
            {
                ("CoverDialog", 2), ("CoverPickerDialog", 1), ("IdentifyDialog", 1), ("MissingEpisodesDialog", 1),
                ("LibraryPage", 1), ("PersonPage", 1), ("MoviePilotSubscriptionPage", 2), ("MoviePilotSeasonPicker", 1),
                ("MoviePilotSubscriptionPoster", 1), ("MoviePilotSubscriptionWallCard", 2), ("MoviePilotMediaSeasonsView", 2),
                ("MoviePilotSeriesReorganizeDialog", 1), ("MoviePilotMediaManagementDialog", 1)
            })
            {
                var xaml = System.Xml.Linq.XDocument.Load(Path.Combine(directory!.FullName, "src", "Momoka.Shell", "Views", page + ".xaml"));
                var marked = xaml.Descendants().Where(e => (string?)e.Attribute(views + "ArtworkArrival.IsEnabled") == "True").ToArray();
                Assert.Equal(count, marked.Length, page);
                foreach (var element in marked)
                {
                    Assert.True(element.Name.LocalName is "Image" or "Grid" or "Border");
                    Assert.False(element.Descendants().Any(e => e.Name.LocalName is "TextBlock" or "Button" or "Border"));
                    if (element.Name.LocalName != "Image") Assert.Equal(1, element.Descendants().Count(e => e.Name.LocalName == "ImageBrush"));
                }
            }
        });
        Test("模板空图迟到才淡入，重载不重订，离树中断，已有图片和高清替换不闪空", () =>
        {
            ResetUi();
            var image = new Image { Source = new BitmapImage(), Opacity = .9 };
            ArtworkArrival.SetIsEnabled(image, true);
            Assert.True(ArtworkArrival.GetIsEnabled(image));
            image.Load();
            image.Load();
            Assert.Equal(1, image.PropertySubscriptions);
            image.Source = new BitmapImage();
            Assert.Equal(0, Storyboard.Created.Count);
            image.Source = null;
            image.Source = new BitmapImage();
            var first = Storyboard.Created.Single();
            Assert.True(first.Running && ReferenceEquals(first, ArtworkArrival.CurrentBoard(image)));
            image.Unload(phantom: true);
            Assert.Equal(.9, image.Opacity);
            Assert.Equal(0, image.PropertySubscriptions);
            Assert.False(first.Running);
            image.Load();
            first.Finish();
            Assert.Equal(1, Storyboard.Created.Count);
            image.Source = null;
            image.Source = new BitmapImage();
            Assert.Equal(2, Storyboard.Created.Count);
            HomeMotion.Change(false);
            Assert.Equal(.9, image.Opacity);
            Assert.Null(ArtworkArrival.CurrentBoard(image));
            ArtworkArrival.SetIsEnabled(image, false);
            image.Unload();
            image.Load();
            Assert.Equal(0, image.PropertySubscriptions);
        });
        foreach (var kind in new[] { "Image", "Border", "Grid" })
        {
            Test($"模板到图停止入口恢复原透明度并保留下一张淡入，{kind}", () =>
            {
                ResetUi();
                var brush = new ImageBrush();
                FrameworkElement host = kind switch
                {
                    "Image" => new Image(),
                    "Border" => new Border { Background = brush },
                    _ => new Grid { Background = brush }
                };
                host.Opacity = .73;
                DependencyObject sourceTarget = host is Image ? host : brush;
                void SetSource(ImageSource? source)
                {
                    if (host is Image image) image.Source = source;
                    else brush.ImageSource = source;
                }
                ImageSource? Source() => host is Image image ? image.Source : brush.ImageSource;
                ArtworkArrival.Stop(host);
                Assert.Equal(.73, host.Opacity);
                Assert.Equal(0, sourceTarget.PropertySubscriptions);
                host.Load();
                ArtworkArrival.SetIsEnabled(host, true);
                try
                {
                    var picture = new BitmapImage();
                    SetSource(picture);
                    var first = Storyboard.Created.Single();
                    Assert.True(first.Running);
                    Assert.Equal(0d, host.Opacity);
                    Assert.True(HomeMotion.Subscriptions > 0);
                    ArtworkArrival.Stop(host);
                    Assert.False(first.Running);
                    Assert.Null(ArtworkArrival.CurrentBoard(host));
                    Assert.Equal(.73, host.Opacity);
                    Assert.Equal(0, first.CompletionSubscriptions);
                    Assert.Equal(0, HomeMotion.Subscriptions);
                    Assert.Equal(0, UISettings.Created.Sum(settings => settings.Subscriptions));
                    Assert.True(ReferenceEquals(picture, Source()), "停止到图不能清除关联快照所需的图片");
                    Assert.True(ArtworkArrival.GetIsEnabled(host));
                    Assert.Equal(1, sourceTarget.PropertySubscriptions, "停止本次时钟仍保留下一张图片的监听");
                    ArtworkArrival.Stop(host);
                    first.Finish();
                    Assert.Equal(.73, host.Opacity);
                    SetSource(null);
                    SetSource(new BitmapImage());
                    var next = Storyboard.Created.Last();
                    Assert.Equal(2, Storyboard.Created.Count);
                    Assert.True(next.Running);
                    first.Finish();
                    Assert.True(next.Running && ReferenceEquals(next, ArtworkArrival.CurrentBoard(host)));
                    host.Unload();
                    Assert.False(next.Running);
                    Assert.Equal(0, sourceTarget.PropertySubscriptions);
                    ArtworkArrival.Stop(host);
                    Assert.Equal(.73, host.Opacity);
                    Assert.Null(ArtworkArrival.CurrentBoard(host));
                }
                finally
                {
                    ArtworkArrival.SetIsEnabled(host, false);
                    host.Unload();
                }
                Assert.Equal(0, HomeMotion.Subscriptions);
            });
        }
        Test("模板只改变图片图层，滚动和父级入场期间直接显示，画刷回收不留残影", () =>
        {
            ResetUi();
            var parent = new Grid();
            var brush = new ImageBrush();
            foreach (var host in new FrameworkElement[] { new Border { Background = brush }, new Grid { Background = brush } })
            {
                host.Parent = parent;
                host.Load();
                ArtworkArrival.SetIsEnabled(host, true);
                HomeMotion.Entering = parent;
                brush.ImageSource = new BitmapImage();
                Assert.Null(ArtworkArrival.CurrentBoard(host));
                HomeMotion.Entering = null;
                brush.ImageSource = null;
                HoverScrollGate.Shared.Scrolled(0, 0, Shell.Views.Environment.TickCount64);
                brush.ImageSource = new BitmapImage();
                HoverScrollGate.Shared.Reset();
                Assert.Equal(1d, host.Opacity);
                brush.ImageSource = null;
                brush.ImageSource = new BitmapImage();
                Assert.Equal(0d, host.Opacity);
                Assert.Equal(1d, parent.Opacity);
                brush.ImageSource = null;
                Assert.Equal(1d, host.Opacity);
                host.Unload();
                Assert.Equal(0, brush.PropertySubscriptions);
            }
            Assert.Equal(2, Storyboard.Created.Count);
        });
        Test("同图重复绑定和Loaded不重新闪空", () =>
        {
            ResetUi();
            var picture = new BitmapImage();
            var image = new Image { Source = picture };
            using var fade = Fade(image);
            image.Load();
            image.Source = picture;
            Assert.Equal(1d, image.Opacity);
            Assert.Equal(0, Storyboard.Created.Count);
            image.Source = new BitmapImage();
            Storyboard.Created.Single().Finish();
            var source = image.Source;
            image.Source = source;
            image.Unload();
            image.Load();
            Assert.Equal(1, Storyboard.Created.Count);
            Assert.Equal(1d, image.Opacity);
        });
        Test("同一卡片换封面尺寸保留可见且停止首次未完成淡入", () =>
        {
            ResetUi();
            var identity = new object();
            var image = new Image();
            image.Load();
            using var fade = new ImageArrivalFade(image, () => identity);
            image.Source = new BitmapImage();
            var first = Storyboard.Created.Single();
            Assert.Equal(0d, image.Opacity);
            image.Source = new BitmapImage();
            Assert.Equal(1d, image.Opacity);
            Assert.False(first.Running);
            Assert.Equal(0, first.CompletionSubscriptions);
            Assert.Equal(0, HomeMotion.Subscriptions);
            Assert.Equal(0, UISettings.Created.Sum(settings => settings.Subscriptions));
            image.Source = new BitmapImage();
            Assert.Equal(1, Storyboard.Created.Count);
            Assert.Equal(1d, image.Opacity);
        });
        Test("已有缓存图的卡片更新清晰度不重播淡入", () =>
        {
            ResetUi();
            var identity = new object();
            var image = new Image { Source = new BitmapImage() };
            image.Load();
            using var fade = new ImageArrivalFade(image, () => identity);
            image.Source = new BitmapImage();
            Assert.Equal(0, Storyboard.Created.Count);
            Assert.Equal(1d, image.Opacity);
        });
        Test("卡片换项和真正清空后的首次图片仍淡入", () =>
        {
            ResetUi();
            object? identity = new object();
            var image = new Image { Source = new BitmapImage() };
            image.Load();
            using var fade = new ImageArrivalFade(image, () => identity);
            identity = new object();
            image.Source = new BitmapImage();
            Assert.Equal(0d, image.Opacity);
            Assert.Equal(1, Storyboard.Created.Count);
            image.Source = null;
            Assert.Equal(1d, image.Opacity);
            image.Source = new BitmapImage();
            Assert.Equal(0d, image.Opacity);
            Assert.Equal(2, Storyboard.Created.Count);
            fade.Stop();
            identity = null;
            image.Source = new BitmapImage();
            Assert.Equal(0d, image.Opacity);
            Assert.Equal(3, Storyboard.Created.Count);
        });
        Test("主海报及八个拼图表面都按Card身份区分清晰度替换与换卡", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "global.json"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var source = File.ReadAllText(Path.Combine(directory!.FullName, "src", "Momoka.Shell", "Views", "PosterCard.xaml.cs"));
            Assert.True(source.Contains("new ImageArrivalFade(Poster, () => Card)", StringComparison.Ordinal));
            Assert.True(source.Contains("new ImageArrivalFade(image, () => Card)", StringComparison.Ordinal));
            Assert.True(source.Contains("new AnimatedPoster(image, arrival)", StringComparison.Ordinal));
            Assert.True(source.Contains("image.Loading -= OnTileLoading;", StringComparison.Ordinal));
            var markup = System.Xml.Linq.XDocument.Load(Path.Combine(directory.FullName, "src", "Momoka.Shell", "Views", "PosterCard.xaml"));
            System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var (layer, count) in new[] { ("WideBackground", 1),
                ("FolderTiles", 4), ("LibraryTiles", 3) })
            {
                var host = markup.Descendants().Single(element => (string?)element.Attribute(x + "Name") == layer);
                Assert.Equal("False", (string?)host.Attribute(x + "Load"));
                var images = host.Descendants().Where(element => element.Name.LocalName == "Image").ToList();
                Assert.Equal(count, images.Count);
                foreach (var image in images)
                {
                    Assert.Equal("OnTileLoading", (string?)image.Attribute("Loading"));
                    Assert.Contains("views:PosterCard.TileSource(", (string?)image.Attribute("Source"));
                    if (layer == "WideBackground") continue;
                    var index = images.IndexOf(image);
                    var flag = layer == "FolderTiles" ? "FolderCollage" : "LibraryWall";
                    Assert.Equal($"{{x:Bind views:PosterCard.TileSource(Card.{flag}, Card.CollageTile{index}), Mode=OneWay}}",
                        (string?)image.Attribute("Source"));
                    Assert.Equal("UniformToFill", (string?)image.Attribute("Stretch"));
                    Assert.True(image.Parent!.Attribute("Visibility") is null);
                    if (layer == "FolderTiles")
                    {
                        Assert.Equal("Transparent", (string?)image.Parent.Attribute("Background"));
                        Assert.Equal("{ThemeResource ControlCornerRadius}", (string?)image.Parent.Attribute("CornerRadius"));
                        Assert.False(image.Parent.Attributes().Any(attribute => attribute.Name.LocalName.StartsWith("Grid.", StringComparison.Ordinal)));
                    }
                }
            }
            Assert.Contains("layer ??= (Grid)FindName(name)", source);
            Assert.Contains("layer.Visibility = show ? Visibility.Visible : Visibility.Collapsed", source);
            Assert.Contains("active ? image : null", source);
        });
        Test("离树迟到Source直接visible，Loaded不闪空", () =>
        {
            ResetUi();
            var image = new Image();
            using var fade = Fade(image);
            image.Source = new BitmapImage();
            Assert.Equal(1d, image.Opacity);
            image.Load();
            Assert.Equal(0, Storyboard.Created.Count);
            Assert.Equal(1d, image.Opacity);
        });
        Test("空图和静止缓存图不持有全局或系统监听", () =>
        {
            ResetUi();
            var image = new Image();
            image.Load();
            using var fade = Fade(image);
            Assert.Equal(0, HomeMotion.Subscriptions);
            Assert.Equal(0, UISettings.Created.Sum(settings => settings.Subscriptions));
            image.Source = new BitmapImage();
            Assert.Equal(1, HomeMotion.Subscriptions);
            Storyboard.Created.Single().Finish();
            Assert.Equal(0, HomeMotion.Subscriptions);
            Assert.Equal(0, UISettings.Created.Sum(settings => settings.Subscriptions));
        });
        Test("空图取消和失败都settle并清完成订阅", () =>
        {
            ResetUi();
            var image = new Image();
            image.Load();
            using var fade = Fade(image);
            image.Source = new BitmapImage();
            var first = Storyboard.Created.Single();
            image.Source = null;
            Assert.Equal(1d, image.Opacity);
            Assert.False(first.Running);
            Assert.Equal(0, first.CompletionSubscriptions);
            image.Source = new BitmapImage();
            image.Fail();
            Assert.Equal(1d, image.Opacity);
            Assert.Equal(0, Storyboard.Created.Last().CompletionSubscriptions);
        });
        Test("图片到达时系统拒绝订阅立即静态呈现，撤销部分挂接且换图后能恢复", () =>
        {
            ResetUi();
            var image = new Image { Opacity = .72 };
            image.Load();
            using var fade = new ImageArrivalFade(image);
            UISettings.RejectSubscriptions = true;
            try { image.Source = new BitmapImage(); }
            finally { UISettings.RejectSubscriptions = false; }
            Assert.False(fade.IsRunning);
            Assert.Equal(.72, image.Opacity);
            Assert.Equal(0, Storyboard.Created.Count);
            Assert.Equal(0, UISettings.Created.Sum(system => system.Subscriptions));
            Assert.Equal(0, HomeMotion.Subscriptions);
            image.Source = new BitmapImage();
            Assert.True(fade.IsRunning);
            Storyboard.Created.Single().Finish();
            Assert.Equal(.72, image.Opacity);
        });
        Test("换图前已排队的系统通知不能结算换图后的新时钟", () =>
        {
            ResetUi();
            var image = new Image();
            image.Load();
            using var fade = new ImageArrivalFade(image);
            image.Source = new BitmapImage();
            var settings = UISettings.Created.Single(system => system.Subscriptions == 1);
            image.DispatcherQueue.HasThreadAccess = false;
            settings.Change(true);
            image.DispatcherQueue.HasThreadAccess = true;
            image.Source = new BitmapImage();
            var current = fade.CurrentBoard;
            Assert.True(current is not null && current.Running);
            // 在第二次系统事件实际送达前排空旧队列，确保先前的委托已失效。
            UISettings.Enabled = false;
            try
            {
                image.DispatcherQueue.Drain();
                Assert.True(ReferenceEquals(current, fade.CurrentBoard) && current!.Running);
                settings.Change(false);
                Assert.False(fade.IsRunning);
                Assert.Equal(1d, image.Opacity);
            }
            finally { UISettings.Enabled = true; }
        });
        Test("关闭应用和系统动画即时落定不残留透明", () =>
        {
            ResetUi();
            var image = new Image();
            image.Load();
            using var fade = Fade(image);
            image.Source = new BitmapImage();
            HomeMotion.Change(false);
            Assert.Equal(1d, image.Opacity);
            Assert.Equal(0, Storyboard.Created.Last().CompletionSubscriptions);
            HomeMotion.Change(true);
            image.Source = new BitmapImage();
            UISettings.Created.Last().Change(false);
            Assert.Equal(1d, image.Opacity);
            image.Source = new BitmapImage();
            Assert.Equal(2, Storyboard.Created.Count);
        });
        Test("真离树清外部订阅，回收幻影不拆绑定，重入可继续淡入", () =>
        {
            ResetUi();
            var image = new Image();
            image.Load();
            using var fade = Fade(image);
            image.Source = new BitmapImage();
            image.Unload(phantom: true);
            Assert.Equal(1, image.PropertySubscriptions);
            Assert.Equal(1, HomeMotion.Subscriptions);
            image.Source = new BitmapImage();
            Assert.Equal(2, Storyboard.Created.Count);
            image.Unload();
            Assert.Equal(1d, image.Opacity);
            Assert.Equal(0, HomeMotion.Subscriptions);
            Assert.Equal(0, UISettings.Created.Last().Subscriptions);
            image.Load();
            image.Source = new BitmapImage();
            Assert.Equal(3, Storyboard.Created.Count);
            fade.Dispose();
            Assert.Equal(0, image.PropertySubscriptions);
            Assert.Equal(0, HomeMotion.Subscriptions);
            Assert.Equal(1d, image.Opacity);
        });
        Test("ImageBrush晚到只淡入专用图片宿主，保留画刷原有0.55淡底", () =>
        {
            ResetUi();
            var host = new FrameworkElement();
            host.Load();
            var brush = new ImageBrush { Opacity = 0.55 };
            using var fade = Fade(brush, host);
            brush.ImageSource = new BitmapImage();
            Assert.Equal(0.55, brush.Opacity);
            Assert.Equal(0d, host.Opacity);
            var board = Storyboard.Created.Single();
            Assert.True(ReferenceEquals(host, board.Children[0].Target));
            Assert.Equal(1d, board.Children[0].To);
            board.Finish();
            Assert.Equal(0.55, brush.Opacity);
            Assert.Equal(1d, host.Opacity);
            brush.ImageSource = new BitmapImage();
            brush.Fail();
            Assert.Equal(0.55, brush.Opacity);
            Assert.Equal(1d, host.Opacity);
        });
        Test("ImageBrush带内容身份：同一条目重新解码直接落定，换条目或清空后仍淡入", () =>
        {
            ResetUi();
            var host = new FrameworkElement();
            host.Load();
            var brush = new ImageBrush();
            object? identity = new object();
            using var fade = Fade(brush, host, (Func<object?>)(() => identity));
            brush.ImageSource = new BitmapImage();
            var first = Storyboard.Created.Single();
            Assert.Equal(0d, host.Opacity, "首次到图仍从透明淡入");
            first.Finish();
            Assert.Equal(1d, host.Opacity);
            brush.ImageSource = new BitmapImage();
            Assert.Equal(1, Storyboard.Created.Count, "同一条目重读出新位图不能再从透明淡入");
            Assert.Equal(1d, host.Opacity);
            identity = new object();
            brush.ImageSource = new BitmapImage();
            Assert.Equal(2, Storyboard.Created.Count, "换了条目仍淡入");
            Assert.Equal(0d, host.Opacity);
            brush.ImageSource = null;
            Assert.Equal(1d, host.Opacity);
            brush.ImageSource = new BitmapImage();
            Assert.Equal(3, Storyboard.Created.Count, "清空后的下一张仍是首次到图");
        });
        Test("剧集行、音乐卡图与订阅详情封面都按当前内容身份区分清晰度替换与换项", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "global.json"))) directory = directory.Parent;
            Assert.NotNull(directory);
            string Read(string name) => File.ReadAllText(Path.Combine(directory!.FullName, "src", "Momoka.Shell", "Views", name));
            Assert.True(Read("EpisodeRow.xaml.cs").Contains("new ImageArrivalFade(Poster, () => Card)", StringComparison.Ordinal),
                "剧集行封面缺少当前卡片身份");
            Assert.True(Read("CardArtwork.cs").Contains("new ImageArrivalFade(_image, () => _item)", StringComparison.Ordinal),
                "音乐卡图缺少当前项身份");
            var subscription = Read("MoviePilotSubscriptionPage.xaml.cs");
            Assert.True(subscription.Contains("new(DetailPosterBrush, DetailPosterSurface, () => _request)", StringComparison.Ordinal),
                "订阅详情封面缺少当前请求身份");
            Assert.False(subscription.Contains("new(DetailPosterBrush, DetailPosterSurface);", StringComparison.Ordinal),
                "订阅详情封面仍有不带身份的创建入口");
        });
        Test("Storyboard启动失败也清理，不留下透明与完成订阅", () =>
        {
            ResetUi();
            var image = new Image();
            image.Load();
            using var fade = Fade(image);
            Storyboard.ThrowOnBegin = true;
            image.Source = new BitmapImage();
            Assert.Equal(1d, image.Opacity);
            Assert.Equal(0, Storyboard.Created.Single().CompletionSubscriptions);
        });
        Test("详情五个图层只监听在用画面，艺术图淡入，离页清理且重新进入可再次淡入", () =>
        {
            ResetUi();
            var page = new DetailPage();
            var images = new[] { page.PosterImage, page.TitlePlate, page.FooterBanner };
            foreach (var image in images) image.Load();
            page.StoreArt.Load();
            page.StoreBackdropPicture.Load();
            page.Watch();
            page.Watch();
            foreach (var image in images) image.Source = new BitmapImage();
            Assert.Equal(1, page.StoreArtImageBrush.PropertySubscriptions);
            Assert.Equal(0, page.StoreArt.PropertySubscriptions);
            Assert.Equal(1, page.StoreBackdropImageBrush.PropertySubscriptions);
            page.StoreArtImageBrush.ImageSource = new BitmapImage();
            Assert.Equal(0d, page.StoreArt.Opacity);
            page.StoreBackdropImageBrush.ImageSource = new BitmapImage();
            Assert.True(page.ArtworkArrivalRunning);
            Assert.Equal(5, Storyboard.Created.Count);
            Assert.Equal(5, HomeMotion.Subscriptions);
            page.Release();
            Assert.False(page.ArtworkArrivalRunning);
            Assert.Equal(1d, page.StoreArt.Opacity);
            Assert.Equal(0, page.StoreArtImageBrush.PropertySubscriptions);
            Assert.Equal(0, HomeMotion.Subscriptions);
            Assert.Equal(1d, page.StoreBackdropPicture.Opacity);
            Assert.Equal(0, page.StoreBackdropImageBrush.PropertySubscriptions);
            foreach (var image in images)
            {
                Assert.Equal(0, image.PropertySubscriptions);
                Assert.Equal(1d, image.Opacity);
            }
            page.Watch();
            Assert.False(page.ArtworkArrivalRunning, "已有缓存Source保持可见");
            page.PosterImage.Source = new BitmapImage();
            Assert.True(page.ArtworkArrivalRunning);
            page.Release();
            Assert.Equal(0, HomeMotion.Subscriptions);
        });
        Test("关联封面高清替换保持不透明，新页面停留恢复正常淡入", () =>
        {
            ResetUi();
            var page = new DetailPage();
            page.PosterImage.Load();
            page.Watch();
            page.PosterImage.Source = new BitmapImage();
            Assert.Equal(0d, page.PosterImage.Opacity);
            page.StopConnectedPosterArrival();
            Assert.Equal(1d, page.PosterImage.Opacity);
            var count = Storyboard.Created.Count;
            page.PosterImage.Source = new BitmapImage();
            Assert.Equal(count, Storyboard.Created.Count);
            Assert.Equal(1d, page.PosterImage.Opacity);
            page.Release();
            page.Watch();
            page.PosterImage.Source = new BitmapImage();
            Assert.Equal(0d, page.PosterImage.Opacity);
            page.Release();
        });
        Test("真实源封面保留方法在离树清图时保持可见，释放与回收换卡不借旧图", () =>
        {
            ResetUi();
            var poster = new PosterCard { Card = new CardItem() };
            poster.Poster.Load();
            var picture = new BitmapImage();
            poster.Card.Poster = picture;
            poster.Poster.Source = picture;
            var release = poster.RetainConnectedPoster();
            Assert.Equal(1d, poster.Poster.Opacity);
            poster.Card.Poster = null;
            poster.Poster.Source = null;
            Assert.True(ReferenceEquals(picture, poster.Poster.Source));
            Assert.Equal(1d, poster.Poster.Opacity);
            release();
            Assert.Null(poster.Poster.Source);
            poster.Card.Poster = picture;
            poster.Poster.Source = picture;
            release = poster.RetainConnectedPoster();
            poster.Card = new CardItem();
            poster.Poster.Source = null;
            Assert.Null(poster.Poster.Source);
            release();
            Assert.Null(poster.Poster.Source);
        });
        Test("真实详情封面交接在网络门控前显示并先更新尺寸，离页和错项不借图", () =>
        {
            var gate = Gate();
            var vm = new DetailArtworkFixture();
            UseGate(vm, gate.Task);
            var item = Item();
            var load = vm.Start(item);
            var picture = new BitmapSource { PixelWidth = 170, PixelHeight = 255 };
            Assert.True(vm.UseConnectedPoster(item, picture));
            Assert.True(ReferenceEquals(picture, vm.StillImage));
            Assert.Equal((170, 255), vm.RefittedPixels!.Value);
            Assert.Equal(0, vm.DecodeRequests);
            Assert.False(vm.UseConnectedPoster(new EmbyItem { Id = "another-item" }, new BitmapSource()));
            vm.Cancel();
            Assert.False(vm.UseConnectedPoster(item, new BitmapSource()));
            gate.SetResult();
            Await(load);
        });
        foreach (var decoding in new[] { false, true })
            Test($"动态海报交给详情后同图首帧不能盖掉第三帧，{(decoding ? "解码中" : "门控前")}", () =>
            {
                var gate = Gate();
                var vm = new DetailArtworkFixture { HoldDecode = decoding };
                if (!decoding) UseGate(vm, gate.Task);
                var load = vm.Start(Item());
                Assert.Equal(decoding ? 1 : 0, vm.StillDecodeRequests);
                var frame = new WriteableBitmap(160, 240) { PixelWidth = 160, PixelHeight = 240 };
                frame.PixelBuffer.Bytes[0] = 3;
                // 卡片与详情请求可能各持同一媒体条目的不同对象。
                Assert.True(vm.UseConnectedPoster(Item(), frame));
                if (decoding) vm.DecodeRelease.SetResult(new());
                else gate.SetResult();
                Await(load);
                Assert.True(ReferenceEquals(frame, vm.StillImage), "同图的静态解码结果覆盖了交接帧");
                Assert.Equal((byte)3, frame.PixelBuffer.Bytes[0]);
                Assert.Equal((160, 240), vm.RefittedPixels!.Value);
                Assert.Equal(decoding ? 1 : 0, vm.StillDecodeRequests);
                Assert.NotNull(vm.StillColorPixels);
                Assert.NotNull(vm.PlateImage);
                Assert.False(vm.StillPending);
            });
        Test("静态海报交接后仍用详情高清图和它的尺寸", () =>
        {
            var vm = new DetailArtworkFixture { HoldDecode = true };
            var item = Item();
            var load = vm.Start(item);
            Assert.True(vm.UseConnectedPoster(item, new BitmapImage { PixelWidth = 160, PixelHeight = 240 }));
            var full = new BitmapImage { PixelWidth = 260, PixelHeight = 390 };
            vm.DecodeRelease.SetResult(full);
            Await(load);
            Assert.True(ReferenceEquals(full, vm.StillImage));
            Assert.Equal((260, 390), vm.RefittedPixels!.Value);
        });
        Test("同条目换了主图标签或图片归属时拒绝旧帧，当前海报照常加载", () =>
        {
            var vm = new DetailArtworkFixture { HoldDecode = true };
            var load = vm.Start(Item());
            var old = Item();
            old.ImageTags[EmbyImageStore.Primary] = "obsolete";
            Assert.False(vm.UseConnectedPoster(old, new WriteableBitmap(160, 240)));
            var other = Item();
            other.PrimaryImageItemId = "another-owner";
            Assert.False(vm.UseConnectedPoster(other, new WriteableBitmap(160, 240)));
            Assert.Null(vm.StillImage);
            var current = new BitmapImage();
            vm.DecodeRelease.SetResult(current);
            Await(load);
            Assert.True(ReferenceEquals(current, vm.StillImage));
        });
        foreach (var change in new[] { "换徽标", "换主图", "换条目", "换图片归属", "离页重进" })
            Test($"动态海报交接后{change}，只保留本次访问的同一张主图，旧请求迟到不能覆盖", () =>
            {
                var vm = new DetailArtworkFixture { HoldDecode = true };
                var item = Item();
                var stale = vm.Start(item);
                Assert.False(stale.IsCompleted);
                Assert.Equal(1, vm.StillDecodeRequests);
                var frame = new WriteableBitmap(160, 240);
                Assert.True(vm.UseConnectedPoster(item, frame));
                var next = Item();
                switch (change)
                {
                    case "换徽标": next.ImageTags[EmbyImageStore.Logo] = "new-logo"; break;
                    case "换主图": next.ImageTags[EmbyImageStore.Primary] = "updated"; break;
                    case "换条目":
                        next.Id = "other";
                        next.PrimaryImageItemId = item.Id;
                        break;
                    case "换图片归属": next.PrimaryImageItemId = "new-owner"; break;
                    case "离页重进":
                        vm.Cancel();
                        vm.Reactivate();
                        break;
                }
                vm.HoldDecode = false;
                var gate = Gate();
                UseGate(vm, gate.Task);
                var load = vm.Start(next);
                if (change == "换徽标") Assert.True(ReferenceEquals(frame, vm.StillImage));
                else Assert.Null(vm.StillImage);
                gate.SetResult();
                Await(load);
                Assert.Equal(change == "换徽标" ? 1 : 2, vm.StillDecodeRequests);
                var current = vm.StillImage;
                if (change == "换徽标") Assert.True(ReferenceEquals(frame, current));
                else Assert.True(current is BitmapImage);
                Assert.NotNull(vm.PlateImage);
                vm.DecodeRelease.SetResult(new());
                Await(stale);
                Assert.True(ReferenceEquals(current, vm.StillImage));
                Assert.False(vm.StillPending);
            });
        AnimatedPosterTests.Register();
        ArtworkScrollTests.Register();
        return Run();
    }
    private static EmbyItem Item() => new()
    {
        Id = "fixture",
        Name = "文字先显示",
        Type = EmbyItemType.Movie,
        ImageTags = new(StringComparer.Ordinal) { [EmbyImageStore.Logo] = "logo", [EmbyImageStore.Primary] = "cover" }
    };
    private static TaskCompletionSource Gate()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Native Frame callbacks do not inherit the caller's AsyncLocal context.
        BrowsePresentation.Gate = Task.CompletedTask;
        return release;
    }
    private static void UseGate(DetailArtworkFixture vm, Task gate)
    {
        var method = typeof(DetailArtworkFixture).GetMethod("UseImagePresentation", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new AssertionException("生产VM缺少显式页面门控入口");
        method.Invoke(vm, [gate]);
    }
    // The standalone offline runner deliberately waits at its console boundary, never in production UI.
#pragma warning disable RS0030
    private static void Await(Task task) => task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
#pragma warning restore RS0030
    private static IDisposable Fade(params object[] args)
    {
        var type = typeof(Program).Assembly.GetType("Momoka.Shell.Views.ImageArrivalFade")
            ?? throw new AssertionException("生产ImageArrivalFade不存在");
        return (IDisposable)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null, args: args, culture: null)!;
    }
    private static void ResetUi()
    {
        Storyboard.Created.Clear();
        Storyboard.ThrowOnBegin = false;
        UISettings.Enabled = true;
        HomeMotion.PreferenceEnabled = true;
        Assert.Equal(0, HomeMotion.Subscriptions, "前一个控件必须已清理外部订阅");
    }
}
