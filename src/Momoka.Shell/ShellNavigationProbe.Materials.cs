using System.Collections.ObjectModel;
using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.AniBt;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Ellipse = Microsoft.UI.Xaml.Shapes.Ellipse;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 模板与显隐是受控样本，不代表真实指针输入；只读假服务不启动播放。
    private async Task AcrylicControlsAsync()
    {
        if (_window!.IsMaximized) _window.ToggleMaximize();
        // 整轮保持置顶：被其他窗口遮住时 DWM 会节流布局，窗口 resize 偶发不落实；截图本身也要求本窗在屏上。
        var windowTopMost = _window.TopMost;
        _window.TopMost = true;
        _window.Activate();
        using var fixture = CreateFixture();
        var reads = new List<string>();
        var savedTheme = ThemeHost.Current;
        var savedMotion = HomeMotion.PreferenceEnabled;
        var savedBackground = _root.Background;
        var picture = await FixtureImageAsync(400, 600);
        var backdrop = await FixtureImageAsync(1280, 720);
        var series = Series();
        // 当前花絮入口先验证视频类型并读取非空内容；提供真实前件，保留六颗操作键的材料覆盖。
        series.MediaType = "Video";
        series.ImageTags["Primary"] = "fixture";
        series.BackdropImageTags.Add("fixture");
        var episode = Episode("a");
        episode.RunTimeTicks = TimeSpan.FromMinutes(45).Ticks;
        episode.UserData = new() { PlaybackPositionTicks = TimeSpan.FromMinutes(20).Ticks };
        episode.MediaSources = [new()
        {
            Id = "offline", Name = "离线版本", Container = "mkv",
            MediaStreams = [new() { Index = 1, Type = "Audio", DisplayTitle = "中文音轨" },
                new() { Index = 2, Type = "Subtitle", DisplayTitle = "简体中文字幕" },
                new() { Index = 3, Type = "Audio", DisplayTitle = "日语音轨" }]
        }, new() { Id = "offline-alt", Name = "另一版本", Container = "mkv" }];
        var movies = Enumerable.Range(0, 7).Select(index => new EmbyItem
        {
            Id = "material-" + index,
            Name = $"材质电影 {index + 1}",
            Type = EmbyItemType.Movie,
            RunTimeTicks = TimeSpan.FromMinutes(90).Ticks,
            ProductionYear = 2026
        }).ToArray();
        foreach (var item in movies) item.ImageTags["Primary"] = "fixture";
        fixture.Transport.Reply = (request, _) =>
        {
            Require(request.Method == HttpMethod.Get || request.Method == HttpMethod.Head,
                "材质检查拒绝服务器写入：" + request.Method);
            var path = request.RequestUri!.AbsolutePath;
            var result = path.Contains("/Images/", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(
                        path.Contains("/Images/Backdrop", StringComparison.Ordinal) ? backdrop : picture)
                }
                : path.EndsWith("/Items/show", StringComparison.Ordinal) ? Json(series)
                : path.EndsWith("/Items/ep-a", StringComparison.Ordinal) ? Json(episode)
                : path.EndsWith("/SpecialFeatures", StringComparison.Ordinal) ? Json(new[] { new EmbyItem
                {
                    Id = "material-extra", Name = "离线幕后花絮", Type = EmbyItemType.Video,
                    MediaType = "Video", ExtraType = "BehindTheScenes"
                } })
                : path.EndsWith("/Episodes", StringComparison.Ordinal) ? Json(new { Items = new[] { episode } })
                : path.EndsWith("/Notifications/Types", StringComparison.Ordinal) ? Json(new[] {
                    new NotificationCategoryInfo { Id = "playback", Name = "播放", Events = [
                        new NotificationTypeInfo { Id = "playback.stop", Name = "播放停止" }] } })
                : path.EndsWith("/Notifications/Services/Configured", StringComparison.Ordinal) ? Json(new[] {
                    new UserNotificationInfo { Id = "offline", FriendlyName = "离线通知示例",
                        ServiceName = "Webhooks", Enabled = true, EventIds = ["playback.stop"] } })
                : FakeTransport.Standard(request);
            return Task.FromResult(result);
        };
        await fixture.SelectAsync();
        await fixture.SelectAsync("b.invalid", "b");
        var palette = Application.Current.Resources.MergedDictionaries.Single(dictionary =>
            dictionary.Source?.ToString().EndsWith("Palette.xaml", StringComparison.OrdinalIgnoreCase) == true);
        var dark = (ResourceDictionary)palette.ThemeDictionaries["Dark"];
        var keys = new[] { "EgActionGlassBrush", "EgActionGlassHoverBrush", "EgActionGlassPressedBrush" };
        var frame = new Frame();
        var holder = new Grid { Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Top };
        MoviePilotSearchProgressView? progressCard = null;
        MoviePilotResourceBrowser? moviePilotCards = null;
        AniBtResourceBrowser? aniBtProgress = null;
        AniBtResourceBrowser? aniBtResources = null;
        string? builtCardStage = null;
        var cards = new ObservableCollection<CardItem>(movies.Select(item => new CardItem(item, fixture.Images, 210)));
        var strip = new ShelfStrip { ItemsSource = cards, ItemSpacing = 16 };
        var fallback = keys.Append("CardBackgroundFillColorDefaultBrush").Select(key =>
            (Brush: (AcrylicBrush)dark[key], Previous: ((AcrylicBrush)dark[key]).AlwaysUseFallback)).ToArray();
        HomeMotion.ApplyPreference(false);
        _root.Children.Add(frame);
        ThemeHost.Register(frame);
        ThemeHost.Register(holder);
        try
        {
            // 这里量出厂可调亚克力与沉浸宽窄六颗操作，商店四图标的新轻量样式由DetailCards独立核对。
            fixture.Settings.Ui.EnableImmersive = true;
            Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, series)), "详情页导航失败");
            var detail = (DetailPage)frame.Content;
            await UntilAsync(() => detail.IsReady && detail.ViewModel.HeroImage is not null
                && detail.ViewModel.PlayTarget?.HasResumePosition == true);
            // 2026-11-28 用户令「这些按钮改成其他材质」：详情按钮与闭合选择框固定走半透明叠层，
            // 亚克力那一档退役；出厂读数只跟颜色与底色浓度走。
            await LayoutAsync(detail);
            Require(!detail.ViewModel.StoreMode, "出厂材质夹具未进入沉浸模式");
            var factoryPlay = Descendants(detail).OfType<Button>()
                .Single(button => AutomationProperties.GetAutomationId(button) == "ColumnPlayButton");
            var factoryFill = (AcrylicBrush)factoryPlay.Resources["ButtonBackground"];
            var factoryColor = ThemeHost.ToColor(ShellPrefs.AppearanceColor(false, fixture.Settings.Ui));
            Require(factoryFill.AlwaysUseFallback && factoryFill.Opacity > 0
                && factoryFill.FallbackColor == factoryColor
                && Math.Abs(factoryFill.Opacity - fixture.Settings.Ui.ControlBackgroundOpacity / 100) < 0.001,
                "详情出厂按钮不是半透明叠层");
            reads.Add($"factory-overlay: color={factoryFill.FallbackColor}, opacity={factoryFill.Opacity}");
            fixture.Settings.Ui.EnableImmersive = true;
            fixture.Settings.Ui.ControlBackgroundOpacity = 15d / 255 * 100;
            fixture.Settings.Ui.ControlBackgroundColor = "#FFFFFF";
            ShellPrefs.ApplyAppearance(fixture.Settings.Ui);
            strip.ItemTemplate = (DataTemplate)detail.Resources["CardTemplate"];
            holder.Children.Add(strip);
            foreach (var stage in new[] { "detail", "shelf", "servers", "notifications", "library", "mpcards", "anibtcards", "fnnas" })
            {
                if (stage == "shelf") { _root.Children.Remove(frame); _root.Children.Add(holder); }
                if (stage == "servers")
                {
                    _root.Children.Remove(holder);
                    _root.Children.Add(frame);
                    Require(frame.Navigate(typeof(ServersPage), new ServerRequest(fixture.Services)), "服务器页导航失败");
                    await UntilAsync(() => ((ServersPage)frame.Content).IsReady);
                }
                if (stage == "notifications")
                {
                    Require(frame.Navigate(typeof(NotificationsPage), new NotificationsRequest(fixture.Services)), "通知页导航失败");
                    await UntilAsync(() => ((NotificationsPage)frame.Content).IsReady
                        && ((NotificationsPage)frame.Content).ViewModel.Entries.Count == 1);
                }
                if (stage == "library")
                {
                    _root.Children.Remove(holder);
                    _root.Children.Remove(frame);
                    _root.Children.Add(frame);
                    Require(frame.Navigate(typeof(LibraryPage), LibraryRequest.Search(fixture.Services)), "媒体库搜索页导航失败");
                    await UntilAsync(() => ((LibraryPage)frame.Content).IsReady);
                }
                if (stage is "mpcards" or "anibtcards")
                {
                    _root.Children.Remove(frame);
                    _root.Children.Remove(holder);
                    if (builtCardStage != stage)
                    {
                        holder.Children.Clear();
                        holder.Children.Add(stage == "mpcards" ? BuildMoviePilotCards() : BuildAniBtCards());
                        builtCardStage = stage;
                    }
                    _root.Children.Add(holder);
                }
                if (stage == "fnnas")
                {
                    _root.Children.Remove(holder);
                    _root.Children.Add(frame);
                    fixture.Transport.Reply = (request, token) =>
                    {
                        Require(request.Method == HttpMethod.Get || request.Method == HttpMethod.Head,
                            "飞牛卡片材质检查拒绝写入");
                        return FnNasSettingsReply(request, token);
                    };
                    await fixture.SelectAsync("fn.invalid", "fn-user", MediaServerKind.FnNas);
                    frame.Navigate(typeof(FnNasPasswordPage), new FnNasPasswordRequest(fixture.Services));
                }
                foreach (var theme in UiThemes.All)
                    foreach (var width in new[] { 1280, 760 })
                    {
                        ThemeHost.Apply(theme);
                        _root.Background = new SolidColorBrush(ThemeHost.ToColor(theme.Colors.Window));
                        ResizeProbeClient(width, stage == "mpcards" ? 920 : 700);
                        var page = stage is "shelf" or "mpcards" or "anibtcards"
                            ? (FrameworkElement)holder : (FrameworkElement)frame.Content;
                        if (stage == "detail")
                        {
                            await ResizeResponsiveAsync(detail, width, 700);
                            await WaitDetailPageSizeAsync(detail, width, "详情材料检查");
                        }
                        await LayoutAsync(page);
                        // 窗口尺寸变更由系统异步落实；等目标宽度到位再量，不把遮挡或渲染节流当成产品尺寸不同。
                        try
                        {
                            await WaitForLayoutAsync(() =>
                            {
                                _root.UpdateLayout();
                                return Math.Abs(_root.ActualWidth - width) < 1;
                            }, "客户区未在时限内到达目标宽度");
                        }
                        catch (TimeoutException error)
                        {
                            var client = _window!.ClientSize;
                            var geometry = $"{stage}/{theme.Id}: 目标宽度 {width}、原生客户区 {client.Width}×{client.Height}、"
                                + $"root {_root.ActualWidth:0.0}×{_root.ActualHeight:0.0}、"
                                + $"page {page.ActualWidth:0.0}×{page.ActualHeight:0.0}、"
                                + $"scale {_root.XamlRoot.RasterizationScale:0.00}、最大化 {_window.IsMaximized}";
                            reads.Add(geometry);
                            throw new TimeoutException(geometry, error);
                        }
                        Require(Math.Abs(_root.ActualWidth - width) < 1, "客户区未到达目标宽度");
                        CheckRoles(theme);
                        var samples = theme.Id == UiThemes.DefaultId && width == 1280;
                        if (stage == "detail")
                        {
                            await ScrollProbeAsync(Get<ScrollView>(detail, "Body"), 0);
                            var group = Get<StackPanel>(detail, width == 1280 ? "ColumnActions" : "CompactBlock");
                            await WaitForLayoutAsync(() => group.Visibility == Visibility.Visible
                                && Descendants(group).OfType<Control>().Count(control =>
                                    (control is Button or ToggleButton) && control.Visibility == Visibility.Visible) == 6,
                                $"详情操作排未在时限内出现：主题{theme.Id}、宽{width}/{detail.ActualWidth:0.##}/VM{detail.ViewModel.PageWidth:0.##}、"
                                    + $"组{group.Name}/{group.Visibility}、花絮{detail.ViewModel.ExtraVisibility}、"
                                    + string.Join(',', Descendants(group).OfType<Control>().Where(control =>
                                        (control is Button or ToggleButton) && control.Visibility == Visibility.Visible)
                                        .Select(control => AutomationProperties.GetAutomationId(control))));
                            var controls = Descendants(group).OfType<Control>().Where(control =>
                                (control is Button or ToggleButton) && control.Visibility == Visibility.Visible).ToArray();
                            Require(controls.Length == 6, "详情操作排缺少按钮或连播");
                            // 封面上的播放键（2026-11-08）：宽版式有封面才有它，窄窗连封面一起收。
                            if (width == 1280)
                            {
                                Require(detail.ViewModel.CoverPlayVisibility == Visibility.Visible,
                                    "剧页封面上的播放键没有出现");
                                var cover = detail.ProbeCoverPlay();
                                Require(cover.Shown && Math.Abs(cover.Size - 48) < 0.5
                                    && Math.Abs(cover.OffsetX) <= 1 && Math.Abs(cover.OffsetY) <= 1,
                                    $"封面播放键没有落在封面正中：{cover.Size:0} 见方、偏移 {cover.OffsetX:0.#},{cover.OffsetY:0.#}");
                                Require(cover.RestTint == ThemeHost.ToColor(theme.Colors.Window)
                                    && cover.HoverTint == ThemeHost.ToColor(theme.Colors.Accent),
                                    $"封面播放键的静止/指针态不是玻璃：{cover.RestTint} → {cover.HoverTint}");
                                reads.Add($"{theme.Id}/{width}/封面播放键：{cover.Size:0} 见方，"
                                    + $"偏移 {cover.OffsetX:0.#},{cover.OffsetY:0.#}，静止={cover.RestTint}，指针={cover.HoverTint}");
                            }
                            else
                                Require(detail.ViewModel.CoverPlayVisibility == Visibility.Collapsed,
                                    "窄窗没有封面，播放键却还在");
                            if (samples && detail.ViewModel.CoverPlayVisibility == Visibility.Visible)
                            {
                                // 受控样本：把封面播放键亮一帧拍照，不代表真实指针手势。
                                detail.ShowCoverHoverSample(true);
                                await LayoutAsync(detail);
                                await SaveProbeScreenAsync("detail-cover-play-screen.png");
                                detail.ShowCoverHoverSample(false);
                            }
                            foreach (var control in controls)
                                await CheckRestoredActionAsync(control);
                            // 2026-11-15 用户报「点了连播之后图标没反应不会自动切换为主题色」：勾上那颗
                            // FontIcon 必须实际换成绿色。ToggleButton 的勾选态只换 ContentPresenter 的
                            // 前景，FontIcon 不跟它走，所以这里读的是那颗图标自己的实际前景。
                            var continueToggle = controls.OfType<ToggleButton>().Single(control =>
                                AutomationProperties.GetAutomationId(control) is "ColumnContinueButton" or "CompactContinueButton");
                            var continueGlyph = Descendants(continueToggle).OfType<TextBlock>()
                                .Single(text => text.Name.Length > 0);
                            // 同一颗开关在沉浸档也要点得到：用户点的那一下走指针命中，
                            // 和下面 UIA 开关模式不是同一条路（有东西盖住时 UIA 仍能开）。
                            continueToggle.StartBringIntoView();
                            await LayoutAsync(detail);
                            var continueCentre = continueToggle.TransformToVisual(_root)
                                .TransformPoint(new(continueToggle.ActualWidth / 2, continueToggle.ActualHeight / 2));
                            var continueHits = VisualTreeHelper.FindElementsInHostCoordinates(continueCentre, _root).ToList();
                            Require(continueHits.Contains(continueToggle),
                                $"{theme.Id}/{width} 连播按钮点不到（中心 {continueCentre.X:0.#},{continueCentre.Y:0.#}）："
                                    + string.Join(" > ", continueHits.Take(5).Select(node =>
                                        node is FrameworkElement element && element.Name.Length > 0
                                            ? node.GetType().Name + "/" + element.Name
                                            : node.GetType().Name)));
                            // 2026-11-16 用户报「点了没反应，箭头没变绿」：这里走 ToggleButton 的 UIA 开关模式，
                            // 和用户点一下的路径一致（勾选事件先于 TwoWay 写回视图模型）。
                            var continuePattern = new ToggleButtonAutomationPeer(continueToggle)
                                .GetPattern(PatternInterface.Toggle) as IToggleProvider;
                            Require(continuePattern is not null, $"{theme.Id}/{width} 连播开关没有 Toggle 模式");
                            var continueBefore = detail.ViewModel.ContinuePlay;
                            try
                            {
                                continueToggle.IsChecked = false;
                                await LayoutAsync(detail);
                                var continueOff = continueGlyph.Foreground as SolidColorBrush;
                                Require(continueOff is not null
                                    && continueOff.Color == DefaultDetailForeground("EgDetailActionTextBrush"),
                                    $"{theme.Id}/{width} 连播关着时图标没有保持压在图上那支浅墨："
                                        + $"{continueOff?.Color.ToString() ?? "null"}");
                                continuePattern!.Toggle();
                                await LayoutAsync(detail);
                                Require(detail.ViewModel.ContinuePlay, $"{theme.Id}/{width} 连播点一下没有打开");
                                var continueOn = continueGlyph.Foreground as SolidColorBrush;
                                Require(continueOn is not null && continueOn.Color == ActiveDetailInk(),
                                    $"{theme.Id}/{width} 连播开着时图标没有换成绿色："
                                        + $"{continueOn?.Color.ToString() ?? "null"}");
                                // 属性绿不算数：实际渲染里必须真的画出绿色像素（2026-11-16 FontIcon 的教训）。
                                var (continueGreen, _, continuePixels) =
                                    await CountPixelsAsync(continueToggle, ActiveDetailInk());
                                Require(continueGreen > 0,
                                    $"{theme.Id}/{width} 连播开着时实际渲染没有绿色（{continueGreen}/{continuePixels} 像素）");
                                continuePattern.Toggle();
                                await LayoutAsync(detail);
                                Require(!detail.ViewModel.ContinuePlay, $"{theme.Id}/{width} 连播再点一下没有关掉");
                                Require((continueGlyph.Foreground as SolidColorBrush)?.Color
                                        == DefaultDetailForeground("EgDetailActionTextBrush"),
                                    $"{theme.Id}/{width} 连播关掉后图标没有退回浅墨");
                                reads.Add($"{theme.Id}/{width}/连播图标：关={continueOff!.Color}，开={continueOn!.Color}（UIA 点击）");
                            }
                            finally
                            {
                                continueToggle.IsChecked = continueBefore;
                                await LayoutAsync(detail);
                            }
                            var reference = controls.OfType<Button>().Single(control =>
                                AutomationProperties.GetAutomationId(control) == (width == 1280
                                    ? "ColumnPlayButton" : "CompactPlayButton"));
                            var pickers = Get<StackPanel>(detail, detail.ViewModel.ColumnPickersVisibility == Visibility.Visible
                                ? "ColumnPickers" : "PickerPanel");
                            var visiblePickers = Descendants(pickers).OfType<EgPicker>()
                                .Where(picker => picker.Visibility == Visibility.Visible
                                    && (width != 1280 || ((FrameworkElement)picker.Parent).Visibility == Visibility.Visible)).ToArray();
                            Require(visiblePickers.Length == 3, "详情材质夹具没有显示版本、音频和字幕");
                            foreach (var picker in visiblePickers)
                                await CheckPickerBackgroundAsync(picker, reference);
                            var openPicker = visiblePickers[0];
                            try
                            {
                                openPicker.IsDropDownOpen = true;
                                await LayoutAsync(openPicker);
                                var background = (ThemeColor)Call(detail, "ReadingBackground", openPicker)!;
                                var foregroundFill = (AcrylicBrush)openPicker.Resources["ComboBoxBackground"];
                                Require(openPicker.Foreground is SolidColorBrush defaultInk
                                    && defaultInk.Color == DefaultDetailForeground("EgDetailActionTextBrush"),
                                    "选择框文字没有保持默认前景");
                                var glyph = Descendants(openPicker).OfType<IconElement>().Single(control => control.Name == "DropDownGlyph");
                                var glyphKeys = new[] { "ComboBoxDropDownGlyphForeground", "ComboBoxDropDownGlyphForegroundFocused", "ComboBoxDropDownGlyphForegroundFocusedPressed" };
                                var glyphResources = glyphKeys.Select(key => openPicker.Resources.TryGetValue(key, out var value) ? value as SolidColorBrush : null).ToArray();
                                var states = Descendants(openPicker).OfType<FrameworkElement>().SelectMany(VisualStateManager.GetVisualStateGroups)
                                    .Select(group => group.Name + "=" + (group.CurrentState?.Name ?? "null"));
                                var glyphReading = DescribePickerForeground($"focus={openPicker.FocusState}, dropdown={openPicker.IsDropDownOpen}, animated={(glyph is AnimatedIcon animation ? AnimatedIcon.GetState(animation) : "none")}, {string.Join('/', states)}",
                                    openPicker.Foreground, glyph.Foreground, (glyph as AnimatedIcon)?.FallbackIconSource?.Foreground,
                                    glyphResources.Select(brush => (Windows.UI.Color?)brush?.Color).ToArray(),
                                    glyphResources.Select(brush => ReferenceEquals(glyph.Foreground, brush)).ToArray(), background, foregroundFill);
                                File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "picker-glyph-reading.txt"),
                                    $"{theme.Id}/{width}/{openPicker.Name}: {glyphReading}\n");
                                Require(glyph.Foreground is SolidColorBrush glyphInk
                                    && glyphInk.Color == DefaultDetailForeground("EgDetailActionTextBrush"),
                                    "选择框箭头没有保持默认前景：" + glyphReading);
                                var popupRoot = openPicker.PopupPart?.Child
                                    ?? throw new InvalidOperationException("缺少选择框实际弹层");
                                var popup = popupRoot as Border ?? Descendants(popupRoot).OfType<Border>()
                                    .First(border => border.Name == "PopupBorder");
                                var pickerBackground = Descendants(openPicker).OfType<Border>().Single(border => border.Name == "Background");
                                Require(popup.CornerRadius == pickerBackground.CornerRadius,
                                    $"详情下拉展开与闭合的圆角不一致：{popup.CornerRadius} / {pickerBackground.CornerRadius}");
                                bool GlassPopup() => popup.Background is AcrylicBrush brush
                                    && brush.TintColor == ThemeHost.ToColor(theme.Colors.SurfaceElevated)
                                    && Math.Abs(brush.TintOpacity - 0.55) < 0.001
                                    && Math.Abs((brush.TintLuminosityOpacity ?? -1) - 0.55) < 0.001;
                                Require(GlassPopup(), "展开列表没有恢复主题亚克力");
                                var popupFill = popup.Background;
                                try
                                {
                                    popup.Background = (Brush)dark["EgSurfaceBrush"];
                                    Require(!GlassPopup(), "展开面检查没有拒绝实色反例");
                                }
                                finally { popup.Background = popupFill; }
                                Require(GlassPopup(), "展开面亚克力恢复失败");
                                var row = Descendants(popup).OfType<ComboBoxItem>().First();
                                var rowSurface = Descendants(row).OfType<Grid>().First(part => part.Name == "LayoutRoot");
                                Require(row.CornerRadius == (CornerRadius)Application.Current.Resources["ControlCornerRadius"]
                                    && rowSurface.CornerRadius == row.CornerRadius,
                                    "详情下拉条目的实际模板没有接入共享圆角");
                                foreach (var (state, alpha) in new[] { ("PointerOver", 15), ("Pressed", 10), ("Selected", 15),
                                    ("SelectedUnfocused", 10), ("SelectedPointerOver", 10), ("SelectedPressed", 15) })
                                {
                                    await WaitForLayoutAsync(() =>
                                    {
                                        Require(VisualStateManager.GoToState(row, state, false), "下拉条目缺少状态：" + state);
                                        row.UpdateLayout();
                                        return rowSurface.Background is SolidColorBrush fill && fill.Color.A == alpha
                                            && fill.Color.R == 255 && fill.Color.G == 255 && fill.Color.B == 255;
                                    }, $"下拉条目未恢复平台薄白：{state}，实际 {rowSurface.Background}");
                                }
                                await SaveProbeScreenAsync($"detail-picker-open-{theme.Id}-{width}-screen.png", openPicker.PopupPart!);
                            }
                            finally { openPicker.IsDropDownOpen = false; }
                            await SaveProbeScreenAsync($"detail-selectors-{theme.Id}-{width}-screen.png");
                            if (samples)
                            {
                                var play = controls.Single(control =>
                                    AutomationProperties.GetAutomationId(control) == "ColumnPlayButton");
                                try
                                {
                                    Require(VisualStateManager.GoToState(play, "PointerOver", false),
                                        "播放键 PointerOver 状态不存在");
                                    await LayoutAsync(detail);
                                    await SaveProbeScreenAsync("detail-actions-restored-screen.png");
                                }
                                finally { VisualStateManager.GoToState(play, "Normal", false); }
                            }
                            if (width == 1280)
                            {
                                var episodeFrame = new Frame();
                                ThemeHost.Register(episodeFrame);
                                _root.Children.Add(episodeFrame);
                                try
                                {
                                    Require(episodeFrame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, episode)),
                                        "集页文件选项导航失败");
                                    var episodePage = (DetailPage)episodeFrame.Content;
                                    await UntilAsync(() => episodePage.IsReady
                                        && episodePage.ViewModel.ColumnPickersVisibility == Visibility.Visible);
                                    await LayoutAsync(episodePage);
                                    var episodePlay = Descendants(Get<StackPanel>(episodePage, "ColumnActions")).OfType<Button>()
                                        .Single(button => AutomationProperties.GetAutomationId(button) == "ColumnPlayButton");
                                    var episodePickers = Descendants(Get<StackPanel>(episodePage, "ColumnPickers")).OfType<EgPicker>().ToArray();
                                    Require(episodePickers.Length == 3, "集页文件选项没有保留版本、音频和字幕三颗选择栏");
                                    foreach (var picker in episodePickers)
                                    {
                                        Require(picker.Visibility == Visibility.Visible, picker.Name + " 未在集页显示");
                                        await CheckPickerBackgroundAsync(picker, episodePlay);
                                    }
                                    await SaveProbeScreenAsync($"detail-column-selectors-{theme.Id}-screen.png");
                                }
                                finally
                                {
                                    (episodeFrame.Content as IShellContent)?.Release();
                                    _root.Children.Remove(episodeFrame);
                                }
                                await LayoutAsync(detail);
                            }
                        }
                        else if (stage == "shelf")
                        {
                            strip.JumpTo(0);
                            await UntilAsync(() => strip.Offset < 1 && Descendants(strip).OfType<PosterCard>()
                                .Any(card => card.Card?.Poster is not null));
                            var poster = Descendants(strip).OfType<PosterCard>()
                                .FirstOrDefault(card => card.Card?.Item.Type == EmbyItemType.Movie);
                            Require(poster is not null, "货架没有可播放卡片");
                            var hover = poster!.ProbeHover();
                            Require(!hover.Chrome && hover.PlayRest == ThemeHost.ToColor(theme.Colors.Window),
                                "海报悬停按钮仍画底色或播放键未回到中性玻璃");
                            reads.Add($"{theme.Id}/{width}/海报卡：右下三颗{(hover.Chrome ? "仍有底色" : "三态都不画底色")}，"
                                + $"播放键常态={hover.PlayRest}，指针强调色={hover.PlayHover}");
                            if (samples)
                            {
                                // 受控样本：把悬停层亮一帧拍照，不代表真实指针手势。
                                var layer = Get<Grid>(poster, "Hover");
                                var shade = Get<Border>(poster, "HoverShade");
                                var previousVisibility = layer.Visibility;
                                var previousOpacity = layer.Opacity;
                                var previousShade = shade.Opacity;
                                try
                                {
                                    layer.Visibility = Visibility.Visible;
                                    layer.Opacity = 1;
                                    shade.Opacity = 0.78;
                                    await LayoutAsync(poster);
                                    await SaveProbeScreenAsync("poster-actions-restored-screen.png");
                                }
                                finally
                                {
                                    layer.Visibility = previousVisibility;
                                    layer.Opacity = previousOpacity;
                                    shade.Opacity = previousShade;
                                }
                            }
                            Field(strip, "_hover", true); Call(strip, "SyncArrows");
                            Require(!strip.PrevShown && strip.NextShown, "货架开头箭头显隐不正确");
                            var next = Get<Button>(strip, "Next");
                            await CheckStatesAsync(next, true, samples);
                            Call(strip, "OnNextClicked", next, new RoutedEventArgs());
                            await UntilAsync(() => strip.Offset > 1 && strip.PrevShown);
                            await CheckStatesAsync(Get<Button>(strip, "Prev"), true, false);
                            strip.JumpTo(0); await UntilAsync(() => strip.Offset < 1);
                            Field(strip, "_hover", false); Call(strip, "SyncArrows");
                            Require(!strip.PrevShown && !strip.NextShown, "离开货架后箭头仍命中");
                            Field(strip, "_hover", true); Call(strip, "SyncArrows");
                            Require(strip.NextShown, "恢复悬停后翻页入口未恢复");
                            if (samples)
                            {
                                try
                                {
                                    foreach (var item in fallback) item.Brush.AlwaysUseFallback = true;
                                    await LayoutAsync(holder);
                                    Require(fallback.All(item => item.Brush.AlwaysUseFallback), "未进入受控回退");
                                    await SaveProbeScreenAsync("acrylic-shelf-fallback-screen.png");
                                }
                                finally { foreach (var item in fallback) item.Brush.AlwaysUseFallback = item.Previous; }
                            }
                        }
                        else if (stage == "servers")
                        {
                            var servers = (ServersPage)page;
                            var accounts = Descendants(servers).OfType<Border>().Where(border => border.Tag is AccountRow).ToArray();
                            Require(accounts.Length == 2 && servers.Realised.Accounts == 2, "账号卡未实绘");
                            foreach (var card in accounts) CheckSettingsVeil(card, "服务器账号卡");
                            CheckSettingsVeil(Descendants(servers).OfType<Border>().Single(border =>
                                AutomationProperties.GetAutomationId(border) == "ServersAggregateCard"), "服务器工具栏卡");
                        }
                        else if (stage == "fnnas")
                        {
                            var password = (FnNasPasswordPage)page;
                            var field = Get<PasswordBox>(password, "FnNasPasswordNew");
                            await UntilAsync(() => password.ViewModel.ContentVisibility == Visibility.Visible
                                && field.ActualWidth > 0);
                            CheckCard(EnclosingCard(field));
                        }
                        else if (stage == "library")
                            CheckLibraryMaterials((LibraryPage)page, theme);
                        else if (stage == "mpcards")
                            await CheckMoviePilotCardsAsync(theme);
                        else if (stage == "anibtcards")
                            await CheckAniBtCardsAsync(theme);
                        else if (stage == "notifications")
                        {
                            var notifications = (NotificationsPage)page;
                            var toggle = Get<ToggleSwitch>(notifications, "StopReportToggle");
                            CheckSettingsVeil(EnclosingCard(toggle), "通知接管卡");
                            var list = Descendants(notifications).OfType<ListView>().Single(view =>
                                AutomationProperties.GetAutomationId(view) == "NotificationsEntryList");
                            await UntilAsync(() => list.ContainerFromIndex(0) is ListViewItem);
                            var row = (ListViewItem)list.ContainerFromIndex(0);
                            var action = Descendants(row).OfType<Button>().First(button => button.CommandParameter is NotificationRow);
                            CheckSettingsVeil(EnclosingCard(action), "通知条目卡");
                            Require(notifications.StopReport.Bound && notifications.NoteState.Follows, "通知卡原有绑定失效");
                        }
                        if (samples && stage is "library" or "mpcards" or "anibtcards")
                        {
                            var cardGlass = (AcrylicBrush)dark["CardBackgroundFillColorDefaultBrush"];
                            var previous = cardGlass.AlwaysUseFallback;
                            try
                            {
                                cardGlass.AlwaysUseFallback = true;
                                await LayoutAsync((FrameworkElement)page);
                                await SaveProbeScreenAsync($"acrylic-{stage}-fallback-card-screen.png");
                            }
                            finally { cardGlass.AlwaysUseFallback = previous; }
                        }
                        reads.Add($"{stage}/{theme.Id}/{width}: 客户区 {_root.ActualWidth:0}×{_root.ActualHeight:0}; 模板与角色通过");
                        await SaveProbeScreenAsync($"acrylic-{stage}-{theme.Id}-{width}-screen.png");
                    }
            }
            _root.Children.Remove(frame);
            _root.Children.Remove(holder);
            using (var moviePilot = new MoviePilotClient(new RejectNetwork()))
            {
                var paths = new Momoka.Infrastructure.AppPaths(Path.Combine(_options.Paths.Root, "card-settings"));
                paths.EnsureCreated();
                PrepareSettingsInputFixture(fixture.Settings.Ui);
                var settingsPage = CreateMotionSettingsPage(fixture, moviePilot, paths);
                _root.Children.Add(settingsPage);
                try
                {
                    BeginSettingsFixtureVisit(settingsPage);
                    await settingsPage.ViewModel.ReloadAsync();
                    settingsPage.SelectedCategory = "主页";
                    await LayoutAsync(settingsPage);
                    await WaitForSettingsSettledAsync(settingsPage);
                    var libraryEntries = Descendants(settingsPage).OfType<Expander>().Single(expander =>
                        expander.Name == "HomeLibraryEntriesExpander" && expander.Visibility == Visibility.Visible);
                    var entriesRadius = (CornerRadius)Application.Current.Resources["EgSearchCornerRadius"];
                    libraryEntries.ApplyTemplate();
                    var entriesHeader = Descendants(libraryEntries).OfType<ToggleButton>().Single(header => header.Name == "ExpanderHeader");
                    var entriesContent = Descendants(libraryEntries).OfType<Border>().Single(border => border.Name == "ExpanderContent");
                    Require(!libraryEntries.IsExpanded && entriesHeader.CornerRadius == entriesRadius, "主页媒体库收起时未使用输入圆角");
                    entriesHeader.IsChecked = true;
                    await LayoutAsync(settingsPage);
                    Require(libraryEntries.IsExpanded && entriesContent.Visibility == Visibility.Visible
                        && entriesHeader.CornerRadius == new CornerRadius(entriesRadius.TopLeft, entriesRadius.TopRight, 0, 0)
                        && entriesContent.CornerRadius == new CornerRadius(0, 0, entriesRadius.BottomRight, entriesRadius.BottomLeft),
                        "主页媒体库展开后外缘圆角与收起时不一致");
                    entriesHeader.IsChecked = false;
                    await LayoutAsync(settingsPage);
                    reads.Add($"settings/home-library: 收起及展开外缘圆角={entriesRadius.TopLeft} DIP");
                    await RequireSelectionCornersAsync(Descendants(settingsPage).OfType<ComboBox>().Single(control =>
                        AutomationProperties.GetName(control) == "轮播图用什么媒体"));
                    settingsPage.SelectedCategory = "播放行为";
                    await LayoutAsync(settingsPage);
                    await WaitForSettingsSettledAsync(settingsPage);
                    var languages = Descendants(settingsPage).OfType<DropDownButton>().Single(control =>
                        AutomationProperties.GetName(control) == "音轨语言优先级");
                    languages.ApplyTemplate();
                    Require(languages.CornerRadius == (CornerRadius)Application.Current.Resources["EgSearchCornerRadius"]
                        && Descendants(languages).OfType<Grid>().First(grid => grid.Name == "RootGrid").CornerRadius == languages.CornerRadius,
                        "音轨语言优先级未使用输入控件圆角");
                    settingsPage.SelectedCategory = "播放器";
                    await LayoutAsync(settingsPage);
                    await WaitForSettingsSettledAsync(settingsPage);
                    await RequireSelectionCornersAsync(Descendants(settingsPage).OfType<ComboBox>().Single(control =>
                        AutomationProperties.GetName(control) == "播放后端"));
                    settingsPage.SelectedCategory = "界面";
                    foreach (var theme in UiThemes.All)
                    {
                        ThemeHost.Apply(theme);
                        ResizeProbeClient(1100, 900);
                        await LayoutAsync(settingsPage);
                        await WaitForSettingsSettledAsync(settingsPage);
                        var settingsCards = Descendants(settingsPage).OfType<ItemsControl>()
                            .Where(control => control.Name == "SettingsRowsList" && control.ActualWidth > 0)
                            .Select(control => VisualTreeHelper.GetParent(control)).OfType<Border>().ToArray();
                        Require(settingsCards.Length > 0, "设置卡片没有实际呈现");
                        foreach (var card in settingsCards) CheckSettingsVeil(card, "设置卡片");
                        await SaveProbeScreenAsync($"acrylic-settings-{theme.Id}-screen.png");
                    }
                }
                finally
                {
                    settingsPage.Release();
                    _root.Children.Remove(settingsPage);
                }
            }
            var highContrast = (ResourceDictionary)palette.ThemeDictionaries["HighContrast"];
            foreach (var key in keys.Concat(new[] { "CardBackgroundFillColorDefaultBrush", "CardBackgroundFillColorSecondaryBrush" })) Require(highContrast[key] is SolidColorBrush, "高对比度角色不是实色：" + key);
            var aliases = new ResourceDictionary { Source = new Uri("ms-appx:///Theme/ActionButtons.xaml") };
            var contrastAliases = (ResourceDictionary)aliases.ThemeDictionaries["HighContrast"];
            foreach (var key in new[] { "ButtonBackground", "ButtonBackgroundPointerOver", "ButtonBackgroundPressed",
                "ToggleButtonBackgroundChecked", "ToggleButtonBackgroundCheckedPointerOver", "ToggleButtonBackgroundCheckedPressed" })
                Require(contrastAliases[key] is SolidColorBrush, "高对比度模板别名不是实色：" + key);
            Require(fixture.Actions.Plays == 0, "材质检查请求了播放");
            Require(fixture.Transport.Requests.All(request => request.StartsWith("GET ", StringComparison.Ordinal)
                || request.StartsWith("HEAD ", StringComparison.Ordinal)), "材质检查发送了写入");
            reads.Add("高对比度仅核对资源字典；模板状态为模拟；没有更改 OS 设置、注入鼠标或启动播放。");
        }
        finally
        {
            foreach (var item in fallback) item.Brush.AlwaysUseFallback = item.Previous;
            (frame.Content as IShellContent)?.Release();
            _root.Children.Remove(frame); _root.Children.Remove(holder);
            HomeMotion.ApplyPreference(savedMotion); ThemeHost.Apply(savedTheme); _root.Background = savedBackground;
            _window.TopMost = windowTopMost;
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "acrylic-controls.txt"), reads);
        }

        void CheckRoles(UiTheme theme)
        {
            var colors = new[] { theme.Colors.SurfaceElevated, theme.Colors.SurfaceHover, theme.Colors.SurfaceAlt };
            foreach (var dictionary in new[] { "Dark", "Light" })
                for (var index = 0; index < keys.Length; index++)
                {
                    var brush = (ResourceDictionary)palette.ThemeDictionaries[dictionary];
                    Require(brush[keys[index]] is AcrylicBrush acrylic
                        && acrylic.TintColor == ThemeHost.ToColor(colors[index])
                        && acrylic.FallbackColor == ThemeHost.ToColor(colors[index])
                        && ThemeHost.ColorOf(dictionary, keys[index]) == ThemeHost.ToColor(colors[index]),
                        $"{theme.Id}/{dictionary}/{keys[index]} tint 或回退未随主题变化");
                }

            // 低优先级卡片复用设置卡片那支亚克力：tint 与实色回退同样要跟着主题走，回退必须整块不透明。
            foreach (var dictionary in new[] { "Dark", "Light" })
            {
                var entries = (ResourceDictionary)palette.ThemeDictionaries[dictionary];
                Require(entries["CardBackgroundFillColorDefaultBrush"] is AcrylicBrush card
                    && card.TintColor == ThemeHost.ToColor(theme.Colors.SurfaceAlt)
                    && card.FallbackColor == ThemeHost.ToColor(theme.Colors.SurfaceAlt)
                    && card.FallbackColor.A == 0xFF
                    && ThemeHost.ColorOf(dictionary, "CardBackgroundFillColorDefaultBrush")
                        == ThemeHost.ToColor(theme.Colors.SurfaceAlt),
                    $"{theme.Id}/{dictionary}/CardBackgroundFillColorDefaultBrush 未随主题变化或回退仍半透明");
            }
        }
        void CheckLibraryMaterials(LibraryPage page, UiTheme theme)
        {
            CheckCardMaterial(Get<Border>(page, "LibrarySectionsSurface"), "媒体库分类胶囊", theme);
            CheckCardMaterial(Get<Border>(page, "FnNasFilterPanel"), "飞牛筛选面板", theme);
            CheckCardMaterial(Get<SearchSourceTabs>(page, "SourceTabs"), "搜索来源栏", theme);
        }
        async Task CheckMoviePilotCardsAsync(UiTheme theme)
        {
            await WaitForLayoutAsync(() => progressCard is not null && moviePilotCards is not null
                && Descendants(moviePilotCards).OfType<Grid>()
                    .Any(grid => grid.Name == "ResourceCard" && grid.ActualWidth > 100), "MoviePilot 资源卡未在时限内实绘");
            CheckCardMaterial(Get<Border>(progressCard!, "ProgressCard"), "MoviePilot 搜索进度卡", theme);
            CheckCardMaterial(Descendants(moviePilotCards!).OfType<Grid>().First(grid =>
                grid.Name == "ResourceCard" && grid.ActualWidth > 100), "MoviePilot 资源卡", theme);
            RequireMoviePilotCountBadge(moviePilotCards!, "1 个资源");
        }
        async Task CheckAniBtCardsAsync(UiTheme theme)
        {
            await WaitForLayoutAsync(() => aniBtProgress is not null && aniBtResources is not null
                && Descendants(aniBtProgress).OfType<Border>()
                    .Any(border => border.Name == "ProgressCard" && border.ActualWidth > 100)
                && Descendants(aniBtResources).OfType<Expander>()
                    .Any(expander => expander.Name == "ReleaseGroup" && expander.ActualWidth > 100), "AniBT 卡片未在时限内实绘");
            CheckCardMaterial(Descendants(aniBtProgress!).OfType<Border>().First(border =>
                border.Name == "ProgressCard" && border.ActualWidth > 100), "AniBT 进度卡", theme);
            CheckCardMaterial(Descendants(aniBtResources!).OfType<Expander>().First(expander =>
                expander.Name == "ReleaseGroup" && expander.ActualWidth > 100), "AniBT 资源卡", theme);
        }
        async Task WaitForLayoutAsync(Func<bool> ready, string message)
        {
            // 发布件冷启动、主题切换与 ItemsView 回收都比开发件慢一拍；仍按同一组断言，只把等待上限放到 8 秒。
            for (var attempt = 0; attempt < 320; attempt++)
            {
                if (ready()) return;
                await Task.Delay(25);
            }
            throw new TimeoutException(message);
        }
        void CheckCardMaterial(FrameworkElement element, string what, UiTheme theme)
        {
            bool Correct()
            {
                var background = Background();
                return ReferenceEquals(background, dark["CardBackgroundFillColorDefaultBrush"])
                    && background is AcrylicBrush acrylic
                    && acrylic.TintColor == ThemeHost.ToColor(theme.Colors.SurfaceAlt)
                    && acrylic.FallbackColor == ThemeHost.ToColor(theme.Colors.SurfaceAlt)
                    && Math.Abs(acrylic.TintOpacity - 0.65) < 0.001
                    && Math.Abs((acrylic.TintLuminosityOpacity ?? 0) - 0.45) < 0.001;
            }
            Brush? Background() => element switch
            {
                Border border => border.Background,
                Panel panel => panel.Background,
                Control control => control.Background,
                _ => null
            };
            void Set(Brush? brush)
            {
                switch (element)
                {
                    case Border border: border.Background = brush; break;
                    case Panel panel: panel.Background = brush; break;
                    case Control control: control.Background = brush; break;
                }
            }

            Require(Correct(), what + "未使用设置卡片亚克力或未随主题更新");
            var original = Background();
            try
            {
                Set((Brush)dark["EgSurfaceBrush"]);
                Require(!Correct(), what + " 检查未拒绝实色反例");
            }
            finally { Set(original); }
            Require(Correct(), what + " 反例恢复失败");
            reads.Add($"{ThemeHost.Current.Id}/{what}: 卡片亚克力 tint={((AcrylicBrush)dark["CardBackgroundFillColorDefaultBrush"]).TintColor}，实色反例已拒绝");
        }
        FrameworkElement BuildMoviePilotCards()
        {
            progressCard = new MoviePilotSearchProgressView();
            progressCard.Attach(new MoviePilotSearchProgressViewModel
            {
                IsActive = true,
                IsIndeterminate = false,
                Value = 54,
                PercentText = "54%",
                Status = "已完成 9 / 15 个搜索来源",
                TitleText = "离线电影：用于材质探针的长标题",
                YearText = "年份：2026"
            });
            moviePilotCards = new MoviePilotResourceBrowser { Height = 620 };
            var browser = new MoviePilotResourceBrowserViewModel();
            browser.SetResults([new MoviePilotResourceRow(new MoviePilotResource
            {
                Title = "离线资源 S01E01 2026 2160p WEB-DL HDR10 HEVC AAC 中字-离线组",
                SiteName = "离线站点",
                Description = "用于材质探针的长文本资源描述，标题、标签和资源信息应保持可读。",
                Size = 8L * 1024 * 1024 * 1024,
                Seeders = 88,
                Peers = 3,
                Resolution = "2160p",
                VideoCodec = "HEVC",
                Edition = "WEB-DL",
                ReleaseGroup = "离线组",
                ResourceType = "WEB-DL",
                ResourceEffect = "HDR10",
                Labels = ["中字"],
                PublishedAt = DateTimeOffset.Now,
                PageUrl = "https://moviepilot.invalid/details",
                TorrentInfo = System.Text.Json.JsonSerializer.SerializeToElement(new { title = "fixture" })
            }, _ => Task.CompletedTask, _ => { })], autoEpisode: null);
            moviePilotCards.Attach(browser);
            return new StackPanel { Spacing = 12, Children = { progressCard, moviePilotCards } };
        }
        FrameworkElement BuildAniBtCards()
        {
            var release = new AniBtRelease("rel-1", "离线番剧 第01集 1080p WEB-DL 简中",
                new Uri("https://anibt.invalid/download/rel-1"),
                new Uri("https://anibt.invalid/release/rel-1"),
                Size: 1_500_000_000,
                PublishedAt: DateTimeOffset.Now.AddHours(-2),
                GroupName: "离线字幕组",
                EpisodeKey: "1",
                Resolution: "1080p",
                Format: "WEB-DL",
                Languages: ["简中"],
                Subtitle: "内嵌",
                Tags: ["合集"]);
            var resource = new MoviePilotResource
            {
                Title = release.Title,
                Size = 1_500_000_000,
                SiteName = "AniBT",
                ReleaseGroup = "离线字幕组",
                Resolution = "1080p",
                PageUrl = "https://anibt.invalid/release/rel-1",
                TorrentInfo = System.Text.Json.JsonSerializer.SerializeToElement(new { title = "fixture" })
            };
            var row = new AniBtResourceRow(new AniBtResource(release, resource), _ => Task.CompletedTask, _ => { });
            var source = new AniBtReleaseGroup("group-1", "离线字幕组", "offline", [1, 2, 3, 4], 4, [release]);
            var anime = new AniBtAnime("anime-1", 1, "离线番剧", EpisodeCount: 12);
            AniBtResourceBrowser Build(int view)
            {
                var model = new AniBtBrowserViewModel();
                model.SetResults([row], "", [source], anime);
                model.ViewIndex = view;
                var browser = new AniBtResourceBrowser { Height = 300 };
                browser.Attach(model);
                return browser;
            }
            aniBtProgress = Build(0);
            aniBtResources = Build(1);
            return new StackPanel { Spacing = 12, Children = { aniBtProgress, aniBtResources } };
        }
        void CheckCardWith(Border card, Func<Brush?, bool> accept, string missing, string notRejected)
        {
            bool Correct() => card.ActualWidth > 100 && accept(card.Background);
            Require(Correct(), missing);
            var original = card.Background;
            try
            {
                card.Background = (Brush)dark["EgSurfaceBrush"];
                Require(!Correct(), notRejected);
            }
            finally { card.Background = original; }
            Require(Correct(), "卡片反例恢复失败");
        }
        void CheckCard(Border card) => CheckCardWith(card,
            background => ReferenceEquals(background, dark["CardBackgroundFillColorDefaultBrush"]) && background is AcrylicBrush,
            "手写卡片未使用设置卡片亚克力", "卡片检查未拒绝实色反例");
        void CheckSettingsVeil(Border card, string what) => CheckCardWith(card,
            // 2026-12-03「统一」：设置卡、通知条目、通知接管都走 EgSettingsCardBrush（官方两档白），不再是深染色亚克力。
            background => ReferenceEquals(background, dark["EgSettingsCardBrush"]) && background is SolidColorBrush,
            what + "未使用设置卡官方白或未随主题更新", what + "的检查未拒绝页面面色反例");
        Border EnclosingCard(DependencyObject child)
        {
            for (var node = VisualTreeHelper.GetParent(child); node is not null; node = VisualTreeHelper.GetParent(node))
                if (node is Border border && border.ActualWidth > 150
                    && border.CornerRadius == (CornerRadius)Application.Current.Resources["EgCardCornerRadius"]) return border;
            throw new InvalidOperationException("未找到通知条目或接管卡的实际外层 Border");
        }
        async Task CheckPickerBackgroundAsync(EgPicker picker, Button reference)
        {
            picker.ApplyTemplate();
            var background = Descendants(picker).OfType<Border>().Single(border => border.Name == "Background");
            var highlight = Descendants(picker).OfType<Border>().Single(border => border.Name == "HighlightBackground");
            Require(picker.CornerRadius == (CornerRadius)Application.Current.Resources["EgSearchCornerRadius"]
                && background.CornerRadius == picker.CornerRadius,
                "详情选择框的实际模板没有接入共享输入圆角");
            try
            {
                foreach (var state in new[] { "Normal", "PointerOver", "Pressed" })
                {
                    Require(VisualStateManager.GoToState(reference, state, false)
                        && VisualStateManager.GoToState(picker, state, false), "按钮或选择框缺少状态：" + state);
                    await LayoutAsync(picker);
                    var key = "ComboBoxBackground" + (state == "Normal" ? "" : state);
                    var buttonFill = Descendants(reference).OfType<ContentPresenter>()
                        .First(presenter => presenter.Name == "ContentPresenter").Background;
                    var ownedFill = picker.Resources[key] as Brush;
                    Brush?[] shared = [.. keys.Select(key => dark[key] as Brush),
                        Application.Current.Resources["ButtonBackground"] as Brush,
                        Application.Current.Resources["ComboBoxBackground"] as Brush];
                    var alpha = (state == "Normal" ? 15d : state == "PointerOver" ? 21d : 8d) / 255;
                    Require(PickerBackgroundMatches(background.Background, ownedFill, buttonFill, shared,
                        Microsoft.UI.Colors.White, alpha),
                        $"{picker.Name}/{state} 未保持独立的半透明选择框背景："
                            + DescribePickerBackground(background.Background, ownedFill, buttonFill, shared));
                    Require(!PickerBackgroundMatches(buttonFill, ownedFill, buttonFill, shared,
                        Microsoft.UI.Colors.White, alpha), "选择框背景检查未拒绝按钮画刷污染");
                    reads.Add($"{ThemeHost.Current.Id}/{picker.Name}/{state}: 保持选择框底色");
                }
                Require(picker.Background is AcrylicBrush { AlwaysUseFallback: true } resting
                    && highlight.Background is AcrylicBrush { AlwaysUseFallback: true } focused
                    && focused.FallbackColor == resting.FallbackColor, picker.Name + " 聚焦底色没有回到按钮常态");
            }
            finally
            {
                VisualStateManager.GoToState(reference, "Normal", false);
                VisualStateManager.GoToState(picker, "Normal", false);
            }
        }
        async Task CheckRestoredActionAsync(Control control)
        {
            control.ApplyTemplate();
            var handle = AutomationProperties.GetAutomationId(control);
            if (string.IsNullOrEmpty(handle)) handle = control.Name;
            var states = control is ToggleButton
                ? new[] { "Normal", "PointerOver", "Pressed", "Checked", "CheckedPointerOver", "CheckedPressed" }
                : new[] { "Normal", "PointerOver", "Pressed" };
            var restore = control is ToggleButton { IsChecked: true } ? "Checked" : "Normal";
            var platform = new Windows.UI.Color?[3];
            try
            {
                for (var index = 0; index < states.Length; index++)
                {
                    Require(VisualStateManager.GoToState(control, states[index], false), "模板状态不存在：" + states[index]);
                    await UntilAsync(() => Fill() is AcrylicBrush { AlwaysUseFallback: true });
                    var fill = (AcrylicBrush)Fill()!;
                    var expectedOpacity = new[] { 15d, 21d, 8d }[index % 3] / 255;
                    Require(fill.FallbackColor == Windows.UI.Color.FromArgb(255, 255, 255, 255)
                        && Math.Abs(fill.Opacity - expectedOpacity) < 0.001,
                        "详情操作按钮未还原0.2.0默认薄白三态");
                    Require(!keys.Any(key => ReferenceEquals(fill, dark[key])), "详情操作按钮仍接共享玻璃");
                    if (index < 3) platform[index] = fill.FallbackColor;
                    else Require(fill.FallbackColor == platform[index - 3], "连播勾选底色未按回未勾选的三档");
                    reads.Add($"{ThemeHost.Current.Id}/{handle}/{states[index]}: 平台默认底 {fill.FallbackColor}");
                }
            }
            finally { VisualStateManager.GoToState(control, restore, false); }
            Brush? Fill() => Descendants(control).OfType<ContentPresenter>()
                .First(presenter => presenter.Name == "ContentPresenter").Background;
        }

        async Task CheckStatesAsync(Control control, bool circle, bool shots)
        {
            control.ApplyTemplate();
            var handle = AutomationProperties.GetAutomationId(control);
            if (string.IsNullOrEmpty(handle)) handle = control.Name;
            var states = control is ToggleButton
                ? new[] { "Normal", "PointerOver", "Pressed", "Checked", "CheckedPointerOver", "CheckedPressed" }
                : new[] { "Normal", "PointerOver", "Pressed" };
            var restore = control is ToggleButton { IsChecked: true } ? "Checked" : "Normal";
            try
            {
                for (var index = 0; index < states.Length; index++)
                {
                    Require(VisualStateManager.GoToState(control, states[index], false), "模板状态不存在：" + states[index]);
                    var expected = dark[keys[index % 3]];
                    await UntilAsync(() => ReferenceEquals(Fill(), expected));
                    Require(Fill() is AcrylicBrush, "模板实际绘制的背景不是亚克力");
                    Require(!ReferenceEquals(Fill(), dark["EgSurfaceBrush"]), "反例未拒绝实色按钮背景");
                    if (circle)
                    {
                        var ellipse = Descendants(control).OfType<Ellipse>().Single(shape => shape.Name == "Circle");
                        Require(control.Width == 48 && control.Height == 48 && ellipse.StrokeThickness == 2,
                            "翻页圆钮尺寸或描边改变");
                    }
                    reads.Add($"{ThemeHost.Current.Id}/{control.Name}/{AutomationProperties.GetAutomationId(control)}/{states[index]}: 实际刷子={keys[index % 3]}");
                    if (shots) await SaveProbeScreenAsync($"acrylic-state-{handle}-{states[index]}-screen.png");
                }
            }
            finally { VisualStateManager.GoToState(control, restore, false); }
            Brush? Fill() => circle
                ? Descendants(control).OfType<Ellipse>().Single(shape => shape.Name == "Circle").Fill
                : Descendants(control).OfType<ContentPresenter>().First(presenter => presenter.Name == "ContentPresenter").Background;
        }
    }
}
