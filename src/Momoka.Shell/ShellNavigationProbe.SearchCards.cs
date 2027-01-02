using CommunityToolkit.WinUI.Controls;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task ResourceCardContentAsync()
    {
        const string title = "夏天有人来信吗？";
        const string subtitle = "夏天有人来信吗？ / 海边来信 / Did Anyone Send A Letter This Summer? | 全8集 | 4K 杜比视界 | 类型：剧情 / 喜剧 | 导演：林夏 | 主演：海风 / 小满 / 青禾 / 清晨";
        const string description = "日剧：夏天有人来信吗？ 第一季 全8集 / 海边来信 / 简繁中字 | 剧情 / 喜剧 | 4K HDR";
        var server = new SearchProbeServer
        {
            ResourceResults = Enumerable.Range(0, 4).Select(index =>
            {
                var release = Math.Min(index, 2);
                var spec = release switch
                {
                    0 => "2160p NF WEB-DL H.265 DV DDP 5.1 4Audio-HHWEB",
                    1 => "2160p NF WEB-DL DDP 5.1 HDR10 H 265-CHDWEB",
                    _ => "1080p NF WEB-DL x264 DDP5.1-ADWeb"
                };
                return (object)new
                {
                    torrent_info = new
                    {
                        title = $"Did Anyone Send A Letter This Summer S01 2026 {spec}",
                        site_name = "站点" + "甲乙丙丁"[index],
                        description = index switch { 0 => null, 1 => description, _ => "站点原始描述" },
                        labels = release == 0 ? new[] { "中字", "4K", "DoVi" } : new[] { "官方", "中字", "完结" },
                        pubdate = "2026-10-20 12:00",
                        downloadvolumefactor = 0.5,
                        uploadvolumefactor = 1,
                        size = (long)((release switch { 0 => 55.59, 1 => 47.52, _ => 16.16 }) * 1073741824),
                        seeders = index == 0 ? 62 : 25 - index,
                        peers = index == 0 ? 1 : 0,
                        page_url = "https://site.invalid/details"
                    },
                    meta_info = new
                    {
                        name = title,
                        begin_season = 1,
                        season_episode = "S01",
                        web_source = "Netflix",
                        subtitle = index switch { 0 => subtitle, 1 => null, _ => "海边来信 / 全8集 | 剧情 / 喜剧 | 主演：海风 / 小满 / 青禾 / 清晨" },
                        video_encode = release < 2 ? "H265" : "x264",
                        resource_pix = release < 2 ? "2160p" : "1080p",
                        edition = release switch { 0 => "WEB-DL DV", 1 => "WEB-DL HDR10", _ => "WEB-DL" },
                        resource_type = "WEB-DL",
                        resource_team = release switch { 0 => "HHWEB", 1 => "CHDWEB", _ => "ADWeb" },
                        resource_effect = release switch { 0 => "DV", 1 => "HDR10", _ => null }
                    }
                };
            }).ToArray()
        };
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true;
        await ConnectMoviePilotAsync(fixture);
        await WithProbeFrameAsync(async frame =>
        {
            ThemeHost.Register(frame);
            frame.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
            var page = NavigateLibrary(frame, LibraryRequest.Search(fixture.Services));
            await LayoutAtClientSizeAsync(page, 1040, 880);
            Get<Segmented>(page, "SourceTabs").SelectedIndex = 2;
            await LayoutAsync(page);
            await page.SubmitSearchAsync(title);
            var browser = Get<MoviePilotResourceBrowser>(page.MoviePilotResources!, "Browser");
            var list = Get<ItemsView>(browser, "ResourceList");
            var rows = browser.ViewModel.Rows;
            Require(rows.Count == 3 && rows[2].MoreCount == 1, "匿名发布没有按原名和体积归组");
            Require(rows[1].Description == description && rows[2].Description.StartsWith("海边来信", StringComparison.Ordinal),
                "站点原始描述丢失，或错误覆盖了识别副标题");
            var log = new StringBuilder();
            var descriptions = new Dictionary<int, bool>();
            foreach (var width in new[] { 600, 360, 548, 800, 1040, 800, 1040 })
            {
                ResizeProbeClient(width, 880);
                var labels = await CheckCardAsync(width, rows[0]);
                Require(labels.Any(t => t.Text == title) && labels.Any(t => t.Text == rows[0].Title)
                    && labels.Any(t => t.Text == subtitle), $"{width} 未同时显示识别片名、原发布名和识别副标题");
                Require(labels.Any(t => t.Text == "WEB-DL DV") && !labels.Any(t => t.Text is "WEB-DL" or "DV"),
                    $"{width} 质量与类型或特效重复显示");
                var trimmed = labels.Single(t => t.Text == subtitle).IsTextTrimmed;
                if (descriptions.TryAdd(width, trimmed)) await SaveProbeScreenAsync($"search-release-{width}-screen.png");
                else Require(trimmed == descriptions[width], $"{width} 再次缩放后说明的省略状态改变");
            }
            var restore = ThemeHost.Capture();
            try
            {
                foreach (var theme in UiThemes.All)
                {
                    ThemeHost.Apply(theme);
                    await CaptureThemeAsync(theme.Id);
                }
                ThemeHost.Apply(new UiSettings { AppearanceMode = UiThemes.ModeLight, TransparencyEffects = ThemeHost.TransparencyEnabled });
                await CaptureThemeAsync("light");
                var grid = (UniformGridLayout)list.Layout;
                var normal = grid.MinItemHeight;
                var first = rows[0];
                foreach (var size in new[] { 20, 12, 14 })
                {
                    var profile = size == 20
                        ? new UiAppearanceProfile { FontSize = size, FontFamily = "Segoe UI", FontWeight = UiAppearanceProfile.SemiBold }
                        : new UiAppearanceProfile { FontSize = size };
                    ThemeHost.Apply(new UiSettings
                    {
                        AppearanceMode = UiThemes.ModeLight,
                        TransparencyEffects = ThemeHost.TransparencyEnabled,
                        Appearance = new() { Shared = profile }
                    });
                    Require(ReferenceEquals(rows[0], first), "调整字号不应重建搜索结果");
                    var text = await CheckCardAsync(1040, first);
                    var label = text.Single(t => t.Text == first.LabelsText);
                    var sample = InterfaceTypography.ForMeasurement(label.Style);
                    Require(Math.Abs(label.FontSize - profile.Scale(PanelToken<double>("EgCaptionFontSize"))) < 0.01 && (size != 20 || label.FontWeight.Weight >= 600)
                        && label.FontSize == sample.FontSize && label.FontWeight.Weight == sample.FontWeight.Weight
                        && label.FontFamily.Source == sample.FontFamily.Source, $"资源标签与离屏测量的排版不一致 {size}");
                    Require(size == 20 ? grid.MinItemHeight > normal : size == 12 ? grid.MinItemHeight <= normal : grid.MinItemHeight == normal,
                        $"调整字号 {size} 后资源卡行高异常，默认 {normal:0.#}，当前 {grid.MinItemHeight:0.#}");
                    log.AppendLine($"font={size} label={label.FontSize:0.##} row={grid.MinItemHeight:0.#} normal={normal:0.#}");
                    await SaveProbeScreenAsync($"search-release-type-{size}-screen.png");
                    if (size == 20)
                    {
                        var large = grid.MinItemHeight;
                        foreach (var width in new[] { 360, 548, 1040 })
                        {
                            ResizeProbeClient(width, 880);
                            await CheckCardAsync(width, first);
                            Require(grid.MinItemHeight == large, $"大字换列改变资源卡行高 {width}");
                            if (width != 1040) await SaveProbeScreenAsync($"search-release-type-{size}-{width}-screen.png");
                        }
                    }
                }
            }
            finally
            {
                restore();
                frame.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
            }

            async Task CaptureThemeAsync(string id)
            {
                var current = ThemeHost.Current;
                frame.Background = new SolidColorBrush(ThemeHost.ToColor(current.Colors.Window));
                var tag = (await CheckCardAsync(1040, rows[0])).Single(t => t.Text == "WEB-DL DV");
                Require(tag.Foreground is SolidColorBrush brush && brush.Color == ThemeHost.ToColor(current.IsDark ? current.Colors.Accent : current.Colors.AccentHover),
                    $"{id} 切换后资源标签未跟随当前主题文字色");
                log.AppendLine($"theme={id} dark={current.IsDark} raster={page.XamlRoot.RasterizationScale}");
                await SaveProbeScreenAsync($"search-release-{id}-screen.png");
            }

            server.ResourceResults = Enumerable.Range(0, 8).Select(i => (object)new
            {
                torrent_info = new
                {
                    title = $"A Summer Letter Sent To A Distant Place In The Middle Of A Very Long Season S01E{i + 1:00} 2026 NF WEB-DL 2160p DDP5.1 H.265 Atmos HDR10 - ReleaseGroup",
                    description = i == 0 ? subtitle + subtitle : i == 1 ? description : null,
                    site_name = "站点甲 · 站点名字非常长需要检查省略",
                    page_url = "https://site.invalid/details",
                    size = 33554432000,
                    pubdate = "2026-10-20 12:00",
                    seeders = 812,
                    peers = 28,
                    downloadvolumefactor = 0,
                    uploadvolumefactor = 2,
                    labels = i == 0 ? new[] { "中字", "简繁字幕", "内封双语", "官方", "HDR10", "Dolby Vision" } : null
                },
                meta_info = new
                {
                    name = i == 2 ? null : "夏天有人来信吗？海边来信与夏日回忆的特别篇",
                    season_episode = $"S01E{i + 1:00}",
                    edition = "WEB-DL",
                    resource_type = "WEB-DL",
                    resource_effect = "HDR10",
                    resource_team = "发布组",
                    web_source = "Netflix",
                    video_encode = "H.265",
                    resource_pix = "2160p"
                }
            }).ToArray();
            await page.SubmitSearchAsync("长片名与长说明");
            foreach (var width in new[] { 800, 1040, 600 })
            {
                ResizeProbeClient(width, 880);
                var labels = await CheckCardAsync(width, rows[0]);
                await SaveProbeScreenAsync($"search-stress-{width}-screen.png");
                Require(labels.Single(t => t.Text == rows[0].Description).IsTextTrimmed,
                    $"{width} 超长描述没有按可见空间省略");
            }
            await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "search-release.txt"), log.ToString());

            async Task<TextBlock[]> CheckCardAsync(int width, MoviePilotResourceRow first)
            {
                await UntilAsync(() => Math.Abs(page.ActualWidth - width) <= 0.5);
                // WinUI 在排版时设置省略状态，再异步派发通知。按渲染帧取样，不轮询提示是否符合预期。
                var initial = Descendants(list).OfType<TextBlock>().FirstOrDefault(t => t.Text == first.Description && t.ActualHeight > 0);
                var before = initial is null ? "missing" : $"{initial.IsTextTrimmed}/{ToolTipService.GetToolTip(initial) is not null}";
                // 在排版期间订阅，静止页面在 LayoutAsync 返回时可能已提交最后一帧。
                var frameWait = WaitForDiagnosticsFrameAsync();
                try { await Task.WhenAll(frameWait, LayoutAsync(page)); }
                catch (TimeoutException error)
                {
                    throw new TimeoutException($"资源卡等待排版帧超时，目标宽 {width}，实际宽 {page.ActualWidth}，初始说明 {before}，{ProbeHostState(page)}", error);
                }
                RequireIslandMatchesClient();
                var card = FirstResourceCard(list);
                var labels = ResourceCardLabels(card);
                var footer = card.Children.OfType<Grid>().Single(child => Grid.GetRow(child) == 1);
                var end = Bounds(footer, card).Top;
                var last = labels.Single(t => t.Text == first.LabelsText);
                var gap = end - Bounds(last, card).Bottom;
                Require(gap >= 4 && labels.Any(t => t.Text == first.SizeText), $"{width} 规格压入底栏或体积消失，余量 {gap:0.#}");
                var fields = new[] { first.DisplayTitle, first.Title, first.Description, first.SiteName, first.LabelsText };
                foreach (var text in fields)
                {
                    var label = labels.Single(t => t.Text == text);
                    var tip = ToolTipService.GetToolTip(label);
                    Require(label.IsTextTrimmed ? Equals(tip, text) : tip is null,
                        $"{width} 正文提示与实际省略状态不符，字段 {Array.IndexOf(fields, text)}，省略={label.IsTextTrimmed}，有提示={tip is not null}，初始说明={before}");
                }
                var detail = labels.Single(t => t.Text == first.Description);
                log.AppendLine($"{width} card={Bounds(card, list)} footerGap={gap:0.#} trimmed={labels.Count(t => t.IsTextTrimmed)} "
                    + $"descriptionTrimmed/hasTip={before}->{detail.IsTextTrimmed}/{ToolTipService.GetToolTip(detail) is not null}");
                return labels;
            }
        }, restoreWindow: true);
    }

    private static Grid FirstResourceCard(ItemsView list) => Descendants(list).OfType<Grid>()
        .Where(c => c.Name == "ResourceCard" && c.ActualHeight > 0 && Bounds(c, list).Bottom > 1)
        .OrderBy(c => Bounds(c, list).Top).ThenBy(c => Bounds(c, list).Left).First();

    private static TextBlock[] ResourceCardLabels(Grid card) => Descendants(card).OfType<TextBlock>()
        .Where(t => t.ActualHeight > 0 && t.Visibility == Visibility.Visible).ToArray();

    private async Task ResourceGridResizeAsync()
    {
        var server = new SearchProbeServer();
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true;
        await ConnectMoviePilotAsync(fixture);
        await WithProbeFrameAsync(async frame =>
        {
            frame.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
            var page = NavigateLibrary(frame, LibraryRequest.Search(fixture.Services));
            await LayoutAtClientSizeAsync(page, 548, 880);
            Get<Segmented>(page, "SourceTabs").SelectedIndex = 2;
            await LayoutAsync(page);
            var resources = page.MoviePilotResources!;
            var browser = Get<MoviePilotResourceBrowser>(resources, "Browser");
            var list = Get<ItemsView>(browser, "ResourceList");
            foreach (var longTags in new[] { false, true })
            {
                var codec = longTags ? "Dolby Vision HEVC Main 10" : "H.264";
                server.ResourceResults = Enumerable.Range(1, 80).Select(i => (object)new
                {
                    torrent_info = new
                    {
                        title = $"离线资源 S01E{i:00} 1080p WEB-DL",
                        site_name = "站点甲",
                        size = 2147483648,
                        seeders = 12,
                        downloadvolumefactor = 0,
                        uploadvolumefactor = 2,
                        pubdate = "2026-10-20 12:00",
                        page_url = "https://site.invalid/details"
                    },
                    meta_info = new
                    {
                        season_episode = $"S01E{i:00}",
                        begin_season = 1,
                        begin_episode = i,
                        video_encode = codec,
                        resource_pix = longTags ? "2160p 4K UHD 10bit HDR" : "1080p",
                        edition = longTags ? null : "WEB-DL",
                        resource_type = longTags ? "WEB-DL Remux Extended" : "WEB-DL"
                    }
                }).ToArray();
                await page.SubmitSearchAsync(longTags ? "长规格资源" : "离线资源布局");
                await LayoutAsync(page);
                Require(browser.ViewModel.Rows.Count == 80 && !resources.ViewModel.ShowEmptyNotice,
                    "离线资源没经过搜索结果回填，或空提示没有退场");
                list.StartBringItemIntoView(30, new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
                await UntilAsync(() => list.ScrollView!.VerticalOffset > 500);
                await LayoutAsync(page);
                // 第 31 项在一、二、三列中都是行首，可以逐个尺寸验证相同身份与上沿。
                foreach (var width in new[] { 548, 547, 360, 548, 760, 1040, 548, 547, 548 })
                {
                    await LayoutAtClientSizeAsync(page, width, 880);
                    await UntilAsync(() => Math.Abs(page.ActualWidth - width) <= 0.5);
                    var card = FirstResourceCard(list);
                    var labels = ResourceCardLabels(card);
                    Require(labels.Any(t => t.Text == "S01E31") && Math.Abs(Bounds(card, list).Top) <= 1,
                        $"{width} 换列后第 31 项离开左上角，首项 {labels.First().Text}");
                    var tag = labels.Single(t => t.Text == codec);
                    var footer = card.Children.OfType<Grid>().Single(child => Grid.GetRow(child) == 1);
                    Require(Bounds(tag, card).Bottom <= Bounds(footer, card).Top, $"{width} 末行规格压入底栏");
                }
                await SaveProbeScreenAsync(longTags ? "search-grid-long-screen.png" : "search-grid-short-screen.png");
                if (!longTags) await CaptureResourceReflowAsync(list);
            }
        }, restoreWindow: true);
    }

    private async Task CaptureResourceReflowAsync(ItemsView list)
    {
        var widths = new[] { 548, 547, 546, 545, 544, 543, 542, 541, 540, 539, 540, 544, 548 };
        await CaptureResourceFramesAsync(list, "search-grid-frame-", widths.Select(width => (width, 880)));
        Require(ResourceCardLabels(FirstResourceCard(list)).Any(label => label.Text == "S01E31"),
            "快速跨列返回后丢失滚动锚点");
    }

    private async Task CaptureResourceFramesAsync(FrameworkElement root, string prefix, IEnumerable<(int Width, int Height)> sizes,
        Action? check = null)
    {
        var window = _window!;
        var topMost = window.TopMost;
        var frames = new List<CompositionPlaybackProbe.MotionScreenFrame>();
        try
        {
            window.TopMost = true;
            await WaitForDiagnosticsFrameAsync();
            foreach (var (width, height) in sizes)
            {
                ResizeProbeClient(width, height);
                await WaitForDiagnosticsFrameAsync();
                RequireIslandMatchesClient();
                Capture();
            }
            await LayoutAsync(root);
            Capture();
        }
        finally { window.TopMost = topMost; }
        foreach (var (frame, index) in frames.Select((item, i) => (item, i)))
        {
            Require(frame.Pixels.Stable, "取样时客户区发生变化");
            await frame.SaveAsync(Path.Combine(_options.Paths.LogDirectory,
                $"{prefix}{index:00}-{frame.Pixels.Width}x{frame.Pixels.Height}-{frame.Pixels.At - frames[0].Pixels.At}ms.png"));
        }

        void Capture()
        {
            frames.Add(CompositionPlaybackProbe.CaptureMotionFrame(window.Handle, Environment.TickCount64, null));
            check?.Invoke();
        }
    }

    private static SearchProbeServer FilterServer() => new()
    {
        ResourceResults = Enumerable.Range(1, 20).Select(index => (object)new
        {
            torrent_info = new
            {
                title = $"离线示例 · 星光旅程 S01E{index:00} 2026 1080p WEB-DL AAC2.0 H.264 中文字幕",
                site_name = "站点甲",
                page_url = "https://site.invalid/details",
                seeders = 12,
                size = 2147483648,
                description = "离线多标签示例，检查长描述和换行。电影、剧集、字幕，全季共十二集，简繁双语，片名较长时仍可查看发布时间和文件大小。",
                labels = new[] { "中字", "内嵌字幕" },
                pubdate = "2026-10-20 12:00",
                downloadvolumefactor = 0,
                uploadvolumefactor = 2
            },
            meta_info = new
            {
                name = "星光旅程很长的片名测试与角标的距离",
                season_episode = $"S01E{index:00}",
                begin_season = 1,
                begin_episode = index,
                video_encode = "H.264",
                resource_pix = "1080p",
                edition = "WEB-DL",
                resource_type = "WEB-DL",
                web_source = "离线平台",
                resource_effect = "HDR10",
                resource_team = "示例发布组"
            }
        }).ToArray()
    };

    private async Task ResourceFilterResizeAsync()
    {
        var server = FilterServer();
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true;
        await ConnectMoviePilotAsync(fixture);
        var log = Path.Combine(_options.Paths.LogDirectory, "search-filters.txt");
        await WithProbeFrameAsync(async frame =>
        {
            ThemeHost.Register(frame);
            frame.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
            var page = NavigateLibrary(frame, LibraryRequest.Search(fixture.Services));
            await LayoutAtClientSizeAsync(page, 1040, 800);
            Get<Segmented>(page, "SourceTabs").SelectedIndex = 2;
            await LayoutAsync(page);
            var input = Get<AutoSuggestBox>(page, "SearchInput");
            input.Text = "离线资源布局";
            Press(Descendants(input).OfType<Button>().Single(b => b.Name == "QueryButton"));
            var browser = Get<MoviePilotResourceBrowser>(page.MoviePilotResources!, "Browser");
            var vm = browser.ViewModel;
            await UntilAsync(() => vm.Rows.Count == 20 && vm.DialogFacets.Count == 9);
            await LayoutAsync(browser);
            var wasTopMost = _window!.TopMost;
            try
            {
                await CheckResourceDialogsAsync(page, browser, log);
                await CheckFilterSizesAsync(page, browser, log);
                await CheckFilterActionsAsync(page, browser);
                await CheckSparseFiltersAsync(page, browser, server, input);
                await CheckResourceChoicesAsync(frame, page, browser, server, input);
            }
            finally
            {
                browser.ClosePopups();
                _window.TopMost = wasTopMost;
            }
        }, restoreWindow: true);
    }

    private async Task CheckResourceDialogsAsync(LibraryPage page, MoviePilotResourceBrowser browser, string log)
    {
        var vm = browser.ViewModel;
        var expander = Get<Button>(browser, "FilterExpander");
        foreach (var width in new[] { 1040, 600, 360 })
        {
            await LayoutAtClientSizeAsync(page, width, width == 1040 ? 800 : 560);
            Press(expander);
            await UntilAsync(() => browser.AdvancedFilterDialog is { IsLoaded: true });
            var dialog = browser.AdvancedFilterDialog!;
            await LayoutAsync(dialog);
            var groups = Get<ItemsRepeater>(dialog, "DialogFacetGroups");
            var scroll = Get<ScrollViewer>(dialog, "AdvancedFilterScroll");
            var season = (FrameworkElement)groups.TryGetElement(vm.DialogFacets.IndexOf(vm.SeasonFacet))!;
            var choices = Choices(season);
            Require(choices.Length == 20 && choices.All(item => item.ActualHeight > 0 && Bounds(item, season).Bottom <= season.ActualHeight + 1),
                $"{width} 季集分组没有容纳全部 20 项");
            var positions = choices.Select(item => Bounds(item, season)).ToArray();
            var columns = positions.Count(pos => Math.Abs(pos.Top - positions[0].Top) < 1);
            var overlaps = positions.Where((item, i) => positions.Take(i).Any(prior => item.Left < prior.Right - 0.5
                && prior.Left < item.Right - 0.5 && item.Top < prior.Bottom - 0.5 && prior.Top < item.Bottom - 0.5)).Count();
            await File.AppendAllTextAsync(log, $"grid {width} columns={columns} first={positions[0]} overlaps={overlaps} group={season.ActualWidth}x{season.ActualHeight} horizontal={scroll.ScrollableWidth}\n");
            Require(overlaps == 0 && positions.All(pos => pos.Left >= -1 && pos.Right <= season.ActualWidth + 1)
                && scroll.ScrollableWidth <= 1, $"{width} 季集选项重叠或越过分组边界");
            var last = choices[^1];
            Require(last.Focus(FocusState.Keyboard), "最后一集无法取得键盘焦点");
            await UntilAsync(() => Bounds(last, scroll).Top >= -1 && Bounds(last, scroll).Bottom <= scroll.ViewportHeight + 1);
            await SaveProbeScreenAsync($"search-filters-dialog-{width}-focus-screen.png", PopupContaining(dialog));
            Toggle(last);
            await UntilAsync(() => vm.Rows.Count == 1 && vm.Rows[0].SeasonEpisode == "S01E01");
            await LayoutAsync(dialog);
            var before = choices.Select(item => Bounds(item, scroll)).ToArray();
            Toggle(choices[0]);
            await UntilAsync(() => vm.Rows.Count == 2);
            await LayoutAsync(dialog);
            var moved = choices.Where((item, i) => !Bounds(item, scroll).Equals(before[i])).Count();
            await File.AppendAllTextAsync(log, $"dialog {width} count={choices.Length} movedMulti={moved} last={Bounds(last, scroll)} viewport={scroll.ViewportHeight}\n");
            Require(last.IsChecked == true && choices[0].IsChecked == true && moved == 0,
                $"{width} 多选丢失勾号或造成 {moved} 个选项移位");
            await SaveProbeScreenAsync($"search-filters-dialog-{width}-multi-screen.png", PopupContaining(dialog));
            if (width != 360) Press(Get<Button>(dialog, "ResetAdvancedFilters"));
            else
            {
                Toggle(last);
                await SelectAllResourceGroupsAsync(dialog, vm);
            }
            Press(Descendants(dialog).OfType<Button>().Single(b => b.Name == "CloseButton"));
            await UntilAsync(() => browser.AdvancedFilterDialog is null);
            await LayoutAsync(page);
            Require(vm.ActiveChoices.Count == (width == 360 ? 9 : 0), "关闭弹窗改写了筛选条件");
        }
    }

    private static async Task SelectAllResourceGroupsAsync(MoviePilotResourceFilterDialog dialog, MoviePilotResourceBrowserViewModel vm)
    {
        var scroll = Get<ScrollViewer>(dialog, "AdvancedFilterScroll");
        var groups = Get<ItemsRepeater>(dialog, "DialogFacetGroups");
        for (var i = 0; i < vm.DialogFacets.Count; i++)
        {
            if (vm.DialogFacets[i].SelectionVisibility == Visibility.Visible) continue;
            var choice = Choices((FrameworkElement)groups.TryGetElement(i)!)[0];
            Require(choice.Focus(FocusState.Keyboard), "筛选项没有获得焦点");
            await UntilAsync(() => Bounds(choice, scroll).Top >= -1 && Bounds(choice, scroll).Bottom <= scroll.ViewportHeight + 1);
            Toggle(choice);
            await UntilAsync(() => choice.IsChecked == true);
        }
        await UntilAsync(() => vm.ActiveChoices.Count == 9 && vm.Rows.Count == 1);
    }

    private async Task CheckFilterSizesAsync(LibraryPage page, MoviePilotResourceBrowser browser, string log)
    {
        var vm = browser.ViewModel;
        var list = Get<ItemsView>(browser, "ResourceList");
        var toolbar = Get<WrapRow>(browser, "FilterToolbar");
        var selected = Get<ScrollViewer>(browser, "SelectedFilters");
        var expander = Get<Button>(browser, "FilterExpander");
        int VisibleCount() => toolbar.Children.OfType<MoviePilotResourceFacetPicker>().Count(item => item.Visibility == Visibility.Visible);
        bool HasResult() => vm.ActiveChoices.Count == 9 && vm.Rows.Single().SeasonEpisode == "S01E20"
            && list.ScrollView!.ViewportHeight >= MoviePilotResourceBrowserViewModel.CompactCardHeight;
        foreach (var (width, height) in new[] { (600, 560), (360, 560), (393, 560), (1040, 560),
            (603, 741), (604, 741), (605, 741), (837, 741), (838, 741), (839, 741),
            (600, 720), (600, 740), (600, 741), (600, 742), (600, 776), (600, 777), (600, 778), (600, 800), (360, 880), (360, 560) })
        {
            await LayoutAtClientSizeAsync(page, width, height);
            RequireIslandMatchesClient();
            await File.AppendAllTextAsync(log, $"{width}x{height} actual={page.ActualWidth}x{page.ActualHeight} picks={VisibleCount()} selected={vm.ActiveChoices.Count} scroll={selected.ScrollableHeight} toolbar={Bounds(toolbar, page)} list={Bounds(list, page)} viewport={list.ScrollView?.ViewportHeight} card={((UniformGridLayout)list.Layout).MinItemHeight}\n");
            if (width is 360 or 393 or 600 or 1040)
                await SaveProbeScreenAsync($"search-filters-all-{width}-{height}-screen.png");
            Require(Math.Abs(page.ActualWidth - width) <= 1 && Math.Abs(page.ActualHeight - height) <= 1,
                $"预期 {width}×{height}，实际 {page.ActualWidth}×{page.ActualHeight}");
            Require(HasResult(), $"{width}×{height} 筛选后资源区不足一张短卡，或已选项丢失");
            if (width == 600 && height == 560)
                Require(VisibleCount() > 0 && toolbar.ActualHeight <= Get<DropDownButton>(browser, "SortOrder").ActualHeight + 1,
                    "最小窗口没有给长卡保留单排工具栏，或站点入口消失");
            if (width >= 600 && height >= 741)
                Require(list.ScrollView!.ViewportHeight + 1 >= ((UniformGridLayout)list.Layout).MinItemHeight, "恢复快捷分组裁掉了卡片底栏");
        }
        await LayoutAtClientSizeAsync(page, 600, 740);
        Require(expander.Focus(FocusState.Keyboard), "无法聚焦综合筛选");
        var before = VisibleCount();
        await CaptureResourceFramesAsync(page, "search-filters-frame-",
            [(600, 740), (600, 741), (600, 742), (600, 750), (600, 760), (600, 770), (600, 776), (600, 777), (600, 778),
             (600, 777), (600, 776), (600, 770), (600, 760), (600, 750), (600, 742), (600, 741),
             (603, 741), (604, 741), (605, 741), (604, 741), (603, 741), (600, 741), (600, 740)],
            () => Require(HasResult() && expander.FocusState == FocusState.Keyboard, "快速缩放期间结果或焦点丢失"));
        Require(before == VisibleCount(), "回到原宽后快捷项没有恢复");
        await LayoutAtClientSizeAsync(page, 360, 560);
    }

    private async Task CheckFilterActionsAsync(LibraryPage page, MoviePilotResourceBrowser browser)
    {
        var vm = browser.ViewModel;
        var expander = Get<Button>(browser, "FilterExpander");
        var toolbar = Get<WrapRow>(browser, "FilterToolbar");
        var active = Get<ItemsControl>(browser, "ActiveFilters");
        var video = Get<DropDownButton>(Get<MoviePilotResourceFacetPicker>(browser, "VideoFilter"), "OpenFacet");
        var tail = Descendants(active).OfType<Button>().Last(b => b.Name == "RemoveFilter");
        var selected = Descendants(browser).OfType<ScrollViewer>().Single(s => ReferenceEquals(s.Content, active));
        Require(tail.Focus(FocusState.Keyboard), "最后一个移除按钮无法聚焦");
        await UntilAsync(() => selected.VerticalOffset > 0 && Bounds(tail, selected).Top >= -1
            && Bounds(tail, selected).Bottom <= selected.ActualHeight + 1);
        await SaveProbeScreenAsync("search-filters-focus-360-560-screen.png");
        var head = Descendants(active).OfType<Button>().First(b => b.Name == "RemoveFilter");
        Require(head.Focus(FocusState.Keyboard), "第一个移除按钮无法重新聚焦");
        await UntilAsync(() => Bounds(head, selected).Top >= -1 && Bounds(head, selected).Bottom <= selected.ActualHeight + 1);
        Require(tail.Focus(FocusState.Keyboard), "末项无法再次聚焦");
        await UntilAsync(() => Bounds(tail, selected).Top >= -1 && Bounds(tail, selected).Bottom <= selected.ActualHeight + 1);
        Press(tail);
        await UntilAsync(() => vm.ActiveChoices.Count == 8);
        Press(Get<Button>(browser, "ResetFilters"));
        await UntilAsync(() => vm.Rows.Count == 20 && vm.ActiveChoices.Count == 0 && selected.Visibility == Visibility.Collapsed);
        await LayoutAtClientSizeAsync(page, 1040, 800);
        _window!.TopMost = true;
        Require(video.Focus(FocusState.Keyboard), "放宽窗口后视频编码没有恢复");
        ((IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(video).GetPattern(PatternInterface.ExpandCollapse)).Expand();
        var content = (FrameworkElement)((Flyout)video.Flyout).Content;
        await UntilAsync(() => video.Flyout.IsOpen && content.IsLoaded && Choices(content).Any(button => button.ActualHeight > 0));
        await SaveProbeScreenAsync("search-filters-choices-screen.png", OpenMenuPopup());
        var choice = Choices(content).First();
        Toggle(choice);
        await UntilAsync(() => vm.ActiveChoices.Count == 1 && choice.IsChecked == true);
        await LayoutAsync(browser);
        Require(video.Flyout.IsOpen && choice.IsLoaded, "勾选后下拉意外关闭");
        await SaveProbeScreenAsync("search-filters-checked-screen.png", OpenMenuPopup());
        await LayoutAtClientSizeAsync(page, 600, 560);
        await UntilAsync(() => !video.Flyout.IsOpen && expander.FocusState == FocusState.Keyboard);
        await SaveProbeScreenAsync("search-filters-after-compact-screen.png");
        await LayoutAtClientSizeAsync(page, 1040, 800);
        Require(toolbar.Children.OfType<MoviePilotResourceFacetPicker>().Count(p => p.Visibility == Visibility.Visible) == 9
            && vm.Rows.Count == 20 && vm.ActiveChoices.Single().Value == "H.264", "恢复后快捷项或结果未还原");
        Press(Get<Button>(browser, "ResetFilters"));
        await UntilAsync(() => vm.ActiveChoices.Count == 0);
        await SaveProbeScreenAsync("search-filters-reset-screen.png");
    }

    private async Task CheckSparseFiltersAsync(LibraryPage page, MoviePilotResourceBrowser browser, SearchProbeServer server, AutoSuggestBox input)
    {
        var original = server.ResourceResults;
        var vm = browser.ViewModel;
        var toolbar = Get<WrapRow>(browser, "FilterToolbar");
        await LayoutAtClientSizeAsync(page, 600, 560);
        server.ResourceResults = [new { torrent_info = new { title = "仅有站点的资源", site_name = "站点乙" } }];
        input.Text = "少量字段";
        Press(Descendants(input).OfType<Button>().Single(b => b.Name == "QueryButton"));
        await UntilAsync(() => vm.Rows.Count == 1 && vm.SiteFacet.Choices.Any(c => c.Value == "站点乙"));
        await LayoutAsync(browser);
        var visible = toolbar.Children.OfType<MoviePilotResourceFacetPicker>().Where(p => p.Visibility == Visibility.Visible);
        Require(visible.Select(p => p.Facet).SequenceEqual(vm.DialogFacets) && vm.DialogFacets.Count < 9,
            "稀疏搜索后仍显示上一批分组或遗漏有效分组");
        await SaveProbeScreenAsync("search-filters-sparse-screen.png");
        server.ResourceResults = original;
        input.Text = "恢复全部分组";
        Press(Descendants(input).OfType<Button>().Single(b => b.Name == "QueryButton"));
        await UntilAsync(() => vm.Rows.Count == 20 && vm.DialogFacets.Count == 9);
        await LayoutAtClientSizeAsync(page, 1040, 800);
        Require(visible.Count() == 9 && vm.ActiveChoices.Count == 0, "恢复搜索没有重新展示全部分组");
    }

    private async Task CheckResourceChoicesAsync(Frame frame, LibraryPage page, MoviePilotResourceBrowser browser,
        SearchProbeServer server, AutoSuggestBox input)
    {
        var restore = ThemeHost.Capture();
        var original = server.ResourceResults;
        var vm = browser.ViewModel;
        var log = Path.Combine(_options.Paths.LogDirectory, "resource-choices.txt");
        const string accent = "#10734F";
        try
        {
            var popupIssues = new List<string>();
            await SetViewAsync(1040, 880, UiAppearanceProfile.DefaultSize);
            var seasonPicker = Get<MoviePilotResourceFacetPicker>(browser, "SeasonFilter");
            await CheckFacetPopupAsync(seasonPicker, "season", "S01E20");
            var rightmost = Get<WrapRow>(browser, "FilterToolbar").Children.OfType<MoviePilotResourceFacetPicker>()
                .Where(item => item.Visibility == Visibility.Visible).OrderByDescending(item => Bounds(item, page).Right).First();
            await CheckFacetPopupAsync(rightmost, "edge", rightmost.Facet.Choices[0].Label);
            var dialog = await OpenAsync();
            var season = Group(dialog, vm.SeasonFacet);
            var items = Choices(season);
            var clear = Descendants(season).OfType<Button>().Single(button => button.Name == "ClearGroup");
            var all = Descendants(season).OfType<Button>().Single(button => button.Name == "SelectAllGroup");
            var before = items.Select(item => (Bounds(item, season), Bounds(Label(item), season))).ToArray();
            Require(items.Length == 20 && Label(items[0]).Text == "S01E20" && Label(items[1]).Text == "S01E19", "季集选项顺序不符");
            Toggle(items[0]);
            await VerifyAsync("first", 1);
            Toggle(items[1]);
            await VerifyAsync("multi", 2);
            Toggle(items[1]);
            await VerifyAsync("cancel", 1);
            Press(all);
            await VerifyAsync("all", 20);
            Press(clear);
            await VerifyAsync("clear", 0);
            await CheckScalarFiltersAsync();
            await CloseAsync(dialog);

            await SetViewAsync(1040, 880, UiAppearanceProfile.MaximumSize);
            await CheckFacetPopupAsync(seasonPicker, "large", "S01E20");
            const string site = "离线站点甲 · Example Subtitles and Accessibility Archive · 简繁双语超长站点名称";
            server.ResourceResults = [new { torrent_info = new { title = "长站名换行", site_name = site } }];
            input.Text = "离线长站名";
            Press(Descendants(input).OfType<Button>().Single(button => button.Name == "QueryButton"));
            await UntilAsync(() => vm.Rows.Count == 1 && vm.SiteFacet.Choices.Any(choice => choice.Value == site));
            await LayoutAsync(browser);
            await CheckFacetPopupAsync(Get<MoviePilotResourceFacetPicker>(browser, "SiteFilter"), "long", site);
            await SetViewAsync(360, 800, UiAppearanceProfile.MaximumSize);
            var narrow = await OpenAsync();
            var group = Group(narrow, vm.SiteFacet);
            var option = Choices(group).Single();
            var caption = Label(option);
            var scroll = Get<ScrollViewer>(narrow, "AdvancedFilterScroll");
            Require(option.Focus(FocusState.Keyboard), "长站名无法聚焦");
            await UntilAsync(() => option.FocusState == FocusState.Keyboard && Bounds(option, scroll).Top >= -1
                && Bounds(option, scroll).Bottom <= scroll.ViewportHeight + 1);
            await SaveProbeScreenAsync("resource-choice-narrow-focus-screen.png", PopupContaining(narrow));
            var initial = (Bounds(option, group), Bounds(caption, group));
            Toggle(option);
            await UntilAsync(() => option.IsChecked == true && vm.ActiveChoices.Count == 1);
            await LayoutAsync(narrow);
            var box = Bounds(option, scroll);
            var text = Bounds(caption, option);
            var stable = initial.Equals((Bounds(option, group), Bounds(caption, group)));
            await File.AppendAllTextAsync(log, $"long box={box} label={text} font={caption.FontSize} viewport={scroll.ViewportWidth}x{scroll.ViewportHeight} horizontal={scroll.ScrollableWidth} trimmed={caption.IsTextTrimmed} focus={option.FocusState} stable={stable}\n");
            await SaveProbeScreenAsync("resource-choice-narrow-checked-screen.png", PopupContaining(narrow));
            Require(stable && option.FocusState == FocusState.Keyboard && caption.Text == site && !caption.IsTextTrimmed
                && caption.TextWrapping == TextWrapping.Wrap && text.Height > caption.FontSize * 2 && text.Width > 0
                && text.Left >= 0 && text.Right <= box.Width + 1 && text.Top >= -1 && text.Bottom <= box.Height + 1
                && box.Left >= -1 && box.Right <= scroll.ActualWidth + 1 && scroll.ScrollableWidth <= 1,
                "长站名选中后移位、失焦或未在窄窗内完整换行");
            Require(Math.Abs(caption.FontSize - UiAppearanceProfile.MaximumSize) < 0.1, "站点标签未按界面字号放大");
            await CloseAsync(narrow);
            var remove = Descendants(Get<ItemsControl>(browser, "ActiveFilters")).OfType<Button>().Single(button => button.Name == "RemoveFilter");
            Require(remove.Focus(FocusState.Keyboard) && vm.ActiveChoices.Single().Value == site, "关闭后长站名摘要丢失或无法聚焦");
            Press(remove);
            await UntilAsync(() => vm.ActiveChoices.Count == 0 && vm.Rows.Count == 1 && vm.SiteFacet.Selected.Count == 0);
            await File.AppendAllTextAsync(log, "long removed=true rows=1\n");

            Require(popupIssues.Count == 0, "快捷筛选下拉异常：" + string.Join("，", popupIssues));

            async Task CheckFacetPopupAsync(MoviePilotResourceFacetPicker picker, string sample, string expected)
            {
                var drop = Get<DropDownButton>(picker, "OpenFacet");
                var flyout = Get<Flyout>(picker, "ChoicesFlyout");
                var panel = (FrameworkElement)flyout.Content;
                var sourceCount = vm.Rows.Count;
                var total = picker.Facet.Choices.Count;
                var record = Path.Combine(_options.Paths.LogDirectory, "resource-flyout.txt");
                var initial = Array.Empty<Windows.Foundation.Rect>();
                Windows.Foundation.Rect origin = default;
                Windows.Foundation.Rect anchor = default;
                Windows.Foundation.Point center = default;
                await ExpandAsync();
                await InspectAsync("open", false);
                Toggle(Choices(panel)[0]);
                await UntilAsync(() => vm.ActiveChoices.Count == 1 && picker.Facet.Selected.Count == 1);
                await InspectAsync("checked", true);
                await DismissAsync();
                await ExpandAsync();
                await InspectAsync("reopen", true);
                await DismissAsync();
                await ExpandAsync();
                await InspectAsync("reopen-again", true);
                Toggle(Choices(panel)[0]);
                await UntilAsync(() => vm.ActiveChoices.Count == 0 && vm.Rows.Count == sourceCount && picker.Facet.Selected.Count == 0);
                await InspectAsync("clear", false);
                await DismissAsync();

                async Task ExpandAsync()
                {
                    Require(picker.Visibility == Visibility.Visible && drop.Focus(FocusState.Keyboard), $"{sample} 快捷筛选入口不可用");
                    // 重新展开时 IsOpen 和布局尺寸可能先于入场完成，等原生 Opened 后再测中心命中。
                    var opened = Pending<bool>();
                    void OnOpened(object? sender, object args) => opened.TrySetResult(true);
                    flyout.Opened += OnOpened;
                    try
                    {
                        ((IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(drop).GetPattern(PatternInterface.ExpandCollapse)).Expand();
                        await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        await UntilAsync(() => flyout.IsOpen && panel.IsLoaded && Choices(panel).Length == total);
                    }
                    finally { flyout.Opened -= OnOpened; }
                }

                async Task DismissAsync()
                {
                    // 退场开始后 IsOpen 与弹层清单会先改变。等旧内容卸载和 Closed 通知完成，再展开同一按钮。
                    var closed = Pending<bool>();
                    void OnClosed(object? sender, object args) => closed.TrySetResult(true);
                    flyout.Closed += OnClosed;
                    try
                    {
                        flyout.Hide();
                        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        await UntilAsync(() => !flyout.IsOpen && !panel.IsLoaded && OpenMenuPopups().Length == 0);
                    }
                    finally { flyout.Closed -= OnClosed; }
                }

                async Task InspectAsync(string stage, bool selected)
                {
                    await LayoutAsync(panel);
                    var popup = OpenMenuPopup();
                    var presenter = Descendants(popup.Child).OfType<FlyoutPresenter>().Single();
                    var scroll = Descendants(panel).OfType<ScrollViewer>().Single();
                    var content = Descendants(panel).OfType<ItemsControl>().Single(item => item.Name == "FacetChoices");
                    var buttons = Choices(panel);
                    var first = buttons[0];
                    var caption = Label(first);
                    var bounds = Bounds(presenter, _root);
                    var boxes = buttons.Select(item => Bounds(item, _root)).ToArray();
                    // 选中后左侧结果计数会变宽。重开时允许跟随入口，打开期间始终比较同一屏幕点。
                    var opener = Bounds(drop, _root);
                    var reanchored = stage.StartsWith("reopen", StringComparison.Ordinal) && !anchor.Equals(opener);
                    var issues = new List<string>();
                    if (reanchored && (bounds.Right < opener.Left || bounds.Left > opener.Right
                        || Math.Abs(bounds.Width - origin.Width) > 1 || Math.Abs(bounds.Height - origin.Height) > 1
                        || boxes.Where((box, i) => Math.Abs(box.Left - bounds.Left - initial[i].Left + origin.Left) > 1
                            || Math.Abs(box.Top - bounds.Top - initial[i].Top + origin.Top) > 1).Any())) issues.Add("重开");
                    if (stage == "open" || reanchored)
                    {
                        origin = bounds;
                        anchor = opener;
                        initial = boxes;
                        center = first.TransformToVisual(null).TransformPoint(new(first.ActualWidth / 2, first.ActualHeight / 2));
                    }
                    var hit = VisualTreeHelper.FindElementsInHostCoordinates(center, presenter).Contains(first);
                    var moved = boxes.Where((box, i) => !box.Equals(initial[i])).Count();
                    var columns = boxes.Count(box => Math.Abs(box.Top - boxes[0].Top) < 1);
                    var trailing = panel.ActualWidth - buttons.Max(item => Bounds(item, panel).Right);
                    var text = Bounds(caption, first);
                    if (!flyout.IsOpen || buttons.Length != total || caption.Text != expected || first.IsChecked != selected
                        || Marked(first) != selected || vm.Rows.Count != (selected && total == 20 ? 1 : sourceCount)) issues.Add("选择");
                    if (moved != 0 || !bounds.Equals(origin)) issues.Add("移位");
                    if (!hit) issues.Add("中心命中");
                    if (bounds.Left < -1 || bounds.Top < -1 || bounds.Right > _root.ActualWidth + 1 || bounds.Bottom > _root.ActualHeight + 1
                        || panel.ActualWidth > 281 || scroll.ScrollableWidth > 1 || trailing < -1
                        || boxes.Any(box => box.Left < bounds.Left - 1 || box.Right > bounds.Right + 1)) issues.Add("越界");
                    // 只为滚动条留带，不能在两列短标签旁再空出一大片。长站名依旧按自身宽度换行。
                    if (total == 20 && (columns != 2 || trailing > 24 || scroll.ScrollableHeight <= 0)) issues.Add("列宽");
                    var fonts = buttons.Select(button => Label(button).FontSize).ToArray();
                    if (fonts.Any(size => Math.Abs(size - ThemeHost.CurrentProfile.FontSize) > 0.1)) issues.Add("字号");
                    if (Math.Abs(caption.FontSize - ThemeHost.CurrentProfile.FontSize) > 0.1 || caption.IsTextTrimmed || text.Left < -1
                        || text.Right > first.ActualWidth + 1 || text.Top < -1 || text.Bottom > first.ActualHeight + 1
                        || (sample == "long" && (text.Height <= caption.FontSize * 2 || caption.TextWrapping != TextWrapping.Wrap))) issues.Add("文字");
                    var flags = issues.Count == 0 ? "ok" : string.Join("+", issues);
                    if (issues.Count > 0) popupIssues.Add($"{sample}/{stage}/{flags}");
                    await File.AppendAllTextAsync(record, $"{sample} {stage} name={picker.Name} anchor={opener} reanchored={reanchored} surface={bounds} panel={Bounds(panel, _root)} content={Bounds(content, _root)} first={boxes[0]} text={text} font={caption.FontSize} count={total} columns={columns} trailing={trailing} scroll={scroll.ScrollableWidth},{scroll.ScrollableHeight} moved={moved} hit={hit} checked={first.IsChecked} rows={vm.Rows.Count} fonts={string.Join(",", fonts)} flags={flags}\n");
                    if (stage != "clear") await SaveProbeScreenAsync($"resource-flyout-{sample}-{stage}-screen.png", popup);
                }
            }

            async Task CheckScalarFiltersAsync()
            {
                var viewport = Get<ScrollViewer>(dialog, "AdvancedFilterScroll");
                async Task FocusAsync(ToggleButton target)
                {
                    Require(target.Focus(FocusState.Keyboard), $"{target.Name} 无法聚焦");
                    await UntilAsync(() => target.FocusState == FocusState.Keyboard && Bounds(target, viewport).Top >= -1
                        && Bounds(target, viewport).Bottom <= viewport.ViewportHeight + 1);
                }

                foreach (var name in new[] { "EpisodeFilter", "LabelFilter", "DateFilter" })
                {
                    var list = Get<ItemsControl>(dialog, name);
                    var buttons = Choices(list);
                    Require(buttons.Length >= 2 && buttons[0].IsChecked == true, $"{name} 缺少单选项或默认值");
                    var first = buttons[0];
                    var second = buttons[1];
                    await FocusAsync(second);
                    Toggle(second);
                    await UntilAsync(() => vm.ActiveChoices.Count == 1 && second.IsChecked == true && first.IsChecked == false);
                    Require(Marked(second) && !Marked(first) && Label(second).Text == vm.ActiveChoices[0].Label,
                        $"{name} 单选状态与摘要不符");
                    await FocusAsync(first);
                    Toggle(first);
                    await UntilAsync(() => vm.ActiveChoices.Count == 0 && vm.Rows.Count == 20 && first.IsChecked == true);
                    Toggle(first);
                    await LayoutAsync(dialog);
                    var selected = buttons.Count(button => button.IsChecked == true);
                    await File.AppendAllTextAsync(log, $"{name} picked={Label(second).Text} restored={Label(first).Text} selected={selected} rows={vm.Rows.Count}\n");
                    Require(first.IsChecked == true && Marked(first) && !Marked(second) && selected == 1
                        && vm.ActiveChoices.Count == 0 && vm.Rows.Count == 20, $"{name} 再按默认项后丢失唯一选中态");
                }
                var seeded = Get<ToggleButton>(dialog, "SeededFilter");
                var hr = Get<ToggleButton>(dialog, "HitAndRunFilter");
                await FocusAsync(seeded);
                await LayoutAsync(dialog);
                var seededBounds = Bounds(Label(seeded), seeded);
                var hrBounds = Bounds(Label(hr), hr);
                var spacing = Bounds(hr, seeded);
                Toggle(seeded);
                await UntilAsync(() => vm.SeededOnly && !vm.ExcludeHitAndRun && seeded.IsChecked == true);
                await FocusAsync(hr);
                Toggle(hr);
                await UntilAsync(() => vm.SeededOnly && vm.ExcludeHitAndRun && hr.IsChecked == true);
                await LayoutAsync(dialog);
                var stable = seededBounds.Equals(Bounds(Label(seeded), seeded)) && hrBounds.Equals(Bounds(Label(hr), hr))
                    && spacing.Equals(Bounds(hr, seeded));
                await File.AppendAllTextAsync(log, $"flags seeded={vm.SeededOnly} excludeHr={vm.ExcludeHitAndRun} stable={stable} focus={hr.FocusState}\n");
                await SaveProbeScreenAsync("resource-choice-green-flags-screen.png", PopupContaining(dialog));
                Require(stable && Marked(seeded) && Marked(hr) && hr.FocusState == FocusState.Keyboard, "布尔选项移位、焦点或勾号丢失");
                Press(Get<Button>(dialog, "ResetAdvancedFilters"));
                await UntilAsync(() => !vm.SeededOnly && !vm.ExcludeHitAndRun && !Marked(seeded) && !Marked(hr) && vm.Rows.Count == 20);
            }

            async Task VerifyAsync(string state, int count)
            {
                await UntilAsync(() => vm.SeasonFacet.Selected.Count == count && vm.ActiveChoices.Count == count
                    && vm.Rows.Count == (count == 0 ? 20 : count));
                await LayoutAsync(dialog);
                var moved = items.Where((item, i) => !before[i].Equals((Bounds(item, season), Bounds(Label(item), season)))).Count();
                var mismatch = items.Where((item, i) => item.IsChecked != (i < count) || Marked(item) != (i < count)
                    || vm.SeasonFacet.Choices[i].Selected != (i < count)).Count();
                await File.AppendAllTextAsync(log, $"{state} checked={count} rows={vm.Rows.Count} moved={moved} mismatch={mismatch} clear={clear.Visibility}\n");
                if (state != "cancel") await SaveProbeScreenAsync($"resource-choice-green-{state}-screen.png", PopupContaining(dialog));
                Require(moved == 0 && mismatch == 0 && (clear.Visibility == Visibility.Visible) == (count > 0)
                    && vm.Rows.All(row => items.Take(count == 0 ? 20 : count).Any(item => Label(item).Text == row.SeasonEpisode)),
                    $"季集 {state} 勾选、结果或位置错误");
            }
        }
        finally
        {
            browser.ClosePopups();
            server.ResourceResults = original;
            restore();
            frame.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
        }

        async Task SetViewAsync(int width, int height, int size)
        {
            ThemeHost.Apply(new UiSettings
            {
                AppearanceMode = UiThemes.ModeLight,
                Appearance = new UiAppearance { Shared = new UiAppearanceProfile { Accent = accent, FontSize = size } },
                TransparencyEffects = ThemeHost.TransparencyEnabled
            });
            frame.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
            await LayoutAtClientSizeAsync(page, width, height);
            await File.AppendAllTextAsync(log, $"{width}x{height} actual={page.ActualWidth}x{page.ActualHeight} scale={page.XamlRoot.RasterizationScale} accent={ThemeHost.Current.Colors.Accent} profile={ThemeHost.CurrentProfile.FontSize}\n");
        }

        async Task<MoviePilotResourceFilterDialog> OpenAsync()
        {
            Press(Get<Button>(browser, "FilterExpander"));
            await UntilAsync(() => browser.AdvancedFilterDialog is { IsLoaded: true });
            var current = browser.AdvancedFilterDialog!;
            await LayoutAsync(current);
            return current;
        }

        async Task CloseAsync(MoviePilotResourceFilterDialog current)
        {
            Press(Descendants(current).OfType<Button>().Single(button => button.Name == "CloseButton"));
            await UntilAsync(() => browser.AdvancedFilterDialog is null);
            await LayoutAsync(page);
        }

        FrameworkElement Group(MoviePilotResourceFilterDialog current, MoviePilotResourceFacet facet) =>
            (FrameworkElement)Get<ItemsRepeater>(current, "DialogFacetGroups").TryGetElement(vm.DialogFacets.IndexOf(facet))!;
        static TextBlock Label(ToggleButton item) => ((Panel)item.Content).Children.OfType<TextBlock>().Single();
        static bool Marked(ToggleButton item) => Descendants(item).OfType<FontIcon>()
            .Single(icon => icon.Glyph == "\uE73E").Visibility == Visibility.Visible;
    }

    private async Task ExactResourceLayoutAsync()
    {
        var server = FilterServer();
        server.MediaResults = Enumerable.Range(1, 24).Select(i => (object)new
        {
            title = i == 13 ? "测试电影" : $"星光旅程 · 第 {i} 部",
            type = "电影",
            media_source = "themoviedb",
            media_id = $"{100 + i}",
            tmdb_id = 100 + i
        }).ToArray();
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true;
        await ConnectMoviePilotAsync(fixture);
        var log = Path.Combine(_options.Paths.LogDirectory, "search-exact.txt");
        await WithProbeFrameAsync(async frame =>
        {
            ThemeHost.Register(frame);
            frame.Background = new SolidColorBrush(ThemeHost.ToColor(ThemeHost.Current.Colors.Window));
            var page = NavigateLibrary(frame, LibraryRequest.Search(fixture.Services));
            await LayoutAtClientSizeAsync(page, 600, 560);
            var input = Get<AutoSuggestBox>(page, "SearchInput");
            var tabs = Get<Segmented>(page, "SourceTabs");
            tabs.SelectedIndex = 1;
            await LayoutAsync(page);
            input.Text = "测试电影";
            Press(Descendants(input).OfType<Button>().Single(b => b.Name == "QueryButton"));
            await UntilAsync(() => page.MoviePilotPanel?.ViewModel.Results.Count == 24);
            var subscriptions = page.MoviePilotPanel!;
            await LayoutAsync(subscriptions);
            var movies = Get<ItemsView>(subscriptions, "Results");
            movies.StartBringItemIntoView(12, new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
            await UntilAsync(() => subscriptions.ScrollOffset > 500);
            await LayoutAsync(page);
            var openName = subscriptions.ViewModel.Results[12].SearchResourcesAutomationName;
            Button? FindOpener() => Descendants(movies).OfType<Button>().FirstOrDefault(b => b.Name == "SearchResources" && b.ActualWidth > 0
                && AutomationProperties.GetName(b) == openName && Bounds(b, movies).Top >= 0 && Bounds(b, movies).Bottom <= movies.ActualHeight + 1);
            await UntilAsync(() => FindOpener() is not null);
            var opener = FindOpener()!;
            Require(opener.Focus(FocusState.Keyboard), "搜索资源按钮未收到键盘焦点");
            await LayoutAsync(page);
            var original = subscriptions.ScrollOffset;
            var anchor = Bounds(opener, page);
            var panel = subscriptions.ResourceOverlay;
            var close = Get<Button>(panel, "CloseButton");
            var search = Get<Button>(panel, "RetrySearch");
            var browser = Get<MoviePilotResourceBrowser>(panel, "ResourceList");
            var header = Get<Grid>(page, "HeaderGrid");
            using var preference = new ProbeMotionScope();
            var topMost = _window!.TopMost;
            try
            {
                _window.TopMost = true;
                await SaveProbeScreenAsync("search-exact-start-screen.png");
                await CaptureExactTransitionAsync("enter", opener);
                await UntilAsync(() => panel.Visibility == Visibility.Visible);
                Require(!server.Paths.Any(p => p.Contains("/search/media/", StringComparison.Ordinal)), "打开面板不应自动提交搜索");
                await SaveProbeScreenAsync("search-exact-ready-screen.png");
                var entryFocus = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), close);
                var top = Bounds(close, page).Top;
                await File.AppendAllTextAsync(log, $"enter motion={HomeMotion.AnimationsEnabled} header={header.Visibility} close={Bounds(close, page)} focus={entryFocus} offset={original} opener={anchor}\n");
                Press(search);
                await UntilAsync(() => browser.ViewModel.Rows.Count == 20);
                await LayoutAsync(browser);
                var fits = await CheckExactResultsAsync(page, panel, browser, log);
                Require(close.Focus(FocusState.Keyboard), "返回键无法获得焦点");
                await CaptureExactTransitionAsync("back", close);
                await UntilAsync(() => panel.Visibility == Visibility.Collapsed);
                await LayoutAsync(page);
                await SaveProbeScreenAsync("search-exact-return-screen.png");
                var restored = ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), opener);
                await File.AppendAllTextAsync(log, $"return header={header.Visibility} focus={restored} offset={subscriptions.ScrollOffset} opener={Bounds(opener, page)} query={input.Text} source={tabs.SelectedIndex}\n");
                Require(fits && top >= 40 && top <= 56, "精确搜索空出原页头或挤掉结果正文");
                Require(entryFocus && restored && Math.Abs(subscriptions.ScrollOffset - original) <= 1 && Bounds(opener, page).Equals(anchor),
                    "进入或返回后键盘焦点和阅读位置未还原");
                Require(tabs.SelectedIndex == 1 && input.Text == "测试电影" && header.Visibility == Visibility.Visible,
                    "返回后查询、页头或来源改变");
            }
            finally
            {
                browser.ClosePopups();
                preference.Restore();
                _window.TopMost = topMost;
            }
        }, restoreWindow: true);
    }

    private async Task<bool> CheckExactResultsAsync(LibraryPage page, MoviePilotResourcePanel panel, MoviePilotResourceBrowser browser, string log)
    {
        var list = Get<ItemsView>(browser, "ResourceList");
        var search = Get<Button>(panel, "RetrySearch");
        var warning = Descendants(panel).OfType<TextBlock>().Single(t => t.Text == panel.ViewModel.RecommendationScopeWarning);
        var toolbar = Get<WrapRow>(browser, "FilterToolbar");
        var fits = true;
        foreach (var selected in new[] { false, true })
        {
            if (selected)
            {
                Press(Get<Button>(browser, "FilterExpander"));
                await UntilAsync(() => browser.AdvancedFilterDialog is { IsLoaded: true });
                var dialog = browser.AdvancedFilterDialog!;
                await LayoutAsync(dialog);
                await SelectAllResourceGroupsAsync(dialog, browser.ViewModel);
                Press(Descendants(dialog).OfType<Button>().Single(b => b.Name == "CloseButton"));
                await UntilAsync(() => browser.AdvancedFilterDialog is null);
            }
            foreach (var (width, height) in new[] { (1040, 800), (360, 560), (600, 560) })
            {
                await LayoutAtClientSizeAsync(page, width, height);
                var state = selected ? "selected" : "all";
                var end = Bounds(search, page).Right;
                var right = Bounds(toolbar, page).Right + ((Border)toolbar.Parent).Padding.Right;
                var viewport = list.ScrollView!.ViewportHeight;
                await File.AppendAllTextAsync(log, $"{state} {width}x{height} actionRight={end} edge={right} warning={Bounds(warning, page)} browser={Bounds(browser, page)} viewport={viewport}\n");
                await SaveProbeScreenAsync($"search-exact-{state}-{width}-{height}-screen.png");
                Require(warning.ActualHeight > 0 && !warning.IsTextTrimmed && Bounds(warning, page).Right <= page.ActualWidth + 1,
                    "精确资源的推荐范围提示消失或被裁切");
                fits &= Math.Abs(end - right) <= 1 && (width < 600 || viewport >= MoviePilotResourceBrowserViewModel.CompactCardHeight)
                    && CheckFirstResourceHeading(list, browser.ViewModel.Rows[0]);
            }
        }
        return fits;
    }

    // 短窗放不下整张卡时，首条资源仍应能从片名和集号辨认，不能只露出一条卡片背景。
    private static bool CheckFirstResourceHeading(ItemsView list, MoviePilotResourceRow row)
    {
        var labels = ResourceCardLabels(FirstResourceCard(list));
        return Visible(row.DisplayTitle) && Visible(row.SeasonEpisode);

        bool Visible(string text)
        {
            var label = labels.Single(t => t.Text == text);
            var box = Bounds(label, list);
            return !label.IsTextTrimmed && box.Top >= -1 && box.Bottom <= list.ScrollView!.ViewportHeight + 1
                && box.Left >= -1 && box.Right <= list.ActualWidth + 1;
        }
    }

    private async Task CaptureExactTransitionAsync(string name, Button trigger)
    {
        var hwnd = _window!.Handle;
        var frames = new List<CompositionPlaybackProbe.MotionScreenFrame>();
        await WaitForDiagnosticsFrameAsync();
        RequireIslandMatchesClient();
        var start = Environment.TickCount64;
        Press(trigger);
        await MotionScreenSampler.RunAsync(() => CompositionPlaybackProbe.CaptureMotionFrame(hwnd, Environment.TickCount64 - start, null),
            (frame, _) => frames.Add(frame), () => Environment.TickCount64 - start, 480, 20, CancellationToken.None);
        Require(frames.Count >= 3 && frames.All(frame => frame.Pixels.Stable), "精确搜索切换时窗口移动或有效帧不足");
        for (var i = 0; i < frames.Count; i++)
            await frames[i].SaveAsync(Path.Combine(_options.Paths.LogDirectory, $"search-exact-{name}-{i:00}-{frames[i].Pixels.At}ms.png"));
    }

    private static ToggleButton[] Choices(FrameworkElement group) => Descendants(group).OfType<ToggleButton>()
        .Where(choice => choice.Name == "SelectChoice").ToArray();
    private static void Toggle(ToggleButton button) => ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(button)
        .GetPattern(PatternInterface.Toggle)).Toggle();
    private static void Press(Button button) => ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(button)
        .GetPattern(PatternInterface.Invoke)).Invoke();

    private async Task MoviePilotSearchCardsAsync()
    {
        using var posters = new SearchPosterServer(await FixtureImageAsync(400, 600));
        var server = new SearchProbeServer
        {
            MediaResults = Enumerable.Range(0, 8).Select(index => (object)new
            {
                title = index == 2 ? "一念永恒：长标题与缺失海报" : "一念永恒",
                media_source = index % 2 == 0 ? "themoviedb" : "douban",
                media_id = index == 7 ? null : (index + 1).ToString(),
                type = "电视剧",
                vote_average = index % 2 == 0 ? 8.8 : 0,
                year = 2026,
                poster_path = index == 2 ? null : posters.Url
            }).ToArray()
        };
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        var panel = new MoviePilotSearchPanel { Margin = new Thickness(24) };
        var resourceView = new MoviePilotResourceBrowser { Margin = new Thickness(24) };
        var browser = new MoviePilotResourceBrowserViewModel();
        var opened = new List<(MoviePilotMedia Media, MoviePilotSubscription? Subscription)>();
        resourceView.Attach(browser);
        panel.Attach(service, fixture.Launcher, (media, subscription) => opened.Add((media, subscription)));
        await panel.SearchAsync("一念永恒");
        _root.Children.Add(panel);
        await LayoutAsync(panel);
        // 初次绑定来源目录会触发 SelectionChanged；等该查询结束再装视觉夹具。
        await UntilAsync(() => !panel.ViewModel.Busy);
        await UntilAsync(() => panel.ViewModel.Results.Count == 8 && panel.ViewModel.Results[0].Poster?.PixelWidth > 0);
        panel.ViewModel.Results[1].State = MoviePilotSubscribeState.Done;
        panel.ViewModel.Results[3].State = MoviePilotSubscribeState.Uncertain;
        // 点卡片=进这部媒体的订阅页（2026-10-28 用户令）；这里没有订阅列表，走的正是媒体页那一支。
        var firstResult = panel.ViewModel.Results[0];
        panel.OpenResult(firstResult);
        Require(!Get<ItemsView>(panel, "Results").IsItemInvokedEnabled
            && opened.Count == 1 && ReferenceEquals(opened[0].Media, firstResult.Media) && opened[0].Subscription is null,
            "点卡片没有打开对应媒体的订阅页");
        Require(Descendants(panel).OfType<Button>().Any(button => button.Name == "OpenMedia"), "卡片缺少独立详情按钮");
        var alien = new MoviePilotResult(firstResult.Media with { MediaId = "999" },
            _ => Task.CompletedTask, _ => Task.CompletedTask);
        panel.OpenResult(alien);
        Require(opened.Count == 1, "不在当前结果集的卡片仍能打开订阅页");
        _root.Children.Remove(panel);
        var rows = Enumerable.Range(0, 12).Select(index => new MoviePilotResourceRow(new MoviePilotResource
        {
            Title = $"The Affair Was Just The Beginning S01E{index + 1:00} 2026 1080p friDay WEB-DL AAC2.0 H.264-MWeb",
            RecognizedTitle = index % 3 == 0 ? "Affairs Not The Only Secret" : "The Affair Was Just The Beginning",
            SiteName = index % 2 == 0 ? "站点甲" : "站点乙",
            Description = "现在不是出轨的问题 / 2026 第1季全集 / 1080p SDR / 中文字幕 / 完整发布描述与长文本换行验证。",
            // 第二季那几条不带 season_episode：季筛选既要认原值，也要覆盖缺字段时回退季号的路径。
            SeasonEpisode = index < 8 ? $"S01 E{index + 1:00}" : null,
            Seasons = [index < 8 ? 1 : 2],
            Episodes = [index + 1],
            Size = 2147483648L + index * 10240000,
            Seeders = 368 - index * 13,
            Peers = index,
            Resolution = index % 2 == 0 ? "1080p" : "2160p",
            VideoCodec = index % 2 == 0 ? "H264" : "H265",
            Edition = "WEB-DL",
            ReleaseGroup = "MWeb",
            WebSource = "friDay",
            ResourceType = "WEB-DL",
            ResourceEffect = "HDR10",
            DownloadFactor = index % 2 == 0 ? 0.5 : 0,
            Labels = ["中字"],
            PublishedAt = DateTimeOffset.UtcNow.AddMonths(-2),
            PageUrl = "https://site.invalid/details",
            TorrentInfo = JsonSerializer.SerializeToElement(new { title = "fixture" })
        }, _ => Task.CompletedTask, _ => { })).ToArray();
        browser.SetResults(rows, autoEpisode: 5);
        Require(browser.Rows.Count == 1 && browser.AdvancedSummary.Contains("E05", StringComparison.Ordinal), "自动集号没有显示在综合筛选摘要");
        browser.SeasonFacet.Choices.Single(choice => choice.Value == "S02").Selected = true;
        Require(browser.SelectedEpisode == MoviePilotResourceBrowserViewModel.AllEpisodes && browser.Rows.Count == 4,
            "切季仍残留自动集号");
        browser.ResetCommand.Execute(null);
        rows[0].State = MoviePilotDownloadState.Uncertain;
        browser.SiteFacet.Choices[0].Selected = true;
        browser.SiteFacet.Choices[1].Selected = true;
        Require(browser.Rows.Count == 12 && browser.ActiveChoices.Count == 2, "同维度多选不是并集");
        browser.VideoFacet.Choices.Single(choice => choice.Value == "H264").Selected = true;
        Require(browser.Rows.Count == 6, "跨维度多选不是交集");
        browser.Text = "不存在的关键词";
        Require(browser.Rows.Count == 0 && browser.NoMatchesVisibility == Visibility.Visible, "零匹配没有空态");
        browser.ResetCommand.Execute(null);
        Require(ReferenceEquals(browser.Rows[0], rows[0]) && rows[0].State == MoviePilotDownloadState.Uncertain, "清除筛选丢失下载状态");
        var restore = ThemeHost.Capture();
        try
        {
            foreach (var width in new[] { 1280, 760, 360 })
            {
                ResizeInspect(width, 860);
                _root.Children.Add(panel);
                await LayoutAsync(panel);
                QuietTooltips(panel);
                var cards = Descendants(panel).OfType<Grid>().Where(grid => grid.Name == "MediaPoster").ToArray();
                Require(cards.Length > 0 && cards.All(card => Math.Abs(card.ActualHeight / card.ActualWidth - 1.5) < 0.02), "海报未保持 2:3");
                var action = Descendants(panel).OfType<Button>().First(button => button.Name == "SearchResources" && button.Visibility == Visibility.Visible);
                Require(action.Focus(FocusState.Keyboard) && AutomationProperties.GetName(action).Contains("搜索资源", StringComparison.Ordinal), "海报操作不能键盘聚焦或缺少名称");
                RequireScrollBarLane(Get<ItemsView>(panel, "Results"), "MediaPoster", $"订阅结果 {width}", requireBar: false);
                await SaveReturnFrameAsync(panel, $"mp-search-posters-{width}-render.png");
                await SaveProbeScreenAsync($"mp-search-posters-{width}-screen.png");
                _root.Children.Remove(panel);
                _root.Children.Add(resourceView);
                await LayoutAsync(resourceView);
                QuietTooltips(resourceView);
                Get<DropDownButton>(resourceView, "SortOrder").Focus(FocusState.Keyboard);
                await Task.Delay(250);
                var resourceCards = Descendants(resourceView).OfType<Grid>().Where(grid => grid.Name == "ResourceCard").ToArray();
                var paintedCards = resourceCards.Where(card => card.ActualWidth > 0 && card.ActualHeight > 0).ToArray();
                Require(paintedCards.Length > 0 && paintedCards.All(card => card.ActualWidth >= 235),
                    $"资源卡宽度不足：window={width}, cards={string.Join(',', resourceCards.Select(card => card.ActualWidth.ToString("0.##")))}");
                RequireScrollBarLane(Get<ItemsView>(resourceView, "ResourceList"), "ResourceCard", $"资源结果 {width}", requireBar: true);
                var toolbar = Get<WrapRow>(resourceView, "FilterToolbar");
                RequireMoviePilotCountBadge(resourceView, "12 个资源");
                foreach (var child in toolbar.Children.OfType<FrameworkElement>().Where(child => child.Visibility == Visibility.Visible))
                {
                    var origin = child.TransformToVisual(toolbar).TransformPoint(default);
                    Require(origin.X >= -1 && origin.X + child.ActualWidth <= toolbar.ActualWidth + 1, "筛选工具栏超出窗口");
                }
                await SaveReturnFrameAsync(resourceView, $"mp-search-resources-{width}-render.png");
                await SaveProbeScreenAsync($"mp-search-resources-{width}-screen.png");
                await MoviePilotResourceSortMenuAsync(resourceView, browser, rows, width);
                var filterDialog = resourceView.OpenAdvancedFilters();
                await LayoutAsync(filterDialog);
                await SaveProbeScreenAsync($"mp-search-filters-{width}-screen.png", PopupContaining(filterDialog));
                filterDialog.Hide();
                resourceView.ClosePopups();
                await Task.Delay(250);
                _root.Children.Remove(resourceView);
            }
            ResizeInspect(1280, 900);
            _root.Children.Add(resourceView);
            foreach (var theme in UiThemes.All)
            {
                ThemeHost.Apply(theme.Id);
                await LayoutAsync(resourceView);
                QuietTooltips(resourceView);
                await SaveProbeScreenAsync($"mp-search-resources-{theme.Id}-screen.png");
            }
            var countLabel = Get<TextBlock>(resourceView, "ResultCountLabel");
            browser.VideoFacet.Choices.Single(choice => choice.Value == "H264").Selected = true;
            await LayoutAsync(resourceView);
            Require(countLabel.Text == "6 / 12 个资源", "筛选后的资源计数未同步到徽标");
            browser.Text = "不存在的关键词";
            await LayoutAsync(resourceView);
            Require(countLabel.Text == "0 / 12 个资源", "零匹配时的资源计数未同步到徽标");
            browser.ResetCommand.Execute(null);
            await LayoutAsync(resourceView);
            Require(countLabel.Text == "12 个资源", "清除条件时未恢复完整计数");
            browser.SetResults([new MoviePilotResourceRow(new MoviePilotResource { Title = "无元数据资源", TorrentInfo = JsonSerializer.SerializeToElement(new { }) }, _ => Task.CompletedTask)]);
            await LayoutAsync(resourceView);
            Require(Get<MoviePilotResourceFacetPicker>(resourceView, "VideoFilter").Visibility == Visibility.Collapsed &&
                Get<MoviePilotResourceFacetPicker>(resourceView, "SeasonFilter").Visibility == Visibility.Collapsed,
                "无元数据筛选仍占据工具栏");
        }
        finally
        {
            panel.Release();
            resourceView.ClosePopups();
            _root.Children.Remove(panel);
            _root.Children.Remove(resourceView);
            restore();
            ResizeInspect(1420, 980);
        }

        static void RequireScrollBarLane(ItemsView list, string cardName, string label, bool requireBar)
        {
            // 滚动条是 Framework 模板里的覆盖层：它贴右还不够，卡片也不能伸到它底下
            //（2026-10-28 用户令「资源搜索页面的滚动条要靠右，别跟卡片重叠」）。这里量的就是
            // 两者在同一个坐标系里的右缘／左缘，宽度档每次重排后都要成立。
            var scroll = list.ScrollView;
            Require(scroll is not null, $"{label}：取不到 ItemsView 的 ScrollView");
            var bar = Descendants(scroll!).OfType<ScrollBar>()
                .FirstOrDefault(candidate => candidate.Orientation == Orientation.Vertical && candidate.ActualWidth > 0);
            // 海报间距固定、条数少时这一档可能根本不滚（没有滚动条可量）；资源卡是拉伸铺满的，
            // 调用方用 requireBar 把「这一档必须有滚动条」钉死。
            if (bar is null && !requireBar) return;
            Require(bar is not null, $"{label}：找不到竖向滚动条");
            var barBox = bar!.TransformToVisual(list)
                .TransformBounds(new Windows.Foundation.Rect(0, 0, bar.ActualWidth, bar.ActualHeight));
            Require(barBox.Right >= list.ActualWidth - 2,
                $"{label}：滚动条没有贴右（右缘 {barBox.Right:0.#}，容器 {list.ActualWidth:0.#}）");
            var cards = Descendants(scroll!).OfType<FrameworkElement>()
                .Where(element => element.Name == cardName && element.ActualWidth > 0).ToArray();
            Require(cards.Length > 0, $"{label}：没有可量的卡片");
            var cardRight = cards.Max(card => card.TransformToVisual(list)
                .TransformBounds(new Windows.Foundation.Rect(0, 0, card.ActualWidth, card.ActualHeight)).Right);
            Require(cardRight <= barBox.Left + 0.5,
                $"{label}：卡片伸进滚动条（卡片右缘 {cardRight:0.#}，滚动条左缘 {barBox.Left:0.#}）");
        }

        static void QuietTooltips(DependencyObject view)
        {
            // 物理鼠标停在旧卡片位置时，重排会自动打开提示并挡住实屏采样点。
            // 只在匿名截图夹具中去掉提示，不移动用户指针，也不改产品提示或采样保护。
            foreach (var element in Descendants(view).OfType<FrameworkElement>())
                ToolTipService.SetToolTip(element, null);
        }
    }

    private static void RequireMoviePilotCountBadge(MoviePilotResourceBrowser resourceView, string expectedCount)
    {
        var badge = Get<Border>(resourceView, "ResultCountBadge");
        var count = Get<TextBlock>(resourceView, "ResultCountLabel");
        var icon = Get<FontIcon>(resourceView, "ResultCountIcon");
        Require(badge.CornerRadius == (CornerRadius)Application.Current.Resources["EgPill28CornerRadius"],
            "资源计数徽标未使用共享圆角");
        Require(icon.Glyph == "\uE721" && icon.ActualWidth > 0 && AutomationProperties.GetAccessibilityView(icon) == AccessibilityView.Raw,
            "资源计数徽标的放大镜未布局或进入读屏内容");
        Require(count.Text == expectedCount && FrameworkElementAutomationPeer.CreatePeerForElement(count)?.GetName() == expectedCount,
            $"资源计数徽标的文字或可读名称错误：期望 {expectedCount}，看到 {count.Text}");
    }

    /// <summary>BitmapImage 使用平台 HTTP；只在回环上提供一张匿名 PNG，不经过真实服务或外网。</summary>
    private sealed class SearchPosterServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _worker;
        internal string Url { get; }
        internal TaskCompletionSource<bool> Requested { get; } = Pending<bool>();
        internal TaskCompletionSource<bool> Release { get; } = Pending<bool>();
        internal SearchPosterServer(byte[] png, bool hold = false, bool fail = false)
        {
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/poster.png";
            if (!hold) Release.TrySetResult(true);
            _worker = ServeAsync(png, fail);
        }
        private async Task ServeAsync(byte[] png, bool fail)
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                    var request = await reader.ReadLineAsync(_stop.Token);
                    while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 }) { }
                    var valid = request == "GET /poster.png HTTP/1.1";
                    if (valid) Requested.TrySetResult(true);
                    await Release.Task.WaitAsync(_stop.Token);
                    var header = valid && !fail ? $"HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: {png.Length}\r\nConnection: close\r\n\r\n"
                        : "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(header), _stop.Token);
                    if (valid && !fail) await stream.WriteAsync(png, _stop.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (SocketException) when (_stop.IsCancellationRequested) { }
        }
        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            _ = _worker.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
        }
    }
}
