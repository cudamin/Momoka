using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotCalendarWiringTests
{
    internal static void Register()
    {
        Test("日历展开探针：等待焦点滚动与展开布局稳定后才比较原偏移", () =>
        {
            var probe = File.ReadAllText(Path.Combine(Root(), "src/Momoka.Shell/ShellNavigationProbe.Calendar.cs"));
            var bring = probe.IndexOf("more.StartBringIntoView(", StringComparison.Ordinal);
            var settleBefore = probe.IndexOf("await SettleCalendarExpansionAsync(\"展开前\")", bring, StringComparison.Ordinal);
            var capture = probe.IndexOf("var offset = scroll.VerticalOffset;", bring, StringComparison.Ordinal);
            var invoke = probe.IndexOf("InvokeCalendarButton(more);", capture, StringComparison.Ordinal);
            var settleAfter = probe.IndexOf("await SettleCalendarExpansionAsync(\"展开后\")", invoke, StringComparison.Ordinal);
            var compare = probe.IndexOf("Math.Abs(scroll.VerticalOffset - offset) < 2", invoke, StringComparison.Ordinal);
            Assert.True(bring >= 0 && settleBefore > bring && capture > settleBefore
                && invoke > capture && settleAfter > invoke && compare > settleAfter,
                "焦点和BringIntoView仍在途时不能记录展开基线，展开后也须等实际布局完成");
            Assert.Contains("ProbeLayoutStability.WaitAsync", probe);
            Assert.Contains("calendar-expansion-observations.txt", probe);
            Assert.Contains("scroll.ViewChanged -= OnExpansionViewChanged", probe);
        });
        Test("日历更多安排只由展开键带出，隐藏、换月同步停表，月历切换时不重叠", () =>
        {
            var page = Read("MoviePilotCalendarPage.xaml.cs");
            var click = Between(page, "more.Click +=", "var offset = day.DayNumber");
            Assert.Contains("!ReferenceEquals(current, cell)", click);
            Assert.Contains("cell.Expanded && HomeMotion.AnimationsEnabled && HomeMotion.CurrentBoard(MonthGrid) is null", click);
            Assert.Contains("!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast", click);
            Assert.Contains("HomeMotion.RevealSection(extraCards, 160, -4)", click);
            Assert.DoesNotContain("HomeMotion.RevealSection(", Between(page, "private void SyncDay(", "private void FocusCalendar("));
            Assert.Contains("HomeMotion.Stop(cell.ExtraCards)", Between(page, "private void ClearMonth(", "private void ReleaseImages("));
            Assert.Contains("HomeMotion.Stop(cell.ExtraCards)", Between(page, "private void SyncDay(", "private void SyncCards("));
            var probe = File.ReadAllText(Path.Combine(Root(), "src/Momoka.Shell/ShellNavigationProbe.Calendar.cs"));
            Assert.Contains("await CheckExtraCardsAsync(page, crowdedDay, more, scroll);", probe);
            Assert.Contains("() => InvokeCalendarButton(more)", probe);
            Assert.Contains("CalendarCards(day).Take(5).SequenceEqual(preview)", probe);
        });
        Test("MP 日历接线：侧栏真实入口与页面 Tag 指向同一目的地", () =>
        {
            var xaml = XDocument.Load(Path.Combine(Root(), "src/Momoka.Shell/Views/ShellPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var item = xaml.Descendants().Single(element => element.Attribute(x + "Name")?.Value == "SidebarMoviePilotCalendar");
            Assert.Equal("NavigationViewItem", item.Name.LocalName);
            Assert.Equal("日历", item.Attribute("Content")?.Value);
            Assert.Equal("moviepilot:calendar", item.Attribute("Tag")?.Value);
            Assert.Equal("Collapsed", item.Attribute("Visibility")?.Value);
            var page = Read("MoviePilotCalendarPage.xaml.cs");
            Assert.Contains("Destination = \"moviepilot:calendar\"", page);
            Assert.Contains("Tag = Destination;", page);
            var sidebar = Read("ShellPage.Sidebar.cs");
            Assert.Contains("SidebarMoviePilotCalendar.Visibility = CalendarAvailable ? Visibility.Visible : Visibility.Collapsed", sidebar);
            Assert.Contains("MoviePilotCalendarPage.Destination when CalendarAvailable => SidebarMoviePilotCalendar", sidebar);
        });

        Test("MP 日历接线：直接导航再次核对可用性且不依赖媒体服务器登录", () =>
        {
            var shell = Read("ShellPage.xaml.cs");
            var start = shell.IndexOf("if (tag == MoviePilotCalendarPage.Destination)", StringComparison.Ordinal);
            var end = shell.IndexOf("return;", start, StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start);
            Assert.Contains("if (!CalendarAvailable) return;", shell[start..(end + 7)]);
            var block = shell[start..shell.IndexOf("// MoviePilot 的两条订阅入口", start, StringComparison.Ordinal)];
            Assert.Contains("Open(typeof(MoviePilotCalendarPage)", block);
            Assert.DoesNotContain("_session", block);
            var moviePilot = Read("ShellPage.MoviePilot.cs");
            var availability = moviePilot[moviePilot.IndexOf("private bool CalendarAvailable", StringComparison.Ordinal)..];
            availability = availability[..availability.IndexOf(';')];
            Assert.Contains("private bool CalendarAvailable => _settings is { } settings", availability);
            Assert.Contains("&& (MoviePilotCalendarViewModel.HasMoviePilot(_moviePilotService, settings.Settings.MoviePilot)", availability);
            Assert.Contains("|| MoviePilotCalendarViewModel.HasAniBt(settings.Settings.MoviePilot))", availability);
            Assert.DoesNotContain("_session", availability);
            Assert.Contains("GetRequiredService<Momoka.AniBt.AniBtClient>()", block);
        });

        Test("MP 日历接线：设置关闭当场退页并清理双向历史", () =>
        {
            var source = Read("ShellPage.MoviePilot.cs");
            Assert.Contains("CalendarChanged += OnMoviePilotCalendarChanged", source);
            Assert.Contains("CalendarChanged -= OnMoviePilotCalendarChanged", source);
            var start = source.IndexOf("private void OnMoviePilotCalendarChanged", StringComparison.Ordinal);
            var handler = source[start..source.IndexOf("private void OnMoviePilotAvailabilityChanged", start, StringComparison.Ordinal)];
            Assert.Contains("SyncSidebar();", handler);
            Assert.Contains("ContentFrame.Content is MoviePilotCalendarPage calendar", handler);
            Assert.Contains("if (CalendarAvailable) calendar.ViewModel.RefreshSources()", handler);
            Assert.Contains("GoTo(\"home\")", handler);
            Assert.Contains("PruneMoviePilotHistory();", handler);
            Assert.Contains("SyncChrome();", handler);
            Assert.Contains("type == typeof(MoviePilotCalendarPage)", source);
            var prune = source[source.IndexOf("private void PruneMoviePilotHistory()", StringComparison.Ordinal)..];
            Assert.Contains("IsUnavailableMoviePilotPage(ContentFrame.BackStack[index].SourcePageType)", prune);
            Assert.Contains("IsUnavailableMoviePilotPage(ContentFrame.ForwardStack[index].SourcePageType)", prune);
            Assert.Contains("_backTrails.RemoveAt(index)", prune);
            Assert.Contains("_forwardTrails.RemoveAt(index)", prune);
        });

        Test("MP 日历接线：启动后台刷新只在开关开启时跑一趟并写入缓存", () =>
        {
            var moviePilot = Read("ShellPage.MoviePilot.cs");
            var start = moviePilot.IndexOf("private async Task RefreshCalendarOnStartupAsync", StringComparison.Ordinal);
            Assert.True(start >= 0, "缺少启动后台刷新入口");
            var block = moviePilot[start..moviePilot.IndexOf("private void OnMoviePilotHistoryCapabilitiesChanged", start, StringComparison.Ordinal)];
            Assert.Contains("_moviePilotCalendarRefreshStarted", block);
            Assert.Contains("_moviePilotCalendarRefreshOnLaunch", block);
            Assert.Contains("CalendarEnabled", block);
            Assert.Contains("CalendarAsync(start, end, refresh.Token)", block);
            Assert.Contains("_moviePilotCalendarRefreshOnLaunch = Settings.MoviePilot.CalendarEnabled && Settings.MoviePilot.CalendarRefreshOnStartup", moviePilot);
            Assert.Contains("_ = RefreshCalendarOnStartupAsync(service);", moviePilot);
            Assert.Contains("_moviePilotCalendarRefresh?.Cancel();", moviePilot);
        });

        Test("MP 日历接线：Attach 与离页共用 Release，取消并退订重画", () =>
        {
            var page = Read("MoviePilotCalendarPage.xaml.cs");
            var attach = page[page.IndexOf("internal void Attach(", StringComparison.Ordinal)..];
            attach = attach[..attach.IndexOf("protected override void OnNavigatedFrom", StringComparison.Ordinal)];
            Assert.True(attach.IndexOf("Release();", StringComparison.Ordinal) < attach.IndexOf("_request = request", StringComparison.Ordinal));
            Assert.Contains("ViewModel.Changed += OnChanged", attach);
            Assert.Contains("ViewModel.Attach(request.Service, request.Settings, request.AniBt)", attach);
            var leave = page[page.IndexOf("protected override void OnNavigatedFrom", StringComparison.Ordinal)..];
            leave = leave[..leave.IndexOf("private void OnChanged", StringComparison.Ordinal)];
            Assert.Contains("Release();", leave);
            Assert.Contains("ViewModel.Changed -= OnChanged", leave);
            Assert.Contains("ViewModel.Release();", leave);
            Assert.Contains("ClearMonth();", leave);
            Assert.Contains("ReleaseImages();", leave);
            var clear = page[page.IndexOf("private void ClearMonth()", StringComparison.Ordinal)..];
            clear = clear[..clear.IndexOf("private void ReleaseImages()", StringComparison.Ordinal)];
            Assert.Contains("cell.Cards.Children.Concat(cell.ExtraCards.Children)", clear);
            Assert.Contains("card.Release();", clear);
            Assert.Contains("_days.Clear();", clear);
            Assert.Contains("MonthGrid.Children.Clear();", clear);
        });

        Test("日历月视图：月份操作、单选筛选与提示条接线，七列不横滚", () =>
        {
            var page = XDocument.Load(Path.Combine(Root(), "src/Momoka.Shell/Views/MoviePilotCalendarPage.xaml"));
            var filters = Named(page, "MediaType");
            Assert.Equal("SearchSourceTabs", filters.Name.LocalName);
            Assert.Equal("OnMediaTypeChanged", filters.Attribute("SelectionChanged")?.Value);
            var choices = filters.Elements().Where(element => element.Name.LocalName == "SegmentedItem").ToArray();
            Assert.Equal(3, choices.Length);
            Assert.True(choices.Select(element => element.Attribute("Content")?.Value).SequenceEqual(new[] { "全部", "电影", "电视剧" }));
            Assert.True(page.Descendants().Any(element => element.Attribute("Source")?.Value == "ms-appx:///Theme/SegmentedTabs.xaml"));
            foreach (var tabs in new[] { filters, Named(page, "CalendarSources") })
            {
                Assert.Equal("{StaticResource EgSegmentedTabsStyle}", tabs.Attribute("Style")?.Value);
                Assert.Equal("{StaticResource EgSegmentedTabItemStyle}", tabs.Attribute("ItemContainerStyle")?.Value);
                var resources = tabs.Elements().Single(node => node.Name.LocalName == "SearchSourceTabs.Resources");
                Assert.Equal("ms-appx:///Theme/SegmentedTabColors.xaml", resources.Elements().Single().Attribute("Source")?.Value);
                Assert.True(tabs.Elements().Except([resources]).All(element => element.Name.LocalName == "SegmentedItem" && element.Attribute("Style") is null));
            }
            foreach (var (name, handler) in new[] { ("PreviousMonth", "OnPreviousMonth"), ("NextMonth", "OnNextMonth"), ("CurrentMonth", "OnToday"), ("RefreshCalendar", "OnRefresh"), ("RetryCalendar", "OnRetry") })
                Assert.Equal(handler, Named(page, name).Attribute("Click")?.Value);
            var actions = Named(page, "MonthActions");
            Assert.True(actions.Elements().Select(Name).SequenceEqual(new[] { "PreviousMonth", "NextMonth" }));
            var today = Named(page, "CurrentMonth");
            Assert.Equal("MenuFlyoutItem", today.Name.LocalName);
            Assert.Equal("回到今天", today.Attribute("Text")?.Value);
            var refresh = Named(page, "RefreshCalendar");
            Assert.True(ReferenceEquals(today.Parent, refresh.Parent));
            Assert.Equal("MenuFlyoutItem", refresh.Name.LocalName);
            Assert.True(refresh.Ancestors().Any(element => element.Name.LocalName == "Page.ContextFlyout"));
            Assert.True(refresh.Attribute("KeyboardAcceleratorTextOverride") is null, "日历菜单不能固定显示出厂键");
            Assert.False(page.Descendants().Any(element => element.Name.LocalName == "KeyboardAccelerator"),
                "刷新由外壳派发，日历不能再注册一份固定键");
            Assert.Equal("OnCalendarMenuOpening", refresh.Parent?.Attribute("Opening")?.Value);
            var source = Read("MoviePilotCalendarPage.xaml.cs");
            Assert.Contains("ShortcutCatalog.Resolve(settings.Settings.Shortcuts.Bindings)[\"browse-refresh\"]", source);
            Assert.Contains("RefreshCalendar.KeyboardAcceleratorTextOverride = key.IsEmpty", source);
            Assert.Contains("return calendar.RefreshMonth;", Read("BrowseShortcutInput.cs"));
            Assert.True(Named(page, "RetryCalendar").Ancestors().Any(element => element.Name.LocalName == "InfoBar.ActionButton"));
            var scroll = Named(page, "CalendarScroll");
            Assert.Equal("Disabled", scroll.Attribute("HorizontalScrollMode")?.Value);
            Assert.Equal("Disabled", scroll.Attribute("HorizontalScrollBarVisibility")?.Value);
            Assert.True(Named(page, "MonthGrid").Ancestors().Contains(scroll));
            Assert.False(page.Descendants().Any(element => element.Name.LocalName is "ComboBox" or "ComboBoxItem"));
            Assert.False(page.Descendants().Any(element => Name(element) is "SelectedDayTitle" or "DaySummary" or "DayEvents"));
        });

        Test("日历页头：月份与统计自动换行，窄窗把整组操作移至下一行", () =>
        {
            var page = XDocument.Load(Path.Combine(Root(), "src/Momoka.Shell/Views/MoviePilotCalendarPage.xaml"));
            var heading = Named(page, "MonthHeading");
            var month = Named(page, "MonthTitle");
            var summary = Named(page, "MonthSummary");
            var actions = Named(page, "MonthActions");
            Assert.Equal("WrapRow", heading.Name.LocalName);
            Assert.Equal(heading, month.Parent);
            Assert.Equal(heading, summary.Parent);
            Assert.Equal("{StaticResource EgPageTitleStyle}", month.Attribute("Style")?.Value);
            Assert.Equal("Level1", month.Attribute("AutomationProperties.HeadingLevel")?.Value);
            Assert.Equal("{StaticResource EgCaptionStyle}", summary.Attribute("Style")?.Value);
            Assert.Equal("Polite", summary.Attribute("AutomationProperties.LiveSetting")?.Value);
            Assert.Equal(heading.Parent, actions.Parent);
            Assert.Equal("1", actions.Attribute("Grid.Column")?.Value);
            Assert.Equal("OnToolbarSizeChanged", Named(page, "CalendarLayout").Attribute("SizeChanged")?.Value);
            var resize = Between(Read("MoviePilotCalendarPage.xaml.cs"), "private void OnToolbarSizeChanged(", "private void OnPreviousMonth(");
            Assert.Contains("Grid.SetRow(MonthActions, compact ? 1 : 0)", resize);
            Assert.Contains("Grid.SetColumn(MonthActions, compact ? 0 : 1)", resize);
            Assert.Contains("Grid.SetColumnSpan(MonthHeading, compact ? 2 : 1)", resize);
        });

        Test("MP 日历日格：事件卡直接在日期内排列，超过五项只展开该天", () =>
        {
            var page = Read("MoviePilotCalendarPage.xaml.cs");
            var render = Between(page, "private void BuildMonth(", "private Border Cell(");
            Assert.DoesNotContain("MonthGrid.MinWidth", page);
            Assert.DoesNotContain("MonthGrid.Width", page);
            Assert.Contains("cell.Expanded = !cell.Expanded", render);
            Assert.Contains("SyncDay(day, cell, cell.Entries)", render);
            Assert.Contains("Grid.SetColumn(border, offset % 7)", render);
            Assert.Contains("Grid.SetRow(border, 1 + (offset / 7))", render);
            var sync = Between(page, "private void SyncDay(", "private void FocusCalendar(");
            Assert.Contains("MoviePilotCalendarLayout.VisibleCount(entries.Count, false)", sync);
            Assert.Contains("SyncCards(cell.Cards, entries, 0, preview)", sync);
            Assert.Contains("SyncCards(cell.ExtraCards, entries, preview, cell.Expanded ? entries.Count - preview : 0)", sync);
            Assert.Contains("existing.Update(entry, LoadImageAsync, token)", sync);
            Assert.DoesNotContain("ReloadAsync(", sync);
            Assert.DoesNotContain("SelectDate(", page);
        });

        Test("MP 日历日格：今天整格铺设置卡底色，日期不再套圆形徽标", () =>
        {
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var xaml = XDocument.Load(Path.Combine(Root(), "src/Momoka.Shell/Views/MoviePilotCalendarPage.xaml"));
            XElement Keyed(string key) => xaml.Descendants().Single(element => element.Attribute(x + "Key")?.Value == key);
            Assert.False(xaml.Descendants().Any(element => element.Attribute(x + "Key")?.Value == "CalendarTodayBadgeStyle"),
                "圆形徽标样式必须退役");
            var cell = Keyed("CalendarTodayCellStyle");
            Assert.Equal("Border", cell.Attribute("TargetType")?.Value);
            Assert.Equal("{StaticResource CalendarDayCellStyle}", cell.Attribute("BasedOn")?.Value);
            Assert.Equal("{ThemeResource EgSettingsCardBrush}", cell.Elements()
                .Single(setter => setter.Attribute("Property")?.Value == "Background").Attribute("Value")?.Value);
            Assert.False(Keyed("CalendarDayCellStyle").Elements().Any(setter => setter.Attribute("Property")?.Value == "Background"),
                "普通日格不能一起铺今天的底色");
            Assert.Equal("{StaticResource EgCaptionStyle}", Keyed("CalendarWeekdayStyle").Attribute("BasedOn")?.Value);
            Assert.Equal("{StaticResource EgSubheadStyle}", Keyed("CalendarDateStyle").Attribute("BasedOn")?.Value);
            Assert.Equal("{ThemeResource EgTextDimBrush}", Keyed("CalendarAdjacentDateStyle").Elements()
                .Single(setter => setter.Attribute("Property")?.Value == "Foreground").Attribute("Value")?.Value);
            var date = Keyed("CalendarTodayDateStyle");
            Assert.Equal("{ThemeResource AccentTextFillColorPrimaryBrush}", date.Elements()
                .Single(setter => setter.Attribute("Property")?.Value == "Foreground").Attribute("Value")?.Value);
            var page = Read("MoviePilotCalendarPage.xaml.cs");
            var render = Between(page, "private void BuildMonth(", "private Border Cell(");
            Assert.Contains("if (isToday) border.Style = (Style)Resources[\"CalendarTodayCellStyle\"];", render);
            Assert.DoesNotContain("CalendarTodayBadgeStyle", page);
            Assert.DoesNotContain("EgPill28CornerRadius", page);
            var badge = Between(render, "var badge = new Border", "var cards = new StackPanel");
            Assert.Contains("Child = dayText", badge);
            Assert.DoesNotContain("CornerRadius", badge);
            Assert.DoesNotContain("Background", badge);
            Assert.Null(Named(xaml, "MonthGrid").Attribute("BorderThickness"));
            var dayCell = Between(page, "private Border Cell(", "private void SyncDay(");
            Assert.Contains("BorderThickness = new Thickness(0, 1, 0, 0)", dayCell);
        });

        Test("MP 日历事件卡：同格海报、标题、集数、入库和更新时间均有原生展示", () =>
        {
            var card = XDocument.Load(Path.Combine(Root(), "src/Momoka.Shell/Views/MoviePilotCalendarEventCard.xaml"));
            var names = card.Descendants().Select(Name).Where(name => name is not null).ToHashSet();
            foreach (var name in new[] { "PosterImage", "PosterPlaceholder", "EventTitle", "EpisodeText", "LibraryText", "UpdatedText", "RuntimeText" })
                Assert.True(names.Contains(name), "事件卡缺少 " + name);
            var poster = card.Descendants().Single(element => Name(element) == "PosterImage");
            Assert.Equal("UniformToFill", poster.Attribute("Stretch")?.Value);
            var posterFrame = poster.Ancestors().First(element => element.Name.LocalName == "Border");
            Assert.Equal("32", posterFrame.Attribute("Width")?.Value);
            Assert.Equal("48", posterFrame.Attribute("Height")?.Value);
            var title = card.Descendants().Single(element => Name(element) == "EventTitle");
            Assert.Equal("Wrap", title.Attribute("TextWrapping")?.Value);
            Assert.Equal("3", title.Attribute("MaxLines")?.Value);
            Assert.Equal("CharacterEllipsis", title.Attribute("TextTrimming")?.Value);

            var source = Read("MoviePilotCalendarEventCard.xaml.cs");
            Assert.Contains("MoviePilotCalendarPresentation.EpisodeLabel(entry, UiText.Translate)", source);
            Assert.Contains("MoviePilotCalendarPresentation.LibraryState(entry)", source);
            Assert.Contains("MoviePilotCalendarPresentation.LibraryStateText(entry)", source);
            Assert.Contains("MoviePilotCalendarPresentation.UpdatedText(entry, DateTimeOffset.Now, UiText.Translate)", source);
            Assert.Contains("SetDetail(UpdatedText, updated.Replace(", source);
            Assert.Contains("AutomationProperties.SetName(this, description)", source);
            Assert.Contains("ToolTipService.SetToolTip(this, description)", source);
            Assert.DoesNotContain("CompletedEpisodes", source);
            Assert.DoesNotContain("MissingEpisodes", source);
        });

        Test("日历事件卡：共享卡面和文字层级，集数与时长并排，入库与更新自动换行", () =>
        {
            var xaml = XDocument.Load(Path.Combine(Root(), "src/Momoka.Shell/Views/MoviePilotCalendarEventCard.xaml"));
            var card = Named(xaml, "CardSurface");
            Assert.Equal("{ThemeResource EgCardFillBrush}", card.Attribute("Background")?.Value);
            Assert.Equal("{ThemeResource EgCardStrokeBrush}", card.Attribute("BorderBrush")?.Value);
            Assert.Equal("{StaticResource EgCardBorderThickness}", card.Attribute("BorderThickness")?.Value);
            Assert.Equal("{StaticResource EgListRowCornerRadius}", card.Attribute("CornerRadius")?.Value);
            Assert.Equal("{StaticResource EgSmallArtworkCornerRadius}", Named(xaml, "PosterFrame").Attribute("CornerRadius")?.Value);
            Assert.Equal("{StaticResource EgBodyStyle}", Named(xaml, "EventTitle").Attribute("Style")?.Value);
            Assert.Equal("SemiBold", Named(xaml, "EventTitle").Attribute("FontWeight")?.Value);
            var episodes = Named(xaml, "EpisodeRow");
            var library = Named(xaml, "LibraryRow");
            Assert.Equal("WrapRow", episodes.Name.LocalName);
            Assert.Equal("WrapRow", library.Name.LocalName);
            Assert.Equal("1", episodes.Attribute("Grid.Column")?.Value);
            Assert.Equal("1", library.Attribute("Grid.Column")?.Value);
            Assert.True(episodes.Elements().Select(Name).SequenceEqual(new[] { "EpisodeText", "RuntimeText" }));
            Assert.True(library.Elements().Select(Name).SequenceEqual(new[] { "LibraryText", "UpdatedText" }));
            foreach (var label in episodes.Elements().Concat(library.Elements()))
            {
                Assert.Equal("{StaticResource EgCaptionStyle}", label.Attribute("Style")?.Value);
                Assert.Equal("Wrap", label.Attribute("TextWrapping")?.Value);
                Assert.Null(label.Attribute("MaxLines"));
                Assert.Null(label.Attribute("FontSize"));
            }
        });

        Test("日历事件卡：缩放只重排现有控件，不重新读取或销毁卡片", () =>
        {
            var source = Read("MoviePilotCalendarEventCard.xaml.cs");
            var resize = Between(source, "private void OnCardSizeChanged(", "internal bool Matches(");
            Assert.Contains("Math.Abs(width - _layoutWidth) < 0.5", resize);
            Assert.Contains("MoviePilotCalendarLayout.FitCard(width)", resize);
            Assert.Contains("PosterFrame.Height = layout.PosterWidth * 1.5", resize);
            Assert.Contains("MoviePilotCalendarLayout.NeedsPosterRow(width, _detailSize)", resize);
            Assert.Contains("SetFullWidth(EventTitle, layout.Stacked)", resize);
            Assert.Contains("SetFullWidth(EpisodeRow, vertical || layout.PosterWidth == 0)", resize);
            Assert.Contains("SetFullWidth(LibraryRow, layout.Stacked)", resize);
            Assert.Contains("Grid.SetColumnSpan(PosterFrame, vertical ? 2 : 1)", resize);
            Assert.Contains("UpdateDetailVisibility()", resize);
            foreach (var forbidden in new[] { "LoadImageAsync", "Release(", "Attach(", "RenderMonth(", "DecodeAsync" })
                Assert.DoesNotContain(forbidden, resize);
            var xaml = XDocument.Load(Path.Combine(Root(), "src/Momoka.Shell/Views/MoviePilotCalendarEventCard.xaml"));
            var details = Between(source, "private void UpdateDetailVisibility()", "private void OnPosterViewportChanged(");
            Assert.Contains("LibraryRow.Visibility = LibraryText.Visibility == Visibility.Visible || UpdatedText.Visibility == Visibility.Visible", details);
            Assert.False(xaml.Descendants().Any(element => element.Name.LocalName == "Viewbox"));
        });

        Test("MP 日历事件卡：离页取消旧海报，迟到读取不能覆盖重用的卡片", () =>
        {
            var source = Read("MoviePilotCalendarEventCard.xaml.cs");
            Assert.Contains("PosterFrame.EffectiveViewportChanged += OnPosterViewportChanged", source);
            var poster = Between(source, "private void StartVisiblePoster()", "private async Task LoadImageAsync(");
            Assert.Contains("if (!_inViewport || PosterFrame.Visibility != Visibility.Visible || _posterAttempted", poster);
            Assert.Contains("CancellationTokenSource.CreateLinkedTokenSource(_posterLifetime)", poster);
            Assert.Contains("!ReferenceEquals(_load, pending) || pending.IsCancellationRequested", source);
            Assert.Contains("_load?.Cancel();", source);
            Assert.Contains("_load?.Dispose();", source);
            Assert.Contains("PosterImage.Source = null;", source);
            Assert.Contains("PosterPlaceholder.Visibility = Visibility.Visible;", source);
        });

        Test("MP 日历海报：相同空列表短路前仍撤销旧图片归属并捕获新连接", () =>
        {
            var changed = Between(Read("MoviePilotCalendarPage.xaml.cs"), "private void OnChanged()", "private void SyncToolbar(");
            Assert.Contains("_renderedSourceRevision != ViewModel.SourceRevision", changed);
            var ownership = changed.IndexOf("if (ownershipChanged)", StringComparison.Ordinal);
            var clear = changed.IndexOf("ReleaseImages();", ownership, StringComparison.Ordinal);
            var lifetime = changed.IndexOf("_imagesLifetime = new CancellationTokenSource();", clear, StringComparison.Ordinal);
            var capture = changed.IndexOf("request.Service?.CaptureImageFetcher()", lifetime, StringComparison.Ordinal);
            var reuse = changed.IndexOf("ReferenceEquals(_renderedEntries, entries)", StringComparison.Ordinal);
            Assert.True(ownership >= 0 && clear > ownership && lifetime > clear && capture > lifetime && reuse > capture,
                "空数组可能复用同一实例，不能先短路再更新海报的连接归属");
            var release = Between(Read("MoviePilotCalendarPage.xaml.cs"), "private void ReleaseImages()", "private void BuildMonth(");
            Assert.Contains("_imagesLifetime?.Cancel();", release);
            Assert.Contains("_images.Clear();", release);
            Assert.Contains("_fetchImage = null;", release);
        });

        Test("AniBT 日历：来源控件、独立封面和播出标签接入，卡片收起订阅专有字段", () =>
        {
            var xaml = XDocument.Load(Path.Combine(Root(), "src/Momoka.Shell/Views/MoviePilotCalendarPage.xaml"));
            var sources = Named(xaml, "CalendarSources");
            var choices = sources.Elements().Where(element => element.Name.LocalName == "SegmentedItem").ToArray();
            Assert.True(choices.Select(element => element.Attribute("Content")?.Value).SequenceEqual(new[] { "MoviePilot 订阅", "AniBT 番剧" }));
            Assert.Equal("OnSourceChanged", sources.Attribute("SelectionChanged")?.Value);
            var page = Read("MoviePilotCalendarPage.xaml.cs");
            Assert.Contains("AniBtCalendarSource.Visibility = ViewModel.AniBtAvailable", page);
            Assert.Contains("ViewModel.SelectSource((CalendarSource)CalendarSources.SelectedIndex)", page);
            Assert.Contains("request.AniBt.CalendarCoverAsync", page);
            var card = Between(Read("MoviePilotCalendarEventCard.xaml.cs"), "private void PresentAnime(", "private void PresentDetails(");
            Assert.Contains("PresentDetails(entry.AiringAt", card);
            Assert.Contains("entry.AiringAt is { } airing", card);
            Assert.Contains("entry.IsPremiere", card);
        });

        Test("MP 日历海报：只通过捕获连接读取 HTTP 图片，不让 Image 直接发请求", () =>
        {
            var page = Read("MoviePilotCalendarPage.xaml.cs");
            var load = Between(page, "private Task<BitmapImage?> LoadImageAsync(", "private static async Task<BitmapImage?> ReadImageAsync(");
            var absolute = load.IndexOf("!Uri.TryCreate(url, UriKind.Absolute, out var image)", StringComparison.Ordinal);
            var scheme = load.IndexOf("image.Scheme is not (\"http\" or \"https\")", StringComparison.Ordinal);
            var reject = load.IndexOf("return Task.FromResult<BitmapImage?>(null)", StringComparison.Ordinal);
            var fetch = load.IndexOf("ReadImageAsync(url, _fetchImage, _imagesLifetime.Token)", StringComparison.Ordinal);
            Assert.True(absolute >= 0 && scheme > absolute && reject > scheme && fetch > reject,
                "本地文件、自定义协议和相对路径必须在读取图片之前拒绝");
            var read = Between(page, "private static async Task<BitmapImage?> ReadImageAsync(", "private void OnToolbarSizeChanged(");
            Assert.Contains("await PosterSlots.WaitAsync(token)", read);
            Assert.Contains("await fetch(url, token)", read);
            Assert.Contains("PosterLoader.DecodeAsync(bytes, 56)", read);
            Assert.Contains("token.ThrowIfCancellationRequested();", read);
            Assert.Contains("CaptureImageFetcher()", page);
            Assert.DoesNotContain("UriSource", page);
            Assert.DoesNotContain("UriSource", Read("MoviePilotCalendarEventCard.xaml.cs"));
            var card = XDocument.Load(Path.Combine(Root(), "src/Momoka.Shell/Views/MoviePilotCalendarEventCard.xaml"));
            Assert.True(card.Descendants().Where(element => element.Name.LocalName == "Image").All(element => element.Attribute("Source") is null),
                "海报只能使用受连接所有权保护的读取结果");
        });
    }

    private static string? Name(XElement element) => element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value;

    private static XElement Named(XDocument document, string name) => document.Descendants().Single(element => Name(element) == name);

    private static string Between(string source, string begin, string end)
    {
        var start = source.IndexOf(begin, StringComparison.Ordinal);
        Assert.True(start >= 0, "缺少生产方法 " + begin);
        var finish = source.IndexOf(end, start + begin.Length, StringComparison.Ordinal);
        Assert.True(finish > start, "缺少生产方法边界 " + end);
        return source[start..finish];
    }

    private static string Read(string file) => File.ReadAllText(Path.Combine(Root(), "src/Momoka.Shell/Views", file));

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new AssertionException("找不到本次编译所属的工作树");
    }
}
