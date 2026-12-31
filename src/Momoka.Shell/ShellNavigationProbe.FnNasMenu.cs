using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Presentation;
using Momoka.Shell.Services;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 飞牛媒体卡片「更多」菜单与新增弹窗（管理剧集、人物编辑、库文件视图、两键删除、库设置直达）。
    /// 全程匿名离线夹具：真实 PosterCard 菜单、真实对话框与真实客户端请求正文，不连接任何真实飞牛服务器。
    /// </summary>
    private async Task FnNasMenuAsync()
    {
        using var fixture = CreateFixture();
        var poster = await FixtureImageAsync(400, 600);
        var writes = new List<string>();
        var notify = new List<string>();
        var administrator = true;
        var movie = new JsonObject
        {
            ["guid"] = "menu-movie",
            ["title"] = "离线电影",
            ["type"] = "Movie",
            ["duration"] = 120,
            ["poster"] = "/poster/menu.webp",
            ["trim_id"] = "trim-1"
        };
        var series = new JsonObject
        {
            ["guid"] = "menu-series",
            ["title"] = "离线剧集",
            ["type"] = "TV",
            ["poster"] = "/poster/series.webp",
            ["trim_id"] = "trim-series"
        };
        var library = new JsonObject
        {
            ["guid"] = "library",
            ["name"] = "飞牛电影",
            ["category"] = "Movie",
            ["dir_list"] = new JsonArray("/media/电影")
        };
        // 第二个库让「媒体库」货架上有两张卡：库卡菜单位于左侧第一张时，弹出的菜单会盖住拍屏遮挡守卫的
        // 左上取样点；选右侧第二张卡开菜单，菜单弹层就落在守卫取样点之外。
        var library2 = new JsonObject
        {
            ["guid"] = "library-2",
            ["name"] = "飞牛剧集",
            ["category"] = "TV",
            ["dir_list"] = new JsonArray("/media/剧集")
        };
        fixture.Transport.Reply = async (request, cancellationToken) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (FnNasIdentityReply(path, "离线飞牛") is { } identity) return identity;
            if (path.EndsWith("/api/v1/mediadb/list", StringComparison.Ordinal)
                || path.EndsWith("/api/v1/mdb/list", StringComparison.Ordinal))
                return FnNasEnvelope(new[] { library, library2 });
            if (path.EndsWith("/api/v1/mediadb/sum", StringComparison.Ordinal))
                return FnNasEnvelope(new JsonObject { ["library"] = 1, ["library-2"] = 1, ["total"] = 2 });
            if (path.EndsWith("/api/v1/play/list", StringComparison.Ordinal)) return FnNasEnvelope(Array.Empty<object>());
            if (path.EndsWith("/api/v1/item/list", StringComparison.Ordinal))
                return FnNasEnvelope(new JsonObject { ["total"] = 2, ["list"] = new JsonArray(movie.DeepClone(), series.DeepClone()) });
            if (path.EndsWith("/api/v1/item/menu-series", StringComparison.Ordinal)) return FnNasEnvelope(series.DeepClone());
            if (path.EndsWith("/api/v1/season/list/menu-series", StringComparison.Ordinal))
                return FnNasEnvelope(Array.Empty<object>());
            if (path.EndsWith("/api/v1/person/list/menu-series", StringComparison.Ordinal))
                return FnNasEnvelope(new { total = 0, list = Array.Empty<object>() });
            if (path.EndsWith("/api/v1/media/itemfile/season-1", StringComparison.Ordinal))
                return FnNasEnvelope(new[]
                {
                    new { media_guid = "m1", filename = "S01E01.mkv", file_path = "/tv/S01E01.mkv", season_number = 1, episode_number = 1 },
                    new { media_guid = "m2", filename = "S01E02.mkv", file_path = "/tv/S01E02.mkv", season_number = 1, episode_number = 2 }
                });
            if (path.EndsWith("/api/v1/item/media/batch", StringComparison.Ordinal) && request.Method == HttpMethod.Delete)
            {
                writes.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                return Json(new { code = 0, data = (object?)null });
            }
            if (path.EndsWith("/api/v1/scrap/rescrap/batch", StringComparison.Ordinal))
            {
                writes.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                return Json(new { code = 0, data = (object?)null });
            }
            if (path.EndsWith("/api/v1/person/getEditDetail", StringComparison.Ordinal))
                return FnNasEnvelope(new { guid = "person-1", name = "匿名演员", biography = "旧简介", is_official = false, name_locked = false, biography_locked = false, profile_path_locked = false });
            if (path.EndsWith("/api/v1/person/saveEditDetail", StringComparison.Ordinal))
            {
                writes.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                return Json(new { code = 0, data = (object?)null });
            }
            if (path.EndsWith("/api/v1/fileViewAdmin/list", StringComparison.Ordinal))
            {
                var child = request.RequestUri.Query.Contains("fv_guid=folder", StringComparison.Ordinal);
                return FnNasEnvelope(new JsonObject
                {
                    ["mdb_name"] = "飞牛电影",
                    ["dir"] = child ? "/media/电影" : "",
                    ["jump_list"] = new JsonArray(),
                    ["list"] = child
                        ? new JsonArray(new JsonObject
                        {
                            ["guid"] = "movie",
                            ["media_guid"] = "media-a",
                            ["file_name"] = "a.mkv",
                            ["path"] = "/media/电影/a.mkv",
                            ["type"] = "Movie",
                            ["trim_id"] = "trim-a",
                            ["blacked"] = 0
                        })
                        : new JsonArray(new JsonObject
                        {
                            ["guid"] = "folder",
                            ["file_name"] = "电影",
                            ["path"] = "/media/电影",
                            ["type"] = "Directory",
                            ["blacked"] = 0
                        })
                });
            }
            if (path.EndsWith("/api/v1/scrap/movie", StringComparison.Ordinal) && request.Method == HttpMethod.Delete)
            {
                writes.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                return Json(new { code = 0, data = (object?)null });
            }
            if (path.Contains("/api/v1/item/", StringComparison.Ordinal) && request.Method == HttpMethod.Delete
                && !path.Contains("/media/batch", StringComparison.Ordinal))
            {
                writes.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                return Json(new { code = 0, data = (object?)null });
            }
            if (path.Contains("/api/v1/mdb/", StringComparison.Ordinal))
                return FnNasEnvelope((path.EndsWith("/library-2", StringComparison.Ordinal) ? library2 : library).DeepClone());
            if (path.EndsWith("/api/v1/server/info", StringComparison.Ordinal))
                return FnNasEnvelope(new { supported_languages = new[] { "zh", "en" } });
            if (path.Contains("/api/v1/sys/img/", StringComparison.Ordinal))
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(poster) };
            if (path.EndsWith("/api/v1/tag/list", StringComparison.Ordinal)) return FnNasEnvelope(new { });
            if (path.EndsWith("/api/v1/tag/genres", StringComparison.Ordinal)
                || path.EndsWith("/api/v1/tag/iso3166", StringComparison.Ordinal))
                return FnNasEnvelope(Array.Empty<object>());
            throw new InvalidOperationException("未登记的匿名飞牛菜单路径：" + path);
        };
        await fixture.SelectAsync(host: "fn-menu.invalid", kind: MediaServerKind.FnNas);
        fixture.Actions.MenuPermissions = _ => new(IsAdministrator: administrator, CanDeleteContent: administrator);
        fixture.Actions.CaptureNotify = (message, _) => notify.Add(message);

        var libraries = await SourceLibraries.LoadAsync(fixture.Session, CancellationToken.None);
        fixture.Settings.Ui.ShowHomeBanner = false;
        fixture.Settings.Ui.HomeRows = HomeLayout.Save(HomeLayout.Plan(null, libraries.Items));
        var frame = AddProbeFrame();
        try
        {
            ResizeProbeClient(1280, 1000);
            frame.Navigate(typeof(HomePage), new HomeRequest(fixture.Services, libraries.Items, null));
            var home = (HomePage)frame.Content;
            await UntilAsync(() => home.IsReady && home.ViewModel.Shelves.Any(row => row.HomeKey == HomeLayout.LibraryKey(libraries.Items[0])));
            await LayoutAsync(home);

            var shelf = home.ViewModel.Shelves.Single(row => row.HomeKey == HomeLayout.LibraryKey(libraries.Items[0]));
            var card = Descendants(home).OfType<PosterCard>().First(value => value.Card?.Item.Id == "menu-movie");
            card.EnsureActionLayer();
            await LayoutAsync(home);
            new ButtonAutomationPeer(Get<Button>(card, "MoreButton")).Invoke();
            await UntilAsync(() => MenuItems().Length > 0);
            RequireStreamlinedItemMenu(MenuItems(), card.Card!.Item);
            var menuCommands = MenuItems().Select(row => row.Tag).OfType<ItemCommand>().ToArray();
            var groups = RequireItemMenuGroups(Descendants(OpenMenuPopup().Child).OfType<MenuFlyoutItemBase>());
            Require(groups.Contains("管理版本 手动匹配影片 解除匹配影片 │ 刷新元数据 编辑元数据 │", StringComparison.Ordinal),
                "飞牛电影管理分组有误：" + groups);
            Require(menuCommands.Contains(ItemCommand.ManageVersions) && menuCommands.Contains(ItemCommand.FnNasMatch)
                && menuCommands.Contains(ItemCommand.FnNasUnmatch) && menuCommands.Contains(ItemCommand.RefreshMetadata)
                && menuCommands.Contains(ItemCommand.EditMetadata) && menuCommands.Contains(ItemCommand.Delete),
                "飞牛电影卡片更多菜单缺少官方管理项：" + string.Join(",", menuCommands));
            RequirePosterMenu();
            await SaveProbeScreenAsync("fnnas-menu-movie-1280-screen.png", OpenMenuPopups());
            CloseMenus();
            await UntilAsync(() => OpenMenuPopups().Length == 0);

            var libraryCard = Descendants(home).OfType<PosterCard>().First(value => value.Card?.Item.Type == EmbyItemType.CollectionFolder && value.Card.Item.Id == "library-2");
            libraryCard.EnsureActionLayer();
            new ButtonAutomationPeer(Get<Button>(libraryCard, "MoreButton")).Invoke();
            await UntilAsync(() => MenuItems().Length > 0);
            RequireStreamlinedItemMenu(MenuItems(), libraryCard.Card!.Item);
            var libraryCommands = MenuItems().Select(row => row.Tag).OfType<ItemCommand>().ToArray();
            Require(libraryCommands.Contains(ItemCommand.FnNasLibraryFiles) && libraryCommands.Contains(ItemCommand.FnNasLibrarySettings),
                "飞牛库卡更多菜单缺库文件视图/库设置：" + string.Join(",", libraryCommands));
            RequirePosterMenu();
            await SaveProbeScreenAsync("fnnas-menu-library-1280-screen.png", OpenMenuPopups());
            var settingsItem = MenuItems().Single(row => row.Tag is ItemCommand command && command == ItemCommand.FnNasLibrarySettings);
            new MenuFlyoutItemAutomationPeer(settingsItem).Invoke();
            await UntilAsync(() => fixture.Actions.LastLibrarySettings is { } target && target.Item.Id == "library-2");
            CloseMenus();
            await UntilAsync(() => OpenMenuPopups().Length == 0);

            // 两键删除：默认键是取消，次键仅移出（delete_file=0），主键移出并删除文件（delete_file=1）。
            var movieItem = fixture.Session.Capture().Bind(new EmbyItem { Id = "menu-movie", Name = "离线电影", Type = EmbyItemType.Movie, FnNasTrimId = "trim-1" });
            var movieCard = new CardItem(movieItem, fixture.Images, 160);
            var changed = 0;
            var deleteTask = (Task)typeof(ItemCommands).GetMethod("FnNasDeleteAsync", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [fixture.Session.Capture(), fixture.Actions, home, movieCard, (Action)(() => changed++), null])!;
            await UntilAsync(() => OpenDialogs().OfType<ContentDialog>().Any(dialog => dialog.SecondaryButtonText == "仅移出媒体库"));
            var deleteDialog = OpenDialogs().OfType<ContentDialog>().Single(dialog => dialog.SecondaryButtonText == "仅移出媒体库");
            await LayoutAsync(deleteDialog);
            Require(deleteDialog.DefaultButton == ContentDialogButton.Close && deleteDialog.PrimaryButtonText == "移出并删除文件",
                "飞牛删除确认默认未取消或主键不是移出并删除文件");
            RequirePosterControls(deleteDialog, "fnnas-menu-delete-two-key-screen.png");
            await SaveProbeScreenAsync("fnnas-menu-delete-two-key-screen.png", PopupContaining(deleteDialog));
            var secondary = (Button)DialogDismiss.TemplatePart(deleteDialog, "SecondaryButton")!;
            ((IInvokeProvider)new ButtonAutomationPeer(secondary).GetPattern(PatternInterface.Invoke)).Invoke();
            await deleteTask;
            Require(writes.LastOrDefault() == "{\"delete_file\":0,\"media_guids\":[]}" && changed == 1 && notify.Any(text => text.Contains("移出媒体库", StringComparison.Ordinal)),
                $"仅移出媒体库没有发送 delete_file=0 或没有回执：writes=[{string.Join(" | ", writes)}] notify=[{string.Join(" | ", notify)}] changed={changed}");
            await UntilAsync(() => !OpenDialogs().Any());

            // 人物编辑：真实 person/getEditDetail → 对话框 → person/saveEditDetail。
            var personItem = fixture.Session.Capture().Bind(new EmbyItem { Id = "person-1", Name = "匿名演员", Type = EmbyItemType.Person, FnNasTrimId = "trim-p" });
            var personCard = new CardItem(personItem, fixture.Images, 160);
            var editTask = (Task)typeof(ItemCommands).GetMethod("FnNasEditAsync", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [fixture.Session.Capture(), fixture.Actions, home, personCard, (Action)(() => changed++)])!;
            await UntilAsync(() => OpenDialogs().OfType<FnNasPersonEditDialog>().Any());
            var personDialog = OpenDialogs().OfType<FnNasPersonEditDialog>().Single();
            await LayoutAsync(personDialog);
            RequirePosterControls(personDialog, "fnnas-menu-person-edit-screen.png");
            await SaveProbeScreenAsync("fnnas-menu-person-edit-screen.png", PopupContaining(personDialog));
            Get<TextBox>(personDialog, "NameBox").Text = "离线演员";
            ClickDialogPrimary(personDialog);
            await editTask;
            Require(writes.LastOrDefault()?.Contains("\"name\":\"离线演员\"", StringComparison.Ordinal) == true, "人物编辑没有保存新名称");
            await UntilAsync(() => !OpenDialogs().Any());

            // 管理剧集：改集号 + 标记删除 → 弹窗内两键确认 → 批量删除 + 批量改号。
            var seasonItem = fixture.Session.Capture().Bind(new EmbyItem { Id = "season-1", Name = "第一季", Type = EmbyItemType.Season, FnNasTrimId = "trim-s" });
            var seasonCard = new CardItem(seasonItem, fixture.Images, 160);
            var manageTask = (Task)typeof(ItemCommands).GetMethod("FnNasManageEpisodesAsync", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [fixture.Session.Capture(), fixture.Actions, home, seasonCard, (Action)(() => changed++)])!;
            await UntilAsync(() => OpenDialogs().OfType<FnNasManageEpisodesDialog>().Any());
            var manageDialog = OpenDialogs().OfType<FnNasManageEpisodesDialog>().Single();
            await LayoutAsync(manageDialog);
            var allFiles = Get<ToggleButton>(manageDialog, "AllTab");
            var markedFiles = Get<ToggleButton>(manageDialog, "MarkedTab");
            RequirePageTab(allFiles);
            var files = Get<ListView>(manageDialog, "FileList");
            await ProbePageTabPairAsync("episodes", manageDialog, allFiles, markedFiles,
                () => files.Items.Count == 2 && files.Items.All(item => item is Grid),
                () => files.Items.Count == 1 && files.Items[0] is TextBlock);
            Toggle(markedFiles);
            await LayoutAsync(manageDialog);
            await WaitForPageTabAsync(manageDialog);
            RequirePageTab(markedFiles);
            Require(allFiles.IsChecked == false && !Descendants(manageDialog).OfType<TextBox>().Any(box => Equals(box.Tag, "集")),
                "待删除页签应清空初始文件列表并取消全选高亮");
            Toggle(allFiles);
            await LayoutAsync(manageDialog);
            await WaitForPageTabAsync(manageDialog);
            RequirePageTab(allFiles);
            Require(markedFiles.IsChecked == false, "切回全部文件后待删除仍高亮");
            RequirePosterControls(manageDialog, "fnnas-menu-manage-episodes-screen.png");
            await SaveProbeScreenAsync("fnnas-menu-manage-episodes-screen.png", PopupContaining(manageDialog));
            var episodeBoxes = Descendants(manageDialog).OfType<TextBox>().Where(box => Equals(box.Tag, "集")).ToArray();
            Require(episodeBoxes.Length == 2, $"管理剧集没有为每行给出集号输入框：{episodeBoxes.Length}");
            episodeBoxes[0].Text = "5";
            var mark = Descendants(manageDialog).OfType<Button>().First(button => Equals(button.Tag, "m2"));
            ((IInvokeProvider)new ButtonAutomationPeer(mark).GetPattern(PatternInterface.Invoke)).Invoke();
            await LayoutAsync(manageDialog);
            ClickDialogPrimary(manageDialog);
            await UntilAsync(() => Descendants(manageDialog).OfType<Border>().Any(border => border.Name == "ConfirmPanel" && border.Visibility == Visibility.Visible));
            var confirmButton = Descendants(manageDialog).OfType<Button>().Single(button => Equals(button.Content, "移出并删除文件"));
            Require(confirmButton.IsHitTestVisible, "管理剧集确认面板未显示");
            await LayoutAsync(manageDialog);
            RequirePosterControls(manageDialog, "fnnas-menu-manage-episodes-confirm-screen.png");
            await SaveProbeScreenAsync("fnnas-menu-manage-episodes-confirm-screen.png", PopupContaining(manageDialog));
            ((IInvokeProvider)new ButtonAutomationPeer(confirmButton).GetPattern(PatternInterface.Invoke)).Invoke();
            await manageTask;
            Require(writes.Count >= 3 && writes[^2] == "{\"delete_file\":1,\"media_guids\":[\"m2\"]}"
                && writes[^1] == "{\"media_items\":[{\"media_guid\":\"m1\",\"season_number\":1,\"episode_number\":5,\"source\":\"trim_id\",\"source_id\":\"trim-s\"}]}",
                "管理剧集批量删除或批量改号正文不符：" + string.Join(" | ", writes));
            await UntilAsync(() => !OpenDialogs().Any());

            Require(manageDialog.Summary.Contains("移出并删除", StringComparison.Ordinal)
                && manageDialog.Summary.Contains("季/集号", StringComparison.Ordinal), "合并操作摘要没有保留两个结果");
            await CheckEpisodeRetryAsync();

            // 库文件视图：根目录深度 1 不给删除；进入文件夹后给删除，行菜单按 Fq 排列。
            var service = fixture.Services.GetRequiredService<FnNasLibraryRemovalService>();
            var libraryItem = fixture.Session.Capture().Bind(new EmbyItem { Id = "library", Name = "飞牛电影", Type = EmbyItemType.CollectionFolder });
            var filesDialog = new FnNasLibraryFilesDialog(fixture.Session, fixture.Session.Capture().Key, service, libraryItem, _ => Task.CompletedTask)
            { XamlRoot = _root.XamlRoot };
            var filesShow = filesDialog.ShowAsync();
            await UntilAsync(() => filesDialog.ViewModel.CanUse && filesDialog.ViewModel.Entries.Count == 1);
            await LayoutAsync(filesDialog);
            Require(!filesDialog.ViewModel.CanDeleteRows && filesDialog.ViewModel.Depth == 1, "库文件视图根目录深度不为 1 或误给删除");
            RequirePosterControls(filesDialog, "fnnas-menu-library-files-root-screen.png");
            await SaveProbeScreenAsync("fnnas-menu-library-files-root-screen.png", PopupContaining(filesDialog));
            await filesDialog.ViewModel.OpenAsync(filesDialog.ViewModel.Entries.Single());
            await UntilAsync(() => filesDialog.ViewModel.Entries.Count == 1 && filesDialog.ViewModel.Depth == 2 && filesDialog.ViewModel.CanDeleteRows);
            await LayoutAsync(filesDialog);
            RequirePosterControls(filesDialog, "fnnas-menu-library-files-folder-screen.png");
            await SaveProbeScreenAsync("fnnas-menu-library-files-folder-screen.png", PopupContaining(filesDialog));
            var fileRow = filesDialog.ViewModel.Entries.Single();
            Require(filesDialog.ViewModel.CanRescrapRow(fileRow) && filesDialog.ViewModel.CanUnscrapRow(fileRow) && filesDialog.ViewModel.CanDeleteRow(fileRow),
                "库文件视图文件夹内电影行菜单不完整");
            var beforeCancel = writes.Count;
            await CheckFileMenuAsync("fnnas-folder", filesDialog, confirmDelete: true);
            Require(writes.Count == beforeCancel, "取消删除后意外修改了文件");
            await filesDialog.ViewModel.UnscrapAsync(fileRow);
            Require(writes.LastOrDefault() == "{\"media_guids\":[\"media-a\"]}", "库文件视图解除匹配没有点名 media_guids");
            await filesDialog.ViewModel.DeleteAsync(fileRow, confirmed: true);
            Require(writes.LastOrDefault() == "{\"delete_file\":1,\"media_guids\":[\"media-a\"]}", "库文件视图删除没有发送 delete_file=1 与 media_guids");
            filesDialog.Hide();
            await filesShow;

            await CheckEmptyMenuAvailabilityAsync(home);

            // 库设置直达：真实设置页承载飞牛媒体库页，ShowHosted 把待打开的库标识交给媒体库页，
            // 列表读完后自动进入该库的编辑表单（与 ShellPage.ShowSettings 的宿主链路一致）。
            home.Release();
            _root.Children.Remove(frame);
            frame.Content = null;
            ResizeInspect(1420, 980);
            fixture.Capabilities.ServerKind = MediaServerKind.FnNas;
            fixture.Capabilities.InterfaceFlavor = ServerInterfaceFlavor.FnNas;
            fixture.Capabilities.IsAdministrator = true;
            var moviePilot = (MoviePilotService)fixture.Services.GetService(typeof(MoviePilotService))!;
            var settings = CreateHomeSettings(fixture, "fnnas-menu-settings", () => moviePilot);
            await settings.ViewModel.ReloadAsync();
            _root.Children.Add(settings);
            try
            {
                BeginSettingsFixtureVisit(settings);
                await settings.ViewModel.RefreshServerAdministrationAsync();
                var sourceKey = fixture.Session.Capture().Key;
                Field(settings, "_request", new SettingsRequest(fixture.Services, SettingsViewModel.FnNasLibrariesCategory)
                {
                    SourceKey = sourceKey,
                    FnNasLibraryId = "library-2",
                });
                Field(settings, "_pendingLibraryId", "library-2");
                var select = typeof(SettingsPage).GetMethod("Select", BindingFlags.Instance | BindingFlags.NonPublic)!;
                if (!(bool)select.Invoke(settings, [SettingsViewModel.FnNasLibrariesCategory, sourceKey])!)
                    typeof(SettingsPage).GetMethod("ShowHosted", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(settings, null);
                await UntilAsync(() => settings.CurrentPage is FnNasLibrariesPage page && page.ViewModel.Editing && page.ViewModel.LibraryName == "飞牛剧集");
                var settingsPage = (FnNasLibrariesPage)settings.CurrentPage;
                var navigation = (FnNasLibrariesRequest)settingsPage.NavigationRequest!;
                Require(navigation.LibraryId == "library-2", "库设置直达没有把库标识交给媒体库页");
                await LayoutAsync(settings);
                await SaveProbeScreenAsync("fnnas-menu-library-settings-screen.png");
                settingsPage.Release();
                Field(settings, "_request", null);
            }
            finally
            {
                settings.Release();
                _root.Children.Remove(settings);
            }

            Require(fixture.Actions.Plays == 0, "飞牛菜单探针意外播放");
            home.Release();
            await File.AppendAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "fnnas-menu-writes.txt"),
                string.Join("\n", writes) + "\nnotify=" + string.Join(" | ", notify) + "\n");
        }
        finally
        {
            foreach (var dialog in VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                         .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>()) dialog.Hide();
            if (frame.Content is HomePage page) page.Release();
            _root.Children.Remove(frame);
            ResizeInspect(1420, 980);
        }
        await CheckPersonMenuAvailabilityAsync();

        async Task CheckEmptyMenuAvailabilityAsync(HomePage home)
        {
            var seriesPoster = Descendants(home).OfType<PosterCard>().First(value => value.Card?.Item.Id == "menu-series");
            seriesPoster.EnsureActionLayer();
            await LayoutAsync(home);
            var more = Get<Button>(seriesPoster, "MoreButton");
            SetAdministrator(false);
            await UntilAsync(() => more.Visibility == Visibility.Collapsed);
            Require(seriesPoster.Card!.MoreVisibility == Visibility.Collapsed, "普通飞牛剧卡空菜单未收起更多入口");
            await SaveProbeScreenAsync("fnnas-menu-series-empty-screen.png");
            SetAdministrator(true);
            await UntilAsync(() => more.Visibility == Visibility.Visible);
            new ButtonAutomationPeer(more).Invoke();
            await UntilAsync(() => MenuItems().Any(row => row.Tag is ItemCommand.RefreshMetadata));
            SetAdministrator(false);
            await UntilAsync(() => OpenMenuPopups().Length == 0 && more.Visibility == Visibility.Collapsed);
            SetAdministrator(true);
            await UntilAsync(() => more.Visibility == Visibility.Visible);
            new ButtonAutomationPeer(more).Invoke();
            await UntilAsync(() => MenuItems().Any(row => row.Tag is ItemCommand.EditMetadata));
            await SaveProbeScreenAsync("fnnas-menu-series-restored-screen.png", OpenMenuPopups());
            CloseMenus();
            await UntilAsync(() => OpenMenuPopups().Length == 0);

            SetAdministrator(false);
            var seed = seriesPoster.Card.Item;
            home.Release();
            Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, seed)), "飞牛空菜单详情导航失败");
            var detail = (DetailPage)frame.Content;
            try
            {
                detail.AttachWindow(_window!);
                await UntilAsync(() => detail.IsReady && !detail.ViewModel.Busy);
                await LayoutAsync(detail);
                Require(!detail.ViewModel.NoticeOpen && detail.ViewModel.RestartVisibility == Visibility.Collapsed
                    && detail.ViewModel.TrailerButtonVisibility == Visibility.Collapsed, "飞牛空菜单详情夹具未处于无独有播放行的正常状态");
                var column = Get<Button>(detail, "ColumnMoreButton");
                var compact = Get<Button>(detail, "CompactMoreButton");
                Require(column.Visibility == Visibility.Collapsed && compact.Visibility == Visibility.Collapsed, "飞牛详情空菜单仍保留更多入口");
                await SaveProbeScreenAsync("fnnas-menu-detail-empty-screen.png");
                SetAdministrator(true);
                await UntilAsync(() => column.Visibility == Visibility.Visible && compact.Visibility == Visibility.Visible);
                await LayoutAsync(detail);
                var anchor = column.ActualWidth > 0 ? column : compact;
                new ButtonAutomationPeer(anchor).Invoke();
                await UntilAsync(() => MenuItems().Any(row => row.Tag is ItemCommand.EditMetadata));
                SetAdministrator(false);
                await UntilAsync(() => OpenMenuPopups().Length == 0 && column.Visibility == Visibility.Collapsed
                    && compact.Visibility == Visibility.Collapsed);
                SetAdministrator(true);
                await UntilAsync(() => column.Visibility == Visibility.Visible && compact.Visibility == Visibility.Visible);
                new ButtonAutomationPeer(anchor).Invoke();
                await UntilAsync(() => MenuItems().Any(row => row.Tag is ItemCommand.RefreshMetadata));
                await SaveProbeScreenAsync("fnnas-menu-detail-restored-screen.png", OpenMenuPopups());
                CloseMenus();
                await UntilAsync(() => OpenMenuPopups().Length == 0);
            }
            finally { detail.Release(); }
        }

        void SetAdministrator(bool value)
        {
            administrator = value;
            typeof(EmbySession).GetMethod("NotifyPermissionsChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(fixture.Session, [fixture.Session.Capture()]);
        }

        MenuFlyoutItem[] MenuItems() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<MenuFlyoutItem>().ToArray();
        void CloseMenus()
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .Where(popup => Descendants(popup.Child).OfType<MenuFlyoutPresenter>().Any()).ToArray()) popup.IsOpen = false;
        }
        IEnumerable<ContentDialog> OpenDialogs() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>();
    }

    private async Task CheckPersonMenuAvailabilityAsync()
    {
        // 飞牛人物卡进入作品库，PersonPage 的正常来源是 Emby/Jellyfin。这里用 Jellyfin 验证人物页头。
        using var fixture = CreateFixture();
        var person = new EmbyItem { Id = "menu-person", Name = "匿名人物", Type = EmbyItemType.Person };
        fixture.Transport.Reply = (request, token) =>
        {
            token.ThrowIfCancellationRequested();
            Require(request.Method == HttpMethod.Get && request.RequestUri!.Host == "person-menu.invalid", "人物空菜单夹具只允许匿名只读请求");
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal))
                return Task.FromResult(Json(new { ProductName = "Jellyfin", ServerName = "匿名人物库", Version = "10.10.7", Id = "person-menu" }));
            if (path.EndsWith("/Users/Me", StringComparison.Ordinal) || path.EndsWith("/Users/user", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Id = "user", Name = "user", Policy = new { IsAdministrator = false } }));
            if (path.EndsWith("/Items/menu-person", StringComparison.Ordinal)) return Task.FromResult(Json(person));
            if (path.EndsWith("/Items", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = Array.Empty<EmbyItem>(), TotalRecordCount = 0 }));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        await fixture.SelectAsync("person-menu.invalid", kind: MediaServerKind.Jellyfin);
        var administrator = false;
        fixture.Actions.MenuPermissions = _ => new(IsAdministrator: administrator);
        var frame = AddProbeFrame();
        PersonPage? page = null;
        try
        {
            Require(frame.Navigate(typeof(PersonPage), PersonRequest.For(fixture.Services, fixture.Session.Capture().Bind(person))), "人物空菜单页面导航失败");
            page = (PersonPage)frame.Content;
            await UntilAsync(() => page.ViewModel.IsReady && !page.ViewModel.Busy);
            await LayoutAsync(page);
            var more = Get<Button>(page, "MoreButton");
            Require(!page.ViewModel.NoticeOpen && more.Visibility == Visibility.Collapsed, "普通人物页空菜单仍保留更多入口或加载失败");
            await SaveProbeScreenAsync("person-menu-empty-screen.png");
            foreach (var enabled in new[] { true, false, true })
            {
                administrator = enabled;
                typeof(EmbySession).GetMethod("NotifyPermissionsChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(fixture.Session, [fixture.Session.Capture()]);
                await UntilAsync(() => more.Visibility == (enabled ? Visibility.Visible : Visibility.Collapsed));
                if (!enabled)
                {
                    await UntilAsync(() => OpenMenuPopups().Length == 0);
                    continue;
                }
                new ButtonAutomationPeer(more).Invoke();
                await UntilAsync(() => Descendants(OpenMenuPopup().Child).OfType<MenuFlyoutItem>()
                    .Any(row => row.Tag is ItemCommand.EditMetadata));
            }
            await SaveProbeScreenAsync("person-menu-restored-screen.png", OpenMenuPopups());
            Require(fixture.Actions.Plays == 0, "人物空菜单探针意外播放");
        }
        finally
        {
            foreach (var popup in OpenMenuPopups()) popup.IsOpen = false;
            page?.Release();
            frame.Content = null;
            _root.Children.Remove(frame);
        }
    }

    // 模拟移出成功后改号失败。仅服务回调是替身，编辑、标记、确认和重试都经过真实控件。
    private async Task CheckEpisodeRetryAsync()
    {
        var state = Momoka.FnNas.FnNasManageEpisodes.Create("第一季", "trim-s",
        [
            new JsonObject { ["media_guid"] = "m1", ["filename"] = "S01E01.mkv", ["season_number"] = 1, ["episode_number"] = 1 },
            new JsonObject { ["media_guid"] = "m2", ["filename"] = "S01E02.mkv", ["season_number"] = 1, ["episode_number"] = 2 }
        ]);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bodies = new List<string>();
        var removals = new List<string>();
        var dialog = new FnNasManageEpisodesDialog(state, async body =>
        {
            bodies.Add(body.ToJsonString());
            if (bodies.Count == 1)
            {
                await release.Task;
                throw new InvalidOperationException("离线改号失败");
            }
        }, (delete, ids) =>
        {
            removals.Add($"{delete}/{string.Join(',', ids)}");
            return Task.CompletedTask;
        })
        { XamlRoot = _root.XamlRoot };
        var shown = dialog.ShowAsync().AsTask();
        try
        {
            await LayoutAsync(dialog);
            var list = Get<ListView>(dialog, "FileList");
            var all = Get<ToggleButton>(dialog, "AllTab");
            var marked = Get<ToggleButton>(dialog, "MarkedTab");
            var confirm = Get<Button>(dialog, "ConfirmRemoveOnly");
            var problem = Get<InfoBar>(dialog, "Problem");
            var first = (Grid)list.Items[0];
            Descendants(first).OfType<TextBox>().Single(box => box.Tag is "集").Text = "5";
            await UntilAsync(() => state.Find("m1")?.DraftEpisode == "5");
            MetadataInvoke(Descendants(dialog).OfType<Button>().Single(button => button.Tag is "m2"));
            await UntilAsync(() => marked.Content as string == "待删除 (1)");
            Toggle(marked);
            await UntilAsync(() => marked.IsChecked == true && all.IsChecked == false
                && list.Items.Count == 1 && list.Items[0] is Grid { Tag: "m2" });
            ClickDialogPrimary(dialog);
            await UntilAsync(() => confirm.ActualHeight > 0 && confirm.IsEnabled);
            MetadataInvoke(confirm);
            await UntilAsync(() => bodies.Count == 1);
            var frozen = !marked.IsEnabled && !list.IsEnabled && !dialog.IsPrimaryButtonEnabled;
            release.SetResult();
            await UntilAsync(() => problem.IsOpen && dialog.IsPrimaryButtonEnabled);
            await LayoutAsync(dialog);
            RequirePosterControls(dialog, "fnnas-menu-episode-retry-screen.png");
            await SaveProbeScreenAsync("fnnas-menu-episode-retry-screen.png", PopupContaining(dialog));
            Require(frozen && all.IsEnabled && marked.IsEnabled && list.IsEnabled && marked.Content as string == "待删除"
                && all.IsChecked == true && marked.IsChecked == false && state.Find("m2") is null && state.PendingDeletion().Count == 0
                && list.Items.Count == 1 && list.Items[0] is Grid { Tag: "m1" }
                && Descendants(list).OfType<TextBox>().Single(b => b.Tag is "集").Text == "5"
                && dialog.Changed && dialog.Summary.Contains("移出", StringComparison.Ordinal)
                && problem.Message.Contains("移出", StringComparison.Ordinal) && problem.Message.Contains("失败", StringComparison.Ordinal),
                $"改号失败恢复错误，编辑已冻结={frozen}，{marked.Content}，剩余 {state.Rows.Count} 行，提示 {problem.Message}");
            ClickDialogPrimary(dialog);
            await shown.WaitAsync(TimeSpan.FromSeconds(4));
            Require(removals.SequenceEqual(["False/m2"]) && bodies.Count == 2 && bodies[0] == bodies[1]
                && bodies[1] == "{\"media_items\":[{\"media_guid\":\"m1\",\"season_number\":1,\"episode_number\":5,\"source\":\"trim_id\",\"source_id\":\"trim-s\"}]}"
                && dialog.Summary.Contains("移出", StringComparison.Ordinal) && dialog.Summary.Contains("季/集号", StringComparison.Ordinal),
                "重试重复移出、提交错误的编号或遗漏操作摘要");
        }
        finally
        {
            release.TrySetResult();
            if (!shown.IsCompleted) dialog.Release();
            await shown;
        }
    }
}
