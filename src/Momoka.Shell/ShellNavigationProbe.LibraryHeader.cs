using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task LibraryHeaderPolishAsync()
    {
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin })
        {
            using var fixture = CreateFixture();
            var poster = await FixtureImageAsync();
            fixture.Transport.Reply = (request, _) => Task.FromResult(kind == MediaServerKind.Jellyfin
                ? JellyfinResponse(request, poster) : ResumeResponse(request));
            await fixture.SelectAsync(kind: kind);
            var frame = new Frame();
            _root.Children.Add(frame);
            try
            {
                frame.Navigate(typeof(LibraryPage), LibraryRequest.ForRow(fixture.Services, HomeLayout.HomeRowTarget.Resume));
                var page = (LibraryPage)frame.Content;
                await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
                await RequireLibraryInsetsAsync(page, fixture);
                foreach (var width in new[] { 1132, 760, 600 })
                {
                    ResizeProbeClient(width, 800);
                    await LayoutAsync(page);
                    var toolbar = Get<Grid>(page, "ToolbarSurface");
                    var controls = toolbar.TransformToVisual(page).TransformBounds(new(0, 0, toolbar.ActualWidth, toolbar.ActualHeight));
                    var title = Get<TextBlock>(page, "LibraryTitle");
                    Require(title.FontSize == (double)Application.Current.Resources["EgHeaderFontSize"], "继续观看标题没有使用页面标题 36 刻度");
                    Require(Math.Abs(controls.Left - Get<Grid>(page, "PageRoot").Margin.Left) <= 2, "继续观看工具条没有左对齐");
                    RequireResumeGap(page, controls.Bottom);
                    if (width == 1132)
                    {
                        var content = Get<Grid>(page, "EmbyContent");
                        var margin = content.Margin;
                        var rejected = false;
                        try
                        {
                            content.Margin = new Thickness(0, 128, 0, 0);
                            await LayoutAsync(page);
                            try { RequireResumeGap(page, controls.Bottom); }
                            catch (InvalidOperationException) { rejected = true; }
                        }
                        finally { content.Margin = margin; }
                        Require(rejected, "继续观看大空档反例未被检测");
                        await LayoutAsync(page);
                        RequireResumeGap(page, controls.Bottom);
                    }
                    await SaveProbeScreenAsync($"library-resume-header-{kind}-{width}-screen.png");
                }
            }
            finally
            {
                (frame.Content as IShellContent)?.Release();
                frame.Content = null;
                _root.Children.Remove(frame);
            }

            HttpResponseMessage ResumeResponse(HttpRequestMessage request)
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.Contains("/Images/", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(poster) };
                if (path.EndsWith("/Items/Resume", StringComparison.Ordinal))
                    return Json(new { Items = new[] { Item("resume", EmbyItemType.Movie) }, TotalRecordCount = 1 });
                return FakeTransport.Standard(request);
            }
        }
    }

    private async Task RequireLibraryInsetsAsync(LibraryPage page, Fixture fixture)
    {
        await LayoutAsync(page);
        var ui = fixture.Settings.Ui;
        var originalImmersive = ui.EnableImmersive;
        try
        {
            await ApplyModeAsync(immersive: false);
            foreach (var width in new[] { 719, 720, 721, 719 })
            {
                var scale = page.XamlRoot.RasterizationScale;
                var targetPixels = (int)Math.Round(width * scale);
                ResizeProbeClient(width, 800);
                await UntilAsync(() => _window!.ClientSize.Width == targetPixels
                    && Math.Abs(page.XamlRoot.Size.Width - targetPixels / scale) < 0.75);
                await LayoutAsync(page);
                var actualWidth = page.XamlRoot.Size.Width;
                // 非整数缩放下按实际客户区宽度判断，能正好到 720 时必须落在 35 这一档。
                Require(width == 720 || (actualWidth < 720) == (width < 720),
                    $"库页未缩放到断点的预期一侧（请求 {width}，实际 {actualWidth:0.##} DIP）");
                var expected = actualWidth < 720 ? 25d : 35d;
                RequireInsets(expected, expected, $"商店 {width}");
            }

            await ApplyModeAsync(immersive: true);
            RequireInsets(32, 20, "同窗口切至沉浸");
            await ApplyModeAsync(immersive: false);
            RequireInsets(25, 25, "同窗口切回商店");
        }
        finally
        {
            ui.EnableImmersive = originalImmersive;
            ShellPrefs.ApplyAppearance(ui);
        }

        async Task ApplyModeAsync(bool immersive)
        {
            ui.EnableImmersive = immersive;
            ShellPrefs.ApplyAppearance(ui);
            await LayoutAsync(page);
        }

        void RequireInsets(double headerInset, double wallRightInset, string stage)
        {
            var header = Get<Grid>(page, "HeaderGrid");
            var headerStart = header.TransformToVisual(page).TransformPoint(new(0, 0)).X;
            var headerEndGap = page.ActualWidth - headerStart - header.ActualWidth;
            var wall = Get<ItemsView>(page, "CardWall");
            var wallStart = wall.TransformToVisual(page).TransformPoint(new(0, 0)).X;
            var wallContentLeft = wallStart + wall.Padding.Left;
            var wallContentRight = page.ActualWidth - wallStart - wall.ActualWidth + wall.Padding.Right;
            var scrollStart = page.TableScroll.TransformToVisual(page).TransformPoint(new(0, 0)).X;
            var scrollRight = page.ActualWidth - scrollStart - page.TableScroll.ActualWidth;
            var reading = $"{stage}，窗口 {page.XamlRoot.Size.Width:0.##} DIP，页头 {headerStart:0.##}/{headerEndGap:0.##}，"
                + $"卡墙内容 {wallContentLeft:0.##}/{wallContentRight:0.##}，滚动视口距右沿 {scrollRight:0.##}";
            Log.Info("媒体库边距探针", reading);
            Require(!page.AlphaShown && wall.ActualWidth > 0 && wall.ActualHeight > 0, $"夹具未显示无字母条的卡墙（{reading}）");
            Require(Math.Abs(headerStart - headerInset) <= 1 && Math.Abs(headerEndGap - headerInset) <= 1
                && Math.Abs(wallContentLeft - headerInset) <= 1 && Math.Abs(wallContentRight - wallRightInset) <= 1
                && Math.Abs(scrollRight) <= 1, $"库页左右边距或滚动视口错位（{reading}）");
        }
    }

    private static void RequireResumeGap(LibraryPage page, double toolbarBottom) =>
        Require(Math.Abs(PosterTop(page) - toolbarBottom - 28) <= 2,
            "继续观看仍有隐藏行占位或不是28DIP间距");
}
