using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using Clock = Momoka.Shell.Views.Environment;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ArtworkScrollTests
{
    internal static void Register()
    {
        Case("键盘或滚动条移动后再到图不闪空，附近的新项跟随同一滚动窗口", () =>
        {
            var viewer = new ScrollViewer();
            var image = Attach(viewer);
            try
            {
                viewer.Change(0, 42);
                image.Source = new BitmapImage();
                Ready(image, .8);
                image.Unload();
                image.Source = null;
                image.Load();
                Clock.TickCount64 += HoverScrollGate.ScrollSnapWindowMs;
                image.Source = new BitmapImage();
                Ready(image, .8);
                image.Source = null;
                Clock.TickCount64++;
                image.Source = new BitmapImage();
                Assert.Equal(0d, image.Opacity);
                Storyboard.Created.Single().Finish();
                Ready(image, .8);
            }
            finally { image.Unload(); }
        });
        Case("另一列表滚动不打断当前图，静止列表的晚到图片仍淡入", () =>
        {
            var left = new ScrollViewer();
            var right = new ScrollViewer();
            var image = Attach(left);
            var other = Attach(right);
            try
            {
                right.Change(0, 1);
                HoverScrollGate.Shared.Scrolled(0, 0, Clock.TickCount64);
                image.Source = new BitmapImage();
                var board = Storyboard.Created.Single();
                right.Change(0, 2);
                Assert.True(board.Running);
                left.Change(0, 2);
                Ready(image, .8);
                Assert.False(board.Running);
                Assert.Equal(0, board.CompletionSubscriptions);
                Assert.Equal(0, HomeMotion.Subscriptions);
            }
            finally { image.Unload(); other.Unload(); }
        });
        Case("横纵嵌套的任一面移动都终止画刷淡入，重复静止通知不打断，旧完成不影响新图", () =>
        {
            var outer = new ScrollView();
            var inner = new ScrollViewer { Parent = outer };
            var brush = new ImageBrush();
            var host = new Border { Background = brush, Parent = new Grid { Parent = inner }, Opacity = .6 };
            host.Load();
            ArtworkArrival.SetIsEnabled(host, true);
            try
            {
                brush.ImageSource = new BitmapImage();
                var first = Storyboard.Created.Single();
                inner.Change(0, 0);
                outer.Change(0, 0);
                Assert.True(first.Running);
                outer.Change(0, 30);
                Ready(host, .6);
                brush.ImageSource = null;
                brush.ImageSource = new BitmapImage();
                Ready(host, .6);
                Clock.TickCount64 += HoverScrollGate.ScrollSnapWindowMs + 1;
                brush.ImageSource = null;
                brush.ImageSource = new BitmapImage();
                first.Finish();
                Assert.Equal(0d, host.Opacity);
                inner.Change(20, 0);
                Ready(host, .6);
                Assert.Equal(2, Storyboard.Created.Count);
            }
            finally { ArtworkArrival.SetIsEnabled(host, false); }
            Assert.Equal(0, outer.Subscriptions);
            Assert.Equal(0, inner.Subscriptions);
            Assert.Equal(0, brush.PropertySubscriptions);
        });
        Case("图片回收重挂换滚动面，旧滚动不再中断新图，父级入场与禁动画保持直达", () =>
        {
            var old = new ScrollViewer();
            var next = new ScrollViewer();
            var image = Attach(old);
            try
            {
                image.Source = new BitmapImage();
                image.Unload(phantom: true);
                Assert.Equal(0, old.Subscriptions);
                image.Source = null;
                image.Parent = next;
                image.Load();
                HomeMotion.Entering = next;
                image.Source = new BitmapImage();
                Ready(image, .8);
                HomeMotion.Entering = null;
                HomeMotion.Change(false);
                image.Source = null;
                image.Source = new BitmapImage();
                Ready(image, .8);
                HomeMotion.Change(true);
                image.Source = null;
                image.Source = new BitmapImage();
                old.Change(0, 5);
                Assert.Equal(0d, image.Opacity);
                next.Change(0, 2);
                Ready(image, .8);
            }
            finally { image.Unload(); }
            Assert.Equal(0, next.Subscriptions);
        });
        Case("同一滚动面只挂一份原生事件，首次滚动让所有播放中的图就地落定，末张解绑后归零", () =>
        {
            var viewer = new ScrollViewer();
            var images = Enumerable.Range(0, 200).Select(_ => Attach(viewer)).ToArray();
            try
            {
                foreach (var image in images)
                {
                    image.Load();
                    image.Source = new BitmapImage();
                }
                Assert.Equal(images.Length, Storyboard.Created.Count);
                Assert.Equal(1, viewer.Subscriptions);
                images[0].Unload();
                Assert.Equal(1, viewer.Subscriptions);
                viewer.Change(0, 17);
                foreach (var image in images) Ready(image, .8);
                Assert.Equal(0, HomeMotion.Subscriptions);
                Assert.True(Storyboard.Created.All(board => !board.Running && board.CompletionSubscriptions == 0));
            }
            finally { foreach (var image in images) image.Unload(); }
            Assert.Equal(0, viewer.Subscriptions);
        });
    }

    private static void Case(string name, Action run) => Test(name, () =>
    {
        Storyboard.Created.Clear();
        UISettings.Enabled = true;
        Clock.TickCount64 = 1000;
        try { run(); }
        finally
        {
            HomeMotion.Entering = null;
            HomeMotion.PreferenceEnabled = true;
            HoverScrollGate.Shared.Reset();
        }
        Assert.Equal(0, HomeMotion.Subscriptions);
    });

    private static Image Attach(FrameworkElement parent)
    {
        var image = new Image { Parent = parent, Opacity = .8 };
        ArtworkArrival.SetIsEnabled(image, true);
        image.Load();
        return image;
    }

    private static void Ready(FrameworkElement host, double opacity)
    {
        Assert.Null(ArtworkArrival.CurrentBoard(host));
        Assert.Equal(opacity, host.Opacity);
    }
}
