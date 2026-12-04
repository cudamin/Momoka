using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Platform;
using Momoka.Shell.Services;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Updates;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task LocalMediaAsync()
    {
        using var server = new LocalMediaProbeServer();
        using var fixture = CreateFixture(server);
        await fixture.SelectAsync();
        var directory = Path.Combine(_options.Paths.Root, "local-media-fixture");
        var source = Path.Combine(directory, "source");
        Directory.CreateDirectory(source);
        var video = Path.Combine(source, "Example.2026.mkv");
        const string original = "anonymous probe video bytes";
        await File.WriteAllTextAsync(video, original);
        await ConnectMoviePilotAsync(fixture);
        using var coordinator = new LocalLibraryCoordinator(fixture.SettingsService, PassthroughSecretProtector.Instance,
            fixture.Services.GetRequiredService<MoviePilotService>(), new AppPaths(directory),
            new UiDispatcher(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()!));
        // SettingsOpeningAsync 的同一隔离依赖：空字体目录、假设备与拒绝播放/联网的服务。
        var fonts = new FontLibrary();
        Field(fonts, "_scan", Task.FromResult(FontCatalogue.Empty));
        var paths = new AppPaths(directory);
        var playback = new PlaybackService(fixture.Session, fixture.Settings,
            () => throw new InvalidOperationException("本机整理页面检查禁止播放"),
            new PlaybackPlanner(fixture.Settings, new ShaderGroupResolver(fixture.Settings.Shaders),
                paths.ShaderCacheDirectory, paths.ScreenshotDirectory), allowPlayback: false);
        using var settingsServices = new ServiceCollection()
            .AddSingleton(new ShaderStaging(fixture.Settings)).AddSingleton(fonts)
            .AddSingleton(new AudioDeviceCatalogue(() => null)).AddSingleton(playback)
            .AddSingleton(new MoviePilotCredentials(PassthroughSecretProtector.Instance))
            .AddSingleton(new UpdateClient(new RejectNetwork())).BuildServiceProvider();
        var services = new LocalMediaSettingsProbeServices(settingsServices, new LocalLibrariesProbeServices(fixture.Services, coordinator));
        var frame = new Frame { Margin = new Thickness(24, 42, 24, 18) };
        _root.Children.Add(frame);
        var topMost = _window!.TopMost;
        // 保持本次短检查窗口置顶，避免每张截图之间恢复z序后切换弹窗抢走下张截图。
        _window.TopMost = true;
        try
        {
            // 直接导航到本机整理页面核对内部布局，设置左栏的分类接线另由设置契约覆盖。
            frame.Navigate(typeof(LocalMediaPage), new LocalMediaRequest(services));
            await UntilAsync(() => frame.Content is LocalMediaPage);
            var page = (LocalMediaPage)frame.Content;
            await LayoutAsync(page);
            var vm = page.ViewModel;
            var saved = await CreateLocalMediaLibraryAsync(page, coordinator, "示例媒体库", source, LocalMediaLibraryType.Movies);
            var list = Get<ItemsRepeater>(page, "LocalMediaLibraryList");
            var provider = Get<ComboBox>(page, "LocalMediaProvider");
            Require(provider.SelectedIndex == 0, "新配置未默认选中 Momoka");
            provider.SelectedIndex = 1;
            await UntilAsync(() => vm.IsMoviePilot);
            var modal = await OpenLocalMediaManageAsync(page);
            var scan = LocalManageControl<Button>(modal, "LocalMediaScan");
            var apply = LocalManageControl<Button>(modal, "LocalMediaApply");
            await UntilAsync(() => vm.IsMoviePilot && scan.Visibility == Visibility.Visible && scan.IsEnabled);
            await InvokeLocalMediaButtonAsync(scan);
            await UntilAsync(() => !vm.Busy && apply.Visibility == Visibility.Visible);
            Require(vm.Rows.Count == 1 && vm.Rows[0].Ready && vm.Rows[0].Selected, "匿名电影没有生成原地入库计划");
            Require(File.Exists(video) && await File.ReadAllTextAsync(video) == original, "扫描改动了源文件");
            var metadataRoot = paths.LocalMediaMetadataDirectory;
            Require(!Directory.Exists(Path.Combine(directory, "target")), "不应再创建目标链接目录");
            var layoutReadings = new List<object>();
            var scroll = Get<ScrollViewer>(page, "LocalMediaScroll");
            scroll.ChangeView(null, 0, null, true);
            await UntilAsync(() => scroll.VerticalOffset < 1);
            foreach (var (width, screenshotSize) in new[] { (1100, "1100"), (760, "760"), (600, "600"), (1100, "restored-1100") })
            {
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    if (_window.IsMaximized) _window.ToggleMaximize();
                    ResizeProbeClient(width, 860);
                    var deadline = Environment.TickCount64 + 2500;
                    while (Environment.TickCount64 < deadline)
                    {
                        _root.UpdateLayout();
                        if (Math.Abs(_root.ActualWidth - width) < 1) break;
                        await Task.Delay(16);
                    }
                    if (Math.Abs(_root.ActualWidth - width) < 1) break;
                }
                Require(Math.Abs(_root.ActualWidth - width) < 1, $"窗口实际宽度 {_root.ActualWidth} 未达到 {width}；客户区 {_window.ClientSize}，缩放 {_root.XamlRoot.RasterizationScale}");
                await LayoutAsync(page);
                Require(Get<TextBox>(page, "LocalMediaMetadataDirectory").ActualWidth > 120, "窄窗元数据目录输入被挤出");
                Require(list.ActualWidth > 200, "目录列表没有展开");
                Require(vm.ProviderIndex == 1 && vm.Libraries.Count == 1 && vm.Libraries[0].Directory == source,
                    "宽窄布局切换改变了识别方式或目录输入");
                layoutReadings.Add(new { WindowWidth = width, ContentWidth = list.ActualWidth, Restored = screenshotSize.StartsWith("restored", StringComparison.Ordinal) });
                await LayoutAsync(modal);
                var files = LocalManageControl<ListView>(modal, "LocalMediaFiles");
                Require(files.ActualHeight > 0 && files.ActualWidth > 200 && apply.ActualWidth > 0,
                    "窗口缩放后无法查看文件结果或确认入库");
                await SaveProbeScreenAsync($"local-media-preview-{screenshotSize}-screen.png", PopupContaining(modal));
            }
            await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "local-media-layout.json"), JsonSerializer.Serialize(layoutReadings, new JsonSerializerOptions { WriteIndented = true }));
            await ConfirmLocalMediaApplyAsync(modal, video, accept: false);
            await UntilAsync(() => !vm.Busy && apply.Visibility == Visibility.Visible);
            Require(File.Exists(video) && await File.ReadAllTextAsync(video) == original, "取消确认后改动了源文件");
            Require(!Directory.Exists(metadataRoot) || !Directory.EnumerateFiles(metadataRoot, "*.nfo", SearchOption.AllDirectories).Any(), "取消确认后仍写入元数据");
            Require(coordinator.EntriesFor(saved.Id).Count == 0, "取消确认后仍写入本机索引");
            await ConfirmLocalMediaApplyAsync(modal, video, accept: true);
            await UntilAsync(() => !vm.Busy && apply.Visibility == Visibility.Collapsed);
            Require(File.Exists(video) && await File.ReadAllTextAsync(video) == original, "入库改动了源文件");
            Require(Directory.Exists(metadataRoot) && Directory.EnumerateFiles(metadataRoot, "*.nfo", SearchOption.AllDirectories).Any(),
                "确认后没有把 NFO 写入元数据目录");
            Require(coordinator.EntriesFor(saved.Id).SingleOrDefault() is { IsInLibrary: true }, "确认后作品没有进入本机索引");
            await CloseLocalMediaManageAsync(modal);
            provider.SelectedIndex = 0;
            await LayoutAsync(page);
            Require(Get<StackPanel>(page, "LocalMediaTmdbCredentials").Visibility == Visibility.Visible
                && Get<TextBlock>(page, "LocalMediaMpNotice").Visibility == Visibility.Collapsed, "识别凭据和来源说明没有整组切换");
            await SaveProbeScreenAsync("local-media-momoka-screen.png");
            modal = await OpenLocalMediaManageAsync(page);
            scan = LocalManageControl<Button>(modal, "LocalMediaScan");
            Require(vm.IsMomoka && !scan.IsEnabled && scan.Visibility == Visibility.Collapsed, "无 TMDB 凭据仍开放识别或错误依赖 MP");
            await CloseLocalMediaManageAsync(modal);
            provider.SelectedIndex = 1;
            await UntilAsync(() => vm.IsMoviePilot);
            modal = await OpenLocalMediaManageAsync(page);
            scan = LocalManageControl<Button>(modal, "LocalMediaScan");
            apply = LocalManageControl<Button>(modal, "LocalMediaApply");
            await UntilAsync(() => vm.IsMoviePilot && scan.Visibility == Visibility.Visible && scan.IsEnabled);
            fixture.Settings.MoviePilot.Enabled = false;
            await UntilAsync(() => !vm.MpAvailable && scan.Visibility == Visibility.Collapsed);
            Require(!scan.IsEnabled && apply.Visibility == Visibility.Collapsed, "MP 断线仍能执行");
            await ConnectMoviePilotAsync(fixture);
            await UntilAsync(() => vm.MpAvailable && scan.Visibility == Visibility.Visible && scan.IsEnabled);
            await CloseLocalMediaManageAsync(modal);
            Require(server.Writes == 0, "本机整理发出了服务器写请求");
        }
        finally
        {
            (frame.Content as IShellContent)?.Release();
            _root.Children.Remove(frame);
            _window.TopMost = topMost;
            await playback.ShutdownAsync();
        }
    }

    private async Task LocalMediaBulkManageAsync()
    {
        const int healthyCount = 210;
        const string retryFile = "RetryFixture.2026.mkv";
        const string original = "anonymous bulk fixture bytes";
        using var server = new LocalMediaProbeServer(retryFile);
        using var fixture = CreateFixture(server);
        await ConnectMoviePilotAsync(fixture);
        var paths = new AppPaths(Path.Combine(_options.Paths.Root, "local-media-bulk"));
        var source = Path.Combine(paths.Root, "source");
        Directory.CreateDirectory(source);
        for (var index = 0; index < healthyCount; index++)
            await File.WriteAllTextAsync(Path.Combine(source, $"Example{index:000}.2026.mkv"), original);
        var retryPath = Path.Combine(source, retryFile);
        await File.WriteAllTextAsync(retryPath, original);
        using var coordinator = new LocalLibraryCoordinator(fixture.SettingsService, PassthroughSecretProtector.Instance,
            fixture.Services.GetRequiredService<MoviePilotService>(), paths,
            new UiDispatcher(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()!));
        var frame = new Frame { Margin = new Thickness(24, 42, 24, 18) };
        _root.Children.Add(frame);
        var topMost = _window!.TopMost;
        _window.TopMost = true;
        try
        {
            var services = new LocalLibrariesProbeServices(fixture.Services, coordinator);
            frame.Navigate(typeof(LocalMediaPage), new LocalMediaRequest(services));
            var page = (LocalMediaPage)frame.Content;
            await LayoutAsync(page);
            var saved = await CreateLocalMediaLibraryAsync(page, coordinator, "批量匿名电影", source, LocalMediaLibraryType.Movies);
            var vm = page.ViewModel;
            Get<ComboBox>(page, "LocalMediaProvider").SelectedIndex = 1;
            await UntilAsync(() => vm.IsMoviePilot && vm.CanScan);
            var modal = await OpenLocalMediaManageAsync(page);
            var files = LocalManageControl<ListView>(modal, "LocalMediaFiles");
            await InvokeLocalMediaButtonAsync(LocalManageControl<Button>(modal, "LocalMediaScan"));
            await UntilAsync(() => !vm.Busy && files.Items.Count == healthyCount + 1, attempts: 800);
            var failed = vm.Rows.Single(row => row.SourcePath == retryPath);
            Require(failed.CanRetry && vm.Rows.Count(row => row.Ready) == healthyCount && server.RetryRecognitions == 1,
                "批量夹具没有生成唯一的待处理文件");
            await LayoutAsync(files);
            var realized = Enumerable.Range(0, files.Items.Count).Count(index => files.ContainerFromIndex(index) is not null);
            Require(realized > 0 && realized < healthyCount / 2 && files.ContainerFromIndex(files.Items.Count - 1) is null,
                $"批量文件列表没有按视口虚拟化（{realized}/{files.Items.Count}）");
            files.ScrollIntoView(failed);
            var listScroll = Descendants(files).OfType<ScrollViewer>().First();
            await UntilAsync(() =>
            {
                if (files.ContainerFromItem(failed) is not ListViewItem { IsLoaded: true } item) return false;
                var y = item.TransformToVisual(listScroll).TransformPoint(default).Y;
                return listScroll.VerticalOffset > listScroll.ViewportHeight && y >= -1 && y < listScroll.ViewportHeight;
            });
            Require(Enumerable.Range(0, files.Items.Count).Count(index => files.ContainerFromIndex(index) is not null)
                < healthyCount / 2, "滚动到末尾后列表生成了过多项目容器");

            ToggleLocalMediaAttentionFilter(modal);
            await UntilAsync(() => files.Items.Count == 1 && ReferenceEquals(files.Items[0], failed));
            var retry = await LocalMediaRetryButtonAsync(files, failed);
            await SaveProbeScreenAsync("local-media-bulk-attention-screen.png", PopupContaining(modal));
            await InvokeLocalMediaButtonAsync(retry);
            await UntilAsync(() => !vm.Busy && failed.Ready && files.Items.Count == 0);
            Require(server.RetryRecognitions == 2 && vm.Rows.Count(row => row.Ready) == healthyCount + 1,
                "重试后没有恢复原文件预览或识别次数不对");
            ToggleLocalMediaAttentionFilter(modal);
            await UntilAsync(() => files.Items.Count == healthyCount + 1);
            await ConfirmLocalMediaApplyAsync(modal, video: null, accept: false, total: healthyCount + 1);
            await UntilAsync(() => !vm.Busy);
            Require(coordinator.EntriesFor(saved.Id).Count == 0 && await File.ReadAllTextAsync(retryPath) == original
                && (!Directory.Exists(paths.LocalMediaMetadataDirectory)
                    || !Directory.EnumerateFiles(paths.LocalMediaMetadataDirectory, "*.nfo", SearchOption.AllDirectories).Any()),
                "取消批量确认后仍写入索引、元数据或源文件");
            await CloseLocalMediaManageAsync(modal);
            modal = await OpenLocalMediaManageAsync(page);
            Require(LocalManageControl<ListView>(modal, "LocalMediaFiles").Items.Count == healthyCount + 1,
                "关闭再打开文件管理后丢失结果");
            await CloseLocalMediaManageAsync(modal);
            Require(server.Writes == 0, "批量探针发出了服务器写请求");
        }
        finally
        {
            (frame.Content as IShellContent)?.Release();
            _root.Children.Remove(frame);
            _window.TopMost = topMost;
        }
    }

    private static async Task<LocalMediaLibrarySettings> CreateLocalMediaLibraryAsync(LocalMediaPage page,
        LocalLibraryCoordinator coordinator, string name, string source, LocalMediaLibraryType contentType)
    {
        var vm = page.ViewModel;
        Require(vm.Libraries.Count == 0, "未保存的目录不应自动占一行");
        await InvokeLocalMediaButtonAsync(Get<Button>(page, "LocalMediaLibraryNew"));
        await UntilAsync(() => vm.Libraries.Count == 1);
        var library = vm.Libraries.Single();
        var list = Get<ItemsRepeater>(page, "LocalMediaLibraryList");
        await LayoutAsync(page);
        await UntilAsync(() => list.TryGetElement(0) is FrameworkElement { IsLoaded: true });
        var row = (FrameworkElement)list.TryGetElement(0)!;
        var nameInput = Descendants(row).OfType<TextBox>().Single(input => input.Name == "LibraryNameBox");
        var directoryInput = Descendants(row).OfType<TextBox>().Single(input => input.Name == "LibraryDirectoryBox");
        var typePicker = Descendants(row).OfType<ComboBox>().Single(picker => picker.Name == "LibraryContentType");
        var save = Descendants(row).OfType<Button>().Single(button => button.Name == "LibrarySave");
        nameInput.Text = name;
        directoryInput.Text = source;
        Require(typePicker.SelectedIndex == -1 && !save.IsEnabled, "未选择内容类型的媒体库仍可保存");
        typePicker.SelectedIndex = contentType switch
        {
            LocalMediaLibraryType.Movies => 0,
            LocalMediaLibraryType.Series => 1,
            LocalMediaLibraryType.Mixed => 2,
            _ => throw new ArgumentOutOfRangeException(nameof(contentType))
        };
        await UntilAsync(() => save.IsEnabled);
        await InvokeLocalMediaButtonAsync(save);
        await UntilAsync(() => library.Saved && !vm.Busy && coordinator.Libraries.Count == 1);
        var saved = coordinator.Libraries.Single();
        Require(saved.Name == name && saved.SourceDirectory == source && saved.ContentType == contentType,
            "实际填写的目录、名称或内容类型没有保存");
        return saved;
    }

    private static async Task InvokeLocalMediaButtonAsync(Button button)
    {
        button.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        await LayoutAsync(button);
        Require(button.Visibility == Visibility.Visible && button.IsEnabled, "本机整理按钮不可操作：" + button.Name);
        Invoke(button);
    }

    private static ContentDialog? FindLocalMediaManage(XamlRoot root) =>
        VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
            .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>()
            .SingleOrDefault(control => control is LocalMediaManageDialog);

    private static T LocalManageControl<T>(ContentDialog modal, string name) where T : FrameworkElement =>
        Descendants(modal).OfType<T>().Single(control => control.Name == name);

    private static async Task<ContentDialog> OpenLocalMediaManageAsync(LocalMediaPage page)
    {
        await InvokeLocalMediaButtonAsync(Get<Button>(page, "LocalMediaManage"));
        ContentDialog? modal = null;
        await UntilAsync(() => (modal = FindLocalMediaManage(page.XamlRoot)) is not null);
        await LayoutAsync(modal!);
        return modal!;
    }

    private static async Task CloseLocalMediaManageAsync(ContentDialog modal)
    {
        var root = modal.XamlRoot;
        await InvokeLocalMediaButtonAsync(LocalManageControl<Button>(modal, "CloseButton"));
        await UntilAsync(() => FindLocalMediaManage(root) is null
            && FocusManager.GetFocusedElement(root) is Button { Name: "LocalMediaManage" });
    }

    private static async Task ConfirmLocalMediaApplyAsync(ContentDialog modal, string? video, bool accept, int? total = null)
    {
        var root = modal.XamlRoot;
        await InvokeLocalMediaButtonAsync(LocalManageControl<Button>(modal, "LocalMediaApply"));
        var body = LocalManageControl<FrameworkElement>(modal, "ConfirmationBody");
        await UntilAsync(() => body.Visibility == Visibility.Visible);
        await LayoutAsync(body);
        var preview = LocalManageControl<TextBlock>(modal, "ConfirmationText");
        var cancel = LocalManageControl<Button>(modal, "ConfirmationCancel");
        Require(ReferenceEquals(FindLocalMediaManage(root), modal) && (video is null || preview.Text.Contains(video, StringComparison.Ordinal))
            && ReferenceEquals(FocusManager.GetFocusedElement(root), cancel),
            "同一弹窗中的确认步骤没有列出计划视频或未把焦点放在取消上");
        if (total is { } count)
            Require(preview.Text.Contains($"确认入库 {count} 个文件。", StringComparison.Ordinal)
                && preview.Text.Contains($"其余 {count - 5} 个选中文件", StringComparison.Ordinal)
                && preview.Text.Count(character => character == '→') == 5, "大批量确认没有保留总数并限制明细预览");
        var button = accept ? LocalManageControl<Button>(modal, "ConfirmationAccept") : cancel;
        await InvokeLocalMediaButtonAsync(button);
        await UntilAsync(() => body.Visibility == Visibility.Collapsed);
        Require(ReferenceEquals(FindLocalMediaManage(root), modal), "确认操作错误关闭了文件管理弹窗");
    }

    private static async Task<Button> LocalMediaRetryButtonAsync(ListView files, LocalMediaRow row)
    {
        files.ScrollIntoView(row);
        Button? retry = null;
        await UntilAsync(() =>
        {
            files.UpdateLayout();
            if (files.ContainerFromItem(row) is not ListViewItem item) return false;
            retry = Descendants(item).OfType<Button>()
                .SingleOrDefault(button => button.Name == "LocalMediaRetryRecognition" && ReferenceEquals(button.Tag, row));
            return retry is { IsLoaded: true, Visibility: Visibility.Visible, IsEnabled: true };
        });
        await LayoutAsync(retry!);
        return retry!;
    }

    private static void ToggleLocalMediaAttentionFilter(ContentDialog modal)
    {
        var filter = LocalManageControl<CheckBox>(modal, "LocalMediaAttentionOnly");
        Require(filter.Visibility == Visibility.Visible && filter.IsEnabled
            && new CheckBoxAutomationPeer(filter).GetPattern(PatternInterface.Toggle) is IToggleProvider,
            "待处理筛选缺少可操作的 UI Automation 切换模式");
        ((IToggleProvider)new CheckBoxAutomationPeer(filter).GetPattern(PatternInterface.Toggle)).Toggle();
    }

    private sealed class LocalMediaSettingsProbeServices(IServiceProvider settings, IServiceProvider fixture) : IServiceProvider
    {
        public object? GetService(Type type) => settings.GetService(type) ?? fixture.GetService(type);
    }

    private sealed class LocalMediaProbeServer(string? retryFile = null) : HttpMessageHandler
    {
        internal int Writes { get; private set; }
        internal int RetryRecognitions { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("login/access-token", StringComparison.Ordinal)) return Task.FromResult(Json(new { access_token = "fixture-token" }));
            if (request.Method != HttpMethod.Get) { Writes++; throw new InvalidOperationException("本机整理探针禁止服务器写入"); }
            if (retryFile is not null && path == "/api/v1/media/recognize"
                && Query(request, "title")?.EndsWith(retryFile, StringComparison.Ordinal) == true && ++RetryRecognitions == 1)
                return Task.FromResult(Json(new { meta_info = new { title = "待匹配示例电影" }, media_info = (object?)null }));
            var media = new { title = "示例电影", year = "2026", type = "电影", media_source = "themoviedb", media_id = "42", tmdb_id = 42 };
            return Task.FromResult(path switch
            {
                "/api/v1/dashboard/system" => Json(new { version = "v3.0.8" }),
                "/api/v1/media/recognize" => Json(new { meta_info = new { }, media_info = media }),
                "/api/v1/media/42" => Json(media),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            });
        }
    }
}
