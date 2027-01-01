using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static class PosterResumeTests
{
    internal static void Register(Action<string, Action> test)
    {
        test("poster/reconnect-before-loaded-attaches-focus-once", () =>
        {
            var poster = new PosterCard { XamlRoot = new object(), Connected = false };
            poster.ChangeCard(new CardItem());
            Require(poster.FocusAttachments == 0, "回收池中保留 XamlRoot 的卡片不应重新监听焦点");
            poster.Connected = true;
            poster.ChangeCard(new CardItem());
            poster.ChangeCard(new CardItem());
            Require(poster.FocusAttachments == 1, "先换卡再 Loaded 应重新接入一次焦点监听，继续换卡不重复接入");
        });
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
        foreach (var oldLoadsLast in new[] { true, false })
            foreach (var unload in new[] { false, true })
                test($"poster/template-handoff/old-last={oldLoadsLast}/unload={unload}", () =>
                {
                    var poster = new PosterDemandFixture { XamlRoot = new object() };
                    var card = poster.Card;
                    var recycled = new object();
                    card.ClaimCard(recycled);
                    _ = card.EnsurePosterAsync();
                    var visible = card.Poster;
                    poster.Request();
                    if (oldLoadsLast)
                    {
                        card.ClaimCard(recycled);
                        _ = card.EnsurePosterAsync();
                    }
                    card.ReleasePoster(recycled, keepWaiting: unload);
                    Require(card.IsHeldBy(poster) && ReferenceEquals(card.Poster, visible),
                        "旧模板先收到或后收到 Loaded 都不能清空仍在屏上的卡片");
                    Require(card.DemandState is (true, false, true), "接管后失去解码或换宽需求");
                    card.ReleasePoster(recycled, keepWaiting: false);
                    Require(ReferenceEquals(card.Poster, visible), "重复放手误清空");
                    card.ReleasePoster(poster, keepWaiting: false);
                    Require(card.Poster is null && card.DemandState is (false, false, false), "所有模板离开后仍在持图");
                });
        test("poster/three-containers-reentry-retains-only-live-demands", () =>
        {
            var first = new object();
            var second = new object();
            var third = new object();
            var card = new DemandCard();
            foreach (var owner in new[] { first, second, third, first, first, third })
            {
                card.ClaimCard(owner);
                _ = card.EnsurePosterAsync();
            }
            card.ReleasePoster(first, false);
            card.ReleasePoster(third, false);
            Require(card.Poster is not null && card.IsHeldBy(second), "剩下的容器未接管");
            card.ReleasePoster(second, false);
            Require(card.Poster is null && !card.DemandState.Wanted, "重复认领的容器应仅释放一次");
            card.ClaimCard(first);
            _ = card.EnsurePosterAsync();
            card.ReleasePoster(first);
            card.ClaimCard(second);
            _ = card.EnsurePosterAsync();
            card.ReleasePoster(second, false);
            Require(card.Poster is null && !card.DemandState.Wanted, "已卸载模板不能在新容器离开时继续保留位图");
        });
        test("poster/recycled-folder-geometry-and-library-columns-follow-the-current-card", () =>
        {
            var poster = new PosterCard();
            foreach (var wide in new[] { false, true, false })
                foreach (var count in new[] { 4, 1, 2, 3, 1, 4 })
                {
                    poster.ChangeCard(new CardItem { FolderCollage = true, FnNasWide = wide, FolderTileCount = count });
                    var cells = poster.FolderTiles!.Children;
                    (int, int, int, int)[] expected = (count, wide) switch
                    {
                        (1, _) => [(0, 0, 2, 2)],
                        (2, true) => [(0, 0, 2, 1), (0, 1, 2, 1)],
                        (2, false) => [(0, 0, 1, 2), (1, 0, 1, 2)],
                        (3, true) => [(0, 0, 2, 1), (0, 1, 1, 1), (1, 1, 1, 1)],
                        (3, false) => [(0, 0, 1, 2), (1, 0, 1, 1), (1, 1, 1, 1)],
                        _ => [(0, 0, 1, 1), (0, 1, 1, 1), (1, 0, 1, 1), (1, 1, 1, 1)]
                    };
                    Require(cells.Count == 4, "文件夹图层丢格");
                    Require(cells.Select(c => c.Visibility == Visibility.Visible)
                        .SequenceEqual(Enumerable.Range(0, 4).Select(i => i < count)), "旧格残留或新格没展开");
                    Require(cells.Take(count).Select(c => (c.Row, c.Column, c.RowSpan, c.ColumnSpan)).SequenceEqual(expected),
                        $"拼图错位 wide={wide} count={count}");
                    var columns = Math.Min(3, count);
                    poster.ChangeCard(new CardItem { LibraryWall = true, LibraryTileCount = columns });
                    var library = poster.LibraryTiles!.Children;
                    Require(library.Count == 3 && library.Select(cell => cell.Column).SequenceEqual([0, 1, 2]),
                        "媒体库固定三列被改变");
                    Require(library.Select(c => c.Visibility == Visibility.Visible)
                        .SequenceEqual(Enumerable.Range(0, 3).Select(i => i < columns)), "旧库卡图片格残留");
                }
            Require(poster.LayerLoads == 3, "回收时不应重建已有图层");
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
            var banner = new PosterCard { XamlRoot = new object() };
            var shared = new CardItem();
            banner.ChangeCard(shared);
            var shelf = new PosterCard { XamlRoot = banner.XamlRoot, DeferPoster = true };
            shelf.ChangeCard(shared);
            Require(shared.Demand.IsHeldBy(banner) && shared.Demand.Requests.Count == 1,
                "离屏货架换绑不能夺走轮播正显示的媒体库封面");
            var unattached = new PosterCard();
            unattached.ChangeCard(shared);
            Require(shared.Demand.IsHeldBy(banner), "未进树的模板不能先抢占轮播");
            shelf.DeferPoster = false;
            shelf.ResumePoster();
            Require(shared.Demand.IsHeldBy(shelf) && shared.Demand.Requests.Count == 2, "入屏后没有接管图片");
            shelf.ChangeCard(null);
            Require(shared.Demand.IsHeldBy(banner) && shared.Demand.Poster is not null, "货架换卡后轮播图片被清掉");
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
