using System.Xml.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using Momoka.Emby;
using Momoka.Music;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MusicTests
{
    public static void Register()
    {
        Test("音乐查询：艺术家、专辑顺序、分页与视频库隔离", () =>
        {
            var artist = MusicCatalog.Query("music", "fnmusic:artist:artist", EmbyItemType.MusicArtist, MusicSection.Tracks, 80, null);
            Assert.Equal("artist", artist.ArtistIds.Single());
            Assert.Equal(80, artist.StartIndex);
            Assert.Equal(80, artist.Limit);
            Assert.Equal(EmbyItemType.Audio, artist.IncludeItemTypes.Single());
            var album = MusicCatalog.Query("root", "album", EmbyItemType.MusicAlbum, MusicSection.Tracks, 0, "");
            Assert.Equal(EmbySortBy.Number, album.SortBy);
            Assert.Equal("", MusicCatalog.Query("root", "list", EmbyItemType.Playlist, MusicSection.Tracks, 0, null).SortBy);
            Assert.False(MusicCatalog.IsAudio(EmbyItemType.MusicVideo));
        });
        Test("音乐协议：艺术家目录和歌单保持专用路由与账号", () =>
        {
            using var handler = new MusicTransport();
            using var http = new EmbyHttp(handler);
            var client = new EmbyClient(http, new EmbyConnection(new Uri("https://music.invalid/emby/"), "fixture", "listener", "听众", "音乐", DeviceIdentity.Create("music-tests", "test")));
            client.GetItemsAsync(MusicCatalog.Query("root", null, null, MusicSection.Artists, 0, null), default).GetAwaiter().GetResult();
            Assert.Equal("/emby/Artists", handler.Last!.AbsolutePath);
            Assert.Contains("UserId=listener", handler.Last.Query);
            client.GetItemsAsync(MusicCatalog.Query("root", "artist", EmbyItemType.MusicArtist, MusicSection.Tracks, 0, null), default).GetAwaiter().GetResult();
            Assert.Contains("ArtistIds=artist", handler.Last.Query);
            Assert.False(handler.Last.Query.Contains("ParentId=artist", StringComparison.Ordinal));
            client.GetItemsAsync(MusicCatalog.Query("root", "playlist", EmbyItemType.Playlist, MusicSection.Tracks, 0, null), default).GetAwaiter().GetResult();
            Assert.Equal("/emby/Playlists/playlist/Items", handler.Last.AbsolutePath);
        });
        Test("音乐队列：重复歌曲按槽位前进，末尾停止", () =>
        {
            var queue = new MusicQueue();
            queue.Replace([Track("a"), Track("b"), Track("a")], 2);
            Assert.Equal(2, queue.Index);
            Assert.Equal(-1, queue.Next(automatic: true));
            Assert.Equal(1, queue.Previous());
            Assert.Equal(0, queue.Previous());
        });
        Test("音乐队列：单曲循环只拦自动前进，列表循环回到开头", () =>
        {
            var queue = new MusicQueue();
            queue.Replace([Track("a"), Track("b")], 0);
            queue.Repeat = MusicRepeat.One;
            Assert.Equal(0, queue.Next(automatic: true));
            Assert.Equal(1, queue.Next(automatic: false));
            queue.Repeat = MusicRepeat.All;
            Assert.Equal(0, queue.Next(automatic: true));
        });
        Test("音乐队列：随机不连续重复，上一曲返回实际播放顺序", () =>
        {
            var queue = new MusicQueue();
            queue.Replace([Track("a"), Track("b"), Track("c")], 0);
            queue.Shuffle = true;
            var next = queue.Next(automatic: false);
            Assert.True(next is 1 or 2);
            Assert.Equal(0, queue.Previous());
            queue.Clear();
            Assert.Equal(-1, queue.Next(automatic: true));
            Assert.Equal(0, queue.Items.Count);
        });
        Test("音乐播放栏：左侧四键、中间封面与曲目信息、右侧辅助键，保留原生按钮状态", () =>
        {
            var root = FindRoot();
            var path = Path.Combine(root, "src", "Momoka.Shell", "Views", "MusicPlayerBar.xaml");
            Assert.True(File.Exists(path), "音乐播放栏尚未实现");
            var document = XDocument.Load(path);
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var names = document.Descendants().Select(element => (string?)element.Attribute(x + "Name")).ToHashSet();
            foreach (var name in new[] { "PreviousButton", "PauseButton", "StopButton", "NextButton", "QueueButton", "VolumePanel", "SeekSlider", "CoverButton", "TitleButton" })
                Assert.True(names.Contains(name), name);
            XElement Named(string name) => document.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
            foreach (var name in new[] { "CoverButton", "TitleButton" })
            {
                Assert.Equal("Button", Named(name).Name.LocalName);
                Assert.Equal("OnExpand", (string?)Named(name).Attribute("Click"));
            }
            Assert.Equal("Button", Named("CoverFrame").Parent!.Name.LocalName);
            var surface = Named("Surface");
            Assert.Equal("Center", (string?)surface.Attribute("HorizontalAlignment"));
            Assert.True(surface.Attribute("BorderBrush") is null && surface.Attribute("BorderThickness") is null, "播放栏不应叠加卡片描边");
            Assert.Equal("{ThemeResource EgActionGlassBrush}", (string?)Named("SurfaceGlass").Attribute("Background"));
            var grid = Named("BarGrid");
            Assert.Equal("Auto,Auto,*,Auto", Columns(grid), "曲目信息需要占用剩余宽度");
            Assert.True(new[] { "PreviousButton", "PauseButton", "StopButton", "NextButton" }.SequenceEqual(Named("Transport")
                .Elements().Select(element => (string)element.Attribute(x + "Name")!)), "四键顺序改变");
            Assert.True(new[] { "ShuffleButton", "RepeatButton", "FavoriteButton", "QueueButton", "VolumeButton" }.SequenceEqual(Named("Extras")
                .Elements().Select(element => (string)element.Attribute(x + "Name")!)), "辅助按钮顺序被改变");
            Assert.Equal("{StaticResource MusicButtonStyle}", (string?)Named("PauseButton").Attribute("Style"));
            Assert.Equal("ToggleButton", Named("ShuffleButton").Name.LocalName);
            Assert.Equal("{x:Bind ViewModel.Shuffle, Mode=OneWay}", (string?)Named("ShuffleButton").Attribute("IsChecked"));
            Assert.Equal("42", (string?)Named("CoverFrame").Attribute("Width"));
            Assert.Equal("{StaticResource EgSmallArtworkCornerRadius}", (string?)Named("CoverFrame").Attribute("CornerRadius"));
            Assert.Equal("1", (string?)Named("CoverButton").Attribute("Grid.Column"));
            Assert.Equal("2", (string?)Named("TrackInfo").Attribute("Grid.Column"));
            Assert.True(Named("Transport").Attribute("Grid.Column") is null);
            Assert.Equal("360", (string?)Named("TrackInfo").Attribute("MaxWidth"));
            Assert.Equal("360", (string?)Named("SeekSlider").Attribute("MaxWidth"));
            Assert.Equal("Left", (string?)Named("SeekSlider").Attribute("HorizontalAlignment"));
            foreach (var name in new[] { "PreviousButton", "StopButton", "NextButton", "ShuffleButton", "RepeatButton", "FavoriteButton" })
                Assert.Equal("PathIcon", Named(name).Elements().Single().Name.LocalName);
            var code = File.ReadAllText(Path.ChangeExtension(path, ".xaml.cs"));
            Assert.False(code.Contains("ShuffleButton.Opacity", StringComparison.Ordinal), "随机应使用原生选中状态");
        });
        Test("音乐库：分区与搜索共用页签外观，页内不重复标题和图标", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MusicLibraryPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            Assert.False(page.Descendants().Any(element => (string?)element.Attribute(x + "Name") == "MusicTitle"
                || (string?)element.Attribute("Text") is "音乐库" or "{x:Bind ViewModel.Title, Mode=OneWay}"));
            var surface = page.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "SectionSurface");
            Assert.Equal("{StaticResource EgPageTabTrackStyle}", (string?)surface.Attribute("Style"));
            Assert.Equal("{x:Bind ViewModel.TabsVisibility, Mode=OneWay}", (string?)surface.Attribute("Visibility"));
            Assert.False(surface.Parent!.Descendants().Any(element => element.Name.LocalName == "Path"));
            var grid = surface.Elements().Single();
            Assert.Equal("Grid", grid.Name.LocalName);
            var layers = grid.Elements().ToArray();
            Assert.Equal(2, layers.Length);
            Assert.Equal("Canvas", layers[0].Name.LocalName);
            Assert.Equal("False", (string?)layers[0].Attribute("IsHitTestVisible"));
            var tabs = layers[1];
            Assert.Equal("WrapRow", tabs.Name.LocalName);
            Assert.Equal("True", (string?)tabs.Attribute("CenterRows"));
            Assert.Equal("0", (string?)tabs.Attribute("Spacing"));
            Assert.Equal("4", (string?)tabs.Attribute("RowSpacing"));
            Assert.Equal(5, tabs.Elements().Count());
            foreach (var tab in tabs.Elements())
            {
                Assert.Equal("ToggleButton", tab.Name.LocalName);
                Assert.Equal("{StaticResource EgPageTabStyle}", (string?)tab.Attribute("Style"));
                Assert.Equal("OnSectionClick", (string?)tab.Attribute("Click"));
            }
            Assert.False(page.Descendants().Attributes(x + "Key").Any(key => key.Value == "MusicTabStyle"
                || key.Value.StartsWith("ToggleButton", StringComparison.Ordinal)), "音乐页不应自行覆盖页签状态");
        });
        Test("音乐音量：播放栏与整页共用一行静音、原生音量条和百分比", () =>
        {
            var views = Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views");
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var file in new[] { "MusicPlayerBar.xaml", "MusicPlayerPage.xaml" })
            {
                var view = XDocument.Load(Path.Combine(views, file));
                var button = view.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "VolumeButton");
                Assert.True(button.Descendants().Any(element => element.Name.LocalName == "MusicVolumePanel"));
                Assert.Equal("OnVolumeWheel", (string?)button.Attribute("PointerWheelChanged"));
                var flyout = button.Descendants().Single(element => element.Name.LocalName == "Flyout");
                Assert.Equal("{x:Bind VolumeButton}", (string?)flyout.Attribute("OverlayInputPassThroughElement"));
                var volumeGlyph = button.Elements().Single(element => element.Name.LocalName == "MorphingStateGlyph");
                AssertVolumeIcons(volumeGlyph, "PathIcon");
                var play = view.Descendants().Single(element => (string?)element.Attribute(x + "Name") ==
                    (file == "MusicPlayerBar.xaml" ? "PauseButton" : "PlayButton"));
                var glyph = play.Descendants().Single(element => element.Name.LocalName == "MorphingStateGlyph");
                Assert.Equal("True", (string?)glyph.Attribute("IsTransport"));
                Assert.Equal("{x:Bind ViewModel.Paused, Mode=OneWay}", (string?)glyph.Attribute("IsAlternate"));
                Assert.True(glyph.Elements().Where(element => element.Name.LocalName == "PathIcon")
                    .Select(element => (string?)element.Attribute("Data"))
                    .SequenceEqual(["{x:Bind Icons.PauseSymbol, Mode=OneTime}", "{x:Bind Icons.PlaySymbol, Mode=OneTime}"]));
            }
            var volumePath = Path.Combine(views, "MusicVolumePanel.xaml");
            var volume = XDocument.Load(volumePath);
            XElement Named(string name) => volume.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
            var panelRoot = volume.Root!.Elements().Single(element => element.Name.LocalName == "Grid");
            Assert.Equal("OnWheel", (string?)panelRoot.Attribute("PointerWheelChanged"));
            Assert.Equal("Transparent", (string?)panelRoot.Attribute("Background"));
            Assert.Equal("Auto,*,Auto", Columns(Named("VolumeSlider").Parent!));
            Assert.Equal("OnMute", (string?)Named("MuteButton").Attribute("Click"));
            AssertVolumeIcons(Named("MuteGlyph"), "PathIcon");
            var player = XDocument.Load(Path.Combine(views, "PlayerPage.xaml"));
            AssertVolumeIcons(player.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "MuteMotion"), "FontIcon");

            static void AssertVolumeIcons(XElement glyph, string kind)
            {
                Assert.Equal("{x:Bind ViewModel.Muted, Mode=OneWay}", (string?)glyph.Attribute("IsAlternate"));
                var icons = glyph.Elements().ToArray();
                Assert.Equal(2, icons.Length);
                Assert.True(icons.All(icon => icon.Name.LocalName == kind));
                Assert.Null(icons[0].Attribute("Opacity"));
                Assert.Equal("0", (string?)icons[1].Attribute("Opacity"));
                if (kind == "FontIcon")
                {
                    Assert.Equal("{x:Bind ViewModel.AudibleGlyph, Mode=OneWay}", (string?)icons[0].Attribute("Glyph"));
                    Assert.Equal("\uE74F", (string?)icons[1].Attribute("Glyph"));
                }
                else
                {
                    Assert.Equal("{x:Bind Icons.Audible(ViewModel.Volume), Mode=OneWay}", (string?)icons[0].Attribute("Data"));
                    Assert.Equal("{x:Bind Icons.Silent, Mode=OneTime}", (string?)icons[1].Attribute("Data"));
                }
            }

            Assert.Equal("MusicVolumeSlider", Named("VolumeSlider").Name.LocalName);
            Assert.Equal("1", (string?)Named("VolumeSlider").Attribute("Grid.Column"));
            Assert.Equal("{x:Bind ViewModel.VolumeMaximum, Mode=OneWay}", (string?)Named("VolumeSlider").Attribute("Maximum"));
            Assert.Equal("2", (string?)Named("VolumeReadout").Attribute("Grid.Column"));
            Assert.Equal("{x:Bind ViewModel.VolumePercent, Mode=OneWay}", (string?)Named("VolumeReadout").Attribute("Text"));
            var panelCode = File.ReadAllText(volumePath + ".cs");
            Assert.True(panelCode.Contains("private async void OnWheel", StringComparison.Ordinal)
                && panelCode.Contains("await ViewModel.StepVolumeAsync(step)", StringComparison.Ordinal),
                "展开的音量条没有把滚轮换算为音量步长");
            foreach (var file in new[] { "MusicPlayerBar.xaml.cs", "MusicPlayerPage.xaml.cs" })
            {
                var code = File.ReadAllText(Path.Combine(views, file));
                Assert.True(code.Contains("MusicVolumeWheel.Step(", StringComparison.Ordinal), file + " 未使用统一滚轮步长");
                Assert.True(code.Contains("VolumeToolTip.IsOpen = VolumeButton.Flyout?.IsOpen != true;", StringComparison.Ordinal),
                    file + " 展开音量条时仍弹出悬停提示");
                Assert.True(code.Contains("volumeFlyout.Opening +=", StringComparison.Ordinal)
                    && code.Contains("ToolTipService.SetToolTip(VolumeButton, VolumeToolTip)", StringComparison.Ordinal),
                    file + " 展开音量条时未停用重复的悬停提示");
            }
        });
        Test("音乐音量：滚轮步长统一换算并忽略横向与零增量", () =>
        {
            Assert.Equal(2d, MusicVolumeWheel.Step(120, horizontal: false));
            Assert.Equal(-2d, MusicVolumeWheel.Step(-120, horizontal: false));
            Assert.Equal(1d, MusicVolumeWheel.Step(60, horizontal: false));
            Assert.Equal(-1d, MusicVolumeWheel.Step(-60, horizontal: false));
            Assert.Equal(4d, MusicVolumeWheel.Step(240, horizontal: false));
            Assert.Equal(null, MusicVolumeWheel.Step(0, horizontal: false));
            Assert.Equal(null, MusicVolumeWheel.Step(120, horizontal: true));
            Assert.Equal(null, MusicVolumeWheel.Step(-120, horizontal: true));
            Assert.Equal(null, MusicVolumeWheel.Step(0, horizontal: true));
        });
        Test("音乐只读探针：页签独选参数与禁播、禁保存接线", () =>
        {
            string[] args = ["--probe-shell", "--probe-section", "PAGE-TABS", "--screen=-2"];
            Infrastructure.StartupArgs.ValidateShellProbe(args);
            var selected = Infrastructure.StartupArgs.ShellProbeSectionFilter(args)!;
            Assert.True(selected.SetEquals([Infrastructure.ShellProbeSections.PageTabs]));
            Assert.False(Infrastructure.ShellProbeSections.AllowsPointer(selected));
            Assert.Throws<ArgumentException>(() => Infrastructure.StartupArgs.ValidateShellProbe([.. args, "--play"]));
            var source = File.ReadAllText(Path.Combine(FindRoot(), "src", "Momoka.Shell", "ShellNavigationProbe.Music.cs"));
            var start = source.IndexOf("private async Task MusicIdleSurfacesAsync()", StringComparison.Ordinal);
            var end = source.IndexOf("private sealed class MusicProbeBackend", StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start);
            var body = source[start..end];
            Assert.Contains("{ Count: 1 } tabs && tabs.Contains(ShellProbeSections.PageTabs)", source);
            Assert.Contains("MusicIdleSurfacesAsync, 30, ShellProbeSections.PageTabs)", source);
            foreach (var required in new[] { "allowPlayback: false", "audioBackendFactory: () => throw", "BeforeStart = () => throw",
                "fixture.Transport.Reply = (_, _) => throw", "fixture.Transport.Requests.Count == 0", "guard.Attempts == 0",
                "playback.Generation == 0", "!vm.HasIntent", "SaveDeferred() => throw", "TrySave() => throw", "Save() => throw",
                "Invoke(VisibleButton(bar, \"TitleButton\"))", "Invoke(VisibleButton(page, \"CollapseButton\"))",
                "await InspectAsync(bar,", "await InspectAsync(page,", "PopupContaining(panel)", "finally { flyout.Hide(); }",
                "!ShellProbeSections.AllowsPointer(_options.ProbeSections)", "DualScreenProbe.IsSecondary",
                "SaveSettledFrameAsync(panel,", "-volume-screen.png\", owner)", "!flyout.IsOpen && !owner.IsOpen" })
                Assert.Contains(required, body);
            foreach (var forbidden in new[] { ".PlayAsync(", "MusicVolumeBackend", "MusicProbeBackend", "SetValue(",
                "ShellProbePointer(", "fixture.SettingsService", "SelectDefaultAsync(", "SelectAsync(", "Invoke(mute)" })
                Assert.DoesNotContain(forbidden, body);
        });
        Test("音乐布局检查：单独选择且拒绝与真实起播混用", () =>
        {
            string[] args = ["--probe-shell", "--probe-section", "MUSIC-LAYOUT", "--screen=-2"];
            Infrastructure.StartupArgs.ValidateShellProbe(args);
            Assert.True(Infrastructure.StartupArgs.ShellProbeSectionFilter(args)!.SetEquals(["music-layout"]));
            Assert.Throws<ArgumentException>(() => Infrastructure.StartupArgs.ValidateShellProbe([.. args, "--play"]));
        });
        Test("音乐文档：列表顺序、失败重试、本机随机播放和主屏验证入口一致", () =>
        {
            var root = FindRoot();
            var docs = Path.Combine(root, "docs");
            var features = Path.Combine(root, ".claude", "skills", "momoka-verification", "features");
            var guide = File.ReadAllText(Path.Combine(docs, "音乐媒体库.md"));
            var matrix = File.ReadAllText(Path.Combine(docs, "后端能力矩阵.md"));
            var sourceMap = File.ReadAllText(Path.Combine(docs, "源码结构.md"));
            var index = File.ReadAllText(Path.Combine(features, "README.md"));
            var recipe = File.ReadAllText(Path.Combine(features, "music-library.md"));
            foreach (var document in new[] { guide, matrix, sourceMap, index, recipe })
            {
                Assert.DoesNotContain("自动乱序", document);
                Assert.DoesNotContain("进库乱序", document);
                Assert.DoesNotContain("重进首曲改变", document);
            }
            foreach (var expected in new[] { "服务端顺序", "刷新按钮", "重试", "默认顺序播放", "只保存在本机", "偏好备份", "导入偏好", "恢复默认" })
                Assert.Contains(expected, guide);
            Assert.Contains("[音乐列表顺序与随机播放](音乐媒体库.md)", matrix);
            Assert.Contains("MusicLibraryViewModel.cs", sourceMap);
            Assert.Contains("MusicPlaybackViewModel.cs", sourceMap);
            Assert.Contains("[音乐列表与随机播放](music-library.md)", index);
            var privacy = File.ReadAllText(Path.Combine(root, "PRIVACY.md"));
            Assert.Contains("导出的偏好备份不携带本机的选择", privacy);
            Assert.Contains("Exported preferences exclude your local shuffle choice", privacy);
            foreach (var expected in new[] { "MusicTrackLoadMore", "重试", "随机播放", "music-library-retried-screen.png",
                "music-shuffle-on-screen.png", "music-shuffle-off-screen.png", "music-playback-modes.json", "restoredShuffle" })
                Assert.Contains(expected, recipe);

            string[] args = ["--probe-shell", "--probe-section", "page-tabs,music-controls", "--screen=-2"];
            Assert.Contains(string.Join(" ", args), guide);
            Infrastructure.StartupArgs.ValidateShellProbe(args);
            var selected = Infrastructure.StartupArgs.ShellProbeSectionFilter(args)!;
            Assert.True(selected.SetEquals([Infrastructure.ShellProbeSections.PageTabs, Infrastructure.ShellProbeSections.MusicControls]));
            Assert.False(Infrastructure.ShellProbeSections.AllowsPointer(selected));
        });
        Test("音乐界面：分区决定曲目表与封面墙，读数与第二行各有说法", () =>
        {
            Assert.True(MusicCatalog.UsesCoverWall(MusicSection.Albums));
            Assert.True(MusicCatalog.UsesCoverWall(MusicSection.Artists));
            Assert.True(MusicCatalog.UsesCoverWall(MusicSection.Playlists));
            Assert.False(MusicCatalog.UsesCoverWall(MusicSection.Tracks));
            Assert.False(MusicCatalog.UsesCoverWall(MusicSection.Favorites));
            Assert.Equal("492 首", MusicCatalog.CountLabel(MusicSection.Tracks, 492));
            Assert.Equal("12 张", MusicCatalog.CountLabel(MusicSection.Albums, 12));
            Assert.Equal("3 位", MusicCatalog.CountLabel(MusicSection.Artists, 3));
            Assert.Equal("5 个", MusicCatalog.CountLabel(MusicSection.Playlists, 5));
            Assert.Equal(MusicCatalog.WallTileWidth + Momoka.Infrastructure.CardSize.Chrome, MusicCatalog.WallTileHeight);

            var track = new EmbyItem { Id = "t", Name = "红豆", Type = EmbyItemType.Audio, Artists = ["王菲"], Album = "匆匆那年" };
            Assert.Equal("王菲 · 匆匆那年", MusicCatalog.RowSubtitle(track, insideAlbum: false));
            Assert.Equal("王菲", MusicCatalog.RowSubtitle(track, insideAlbum: true));

            var album = new EmbyItem
            {
                Id = "a",
                Name = "匆匆那年",
                Type = EmbyItemType.MusicAlbum,
                AlbumArtists = [new EmbyNamedId { Id = "x", Name = "王菲" }]
            };
            Assert.Equal("王菲", MusicCatalog.WallSubtitle(album));
            // 艺术家与歌单的第二行留空：ChildCount 在各家协议里含义不同，不拿它编一个数字。
            Assert.Equal("", MusicCatalog.WallSubtitle(new EmbyItem
            { Id = "p", Name = "王菲", Type = EmbyItemType.MusicArtist, ChildCount = 9 }));
            Assert.Equal("", MusicCatalog.WallSubtitle(new EmbyItem
            { Id = "l", Name = "夜路", Type = EmbyItemType.Playlist, ChildCount = 9 }));
        });
        Test("音乐界面：曲目表与封面墙两个模板，分区不再用单选圆点", () =>
        {
            var path = Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MusicLibraryPage.xaml");
            var document = XDocument.Load(path);
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var keys = document.Descendants().Select(element => (string?)element.Attribute(x + "Key"))
                .Where(key => key is not null).ToHashSet();
            Assert.True(keys.Contains("MusicTrackTemplate"), "缺少曲目表模板");
            Assert.True(keys.Contains("MusicTileTemplate"), "缺少封面墙模板");
            var tracks = document.Descendants().Where(element => (string?)element.Attribute("SizeChanged") == "OnTrackColumnsSizeChanged").ToArray();
            Assert.Equal(2, tracks.Length);
            foreach (var track in tracks)
            {
                Assert.Equal("44,*,64", Columns(track.Parent!), "封面与时长列的宽度要和表头一致");
                Assert.Equal("3*,2*,2*", Columns(track), "曲目、艺术家和专辑的初始宽度比例");
            }
            var row = document.Descendants().Single(element => (string?)element.Attribute(x + "Key") == "MusicTrackTemplate");
            Assert.True(row.Descendants().Any(element => (string?)element.Attribute(x + "Name") == "CompactCredits"));
            Assert.True(row.Descendants().Any(element => (string?)element.Attribute("Text") == "{x:Bind Item.Album, Mode=OneWay}"));
            Assert.True(document.Descendants().Any(element => element.Name.LocalName == "UniformGridLayout"),
                "封面墙没有换行网格");
            Assert.False(document.Descendants().Any(element => element.Name.LocalName == "RadioButton"),
                "分区仍在使用单选圆点");
        });
        Test("音乐播放页：封面/歌名入口、整页控件与歌词状态接线", () =>
        {
            var root = FindRoot();
            var pagePath = Path.Combine(root, "src", "Momoka.Shell", "Views", "MusicPlayerPage.xaml");
            Assert.True(File.Exists(pagePath), "音乐播放页尚未实现");
            var page = XDocument.Load(pagePath);
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var names = page.Descendants().Select(element => (string?)element.Attribute(x + "Name")).ToHashSet();
            foreach (var name in new[]
            {
                "WindowBar", "CollapseButton", "MinimizeButton", "MaximizeButton", "CloseButton",
                "MinimizeGlyph", "MaximizeGlyph", "CloseGlyph",
                "CoverFrame", "SeekSlider", "PlayButton", "PreviousButton",
                "NextButton", "ShuffleButton", "FavoriteButton", "VolumeButton", "QueueButton", "LyricsList"
            })
                Assert.True(names.Contains(name), name);
            foreach (var removed in new[] { "FullscreenButton", "FullscreenIcon" })
                Assert.False(names.Contains(removed), "音乐播放页不应再保留 " + removed + "（全屏显示按钮已去掉）");
            var windowBar = page.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "WindowBar");
            Assert.Equal("Transparent", (string?)windowBar.Attribute("Background"));
            foreach (var handler in new[]
            {
                ("OnWindowBarPointerPressed", "PointerPressed"), ("OnWindowBarPointerMoved", "PointerMoved"),
                ("OnWindowBarPointerReleased", "PointerReleased"), ("OnWindowBarPointerCaptureLost", "PointerCaptureLost"),
                ("OnWindowBarPointerCanceled", "PointerCanceled")
            })
                Assert.Equal(handler.Item1, (string?)windowBar.Attribute(handler.Item2));
            var content = page.Descendants().Single(element => element.Name.LocalName == "Grid"
                && (string?)element.Attribute("RowDefinitions") == "64,*,56");
            Assert.Equal("28,20,28,20", (string?)content.Attribute("Padding"));
            Assert.False(page.Descendants().Any(element => (string?)element.Attribute("Click") == "OnFullscreen"),
                "音乐播放页仍挂着全屏点击事件");
            var windowButtons = page.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "WindowButtons");
            Assert.Equal("MinimizeButton,MaximizeButton,CloseButton",
                string.Join(',', windowButtons.Elements().Select(element => (string?)element.Attribute(x + "Name"))));

            var bar = XDocument.Load(Path.Combine(Path.GetDirectoryName(pagePath)!, "MusicPlayerBar.xaml"));
            foreach (var view in new[] { page, bar })
            {
                var seek = view.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "SeekSlider");
                var thumb = seek.Descendants().Single(element => (string?)element.Attribute(x + "Key") == "SliderThumbCornerRadius");
                Assert.Equal("StaticResource", thumb.Name.LocalName);
                Assert.Equal("EgMusicSliderThumbCornerRadius", (string?)thumb.Attribute("ResourceKey"));
            }
            var cover = page.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "CoverFrame");
            Assert.Equal("{StaticResource EgLargeArtworkCornerRadius}", (string?)cover.Attribute("CornerRadius"));
            var column = page.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "NowPlaying");
            Assert.Equal("Auto,0,Auto", Columns(column.Parent!), "两栏之间留出可调的间隔列");
            Assert.Equal("Auto,*,Auto,*,Auto", Columns(column.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "TransportRow")));
            foreach (var name in new[] { "CoverFrame", "SeekSlider", "TransportRow", "VolumeButton", "RepeatMenuItem" })
                Assert.True(column.Descendants().Any(element => (string?)element.Attribute(x + "Name") == name), name + " 应在左栏");
            Assert.False(column.Descendants().Any(element => (string?)element.Attribute(x + "Name") == "QueueButton"));
            Assert.True(column.Descendants().Any(element => (string?)element.Attribute("Text") == "{x:Bind ViewModel.FormatLabel, Mode=OneWay}"));
            Assert.False(page.Descendants().Any(element => (string?)element.Attribute(x + "Key") == "MusicPageLyricsFadeBrush"),
                "歌词区不应单独叠加会露出矩形边缘的渐隐层");

            var userControl = page.Root!;
            Assert.Equal("Dark", (string?)userControl.Attribute("RequestedTheme"));
            Assert.True(page.Descendants().Any(element => element.Name.LocalName == "KeyboardAccelerator"
                && (string?)element.Attribute("Key") == "Escape"), "播放页没有 Escape 收起");

            // 封面与氛围图必须各自绑到播放页的大图/小图，不能拿播放栏那张 48 的卡冒充。
            var artwork = page.Descendants()
                .Where(element => element.Name.LocalName == "Image")
                .Select(element => (string?)element.Attribute(XName.Get("CardArtwork.Item", "using:Momoka.Shell.Views")))
                .Where(value => value is not null).ToArray();
            Assert.True(artwork.Any(value => value!.Contains("CoverArtwork", StringComparison.Ordinal)), "缺少大封面接线");
            Assert.True(artwork.Any(value => value!.Contains("AmbientArtwork", StringComparison.Ordinal)), "缺少氛围底图接线");
            Assert.True(page.Descendants().Any(element => element.Name.LocalName == "ListView"
                && (string?)element.Attribute("ItemsSource") == "{x:Bind ViewModel.Lyrics, Mode=OneWay}"), "歌词列表没有接线");

            var code = File.ReadAllText(Path.ChangeExtension(pagePath, ".xaml.cs"));
            Assert.True(code.Contains("CollapseRequested", StringComparison.Ordinal), "播放页没有收起事件");
            var folder = Path.GetDirectoryName(pagePath)!;
            var pageInput = File.ReadAllText(Path.Combine(folder, "MusicPlayerPage.Input.cs"));
            var barInput = File.ReadAllText(Path.Combine(folder, "MusicPlayerBar.xaml.cs"));
            var gesture = File.ReadAllText(Path.Combine(folder, "MusicSeekInput.cs"));
            Assert.Contains("AttachSeekInput();", code);
            foreach (var surface in new[] { pageInput, barInput })
            {
                Assert.Contains("new MusicSeekInput(this, SeekSlider,", surface);
                Assert.Contains("_seekInput?.Cancel();", surface);
            }
            Assert.Contains("model.BeginScrub()", gesture);
            Assert.Contains("drag.Model.EndScrubAsync(drag.Owner, _slider.Value)", gesture);
            Assert.True(code.Contains("ScrollIntoView", StringComparison.Ordinal), "歌词没有随播放滚动");
            Assert.True(code.Contains("Environment.TickCount64", StringComparison.Ordinal), "用户滚动后没有暂停自动跟随");

            // 全屏按钮退役后，页顶四键必须走真实的窗口入口；关闭键走 HostWindow.Close，不能拿收起事件顶替。
            Assert.False(code.Contains("_enteredFull", StringComparison.Ordinal), "音乐播放页还留着旧的进入全屏状态");
            Assert.False(code.Contains("Fullscreen = !_window.Fullscreen", StringComparison.Ordinal), "音乐播放页还会切窗口全屏");
            Assert.Contains("_window?.Minimize();", code);
            Assert.Contains("_window.ToggleMaximize();", code);
            Assert.Contains("_window?.Close();", code);
            Assert.Contains("_window?.PlaybackTitleBar != true", code);
            Assert.Contains("_window.BeginDrag(grab)", code);
            Assert.Contains("_window.DragTo(cursor)", code);
            Assert.Contains("_window.GeometryChanged += OnWindowGeometryChanged;", code);
            Assert.Contains("_window.GeometryChanged -= OnWindowGeometryChanged;", code);
            Assert.Contains("MaximizeGlyph.Glyph = maximized ? \"\\uE923\" : \"\\uE922\";", code);
            Assert.Contains("UiText.Translate(maximized ? \"还原\" : \"最大化\")", code);

            var shell = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "ShellPage.xaml"));
            Assert.True(shell.Contains("<local:MusicPlayerPage x:Name=\"MusicPlayer\" Canvas.ZIndex=\"19\"", StringComparison.Ordinal),
                "外壳没有把音乐页挂到全窗层（ZIndex 19）");
            Assert.False(shell.Contains("但留在标题栏那排按钮之下", StringComparison.Ordinal), "外壳还在注释里保留旧的标题栏之下方案");
            var shellMusic = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "ShellPage.Music.cs"));
            Assert.True(shellMusic.Contains("ExpandRequested += OpenMusicPage", StringComparison.Ordinal), "播放栏入口没有接线");
            Assert.True(shellMusic.Contains("CloseMusicPageCore(focusBar: false)", StringComparison.Ordinal), "导航时没有收起播放页");
            Assert.True(shellMusic.Contains("Chrome.Visibility = Visibility.Collapsed;", StringComparison.Ordinal), "打开整窗音乐页时没有收起浏览标题栏");
            Assert.True(shellMusic.Contains("_window?.PlaybackTitleBar = true;", StringComparison.Ordinal), "打开整窗音乐页时没有收起系统标题栏");
            Assert.True(shellMusic.Contains("Chrome.Visibility = Visibility.Visible;", StringComparison.Ordinal), "收起音乐页时没有恢复浏览标题栏");
            Assert.True(shellMusic.Contains("_window?.PlaybackTitleBar = false;", StringComparison.Ordinal), "收起音乐页时没有恢复系统标题栏");
            Assert.True(shellMusic.Contains("Player.Visibility != Visibility.Visible", StringComparison.Ordinal),
                "收起播放页时没有给视频播放让位（内容区会在 mpv 子窗口上重画）");
        });
    }

    private static string Columns(XElement grid) => grid.Attribute("ColumnDefinitions")?.Value
        ?? string.Join(",", grid.Element(grid.Name.Namespace + "Grid.ColumnDefinitions")!.Elements()
            .Select(element => element.Attribute("Width")!.Value));

    private static EmbyItem Track(string id) => new() { Id = id, Name = id, Type = EmbyItemType.Audio };

    private sealed class MusicTransport : HttpMessageHandler
    {
        public Uri? Last { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(JsonSerializer.Serialize(new ItemsResult()), Encoding.UTF8, "application/json") });
        }
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("找不到当前工作树");
    }
}
