using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
        private static (Grid Cover, Border Shade, MusicLibraryPage Page, ScrollViewer Scroll) NewMaskTile(int width, int height)
        {
            ResetHoverCursor(20, 30);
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
                cover.Enter(HoverPointerEvent(Microsoft.UI.Input.PointerDeviceType.Touch));
                Assert.False(mask.Hovered);
                Assert.Equal(0d, shade.Opacity);

                shade.XamlRoot = null;
                page.TestShadeUnloaded(shade);
                Assert.False(HoverMask.TryGet(shade, out _));
                Assert.Equal(0d, shade.Opacity);
            });

            Test("音乐封面遮罩：滚轮滚过静止指针立即切换遮罩，不等待补发指针事件", () =>
            {
                var (cover, shade, _, scroll) = NewMaskTile(170, 170);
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
