using CommunityToolkit.WinUI.Controls;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Views;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task InspectAsync()
    {
        using var fixture = await CreateFixture(new SearchProbeServer()).SelectDefaultAsync();
        fixture.Settings.MoviePilot.Enabled = true;
        fixture.Settings.MoviePilot.Url = "https://moviepilot.invalid:3001";
        fixture.Settings.MoviePilot.Username = "fixture";
        new Momoka.Configuration.MoviePilotCredentials(Momoka.Configuration.PassthroughSecretProtector.Instance)
            .SetPassword(fixture.Settings.MoviePilot, "fixture");
        var image = await FixtureImageAsync();
        using var subscriptionCoversServer = new SubscriptionProbeServer { Poster = image, SubscriberAvatars = true };
        subscriptionCoversServer.Items[4]["username"] = "second-user";
        subscriptionCoversServer.Items[4]["last_update"] = DateTimeOffset.Now.AddDays(-4).ToString("O");
        using var subscriptionCoversService = SubscriptionService(subscriptionCoversServer).Item2;
        SubscriptionRows? subscriptionCovers = null;
        var item = Series();
        item.Name = "离线示例 · 媒体导航与封面管理";
        item.BackdropImageTags = ["a", "b"];
        item.ImageTags["Primary"] = "poster";
        item.ImageTags["Logo"] = "logo";
        fixture.Transport.Reply = (request, _) => request.RequestUri!.AbsolutePath.Contains("/Images/", StringComparison.Ordinal)
            ? Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(image) })
            : Task.FromResult(FakeTransport.Standard(request));
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // 顶部留出标题栏那 40 DIP：内容铺到标题栏底下，不留这一截最右两颗按钮会被窗口按钮压住，
        // 手点时按到的是标题栏。WrapRow 让这排排不下时自动换行（这台机器的副屏只有一千零几十宽）。
        var controls = new WrapRow { Spacing = 8, RowSpacing = 6, Margin = new Thickness(12, 40, 12, 8) };
        var frame = new Frame();
        Grid.SetRow(frame, 1);
        layout.Children.Add(controls);
        layout.Children.Add(frame);
        _root.Children.Add(layout);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inspectKeyboardStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var busy = false;
        MoviePilotJourneySession? moviePilotJourney = null;
        using var settingsMoviePilot = new MoviePilotClient(new RejectNetwork());
        using var animationPreference = new ProbeMotionScope();
        void Add(string id, string label, Func<Task> action, bool keepJourney = false)
        {
            var button = new Button { Content = label };
            AutomationProperties.SetAutomationId(button, id);
            button.Click += async (_, _) =>
            {
                if (busy) return;
                busy = true;
                try
                {
                    if (!keepJourney)
                    {
                        moviePilotJourney?.Dispose();
                        moviePilotJourney = null;
                    }
                    await action();
                }
                finally { busy = false; }
            };
            controls.Children.Add(button);
        }
        AddCheck("InspectPlayerSpeed", "播放倍速与跳章", () => PlayerSpeedAsync(inspect: true), ShellProbeSections.Playback, 740);
        AddCheck("InspectPlayerDisplayShortcuts", "播放信息快捷键", async () =>
        {
            inspectKeyboardStarted.TrySetResult();
            await PlayerDisplayAsync(inspect: true);
        }, ShellProbeSections.Playback, 740);
        Add("InspectHome", "首页", () =>
        {
            frame.Navigate(typeof(HomePage), new HomeRequest(fixture.Services,
                [new EmbyItem { Id = "library", Name = "离线媒体库", Type = EmbyItemType.CollectionFolder, CollectionType = "movies", ImageTags = new() { ["Primary"] = "library" } }], null));
            return Task.CompletedTask;
        });
        Add("InspectLibrary", "媒体库", () =>
        {
            frame.Navigate(typeof(LibraryPage), LibraryRequest.Search(fixture.Services, "离线示例"));
            return Task.CompletedTask;
        });
        Add("InspectDetail", "剧集详情", () =>
        {
            frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, item));
            return Task.CompletedTask;
        });
        Add("InspectResources", "资源搜索", async () =>
        {
            await ConnectMoviePilotAsync(fixture);
            frame.Navigate(typeof(LibraryPage), LibraryRequest.Search(fixture.Services));
            Get<Segmented>((LibraryPage)frame.Content, "SourceTabs").SelectedIndex = 2;
        });
        Add("InspectFile", "单集文件", () =>
        {
            frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, Episode("a")));
            return Task.CompletedTask;
        });
        Add("InspectSettingsOpening", "聚合设置开窗", () => SettingsOpeningAsync(inspect: true));
        AddCheck("InspectSettingsInlineHost", "主窗内设置布局与返回", InlineSettingsHostAsync, ShellProbeSections.Settings);
        AddCheck("InspectSettingsSearchLayout", "设置搜索、无标题分隔线与滚动条避让", SettingsSearchLayoutAsync, ShellProbeSections.Settings, 60);
        AddCheck("InspectSettingsSearchThemes", "设置输入框其余配色与焦点恢复", SettingsSearchThemesAsync, ShellProbeSections.Settings, 60);
        AddCheck("InspectMoreFormsReference", "更多表单与设置实屏", InspectMoreFormsReferenceAsync, ShellProbeSections.MoreForms, timeoutSeconds: 240);
        AddCheck("InspectSelectionSurfaces", "设置下拉选择实屏", InspectSelectionSurfacesAsync, ShellProbeSections.SelectionSurfaces, timeoutSeconds: 240);
        AddCheck("InspectSelectionHosts", "设置双宿主实屏", InspectSelectionHostsAsync, ShellProbeSections.SelectionHosts, timeoutSeconds: 240);
        AddCheck("InspectSelectionInput", "设置下拉键鼠选择", async () =>
        {
            inspectKeyboardStarted.TrySetResult();
            await InspectSelectionInputAsync();
        }, ShellProbeSections.SelectionSurfaces, timeoutSeconds: 900);
        AddCheck("InspectSelectionKeyboard", "设置下拉纯键盘", async () =>
        {
            inspectKeyboardStarted.TrySetResult();
            await InspectSelectionInputAsync(keyboardOnly: true);
        }, ShellProbeSections.SelectionSurfaces, timeoutSeconds: 900);
        AddCheck("InspectMoreFormsInput", "更多表单键鼠取消", async () =>
        {
            inspectKeyboardStarted.TrySetResult();
            await InspectMoreFormsInputAsync();
        }, ShellProbeSections.MoreForms, timeoutSeconds: 900);
        AddCheck("InspectFilterInput", "筛选键鼠往返", () => FilterJourneyAsync(manual: true), timeoutSeconds: 420);
        AddCheck("InspectLibraryCache", "媒体库缓存往返", PerformanceLibraryCacheAsync);
        AddCheck("InspectLibraryCollections", "合集移除与权限", LibraryCollectionsAsync);
        AddCheck("InspectJellyfinUpload", "Jellyfin字幕上传", JellyfinUploadAsync);
        AddCheck("InspectJellyfinUploadRecovery", "字幕未知上传恢复", JellyfinUploadRecoveryAsync);
        AddCheck("InspectLibraryBatch", "多选取消与逐项结果", LibraryBatchAsync);
        AddCheck("InspectLibraryBatchKeyboard", "多选原生命令栏键盘", BatchCommandBarKeyboardAsync, timeoutSeconds: 420);
        AddCheck("InspectPickerDropDown", "下拉有效期与展开限宽", PickerDropDownAsync);
        AddCheck("InspectMusicPaging", "音乐墙分页与重试", () => MusicPagingAsync(), ShellProbeSections.Music);
        AddCheck("InspectMusicVolume", "音乐底栏音量用户流程", MusicVolumeAsync, ShellProbeSections.Music, timeoutSeconds: 90);
        AddCheck("InspectMusicPageVolume", "音乐播放页音量用户流程", MusicPageVolumeAsync, ShellProbeSections.Music, timeoutSeconds: 105);
        AddCheck("InspectMusicModes", "音乐随机与自然换曲流程", MusicModesAsync, ShellProbeSections.Music, timeoutSeconds: 60);
        AddCheck("InspectMusicPagingFailure", "音乐分页定位失败反例", () => MusicPagingAsync(failEntryLocator: true), ShellProbeSections.Music);
        AddCheck("InspectPreviewKeyboard", "预览首个 Tab 与 Shift+Tab", PreviewKeyboardAsync, ShellProbeSections.PreviewLayout);
        AddCheck("InspectBrowseShortcuts", "浏览搜索与设置快捷键", BrowseShortcutsAsync, ShellProbeSections.Shortcuts, timeoutSeconds: 90);
        AddCheck("InspectKeyboardJourney", "登录到设置的真实键盘流程", () => KeyboardJourneyAsync(), ShellProbeSections.Shell, timeoutSeconds: 900);
        AddCheck("InspectKeyboardJourneyManual", "手动完成键盘验收（屏内提示）", async () =>
        {
            inspectKeyboardStarted.TrySetResult();
            await KeyboardJourneyAsync(manual: true);
        }, ShellProbeSections.Shell, timeoutSeconds: 900);
        AddCheck("InspectKeyboardJourneyManualFromSearch", "从搜索继续手动键盘验收", async () =>
        {
            inspectKeyboardStarted.TrySetResult();
            await KeyboardJourneyAsync(manual: true, resumeFromSearch: true);
        }, ShellProbeSections.Shell, timeoutSeconds: 900);
        AddCheck("InspectKeyboardJourneyManualFromResult", "从结果继续手动键盘验收", async () =>
        {
            inspectKeyboardStarted.TrySetResult();
            await KeyboardJourneyAsync(manual: true, resumeFromResult: true);
        }, ShellProbeSections.Shell, timeoutSeconds: 900);
        AddCheck("InspectKeyboardJourneyFailure", "键盘流程名称失败反例", () => KeyboardJourneyAsync(failFocusName: true), ShellProbeSections.Shell);
        AddCheck("InspectInfoTable", "匿名10行媒体信息定位", () => InfoTableAsync(), ShellProbeSections.Library);
        AddCheck("InspectInfoTableFailure", "媒体信息定位失败反例", () => InfoTableAsync(wrongOffset: true), ShellProbeSections.Library);
        AddCheck("InspectSignInKeyboardSurface", "登录输入可达与恢复", SignInAppearanceAsync, ShellProbeSections.Shell);
        AddCheck("InspectInputFocusSurface", "全站原生输入焦点", InputFocusControlsAsync, ShellProbeSections.Search);
        AddCheck("InspectCardFocusSurface", "卡片与设置名称", CardFocusAndSettingNamesAsync, ShellProbeSections.Settings);
        AddCheck("InspectHomeReturnSurface", "主页键盘返回与动画", HomeNavigationReturnAsync, ShellProbeSections.Shell);
        AddCheck("InspectHomeLibraryCoverReturn", "叠轮播媒体库封面返回", HomeLibraryCoverReturnAsync, ShellProbeSections.Shell, timeoutSeconds: 45);
        AddCheck("InspectMusicArtwork", "音乐图片读取与列表量测", MusicArtworkAsync, ShellProbeSections.Music, timeoutSeconds: 120);
        AddCheck("InspectLibraryDiscoverySearch", "搜索人物合集和列表", LibraryDiscoverySearchAsync);
        AddCheck("InspectLibraryDiscoveryPeople", "Plex人物与题材", LibraryDiscoveryPeopleAsync);
        AddCheck("InspectLibraryDiscoveryFilters", "Plex筛选排序和字母", LibraryDiscoveryFiltersAsync);
        AddCheck("InspectLibraryDetailKeyboard", "片库详情首个 Tab 与 Shift+Tab", async () =>
        {
            inspectKeyboardStarted.TrySetResult();
            await LibraryDetailKeyboardAsync();
        }, ShellProbeSections.LibraryReturn, timeoutSeconds: 900);
        AddCheck("InspectDeepReturn", "媒体库深返回锚点", PerformanceDeepLibraryReturnAsync);
        AddCheck("InspectDetailScrollPerformance", "详情竖滚帧节奏", PerformanceDetailScrollAsync, ShellProbeSections.Performance, timeoutSeconds: 60);
        AddCheck("InspectLongSeries", "长剧季跳与首尾焦点", PerformanceLongSeriesAsync, ShellProbeSections.Performance, timeoutSeconds: 90);
        AddCheck("InspectBrowsePresentation", "首帧和晚图淡入", PerformanceBrowsePresentationAsync);
        AddCheck("InspectSidebarLibraryNavigation", "侧栏切库即时淡入", PerformanceSidebarLibraryNavigationAsync, ShellProbeSections.Performance, timeoutSeconds: 30);
        Add("InspectDetailCustomization", "详情自定义", async () =>
        {
            if (frame.Content is IShellContent previous) previous.Release();
            layout.Visibility = Visibility.Collapsed;
            try
            {
                await CaseAsync("详情自定义设置：卡片排序、隐藏、拖拽提交与重入", DetailCustomizationSettingsAsync, 90,
                    section: ShellProbeSections.Settings);
                foreach (var type in DetailCustomizationProbeCases.Types)
                    await CaseAsync($"详情自定义页面（{type}）：实际顺序、隐藏恢复与遮罩强度",
                        () => DetailCustomizationPagesAsync(type), 120, section: ShellProbeSections.Library);
            }
            finally { layout.Visibility = Visibility.Visible; }
        });
        AddCheck("InspectActionMaterials", "详情按钮材质", async () =>
        {
            if (frame.Content is IShellContent previous) previous.Release();
            await AcrylicControlsAsync();
        });
        AddCheck("InspectEpisodeSeasons", "集页分季与特别篇", async () =>
        {
            if (frame.Content is IShellContent previous) previous.Release();
            await DetailSeriesInfoAsync();
        });
        Add("InspectSubscriptionMaterial", "订阅卡片材质", async () =>
        {
            if (frame.Content is IShellContent previous) previous.Release();
            layout.Visibility = Visibility.Collapsed;
            try
            {
                await CaseAsync("订阅详情卡片材质", MoviePilotSubscriptionDetailAsync, 60, section: ShellProbeSections.MoviePilot);
                await CaseAsync("订阅详情商店版式", MoviePilotSubscriptionShowcaseAsync, 60, section: ShellProbeSections.MoviePilot);
            }
            finally { layout.Visibility = Visibility.Visible; }
        });
        AddCheck("InspectSubscriptionCoversCheck", "订阅封面信息检查", MoviePilotSubscriptionsAsync);
        Add("InspectSubscriptionCovers", "订阅封面悬停", async () =>
        {
            if (frame.Content is IShellContent previous) previous.Release();
            subscriptionCovers?.Release();
            subscriptionCovers = new SubscriptionRows();
            frame.Content = new ScrollViewer { Content = subscriptionCovers, Padding = new Thickness(24) };
            subscriptionCovers.Attach(subscriptionCoversService, null);
            await UntilAsync(() => subscriptionCovers.ViewModel.IsReady);
            await LayoutAsync(subscriptionCovers);
            await UntilAsync(() => subscriptionCovers.ViewModel.Movies[0].SubscriberAvatar is not null);
        });
        AddCheck("InspectMoviePilotMenus", "MP 菜单未附加播放器与能力恢复", MoviePilotMenusAsync, ShellProbeSections.MoviePilot);
        AddCheck("InspectMoviePilotSearchJump", "MP 详情选站与资源字幕跳页搜索", MoviePilotSearchJumpAsync, ShellProbeSections.MoviePilot);
        AddCheck("InspectMoviePilotMediaSearch", "MP 剧集组与集搜索身份", MoviePilotMediaBrowsingAsync, ShellProbeSections.MoviePilot);
        AddCheck("InspectMoviePilotManagement", "MP 媒体管理菜单与权限恢复", MoviePilotMediaManagementAsync, ShellProbeSections.MoviePilot, 120);
        AddCheck("InspectMoviePilotSeasons", "MP 季订阅关窗与提交", MoviePilotSeasonSelectionAsync, ShellProbeSections.MoviePilot);
        AddCheck("InspectMoviePilotSeriesResources", "MP 剧资源菜单检查", MoviePilotSeriesReorganizeAsync);
        AddCheck("InspectDetailMenu", "详情菜单材质", MaterialLifecycleAsync, ShellProbeSections.Materials);
        AddCheck("InspectSystemAppearance", "系统外观切换检查", SettingsSystemAppearanceAsync, ShellProbeSections.Materials, 540);
        Add("InspectSettingsMotion", "设置动画", async () =>
        {
            if (frame.Content is IShellContent previous) previous.Release();
            fixture.Settings.Playback.AudioFormatRules =
                [new("Atmos", TitlePreference.Prefer), new("FLAC", TitlePreference.Prefer), new("DTS-HD", TitlePreference.Neutral)];
            fixture.Settings.Playback.SubtitleTitleRules =
                [new("双语", TitlePreference.Prefer), new("SDH", TitlePreference.Exclude)];
            fixture.Settings.Playback.VideoFileRules =
                [new("REMUX", TitlePreference.Prefer), new("HDR", TitlePreference.Prefer)];
            fixture.Settings.Mpv.ScreenshotFormat = "webp";
            fixture.Settings.Mpv.ScreenshotWebpLossless = false;
            fixture.Settings.Mpv.Pipeline = VideoPipelineKind.Standalone;
            var paths = CreateProbePaths("inspect-settings-motion");
            var page = CreateMotionSettingsPage(fixture, settingsMoviePilot, paths);
            frame.Content = page;
            BeginSettingsFixtureVisit(page);
            HomeMotion.ApplyPreference(true);
            await page.ViewModel.ReloadAsync();
            await LayoutSettingsAsync(page, "播放行为");
        });
        Add("InspectNotifications", "通知", () =>
        {
            frame.Navigate(typeof(NotificationsPage), new NotificationsRequest(fixture.Services));
            return Task.CompletedTask;
        });
        Add("InspectCover", "封面管理", async () =>
        {
            var dialog = new CoverDialog(item,
                (_, _, _, _) => Task.FromResult(new RemoteImageResult { Images = [new RemoteImageInfo { Url = "https://fixture.invalid/art", ProviderName = "离线候选", Width = 320, Height = 200 }] }),
                (_, _, _, _, _) => Task.FromResult<byte[]?>(image),
                (_, type, _) =>
                {
                    if (type == EmbyImageStore.Backdrop) item.BackdropImageTags.Add("new-backdrop-" + item.BackdropImageTags.Count);
                    else item.ImageTags[type] = "changed";
                    return Task.CompletedTask;
                },
                (_, type, index) =>
                {
                    if (type == "Backdrop" && index is { } at) item.BackdropImageTags.RemoveAt(at);
                    else item.ImageTags.Remove(type);
                    return Task.CompletedTask;
                },
                (_, _, _) => throw new InvalidOperationException("检查面板不向服务器上传本机文件"),
                _ => Task.FromResult<EmbyItem?>(item), (_, _) => Task.FromResult<byte[]?>(image))
            { XamlRoot = _root.XamlRoot };
            await dialog.ShowAsync();
        });
        Add("InspectOutsideDismiss", "点外关闭（小表）", async () =>
        {
            // 留给手点的一张表：不自己关，点外面应该关掉、点里面不关。遮罩在独立 Popup 里，
            // 这一下是检查台上专门用真鼠标验证的入口（见 DialogDismiss 的注释）。
            var body = new StackPanel { Spacing = 12 };
            body.Children.Add(new TextBlock { Text = "点击内部和下拉选项不关；点击外部只取消。", TextWrapping = TextWrapping.Wrap });
            var inside = new Button { Content = "内部点击" };
            AutomationProperties.SetAutomationId(inside, "InspectDialogInside");
            body.Children.Add(inside);
            var picker = new ComboBox { ItemsSource = new[] { "第一项", "第二项" }, SelectedIndex = 0 };
            AutomationProperties.SetAutomationId(picker, "InspectDialogPicker");
            body.Children.Add(picker);
            var menuButton = new Button { Content = "内部菜单" };
            AutomationProperties.SetAutomationId(menuButton, "InspectDialogMenu");
            var menu = new MenuFlyout();
            var menuItem = new MenuFlyoutItem { Text = "离线菜单项" };
            AutomationProperties.SetAutomationId(menuItem, "InspectDialogMenuItem");
            menu.Items.Add(menuItem);
            menuButton.Flyout = menu;
            body.Children.Add(menuButton);
            var dialog = new ContentDialog
            {
                XamlRoot = _root.XamlRoot,
                Title = "点外面关闭（离线小表）",
                Content = body,
                CloseButtonText = "关闭"
            };
            await dialog.ShowAsync();
        });
        Add("InspectFnNasEdit", "飞牛编辑元数据", async () =>
        {
            var detail = JsonNode.Parse("""
                {"title":"离线示例","overview":"一段离线简介，用来看编辑表的长相。","rating":8.4,
                 "release_date":"2024-05-01","genres":[2,7],"posters":["p"]}
                """)!.AsObject();
            var dialog = new FnNasMetadataDialog(detail, _ => throw new InvalidOperationException("离线查看不保存元数据")) { XamlRoot = _root.XamlRoot };
            dialog.Opened += async (_, _) =>
            {
                await SaveSettledFrameAsync(dialog, "inspect-fn-nas-edit.png");
                dialog.Hide();
            };
            await dialog.ShowAsync();
        });
        Add("InspectFnNasMatch", "飞牛手动匹配", async () =>
        {
            var dialog = new FnNasMatchDialog("离线示例", (_, _) => Task.FromResult<IReadOnlyList<FnNasScrapResult>>(
            [
                new("离线候选一", "tmdb", "1", "Movie", "2024-01-01"),
                new("离线候选二", "tmdb", "2", "TV", "2023-01-01")
            ]))
            { XamlRoot = _root.XamlRoot };
            dialog.Opened += async (_, _) =>
            {
                await SaveSettledFrameAsync(dialog, "inspect-fn-nas-match.png");
                dialog.Hide();
            };
            await dialog.ShowAsync();
        });
        Add("InspectFnNasVersions", "飞牛管理版本", async () =>
        {
            var dialog = new FnNasVersionsDialog("离线示例",
            [
                new("file1", "/media/离线示例.1080p.mkv", 2_147_483_648, "1080p"),
                new("file2", "/media/离线示例.2160p.mkv", 8_589_934_592, "4K")
            ])
            { XamlRoot = _root.XamlRoot };
            dialog.Opened += async (_, _) =>
            {
                await SaveSettledFrameAsync(dialog, "inspect-fn-nas-versions.png");
                dialog.Hide();
            };
            await dialog.ShowAsync();
        });
        Add("InspectNarrow", "窄窗口", () => { ResizeInspect(1000, 880); return Task.CompletedTask; }, keepJourney: true);
        Add("InspectWide", "宽窗口", () => { ResizeInspect(1420, 900); return Task.CompletedTask; }, keepJourney: true);
        Add("InspectMoviePilotJourney", "MP 订阅操作", async () => moviePilotJourney = await InspectMoviePilotJourneyAsync(frame));
        Add("InspectMoviePilotDetail", "MP 订阅详情", async () =>
        {
            // 窄窗下按钮可能挤掉正文的全部高度，必须在等待 Shell 布局之前腾出空间。
            var hidden = controls.Children.OfType<Button>().Where(button => button.Visibility == Visibility.Visible
                && AutomationProperties.GetAutomationId(button) != "InspectDone").ToArray();
            foreach (var button in hidden) button.Visibility = Visibility.Collapsed;
            try
            {
                moviePilotJourney = await InspectMoviePilotJourneyAsync(frame, openDetail: true);
            }
            catch (Exception error)
            {
                foreach (var button in hidden) button.Visibility = Visibility.Visible;
                Diagnostics.Log.Error("probe", "MP 订阅详情检查台启动失败：" + error);
            }
        });
        Add("InspectMoviePilotSnapshot", "记录 MP 状态", () => { moviePilotJourney?.Capture(); return Task.CompletedTask; }, keepJourney: true);
        Add("InspectMoviePilotMediaManagement", "MP 媒体管理", InspectMediaManagementAsync);
        AddCheck("InspectHomeFold", "首页季集文字裁切上移", HomeFoldThresholdAsync);
        AddCheck("InspectDiscoverySearch", "搜索人物与合集当前页面导航", LibraryDiscoverySearchAsync, ShellProbeSections.Search);
        AddCheck("InspectHomePolish", "首页原版布局验证", HomeBannerLibrariesAsync);
        AddCheck("InspectHomeMoviePilotLibrary", "首页 MP 订阅库验证", HomeMoviePilotLibraryAsync);
        AddCheck("InspectMoviePilotSidebar", "MP 分类订阅导航验证", MoviePilotSidebarAsync);
        AddCheck("InspectHomeClock", "轮播静止与读秒验证", HomeBannerClockAsync);
        AddCheck("InspectHomeBannerLifetime", "轮播卸载停表、重挂翻页与回收", HomeBannerLifetimeAsync, ShellProbeSections.Lifetime, 60);
        AddCheck("InspectHomeGlow", "轮播鼠标柔光验证", HomeBannerGlowAsync);
        AddCheck("InspectHomeStoreCarousel", "商店版式轮播四档验证", () => HomeStoreCarouselAsync());
        AddCheck("InspectHomeStoreCarouselFailure", "商店版式轮播翻页键失败反例", () => HomeStoreCarouselAsync(misplaceArrows: true));
        AddCheck("InspectHomeRefresh", "主页订阅停留与手动刷新", HomeOrderAsync);
        AddCheck("InspectHeaderPolish", "继续观看页头验证", LibraryHeaderPolishAsync);
        AddCheck("InspectHoverPreview", "悬停预览布局与关闭重开", HoverPreviewAsync);
        AddCheck("InspectHomeLibraryHover", "媒体库覆盖封面一致与订阅入口悬停展开", HomeLibraryHoverAsync);
        AddCheck("InspectHomeLibraryCoverSettings", "主页动态封面真实设置控件选择", SettingsHomeLibraryCoverAsync,
            ShellProbeSections.Settings);
        AddCheck("InspectBrowsePolish", "分类与工具栏验证", LibraryBrowseAsync);
        AddCheck("InspectLibraryAlphaJump", "Emby 首字跳转验证", LibraryAlphaJumpAsync, ShellProbeSections.Library);
        AddCheck("InspectHomeCardPolish", "首页按钮与主题验证", HomeHeaderAsync);
        AddCheck("InspectHomeHeaderChrome", "主页顶部滚动与系统三键", HomeHeaderChromeAsync, ShellProbeSections.Shell);
        AddCheck("InspectJellyfinPolish", "Jellyfin列表验证", JellyfinLibraryAsync);
        AddCheck("InspectJellyfinCardMenu", "Jellyfin 卡片菜单、媒体信息与多选", JellyfinCardMenuAsync, ShellProbeSections.JellyfinCardMenu);
        AddCheck("InspectFnNasPolish", "飞牛列表验证", FnNasLibrarySpacingAsync);
        AddCheck("InspectFnNasContinueRemoval", "飞牛续播移除验证", FnNasContinueRemovalAsync);
        AddCheck("InspectFnNasRemoval", "飞牛移出恢复验证", FnNasRemovalAsync);
        AddCheck("InspectFnNasDetail", "飞牛详情人员与类似验证", FnNasDetailAsync);
        AddCheck("InspectSearchPolish", "搜索布局回归", SearchHeaderLayoutAsync);
        AddCheck("InspectDetailMica", "商店详情背景与底材验证", DetailMicaAsync);
        AddCheck("InspectStoreDetailBackdrop", "商店渐隐与首卡首字验证", StoreDetailBackdropAsync, ShellProbeSections.DetailCards);
        AddCheck("InspectStoreShade", "商店左侧淡墨深浅实屏", StoreShadeAsync, ShellProbeSections.DetailCards);
        AddCheck("InspectStoreDetailCards", "商店媒体订阅卡片与恢复", StoreDetailCardsAsync, ShellProbeSections.DetailCards);
        AddCheck("InspectMoviePilotMica", "MP 商店背景与底材验证", MoviePilotSubscriptionShowcaseAsync);
        AddCheck("InspectDetailResponsive", "详情布局回归", DetailResponsiveAsync);
        AddCheck("InspectPreviewHeadingMotion", "悬停片名与徽标实际导航交接", PreviewHeadingMotionAsync, ShellProbeSections.Motion);
        AddCheck("InspectDetailResize", "详情连续缩放回归", DetailResizeAsync);
        AddCheck("InspectDetailCoverGap", "详情封面等距", DetailCoverGapAsync);
        AddCheck("InspectStoreTrailer", "商店预告实帧与独立控制", StoreTrailerAsync);
        AddCheck("InspectLocalStoreTrailer", "商店本地预告实帧与独立控制", () => CheckStoreTrailerAsync(includeWeb: false), timeoutSeconds: 60);
        AddCheck("InspectDetailTrailers", "详情预告片验证", DetailTrailersAsync);
        AddCheck("InspectDetailStickyHeader", "详情滚动悬浮卡片", DetailStickyHeaderAsync);
        AddCheck("InspectPlayerQueue", "播放画面队列选择", PlayerQueueAsync);
        AddCheck("InspectDanmakuHeat", "弹幕热力加载、实屏与悬停", DanmakuHeatAsync, ShellProbeSections.Playback, timeoutSeconds: 60);
        AddCheck("InspectWindowHostResearch", "P7窗口宿主研究", () => WindowHostResearchAsync(), ShellProbeSections.Shell);
        AddCheck("InspectWindowHostFailure", "P7窗口失败清理", () => WindowHostResearchAsync(injectFailure: true), ShellProbeSections.Shell);
        AddCheck("InspectCardDetailConnected", "P6海报详情关联动画", CardDetailConnectedAnimationAsync, ShellProbeSections.Shell, timeoutSeconds: 120);
        AddCheck("InspectPersonTransition", "人物关联动画交付验证", PersonTransitionAsync, ShellProbeSections.Motion, timeoutSeconds: 60);
        AddCheck("InspectMotionPageTransitions", "页面过渡候选交付验证", MotionPageTransitionsAsync, ShellProbeSections.Motion, timeoutSeconds: 90);
        AddCheck("InspectDeliveryMotion", "本批五项动效验证", async () =>
        {
            await CardDetailConnectedAnimationAsync();
            await PersonTransitionAsync();
            await DetailStickyHeaderAsync();
            await FoundationHomeDirectoryReturnAsync();
            await MotionPageTransitionsAsync();
        }, ShellProbeSections.Motion, timeoutSeconds: 450);
        AddCheck("InspectDeliveryMotionSettings", "本批设置、音乐与筛选动效验证", async () =>
        {
            await SettingsEntranceAsync();
            foreach (var width in new[] { 1100, 760 })
            {
                await SettingsPriorityFiltersAsync(width);
                await SettingsConditionalRowsAsync(width);
                await SettingsDanmakuAsync(width);
            }
            await MusicAsync();
            await FilterValuesAsync();
        }, ShellProbeSections.Settings, timeoutSeconds: 420);
        Add("InspectDone", "结束检查", () => { finished.TrySetResult(); return Task.CompletedTask; });
        frame.Navigate(typeof(LibraryPage), LibraryRequest.Search(fixture.Services, "离线示例"));
        await LayoutAsync(layout);
        File.WriteAllText(Path.Combine(_options.Paths.LogDirectory, "shell-probe-ready.txt"), Environment.ProcessId.ToString());
        // 到时若仍有一项检查在飞，先等它收尾再释放宿主，避免检查触及已销毁的XAML。
        var inspectWait = await Task.WhenAny(finished.Task, Task.Delay(TimeSpan.FromMinutes(8)), inspectKeyboardStarted.Task);
        if (ReferenceEquals(inspectWait, inspectKeyboardStarted.Task))
            await Task.WhenAny(finished.Task, Task.Delay(TimeSpan.FromMinutes(20)));
        while (busy) await Task.Delay(100);
        moviePilotJourney?.Dispose();
        subscriptionCovers?.Release();
        if (frame.Content is IShellContent page) page.Release();
        _root.Children.Remove(layout);
        animationPreference.Restore();

        void AddCheck(string id, string label, Func<Task> check, string section = ShellProbeSections.Library, int timeoutSeconds = 180) => Add(id, label, async () =>
        {
            layout.Visibility = Visibility.Collapsed;
            Task? running = null;
            try
            {
                await CaseAsync(label, () => running = check(), timeoutSeconds, section: section);
            }
            finally
            {
                // WaitAsync的超时只结束等待；实际检查和finally仍拥有窗口，不能交给下一项。
                if (running is not null)
                {
                    try { await running; }
                    catch { /* CaseAsync已经记录失败；这里仅等待真实收尾。 */ }
                }
                layout.Visibility = Visibility.Visible;
            }
        });
    }

    private void ResizeInspect(int width, int height)
    {
        if (_window is null) return;
        if (DualScreenProbe.IsPaired)
        {
            ResizeProbeWindow(width, height);
            return;
        }
        var app = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_window.Handle));
        app.Resize(new Windows.Graphics.SizeInt32(width, height));
    }

    /// <summary>
    /// 探针用的假图，默认 320×200 的横图（背景图、横幅那一类）。尺寸可选，好让某一条用例要一张竖的 ——
    /// 详情页那一格封面是 260:375，拿横图去装它，画出来是一条矮带子，截图里看着不像一张海报。
    /// </summary>
    private static async Task<byte[]> FixtureImageAsync(int width = 320, int height = 200)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                var ridge = y > height / 2 + (int)(Math.Sin(x / 40.0) * 30);
                // 夹一下上限：默认那一档（320×200）本来就到不了 255，改了尺寸的（竖图 400×600）会到，而
                // (byte) 溢出是绕回去 —— 一张渐变上突然出现一道暗带，看着像图坏了。
                pixels[offset] = (byte)Math.Min(255, ridge ? 65 : 100 + y / 3);
                pixels[offset + 1] = (byte)Math.Min(255, ridge ? 90 : 125 + y / 3);
                pixels[offset + 2] = (byte)Math.Min(255, ridge ? 45 : 45 + x / 3);
                pixels[offset + 3] = 255;
            }
        }
        return await EncodeFixturePngAsync(pixels, width, height);
    }

    private static async Task<byte[]> EncodeFixturePngAsync(byte[] pixels, int width, int height)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        using var reader = new DataReader(stream);
        await reader.LoadAsync((uint)stream.Size);
        var bytes = new byte[stream.Size];
        reader.ReadBytes(bytes);
        return bytes;
    }
}
