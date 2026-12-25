using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static class PosterResumeTests
{
    internal static void Register(Action<string, Action> test)
    {
        test("poster/rebind-cancels-preview-before-caption-wakeup", () =>
        {
            var poster = new PosterCard();
            var host = poster.HoverHost;
            var hover = host.Session!;
            poster.ChangeCard(new CardItem());
            hover.OnPointerEntered(isMouse: true);
            host.Clock = 500;
            host.FireDwellTimer();
            Require(host.RequestedOpenPreviews == 1, "换卡前应已请求预览");
            hover.OnPreviewOpened();
            var notified = false;
            poster.CaptionGeometryChanged += (_, _) =>
            {
                notified = true;
                Require(!hover.Hovered && !hover.IsPreviewOpen && host.LastCloseImmediate,
                    "通知主页重算字幕前应已收起上张卡的操作层与预览");
            };
            poster.ChangeCard(new CardItem());
            Require(notified && poster.LayerLoads == 0, "换卡须通知裁切线且不提前创建图层");
            hover.OnPointerEntered(isMouse: true);
            Require(host.DwellRunning && host.DwellDelayMs == 500, "新卡应重新开始静止计时");
        });
        test("poster/reuse-loads-only-required-layers-and-clears-inactive-images", () =>
        {
            var poster = new PosterCard();
            poster.ChangeCard(new CardItem());
            Require(poster.CardVisit == 1 && poster.WatchedGlyphs is null && poster.FavoriteGlyphs is null,
                "首次绑定应更新回执代次，且不能提前创建操作层");
            Require(poster.LayerLoads == 0, "普通卡片不应创建专用图层");
            poster.ChangeCard(new CardItem { FolderCollage = true });
            var folder = poster.FolderTiles;
            Require(poster.LayerLoads == 1 && folder?.Visibility == Visibility.Visible, "首次换卡只需文件夹层");
            poster.ChangeCard(new CardItem { LibraryWall = true });
            Require(folder?.Visibility == Visibility.Collapsed && poster.LibraryTiles?.Visibility == Visibility.Visible, "换媒体库后仍显示旧拼图");
            poster.ChangeCard(new CardItem { FnNasWide = true });
            Require(poster.LibraryTiles?.Visibility == Visibility.Collapsed && poster.WideBackground?.Visibility == Visibility.Visible, "横卡底图未接手");
            poster.ChangeCard(new CardItem { FolderCollage = true });
            Require(poster.LayerLoads == 3 && ReferenceEquals(folder, poster.FolderTiles) && folder?.Visibility == Visibility.Visible
                && poster.WideBackground?.Visibility == Visibility.Collapsed, "回收后应复用原文件夹层");
            poster.ChangeCard();
            Require(folder?.Visibility == Visibility.Collapsed, "空绑定不能显示旧拼图");
            var image = new BitmapImage();
            Require(ReferenceEquals(image, PosterCard.ReadSource(true, image)) && PosterCard.ReadSource(false, image) is null
                && PosterCard.ReadSource(true, null) is null, "隐藏图层不能持有图源");
        });
        test("poster/return-reclaims-current-container-before-old-release", () =>
        {
            var oldContainer = new object();
            var poster = new PosterDemandFixture { XamlRoot = new object() };
            poster.Card.ClaimCard(oldContainer);
            poster.Card.Poster = new object();
            var retained = poster.Card.Poster;
            poster.Request();
            poster.Card.ReleasePoster(oldContainer, keepWaiting: false);
            Require(ReferenceEquals(retained, poster.Card.Poster),
                "返回容器恢复后，旧容器迟到放手不能清掉仍显示的封面");
            Require(poster.Card.IsHeldBy(poster), "返回容器必须重新认领自己的卡片");
            Require(poster.Card.Requests.Count == 1, "恢复只提交一份图片需求");
        });
        test("poster/return-demands-released-picture-with-own-presentation-gate", () =>
        {
            var poster = new PosterDemandFixture { XamlRoot = new object() };
            poster.Card.ClaimCard(poster);
            poster.Card.Poster = new object();
            poster.Card.ReleasePoster(poster);
            Require(poster.Card.Poster is null, "离树已释放原封面");
            BrowsePresentation.Gate = new TaskCompletionSource().Task;
            poster.Request();
            Require(poster.Card.Poster is not null, "恢复后重新请求已释放封面");
            Require(ReferenceEquals(BrowsePresentation.Gate, poster.Card.Requests.Single()),
                "恢复请求使用当前容器的呈现闸门");
        });
        test("poster/off-tree-resume-does-not-steal-owner-or-request-picture", () =>
        {
            var oldContainer = new object();
            var poster = new PosterDemandFixture();
            poster.Card.ClaimCard(oldContainer);
            poster.Request();
            Require(poster.Card.IsHeldBy(oldContainer), "离树恢复不能抢走仍显示容器的持有权");
            Require(poster.Card.Requests.Count == 0, "离树恢复不请求封面");
        });
        test("home/deferred-shelf-rebinding-leaves-banner-owner-in-place", () =>
        {
            var banner = new PosterCard();
            var shared = new CardItem();
            banner.ChangeCard(shared);
            var shelf = new PosterCard { DeferPoster = true };
            shelf.ChangeCard(shared);
            Require(ReferenceEquals(shared.Holder, banner), "离屏货架换绑不能夺走轮播正显示的媒体库封面");
        });
        test("home/offscreen-shelf-defers-image-demand-until-visible", () =>
        {
            var poster = new PosterDemandFixture { XamlRoot = new object(), DeferPoster = true };
            poster.Request();
            Require(poster.Card.Requests.Count == 0, "离屏货架测首张卡不能占用图片队列");
            poster.DeferPoster = false;
            poster.Request();
            Require(poster.Card.Requests.Count == 1, "货架入屏恢复同一张卡的需求");
        });
        test("home/overlay-return-resumes-only-realized-attached-library-cards", () =>
        {
            var home = new HomePage();
            var strip = new ShelfStrip();
            home.LibraryHost.TestChildren.Add(strip);
            var oldContainer = new object();
            var visible = new PosterCard { XamlRoot = new object(), Card = new DemandCard() };
            var detached = new PosterCard { Card = new DemandCard() };
            visible.Card.ClaimCard(oldContainer);
            detached.Card.ClaimCard(oldContainer);
            strip.RealizedCards.Add(visible);
            strip.RealizedCards.Add(detached);
            home.ViewModel.LibraryOnBanner = false;
            home.ResumeLibraryPosterDemand();
            Require(visible.Card.Requests.Count == 0, "媒体库在普通货架时不恢复隐藏叠层容器");
            home.ViewModel.LibraryOnBanner = true;
            home.ResumeLibraryPosterDemand();
            visible.Card.ReleasePoster(oldContainer, keepWaiting: false);
            Require(visible.Card.IsHeldBy(visible) && visible.Card.Poster is not null,
                "叠轮播返回沿真实页面方法重新认领并恢复已实现容器封面");
            Require(visible.Card.Requests.Count == 1, "页面只恢复已实现的可见容器需求");
            Require(detached.Card.Requests.Count == 0 && detached.Card.IsHeldBy(oldContainer),
                "尚未挂树的实现容器不发请求、不抢持有权");
        });
        test("home/loaded-wires-library-resume-after-overlay-placement", () =>
        {
            var loaded = SourceBlock("HomePage.xaml.cs", "        Loaded += (_, _) =>");
            var placement = loaded.IndexOf("UpdateLibraryOverlay();", StringComparison.Ordinal);
            var resume = loaded.IndexOf("ResumeLibraryPosters();", StringComparison.Ordinal);
            Require(placement >= 0 && resume > placement, "主页 Loaded 落定叠层后必须恢复库封面");
            var posterLoaded = SourceBlock("PosterCard.xaml.cs", "    private void OnLoaded(");
            Require(posterLoaded.Contains("ResumePoster();", StringComparison.Ordinal),
                "卡片 Loaded 必须接入重新认领与加载方法");
        });
    }

    private static string SourceBlock(string file, string marker)
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ProductionSources", file));
        var markerAt = source.IndexOf(marker, StringComparison.Ordinal);
        Require(markerAt >= 0, "生产接线入口缺失：" + marker);
        var start = source.IndexOf('{', markerAt);
        Require(start >= 0, "生产接线缺少方法体：" + marker);
        var depth = 0;
        for (var index = start; index < source.Length; index++)
        {
            if (source[index] == '{') depth++;
            if (source[index] == '}' && --depth == 0) return source[start..(index + 1)];
        }
        throw new InvalidOperationException("生产接线方法体未闭合：" + marker);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
