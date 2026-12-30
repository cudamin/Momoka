using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Momoka.AniBt;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Media;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private Task PosterContrastSearchAsync() => InPosterThemesAsync(async tag =>
    {
        await LayoutAtClientSizeAsync(_root, 1120, 860);
        await CheckMediaBadgesAsync(tag);
    });

    private Task PosterContrastCardsAsync()
    {
        // 原应用字典已被 Apply 改写。在独立字典读取 XAML 初始化值，并与应用原地换色后的值逐项比对。
        var fresh = new ResourceDictionary { Source = new Uri("ms-appx:///Theme/Palette.xaml") };
        var log = Path.Combine(_options.Paths.LogDirectory, "palette-initial.txt");
        var readings = new List<(string Theme, string Key, Windows.UI.Color Color)>();
        var aliases = new[] { ("EgOnScrimBrush", "EgMediaCaptionForegroundBrush"),
            ("EgOnScrimDimBrush", "EgMediaCaptionSecondaryBrush") };
        var aliasLog = Path.Combine(_options.Paths.LogDirectory, "palette-alias.txt");
        var appPalette = Application.Current.Resources.MergedDictionaries.Single(d =>
            d.Source?.ToString().EndsWith("Palette.xaml", StringComparison.OrdinalIgnoreCase) is true);
        foreach (var name in new[] { "Dark", "Light" })
        {
            InspectAliases(fresh, name, "initial");
            var entries = (ResourceDictionary)fresh.ThemeDictionaries[name];
            foreach (var key in new[] { "EgMediaScrimBrush", "EgMediaRatingForegroundBrush", "EgMediaInfoBrush",
                "EgMediaAccentBrush", "EgMediaDangerBrush", "EgMediaWarningBrush", "EgTextOnWarningBrush",
                "EgPosterWatchedBrush", "EgPosterFavoriteBrush" })
            {
                readings.Add((name, key, ((SolidColorBrush)entries[key]).Color));
            }
        }
        File.WriteAllLines(log, readings.Select(r => $"{r.Theme} {r.Key} #{r.Color.A:X2}{r.Color.R:X2}{r.Color.G:X2}{r.Color.B:X2}"));
        return InPosterThemesAsync(async tag =>
        {
            if (tag is "dark" or "light")
            {
                var name = tag == "dark" ? "Dark" : "Light";
                InspectAliases(appPalette, name, "applied");
                foreach (var (theme, key, color) in readings)
                    if (theme == name) Require(ThemeHost.ColorOf(name, key) == color, $"媒体画刷首帧与换色后不符 {name} {key}");
            }
            await LayoutAtClientSizeAsync(_root, 1120, 900);
            using var server = new MoviePilotJourneyServer();
            using var fixture = await CreateFixture(server).SelectDefaultAsync();
            await CheckPosterScrimsAsync(tag, fixture);
        });

        void InspectAliases(ResourceDictionary palette, string theme, string step)
        {
            var entries = (ResourceDictionary)palette.ThemeDictionaries[theme];
            foreach (var (key, role) in aliases)
            {
                var primary = (SolidColorBrush)palette[key];
                var alias = (SolidColorBrush)entries[role];
                var same = ReferenceEquals(primary, alias);
                var expected = role == "EgMediaCaptionForegroundBrush" ? "#FFFFFFFF" : "#FFC9D0D9";
                var top = Hex(primary.Color);
                var value = Hex(alias.Color);
                var line = $"{step} {theme} {key} {top} {role} {value} shared={same}";
                File.AppendAllText(aliasLog, line + Environment.NewLine);
                Require(same && top == expected && value == expected, line);
            }
            static string Hex(Windows.UI.Color color) => $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
        }
    }

    // 不重建可见容器。从同一个深色成功态出发，先只改主题，再只改浅色强调色。
    private async Task CheckLiveWallThemesAsync()
    {
        var pixels = new byte[120 * 180 * 4];
        Array.Fill(pixels, byte.MaxValue);
        var image = await PosterLoader.DecodeAsync(await EncodeFixturePngAsync(pixels, 120, 180), 170)
            ?? throw new InvalidOperationException("订阅墙换色样图未解码");
        var english = Localization.UiText.Language == Configuration.UiLanguages.English;
        var original = Card(31, "冬日列车", "completed");
        var current = Card(32, "夏日列车", "failed");
        var view = new MoviePilotSubscriptionWallCard
        {
            Card = original,
            Width = 400,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var panel = Get<Grid>(view, "Root");
        var label = Get<TextBlock>(view, "CardState");
        var title = Get<TextBlock>(view, "CardTitle");
        var mark = Get<FontIcon>(view, "SubmittedMark");
        var badge = Get<Border>(view, "BestVersionBadge");
        var bolt = (FontIcon)badge.Child;
        var restore = ThemeHost.Capture();
        var requested = _root.RequestedTheme;
        var retiredEvents = 0;
        var staleWrites = 0;
        _root.Children.Add(view);
        try
        {
            await ReadAsync("dark", original, true);
            Apply(false, "");
            await ReadAsync("light", original, false);
            Apply(false, "#0000FF");
            await ReadAsync("blue", original, false, blue: true);
            Apply(false, "");
            await ReadAsync("light-reset", original, false);
            Apply(true, "");
            await ReadAsync("dark-reset", original, true);

            view.Card = current;
            await ReadAsync("rebound", current, true, failed: true);
            // 旧卡先搜索、再完成。即使错误写入在同一布局周期内又被纠正，也要留下回执。
            var textWatch = label.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => staleWrites++);
            var markWatch = mark.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => staleWrites++);
            original.PropertyChanged += OnRetired;
            try
            {
                Update(original, "searching");
                Require(original.ExecutionText == (english ? "Searching" : "搜索中") && retiredEvents == 1, "旧卡没有发出搜索中通知");
                await ReadAsync("retired-search", current, true, failed: true);
                Update(original, "completed");
                Require(original.ExecutionText == (english ? "Added" : "已添加下载") && retiredEvents == 2, "旧卡没有发出已添加下载通知");
                await ReadAsync("retired-success", current, true, failed: true);
            }
            finally
            {
                original.PropertyChanged -= OnRetired;
                label.UnregisterPropertyChangedCallback(TextBlock.TextProperty, textWatch);
                mark.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, markWatch);
            }
            Update(current, "completed");
            await ReadAsync("current-success", current, true);
        }
        finally
        {
            _root.Children.Remove(view);
            restore();
            _root.RequestedTheme = requested;
            await LayoutAsync(_root);
        }

        void OnRetired(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (ReferenceEquals(sender, original) && args.PropertyName == nameof(MoviePilotSubscriptionCard.ExecutionTone)) retiredEvents++;
        }

        void Apply(bool dark, string accent)
        {
            ThemeHost.Apply(new Momoka.Configuration.UiSettings
            {
                AppearanceMode = dark ? Momoka.Theming.UiThemes.ModeDark : Momoka.Theming.UiThemes.ModeLight,
                Appearance = new() { Shared = new() { Accent = accent } },
                TransparencyEffects = ThemeHost.TransparencyEnabled
            });
            _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        }

        MoviePilotSubscriptionCard Card(int id, string name, string state)
        {
            var card = new MoviePilotSubscriptionCard(new MoviePilotSubscription
            {
                Id = id,
                Media = new MoviePilotMedia { Title = name, Type = "电视剧", Year = 2026 },
                Data = Data(state)
            })
            { Backdrop = image, Poster = image };
            card.RefreshExecution(DateTimeOffset.UtcNow);
            return card;
        }

        static JsonElement Data(string state) => JsonSerializer.SerializeToElement(new
        {
            state = "R",
            total_episode = 12,
            lack_episode = 5,
            completed_episode = 3,
            best_version = 1,
            execution_status = new
            {
                state,
                phase = state,
                source = "manual",
                submitted_count = state == "completed" ? 1 : 0,
                updated_at = DateTimeOffset.UtcNow.ToString("O")
            }
        });

        static void Update(MoviePilotSubscriptionCard card, string state)
        {
            card.Update(card.Subscription with { Data = Data(state) });
            card.RefreshExecution(DateTimeOffset.UtcNow);
        }

        async Task ReadAsync(string step, MoviePilotSubscriptionCard card, bool dark, bool blue = false, bool failed = false)
        {
            await LayoutAsync(view);
            var handle = _window!.Handle;
            var before = Interop.Native.GetForegroundWindow() == handle;
            var file = $"wall-live-{step}-screen.png";
            await SaveProbeScreenAsync(file);
            var after = Interop.Native.GetForegroundWindow() == handle;
            var display = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(handle),
                Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
            // 对照值独立于 ThemeHost 和实际样式。纯蓝在白图暗罩上首次达到 4.8 的灰阶分量为 203。
            var accent = dark ? "#FF6EE7C5" : blue ? "#FFCBCBFF" : "#FFBCD6BE";
            var ink = Hex(label.Foreground);
            var tick = Hex(mark.Foreground);
            var warning = Hex(badge.Background);
            var lightning = Hex(bolt.Foreground);
            var scrim = Hex(((Border)panel.Children[1]).Background);
            var effective = ThemeHost.Current.Colors.Accent.ToRgbHex();
            var same = ReferenceEquals(view.Card, card) && ReferenceEquals(label, Get<TextBlock>(view, "CardState"))
                && ReferenceEquals(mark, Get<FontIcon>(view, "SubmittedMark")) && ReferenceEquals(badge, Get<Border>(view, "BestVersionBadge"));
            var shown = PanelVisible(mark);
            var line = JsonSerializer.Serialize(new
            {
                step,
                file,
                before,
                after,
                primary = display.IsPrimary,
                scale = _root.XamlRoot.RasterizationScale,
                same,
                id = view.Card?.Subscription.Id,
                title = title.Text,
                text = label.Text,
                shown,
                ink,
                tick,
                warning,
                lightning,
                scrim,
                theme = view.ActualTheme.ToString(),
                effective,
                retiredEvents,
                staleWrites,
                panel = Box(panel),
                label = Box(label),
                mark = shown ? Box(mark) : null,
                badge = Box(badge),
                bolt = Box(bolt)
            });
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "wall-live.jsonl"), line + Environment.NewLine);
            Require(same && staleWrites == 0 && view.IsLoaded && PanelVisible(title) && PanelVisible(label) && !label.IsTextTrimmed
                && PanelVisible(badge) && PanelVisible(bolt) && ReferenceEquals(card.Backdrop, image)
                && title.Text == (ReferenceEquals(card, original) ? "冬日列车" : "夏日列车")
                && view.ActualTheme == (dark ? ElementTheme.Dark : ElementTheme.Light)
                && effective == (dark ? "#6EE7C5" : blue ? "#0000FF" : "#2E7D32")
                && card.ExecutionTone == (failed ? MoviePilotExecutionTone.Error : MoviePilotExecutionTone.Success)
                && label.Text == (failed ? (english ? "Failed" : "搜索失败") : (english ? "Added" : "已添加下载")) && shown == !failed
                && ink == (failed ? "#FFF6C3C0" : accent) && (!shown || tick == accent) && scrim == "#B40C0E11"
                && warning == (dark ? "#FFE3B341" : "#FF8A6100") && lightning == (dark ? "#FF161616" : "#FFFFFFFF"), line);
        }

        static string Hex(Brush? brush)
        {
            var color = BrushColor(brush);
            return $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
        }

        double[] Box(FrameworkElement element)
        {
            var box = Bounds(element, _root);
            Require(box.X >= 0 && box.Y >= 0 && box.Width > 0 && box.Height > 0 && box.Right <= _root.ActualWidth + 1
                && box.Bottom <= _root.ActualHeight + 1, $"订阅墙换色时 {element.Name} 超出取证画面");
            return [box.X, box.Y, box.Width, box.Height];
        }
    }

    private Task FnNasEpisodeTabsAsync() => InPosterThemesAsync(async tag =>
    {
        await LayoutAtClientSizeAsync(_root, 1312, 854);
        await CheckEpisodeTabsAsync(tag);
    });

    private Task PosterResourcesAsync() => InPosterThemesAsync(async tag =>
    {
        await LayoutAtClientSizeAsync(_root, 1120, 860);
        using var server = new MoviePilotJourneyServer();
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        var rows = new[] { Source("站点甲", 1), Source("站点乙", 2), Source("站点丙", 3) };
        var browser = new MoviePilotResourceBrowserViewModel();
        browser.SetResults(rows);
        await CheckPosterFacetsAsync(tag, browser);
        var filter = new MoviePilotResourceFilterDialog(browser);
        await PosterSampleAsync(tag, filter, inspect: async () =>
        {
            RequireRecordCards(Get<ItemsRepeater>(filter, "DialogFacetGroups"));
            var option = Get<ToggleButton>(filter, "SeededFilter");
            option.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            TogglePosterOption(option);
            await LayoutAsync(option);
            Require(option.IsChecked == true && browser.SeededOnly, "做种筛选未同步到结果页");
            RequirePanelChoice(option, tag);
            await SaveProbeScreenAsync($"poster-{tag}-resource-choice.png", PopupContaining(filter));
            // 只切换真控件的原生状态，不移动系统指针，结束后回到普通选中态。
            foreach (var state in new[] { "CheckedPointerOver", "CheckedPressed", "Checked" })
            {
                Require(VisualStateManager.GoToState(option, state, false), $"做种选项缺少 {state}");
                await LayoutAsync(option);
                RequirePanelChoice(option, tag, state);
            }
            await CheckFilterActionsAsync(tag, filter);
        });
        var more = new MoviePilotMoreSourcesDialog(rows);
        await PosterSampleAsync(tag, more, inspect: () =>
        {
            RequirePromotionBadge(more, rows[0], tag);
            var list = Get<ListView>(more, "SourceList");
            var row = (ListViewItem)list.ContainerFromIndex(0);
            var link = PanelPart<Button>(row, "OpenSourcePage");
            var unavailable = PanelPart<Button>((ListViewItem)list.ContainerFromIndex(1), "OpenSourcePage");
            Require(PanelVisible(link) && link.IsEnabled && ReferenceEquals(link.Command, rows[0].OpenDetailsCommand)
                && new ButtonAutomationPeer(link).GetName() == rows[0].DetailsAutomationName
                && !PanelVisible(unavailable) && unavailable.Visibility == Visibility.Collapsed, "其他来源的站点详情入口与可用性不符");
            RequirePanelIcon(link);
            var text = Descendants(row).OfType<TextBlock>().Where(PanelVisible).ToArray();
            var expected = BrushColor(tag.StartsWith("hc-", StringComparison.Ordinal) ? row.Foreground : PanelToken<Brush>("EgAccentBrush"));
            var initial = PanelPart<TextBlock>(row, "Initial");
            Require(PanelVisible(initial) && initial.Text == rows[0].SiteInitial && BrushColor(initial.Foreground) == expected,
                $"{tag} 其他来源无图标时首字使用 {BrushColor(initial.Foreground)}，应为 {expected}");
            var metrics = text.Where(t => t.Text == rows[0].SizeText || t.Text == rows[0].Seeders).ToArray();
            Require(metrics.Length == 2 && metrics.All(t => BrushColor(t.Foreground) == expected),
                $"{tag} 其他来源的体积与做种数缺少对应前景 {expected}");
            return Task.CompletedTask;
        });
        var picker = new MoviePilotSitePickerViewModel();
        picker.Attach(service);
        try
        {
            var sites = new MoviePilotSiteDialog(picker, false);
            var startingSelection = picker.Summary;
            await PosterSampleAsync(tag, sites, ready: () => UntilAsync(() => !sites.ViewModel.Busy && sites.ViewModel.Sites.Count >= 2), inspect: async () =>
            {
                var site = Descendants(sites.SiteGrid).OfType<ToggleButton>().First(button => button.Name == "SelectSite" && !button.IsChecked.GetValueOrDefault());
                TogglePosterOption(site);
                await UntilAsync(() => site.IsChecked == true && !sites.ViewModel.UseDefault && sites.ViewModel.SelectedCount > 0);
                await LayoutAsync(site);
                RequirePanelChoice(site, tag);
                var label = ((Grid)site.Content).Children.OfType<TextBlock>().Single(PanelVisible);
                Require(label.Text == AutomationProperties.GetName(site), "选中卡片的站名与可访问名称不一致");
                await SaveProbeScreenAsync($"poster-{tag}-site-selected.png", PopupContaining(sites));
            });
            Require(picker.Summary == startingSelection, "取消站点草稿改动了搜索偏好");
        }
        finally { picker.Cancel(); }
        await PosterCommandAsync(tag, "MoviePilotDownloadDialog", () => MoviePilotDownloadDialog.ShowAsync(_root, service, rows[0].Resource, default),
            async dialog =>
            {
                var download = (MoviePilotDownloadDialog)dialog;
                await UntilAsync(() => !download.ViewModel.Busy && download.ViewModel.CanSubmit);
                Require(!download.ViewModel.NoticeOpen && Get<ComboBox>(download, "DownloadClient").Items.Contains("PT")
                    && Get<ComboBox>(download, "DownloadPath").Items.Contains("local:/downloads/series"), "下载窗没有取得当前连接的下载器和目录");
                await LayoutAsync(download);
                RequireDownloadCounts(download);
                await SaveProbeScreenAsync($"poster-{tag}-download-options.png", PopupContaining(download));
                RequirePosterControls(download, $"{tag}-download-options", tag.StartsWith("hc-", StringComparison.Ordinal));
                InvokeButton(Get<Button>(download, "ToggleDownloadAdvanced"));
                await UntilAsync(() => PanelVisible(Get<TextBox>(download, "DownloadMediaId"))
                    && !download.ViewModel.Busy && download.ViewModel.Sources.Count > 0);
                await RequireChevronAsync(Get<Button>(download, "ToggleDownloadAdvanced"), true);
                InvokeButton(Get<Button>(download, "SearchDownloadMedia"));
                await UntilAsync(() => PanelVisible(Get<TextBox>(download, "DownloadSearchText")));
                Require(!download.ViewModel.NoticeOpen, "展开高级选项时读取媒体来源失败");
            }, dialog => CheckDownloadMatchesAsync(tag, (MoviePilotDownloadDialog)dialog));
        Require(server.Requests.Any(path => path.StartsWith("GET /api/v1/media/search?", StringComparison.Ordinal))
            && !server.Requests.Any(path => path.StartsWith("POST /api/v1/download", StringComparison.Ordinal)),
            "下载匹配未实际搜索，或查看匹配时提交了下载");
        string? result = "未关闭";
        await PosterCommandAsync(tag, "MoviePilotSubtitlePathDialog", async () =>
        {
            result = await MoviePilotSubtitlePathDialog.ShowAsync(_root, service, ["/offline/subtitles", "/offline/other"], default);
        }, async dialog =>
        {
            var choice = (ComboBox)dialog.Content;
            Require(choice.IsEditable && choice.Items.Count == 2, "字幕保存位置没有同时提供手输与选项");
            choice.SelectedIndex = 1;
            await LayoutAsync(choice);
            try { await RequireEditablePathAsync(choice, tag); }
            catch (Exception error) when (error is InvalidOperationException or TimeoutException)
            {
                await SaveProbeScreenAsync($"editable-{tag}-failure.png", PopupContaining(dialog));
                throw;
            }
        });
        Require(result is null && server.Subscriptions.Writes.Count == 0, "取消保存路径仍然提交了修改");

        MoviePilotResourceRow Source(string site, int id) => new(new MoviePilotResource
        {
            ConnectionStamp = service.ConnectionStamp,
            Title = "夏日列车.S01E01.1080p",
            SiteId = id,
            SiteName = site,
            SeasonEpisode = "S01 E01",
            DownloadFactor = id == 1 ? 0 : 1,
            Size = 2147483648,
            Seeders = 12,
            Resolution = "1080p",
            ResourceType = "WEB-DL",
            PageUrl = id == 1 ? "https://example.invalid/demo" : null,
            TorrentInfo = JsonSerializer.SerializeToElement(new { title = "anonymous fixture" })
        }, _ => throw NoPosterWrite(), openDetails: _ => throw NoPosterWrite());
    });

    private async Task CheckDownloadMatchesAsync(string tag, MoviePilotDownloadDialog dialog)
    {
        var model = dialog.ViewModel;
        Get<ComboBox>(dialog, "DownloadMediaSource").SelectedItem = model.Sources.Single(source => source.Id == "themoviedb");
        Get<TextBox>(dialog, "DownloadSearchText").Text = "漫长的旅途";
        var submit = Get<Button>(dialog, "SubmitDownloadSearch");
        await UntilAsync(() => submit.IsEnabled && model.SearchText == "漫长的旅途");
        InvokeButton(submit);
        var list = Get<ListView>(dialog, "DownloadMediaMatches");
        await UntilAsync(() => !model.Busy && model.Matches.Count > 0 && list.ContainerFromIndex(0) is ListViewItem);
        await LayoutAsync(dialog);
        var scroll = Get<ScrollViewer>(dialog, "DownloadScroll");
        await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
        await LayoutAsync(list);
        Require(!model.NoticeOpen && model.Matches[0].MediaId == "4" && list.Items.Count == model.Matches.Count
            && list.ItemContainerStyle == PanelToken<Style>("EgPanelListItemStyle") && list.IsItemClickEnabled,
            "下载匹配结果缺少预期的作品或行操作");
        var row = (ListViewItem)list.ContainerFromIndex(0);
        var bounds = Bounds(row, scroll);
        var labels = Descendants(row).OfType<TextBlock>().Where(PanelVisible).ToArray();
        Require(bounds.Y >= -1 && bounds.Bottom <= scroll.ViewportHeight + 1 && bounds.X >= -1
            && bounds.Right <= scroll.ActualWidth - scroll.Padding.Right - list.Padding.Right + 1
            && labels.Length == 2 && labels[0].Text == model.Matches[0].Display && labels[1].Text == model.Matches[0].Confirmation
            && labels[0].Opacity == 1 && labels[1].Opacity == (tag.StartsWith("hc-", StringComparison.Ordinal) ? 1 : (double)0.72f)
            && (labels.All(label => BrushColor(label.Foreground) == BrushColor(row.Foreground))
                || labels.All(label => BrushColor(label.Foreground) == BrushColor(PanelPart<ListViewItemPresenter>(row, "Root").PointerOverForeground))),
            $"{tag} 下载候选的片名、编号或前景不符，或行超出滚动区域 {bounds}");
        RequirePosterControls(dialog, $"{tag}-download-matches", tag.StartsWith("hc-", StringComparison.Ordinal));
        await SaveProbeScreenAsync($"poster-{tag}-download-matches.png", PopupContaining(dialog));
    }

    private static void RequirePromotionBadge(FrameworkElement container, MoviePilotResourceRow free, string tag)
    {
        var label = Descendants(container).OfType<TextBlock>().FirstOrDefault(t => PanelVisible(t) && t.Text == free.PromotionBadge);
        var fill = BrushColor(PanelToken<Brush>(tag.StartsWith("hc-", StringComparison.Ordinal) ? "EgAccentBrush" : "EgWarningBrush"));
        Require(free.PromotionBadge.Length > 0 && label?.Parent is Border badge && BrushColor(badge.Background) == fill
            && BrushColor(label.Foreground) == BrushColor(PanelToken<Brush>("EgTextOnAccentBrush")) && BrushColor(label.Foreground) != fill,
            $"{tag} {container.GetType().Name} 优惠角标缺少可辨前景，期望底色 {fill}，实际 {label?.Text}");
        var seasons = Descendants(container).OfType<TextBlock>().Where(t => PanelVisible(t) && t.Text == free.SeasonEpisode).ToArray();
        var seasonInk = BrushColor(PanelAccentText(tag, selected: false));
        var seasonFill = BrushColor(PanelToken<Brush>("EgAccentSoftBrush"));
        Require(free.SeasonEpisode.Length > 0 && seasons.Length > 0 && seasons.All(t => t.Parent is Border frame
                && frame.CornerRadius == PanelToken<CornerRadius>("EgResourceTagCornerRadius")
                && BrushColor(frame.Background) == seasonFill && BrushColor(t.Foreground) == seasonInk && seasonInk != seasonFill),
            $"{tag} {container.GetType().Name} 季集标签应使用小圆角、{seasonFill} 底色和 {seasonInk} 文字，实际有 {seasons.Length} 个标签");
    }

    private static void RequireResourceTag(FrameworkElement view, string value, string key)
    {
        var labels = Descendants(view).OfType<TextBlock>().Where(t => t.Text == value && PanelVisible(t)).ToArray();
        var ink = BrushColor(PanelToken<Brush>(key));
        var fill = BrushColor(PanelToken<Brush>("EgSurfaceAltBrush"));
        Require(value.Length > 0 && labels.Length > 0 && ink != fill && labels.All(label => label.Parent is Border badge
            && BrushColor(label.Foreground) == ink && BrushColor(badge.Background) == fill
            && badge.CornerRadius == PanelToken<CornerRadius>("EgResourceTagCornerRadius")), $"{value} 标签的文字色或表面不符");
    }

    private static Brush PanelAccentText(string tag, bool selected) => PanelToken<Brush>(
        tag.StartsWith("hc-", StringComparison.Ordinal) ? selected ? "EgTextOnAccentBrush" : "EgTextBrush"
            : ThemeHost.Current.IsDark ? "EgAccentBrush" : "EgAccentHoverBrush");

    private static void TogglePosterOption(ToggleButton option) =>
        ((IToggleProvider)new ToggleButtonAutomationPeer(option).GetPattern(PatternInterface.Toggle)).Toggle();

    private async Task CheckFilterActionsAsync(string tag, MoviePilotResourceFilterDialog filter)
    {
        // 保留“仅有做种”，从站点组清除一个条件时，总清除键应继续可用。
        var browser = filter.ViewModel;
        var scroll = Get<ScrollViewer>(filter, "AdvancedFilterScroll");
        await ScrollProbeAsync(scroll, 0);
        var groups = Get<ItemsRepeater>(filter, "DialogFacetGroups");
        await LayoutAsync(groups);
        var index = browser.DialogFacets.IndexOf(browser.SiteFacet);
        Require(index >= 0, "综合筛选没有站点分组");
        var card = groups.TryGetElement(index) ?? throw new InvalidOperationException("站点分组没有呈现");
        var choice = PanelPart<ToggleButton>(card, "SelectChoice");
        var clear = PanelPart<Button>(card, "ClearGroup");
        var reset = Get<Button>(filter, "ResetAdvancedFilters");
        var seeded = Get<ToggleButton>(filter, "SeededFilter");
        Require(PanelVisible(choice) && clear.Visibility == Visibility.Collapsed && PanelVisible(reset), "站点选择前的清除入口不符");
        TogglePosterOption(choice);
        await UntilAsync(() => PanelVisible(clear) && browser.VisibleRows.Count == 1);
        await LayoutAsync(filter);
        RequirePanelChoice(choice, tag);
        Require(browser.SiteFacet.Selected.Count == 1 && browser.SiteFacet.Selected[0] == browser.VisibleRows[0].Resource.SiteName,
            "站点选中后未只保留该来源");
        var style = PanelToken<Style>("EgPanelDangerLinkStyle");
        Require(clear.Style == style && reset.Style == style && clear.IsEnabled && reset.IsEnabled && PanelVisible(reset),
            "分组清除和清除全部必须同时呈现为可用的危险链接");
        var bounds = Bounds(clear, scroll);
        Require(bounds.X >= -1 && bounds.Right <= scroll.ActualWidth - scroll.Padding.Right + 1
            && bounds.Y >= -1 && bounds.Bottom <= scroll.ViewportHeight + 1, $"站点清除入口越出视口或侵入滚动区 {bounds}");
        RequirePosterControls(filter, $"filter-actions-{tag}", tag.StartsWith("hc-", StringComparison.Ordinal));
        await SaveProbeScreenAsync($"filter-{tag}-site-clear.png", PopupContaining(filter));

        InvokeButton(clear);
        await UntilAsync(() => clear.Visibility == Visibility.Collapsed && browser.VisibleRows.Count == 3);
        Require(choice.IsChecked == false && browser.SiteFacet.Selected.Count == 0 && seeded.IsChecked == true
            && browser.SeededOnly && PanelVisible(reset) && reset.IsEnabled, "分组清除未只移除站点条件");
        TogglePosterOption(choice);
        await UntilAsync(() => PanelVisible(clear) && browser.VisibleRows.Count == 1);
        InvokeButton(reset);
        await UntilAsync(() => reset.Visibility == Visibility.Collapsed && clear.Visibility == Visibility.Collapsed);
        Require(choice.IsChecked == false && seeded.IsChecked == false && !browser.SeededOnly
            && browser.ActiveChoices.Count == 0 && browser.VisibleRows.Count == 3, "清除全部未恢复站点、做种和三条来源");
    }

    private async Task CheckPosterFacetsAsync(string tag, MoviePilotResourceBrowserViewModel browser)
    {
        var view = new MoviePilotResourceBrowser { Margin = new Thickness(32, 80, 32, 32) };
        ApplyPosterContrast(view, tag);
        view.Attach(browser);
        _root.Children.Add(view);
        try
        {
            await UntilAsync(() => PanelItemsReady(view, "ResourceList"));
            await LayoutAsync(view);
            var free = browser.VisibleRows.First(row => row.PromotionBadge.Length > 0);
            RequirePromotionBadge(view, free, tag);
            RequireResourceTag(view, free.Resolution, "EgPanelInfoTextBrush");
            RequireResourceTag(view, free.ResourceType, "EgPanelDangerTextBrush");
            var sites = Get<MoviePilotResourceFacetPicker>(view, "SiteFilter");
            var flyout = Get<Flyout>(sites, "ChoicesFlyout");
            var body = (FrameworkElement)flyout.Content;
            ApplyPosterContrast(body, tag);
            var highContrast = tag.StartsWith("hc-", StringComparison.Ordinal);
            RequirePosterControls(view, $"{tag}-browser", highContrast);
            var facet = Get<DropDownButton>(sites, "OpenFacet");
            foreach (var button in new ButtonBase[] { facet, Get<DropDownButton>(view, "SortOrder"), Get<Button>(view, "FilterExpander") })
            {
                foreach (var state in new[] { "PointerOver", "Pressed", "Normal" })
                {
                    Require(VisualStateManager.GoToState(button, state, false), $"{button.Name} 缺少 {state}");
                    await LayoutAsync(button);
                    RequireToolbarInk(button, state);
                }
            }
            flyout.ShowAt(facet);
            try
            {
                await UntilAsync(() => Descendants(body).OfType<ToggleButton>().Count(PanelVisible) == 3);
                var chosen = Descendants(body).OfType<ToggleButton>().First(PanelVisible);
                TogglePosterOption(chosen);
                await LayoutAsync(chosen);
                Require(chosen.IsChecked == true && browser.VisibleRows.Count == 1, "站点筛选未缩小到一个来源");
                RequirePanelChoice(chosen, tag);
                RequirePosterControls(body, $"{tag}-facet", highContrast);
                await SaveProbeScreenAsync($"poster-{tag}-facet.png", OpenMenuPopup());
            }
            finally { flyout.Hide(); }
            await UntilAsync(() => OpenMenuPopups().Length == 0);
            browser.ResetCommand.Execute(null);
            Require(browser.VisibleRows.Count == 3, "清除筛选没有恢复三条来源");
            await CheckPosterFlyoutAsync(tag, "resource-sort", Get<DropDownButton>(view, "SortOrder"), Get<MenuFlyout>(view, "SortMenu"));
        }
        finally { view.ClosePopups(); _root.Children.Remove(view); }
    }

    private static void RequireToolbarInk(ButtonBase button, string state)
    {
        var face = PanelPart<ContentPresenter>(button, "ContentPresenter");
        var ink = BrushColor(face.Foreground);
        // 原生浅色按钮按下态使用半透明的次要文字色，不能只凭 255 判断是否正确。
        var expected = BrushColor(state == "Normal" ? button.Foreground : PanelSdkBrush(button, "ButtonForeground" + state));
        var content = (FrameworkElement)button.Content;
        var labels = Descendants(content).OfType<TextBlock>().Where(PanelVisible).ToArray();
        var icons = Descendants(content).OfType<IconElement>().Where(PanelVisible).ToArray();
        Require(labels.Length > 0 && icons.Length > 0 && ink.A > 0 && ink == expected
            && (!NativePanelContrast || ink.A == 255)
            && labels.All(t => BrushColor(t.Foreground) == ink) && icons.All(i => BrushColor(i.Foreground) == ink),
            $"{button.Name}/{state} 按钮前景 {ink}，应为 {expected}，图标与文字应随模板同步");
    }

    private static void RequirePanelChoice(ToggleButton option, string tag, string? expectedState = null)
    {
        var presenter = PanelPart<ContentPresenter>(option, "ContentPresenter");
        var state = VisualStateManager.GetVisualStateGroups(presenter).Single(group => group.Name == "CommonStates").CurrentState?.Name;
        Require(option.IsChecked == true && state is "Checked" or "CheckedPointerOver" or "CheckedPressed"
            && (expectedState is null || state == expectedState), $"{tag}/{option.Name} 选中态 {state}，预期 {expectedState}");
        var highContrast = tag.StartsWith("hc-", StringComparison.Ordinal);
        var pressed = state == "CheckedPressed";
        var expected = PanelToken<Brush>(highContrast ? "EgAccentBrush" : pressed ? "EgAccentMutedBrush" : "EgAccentSoftBrush");
        var outline = PanelToken<Brush>(!highContrast && state == "Checked" ? "EgAccentMutedBrush" : "EgAccentBrush");
        Require(presenter.CornerRadius == option.CornerRadius && option.ActualHeight >= PanelRowHeight
            && BrushColor(presenter.Background) == BrushColor(expected) && BrushColor(presenter.BorderBrush) == BrushColor(outline),
            $"{tag}/{option.Name}/{state} 底色、描边或圆角不符 {BrushColor(presenter.Background)}/{BrushColor(presenter.BorderBrush)}/{presenter.CornerRadius}");
        var ink = BrushColor(pressed && !highContrast ? PanelToken<Brush>("EgTextBrush") : PanelAccentText(tag, selected: true));
        Require(BrushColor(presenter.Foreground) == ink && ink != BrushColor(presenter.Background),
            $"{tag}/{option.Name}/{state} 选中前景 {BrushColor(presenter.Foreground)} 应为 {ink}");
        if (option.Content is Panel content)
        {
            // 只读选项的可见标签，站点勾号使用自己那块强调色圆底的反色字形。
            var labels = content.Children.OfType<TextBlock>().Where(PanelVisible).ToArray();
            Require(labels.Length > 0 && labels.All(t => BrushColor(t.Foreground) == ink),
                $"{tag}/{option.Name} 选项文字没有继承选中前景 {ink}");
        }
    }

    private Task PosterSearchAsync() => InPosterThemesAsync(async tag =>
    {
        await LayoutAtClientSizeAsync(_root, 1120, 860);
        await CheckMediaBadgesAsync(tag);
        await CheckSearchProgressBadgesAsync(tag);
        var dialog = new MoviePilotSearchDialog();
        ApplyPosterContrast(dialog, tag);
        _root.Children.Add(dialog);
        try
        {
            var searches = new SearchDiagnosticsServer();
            using var fixture = await CreateFixture(searches).SelectDefaultAsync();
            var service = await ConnectMoviePilotAsync(fixture);
            dialog.Show(service, "夏日列车", fixture.Launcher);
            await UntilAsync(() => dialog.View.ViewModel.IsReady && searches.Searches == 1);
            await CaptureSearchAsync("versions");
            await PosterCommandAsync(tag, "MoviePilotSearchDiagnosticsDialog",
                () => MoviePilotSearchDiagnosticsDialog.ShowAsync(dialog.View, dialog.View.SearchDiagnostics));
            dialog.Hide();
            Require(searches.Writes == 0, "检查搜索诊断发出了写入");
            var subs = new ClientFeaturesServer { SubtitleResultCount = 12 };
            using var subtitleFixture = await CreateFixture(subs).SelectDefaultAsync();
            var subtitleService = await ConnectMoviePilotAsync(subtitleFixture);
            await dialog.ShowSubtitlesAsync(subtitleService, "同名作品");
            await CaptureSearchAsync("subtitles");
            await CheckSubtitleSitesAsync(tag, dialog, subs);
            await CheckPosterSubtitleResultsAsync(tag, dialog, subtitleFixture, subtitleService, subs);
            Require(subs.Downloads == 0 && subs.MutationAttempts == 0, "搜索或取消触发了字幕下载或写入");
            var mp = new AniBtMoviePilotProbeServer { EnableBangumi = true };
            var catalog = new AniBtProbeServer();
            using var anime = await CreateFixture(mp, catalog).SelectDefaultAsync();
            var aniService = anime.Services.GetRequiredService<AniBtService>();
            dialog.Show(aniService, await ConnectMoviePilotAsync(anime), new AniBtSearchQuery("离线示例动画", null), anime.Launcher);
            await UntilAsync(() => dialog.Anime.ViewModel.IsReady && !dialog.Anime.ViewModel.Busy && dialog.Anime.ViewModel.Results.Count == 2);
            await UntilAsync(() => PanelItemsReady(dialog.Anime, "AnimeResults"));
            await CaptureSearchAsync("anibt");
            await CheckPosterAnimeAsync(tag, dialog, catalog, mp, CaptureSearchAsync);
            MetadataInvoke(Get<Button>(dialog, "SearchDialogClose"));
            await UntilAsync(() => !dialog.IsOpen && dialog.Anime.ViewModel.Browser.Rows.Count == 0);
            Require(mp.MutationAttempts == 0 && anime.Actions.Plays == 0, "关闭 AniBT 搜索发起写入或播放");
            var episode = new EmbyItem
            {
                Id = "anime-episode",
                Name = "离线示例动画 · 第一集",
                Type = EmbyItemType.Episode,
                SeriesId = "anime-series",
                Genres = ["剧情"],
                Path = "/library/Test.S01E01.mkv",
                IndexNumber = 1,
                ParentIndexNumber = 1
            };
            anime.Transport.Reply = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/Items/RemoteSearch/Series", StringComparison.Ordinal))
                    return Task.FromResult(Json(new[] { new RemoteSearchResult { Name = "Test Anime", ProductionYear = 2026,
                        SearchProviderName = "TheMovieDb", ProviderIds = new() { ["Tmdb"] = "fixture-anime" } } }));
                Require(request.Method == HttpMethod.Get, "整理样本不允许写入");
                return Task.FromResult(path.EndsWith("/Items/anime-episode", StringComparison.Ordinal) ? Json(episode)
                    : path.EndsWith("/Items/anime-series", StringComparison.Ordinal)
                        ? Json(new EmbyItem { Id = "anime-series", Name = "离线库内整剧", Type = EmbyItemType.Series, ProductionYear = 2024 })
                        : FakeTransport.Standard(request));
            };
            var scrape = new AniBtScrapeDialog(aniService, anime.Session.Capture(), episode);
            await PosterSampleAsync(tag, scrape, ready: () => UntilAsync(() => scrape.ViewModel.IsReady && scrape.ViewModel.Rows.Count == 1),
                inspect: () => CheckAnimeChoiceAsync(tag, scrape));
            Require(mp.MutationAttempts == 0, "AniBT 查看和取消提交了修改");
        }
        finally { dialog.Hide(); _root.Children.Remove(dialog); }

        async Task CaptureSearchAsync(string mode)
        {
            await LayoutAsync(dialog);
            var surface = Get<Border>(dialog, "SearchDialogSurface");
            var commands = Get<Border>(dialog, "SearchDialogCommands");
            Require(dialog.IsOpen && surface.CornerRadius == PanelToken<CornerRadius>("EgCardCornerRadius")
                && surface.BorderThickness == PanelToken<Thickness>("EgCardBorderThickness")
                && BrushColor(surface.Background) == BrushColor(PanelToken<Brush>("EgSurfaceBrush"))
                && BrushColor(surface.Background) == BrushColor(commands.Background), "页内搜索与原生弹窗表面不一致");
            await SaveProbeScreenAsync($"poster-{tag}-search-{mode}.png");
            RequirePosterControls(dialog, $"{tag}-search-{mode}", tag.StartsWith("hc-", StringComparison.Ordinal));
        }
    });

    // 与同窗搜索共用匿名服务。只通过当前主题已呈现的番剧卡、资源页签和行尾按钮打开子确认。
    private async Task CheckPosterAnimeAsync(string tag, MoviePilotSearchDialog dialog, AniBtProbeServer catalog,
        AniBtMoviePilotProbeServer server, Func<string, Task> capture)
    {
        var panel = dialog.Anime;
        var vm = panel.ViewModel;
        var target = vm.VisibleResults.Single(row => row.Anime.BgmId == 123);
        var results = Get<ItemsView>(panel, "AnimeResults");
        var card = Descendants(results).OfType<ItemContainer>().Single(item => item.Name == "OpenAnimeResources"
            && PanelVisible(item) && AutomationProperties.GetName(item) == target.OpenAutomationName);
        new ItemContainerAutomationPeer(card).Invoke();
        var scroll = Get<ScrollViewer>(panel, "AnimeDetailScroll");
        var browser = Get<AniBtResourceBrowser>(panel, "ResourceBrowser");
        var tabs = Get<CommunityToolkit.WinUI.Controls.Segmented>(browser, "ReleaseTabs");
        await UntilAsync(() => vm.SelectedAnime is not null && !vm.Busy);
        Require(vm.SelectedAnime?.BgmId == 123 && vm.Browser.Rows.Count == 3 && vm.Browser.ProgressGroups.Count == 2
            && vm.Browser.Rows.All(row => row.Resource is { MediaSource: "bangumi", MediaId: "123", MediaType: "电视剧" })
            && server.Requests.Count(path => path.Contains("/media/123?", StringComparison.Ordinal)) == 1,
            $"{tag} AniBT 详情或资源身份错误，发布组 {vm.Browser.ProgressGroups.Count}，资源 {vm.Browser.Rows.Count}");
        await UntilAsync(() => PanelVisible(scroll) && scroll.ViewportHeight > 0 && PanelVisible(tabs));
        await LayoutAsync(panel);
        await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
        await LayoutAsync(panel);
        await UntilAsync(() => Descendants(browser).OfType<Border>().Count(b => b.Name == "ProgressCard" && PanelVisible(b)) == 2);
        Require(ReferenceEquals(browser.ViewModel, vm.Browser) && tabs.SelectedIndex == 0 && !PanelVisible(results)
            && catalog.Requests.Contains("/api/anime/groups?bgmId=123") && scroll.ActualTheme == dialog.ActualTheme,
            $"{tag} AniBT 详情没有按已选番剧显示当前主题的发布进度");
        RequireBodyLane(scroll);
        await capture("anibt-detail");

        tabs.SelectedIndex = 1;
        var list = Get<ItemsRepeater>(browser, "ReleaseList");
        await UntilAsync(() => vm.Browser.ViewIndex == 1 && PanelVisible(list));
        await LayoutAsync(panel);
        await ScrollProbeAsync(scroll, Bounds(browser, Get<StackPanel>(panel, "AnimeResourcesView")).Y);
        await LayoutAsync(panel);
        await UntilAsync(() => Descendants(list).OfType<Expander>().Count(group => group.Name == "ReleaseGroup"
                && group.IsExpanded && PanelVisible(group)) == 2
            && Descendants(list).OfType<Grid>().Count(row => row.Name == "ReleaseRow" && PanelVisible(row)) == 3
            && Descendants(list).OfType<Button>().Count(button => button.Name == "DownloadResource" && PanelVisible(button)) == 3);
        var buttons = Descendants(list).OfType<Button>().Where(PanelVisible).ToArray();
        foreach (var row in vm.Browser.Rows)
        {
            var open = buttons.Single(b => b.Name == "OpenTorrentPage" && ReferenceEquals(b.Command, row.OpenDetailsCommand));
            var save = buttons.Single(b => b.Name == "DownloadResource" && ReferenceEquals(b.Command, row.DownloadCommand));
            Require(ReferenceEquals(VisualTreeHelper.GetParent(open), VisualTreeHelper.GetParent(save))
                && AutomationProperties.GetName(open) == row.DetailsAutomationName
                && AutomationProperties.GetName(save) == row.DownloadAutomationName, $"{tag} AniBT 发布操作错行或缺少读屏名称");
            foreach (var action in new[] { open, save })
            {
                var rect = Bounds(action, scroll);
                Require(action.Style == PanelToken<Style>("EgPanelIconButtonStyle") && action.ActualTheme == dialog.ActualTheme
                    && rect.Left >= -1 && rect.Right <= scroll.ActualWidth - scroll.Padding.Right + 1
                    && rect.Top >= -1 && rect.Bottom <= scroll.ViewportHeight + 1, $"{tag}/{action.Name} 样式错误或超出可视区 {rect}");
                RequirePanelIcon(action);
            }
        }
        await capture("anibt-releases");

        var resource = vm.Browser.Rows.Single(row => row.Release.ReleaseId == "rel_one");
        var download = buttons.Single(b => ReferenceEquals(b.Command, resource.DownloadCommand));
        Require(download.IsEnabled && DialogsFor(dialog.XamlRoot).Length == 0, "下载入口不可用或已有其他确认框");
        MetadataInvoke(download);
        await UntilAsync(() => DialogsFor(dialog.XamlRoot).OfType<MoviePilotDownloadDialog>().Any());
        var child = DialogsFor(dialog.XamlRoot).OfType<MoviePilotDownloadDialog>().Single();
        try
        {
            ApplyPosterContrast(child, tag);
            await UntilAsync(() => !child.ViewModel.Busy && child.ViewModel.CanSubmit);
            await LayoutAsync(child);
            Require(dialog.IsOpen && child.ActualTheme == dialog.ActualTheme && server.MutationAttempts == 0
                && child.DefaultButton == ContentDialogButton.None, $"{tag} AniBT 子确认的父层、主题、默认操作或提交状态异常");
            Require(!child.ViewModel.NoticeOpen && child.ViewModel.Downloaders.Count == 3
                && child.ViewModel.Downloaders.Contains("动画下载器") && child.ViewModel.Downloaders.Contains("备用下载器")
                && child.ViewModel.Paths.SequenceEqual(["/downloads/anime"]), $"{tag} AniBT 下载选项未按匿名服务回执加载");
            var sample = $"{tag}-search-anibt-download";
            await SaveProbeScreenAsync($"poster-{sample}.png", PopupContaining(child));
            RequirePosterControls(child, sample, tag.StartsWith("hc-", StringComparison.Ordinal));
            MetadataInvoke((Button)DialogDismiss.TemplatePart(child, "CloseButton")!);
            await UntilAsync(() => DialogsFor(dialog.XamlRoot).Length == 0 && !resource.DownloadCommand.IsRunning);
        }
        finally { if (DialogsFor(dialog.XamlRoot).Contains(child)) child.Hide(); }
        Require(dialog.IsOpen && vm.SelectedAnime?.BgmId == 123 && vm.Browser.ViewIndex == 1
            && vm.Browser.Rows.Contains(resource) && resource.State == MoviePilotDownloadState.Idle && server.MutationAttempts == 0,
            $"{tag} 取消 AniBT 下载后未保留资源或意外写入");
    }

    private async Task CheckSubtitleSitesAsync(string tag, MoviePilotSearchDialog dialog, ClientFeaturesServer server)
    {
        var picker = Get<MoviePilotSitePicker>(dialog, "SubtitleSitePicker");
        var opener = Get<Button>(picker, "ChooseSites");
        var original = picker.ViewModel.Summary;
        var candidates = dialog.Subtitles.ViewModel.MediaResults.ToArray();
        Require(picker.SearchNow && PanelVisible(opener) && opener.IsEnabled && picker.CurrentDialog is null && candidates.Length == 2,
            "字幕候选、搜索框或站点入口未就绪");
        MetadataInvoke(opener);
        await UntilAsync(() => picker.CurrentDialog is not null);
        var sites = picker.CurrentDialog!;
        // 重入复用按钮已打开的任务，关闭后等宿主释放草稿再继续选片。
        var opening = picker.OpenAsync();
        await WithMoviePilotDialogCleanupAsync(async () =>
        {
            ApplyPosterContrast(sites, tag);
            await UntilAsync(() => !sites.ViewModel.Busy && sites.ViewModel.Sites.Count == 2);
            await LayoutAsync(sites);
            Require(sites.RequestedTheme == picker.ActualTheme && sites.ActualTheme == picker.ActualTheme,
                $"{tag} 字幕选站弹窗与打开它的选择器主题不一致 {sites.RequestedTheme}/{sites.ActualTheme}/{picker.ActualTheme}");
            var site = PanelPart<ToggleButton>(sites.SiteGrid, "SelectSite");
            Require(PanelVisible(site) && site.IsChecked == false && sites.ViewModel.UseDefault, "字幕站点没有从默认状态开始");
            TogglePosterOption(site);
            await UntilAsync(() => sites.ViewModel.SelectedCount == 1 && !sites.ViewModel.UseDefault);
            await LayoutAsync(sites);
            RequirePanelChoice(site, tag);
            var search = Get<Button>(sites, "SearchNowButton");
            var complete = Get<Button>(sites, "CompleteButton");
            var left = Bounds(search, _root);
            var right = Bounds(complete, _root);
            var footer = Get<Grid>(sites, "SearchNowFooter");
            var surface = Bounds(PanelPart<Border>(sites, "BackgroundElement"), _root);
            Require(PanelVisible(search) && PanelVisible(complete) && search.IsEnabled && complete.IsEnabled
                && search.Style == PanelToken<Style>("EgDialogSecondaryButtonStyle") && complete.Style == PanelToken<Style>("EgDialogPrimaryButtonStyle")
                && Math.Abs(right.Left - left.Right - footer.ColumnSpacing) < 1 && left.Right < right.Left
                && Math.Abs(left.Top - right.Top) < 1 && Math.Abs(left.Height - right.Height) < 1 && left.Height >= PanelRowHeight
                && left.Left >= surface.Left && right.Right <= surface.Right && right.Bottom <= surface.Bottom
                && Bounds(Get<ScrollViewer>(sites, "SiteDialogScroll"), _root).Bottom <= left.Top,
                $"{tag} 站点搜索与完成键层级、间距或可见区域错误 {left} / {right}");
            var sample = $"subtitle-sites-{tag}";
            RequirePosterControls(sites, sample, tag.StartsWith("hc-", StringComparison.Ordinal));
            await SaveProbeScreenAsync($"{sample}.png", PopupContaining(sites));
            MetadataInvoke(Get<Button>(sites, "CloseSiteDialog"));
            Require(await opening.WaitAsync(MoviePilotDialogTimeout) == ContentDialogResult.None, "关闭站点草稿时误确认");
        }, () => CloseMoviePilotDialogAsync(sites, opening));
        Require(!sites.Searched && picker.CurrentDialog is null && picker.ViewModel.Summary == original && picker.ViewModel.UseDefault
            && dialog.IsOpen && dialog.Subtitles.ViewModel.MediaResults.SequenceEqual(candidates)
            && server.SubtitleReads == 0 && server.MutationAttempts == 0, "取消站点草稿变更了搜索、候选或站点偏好");
    }

    // 片名回退需先选片。精确资源面板仅以现有组件入口验证字幕模式，不给资源菜单增加新入口。
    private async Task CheckPosterSubtitleResultsAsync(string tag, MoviePilotSearchDialog dialog,
        Fixture fixture, MoviePilotService service, ClientFeaturesServer server)
    {
        var panel = dialog.Subtitles;
        var candidate = panel.ViewModel.MediaResults.Single(item => item.Media.MediaId == "126");
        var choices = Get<ListView>(panel, "SubtitleMediaResults");
        Button? open = null;
        await UntilAsync(() => (open = Descendants(choices).OfType<Button>().SingleOrDefault(button =>
            PanelVisible(button) && button.IsEnabled && ReferenceEquals(button.Command, candidate.OpenCommand))) is not null);
        Require(dialog.IsOpen && server.SubtitleReads == 0, "选片前意外读取字幕");
        InvokeButton(open!);
        await UntilAsync(() => !panel.ViewModel.Busy && panel.ViewModel.Subtitles.Count == server.SubtitleResultCount);
        Require(!PanelVisible(choices) && panel.ViewModel.HasSelectedMedia, "选片后仍停在影片列表");
        await CheckResultsAsync(dialog, panel, "search-subtitle", 1);
        Require(dialog.IsOpen && panel.ViewModel.HasSelectedMedia, "取消保存路径关闭了搜索层或清空选片");
        dialog.Hide();

        var resources = new MoviePilotResourcePanel { Margin = new Thickness(32, 80, 32, 32) };
        ApplyPosterContrast(resources, tag);
        _root.Children.Add(resources);
        try
        {
            resources.Open(service, candidate.Media with { Season = 1 }, fixture.Launcher, new(Episode: 1, Subtitles: true));
            await LayoutAsync(resources);
            var retry = Get<Button>(resources, "RetrySearch");
            Require(PanelVisible(retry) && retry.IsEnabled && server.SubtitleReads == 1, "资源面板打开后未等待搜索确认");
            InvokeButton(retry);
            await UntilAsync(() => !resources.ViewModel.Busy && resources.ViewModel.Subtitles.Count == server.SubtitleResultCount);
            Require(resources.ViewModel.Resources.Count == 0 && server.SubtitlePath.Contains("&season=1&episode=1", StringComparison.Ordinal),
                "资源面板没有按指定季集读取字幕");
            await CheckResultsAsync(resources, resources, "resource-subtitle", 2);
        }
        finally { resources.Release(); _root.Children.Remove(resources); }

        async Task CheckResultsAsync(FrameworkElement host, FrameworkElement owner, string name, int read)
        {
            var list = Get<ListView>(owner, "SubtitleResults");
            var last = server.SubtitleResultCount - 1;
            var highContrast = tag.StartsWith("hc-", StringComparison.Ordinal);
            await LayoutAsync(list);
            var scroll = PanelPart<ScrollViewer>(list, "ScrollViewer");
            await UntilAsync(() => list.Items.Count == last + 1 && scroll.ScrollableHeight > 0 && list.ContainerFromIndex(0) is ListViewItem);
            Require(server.SubtitleReads == read && server.SubtitlePath.Contains("/media/126?", StringComparison.Ordinal)
                && list.ItemContainerStyle == PanelToken<Style>("EgPanelListItemStyle") && list.SelectionMode == ListViewSelectionMode.None,
                $"{tag}/{name} 字幕身份、请求数或行样式不符");
            RequireBodyLane(list);
            Require(scroll.Content is ItemsPresenter presenter && presenter.Padding == list.Padding && scroll.ScrollableWidth == 0,
                $"{tag}/{name} 字幕列表实际模板没有保留滚动安全带");
            var row = (MoviePilotSubtitleRow)list.Items[last];
            list.ScrollIntoView(row);
            await UntilAsync(() => scroll.VerticalOffset > 0 && InView());
            await LayoutAsync(list);
            await SaveProbeScreenAsync($"poster-{tag}-{name}-results.png");
            RequirePosterControls(host, $"{tag}-{name}-results", highContrast);
            Require(InView() && row.CanDownload && server.Downloads == 0 && server.PathReads == read - 1,
                $"{tag}/{name} 末条字幕不在视口，或打开确认前已有提交或路径请求");
            var item = (ListViewItem)list.ContainerFromIndex(last);
            var action = PanelPart<Button>(item, "DownloadMediaSubtitle");
            Require(item.Style == list.ItemContainerStyle && action.Style == PanelToken<Style>("EgDialogSecondaryButtonStyle")
                && action.IsEnabled && action.IsTabStop && action.ActualHeight >= PanelRowHeight && PanelVisible(action)
                && ReferenceEquals(action.Command, row.DownloadCommand) && Equals(action.Content, row.DownloadLabel),
                $"{tag}/{name} 末条字幕的下载操作没有绑定到当前行或使用共享样式");
            Require(Descendants(item).OfType<TextBlock>().Any(text => PanelVisible(text) && text.Text == row.Title)
                && row.Subtitle.Media.MediaId == "126" && DialogsFor(_root.XamlRoot).Length == 0, "最后一条字幕没有呈现或存在残留弹窗");
            InvokeButton(action);
            ContentDialog? child = null;
            try
            {
                await UntilAsync(() => (child = DialogsFor(_root.XamlRoot).SingleOrDefault()) is not null);
                var path = child!;
                ApplyPosterContrast(path, tag);
                await LayoutAsync(path);
                var picker = (ComboBox)path.Content;
                Require(AutomationProperties.GetAutomationId(picker) == "SubtitleSavePath" && picker.IsEditable
                    && picker.Items.Count == 2 && path.DefaultButton == ContentDialogButton.Close
                    && ReferenceEquals(path.XamlRoot, host.XamlRoot) && row.State == MoviePilotOperationState.Working
                    && server.PathReads == read && server.Downloads == 0, $"{tag}/{name} 真实保存位置确认未正确打开");
                picker.SelectedIndex = 1;
                await LayoutAsync(picker);
                Require(Equals(picker.SelectedItem, "/offline/other"), "字幕下载路径与本次读取结果不符");
                await SaveProbeScreenAsync($"poster-{tag}-{name}-path.png", PopupContaining(path));
                RequirePosterControls(path, $"{tag}-{name}-path", highContrast);
                var cancel = FooterButton(path, "CloseButton");
                Require(cancel.IsEnabled && PanelVisible(cancel), "字幕保存位置没有可用的取消键");
                InvokeButton(cancel);
                await UntilAsync(() => DialogsFor(_root.XamlRoot).Length == 0 && row.DownloadCommand.ExecutionTask is { IsCompleted: true });
                await row.DownloadCommand.ExecutionTask!;
                child = null;
            }
            finally { child?.Hide(); }
            await LayoutAsync(list);
            Require(row.State == MoviePilotOperationState.Idle && row.CanDownload && action.IsEnabled && Equals(action.Content, row.DownloadLabel)
                && ReferenceEquals(list.Items[last], row) && InView() && server.SubtitleReads == read && server.PathReads == read
                && server.Downloads == 0 && server.MutationAttempts == 0, $"{tag}/{name} 取消后丢失结果、按钮未恢复或触发写入");

            bool InView()
            {
                if (list.ContainerFromIndex(last) is not ListViewItem container || !PanelVisible(container)) return false;
                var bounds = container.TransformToVisual(list).TransformBounds(new(0, 0, container.ActualWidth, container.ActualHeight));
                return bounds.X >= -1 && bounds.Y >= -1 && bounds.Right <= list.ActualWidth - list.Padding.Right + 1
                    && bounds.Bottom <= list.ActualHeight + 1;
            }
        }
    }

    private Task PosterSubscriptionsAsync() => InPosterThemesAsync(async tag =>
    {
        await LayoutAtClientSizeAsync(_root, 1120, 900);
        using var server = new MoviePilotJourneyServer();
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        var subscription = (await service.SubscriptionsAsync(default)).Single(item => item.Id == 4);
        var removalAttempts = 0;
        await PosterCommandAsync(tag, "MoviePilotSubscriptionEditor", () => MoviePilotSubscriptionEditor.ShowAsync(_root, subscription, service,
            remove: () => { removalAttempts++; throw NoPosterWrite(); }),
            async dialog =>
            {
                var editor = (MoviePilotSubscriptionEditor)dialog.Content;
                await UntilAsync(() => !editor.ViewModel.Busy && editor.ViewModel.Paths.Count > 0);
                await CheckOptionsAsync("SubscriptionSites");
                var tabs = Get<SelectorBar>(editor, "EditorTabs");
                tabs.SelectedItem = Get<SelectorBarItem>(editor, "AdvancedTab");
                await LayoutAsync(Get<StackPanel>(editor, "AdvancedFields"));
                await SaveProbeScreenAsync($"poster-{tag}-subscription-advanced.png", PopupContaining(dialog));
                RequirePosterControls(dialog, $"{tag}-subscription-advanced", tag.StartsWith("hc-", StringComparison.Ordinal));
                await CheckOptionsAsync("FilterGroups");
                tabs.SelectedItem = Get<SelectorBarItem>(editor, "BasicTab");
                await LayoutAsync(Get<StackPanel>(editor, "BasicFields"));
                await CheckSubscriptionOptionsAsync(tag, dialog, editor);
                await CheckKeepSubscriptionAsync(tag, dialog, editor);
                Require(removalAttempts == 0 && server.Subscriptions.Writes.Count == 0 && PanelVisible(dialog), "保留订阅意外写入或关闭编辑表单");

                async Task CheckOptionsAsync(string name)
                {
                    var toggle = Get<ToggleButton>(editor, name + "Input");
                    var panel = Get<Border>(editor, name + "Panel");
                    await LayoutAsync(toggle);
                    Require(toggle.IsChecked != true && !PanelVisible(panel), $"{name} 默认展开");
                    TogglePosterOption(toggle);
                    await UntilAsync(() => PanelVisible(panel) && Descendants(panel).OfType<CheckBox>().Any(PanelVisible));
                    var options = Descendants(panel).OfType<CheckBox>().Where(PanelVisible).ToArray();
                    Require(toggle.IsChecked == true && Math.Abs(toggle.ActualWidth - panel.ActualWidth) < 1
                        && panel.CornerRadius == toggle.CornerRadius && panel.BorderThickness == PanelToken<Thickness>("EgCardBorderThickness")
                        && options.All(row => Math.Abs(row.ActualHeight - PanelRowHeight) < 1), $"{name} 列表与选择器没有对齐");
                    var surface = PanelPart<ContentPresenter>(toggle, "ContentPresenter");
                    var summary = ((Grid)toggle.Content).Children.OfType<TextBlock>().Single(PanelVisible);
                    var arrow = ((Grid)toggle.Content).Children.OfType<FontIcon>().Single(PanelVisible);
                    var ink = BrushColor(surface.Foreground);
                    Require(BrushColor(summary.Foreground) == ink && BrushColor(arrow.Foreground) == ink
                        && ink != BrushColor(surface.Background), $"{name} 展开后摘要或箭头没有使用按钮文字色 {ink}");
                    if (tag == "hc-system")
                        Require(ink == BrushColor(PanelToken<Brush>("EgTextOnAccentBrush")), $"{name} 缺少系统高亮文字色");
                    var check = options.FirstOrDefault(row => row.IsChecked != true) ?? options[0];
                    var previous = check.IsChecked;
                    var provider = (IToggleProvider)new CheckBoxAutomationPeer(check).GetPattern(PatternInterface.Toggle);
                    provider.Toggle();
                    await UntilAsync(() => check.IsChecked != previous);
                    panel.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                    await LayoutAsync(panel);
                    RequirePosterControls(dialog, $"{tag}-{name}", tag.StartsWith("hc-", StringComparison.Ordinal));
                    await SaveProbeScreenAsync($"poster-{tag}-{name}.png", PopupContaining(dialog));
                    provider.Toggle();
                    await UntilAsync(() => check.IsChecked == previous);
                    TogglePosterOption(toggle);
                    await UntilAsync(() => toggle.IsChecked != true && !PanelVisible(panel));
                }
            });
        using var api = new SubscriptionProbeServer { Poster = await FixtureImageAsync() };
        var (_, subscriptions) = SubscriptionService(api);
        using var connection = subscriptions;
        var list = new MoviePilotSubscriptionsViewModel();
        list.Attach(subscriptions);
        try
        {
            await list.ReloadAsync();
            var card = list.Series.First();
            Require(list.Owns(card), "夹具没有取得当前订阅");
            await CheckPosterScrimsAsync(tag, fixture);
            var anchor = new Button { Content = "订阅 · 更多", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _root.Children.Add(anchor);
            try
            {
                await LayoutAsync(anchor);
                var menu = MoviePilotSubscriptionMenu.Create(anchor, list, card, () => throw NoPosterWrite(), subscriptions);
                await CheckPosterFlyoutAsync(tag, "subscription-menu", anchor, menu, expectDetail: true);
                await CheckCardMenuCornersAsync(tag, anchor, menu);
            }
            finally { _root.Children.Remove(anchor); }
            await PosterCommandAsync(tag, "MoviePilotShare", () => MoviePilotSubscriptionActions.ShareAsync(_root, list, card, subscriptions));
            await PosterCommandAsync(tag, "MoviePilotActivity", () => MoviePilotSubscriptionActions.ActivityAsync(_root, list, card, subscriptions),
                dialog => WaitForSubscriptionRowsAsync(dialog, "SubscriptionActivityRow"));
            await PosterCommandAsync(tag, "MoviePilotFiles", () => MoviePilotSubscriptionActions.FilesAsync(_root, list, card, subscriptions),
                dialog => WaitForSubscriptionRowsAsync(dialog, "SubscriptionFileRow"));
            await PosterCommandAsync(tag, "MoviePilotSubscriptionLogsDialog", () => MoviePilotSubscriptionActions.LogsAsync(_root, list, card, subscriptions),
                dialog => UntilAsync(() => dialog is MoviePilotSubscriptionLogsDialog logs
                    && logs.ViewModel.IsReady && !logs.ViewModel.Busy && !logs.ViewModel.NoticeOpen
                    && logs.ViewModel.LogText.Contains("匹配到 2 条资源", StringComparison.Ordinal)));
            var seasons = new MoviePilotSeasonPicker();
            seasons.ViewModel.Attach(subscriptions, card.Subscription.Media, picker: true);
            try
            {
                await seasons.ViewModel.ReloadAsync();
                await PosterSampleAsync(tag, seasons,
                    ready: () => UntilAsync(() => Descendants(seasons).OfType<Button>().Any(b => b.Name == "ToggleSeasonCard" && PanelVisible(b))),
                    inspect: async () =>
                    {
                        RequireSeasonSelection(seasons, tag.StartsWith("hc-", StringComparison.Ordinal));
                        RequirePickerGroupsFit(seasons);
                        try
                        {
                            await LayoutAtClientSizeAsync(seasons, 344, 900);
                            await CheckPickerGroupPagingAsync(seasons, tag, narrow: true);
                        }
                        finally { await LayoutAtClientSizeAsync(seasons, 1120, 900); }
                        RequirePickerGroupsFit(seasons);
                    });
            }
            finally { seasons.ViewModel.Cancel(); }
            Require(api.Writes.Count == 0 && server.Subscriptions.Writes.Count == 0, "订阅样式检查提交了修改");
        }
        finally { list.Cancel(); }
    });

    // 同屏对照不同角标和两种进度。普通海报由键盘展开，订阅海报调用既有悬停入口，不移动系统指针。
    private async Task CheckPosterScrimsAsync(string tag, Fixture fixture)
    {
        await MeasurePosterScrimsAsync(tag, fixture, await FixtureImageAsync(300, 450));
        try
        {
            foreach (var width in new[] { 1120, 700 })
            {
                await LayoutAtClientSizeAsync(_root, width, 900);
                var samples = new List<(string Tone, byte[] Picture)>();
                foreach (var level in new byte[] { 255, 0 })
                {
                    var pixels = new byte[120 * 180 * 4];
                    Array.Fill(pixels, level);
                    for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
                    var image = await EncodeFixturePngAsync(pixels, 120, 180);
                    var tone = level == 255 ? "white" : "black";
                    samples.Add((tone, image));
                    await MeasurePosterScrimsAsync(tag, fixture, image, $"{width}-{tone}", narrow: width == 700);
                }
                await CheckPosterRatingsAsync(tag, fixture, width, samples);
                await CheckWallExecutionAsync(tag, width, samples);
            }
        }
        finally { await LayoutAtClientSizeAsync(_root, 1120, 900); }
        if (tag == "dark") await CheckLiveWallThemesAsync();
    }

    private async Task CheckWallExecutionAsync(string tag, int width, List<(string Tone, byte[] Picture)> samples)
    {
        var english = Localization.UiText.Language == Configuration.UiLanguages.English;
        var cases = new[]
        {
            ("queued", 0, MoviePilotExecutionTone.Info, english ? "Queued" : "排队中"),
            ("searching", 0, MoviePilotExecutionTone.Primary, english ? "Searching" : "搜索中"),
            ("completed", 1, MoviePilotExecutionTone.Success, english ? "Added" : "已添加下载"),
            ("completed", 0, MoviePilotExecutionTone.Secondary, english ? "No results" : "暂无资源"),
            ("failed", 0, MoviePilotExecutionTone.Error, english ? "Failed" : "搜索失败"),
            ("cancelling", 0, MoviePilotExecutionTone.Warning, english ? "Stopping" : "停止中")
        };
        var stage = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var views = cases.Select(_ => new MoviePilotSubscriptionWallCard { Width = width == 700 ? 320 : 400 }).ToArray();
        foreach (var pair in views.Chunk(2))
            stage.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { pair[0], pair[1] } });
        var now = DateTimeOffset.UtcNow;
        var contrast = tag.StartsWith("hc-", StringComparison.Ordinal);
        static bool Matches(Brush? actual, string key) => actual is SolidColorBrush { Opacity: 1 } ink
            && PanelToken<Brush>(key) is SolidColorBrush { Opacity: 1 } token && ink.Color == token.Color;
        _root.Children.Add(stage);
        try
        {
            foreach (var (tone, bytes) in samples)
            {
                var key = $"{tag}-{width}-{tone}";
                var image = await PosterLoader.DecodeAsync(bytes, 170) ?? throw new InvalidOperationException("订阅墙底图未解码");
                // 第二轮倒序，确保六个容器都重新绑定另一种色调，已提交的勾只出现一次。
                var order = tone == "white" ? cases : cases.Reverse().ToArray();
                for (var i = 0; i < views.Length; i++)
                {
                    var (state, submitted, _, _) = order[i];
                    var card = new MoviePilotSubscriptionCard(new MoviePilotSubscription
                    {
                        Id = (tone == "white" ? 1 : 7) + i,
                        Media = new MoviePilotMedia { Title = "冬日列车", Type = "电视剧", Year = 2026 },
                        Data = JsonSerializer.SerializeToElement(new
                        {
                            state = "R",
                            total_episode = 12,
                            lack_episode = 5,
                            completed_episode = 3,
                            best_version = 1,
                            execution_status = new
                            {
                                state,
                                phase = state,
                                source = "manual",
                                submitted_count = submitted,
                                updated_at = now.ToString("O")
                            }
                        })
                    })
                    { Poster = image, Backdrop = image };
                    views[i].Card = card;
                    card.RefreshExecution(now);
                }
                await LayoutAsync(stage);
                await SaveProbeScreenAsync($"poster-{key}-wall-states.png");
                for (var i = 0; i < views.Length; i++)
                {
                    var view = views[i];
                    var (_, submitted, expected, text) = order[i];
                    var panel = Get<Grid>(view, "Root");
                    var surface = (Border)panel.Children[1];
                    var label = Get<TextBlock>(view, "CardState");
                    var mark = Get<FontIcon>(view, "SubmittedMark");
                    var badge = Get<Border>(view, "BestVersionBadge");
                    var icon = (FontIcon)badge.Child;
                    string Rect(FrameworkElement element)
                    {
                        var box = Bounds(element, _root);
                        Require(box.X >= 0 && box.Y >= 0 && box.Width > 0 && box.Height > 0 && box.Right <= _root.ActualWidth + 1
                            && box.Bottom <= _root.ActualHeight + 1, $"{key}/{expected} {element.Name} 超出取证画面");
                        return FormattableString.Invariant($"{box.X:0.#},{box.Y:0.#},{box.Width:0.#},{box.Height:0.#}");
                    }
                    // 高对比度下多个角色同色，样式身份和画刷读数需分别核对。
                    var (styleKey, inkKey) = expected switch
                    {
                        MoviePilotExecutionTone.Info => ("EgMediaInfoStyle", "EgMediaInfoBrush"),
                        MoviePilotExecutionTone.Primary or MoviePilotExecutionTone.Success => ("EgMediaAccentStyle", "EgMediaAccentBrush"),
                        MoviePilotExecutionTone.Secondary => ("EgMediaCaptionSecondaryStyle", "EgMediaCaptionSecondaryBrush"),
                        MoviePilotExecutionTone.Error => ("EgMediaDangerStyle", "EgMediaDangerBrush"),
                        MoviePilotExecutionTone.Warning => ("EgMediaWarningStyle", "EgMediaWarningBrush"),
                        _ => throw new InvalidOperationException($"未登记的订阅墙执行态 {expected}")
                    };
                    var markBox = PanelVisible(mark) ? Rect(mark) : "none";
                    var line = FormattableString.Invariant($"{key}/{expected} text={label.Text} ink={BrushColor(label.Foreground)} background={BrushColor(surface.Background)} mark={BrushColor(mark.Foreground)} badge={BrushColor(badge.Background)} bolt={BrushColor(icon.Foreground)} scale={_root.XamlRoot.RasterizationScale} panel={Rect(panel)} rect={Rect(label)} tick={markBox} upgrade={Rect(badge)}");
                    File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "wall-states.txt"), line + Environment.NewLine);
                    Require(view.Card!.WallStateTone == expected && label.Text == text && !label.IsTextTrimmed && PanelVisible(label)
                        && PanelVisible(mark) == (submitted > 0) && PanelVisible(icon) && PanelVisible(badge)
                        && view.ActualTheme == _root.ActualTheme && label.ActualTheme == _root.ActualTheme
                        && ReferenceEquals(label.Style, PanelToken<Style>(styleKey))
                        && label.Opacity == 1 && Matches(label.Foreground, contrast ? "EgTextBrush" : inkKey)
                        && surface.Opacity == 1 && Matches(surface.Background, contrast ? "EgWindowBrush" : "EgMediaScrimBrush")
                        && (submitted == 0 || mark.Opacity == 1 && Matches(mark.Foreground, contrast ? "EgTextBrush" : "EgMediaAccentBrush"))
                        && badge.Opacity == 1 && Matches(badge.Background, contrast ? "EgTextBrush" : "EgWarningBrush")
                        && icon.Opacity == 1 && Matches(icon.Foreground, contrast ? "EgWindowBrush" : "EgTextOnWarningBrush")
                        && ReferenceEquals(view.Card.Backdrop, image), $"{line} style={styleKey} theme={view.ActualTheme}/{_root.ActualTheme}");
                }
            }
        }
        finally { _root.Children.Remove(stage); }
    }

    private async Task CheckPosterRatingsAsync(string tag, Fixture fixture, int width, List<(string Tone, byte[] Picture)> samples)
    {
        var contrast = tag.StartsWith("hc-", StringComparison.Ordinal);
        var expected = BrushColor(PanelToken<Brush>(contrast ? "EgTextBrush" : "EgMediaRatingForegroundBrush"));
        var scrim = BrushColor(PanelToken<Brush>(contrast ? "EgWindowBrush" : "EgMediaScrimBrush"));
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 16,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        foreach (var (tone, picture) in samples)
        {
            var movie = new EmbyItem
            {
                Id = $"rating-{width}-{tone}",
                Name = tone == "white" ? "亮色横卡" : "暗色横卡",
                Type = EmbyItemType.Movie,
                CommunityRating = 8.6f,
                Resolutions = ["1080p"]
            };
            row.Children.Add(new PosterCard
            {
                CardWidth = 320,
                PosterHeight = 180,
                Card = new CardItem(fixture.Session.Capture().Bind(movie), fixture.Images, 320, wide: true, fnNasWide: true,
                    fetchPoster: _ => Task.FromResult(picture))
            });
        }
        var cards = row.Children.Cast<PosterCard>().ToArray();
        _root.Children.Add(row);
        try
        {
            await LayoutAsync(row);
            await UntilAsync(() => cards.All(card => card.Card!.Poster is not null));
            await LayoutAsync(row);
            await SaveProbeScreenAsync($"poster-{tag}-{width}-ratings.png");
            foreach (var card in cards)
            {
                var text = Descendants(card).OfType<TextBlock>().Single(label => PanelVisible(label) && label.Text == "8.6");
                var surface = (Border)text.Parent;
                var rect = Bounds(surface, _root);
                var line = FormattableString.Invariant($"{tag}/{card.Card!.Item.Id} ink={BrushColor(text.Foreground)} expected={expected} background={BrushColor(surface.Background)} scrim={scrim} scale={_root.XamlRoot.RasterizationScale} rect={rect.X:0.#},{rect.Y:0.#},{rect.Width:0.#},{rect.Height:0.#}");
                File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "poster-ratings.txt"), line + Environment.NewLine);
                Require(PanelVisible(surface) && text.Opacity == 1 && !text.IsTextTrimmed && BrushColor(text.Foreground) == expected
                    && BrushColor(surface.Background) == scrim && Get<Border>(card, "HoverShade").Opacity == 0
                    && rect.X >= 0 && rect.Y >= 0 && rect.Right <= _root.ActualWidth && rect.Bottom <= _root.ActualHeight
                    && Descendants(card).OfType<TextBlock>().Any(label => PanelVisible(label) && label.Text == "1080"), line);
            }
        }
        finally
        {
            _root.Children.Remove(row);
            foreach (var card in cards) card.Card?.AbandonPoster();
        }
    }

    private async Task MeasurePosterScrimsAsync(string tag, Fixture fixture, byte[] bytes, string? variant = null, bool narrow = false)
    {
        var contrast = tag.StartsWith("hc-", StringComparison.Ordinal);
        var primary = BrushColor(PanelToken<Brush>(contrast ? "EgTextBrush" : "EgOnScrimBrush"));
        var secondary = BrushColor(PanelToken<Brush>(contrast ? "EgTextBrush" : "EgOnScrimDimBrush"));
        var mediaBrush = PanelToken<Brush>("EgMediaScrimBrush");
        var modalBrush = PanelToken<Brush>("EgScrimBrush");
        var modal = BrushColor(modalBrush);
        var scrim = contrast ? BrushColor(PanelToken<Brush>("EgWindowBrush")) : BrushColor(mediaBrush);
        Require(!ReferenceEquals(mediaBrush, modalBrush) && (contrast
            ? BrushColor(mediaBrush) == scrim && modal == scrim
            : scrim.A == 0xB4 && modal.A == (tag == "light" ? 0x8C : 0xB4)),
            $"{tag} 海报与整页遮罩应各自取色，实际为 {scrim} 和 {modal}");
        var picture = await PosterLoader.DecodeAsync(bytes, 170) ?? throw new InvalidOperationException("匿名海报未解码");
        var media = new MoviePilotMedia { Title = "冬日列车", Type = "电视剧", Year = 2026, Rating = 8.6 };
        // 保留三位数的真实时间标签，跨天复拍时也不改变字形或宽度。
        var updated = DateTimeOffset.UtcNow.AddDays(-348).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        MoviePilotSubscriptionCard Series(int upgrade) => new(new MoviePilotSubscription
        {
            Id = upgrade + 1,
            Media = media,
            Data = JsonSerializer.SerializeToElement(new
            {
                state = "R",
                total_episode = 12,
                lack_episode = 5,
                completed_episode = 3,
                best_version = upgrade,
                last_update = updated
            })
        })
        { Poster = picture, Backdrop = picture };
        PosterCard Poster(EmbyItem item, bool folder = false) => new PosterCard
        {
            CardWidth = 170,
            PosterHeight = 255,
            Card = new CardItem(fixture.Session.Capture().Bind(item), fixture.Images, 170, folderFrame: folder,
                fetchPoster: _ => Task.FromResult(bytes))
        };
        var duration = Poster(new EmbyItem { Id = "duration" + variant, Name = "片长", Type = EmbyItemType.Movie, RunTimeTicks = TimeSpan.FromMinutes(83).Ticks }, true);
        var resolution = Poster(new EmbyItem { Id = "resolution" + variant, Name = "清晰度", Type = EmbyItemType.Video, Resolutions = ["1080p"] });
        var actions = Poster(new EmbyItem { Id = "actions" + variant, Name = "海报操作", Type = EmbyItemType.Movie });
        var host = new ItemContainer { Child = actions, IsTabStop = true };
        var regular = Series(0);
        var upgraded = Series(1);
        var expectedTime = Localization.UiText.Language == Configuration.UiLanguages.English ? "348 d ago" : "348天前";
        Require(regular.UpdatedText == expectedTime && upgraded.UpdatedText == expectedTime, "匿名订阅时间标签与采样时刻或当前语言不符");
        var poster = new MoviePilotSubscriptionPoster { Card = regular, Width = 170, Height = 255, VerticalAlignment = VerticalAlignment.Top };
        var wall = new MoviePilotSubscriptionWallCard { Card = regular, Width = narrow ? 320 : 400 };
        var upgradeWall = new MoviePilotSubscriptionWallCard { Card = upgraded, Width = wall.Width };
        var popular = new MoviePilotSubscriptionPopularView();
        var sample = new MoviePilotPopularCard(media) { CardWidth = 170 };
        var rating = new ContentPresenter { Content = sample, ContentTemplate = (DataTemplate)popular.Resources["PopularCardTemplate"] };
        var mediaRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 16,
            Children = { duration, resolution, host }
        };
        var subscriptionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 16,
            Children = { poster, rating }
        };
        var cards = new StackPanel
        {
            Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal,
            Spacing = 16,
            Children = { mediaRow, subscriptionRow }
        };
        var walls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 16, Children = { wall, upgradeWall } };
        var stage = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 24,
            Children = { cards, walls }
        };
        // 顶层透明命中面只隔开桌面上的真实指针，键盘焦点仍可进入 ItemContainer。
        var scene = new Grid
        {
            Background = PanelToken<Brush>("EgWindowBrush"),
            Children = { stage, new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) } }
        };
        var readings = new List<string>();
        var key = variant is null ? tag : $"{tag}-{variant}";
        _root.Children.Add(scene);
        try
        {
            await LayoutAsync(stage);
            await UntilAsync(() => duration.Card!.Poster is not null && resolution.Card!.Poster is not null && actions.Card!.Poster is not null);
            var actionShade = Get<Border>(actions, "HoverShade");
            var posterShade = Get<Border>(poster, "HoverShade");
            var more = Get<Button>(poster, "SubscriptionMore");
            var backdrop = (Border)Get<Grid>(wall, "Root").Children[1];
            if (variant is not null)
            {
                // 用同一张图对照静止和操作态。热门订阅保留缺图字形，确认评分在缺图时仍然可读。
                Require(Get<Button>(poster, "SubscriptionCover").Focus(FocusState.Programmatic), $"{key} 无法移出操作层焦点");
                await UntilAsync(() => actionShade.Opacity == 0 && posterShade.Opacity == 0 && !PanelVisible(more));
                Require(sample.Poster is null && sample.GlyphVisibility == Visibility.Visible && PanelVisible(backdrop)
                    && stage.ActualWidth <= scene.ActualWidth + 1 && stage.ActualHeight <= scene.ActualHeight + 1,
                    $"{key} 缺图回退、订阅墙或窗口范围不符");
                await SaveProbeScreenAsync($"poster-{key}-idle.png");
                Require(actionShade.Opacity == 0 && posterShade.Opacity == 0 && !PanelVisible(more), $"{key} 无指针时操作层提前显示");
            }
            await FocusPosterActionsAsync(actions);
            poster.SetHovered(true);
            await UntilAsync(() => Math.Abs(actionShade.Opacity - 0.78) < 0.01 && Math.Abs(posterShade.Opacity - 0.78) < 0.01);
            await LayoutAsync(stage);
            if (variant is null) await SaveProbeScreenAsync($"poster-{tag}-scrims.png");
            else
            {
                await SaveProbeScreenAsync($"poster-{key}-active.png");
                Require(ReferenceEquals(FocusManager.GetFocusedElement(scene.XamlRoot), host) && PanelVisible(more),
                    $"{key} 操作层失焦或管理按钮不可见");
                var play = Get<Button>(actions, "PlayButton");
                var glyph = (FontIcon)play.Content;
                var ink = BrushColor(glyph.Foreground);
                Require(PanelVisible(play) && PanelVisible(glyph) && ink.A == 255, $"{key} 播放键或字色不可读");
                static string Box(Windows.Foundation.Rect r) => FormattableString.Invariant($"{r.X:0.##},{r.Y:0.##},{r.Width:0.##},{r.Height:0.##}");
                File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "poster-extremes-bounds.txt"),
                    FormattableString.Invariant($"{key} scale={scene.XamlRoot.RasterizationScale} viewport={scene.ActualWidth:0.##},{scene.ActualHeight:0.##} actions={Box(Bounds(actionShade, scene))} poster={Box(Bounds(posterShade, scene))} wall={Box(Bounds(backdrop, scene))} play={Box(Bounds(play, scene))} glyph={Box(Bounds(glyph, scene))} ink=#{ink.A:X2}{ink.R:X2}{ink.G:X2}{ink.B:X2}\n"));
            }
            Badge(duration, "DurationText", duration.Card!.DurationText);
            Badge(resolution, "ResolutionText", resolution.Card!.ResolutionText);
            Badge(rating, "RatingText", sample.RatingText);
            foreach (var name in new[] { "WatchedButton", "FavoriteButton", "MoreButton" })
                ButtonInk(actions, name, actionShade);
            var metadata = Get<Border>(poster, "SubscriptionMetadata");
            Label(poster, "SubscriptionProgressText", regular.ProgressCount, metadata);
            Label(poster, "SubscriptionUpdatedText", regular.UpdatedText, metadata, icon: true);
            ButtonInk(poster, "SubscriptionMore", posterShade);
            Label(wall, "CardYear", regular.WallYear, backdrop);
            Label(wall, "CardTitle", regular.WallTitle, backdrop);
            Label(wall, "CardProgress", regular.ProgressCount, backdrop, icon: true);
            Label(wall, "CardUpdated", regular.UpdatedText, backdrop, icon: true, dim: true);
            ButtonInk(wall, "CardMore", backdrop);
            var upgradeBackdrop = (Border)Get<Grid>(upgradeWall, "Root").Children[1];
            Label(upgradeWall, "WallDownloadProgressText", upgraded.WallDownloadProgress, upgradeBackdrop);
            Label(upgradeWall, "WallUpgradeProgressText", upgraded.WallUpgradeProgress, upgradeBackdrop);
            if (variant is not null) await CaptureSelectedActionsAsync(actionShade);
        }
        finally
        {
            poster.SetHovered(false);
            _root.Children.Remove(scene);
            foreach (var item in new[] { duration, resolution, actions }) item.Card?.AbandonPoster();
            regular.Release();
            upgraded.Release();
            sample.Release();
            popular.Release();
            File.AppendAllLines(Path.Combine(_options.Paths.LogDirectory, variant is null ? "poster-scrims.txt" : "poster-extremes.txt"), readings);
        }

        // 只在匿名传输层应答。两次调用和状态刷新都走海报按钮、ItemCommands 与卡片绑定。
        async Task CaptureSelectedActionsAsync(Border shade)
        {
            var card = actions.Card!;
            var watched = Get<Button>(actions, "WatchedButton");
            var favorite = Get<Button>(actions, "FavoriteButton");
            static FontIcon VisibleIcon(Button button) => Descendants(button).OfType<FontIcon>().Single(PanelVisible);
            static Border SelectionSurface(Button button) => ((Grid)button.Content).Children.OfType<Border>().Single();
            Require(SelectionSurface(watched).Visibility == Visibility.Collapsed
                && SelectionSurface(favorite).Visibility == Visibility.Collapsed, $"{key} 未选图标提前出现底色");
            Require(!card.Watched && !card.IsFavorite && VisibleIcon(watched).Glyph == "\uE73E"
                && VisibleIcon(favorite).Glyph == "\uEB51", $"{key} 海报操作未从未选中态开始");
            var reply = fixture.Transport.Reply;
            var paths = new[] { "/PlayedItems/" + card.Item.Id, "/FavoriteItems/" + card.Item.Id };
            var writes = 0;
            fixture.Transport.Reply = (request, token) =>
            {
                if (request.Method == HttpMethod.Get) return reply?.Invoke(request, token);
                var index = Interlocked.Increment(ref writes) - 1;
                Require(request.Method == HttpMethod.Post && index < paths.Length
                    && request.RequestUri!.AbsolutePath.EndsWith(paths[index], StringComparison.Ordinal), $"{key} 匿名写入目标或顺序不符");
                return Task.FromResult(Json(new EmbyUserData { Played = true, IsFavorite = index == 1 }));
            };
            void Handle(object? sender, CardActionEventArgs args) => ItemCommands.Handle(fixture.Session, fixture.Actions, sender, args);
            actions.ActionRequested += Handle;
            try
            {
                InvokeButton(watched);
                await UntilAsync(() => card.Watched && PendingPlexState(card) == 0);
                Require(writes == 1 && !card.IsFavorite, $"{key} 已看操作影响了收藏或写入次数不符");
                InvokeButton(favorite);
                await UntilAsync(() => card.Watched && card.IsFavorite && PendingPlexState(card) == 0
                    && GlyphPulse.CurrentBoard((Grid)watched.Content) is null && GlyphPulse.CurrentBoard((Grid)favorite.Content) is null);
                await LayoutAsync(stage);
                await SaveProbeScreenAsync($"poster-{key}-selected.png");
                Require(writes == 2 && fixture.Actions.Plays == 0 && ReferenceEquals(actions.Card, card)
                    && ReferenceEquals(FocusManager.GetFocusedElement(scene.XamlRoot), host) && Math.Abs(shade.Opacity - .78) < .01,
                    $"{key} 两次操作后发生额外写入、播放、换卡或失焦");
                Record(watched, "\uEC61", PosterCard.WatchedLabel(true));
                Record(favorite, "\uEB52", PosterCard.FavoriteLabel(true));
                if (contrast)
                {
                    foreach (var button in new[] { watched, favorite })
                    {
                        Require(button.Focus(FocusState.Keyboard), $"{key}/{button.Name} 无法聚焦已选择的按钮");
                        await UntilAsync(() => button.FocusState == FocusState.Keyboard
                            && ReferenceEquals(FocusManager.GetFocusedElement(scene.XamlRoot), button)
                            && Get<Grid>(actions, "Hover").Opacity == 1 && PanelVisible(button));
                        await SaveProbeScreenAsync($"poster-{key}-focus-{button.Name}.png");
                        Require(ReferenceEquals(FocusManager.GetFocusedElement(scene.XamlRoot), button)
                            && writes == 2 && fixture.Actions.Plays == 0, $"{key}/{button.Name} 聚焦后失焦或触发动作");
                    }
                    await FocusPosterActionsAsync(actions);
                }
            }
            finally
            {
                actions.ActionRequested -= Handle;
                fixture.Transport.Reply = reply;
            }

            void Record(Button button, string glyph, string label)
            {
                var icon = VisibleIcon(button);
                var ink = BrushColor(icon.Foreground);
                var box = Bounds(icon, scene);
                var role = button == watched ? "EgPosterWatchedBrush" : "EgPosterFavoriteBrush";
                var expected = contrast ? primary : BrushColor(PanelToken<Brush>(role));
                var surface = SelectionSurface(button);
                var plate = Bounds(surface, scene);
                var hit = Bounds(button, scene);
                Require(surface.Visibility == Visibility.Visible && !surface.IsHitTestVisible
                    && AutomationProperties.GetAccessibilityView(surface) == AccessibilityView.Raw
                    && surface.Opacity == (contrast ? 1 : 0) && (!contrast || BrushColor(surface.Background) == scrim)
                    && Math.Abs(box.Left - plate.Left - 2) < 1 && Math.Abs(box.Top - plate.Top - 2) < 1
                    && Math.Abs(plate.Right - box.Right - 2) < 1 && Math.Abs(plate.Bottom - box.Bottom - 2) < 1
                    && plate.Left >= hit.Left + 2 && plate.Top >= hit.Top + 2
                    && plate.Right <= hit.Right - 2 && plate.Bottom <= hit.Bottom - 2,
                    $"{key}/{button.Name} 选中底色遮盖焦点、接收输入或未遵循主题");
                Require(button.IsEnabled && icon.Glyph == glyph && icon.Opacity == 1 && ink.A == 255 && ink == expected
                    && new ButtonAutomationPeer(button).GetName() == label, $"{key}/{button.Name} 选中字形或可访问名称不符");
                File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "poster-selected.txt"),
                    FormattableString.Invariant($"{key}/{button.Name} glyph={(int)icon.Glyph[0]:X4} ink=#{ink.A:X2}{ink.R:X2}{ink.G:X2}{ink.B:X2} rect={box.X:0.##},{box.Y:0.##},{box.Width:0.##},{box.Height:0.##} writes={writes} plays={fixture.Actions.Plays} surface={surface.Opacity} area={plate.X:0.##},{plate.Y:0.##},{plate.Width:0.##},{plate.Height:0.##}\n"));
            }
        }

        void Badge(FrameworkElement owner, string name, string text)
        {
            var label = Descendants(owner).OfType<TextBlock>().Single(t => PanelVisible(t) && t.Text == text && text.Length > 0);
            Ink(name, label, label.Foreground, (Border)VisualTreeHelper.GetParent(label));
        }

        void Label(FrameworkElement owner, string name, string text, Border surface, bool icon = false, bool dim = false)
        {
            var label = Get<TextBlock>(owner, name);
            Require(text.Length > 0 && label.Text == text, $"{tag}/{name} 遮罩文字为空或绑定内容不符");
            Ink(name, label, label.Foreground, surface, dim);
            if (!icon) return;
            var symbol = ((Panel)VisualTreeHelper.GetParent(label)).Children.OfType<FontIcon>().Single(PanelVisible);
            Ink(name + "/icon", symbol, symbol.Foreground, surface, dim);
        }

        void ButtonInk(FrameworkElement owner, string name, Border surface)
        {
            var button = Get<Button>(owner, name);
            var presenter = PanelPart<ContentPresenter>(button, "ContentPresenter");
            var icon = Descendants(button).OfType<FontIcon>().Single(PanelVisible);
            Require(button.IsEnabled && Math.Abs(button.ActualWidth - 32) < 1 && Math.Abs(button.ActualHeight - 32) < 1,
                $"{tag}/{name} 操作不可用或尺寸已改变");
            Ink(name + "/presenter", presenter, presenter.Foreground, surface);
            Ink(name + "/icon", icon, icon.Foreground, surface);
        }

        void Ink(string name, FrameworkElement part, Brush? brush, Border surface, bool dim = false)
        {
            var actual = BrushColor(brush);
            var expected = dim ? secondary : primary;
            var background = BrushColor(surface.Background);
            var box = Bounds(part, scene);
            var line = FormattableString.Invariant($"{key}/{name} ink={actual} expected={expected} background={background} scrim={scrim} opacity={surface.Opacity:0.##} rect={box.X:0.#},{box.Y:0.#},{box.Width:0.#},{box.Height:0.#}");
            readings.Add(line);
            Require(PanelVisible(part) && part.Opacity > 0 && PanelVisible(surface) && surface.Opacity > 0
                && box.X >= 0 && box.Y >= 0 && box.Right <= scene.ActualWidth + 1 && box.Bottom <= scene.ActualHeight + 1
                && background.A > 0 && background == scrim && actual.A > 0 && actual == expected && actual != background, line);
        }
    }

    private async Task CheckCardMenuCornersAsync(string tag, Button anchor, MenuFlyout menu)
    {
        anchor.Margin = new Thickness(40);
        foreach (var top in new[] { true, false })
            foreach (var left in new[] { true, false })
            {
                anchor.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                anchor.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                await LayoutAsync(anchor);
                menu.ShowAtMenuAnchor(anchor);
                try
                {
                    await UntilAsync(() => menu.IsOpen && menu.Items.OfType<MenuFlyoutItem>().All(PanelVisible));
                    await LayoutAsync(menu.Items[0]);
                    RequirePosterMenu(tag.StartsWith("hc-", StringComparison.Ordinal), inFrame: true, expectDetail: true);
                    var presenter = Descendants(OpenMenuPopup().Child).OfType<MenuFlyoutPresenter>().Single();
                    var button = Bounds(anchor, _root);
                    var bounds = Bounds(presenter, _root);
                    var edge = left ? bounds.Left - button.Left : bounds.Right - button.Right;
                    var gap = top ? bounds.Top - button.Bottom : button.Top - bounds.Bottom;
                    var measured = $"{tag} {menu.Placement} {button} → {bounds}";
                    Require((top ? bounds.Top >= button.Bottom - 1 : bounds.Bottom <= button.Top + 1)
                        && gap <= 12 && Math.Abs(edge) <= 12, "订阅菜单没有贴合按钮或方向错误，" + measured);
                    File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "poster-corners.txt"), measured + Environment.NewLine);
                }
                finally { menu.Hide(); }
                await UntilAsync(() => OpenMenuPopups().Length == 0);
            }
    }

    private static async Task WaitForSubscriptionRowsAsync(ContentDialog dialog, string automationId)
    {
        bool HasRows() => Descendants(dialog).OfType<Expander>().Any(row =>
            AutomationProperties.GetAutomationId(row) == automationId && PanelVisible(row));
        await UntilAsync(() => HasRows() && !Descendants(dialog).OfType<ProgressBar>().Any(PanelVisible));
        Require(!Descendants(dialog).OfType<InfoBar>().Any(bar => bar.IsOpen), $"{automationId} 取证时仍有读取提示");
    }

    private async Task CheckKeepSubscriptionAsync(string tag, ContentDialog dialog, MoviePilotSubscriptionEditor editor)
    {
        var confirmation = Get<Border>(editor, "RemoveConfirmation");
        var scroll = Get<ScrollViewer>(editor, "EditorScroll");
        var width = (int)Math.Round(_root.ActualWidth);
        var height = (int)Math.Round(_root.ActualHeight);
        var offset = scroll.VerticalOffset;
        try
        {
            foreach (var clientWidth in new[] { width, 420, 580 })
            {
                await LayoutAtClientSizeAsync(_root, clientWidth, height);
                await LayoutAsync(editor);
                var remove = FooterButton(dialog, "SecondaryButton");
                Require(!PanelVisible(confirmation), "订阅编辑未请求取消就显示了确认区");
                InvokeSubscriptionButton(remove);
                await UntilAsync(() => PanelVisible(confirmation));
                await LayoutAsync(dialog);
                var keep = Get<Button>(editor, "KeepSubscription");
                await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), keep));
                await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
                await LayoutAsync(editor);
                var sample = clientWidth == width ? $"{tag}-subscription-keep" : $"{tag}-subscription-keep-{clientWidth}";
                RequireSubscriptionConfirmation(dialog, editor, sample, tag.StartsWith("hc-", StringComparison.Ordinal));
                RequireBodyLane(scroll);
                var message = Descendants(confirmation).OfType<TextBlock>().Single(b => VisualTreeHelper.GetParent(b) is WrapRow);
                var text = Bounds(message, _root);
                var viewport = Bounds(scroll, _root);
                var panel = Bounds(confirmation, _root);
                var button = Bounds(Get<Button>(editor, "ConfirmRemoveSubscription"), _root);
                var nextLine = text.Bottom <= button.Top;
                Require(!message.IsTextTrimmed && text.Left >= panel.Left && text.Right <= panel.Right && text.Top >= panel.Top
                    && (clientWidth == width ? text.Right <= button.Left && !nextLine : nextLine)
                    && viewport.Bottom <= panel.Top && Math.Abs(panel.Width - viewport.Width) < 1 && scroll.ScrollableWidth < 1
                    && (clientWidth == width || scroll.VerticalOffset > 0) && Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1,
                    $"{sample} 正文 {viewport}、确认 {panel}、提示 {text} 与确认键 {button} 未按空间换行，滚动位置 {scroll.VerticalOffset}/{scroll.ScrollableHeight}");
                foreach (var name in new[] { "BestVersionInput", "SearchImdbInput" })
                {
                    var toggle = Get<ToggleSwitch>(editor, name);
                    var bounds = Bounds(toggle, scroll);
                    Require(PanelVisible(toggle) && bounds.Y >= -1 && bounds.Bottom <= scroll.ViewportHeight + 1
                        && bounds.Left >= -1 && bounds.Right <= scroll.ActualWidth - scroll.Padding.Right + 1,
                        $"{sample}/{name} 表单末行被确认区裁切 {bounds}");
                }
                if (clientWidth == width) await SaveProbeScreenAsync($"poster-{tag}-subscription-keep.png", PopupContaining(dialog));
                await SaveProbeScreenAsync($"confirmation-{clientWidth}-{tag}.png", PopupContaining(dialog));
                InvokeSubscriptionButton(keep);
                await UntilAsync(() => !PanelVisible(confirmation) && ReferenceEquals(FocusManager.GetFocusedElement(dialog.XamlRoot), remove));
            }
        }
        finally
        {
            await LayoutAtClientSizeAsync(_root, width, height);
            await ScrollProbeAsync(scroll, offset);
        }
    }

    private Button RequireSubscriptionConfirmation(ContentDialog dialog, MoviePilotSubscriptionEditor editor, string sample, bool highContrast = false)
    {
        var confirm = Get<Button>(editor, "ConfirmRemoveSubscription");
        var keep = Get<Button>(editor, "KeepSubscription");
        Require(PanelVisible(confirm) && PanelVisible(keep) && confirm.IsEnabled && keep.IsEnabled
            && confirm.Style == PanelToken<Style>("EgDialogDangerButtonStyle") && keep.Style == PanelToken<Style>("EgDialogSecondaryButtonStyle")
            && Math.Abs(confirm.ActualHeight - keep.ActualHeight) < 1 && keep.ActualHeight >= PanelRowHeight,
            "订阅确认的移除和保留操作未按危险键、次键配对或尺寸不一致");
        var left = Bounds(confirm, _root);
        var right = Bounds(keep, _root);
        var foot = Bounds(FooterButton(dialog, "SecondaryButton"), _root);
        Require(left.Right <= right.Left && right.Right <= _root.ActualWidth && left.Left >= 0
            && Math.Abs(left.Top - right.Top) < 1 && left.Bottom <= foot.Top, "订阅确认操作有重叠或超出可见区域");
        RequirePosterControls(dialog, sample, highContrast);
        return keep;
    }

    private async Task CheckSubscriptionOptionsAsync(string tag, ContentDialog dialog, MoviePilotSubscriptionEditor editor)
    {
        var scroll = Get<ScrollViewer>(editor, "EditorScroll");
        var mode = Get<ComboBox>(editor, "SearchIntervalMode");
        var hours = Get<NumberBox>(editor, "SearchIntervalHours");
        var upgrade = Get<ToggleSwitch>(editor, "BestVersionInput");
        var full = Get<ToggleSwitch>(editor, "BestVersionFullInput");
        var imdb = Get<ToggleSwitch>(editor, "SearchImdbInput");
        var fields = Get<Grid>(editor, "UpgradeFields");
        var intervals = Get<Grid>(editor, "IntervalFields");
        var vm = editor.ViewModel;
        Require(vm.IsSeries && mode.SelectedIndex == 0 && !upgrade.IsOn && !full.IsOn && !PanelVisible(hours) && !PanelVisible(full),
            "应从跟随系统、未开启洗版的剧集进入订阅编辑");
        var width = (int)Math.Round(_root.ActualWidth);
        var height = (int)Math.Round(_root.ActualHeight);
        var offset = scroll.VerticalOffset;
        try
        {
            mode.SelectedIndex = 1;
            Toggle(upgrade);
            await UntilAsync(() => vm.IntervalMode == 1 && vm.BestVersion && PanelVisible(hours) && PanelVisible(full));
            Toggle(full);
            await UntilAsync(() => vm.BestVersionFull && full.IsOn);
            await CheckLayoutAsync(664, narrow: false);
            await CheckLayoutAsync(580, narrow: true);
        }
        finally
        {
            if (full.IsOn) Toggle(full);
            if (upgrade.IsOn) Toggle(upgrade);
            mode.SelectedIndex = 0;
            await LayoutAtClientSizeAsync(_root, width, height);
            await ScrollProbeAsync(scroll, offset);
        }
        Require(!vm.BestVersion && !vm.BestVersionFull && vm.IntervalMode == 0 && !PanelVisible(hours) && !PanelVisible(full)
            && fields.ColumnDefinitions.Count == 2 && intervals.ColumnDefinitions.Count == 1, "关闭洗版和自定义周期后未恢复基础表单");

        static void Toggle(ToggleSwitch toggle) =>
            ((IToggleProvider)new ToggleSwitchAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)).Toggle();

        async Task CheckLayoutAsync(int clientWidth, bool narrow)
        {
            var sample = narrow ? $"{tag}-subscription-options-narrow" : $"{tag}-subscription-options";
            await LayoutAtClientSizeAsync(_root, clientWidth, height);
            await LayoutAsync(editor);
            RequireBodyLane(scroll);
            Require(fields.ColumnDefinitions.Count == (narrow ? 1 : 3) && intervals.ColumnDefinitions.Count == (narrow ? 1 : 2)
                && scroll.ScrollableWidth < 1 && (!narrow || scroll.ScrollableHeight > 0),
                $"{sample} 编辑宽度 {editor.ActualWidth}，洗版与周期列数 {fields.ColumnDefinitions.Count}/{intervals.ColumnDefinitions.Count}");
            // 窄窗容许上下滚动。先让周期完整可见，再滚到表单末尾检查三个开关和各自的标题。
            hours.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            await UntilAsync(() => Visible(hours));
            Require(hours.Value == vm.SearchInterval && hours.Value > 0, $"{sample} 自定义周期未读取草稿");
            await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
            await LayoutAsync(scroll);
            Require(!narrow || scroll.VerticalOffset > 0, $"{sample} 没有滚动到洗版选项");
            foreach (var toggle in new[] { upgrade, full, imdb })
            {
                var row = VisualTreeHelper.GetParent(toggle) as Grid
                    ?? throw new InvalidOperationException($"{toggle.Name} 没有给标题分配剩余宽度");
                var text = row.Children.OfType<TextBlock>().Single();
                var label = Bounds(text, row);
                var track = Bounds(toggle, row);
                Require(Visible(toggle) && Visible(text) && text.Style == PanelToken<Style>("EgPanelSwitchLabelStyle")
                    && text.Text == AutomationProperties.GetName(toggle) && text.TextWrapping == TextWrapping.Wrap && !text.IsTextTrimmed
                    && label.X >= track.Right + row.ColumnSpacing - 1 && label.Right <= row.ActualWidth + 1
                    && label.Y >= -1 && label.Bottom <= row.ActualHeight + 1,
                    $"{sample}/{toggle.Name} 标题越界或遮挡，开关 {track}，标题 {label}，行 {row.ActualWidth}×{row.ActualHeight}");
            }
            RequirePosterControls(dialog, sample, tag.StartsWith("hc-", StringComparison.Ordinal));
            await SaveProbeScreenAsync($"poster-{sample}.png", PopupContaining(dialog));
        }

        bool Visible(FrameworkElement element)
        {
            var bounds = Bounds(element, scroll);
            return PanelVisible(element) && bounds.X >= -1 && bounds.Right <= scroll.ActualWidth - scroll.Padding.Right + 1
                && bounds.Y >= -1 && bounds.Bottom <= scroll.ViewportHeight + 1;
        }
    }

    private async Task CheckAnimeChoiceAsync(string tag, AniBtScrapeDialog scrape)
    {
        var choice = PanelPart<ComboBox>(scrape, "AnimeChoice");
        Require(choice.IsEnabled && choice.Items.Count == 2 && choice.SelectedIndex == 0, "识别候选没有首选与备选");
        Require(BrushColor(choice.Foreground) == BrushColor(PanelAccentText(tag, selected: false)), "识别结果的闭合文字色未随主题更新");
        await RequireSelectionCornersAsync(choice, async (popup, surface) =>
        {
            await UntilAsync(() => Descendants(surface).OfType<ComboBoxItem>().Count(PanelVisible) == 2);
            await LayoutAsync(surface);
            var rows = Descendants(surface).OfType<ComboBoxItem>().Where(PanelVisible).ToArray();
            Require(rows.Count(row => row.IsSelected) == 1, "下拉列表没有唯一的选中项");
            foreach (var row in rows)
            {
                var presenter = PanelPart<ContentPresenter>(row, "ContentPresenter");
                var lines = Descendants(presenter).OfType<TextBlock>().Where(PanelVisible).ToArray();
                Require(lines.Length == 2 && lines.All(text => text.Text.Length > 0 && BrushColor(text.Foreground) == BrushColor(presenter.Foreground)),
                    "候选译名和原名必须继承行前景，保证选中后仍可辨认");
            }
            await SaveProbeScreenAsync($"poster-{tag}-anime-choice.png", [.. PopupContaining(scrape), popup]);
            Require(choice.IsDropDownOpen, "识别结果截图时下拉菜单已关闭");
        });
    }

    private async Task CheckMediaBadgesAsync(string tag)
    {
        using var posters = new SearchPosterServer(await FixtureImageAsync(400, 600));
        var server = new SearchProbeServer
        {
            MediaResults = Enumerable.Range(1, 4).Select(i => (object)new
            {
                title = $"夏日列车 {i}",
                media_source = i % 2 == 0 ? "douban" : "themoviedb",
                media_id = i.ToString(),
                type = i == 4 ? "电影" : "电视剧",
                vote_average = 8.8,
                year = 2026,
                poster_path = i >= 3 ? null : posters.Url
            }).ToArray()
        };
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        var panel = new MoviePilotSearchPanel { Margin = new Thickness(24) };
        ApplyPosterContrast(panel, tag);
        panel.Attach(await ConnectMoviePilotAsync(fixture), fixture.Launcher);
        _root.Children.Add(panel);
        try
        {
            await panel.SearchAsync("夏日列车");
            await UntilAsync(() => !panel.ViewModel.Busy && panel.ViewModel.Results.Count == 4
                && panel.ViewModel.Results.Any(row => row.Media.MediaId == "1" && row.Poster?.PixelWidth > 0));
            // 两张同来源电视剧只差一张图，均显示处理状态。另留缺图电影检查待核对时的三颗操作键。
            var withPoster = panel.ViewModel.Results.Single(row => row.Media.MediaId == "1");
            var missingPoster = panel.ViewModel.Results.Single(row => row.Media.Type == "电视剧" && row.Poster is null);
            withPoster.State = missingPoster.State = MoviePilotSubscribeState.Working;
            panel.ViewModel.Results.Single(row => row.Media.Type == "电影").State = MoviePilotSubscribeState.Uncertain;
            await UntilAsync(() => withPoster.SubscribeStatusVisibility == Visibility.Visible && missingPoster.SubscribeStatusVisibility == Visibility.Visible
                && Descendants(panel).OfType<Grid>().Count(g => g.Name == "MediaPoster" && PanelVisible(g)) == 4);
            await LayoutAsync(panel);
            var scrim = BrushColor(PanelToken<Brush>("EgMediaScrimBrush"));
            var primary = BrushColor(PanelToken<Brush>("EgMediaCaptionForegroundBrush"));
            var secondary = BrushColor(PanelToken<Brush>("EgMediaCaptionSecondaryBrush"));
            var cards = Descendants(panel).OfType<Grid>().Where(grid => grid.Name == "MediaPoster" && PanelVisible(grid));
            foreach (var result in new[] { withPoster, missingPoster })
            {
                var card = cards.Single(c => Descendants(c).OfType<Button>().Any(b => b.Name == "OpenMedia" && ReferenceEquals(b.Tag, result)));
                var missing = ReferenceEquals(result, missingPoster);
                var fallback = card.Children.OfType<FontIcon>().Single();
                var image = card.Children.OfType<Grid>().Single(grid => grid.Background is ImageBrush);
                var key = tag + (missing ? "-missing" : "-loaded");
                Require(PanelVisible(fallback) == missing && PanelVisible(image) == !missing
                    && ReferenceEquals(((ImageBrush)image.Background).ImageSource, result.Poster), $"{key} 缺图占位或实际海报不符");
                var surfaces = new HashSet<Border>();
                foreach (var (label, color) in new[] { (result.RatingText, primary), (result.SourceLabel, secondary), (result.SubscribeLabel, primary) })
                {
                    var text = Descendants(card).OfType<TextBlock>().Single(t => PanelVisible(t) && t.Text == label && label.Length > 0);
                    var surface = (Border)(text.Parent is StackPanel row ? row.Parent : text.Parent);
                    surfaces.Add(surface);
                    var rect = Bounds(surface, _root);
                    var line = FormattableString.Invariant($"{key}/{label} ink={BrushColor(text.Foreground)} expected={color} background={BrushColor(surface.Background)} scrim={scrim} rect={rect.X:0.#},{rect.Y:0.#},{rect.Width:0.#},{rect.Height:0.#}");
                    File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "poster-search-badges.txt"), line + Environment.NewLine);
                    Require(PanelVisible(surface) && surface.Opacity == 1 && text.Opacity == 1 && !text.IsTextTrimmed
                        && BrushColor(surface.Background) == scrim && BrushColor(text.Foreground) == color && color != scrim
                        && rect.X >= 0 && rect.Y >= 0 && rect.Right <= _root.ActualWidth + 1 && rect.Bottom <= _root.ActualHeight + 1, line);
                    if (label != result.SubscribeLabel) continue;
                    var statusGlyph = Descendants(surface).OfType<FontIcon>().Single(PanelVisible);
                    Require(statusGlyph.Glyph == result.SubscribeGlyph && BrushColor(statusGlyph.Foreground) == primary,
                        $"{key} 海报订阅图标未显示或没有使用遮罩对应的前景");
                }
                Require(surfaces.Count == 3, $"{key} 评分、来源、订阅状态需要三块独立底板");
            }
            RequireMoviePilotPosterActions(panel, tag);
            RequirePosterControls(panel, $"{tag}-search-media", tag.StartsWith("hc-", StringComparison.Ordinal));
            await SaveProbeScreenAsync($"poster-{tag}-search-media.png");
        }
        finally { panel.Release(); _root.Children.Remove(panel); }
    }

    private static void CheckStatusIcons(MenuFlyout menu, bool highContrast)
    {
        foreach (var (name, key) in new[] { ("StatusSuccess", "EgAccentBrush"), ("StatusFailed", "EgDangerBrush") })
        {
            var item = menu.Items.OfType<RadioMenuFlyoutItem>().Single(i => i.Name == name);
            var expected = highContrast ? item.Foreground : PanelToken<Brush>(key);
            Require(item.Icon is FontIcon icon && PanelVisible(icon) && BrushColor(icon.Foreground) == BrushColor(expected),
                $"{name} 图标未随状态或主题显示，实际 {BrushColor(item.Icon.Foreground)}，期望 {BrushColor(expected)}");
        }
    }

    private static void RequireSeasonSelection(MoviePilotSeasonPicker seasons, bool highContrast)
    {
        var selected = Descendants(seasons).OfType<Border>().Where(PanelVisible).ToArray();
        var group = selected.Single(b => b.Name == "EpisodeGroupSelection");
        var card = selected.Single(b => b.Name == "SeasonSelection");
        var fill = BrushColor(PanelToken<Brush>(highContrast ? "EgWindowBrush" : "EgAccentMutedBrush"));
        Require(BrushColor(group.Background) == fill && BrushColor(card.Background) == fill,
            $"选中剧集组或季卡底色不符 {BrushColor(group.Background)}/{BrushColor(card.Background)}，应为 {fill}");
        if (highContrast)
            Require(BrushColor(card.BorderBrush) == BrushColor(PanelToken<Brush>("EgAccentBrush")) && card.BorderThickness.Top > 0,
                "选中的季卡缺少系统高亮描边");
        var labels = Descendants(group.Parent).OfType<TextBlock>().Where(t => PanelVisible(t) && t.Text is "默认" or "2 季").ToList();
        labels.Add(Descendants(seasons).OfType<TextBlock>().Single(t => PanelVisible(t) && t.Text == "第 1 季"));
        var text = BrushColor(PanelToken<Brush>("EgTextBrush"));
        Require(labels.Count == 3 && text != fill && labels.All(t => BrushColor(t.Foreground) == text && t.Opacity == 1),
            $"剧集组标题、摘要和季名须沿用正文前景 {text}，实测 {string.Join(", ", labels.Select(t => $"{t.Text} {BrushColor(t.Foreground)}"))}");
        foreach (var status in new[] { "缺失", "已订阅" })
        {
            var label = Descendants(seasons).OfType<TextBlock>().Single(t => PanelVisible(t) && t.Text == status);
            Require(label.Opacity == 1 && label.Parent is Border badge
                && BrushColor(badge.Background) == BrushColor(PanelToken<Brush>("EgSurfaceAltBrush"))
                && BrushColor(label.Foreground) == BrushColor(PanelToken<Brush>("EgPanelDangerTextBrush")),
                $"季卡“{status}”的文字与底色不符 {BrushColor(label.Foreground)}");
        }
        var toggle = Descendants(seasons).OfType<ToggleSwitch>().Single(t => t.IsOn && PanelVisible(t));
        var track = PanelPart<Microsoft.UI.Xaml.Shapes.Rectangle>(toggle, "SwitchKnobBounds");
        var knob = PanelPart<Border>(toggle, "SwitchKnobOn");
        Require(track.Opacity > 0 && knob.Opacity > 0 && BrushColor(track.Fill) != fill && BrushColor(track.Fill) != BrushColor(knob.Background),
            "季卡开关的开启轨道与卡片或滑块同色");
    }

    private static MoviePilotTransferContext StorageTransferContext() => new(MoviePilotStorageProbeServer.Title,
        MoviePilotTransferRequest.TypeMovie, "123", null, "", [new("fixture.mkv", MoviePilotStorageProbeServer.OldTarget)]);

    private async Task CheckOrganizeConfirmationAsync(string tag, MoviePilotReorganizeDialog dialog, MoviePilotStorageProbeServer api)
    {
        var path = Get<ComboBox>(dialog, "TargetPathBox");
        path.SelectedItem = ((IEnumerable<string>)path.ItemsSource).Single(item => item.Contains("影视乙", StringComparison.Ordinal));
        await UntilAsync(() => Get<ComboBox>(dialog, "TargetStorageBox").SelectedItem is MoviePilotStorage { Reference: "storage-bravo" }
            && Get<Button>(dialog, "PreviewButton").IsEnabled && !Get<bool>(dialog, "_busy"));
        InvokeStorageProbeButton(dialog, "PreviewButton");
        var card = Get<Border>(dialog, "ConfirmationPanel");
        await UntilAsync(() => api.Previews.Count == 1 && !Get<bool>(dialog, "_busy") && PanelVisible(card));
        await LayoutAsync(dialog);
        var scroll = Get<ScrollViewer>(dialog, "FormScroll");
        await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
        RequireRecordCards(Get<ItemsControl>(dialog, "PreviewList"));
        var check = Get<CheckBox>(dialog, "ConfirmChanges");
        var submit = Get<Button>(dialog, "ReorganizeButton");
        var queue = Get<Button>(dialog, "QueueButton");
        var bounds = Bounds(card, scroll);
        Require(api.Previews[0].GetProperty("target_storage").GetString() == "storage-bravo"
            && Get<TextBlock>(dialog, "ConfirmationText").Text.Contains("影视乙", StringComparison.Ordinal)
            && bounds.Y >= -1 && bounds.Bottom <= scroll.ViewportHeight + 1
            && bounds.Right <= scroll.ActualWidth - scroll.Padding.Right + 1 && PanelVisible(check)
            && check.IsChecked == false && !submit.IsEnabled && !queue.IsEnabled,
            $"{tag} 整理预览的目标、确认区尺寸或提交状态不符 {bounds}");
        var provider = (IToggleProvider)new CheckBoxAutomationPeer(check).GetPattern(PatternInterface.Toggle);
        provider.Toggle();
        await UntilAsync(() => check.IsChecked == true && submit.IsEnabled && queue.IsEnabled);
        await LayoutAsync(dialog);
        RequirePosterControls(dialog, $"{tag}-organize-confirm", tag.StartsWith("hc-", StringComparison.Ordinal));
        await SaveProbeScreenAsync($"poster-{tag}-organize-confirm.png", PopupContaining(dialog));
        provider.Toggle();
        await UntilAsync(() => check.IsChecked == false && !submit.IsEnabled && !queue.IsEnabled);
        Require(api.Previews.Count == 1 && api.Writes.Count == 0, "核对整理选项意外重复预览或写入");
    }

    private async Task CheckOrganizeFieldsAsync(string tag)
    {
        var server = new ManualOrganizeServer { EmptyHistory = true };
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        var dialog = new MoviePilotReorganizeDialog(ConfigureMoviePilot(fixture),
            new("离线测试剧集", MoviePilotTransferRequest.TypeSeries, "123", 1, "01", [new("第一集", ManualOrganizeServer.Target)]));
        var scroll = Get<ScrollViewer>(dialog, "FormScroll");
        var query = Get<AutoSuggestBox>(dialog, "HistoryQuery");
        var history = Get<ComboBox>(dialog, "HistoryBox");
        var preview = Get<Button>(dialog, "PreviewButton");
        var problem = Get<InfoBar>(dialog, "Problem");
        var media = Get<AutoSuggestBox>(dialog, "MediaIdBox");
        var groups = Get<ComboBox>(dialog, "EpisodeGroupBox");
        var highContrast = tag.StartsWith("hc-", StringComparison.Ordinal);
        await PosterSampleAsync(tag, dialog, "organize-history", ready: async () =>
        {
            await UntilAsync(() => PanelVisible(history) && query.IsEnabled && problem.IsOpen);
            Require(!preview.IsEnabled && history.Items.Count == 0 && !PanelVisible(media), "无原记录时应先查找历史");
            RequireFields(query, history);
        }, inspect: async () =>
        {
            server.EmptyHistory = false;
            MetadataInvoke(PanelPart<Button>(query, "QueryButton"));
            await UntilAsync(() => preview.IsEnabled && !PanelVisible(history) && !problem.IsOpen);
            Require(history.SelectedItem is MoviePilotTransferHistory { TransferPath: ManualOrganizeServer.Source }, "没有找回原整理记录");
            Get<ComboBox>(dialog, "TypeBox").SelectedIndex = 2;
            Get<ComboBox>(dialog, "SourceBox").SelectedIndex = 1;
            await UntilAsync(() => PanelVisible(media));
            Require(!PanelVisible(groups), "未提供 TMDB 编号时提前显示剧集组");
            media.Text = "123";
            await UntilAsync(() => PanelVisible(groups) && groups.Items.Count == 2);
            groups.SelectedIndex = 1;
            var identity = Get<Grid>(dialog, "IdentityGrid");
            identity.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.5 });
            await LayoutAsync(identity);
            Require(groups.SelectedItem is MoviePilotEpisodeGroup { Id: "group-1" } && !problem.IsOpen, "未选中匿名剧集组");
            RequireFields(media, groups, Get<TextBox>(dialog, "SeasonBox"), Get<TextBox>(dialog, "EpisodeBox"),
                Get<TextBox>(dialog, "EpisodeFormatBox"), Get<TextBox>(dialog, "EpisodeOffsetBox"));
            RequirePosterControls(dialog, $"{tag}-organize-episode", highContrast);
            await SaveProbeScreenAsync($"poster-{tag}-organize-episode.png", PopupContaining(dialog));
        });
        Require(server.Writes == 0 && server.Previews == 0 && fixture.Actions.Plays == 0, "单项整理样式检查触发提交、预览或播放");

        void RequireFields(params Control[] fields)
        {
            RequireBodyLane(scroll);
            foreach (var field in fields)
            {
                var bounds = Bounds(field, scroll);
                Require(PanelVisible(field) && bounds.X >= -1 && bounds.Right <= scroll.ActualWidth - scroll.Padding.Right + 1
                    && bounds.Y >= -1 && bounds.Bottom <= scroll.ViewportHeight + 1,
                    $"{tag}/{field.Name} 整理字段越界 {bounds}，视口 {scroll.ActualWidth}×{scroll.ViewportHeight}");
                if (field is AutoSuggestBox) RequirePanelText(PanelPart<TextBox>(field, "TextBox"), highContrast);
            }
        }
    }

    // 只检查已实际生成的卡片，不要求虚拟化列表在屏外也创建容器。
    private static void RequireRecordCards(FrameworkElement list)
    {
        var group = list is ItemsRepeater;
        var style = PanelToken<Style>(group ? "EgPanelGroupCardStyle" : "EgPanelRecordSurfaceStyle");
        var cards = Descendants(list).OfType<Border>().Where(card => card.Style == style && PanelVisible(card)).ToArray();
        Require(cards.Length > 0, $"{list.Name} 未呈现共享卡片");
        var padding = list.Name == "SeriesResources" ? default : PanelToken<Thickness>("EgPanelGroupPadding");
        foreach (var card in cards)
        {
            Require(card.CornerRadius == PanelToken<CornerRadius>("EgCardCornerRadius") && card.Padding == padding
                && BrushColor(card.Background) == BrushColor(PanelToken<Brush>("EgSurfaceAltBrush"))
                && card.BorderThickness == (group ? PanelToken<Thickness>("EgCardBorderThickness") : default)
                && (!group || BrushColor(card.BorderBrush) == BrushColor(PanelToken<Brush>("EgBorderBrush"))),
                $"{list.Name} 底色 {BrushColor(card.Background)}、圆角 {card.CornerRadius}、描边 {card.BorderThickness} 或内距 {card.Padding} 不符");
        }
    }

    private static void RequireScopeBadge(TextBlock label, string surfaceKey, string textKey)
    {
        var fill = BrushColor(PanelToken<Brush>(surfaceKey));
        var ink = BrushColor(PanelToken<Brush>(textKey));
        Require(PanelVisible(label) && label.Text.Length > 0 && label.Parent is Border badge && PanelVisible(badge)
            && badge.CornerRadius == PanelToken<CornerRadius>("EgCornerBadgeCornerRadius") && badge.Padding == new Thickness(10, 5, 10, 5)
            && ink != fill && BrushColor(badge.Background) == fill && BrushColor(label.Foreground) == ink,
            $"{label.Name} 范围标签缺少内容或样式不符，需要 {fill} 底色与 {ink} 文字，实测文字 {BrushColor(label.Foreground)}");
    }

    private Task PosterTransferAsync() => InPosterThemesAsync(async tag =>
    {
        await LayoutAtClientSizeAsync(_root, 1120, 900);
        var api = new MoviePilotStorageProbeServer();
        using var movie = await CreateFixture(api).SelectDefaultAsync();
        var transfer = new MoviePilotReorganizeDialog(await ConnectMoviePilotAsync(movie),
            StorageTransferContext());
        await PosterSampleAsync(tag, transfer, ready: () => UntilAsync(() => StoragePickerReady(transfer)
            && !Get<InfoBar>(transfer, "Problem").IsOpen
            && Get<ComboBox>(transfer, "HistoryBox").SelectedItem is MoviePilotTransferHistory),
            inspect: () => CheckOrganizeConfirmationAsync(tag, transfer, api));
        await CheckOrganizeFieldsAsync(tag);
        var history = new SeriesReorganizeServer(await FixtureImageAsync());
        using var series = await CreateFixture(history).SelectDefaultAsync();
        var batch = new MoviePilotSeriesReorganizeDialog(await ConnectMoviePilotAsync(series),
            new("学生会也有洞！", MoviePilotTransferRequest.TypeSeries, "283938", null, "", []) { BrowseSeriesHistory = true });
        await PosterSampleAsync(tag, batch, ready: () => UntilAsync(() => batch.ViewModel.IsReady && batch.ViewModel.Rows.Count == 6), inspect: async () =>
        {
            RequireRecordCards(Get<ListView>(batch, "SeriesResources"));
            RequireScopeBadge(Get<TextBlock>(batch, "SeriesQuery"),
                tag.StartsWith("hc-", StringComparison.Ordinal) ? "EgWindowBrush" : "EgAccentMutedBrush", "EgTextBrush");
            foreach (var key in new[] { "StatusFilter", "ResourceSort", "ResourceView" })
                await CheckPosterFlyoutAsync(tag, key, Get<Button>(batch, key + "Button"), Get<MenuFlyout>(batch, key + "Menu"), batch);
        });
        var management = new MediaManagementProbeServer();
        using var fixture = await CreateFixture(management).SelectDefaultAsync();
        var service = await ConnectMoviePilotAsync(fixture);
        await service.HistoryCapabilitiesAsync(default);
        fixture.Transport.Reply = MediaManagementReply;
        foreach (var smart in new[] { false, true })
        {
            management.Type = smart ? "电视剧" : "电影";
            var dialog = new MoviePilotMediaManagementDialog(service, fixture.Session.Capture(),
                Subject(smart ? EmbyItemType.Series : EmbyItemType.Movie),
                smart ? MoviePilotHistoryAction.SmartReorganize : MoviePilotHistoryAction.DeleteAll);
            await PosterSampleAsync(tag, dialog, smart ? "MoviePilotSmart" : "MoviePilotDelete", () => UntilAsync(() => dialog.IsPrimaryButtonEnabled), () =>
            {
                RequireRecordCards(Get<ListView>(dialog, "RecordList"));
                if (!smart)
                {
                    RequireScopeBadge(Get<TextBlock>(dialog, "HistoryScope"), "EgSurfaceAltBrush", "EgPanelDangerTextBrush");
                    foreach (var name in new[] { "SourceScope", "DestinationScope" })
                    {
                        var badge = Get<TextBlock>(dialog, name);
                        var keep = badge.Text.EndsWith("保留", StringComparison.Ordinal);
                        Require(keep || badge.Text.EndsWith("删除", StringComparison.Ordinal), $"{name} 缺少保留或删除说明");
                        RequireScopeBadge(badge, "EgSurfaceAltBrush", keep ? "EgTextDimBrush" : "EgPanelDangerTextBrush");
                    }
                }
                return Task.CompletedTask;
            });
        }
        Require(api.Writes.Count == 0 && history.Writes == 0 && management.Writes == 0, "查看和取消整理或删除执行了写入");
    });
}
