using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;

namespace Momoka.Shell.Views
{
    public sealed partial class MusicLibraryPage
    {
        internal void TestShadeLoaded(FrameworkElement shade) => OnCoverShadeLoaded(shade, new RoutedEventArgs());
        internal void TestShadeUnloaded(FrameworkElement shade) => OnCoverShadeUnloaded(shade, new RoutedEventArgs());
    }
}

namespace Momoka.Tests
{
    internal static partial class Program
    {
        private static PointerRoutedEventArgs HoverPointerEvent(PointerDeviceType device = PointerDeviceType.Mouse)
            => new() { Pointer = { PointerDeviceType = device } };

        private static (Grid Cover, Border Shade, MusicLibraryPage Page, ScrollViewer Scroll) NewMaskTile(int width, int height)
        {
            Native.PointerAvailable = true;
            Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
            HoverScrollGate.Shared.Reset();
            var scroll = new ScrollViewer();
            var cover = new Grid { ActualWidth = width, ActualHeight = height, TreeParent = scroll };
            var shade = new Border { ActualWidth = width, ActualHeight = height, TreeParent = cover, IsHitTestVisible = false, Opacity = 0 };
            var page = new MusicLibraryPage();
            page.TestShadeLoaded(shade);
            return (cover, shade, page, scroll);
        }

        private static void RegisterHoverMaskTests()
        {
            Test("音乐墙滚动到页头后面时，裁掉的封面不能亮起或被补发的进入重新点亮", () =>
            {
                var (cover, shade, _, scroll) = NewMaskTile(170, 170);
                scroll.Origin = new(0, 31);
                scroll.RaiseViewChanged();
                cover.Enter(HoverPointerEvent());
                Assert.Equal(0d, shade.Opacity);
                Native.PointerPosition.Y = 31;
                scroll.RaiseViewChanged();
                Assert.Equal(HoverMask.ShadeOpacity, shade.Opacity);
                scroll.ActualWidth = 20;
                scroll.RaiseViewChanged();
                Assert.Equal(0d, shade.Opacity);
                HoverMask.Detach(shade);
            });

            Test("音乐遮罩：只给真实移入移出建时钟，滚动同帧落定，回收后不再订阅", () =>
            {
                var (cover, shade, page, scroll) = NewMaskTile(170, 170);
                var before = FeedbackMotion.Started;
                var running = FeedbackMotion.Running;
                cover.Enter(HoverPointerEvent());
                cover.Enter(HoverPointerEvent());
                Assert.Equal(before + 1, FeedbackMotion.Started);
                Assert.Equal(running + 1, FeedbackMotion.Running);
                scroll.RaiseViewChanged();
                Assert.Equal(running, FeedbackMotion.Running);
                Assert.Equal(HoverMask.ShadeOpacity, shade.Opacity);
                Native.PointerPosition = new NativePoint { X = 500, Y = 500 };
                for (var i = 0; i < 40; i++) scroll.RaiseViewChanged();
                Assert.Equal(before + 1, FeedbackMotion.Started);
                Assert.Equal(0d, shade.Opacity);
                HoverScrollGate.Shared.Reset();
                cover.Enter(HoverPointerEvent());
                var outside = HoverPointerEvent();
                outside.Point.Position = new Windows.Foundation.Point(230, 240);
                cover.Exit(outside);
                cover.Exit(outside);
                Assert.Equal(before + 3, FeedbackMotion.Started);
                HoverMask.Detach(shade);
                Assert.Equal(running, FeedbackMotion.Running);
                Assert.Equal(0, scroll.Listeners);
                var image = new Image { Tag = false };
                cover.Children.Add(image);
                page.TestShadeLoaded(shade);
                Assert.False(HoverMask.TryGet(shade, out _), "池中误报 Loaded 不能重挂滚动监听");
                image.Tag = true;
                page.TestShadeLoaded(shade);
                Assert.Equal(1, scroll.Listeners);
                HoverMask.Detach(shade);
            });

            Test("音乐封面换父级即放手旧封面，带根的失联模板也须退出悬停", () =>
            {
                var (cover, shade, page, scroll) = NewMaskTile(44, 44);
                cover.Enter(HoverPointerEvent());
                var next = new ScrollView();
                var other = new Grid { TreeParent = next };
                shade.TreeParent = other;
                page.TestShadeLoaded(shade);
                Assert.Equal(0d, shade.Opacity);
                Assert.Equal(0, scroll.Listeners);
                cover.Enter(HoverPointerEvent());
                Assert.Equal(0d, shade.Opacity);
                other.Enter(HoverPointerEvent());
                Assert.Equal(HoverMask.ShadeOpacity, shade.Opacity);
                shade.XamlRoot!.Content = next;
                shade.IsLoaded = false;
                page.TestShadeUnloaded(shade);
                Assert.Equal(1, next.Listeners);
                other.TreeParent = null;
                page.TestShadeUnloaded(shade);
                Assert.Equal(0, next.Listeners);
                Assert.Equal(0d, shade.Opacity);
                Assert.False(HoverMask.TryGet(shade, out _));
            });

            Test("音乐封面遮罩：曲目缩略图与封面墙共用暗罩，指针进入显示、离开收回", () =>
            {
                var (cover, shade, page, _) = NewMaskTile(44, 44);
                Assert.True(HoverMask.TryGet(shade, out var mask));
                Assert.Equal(0d, shade.Opacity);
                cover.Enter(HoverPointerEvent());
                Assert.True(mask!.Hovered);
                Assert.Equal(HoverMask.ShadeOpacity, shade.Opacity);
                Assert.False(shade.IsHitTestVisible);

                // 子元素冒泡出来的 PointerExited 但坐标仍在封面里：维持遮罩。
                var inside = HoverPointerEvent();
                inside.Point.Position = new Windows.Foundation.Point(10, 10);
                cover.Exit(inside);
                Assert.True(mask.Hovered);
                Assert.Equal(HoverMask.ShadeOpacity, shade.Opacity);

                var outside = HoverPointerEvent();
                outside.Point.Position = new Windows.Foundation.Point(80, 80);
                cover.Exit(outside);
                Assert.False(mask.Hovered);
                Assert.Equal(0d, shade.Opacity);

                // 只认鼠标：触控/触控笔不留下悬停遮罩。
                foreach (var device in new[] { PointerDeviceType.Touch, PointerDeviceType.Pen })
                {
                    cover.Enter(HoverPointerEvent(device));
                    Assert.False(mask.Hovered);
                    Assert.Equal(0d, shade.Opacity);
                }

                shade.XamlRoot = null;
                page.TestShadeUnloaded(shade);
                Assert.False(HoverMask.TryGet(shade, out _));
                Assert.Equal(0d, shade.Opacity);
            });

            Test("音乐封面遮罩：幻影离树保留悬停，真离树后同一暗罩只跟随新封面和滚动祖先", () =>
            {
                var (cover, shade, page, scroll) = NewMaskTile(44, 44);
                cover.Enter(HoverPointerEvent());
                Assert.True(HoverMask.TryGet(shade, out var original) && original!.Hovered);
                page.TestShadeUnloaded(shade);
                Assert.True(HoverMask.TryGet(shade, out var retained) && ReferenceEquals(original, retained));
                Assert.Equal(HoverMask.ShadeOpacity, shade.Opacity);
                page.TestShadeLoaded(shade);
                Assert.True(HoverMask.TryGet(shade, out var same) && ReferenceEquals(original, same));

                shade.XamlRoot = null;
                page.TestShadeUnloaded(shade);
                Assert.False(HoverMask.TryGet(shade, out _));
                Assert.False(original!.Hovered);
                Assert.Equal(0d, shade.Opacity);

                var nextScroll = new ScrollViewer();
                var nextCover = new Grid { TreeParent = nextScroll, ActualWidth = 44, ActualHeight = 44 };
                shade.TreeParent = nextCover;
                shade.XamlRoot = nextCover.XamlRoot;
                page.TestShadeLoaded(shade);
                Assert.True(HoverMask.TryGet(shade, out var current) && !ReferenceEquals(original, current));
                cover.Enter(HoverPointerEvent());
                scroll.RaiseViewChanged();
                Assert.False(HoverScrollGate.Shared.IsBlocked || current!.Hovered);
                Assert.Equal(0d, shade.Opacity);

                nextCover.Enter(HoverPointerEvent());
                Assert.Equal(HoverMask.ShadeOpacity, shade.Opacity);
                Native.PointerPosition = new NativePoint { X = 500, Y = 500 };
                nextScroll.RaiseViewChanged();
                Assert.True(HoverScrollGate.Shared.IsBlocked);
                Assert.False(current!.Hovered);
                Assert.Equal(0d, shade.Opacity);
                shade.XamlRoot = null;
                page.TestShadeUnloaded(shade);
            });

            Test("音乐封面遮罩：滚动锁住静止指针后补发的进入／离开以物理光标为准", () =>
            {
                var (cover, shade, _, scroll) = NewMaskTile(170, 170);
                Assert.True(HoverMask.TryGet(shade, out var mask));

                // 指针停在封面外（此处离封面很远），滚动锁住指针位置；随后补发的进入不得亮起遮罩。
                Native.PointerPosition = new NativePoint { X = 500, Y = 500 };
                scroll.RaiseViewChanged();
                cover.Enter(HoverPointerEvent());
                Assert.False(mask!.Hovered, "物理光标不在封面上的补发进入不应显示遮罩");
                Assert.Equal(0d, shade.Opacity);

                // 静止指针压在封面上滚过：遮罩立即亮起并锁住指针位置。
                Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
                scroll.RaiseViewChanged();
                Assert.True(mask.Hovered);
                Assert.True(HoverScrollGate.Shared.IsBlocked);

                // 滞后的离开事件（事件坐标在封面外）但物理光标仍压在封面上：不收回遮罩。
                var outside = HoverPointerEvent();
                outside.Point.Position = new Windows.Foundation.Point(220, 220);
                cover.Exit(outside);
                Assert.True(mask.Hovered, "物理光标仍在封面上的补发离开不应收回遮罩");
                Assert.Equal(HoverMask.ShadeOpacity, shade.Opacity);

                // 物理光标真的移开：离开事件解除闸门并收回遮罩。
                Native.PointerPosition = new NativePoint { X = 500, Y = 500 };
                cover.Exit(outside);
                Assert.False(mask.Hovered);
                Assert.Equal(0d, shade.Opacity);
            });

            Test("音乐封面遮罩：滚轮滚过静止指针立即切换遮罩，不等待补发指针事件", () =>
            {
                var (_, shade, _, scroll) = NewMaskTile(170, 170);
                Assert.True(HoverMask.TryGet(shade, out var mask));
                scroll.RaiseViewChanged();
                Assert.True(mask!.Hovered);
                Assert.Equal(HoverMask.ShadeOpacity, shade.Opacity);

                // 滚走：物理光标离开封面，没有 Exit 事件；滚动回调立即收回。
                Native.PointerPosition = new NativePoint { X = 500, Y = 500 };
                scroll.RaiseViewChanged();
                Assert.False(mask.Hovered);
                Assert.Equal(0d, shade.Opacity);

                // 滚回来：静止指针下再次立即亮起。
                Native.PointerPosition = new NativePoint { X = 20, Y = 30 };
                scroll.RaiseViewChanged();
                Assert.True(mask.Hovered);
                Assert.Equal(HoverMask.ShadeOpacity, shade.Opacity);

                // 已有悬停态时内容滚走，同一拍收回。
                Native.PointerPosition = new NativePoint { X = 200, Y = 200 };
                scroll.RaiseViewChanged();
                Assert.False(mask.Hovered);
                Assert.Equal(0d, shade.Opacity);
            });
        }
    }
}
