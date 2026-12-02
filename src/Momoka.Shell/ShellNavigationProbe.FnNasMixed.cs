using System.Net;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 2026-11-01 用户报「飞牛混合内容媒体库显示内容不全」：真实服务器的库分类不描述内容 ——
    /// 名为「混合影片」的库 category 是 Movie，里装 12 部剧 + 1 部电影 + 1 个文件夹；官网页端
    /// 库根按 All 问电影、节目、文件夹、视频，照分类收窄就只剩电影。文件夹下钻改发 parent_guid
    /// 且不带类型。筛选行也照官方按库根／文件夹裁剪（见 FnNasFilterCatalog）。
    /// </summary>
    private async Task FnNasMixedLibraryAsync()
    {
        using var fixture = CreateFixture();
        var poster = await FixtureImageAsync(400, 600);
        var bodies = new List<JsonObject>();
        var uris = new List<string>();
        fixture.Transport.Reply = async (request, cancellationToken) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            uris.Add(request.RequestUri.PathAndQuery);
            if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (path.EndsWith("/api/v1/sys/version", StringComparison.Ordinal))
                return FnNasEnvelope(new { version = "0.9.8", mediasrvVersion = "0.9.8" });
            if (path.EndsWith("/api/v1/sys/config", StringComparison.Ordinal))
                return FnNasEnvelope(new { server_guid = "fn-guid", server_name = "飞牛影视" });
            if (path.EndsWith("/api/v1/user/info", StringComparison.Ordinal))
                return FnNasEnvelope(new { guid = "user", username = "user", is_admin = "1" });
            if (path.EndsWith("/api/v1/mediadb/list", StringComparison.Ordinal))
                return FnNasEnvelope(new[] { new { guid = "fn-mix", name = "混合影片", category = "Movie" } });
            if (path.EndsWith("/api/v1/mediadb/sum", StringComparison.Ordinal))
                return FnNasEnvelope(new JsonObject { ["fn-mix"] = 4 });
            if (path.EndsWith("/api/v1/play/list", StringComparison.Ordinal))
                return FnNasEnvelope(Array.Empty<object>());
            if (path.EndsWith("/api/v1/item/list", StringComparison.Ordinal))
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
                bodies.Add(body);
                // 真实服务器：文件夹下钻带上 exclude_grouped_video=1 会回 total=0（2026-11-01 实测）。
                if (body["parent_guid"] is not null && body["exclude_grouped_video"] is not null)
                    return FnNasEnvelope(new { list = Array.Empty<object>(), total = 0 });
                // 和真实服务器一样按 tags.type 过滤：库根问 All 时四种都回来，文件夹页不带类型。
                var types = body["tags"]?["type"]?.AsArray()
                    .Select(node => node!.GetValue<string>()).ToArray() ?? [];
                // 文件夹只有 poster_list（实服 BT 的四张子项海报），普通条目才是单张 poster。
                var folder = MixedItem("fn-folder", "文件夹", "Directory");
                folder.Remove("poster");
                folder["poster_list"] = new JsonArray(
                    "/poster/fn-folder-1.webp", "/poster/fn-folder-2.webp",
                    "/poster/fn-folder-3.webp", "/poster/fn-folder-4.webp");
                // 视频文件是 16:9 宽图，竖卡里按官方规则应留边；竖版海报仍裁满。
                var video = MixedItem("fn-video", "视频", "Video");
                video["poster_width"] = 1920;
                video["poster_height"] = 1080;
                video["media_stream"] = new JsonObject { ["resolutions"] = new JsonArray("1080p") };
                var all = new[]
                {
                    MixedItem("fn-movie", "电影", "Movie"),
                    MixedItem("fn-tv", "节目", "TV"),
                    folder,
                    video
                };
                var list = types.Length == 0 ? all : all.Where(item => types.Contains(item["type"]!.GetValue<string>())).ToArray();
                return FnNasEnvelope(new { list, total = list.Length });
            }
            if (path.EndsWith("/api/v1/tag/list", StringComparison.Ordinal))
                return FnNasEnvelope(new JsonObject());
            if (path.EndsWith("/api/v1/tag/genres", StringComparison.Ordinal)
                || path.EndsWith("/api/v1/tag/iso3166", StringComparison.Ordinal))
                return FnNasEnvelope(Array.Empty<object>());
            if (path.Contains("/api/v1/sys/img/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(poster) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        };
        await fixture.SelectAsync(host: "fn.invalid", kind: MediaServerKind.FnNas);

        var libraries = await SourceLibraries.LoadAsync(fixture.Session, CancellationToken.None);
        var library = libraries.Items.Single();
        Require(library.Name == "混合影片" && library.CollectionType == "movies",
            $"飞牛 Movie 分类没有按实服映射：{library.Name} / {library.CollectionType}");

        var frame = new Frame();
        _root.Children.Add(frame);
        try
        {
            ResizeProbeClient(1280, 900);
            frame.Navigate(typeof(LibraryPage), new LibraryRequest
            {
                Services = fixture.Services,
                Title = library.Name,
                ParentId = library.Id,
                CollectionType = library.CollectionType
            });
            var page = (LibraryPage)frame.Content;
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            Require(string.Join(',', page.BuildFnNasLayoutMenu()) == "竖幅海报,横幅海报",
                "飞牛电影库不应提供列表布局");

            Require(page.ViewModel.Cards.Count == 4,
                $"分类为 Movie 的混合库只显示了 {page.ViewModel.Cards.Count} 项，官方 All 应回电影、节目、文件夹、视频四项");
            var videoCard = page.ViewModel.Cards.Single(card => card.Item.Type == EmbyItemType.Video);
            var tvCard = page.ViewModel.Cards.Single(card => card.Item.Type == EmbyItemType.Series);
            Require(videoCard.PosterStretch == Stretch.Uniform,
                $"竖卡里的 16:9 视频封面应留边，实际 {videoCard.PosterStretch}");
            Require(tvCard.PosterStretch == Stretch.UniformToFill,
                $"竖版海报应裁满，实际 {tvCard.PosterStretch}");
            Require(videoCard.ResolutionText == "1080",
                $"竖卡里的视频文件没有照官网页端标清晰度：{videoCard.ResolutionText}");
            var folderCard = page.ViewModel.Cards.Single(card => card.Item.Type == EmbyItemType.Folder);
            Require(folderCard.FolderCollage && folderCard.FolderTileCount == 4,
                $"文件夹卡没有按 poster_list 拼四格：collage={folderCard.FolderCollage} count={folderCard.FolderTileCount}");
            await UntilAsync(() => folderCard.FolderTile3 is not null);
            Require(folderCard.FolderTile0 is not null && folderCard.FolderTile1 is not null
                && folderCard.FolderTile2 is not null && folderCard.FolderTile3 is not null,
                "文件夹封面墙的四张图没有全部载入");
            Require(uris.Count(uri => uri.StartsWith("/media/v/api/v1/sys/img/poster/fn-folder-", StringComparison.Ordinal)) == 4,
                "文件夹封面没有按 poster_list 请求四张图：" + string.Join(" | ", uris.Where(uri => uri.Contains("sys/img", StringComparison.Ordinal))));
            var rootQuery = bodies.FirstOrDefault(body => body["ancestor_guid"]?.GetValue<string>() == "fn-mix")
                ?? throw new InvalidOperationException("混合库没有发 ancestor_guid 查询");
            var rootTypes = rootQuery["tags"]?["type"]?.AsArray()
                .Select(node => node!.GetValue<string>()).ToArray() ?? [];
            Require(string.Join(',', rootTypes) == "Movie,TV,Directory,Video",
                $"混合库的 tags.type 不是官方 All：{string.Join(',', rootTypes)}");
            Require(!rootQuery.ContainsKey("parent_guid"), "库根不该发 parent_guid");
            Require(rootQuery["exclude_grouped_video"]?.GetValue<int>() == 1, "库根要收起成组视频");

            var invoke = new ButtonAutomationPeer(Get<Button>(page, "FilterButton"));
            ((IInvokeProvider)invoke.GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => page.ViewModel.FnNasFilterOpen && !page.ViewModel.FnNasFilterLoading
                && page.ViewModel.FnNasFilterRows.Count > 0);
            Require(string.Join(',', page.ViewModel.FnNasFilterRows.Select(row => row.Label))
                == "影视分类,类型,分辨率,视频动态范围,音频规格,国家/地区,发行年份,匹配状态,是否已观看",
                "混合库筛选行没有照官网页端画全");
            Require(uris.Any(uri => uri.StartsWith("/media/v/api/v1/tag/list?ancestor_guid=fn-mix&is_favorite=0", StringComparison.Ordinal)),
                "混合库筛选没有按 ancestor_guid 问 tag/list：" + string.Join(" | ", uris.Where(uri => uri.Contains("/tag/list", StringComparison.Ordinal))));
            await LayoutAsync(page);
            var rootCell = page.ViewModel.CellWidth;
            Require(rootCell > 0, "飞牛库页没有量到格宽");
            await SaveProbeScreenAsync("library-fnnas-mixed-screen.png");

            (frame.Content as IShellContent)?.Release();
            frame.Content = null;
            frame.Navigate(typeof(LibraryPage), new LibraryRequest
            {
                Services = fixture.Services,
                Title = "文件夹",
                ParentId = "fn-folder",
                ParentType = EmbyItemType.Folder
            });
            var folder = (LibraryPage?)frame.Content
                ?? throw new InvalidOperationException("飞牛文件夹页没有创建");
            await UntilAsync(() => folder.ViewModel.IsReady && !folder.ViewModel.Busy);

            var folderQuery = bodies.LastOrDefault(body => body["parent_guid"]?.GetValue<string>() == "fn-folder")
                ?? throw new InvalidOperationException("文件夹页没有发 parent_guid 查询");
            Require(!folderQuery.ContainsKey("ancestor_guid"), "文件夹页不该再发 ancestor_guid");
            Require(folderQuery["tags"]!.AsObject().Count == 0, "文件夹页没有默认类型，tags 应为空");
            Require(!folderQuery.ContainsKey("exclude_grouped_video"),
                "文件夹页不能带 exclude_grouped_video（实服会回 0 项）");

            var folderInvoke = new ButtonAutomationPeer(Get<Button>(folder, "FilterButton"));
            ((IInvokeProvider)folderInvoke.GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => folder.ViewModel.FnNasFilterOpen && !folder.ViewModel.FnNasFilterLoading
                && folder.ViewModel.FnNasFilterRows.Count > 0);
            Require(string.Join(',', folder.ViewModel.FnNasFilterRows.Select(row => row.Label))
                == "分辨率,视频动态范围,音频规格,是否已观看",
                "文件夹页筛选行不是官方的四行");
            Require(uris.Any(uri => uri.StartsWith("/media/v/api/v1/tag/list?parent_guid=fn-folder&is_favorite=0", StringComparison.Ordinal)),
                "文件夹页筛选没有按 parent_guid 问 tag/list：" + string.Join(" | ", uris.Where(uri => uri.Contains("/tag/list", StringComparison.Ordinal))));
            await LayoutAsync(folder);
            await LayoutAsync(folder);
            // 封面宽度按库页算：文件夹页此前用 32 边距，同样的窗口会比 Emby 库少排一列、封面大一圈。
            Require(Math.Abs(folder.ViewModel.CellWidth - rootCell) <= 1,
                $"文件夹页的封面宽度没有和库页统一（库页 {rootCell:0}，文件夹页 {folder.ViewModel.CellWidth:0}）");
            var folderVideoCard = folder.ViewModel.Cards.Single(card => card.Item.Type == EmbyItemType.Video);
            var folderTvCard = folder.ViewModel.Cards.Single(card => card.Item.Type == EmbyItemType.Series);
            Require(folderVideoCard.PosterStretch == Stretch.Uniform,
                $"文件夹页里的 16:9 视频封面应留边，实际 {folderVideoCard.PosterStretch}");
            Require(folderVideoCard.ResolutionText == "1080",
                $"文件夹页的视频卡没有清晰度角标：{folderVideoCard.ResolutionText}");
            Require(folderTvCard.PosterStretch == Stretch.UniformToFill,
                $"文件夹页里的竖版海报应裁满，实际 {folderTvCard.PosterStretch}");
            await SaveProbeScreenAsync("library-fnnas-folder-filter-screen.png");

            folder.ViewModel.CloseFnNasFilter();
            Require(string.Join(',', folder.BuildFnNasLayoutMenu()) == "海报墙,列表", "飞牛目录应提供海报墙/列表");
            folder.ViewModel.ChooseFnNasView(LibraryView.List);
            await UntilAsync(() => folder.ViewModel.IsReady && !folder.ViewModel.Busy);
            await VerifyFnNasListLayoutAsync(folder, "folder");
            var folderRequest = new LibraryRequest
            {
                Services = fixture.Services,
                Title = "文件夹",
                ParentId = "fn-folder",
                ParentType = EmbyItemType.Folder
            };
            folder.Release();
            frame.Navigate(typeof(LibraryPage), folderRequest);
            folder = (LibraryPage)frame.Content;
            await UntilAsync(() => folder.ViewModel.IsReady && !folder.ViewModel.Busy);
            Require(folder.ViewModel.View == LibraryView.List, "飞牛目录重新进入未恢复列表偏好");
            folder.Release();
            frame.Navigate(typeof(LibraryPage), new LibraryRequest
            {
                Services = fixture.Services,
                Title = "其他媒体",
                ParentId = "fn-other",
                CollectionType = "homevideos"
            });
            var other = (LibraryPage)frame.Content;
            await UntilAsync(() => other.ViewModel.IsReady && !other.ViewModel.Busy);
            Require(string.Join(',', other.BuildFnNasLayoutMenu()) == "竖幅海报,横幅海报,列表", "Other库应提供列表");
            other.ViewModel.ChooseFnNasView(LibraryView.List);
            await UntilAsync(() => other.ViewModel.IsReady && !other.ViewModel.Busy);
            await VerifyFnNasListLayoutAsync(other, "other");

            Require(fixture.Actions.Plays == 0, "飞牛混合库检查意外请求播放");
        }
        finally
        {
            (frame.Content as IShellContent)?.Release();
            frame.Content = null;
            _root.Children.Remove(frame);
        }
    }

    private async Task VerifyFnNasListLayoutAsync(LibraryPage page, string context)
    {
        foreach (var width in new[] { 1280, 760 })
        {
            ResizeProbeClient(width, 900);
            await LayoutAsync(page);
            var wall = Get<ItemsView>(page, "CardWall");
            Require(page.ViewModel.View == LibraryView.List && wall.Layout is StackLayout,
                "飞牛列表没有使用单列StackLayout");
            var rows = Descendants(wall).OfType<EpisodeRow>().ToArray();
            Require(rows.Length > 0 && rows.All(row => row.ActualWidth >= wall.ActualWidth - 50),
                "飞牛列表行没有占满内容宽度");
            Require(rows.All(row => row.ActualHeight > 0), "飞牛列表行未排版");
            await UntilAsync(() => rows.All(row => row.Card?.RowPoster is not null));
            Require(rows.All(row => Get<Microsoft.UI.Xaml.Controls.Image>(row, "Poster").Source is not null),
                "飞牛列表中的视频或子目录未显示首图");
            await SaveProbeScreenAsync($"library-fnnas-{context}-list-{width}-screen.png");
            page.ShowFnNasLayoutMenu();
            await LayoutAsync(page);
            await UntilAsync(() => OpenMenuPopups().Length > 0);
            Require(Get<ListView>(page, "FnNasLayoutList").Items.Cast<LayoutEntry>()
                .Single(entry => entry.IsChecked).View == LibraryView.List, "飞牛布局菜单未勾选列表");
            await SaveProbeScreenAsync($"library-fnnas-{context}-list-menu-{width}-screen.png", OpenMenuPopups());
            page.HideFnNasLayoutMenu();
        }
    }

    private static JsonObject MixedItem(string id, string title, string type) => new()
    {
        ["guid"] = id,
        ["title"] = title,
        ["type"] = type,
        ["poster"] = "/poster/" + id + ".webp",
        ["poster_width"] = 1920,
        ["poster_height"] = 2560
    };
}
