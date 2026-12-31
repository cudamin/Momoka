using System.Net;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Interop;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.Foundation;
using Windows.Storage.Streams;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 只借正在运行的探针窗口量标题栏，不挂播放器。Loaded 前要先接好所需的标题通知。
    private ShellPage AddSidebarShell(Fixture fixture, bool forwardTitleStrip = false)
    {
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        if (forwardTitleStrip) fixture.Actions.TitleStripChanged = shell.SetTitleStrip;
        Field(shell, "_window", _window);
        _root.Children.Add(shell);
        return shell;
    }

    private static async Task EnterSidebarAsync(ShellPage shell)
    {
        await (Task)Call(shell, "EnterShellAsync")!;
        await UntilAsync(() => shell.ActiveContentReady);
        await LayoutAsync(shell);
    }

    private void RemoveNavigatingSidebar(ShellPage shell)
    {
        Call(shell, "StopMoviePilotMonitoring");
        // 激活搜索或断线时可能仍在 Navigating。只释放当前页，ReleaseContent 清栈会被 WinUI 以 0x800710DD 拒绝。
        if (shell.Pages.Content is IShellContent current) current.Release();
        shell.SignInRoot.Detach();
        Field(shell, "_window", null);
        _root.Children.Remove(shell);
    }

    private async Task TitleSearchNavigationAsync()
    {
        var original = HomeMotion.PreferenceLevel;
        var gpu = HomeMotion.GpuPreferenceEnabled;
        var checks = new List<object>();
        try
        {
            foreach (var level in new[] { UiAnimationLevel.Full, UiAnimationLevel.Reduced, UiAnimationLevel.Off })
            {
                using var fixture = CreateFixture();
                fixture.Settings.Ui.AnimationLevel = level;
                fixture.Settings.Ui.GpuAnimationsEnabled = gpu;
                fixture.Settings.AggregateMode = false;
                fixture.Settings.Ui.ShowHomeBanner = false;
                Require(!fixture.Settings.MoviePilot.Enabled, "匿名新用户应默认关闭 MoviePilot");
                var image = await FixtureImageAsync(400, 600);
                fixture.Transport.Reply = HomeReplies(_ => image, latest: [], resume: [], views: [ProbeLibrary("focus", "匿名片库")]);
                var shell = AddSidebarShell(fixture);
                try
                {
                    HomeMotion.ApplyPreference(level, gpu);
                    await LayoutAtClientSizeAsync(shell, 1280, 800);
                    await fixture.SelectAsync();
                    await EnterSidebarAsync(shell);
                    var frame = shell.Pages;
                    var home = Get<NavigationViewItem>(shell, "SidebarHome");
                    Require(shell.TryOpenLibrary("focus"), "未找到匿名片库");
                    await UntilAsync(() => frame.Content is LibraryPage { IsReady: true, IsLoaded: true } grid
                        && !grid.SearchState.IsSearch && grid.ViewModel.Cards.Count > 0 && grid.ViewModel.NavigationReuseEligible);
                    // 先离开再返回，确认 Frame 里确实有已加载的根页，避免只测到第二个新页。
                    var cached = (LibraryPage)frame.Content;
                    SelectSidebarItem(home);
                    await UntilAsync(() => frame.Content is HomePage { IsReady: true } && !cached.IsLoaded);
                    await ReturnAsync(shell);
                    await UntilAsync(() => ReferenceEquals(frame.Content, cached) && cached.IsLoaded && cached.ViewModel.NavigationReuseEligible);
                    await CheckAsync(shell, level, reuse: true);
                    var connection = fixture.Session.Capture().Connection;
                    await UntilAsync(() => RecentSearch.Read(fixture.Settings.Ui, connection).FirstOrDefault()?.Term == "星旅");
                    if (level == UiAnimationLevel.Full) await CheckTitleSourcesAsync(shell, fixture);
                    SelectSidebarItem(home);
                    await UntilAsync(() => frame.Content is HomePage { IsReady: true });
                    await CheckAsync(shell, level, reuse: false);

                    // 带着结果返回，不应把用户的焦点从常驻标题栏拉到搜索框里。
                    SelectSidebarItem(home);
                    await UntilAsync(() => frame.Content is HomePage { IsReady: true });
                    var toggle = Get<Button>(shell, "NavToggleButton");
                    Require(toggle.Focus(FocusState.Keyboard), "标题栏不能获得焦点");
                    await ReturnAsync(shell);
                    await UntilAsync(() => frame.Content is LibraryPage { IsReady: true, IsLoaded: true } results
                        && results.SearchState.IsSearch && results.ViewModel.SearchText == "星旅" && results.ViewModel.Cards.Count == 2);
                    await LayoutAsync(shell);
                    var title = Get<AutoSuggestBox>(shell, "TitleSearchBox");
                    var focus = FocusManager.GetFocusedElement(shell.XamlRoot);
                    Require(PanelVisible(title) && title.Text == "星旅", "返回已有搜索结果后标题栏没有恢复关键词");
                    Require(!((LibraryPage)frame.Content).SearchInputFocused
                        && !Descendants(title).Any(child => ReferenceEquals(child, focus)),
                        "返回已有搜索结果时编辑框抢占了焦点");
                    Require(fixture.Actions.Plays == 0 && fixture.Transport.Requests.All(value => value.StartsWith("GET ", StringComparison.Ordinal)),
                        "标题搜索出现播放或写入");
                }
                finally
                {
                    Call(shell, "StopMoviePilotMonitoring");
                    shell.Favorites.Dispose();
                    RemoveProbeShell(shell);
                }
            }
        }
        finally
        {
            HomeMotion.ApplyPreference(original, gpu);
            ResizeInspect(1420, 980);
            await WritePerformanceEvidenceAsync("title-search.json", checks);
        }

        static async Task ReturnAsync(ShellPage shell)
        {
            // 侧栏主页按设计收起箭头。核对 Alt+← 仍可用，走它和鼠标侧键共用的返回命令。
            await UntilAsync(() => shell.CurrentTag == "home" && shell.Pages.CanGoBack);
            var back = Get<Button>(shell, "BackButton");
            Require(back.Visibility == Visibility.Collapsed && shell.KeyboardAccelerators.Any(key => key.IsEnabled
                && key.Key == Windows.System.VirtualKey.Left && key.Modifiers == Windows.System.VirtualKeyModifiers.Menu),
                "侧栏主页未收起返回箭头或未启用返回快捷键");
            Call(shell, "GoBack");
        }

        async Task CheckAsync(ShellPage shell, UiAnimationLevel level, bool reuse)
        {
            var frame = shell.Pages;
            var title = Get<AutoSuggestBox>(shell, "TitleSearchBox");
            await UntilAsync(() => Get<object?>(Get<BrowsePresentation>(shell, "_browsePresentation"), "_motion") is null
                && title.Visibility == Visibility.Visible && title.ActualWidth > 0);
            await LayoutAsync(title);
            var before = Bounds(title, shell);
            var prior = frame.Content;
            var priorDepth = frame.BackStackDepth;
            Call(shell, "ActivateTitleSearch");
            await LayoutAsync(title);
            Require(title.IsSuggestionListOpen && ReferenceEquals(prior, frame.Content) && priorDepth == frame.BackStackDepth,
                "展开搜索历史时意外离开原页面或改变了导航栈");
            var editor = PanelPart<TextBox>(title, "TextBox");
            var query = PanelPart<Button>(title, "QueryButton");
            editor.Text = "星旅";
            await UntilAsync(() => title.Text == "星旅");
            Require(PanelVisible(query) && query.IsEnabled && shell.CurrentTag != LibraryRequest.SearchTag,
                "标题框输入时提前搜索或查询按钮不可用");
            InvokeButton(query);
            await UntilAsync(() => frame.Content is LibraryPage { IsLoaded: true, IsReady: true } page && page.SearchState.IsSearch);
            var search = (LibraryPage)frame.Content;
            await UntilAsync(() => search.ViewModel.SearchText == "星旅" && search.ViewModel.Cards.Count == 2 && !search.ViewModel.Busy);
            Require(!title.IsSuggestionListOpen && title.Text == "星旅", "首次提交后历史未关闭或关键词丢失");
            var input = Get<AutoSuggestBox>(search, "SearchInput");
            var tabs = Get<ComboBox>(search, "SourceTabs");
            var source = Get<ComboBox>(shell, "TitleSearchSource");
            await LayoutAsync(shell);
            var focused = ReferenceEquals(FocusManager.GetFocusedElement(shell.XamlRoot), editor);
            var reused = ReferenceEquals(prior, search);
            var box = Bounds(title, shell);
            Require(HomeMotion.PreferenceLevel == level && HomeMotion.GpuPreferenceEnabled == gpu, "标题搜索途中改变了动画设置");
            Require(reuse == reused, "没有覆盖预期的搜索页复用路径");
            Require(PanelVisible(title) && !PanelVisible(input) && focused && Math.Abs(box.Width - 600) < 1
                && Math.Abs(box.Left - before.Left) < 1 && Math.Abs(box.Top - before.Top) < 1 && Math.Abs(box.Width - before.Width) < 1
                && Math.Abs(box.Y + box.Height / 2 - 24) < 1.5,
                $"激活搜索前后应只保留固定的标题栏输入框，激活前={before}，激活后={box}，焦点={focused}");
            Require(!PanelVisible(source) && !PanelVisible(tabs) && tabs.SelectedIndex == 0 && editor.Padding.Left < 32,
                "未开启 MoviePilot 时应直接搜索媒体库，不应出现来源选择或给它留空");
            if (reuse) await SaveProbeScreenAsync(level == UiAnimationLevel.Full ? "title-search-reused-screen.png"
                : $"title-search-reused-{level}-screen.png");

            var depth = frame.BackStackDepth;
            Call(shell, "ActivateTitleSearch");
            await LayoutAsync(title);
            Require(ReferenceEquals(search, frame.Content) && frame.BackStackDepth == depth
                && ReferenceEquals(FocusManager.GetFocusedElement(shell.XamlRoot), editor), "再次激活标题搜索时重复导航或未返回原编辑框");
            editor.Text = "星旅续集";
            await UntilAsync(() => search.ViewModel.SearchText == "星旅续集" && search.ViewModel.Cards.Count == 2 && !search.ViewModel.Busy);
            editor.Text = "星旅";
            await UntilAsync(() => title.Text == "星旅");
            InvokeButton(query);
            await LayoutAsync(shell);
            await UntilAsync(() => !search.ViewModel.Busy && search.ViewModel.Cards.Count == 2 && title.Text == "星旅");
            Require(!PanelVisible(source) && !PanelVisible(tabs) && ReferenceEquals(search, frame.Content), "提交查询后出现额外来源栏或重复导航");
            if (reuse && level == UiAnimationLevel.Full)
            {
                await SaveProbeScreenAsync("title-search-results-screen.png");
                await LayoutAtClientSizeAsync(shell, 660, 800);
                Require(!PanelVisible(title) && !PanelVisible(source) && PanelVisible(input) && input.Text == "星旅" && search.SearchInputFocused,
                    "缩至窄窗后页内搜索框未接手现有查询");
                await SaveProbeScreenAsync("title-search-narrow-screen.png");
                await LayoutAtClientSizeAsync(shell, 1280, 800);
                Require(PanelVisible(title) && !PanelVisible(input) && title.Text == "星旅" && Math.Abs(title.ActualWidth - 600) < 1
                    && tabs.SelectedIndex == 0 && search.ViewModel.Cards.Count == 2 && search.SearchInputFocused, "恢复宽窗后标题搜索框、来源或结果没有恢复");
            }
            checks.Add(new { level = level.ToString(), gpu, reuse, reused, focused, box.Width, box.Y, results = search.ViewModel.Cards.Count });
        }
    }

    private async Task TitleSearchHistoryAsync()
    {
        using var fixture = CreateFixture();
        fixture.Settings.AggregateMode = false;
        fixture.Settings.Ui.ShowHomeBanner = false;
        var image = await FixtureImageAsync(400, 600);
        var movies = HomeMovies("history-", 7, "匿名影片");
        var homeReplies = HomeReplies(_ => image, latest: movies, resume: movies);
        fixture.Transport.Reply = (request, token) => request.RequestUri!.AbsolutePath.EndsWith("/Shows/NextUp", StringComparison.Ordinal)
            ? Task.FromResult(Items(0, 0)) : homeReplies(request, token);
        var shell = AddSidebarShell(fixture);
        var log = new List<string>();
        try
        {
            await LayoutAtClientSizeAsync(shell, 1280, 800);
            await fixture.SelectAsync();
            await EnterSidebarAsync(shell);
            var frame = shell.Pages;
            var home = frame.Content;
            var depth = frame.BackStackDepth;
            var title = Get<AutoSuggestBox>(shell, "TitleSearchBox");
            var editor = PanelPart<TextBox>(title, "TextBox");
            var connection = fixture.Session.Capture().Connection;
            var toggle = Get<Button>(shell, "NavToggleButton");
            Require(toggle.Focus(FocusState.Keyboard) && editor.Focus(FocusState.Programmatic), "无法恢复标题编辑框焦点");
            await LayoutAsync(shell);
            Require(!title.IsSuggestionListOpen && AtHome(), "恢复焦点时自动展开或跳页");
            var empty = await OpenAsync(1);
            Require(empty.Items[0] is TitleSearchSuggestion { Entry: null } && !PanelVisible(RemoveButton(empty, 0)), "空历史未显示空态或出现了删除按钮");
            await SaveProbeScreenAsync("title-search-history-empty-screen.png", PopupContaining(empty));
            await LeaveAsync();
            string[] terms = ["momoka", "minimax", "hills", "emby", "emby播放器"];
            foreach (var term in terms.Reverse()) RecentSearch.Remember(fixture.Settings.Ui, connection, term);
            Require(fixture.SettingsService.TrySave(), "未保存匿名关键词");
            var list = await OpenAsync(terms.Length);
            Require(Words(list).SequenceEqual(terms), "历史词顺序或内容错误");
            var container = (Border)VisualTreeHelper.GetParent(list);
            var popup = PopupContaining(list).Single();
            log.Add($"surface={container.Background?.GetType().Name} width={container.ActualWidth} title={title.ActualWidth} inTree={popup.ShouldConstrainToRootBounds}");
            await SaveSettledFrameAsync(container, "title-search-history-render.png");
            await SaveProbeScreenAsync("title-search-history-screen.png", PopupContaining(list));
            Require(popup.ShouldConstrainToRootBounds && container.Background is AcrylicBrush && Math.Abs(container.ActualWidth - title.ActualWidth) < 2,
                "历史面板未使用同窗亚克力或未与输入框等宽");
            editor.Text = "EMB";
            await UntilAsync(() => list.Items.Count == 2);
            Require(AtHome() && Words(list).SequenceEqual(terms.Skip(3)), "筛选时跳页或未按关键词匹配");
            await SaveProbeScreenAsync("title-search-history-filter-screen.png", PopupContaining(list));
            InvokeButton(PanelPart<Button>(editor, "DeleteButton"));
            await UntilAsync(() => title.Text.Length == 0 && list.Items.Count == terms.Length);
            await LayoutAsync(list);
            var remove = RemoveButton(list, 1);
            Require(new ButtonAutomationPeer(remove).GetName().Contains(terms[1], StringComparison.Ordinal), "移除按钮的读屏名称缺少对应词");
            InvokeButton(remove);
            await UntilAsync(() => RecentSearch.Read(fixture.Settings.Ui, connection).Count == 4);
            Require(title.IsSuggestionListOpen && AtHome(), "删除历史时发生提交或收起");
            await LeaveAsync();
            list = await OpenAsync(4);
            Require(Words(list).SequenceEqual(terms.Where(term => term != terms[1])), "重开时单删结果错误");
            log.Add("empty=true filter=2 persisted=4 stayed=true");
            var item = new ListViewItemDataAutomationPeer(list.Items[2], new ListViewAutomationPeer(list));
            ((IInvokeProvider)item.GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => frame.Content is LibraryPage { IsReady: true, IsLoaded: true } page
                && page.SearchState.IsSearch && page.ViewModel.SearchText == "emby" && page.ViewModel.Cards.Count == 2);
            Require(!title.IsSuggestionListOpen && title.Text == "emby" && frame.BackStackDepth == depth + 1
                && fixture.Actions.Plays == 0 && fixture.Transport.Requests.All(value => value.StartsWith("GET ", StringComparison.Ordinal)),
                "选择历史词未正确提交一次或出现播放和写请求");
            log.Add("chosen=emby results=2 navigations=1 plays=0 writes=0");
            await SaveProbeScreenAsync("title-search-history-result-screen.png");

            var results = (LibraryPage)frame.Content;
            Call(shell, "ActivateTitleSearch");
            await UntilAsync(() => title.IsSuggestionListOpen);
            editor.Text = "embxx";
            await UntilAsync(() => title.Text == "embxx" && !title.IsSuggestionListOpen);
            editor.Text = "emb";
            await UntilAsync(() => title.IsSuggestionListOpen && Suggestions().Items.Count == 2);
            Require(ReferenceEquals(frame.Content, results), "从无匹配恢复历史时重复导航");
            log.Add("filterRestored=true");
            InvokeButton(PanelPart<Button>(editor, "DeleteButton"));
            await UntilAsync(() => results.ViewModel.RecentSearches.Count == 4 && title.Text.Length == 0);
            fixture.Settings.MoviePilot.Enabled = true;
            var source = Get<ComboBox>(shell, "TitleSearchSource");
            await UntilAsync(() => PanelVisible(source));
            await SelectSearchSourceAsync(source, 2);
            await UntilAsync(() => results.SelectedSearchSource == 2);
            Call(shell, "ActivateTitleSearch");
            await LayoutAsync(shell);
            var loaded = Suggestions();
            await UntilAsync(() => loaded.ContainerFromIndex(0) is ListViewItem { IsLoaded: true });
            InvokeButton(RemoveButton(loaded, 0));
            await UntilAsync(() => results.ViewModel.RecentSearches.Count == 3 && RecentSearch.Read(fixture.Settings.Ui, connection).Count == 3);
            Require(ReferenceEquals(frame.Content, results) && results.SelectedSearchSource == 2,
                "非媒体库来源移除历史时改变了页面或来源");
            log.Add("inactiveLibraryRemoved=true remaining=3");

            bool AtHome() => ReferenceEquals(frame.Content, home) && home is HomePage && frame.BackStackDepth == depth;
            static IEnumerable<string> Words(ListView list) => list.Items.OfType<TitleSearchSuggestion>().Select(row => row.Term);
            static Button RemoveButton(ListView list, int index) => PanelPart<Button>(list.ContainerFromIndex(index), "RemoveTitleHistory");
            ListView Suggestions() => VisualTreeHelper.GetOpenPopupsForXamlRoot(shell.XamlRoot)
                .SelectMany(popup => Descendants(popup.Child)).OfType<ListView>().Single(view => view.Name == "SuggestionsList");
            async Task LeaveAsync()
            {
                Require(toggle.Focus(FocusState.Keyboard), "无法移出标题编辑框");
                await UntilAsync(() => !title.IsSuggestionListOpen);
                Require(AtHome(), "离开面板时意外跳转");
            }
            async Task<ListView> OpenAsync(int count)
            {
                Call(shell, "ActivateTitleSearch");
                await LayoutAsync(shell);
                var suggestions = Suggestions();
                await UntilAsync(() => suggestions.ContainerFromIndex(count - 1) is ListViewItem { IsLoaded: true, ActualHeight: > 0 });
                Require(AtHome() && title.IsSuggestionListOpen && suggestions.Items.Count == count, "展开搜索历史时跳页或条数不符");
                log.Add($"opened={count} atHome=true");
                return suggestions;
            }
        }
        finally
        {
            await File.WriteAllLinesAsync(Path.Combine(_options.Paths.LogDirectory, "title-search-history.txt"), log);
            Call(shell, "StopMoviePilotMonitoring");
            shell.Favorites.Dispose();
            RemoveProbeShell(shell);
            ResizeInspect(1420, 980);
        }
    }

    // 只打开本次匿名设置的开关，不填写服务地址。未连接时仍能选来源，并给出继续操作的提示。
    private async Task CheckTitleSourcesAsync(ShellPage shell, Fixture fixture)
    {
        var search = (LibraryPage)shell.Pages.Content;
        var tabs = Get<ComboBox>(search, "SourceTabs");
        var title = Get<AutoSuggestBox>(shell, "TitleSearchBox");
        var source = Get<ComboBox>(shell, "TitleSearchSource");
        var editor = Descendants(title).OfType<TextBox>().Single(box => box.Name == "TextBox");
        var padding = editor.Padding.Left;
        fixture.Settings.MoviePilot.Enabled = true;
        await UntilAsync(() => PanelVisible(source));
        await LayoutAsync(shell);
        var box = Bounds(title, shell);
        var selector = Bounds(source, shell);
        var sourcePadding = editor.Padding.Left;
        Require(Math.Abs(box.Width - 600) < 1 && selector.Left >= box.Left - 1 && selector.Top >= box.Top - 1
            && selector.Bottom <= box.Bottom + 1 && selector.Right <= Bounds(editor, shell).Left + sourcePadding + 1
            && selector.Right < box.Left + box.Width / 2 && !PanelVisible(tabs),
            $"来源选择没有落在标题搜索框左侧的预留空间内，输入框={box}，来源={selector}，左边距={sourcePadding}");
        Require(source.Items.Count == 5 && source.Items.OfType<ComboBoxItem>().Count() == 5 && source.SelectedIndex == 0,
            "开启 MoviePilot 后标题栏未提供五个来源或未默认选中媒体库");
        await SaveProbeScreenAsync("title-search-source-screen.png");
        var label = PanelPart<ContentPresenter>(source, "ContentPresenter");
        var arrow = PanelPart<FrameworkElement>(source, "DropDownGlyph");
        var leftInset = Bounds(label, shell).Left - box.Left;
        var rightInset = selector.Right - Bounds(arrow, shell).Right;
        Require(leftInset > 0 && Math.Abs(leftInset - rightInset) <= 1,
            $"标题搜索来源左右留白不对称，文字左侧={leftInset}，箭头右侧={rightInset}");

        var owner = new ComboBoxAutomationPeer(source);
        var dropdown = owner.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider
            ?? throw new InvalidOperationException("标题搜索的来源选择无法自动展开");
        foreach (var index in new[] { 2, 0, 1 })
        {
            var item = (ComboBoxItem)source.Items[index];
            Require(source.Focus(FocusState.Keyboard), "来源选择器无法接收键盘焦点");
            dropdown.Expand();
            try
            {
                await UntilAsync(() => source.IsDropDownOpen && item.IsLoaded && PanelVisible(item));
                if (index == 2)
                {
                    await UntilAsync(() => source.Items.OfType<ComboBoxItem>().All(PanelVisible));
                    await SaveSearchSourcesAsync(item, "title-search-sources-open-screen.png");
                }
                var peer = new ComboBoxItemDataAutomationPeer(item, owner);
                if (peer.GetPattern(PatternInterface.SelectionItem) is not ISelectionItemProvider selection)
                    throw new InvalidOperationException($"第 {index + 1} 个搜索来源缺少自动化选择入口");
                selection.Select();
                await UntilAsync(() => source.SelectedIndex == index && tabs.SelectedIndex == index);
            }
            finally
            {
                if (source.IsDropDownOpen) dropdown.Collapse();
            }
            await LayoutAsync(shell);
            Require(ReferenceEquals(shell.Pages.Content, search) && !PanelVisible(tabs) && PanelVisible(source) && title.Text == "星旅"
                && !Descendants(title).OfType<MoviePilotSitePicker>().Any()
                && PanelVisible(Get<StackPanel>(search, "SearchUnavailableSurface")) == (index != 0),
                $"切换到来源 {index} 后关键词、未连接提示或站点位置错误");
            if (index == 2) await SaveProbeScreenAsync("title-search-source-unavailable-screen.png");
        }
        var connection = fixture.Session.Capture().Connection;
        fixture.Settings.MoviePilot.Enabled = false;
        var immediate = search.SubmitSearchAsync("归途");
        Require(tabs.SelectedIndex == 0, "关闭 MoviePilot 后立即提交仍指向旧来源");
        await immediate;
        await UntilAsync(() => !PanelVisible(source) && Math.Abs(editor.Padding.Left - padding) < 1
            && RecentSearch.Read(fixture.Settings.Ui, connection).FirstOrDefault()?.Term == "归途" && !search.ViewModel.Busy);
        Require(!PanelVisible(tabs) && tabs.SelectedIndex == 0 && title.Text == "归途" && search.ViewModel.Cards.Count == 2,
            "关闭 MoviePilot 后立即提交未返回媒体库结果");
        await SaveProbeScreenAsync("title-search-disabled-submit-screen.png");
        await WritePerformanceEvidenceAsync("title-search-sources.json", new
        {
            box.Width,
            selector.Left,
            selector.Right,
            selector.Height,
            leftInset,
            rightInset,
            sources = source.Items.Count,
            sourcePadding,
            immediateResults = search.ViewModel.Cards.Count,
            restoredPadding = editor.Padding.Left
        });
    }

    // 标题栏与音乐库的编辑框都保留原生右侧搜索键。
    private bool CheckTrailingSearch(AutoSuggestBox box, string id, bool editing)
    {
        var editor = Descendants(box).OfType<TextBox>().Single();
        var frame = Descendants(editor).OfType<Border>().Single(b => b.Name == "BorderElement");
        var action = Descendants(box).OfType<Button>().Single(button => button.Name == "QueryButton");
        var glyph = Bounds(action, box);
        var focused = ReferenceEquals(FocusManager.GetFocusedElement(box.XamlRoot), editor);
        var fill = editing ? ThemeHost.ToColor(ThemeHost.Current.Colors.Window) : ThemeHost.ColorOf("Dark", "EgControlFillBrush");
        var line = editing ? ThemeHost.ToColor(ThemeHost.Current.Colors.BorderStrong) : ThemeHost.ColorOf("Dark", "EgControlStrokeBrush");
        var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        var actualFill = (frame.Background as SolidColorBrush)?.Color;
        var actualLine = (frame.BorderBrush as SolidColorBrush)?.Color;
        var valid = box.MinHeight == 36 && box.ActualHeight >= 35.5 && frame.CornerRadius == new CornerRadius(10)
            && PanelVisible(action) && action.IsEnabled && glyph.Left >= box.ActualWidth / 2 && glyph.Right <= box.ActualWidth + 1
            && Math.Abs(glyph.Y + glyph.Height / 2 - box.ActualHeight / 2) < 1.5 && editing == focused
            && (contrast || actualFill == fill && actualLine == line && (!editing || frame.BorderThickness == new Thickness(1)));
        File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "search-trailing.txt"), $"{id} ok={valid} size={box.ActualWidth}x{box.ActualHeight} "
            + $"min={box.MinHeight} radius={frame.CornerRadius} queryButton={glyph} fill={actualFill}/{fill} line={actualLine}/{line} "
            + $"thickness={frame.BorderThickness} focused={focused} highContrast={contrast}\n");
        return valid;
    }

    private async Task CheckWallSearchAsync(MoviePilotSubscriptionWallView wall, Button option)
    {
        var model = wall.ViewModel;
        var original = model.Wall.Select(item => item.Subscription.Id).ToArray();
        var first = model.Wall.First().Subscription;
        var box = Get<TextBox>(wall, "WallKeywordBox");
        var custom = Get<Button>(wall, "WallKeywordClear");
        var frame = Descendants(box).OfType<Border>().Single(b => b.Name == "BorderElement");
        var lens = ((Grid)VisualTreeHelper.GetParent(box)).Children.OfType<FontIcon>().Single(icon => icon.Glyph == "\uE721");
        var anchor = Get<Button>(wall, "WallFilterButton");
        var log = Path.Combine(_options.Paths.LogDirectory, "search-wall.txt");
        var issues = new List<string>();
        var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        File.WriteAllText(log, $"rows={original.Length} highContrast={contrast}\n");
        void Check(bool ok, string reason)
        {
            if (!ok) issues.Add(reason);
        }
        static bool On(Button? button) => button is { IsLoaded: true, IsEnabled: true, IsHitTestVisible: true, Opacity: > 0 } && PanelVisible(button);
        Button? NativeClear() => Descendants(box).OfType<Button>().SingleOrDefault(button => button.Name == "DeleteButton");
        async Task<Button?> ReadAsync(string state, bool editing)
        {
            await LayoutAsync(box);
            var native = NativeClear();
            var nativeOn = On(native);
            var customOn = On(custom);
            var n = nativeOn ? Bounds(native!, box) : default;
            var c = customOn ? Bounds(custom, box) : default;
            var l = Bounds(lens, box);
            var overlap = nativeOn && customOn && n.Left < c.Right && n.Right > c.Left && n.Top < c.Bottom && n.Bottom > c.Top;
            var focused = ReferenceEquals(FocusManager.GetFocusedElement(box.XamlRoot), box);
            File.AppendAllText(log, $"{state} editing={focused} length={box.Text.Length} rows={model.Wall.Count} "
                + $"size={box.ActualWidth}x{box.ActualHeight} pad={box.Padding} glyph={l} native={nativeOn}/{n} custom={customOn}/{c} overlap={overlap} "
                + $"fill={(frame.Background as SolidColorBrush)?.Color} stroke={(frame.BorderBrush as SolidColorBrush)?.Color} radius={frame.CornerRadius}\n");
            await SaveProbeScreenAsync($"search-wall-{state}-screen.png", OpenMenuPopup());
            Require(anchor.Flyout.IsOpen && focused == editing, state + " 输入焦点或筛选层状态变化");
            Check(!overlap && !(nativeOn && customOn), state + " 订阅名称搜索出现两颗清除键");
            Check(box.Text.Length == 0 ? !nativeOn && !customOn : nativeOn || customOn, state + " 清空入口未随输入变化");
            if (!contrast)
            {
                var fill = editing ? ThemeHost.ToColor(ThemeHost.Current.Colors.Window) : ThemeHost.ColorOf("Dark", "EgControlFillBrush");
                var stroke = editing ? ThemeHost.ToColor(ThemeHost.Current.Colors.BorderStrong) : ThemeHost.ColorOf("Dark", "EgControlStrokeBrush");
                Check(frame.Background is SolidColorBrush surface && surface.Color == fill
                    && frame.BorderBrush is SolidColorBrush edge && edge.Color == stroke, state + " 订阅名称搜索底色或描边未对齐");
            }
            Check(box.ActualHeight >= 35.5 && frame.CornerRadius == new CornerRadius(10) && box.Padding.Left >= 32
                && !lens.IsHitTestVisible && Math.Abs(l.X + l.Width / 2 - 16) < 1.5 && Math.Abs(l.Y + l.Height / 2 - box.ActualHeight / 2) < 1.5,
                state + " 订阅名称搜索的高度、圆角或左图标未对齐");
            return customOn ? custom : nativeOn ? native : null;
        }

        Require(original.Length > 1 && box.Focus(FocusState.Keyboard), "订阅筛选缺少电影或无法聚焦");
        await ReadAsync("focus", true);
        var missing = "未命中搜索名称的匿名长输入条件 20261228 0123456789 ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        box.Text = missing;
        await UntilAsync(() => model.WallKeyword == missing && model.WallCount == 0 && model.WallEmptyVisibility == Visibility.Visible);
        var erase = await ReadAsync("long", true) ?? throw new InvalidOperationException("长词输入后无清除按钮");
        InvokeSubscriptionButton(erase);
        await UntilAsync(() => box.Text.Length == 0 && model.WallKeyword.Length == 0 && model.WallCount == original.Length);
        Check(ReferenceEquals(FocusManager.GetFocusedElement(box.XamlRoot), box), "聚焦清除后焦点离开编辑器");
        Require(box.Focus(FocusState.Keyboard), "清空后无法继续筛选");
        box.Text = first.Media.Title;
        await UntilAsync(() => model.WallKeyword == first.Media.Title && model.WallCount > 0
            && model.Wall.Any(item => item.Subscription.Id == first.Id));
        Require(model.Wall.All(item => item.Subscription.Media.Title.Contains(first.Media.Title, StringComparison.OrdinalIgnoreCase)),
            "订阅筛选保留了非匹配作品");
        Require(option.Focus(FocusState.Keyboard), "输入后无法键盘移到筛选项");
        var clear = await ReadAsync("blur", false);
        Require(ReferenceEquals(clear, custom) && On(custom), "退焦后独立清除键不可操作");
        Require(custom.Focus(FocusState.Keyboard), "退焦后的清除操作不能键盘到达");
        InvokeSubscriptionButton(custom);
        await UntilAsync(() => box.Text.Length == 0 && model.WallKeyword.Length == 0 && model.WallCount == original.Length);
        await LayoutAsync(box);
        var restored = ReferenceEquals(FocusManager.GetFocusedElement(box.XamlRoot), box);
        File.AppendAllText(log, $"cleared restored={restored} rows={model.WallCount} custom={On(custom)} native={On(NativeClear())}\n");
        await SaveProbeScreenAsync("search-wall-cleared-screen.png", OpenMenuPopup());
        Check(restored && !On(custom) && !On(NativeClear()), "退焦清除后未还焦或残留清除键");
        Require(anchor.Flyout.IsOpen && model.Wall.Select(item => item.Subscription.Id).SequenceEqual(original)
            && model.WallFilter == MoviePilotSubscriptionWallFilter.All, "清空名称改变了状态、卡序或关闭了筛选层");
        File.AppendAllLines(log, issues.Select(issue => "FAIL " + issue));
        Require(issues.Count == 0, string.Join("，", issues));
    }

    /// <summary>
    /// 2026-11-28 用户报「主页标题栏切换媒体库/账号会自动进搜索页」：换账号时内容页和账号菜单先被拆掉，
    /// 框架把焦点退给标题搜索框；旧实现把「焦点到了」当成一次点击。这条只钉住那一类焦点不算激活，
    /// 以及主动打开历史仍在原页，只有提交才进入搜索页。
    /// </summary>
    private async Task TitleSearchActivationAsync()
    {
        var originalAnimations = HomeMotion.PreferenceLevel;
        var originalGpu = HomeMotion.GpuPreferenceEnabled;
        using var fixture = CreateFixture();
        fixture.Settings.Ui.AnimationsEnabled = false;
        var shell = AddSidebarShell(fixture);
        try
        {
            HomeMotion.ApplyPreference(false);
            await LayoutAtClientSizeAsync(shell, 1240, 900);
            await fixture.SelectAsync();
            await EnterSidebarAsync(shell);
            await Task.Delay(200);

            var frame = shell.Pages;
            var titleSearch = Get<AutoSuggestBox>(shell, "TitleSearchBox");
            Require(titleSearch.Visibility == Visibility.Visible, "侧栏模式宽窗下标题搜索框没有露出来");
            Require(!PanelVisible(Get<ComboBox>(shell, "TitleSearchSource")), "未开启 MoviePilot 时主页不应出现来源选择");
            Require(Get<Button>(shell, "NavToggleButton").Focus(FocusState.Keyboard), "测量标题搜索前无法移开焦点");
            await LayoutAsync(shell);
            var titleBounds = Bounds(titleSearch, shell);
            var centered = Math.Abs(titleBounds.Y + titleBounds.Height / 2 - 24) < 1.5;
            var titleRest = CheckTrailingSearch(titleSearch, "title-rest", false);
            await SaveProbeScreenAsync("search-title-rest-screen.png");

            Require(titleSearch.Focus(FocusState.Programmatic), "标题搜索框不能获得焦点");
            await Task.Delay(300);
            await LayoutAsync(shell);
            Require(!titleSearch.IsSuggestionListOpen && shell.CurrentTag != LibraryRequest.SearchTag && frame.Content is HomePage,
                $"程序化焦点被当成了点击（{shell.CurrentTag}）");
            var titleFocus = CheckTrailingSearch(titleSearch, "title-focus", true);
            await SaveProbeScreenAsync("search-title-focus-screen.png");

            Call(shell, "ActivateTitleSearch");
            await LayoutAsync(titleSearch);
            Require(titleSearch.IsSuggestionListOpen && frame.Content is HomePage, "展开历史时提前跳页");
            InvokeButton(PanelPart<Button>(titleSearch, "QueryButton"));
            await UntilAsync(() => shell.CurrentTag == LibraryRequest.SearchTag
                && frame.Content is LibraryPage searchPage && searchPage.ViewModel.SearchVisibility == Visibility.Visible);
            await LayoutAsync(shell);
            Require(PanelVisible(titleSearch) && Math.Abs(titleSearch.ActualWidth - 600) < 1
                && !PanelVisible(Get<AutoSuggestBox>(frame.Content, "SearchInput")), "打开搜索页后没有保留唯一的标题栏搜索框");
            Require(titleRest && titleFocus && centered, $"标题搜索框默认、聚焦或 48 DIP 高标题栏中心不一致：{titleBounds}");
        }
        finally
        {
            RemoveNavigatingSidebar(shell);
            HomeMotion.ApplyPreference(originalAnimations, originalGpu);
            ResizeInspect(1420, 980);
        }
    }

    /// <summary>
    /// 启动时侧边栏模式已经开着（2026-11-13 用户：「侧边栏模式怎么只有标题没有侧边栏」）。
    /// <para>
    /// 与「运行中切换显示模式」不是同一条路：那一档设置文件里存着 EnableImmersive=false，<c>Loaded</c> 那一刻外壳还没量到宽度
    /// （ActualWidth 是 0），栏的宽要等第一次 SizeChanged 才落定。这一条要证明的就是 —— 等它落定之后
    /// 屏上是「栏 + 页面」，而不是只剩页面、栏被裁到看不见。
    /// </para>
    /// </summary>
    private async Task SidebarAtStartupAsync()
    {
        using var fixture = CreateFixture();
        fixture.Settings.Ui.AnimationsEnabled = false;
        fixture.Settings.Ui.ShowHomeBanner = false;
        await fixture.SelectAsync();

        var shell = AddSidebarShell(fixture, forwardTitleStrip: true);
        try
        {
            await (Task)Call(shell, "EnterShellAsync")!;
            await LayoutAsync(shell);
            var host = Get<Grid>(shell, "SidebarHost");
            var nav = Get<NavigationView>(shell, "Sidebar");
            // 启动先按图标栏排版，初始开合由 120 ms 防抖计时器决定，随后才有对应的布局。
            await UntilAsync(() => nav.IsPaneOpen && Math.Abs(host.ActualWidth - host.Width) < 1);
            Require(host.Visibility == Visibility.Visible && Math.Abs(host.ActualWidth - 256) < 1,
                $"启动时侧栏没有展开：显示 {host.Visibility}、宽 {host.ActualWidth:0}、pane={nav.IsPaneOpen}、"
                    + $"外壳宽 {shell.ActualWidth:0}");
            Require(Get<Button>(shell, "NavToggleButton").Visibility == Visibility.Visible, "启动时折叠键没有出现");
            Require(Math.Abs(shell.BrowseRoot.Margin.Left - 256) < 1,
                $"内容区没有让开侧栏：左让 {shell.BrowseRoot.Margin.Left:0}");

            // 栏里的项真的在屏上：几何上「有一块 256 宽的栏」和「栏里画得出字」是两件事，后者才是用户看到的。
            var home = Get<NavigationViewItem>(shell, "SidebarHome");
            Require(home.Visibility == Visibility.Visible && home.ActualWidth > 0 && home.ActualHeight > 0,
                "启动时栏里的入口没有实现出来");
            await SaveProbeScreenAsync("sidebar-startup-screen.png");
        }
        finally
        {
            Call(shell, "StopMoviePilotMonitoring");
            Call(shell, "ReleaseContent");
            Field(shell, "_window", null);
            _root.Children.Remove(shell);
            ResizeInspect(1420, 980);
        }
    }

    /// <summary>
    /// 栏里某一格真的画成了什么色：把外壳渲染进自己的一块位图再读那一格（<see cref="RenderTargetBitmap"/>），
    /// 不去碰桌面 —— 取样与「别人的窗口压在上面」无关，也没有取不到屏幕 DC 那一类失败。
    /// <para>
    /// 2026-10-14 用户一句「侧边栏展开后不要变色」：栏的底在「先收起、再按 ≡ 展开」这条路上会多出一层
    /// 亚克力（见 Palette.xaml 里那两颗键的注释）。读同一格比两次 —— 收起一次、展开一次 —— 才是这句要求的
    /// 直接证据；只读控件的属性说不出屏上画了什么。
    /// </para>
    /// </summary>
    private static async Task<string> SidebarColorAsync(ShellPage shell, double x, double y)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(shell);

        var buffer = await bitmap.GetPixelsAsync();
        var pixels = new byte[buffer.Length];
        DataReader.FromBuffer(buffer).ReadBytes(pixels);

        // 位图是按岛的像素尺寸给的（BGRA8、预乘），所以逻辑坐标要乘上缩放再夹进边界。
        var scale = shell.XamlRoot.RasterizationScale;
        var column = Math.Clamp((int)Math.Round(x * scale), 0, bitmap.PixelWidth - 1);
        var row = Math.Clamp((int)Math.Round(y * scale), 0, bitmap.PixelHeight - 1);
        var at = ((row * bitmap.PixelWidth) + column) * 4;
        return $"#{pixels[at + 2]:X2}{pixels[at + 1]:X2}{pixels[at]:X2}";
    }

    /// <summary>
    /// 渲染帧是 8 位整数，半透明画刷的预乘读数会差上一级，所以逐通道给 ±tolerance。
    /// 只用于侧栏那一格底色：它现在是一支半透明角色（2026-11-12 改为 Mica 之后），不是不透明实色。
    /// </summary>
    private static bool NearColor(string actual, (byte R, byte G, byte B) want, int tolerance)
    {
        if (actual is not { Length: 7 } || actual[0] != '#') return false;

        static bool Near(string text, int offset, byte want, int tolerance) =>
            int.TryParse(text.AsSpan(offset, 2), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var value)
            && Math.Abs(value - want) <= tolerance;

        return Near(actual, 1, want.R, tolerance)
            && Near(actual, 3, want.G, tolerance)
            && Near(actual, 5, want.B, tolerance);
    }

    /// <summary>读数：窗宽、栏宽、面板状态与每个入口图标的可见矩形，写进日志目录供复核（不参与断言）。</summary>
    private void DumpSidebarLayout(ShellPage shell, string label)
    {
        var nav = Get<NavigationView>(shell, "Sidebar");
        var host = Get<Grid>(shell, "SidebarHost");
        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(shell.XamlRoot) as FrameworkElement;
        var lines = new List<string>
        {
            "== " + label,
            $"window {shell.ActualWidth:F1}x{shell.ActualHeight:F1} rail={host.ActualWidth:F1} " +
            $"pane={nav.PaneDisplayMode} open={nav.IsPaneOpen}",
            $"  paneClipOffset={Translate(PaneClip(shell))}",
            $"  focus={(focused is null ? "无" : string.IsNullOrEmpty(focused.Name) ? focused.GetType().Name : focused.Name)}"
                + $"/{Get<Button>(shell, "AccountButton").FocusState}"
        };
        foreach (var item in nav.MenuItems.OfType<NavigationViewItem>())
        {
            var bounds = Bounds(item, host);
            lines.Add($"  '{item.Content}' vis={item.Visibility} rect={bounds.X:F1},{bounds.Y:F1},{bounds.Width:F1},{bounds.Height:F1}");
            if (item.Icon is { } icon)
            {
                var iconBounds = Bounds(icon, host);
                lines.Add($"    icon rect={iconBounds.X:F1},{iconBounds.Y:F1},{iconBounds.Width:F1},{iconBounds.Height:F1} " +
                    $"visible={VisibleArea(icon, host):F1}/{iconBounds.Width * iconBounds.Height:F1}");
            }
        }

        // 账号那一颗在标题栏右上角（2026-11-13），只留一颗人像；栏底那颗设置是 NavigationView 的页脚项，
        // 走的是和条目同一条度量。两处都读一遍字形矩形：被内容格挤窄的时候，按钮的矩形看着照旧是对的。
        var account = Get<Button>(shell, "AccountButton");
        var accountBounds = Bounds(account, host);
        lines.Add($"  [账号] vis={account.Visibility} rect={accountBounds.X:F1},{accountBounds.Y:F1},"
            + $"{accountBounds.Width:F1},{accountBounds.Height:F1}");
        var accountGlyph = Get<FontIcon>(shell, "AccountGlyph");
        if (accountGlyph.Visibility == Visibility.Visible)
        {
            var glyphBounds = Bounds(accountGlyph, host);
            lines.Add($"    glyph rect={glyphBounds.X:F1},{glyphBounds.Y:F1},{glyphBounds.Width:F1},{glyphBounds.Height:F1} " +
                $"visible={VisibleArea(accountGlyph, host):F1}/{glyphBounds.Width * glyphBounds.Height:F1}");
        }
        var settings = Get<NavigationViewItem>(shell, "SidebarSettings");
        var settingsBounds = Bounds(settings, host);
        lines.Add($"  [设置] vis={settings.Visibility} rect={settingsBounds.X:F1},{settingsBounds.Y:F1},"
            + $"{settingsBounds.Width:F1},{settingsBounds.Height:F1}");
        if (settings.Icon is { } settingsIcon)
        {
            var iconBounds = Bounds(settingsIcon, host);
            lines.Add($"    glyph rect={iconBounds.X:F1},{iconBounds.Y:F1},{iconBounds.Width:F1},{iconBounds.Height:F1} " +
                $"visible={VisibleArea(settingsIcon, host):F1}/{iconBounds.Width * iconBounds.Height:F1}");
        }

        // 账号那几格字的矩形也读一遍：排错了只是「一行小字」，尺寸上看得出来的是行距和左沿。
        foreach (var (entry, text) in new (string, TextBlock)[]
        {
            ("名字", Get<TextBlock>(shell, "AccountUser")),
            ("服务器", Get<TextBlock>(shell, "AccountServer")),
            ("·", Get<TextBlock>(shell, "AccountDot"))
        })
        {
            if (text.Visibility != Visibility.Visible) { lines.Add($"  ({entry}) 收着"); continue; }
            var bounds = Bounds(text, host);
            lines.Add($"  ({entry}) rect={bounds.X:F1},{bounds.Y:F1},{bounds.Width:F1},{bounds.Height:F1} " +
                $"visible={VisibleArea(text, host):F1}/{bounds.Width * bounds.Height:F1}");
        }

        File.AppendAllLines(Path.Combine(_options.Paths.LogDirectory, "sidebar-layout.txt"), lines);
    }

    /// <summary>元素经祖先裁剪后仍可见的面积；祖先不可见、透明为零或裁剪到空即判零。
    /// 裁剪几何自身的位移也要算进去 —— 收起态那条把整栏推出去的偏移就写在这里。</summary>
    private static double VisibleArea(FrameworkElement element, UIElement root)
    {
        var rect = Bounds(element, root);
        for (DependencyObject? ancestor = element; ancestor is not null && !ReferenceEquals(ancestor, root);
            ancestor = VisualTreeHelper.GetParent(ancestor))
        {
            if (ancestor is not FrameworkElement container) continue;
            if (container.Visibility != Visibility.Visible || container.Opacity <= 0) return 0;
            rect.Intersect(Bounds(container, root));
            if (container.Clip is RectangleGeometry clip)
                rect.Intersect(Bounds(clip.Transform is { } transform ? transform.TransformBounds(clip.Rect) : clip.Rect,
                    container, root));
            if (rect.IsEmpty) return 0;
        }
        return rect.Width * rect.Height;
    }

    private static string Translate(Transform? transform) =>
        transform is CompositeTransform composite ? $"{composite.TranslateX:F1},{composite.TranslateY:F1}" : transform?.GetType().Name ?? "-";

    private static Transform? PaneClip(ShellPage shell)
    {
        foreach (var split in Descendants(Get<NavigationView>(shell, "Sidebar")).OfType<SplitView>())
            foreach (var part in Descendants(split).OfType<FrameworkElement>())
                if (part.Clip is RectangleGeometry { Transform: CompositeTransform transform }) return transform;
        return null;
    }

    private static Windows.Foundation.Rect Bounds(FrameworkElement element, UIElement root) =>
        element.TransformToVisual(root)
            .TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private static Windows.Foundation.Rect Bounds(Windows.Foundation.Rect rect, UIElement element, UIElement root) =>
        element.TransformToVisual(root).TransformBounds(rect);

    private void AssertSidebarGeometry(ShellPage shell, Grid host, bool shown)
    {
        var pane = Get<NavigationView>(shell, "Sidebar");
        var minimal = pane.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal;
        var paneVisible = shown && (!minimal || pane.IsPaneOpen);
        Require(Get<PathIcon>(shell, "NavPaneExpandedIcon").Visibility
            == (pane.IsPaneOpen ? Visibility.Visible : Visibility.Collapsed), "展开图标未随面板更新");
        Require(Get<PathIcon>(shell, "NavPaneCollapsedIcon").Visibility
            == (pane.IsPaneOpen ? Visibility.Collapsed : Visibility.Visible), "收起图标未随面板更新");
        var content = Get<Grid>(shell, "ContentHost");
        var expectedLeft = shown && !minimal ? host.ActualWidth : 0;
        Require(Math.Abs(Left(content, shell) - expectedLeft) < 1
            && Math.Abs(content.ActualWidth + Left(content, shell) - shell.ActualWidth) < 1, "侧栏与内容区重叠或出现空白");

        // 标题栏左上那两颗（返回、折叠）的字形要和栏里那几项的图标落在同一条竖线上（用户 2026-10-13：
        // 「关闭导航没和下面对齐」，2026-11-13 又钉了一次：「返回键出现时要和下面那一列对齐」）。
        // 展开、图标栏与窄窗抽屉的目标中线均为 28 DIP，允许 3 DIP 的字形误差。
        if (paneVisible && Get<NavigationViewItem>(shell, "SidebarHome").Icon is { ActualWidth: > 0 } homeIcon)
        {
            var railCentre = Left(homeIcon, shell) + homeIcon.ActualWidth / 2;
            var back = Get<Button>(shell, "BackButton");
            var toggle = Get<Button>(shell, "NavToggleButton");
            // 这一排的第一颗（非主页时是返回，主页上是折叠）和栏里那几项同一条竖线；后面那颗按托盘加间距
            // 跟在它右边 —— 「返回键出现时要和下面那一列对齐」说的是第一颗，不是每一颗。
            var first = back.Visibility == Visibility.Visible ? back : toggle;
            var entry = ReferenceEquals(first, back) ? "返回" : "折叠";
            if (first.Visibility == Visibility.Visible && first.Content is FrameworkElement glyph
                && glyph.ActualWidth > 0)
            {
                var centre = Left(glyph, shell) + glyph.ActualWidth / 2;
                Require(Math.Abs(centre - railCentre) <= 3,
                    $"{entry}的字形没和栏里那几项对齐：中线 {centre:0.#} 对 {railCentre:0.#}");
            }
            if (back.Visibility == Visibility.Visible && toggle.Visibility == Visibility.Visible)
            {
                var gap = Left(toggle, shell) - (Left(back, shell) + back.ActualWidth);
                Require(Math.Abs(gap - 2) <= 1.5, $"折叠键没有紧贴在返回右边：间距 {gap:0.#}");
            }
        }
        var title = shell.ProbeTitleActions();
        Require(title.Ok, "标题栏布局错误：" + title.Detail);
        var label = Get<TextBlock>(shell, "AppTitleLabel");
        var actions = Get<StackPanel>(shell, "TitleActions");
        Require(label.Text == "Momoka" && label.ActualWidth > 0
            && Left(label, shell) >= Left(actions, shell) + actions.ActualWidth + 7,
            "应用名未出现在导航按钮右侧");
        Require((int)typeof(ShellSelfCheck).GetMethod("HitAt", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [_window, Left(label, shell) + label.ActualWidth / 2, Top(label, shell) + label.ActualHeight / 2])!
            == Native.HitCaption, "应用名区域不再可拖动");
        var hit = (int)typeof(ShellSelfCheck).GetMethod("HitAt", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [_window, title.X + title.Width / 2, title.Y + title.Height / 2])!;
        Require(hit == Native.HitClient, "侧栏收放后标题栏仍把按钮当拖动区");

        // 栏底那颗设置（2026-11-13 回到 FooterMenuItems）：在非 Minimal 或 Minimal 已展开时检查几何与裁剪。
        var settings = Get<NavigationViewItem>(shell, "SidebarSettings");
        if (paneVisible)
        {
            var settingsAt = settings.TransformToVisual(shell).TransformPoint(new Windows.Foundation.Point());
            Require(settings.ActualHeight > 0 && settingsAt.Y + settings.ActualHeight <= shell.ActualHeight + 1,
                "栏底的设置入口被裁掉");
            Require(settingsAt.X >= -1 && settingsAt.X + settings.ActualWidth <= host.ActualWidth + 1,
                "栏底的设置入口跑到栏外");
            if (Get<NavigationViewItem>(shell, "SidebarHome") is { ActualHeight: > 0 } sizedHome)
            {
                Require(Math.Abs(settings.ActualHeight - sizedHome.ActualHeight) <= 0.5
                    && Math.Abs(settings.ActualWidth - sizedHome.ActualWidth) <= 0.5,
                    $"栏底的设置和条目不一样大：{settings.ActualWidth:0.#}×{settings.ActualHeight:0.#} 对 "
                        + $"{sizedHome.ActualWidth:0.#}×{sizedHome.ActualHeight:0.#}");
            }
            foreach (var item in pane.MenuItems.Concat(pane.FooterMenuItems).OfType<NavigationViewItem>()
                .Where(item => item.Visibility == Visibility.Visible))
            {
                var icon = item.Icon;
                Require(icon is { ActualWidth: > 0, ActualHeight: > 0 }, $"侧栏入口 {item.Content} 的图标没有尺寸");
                var bounds = Bounds(icon, host);
                Require(bounds.Left >= -1 && bounds.Right <= host.ActualWidth + 1
                    && bounds.Top >= 0 && bounds.Bottom <= host.ActualHeight + 1,
                    $"侧栏入口 {item.Content} 的图标位于可见栏外：{bounds}");
                // 只看 TransformToVisual 的矩形是假绿：SplitView 的紧凑栏会把整块面板用裁剪几何推出栏外，
                // 元素位置和尺寸都照旧。这里按裁剪后的可见面积判断，图标必须整块留在栏内。
                var area = bounds.Width * bounds.Height;
                Require(VisibleArea(icon, host) >= area - 0.5,
                    $"侧栏入口 {item.Content} 的图标被裁到栏外：可见 {VisibleArea(icon, host):F1}/{area:F1} 平方像素");
            }
        }

        // 账号那一颗在标题栏右上角（2026-11-13）：侧边栏模式里只留一颗人像，字形整块在格子里，
        // 竖直中线和标题栏正中那颗搜索框同一条 —— 用户令「和搜索栏对齐」。搜索框窄窗会收起，收起时只判字形。
        var account = Get<Button>(shell, "AccountButton");
        var accountGlyph = Get<FontIcon>(shell, "AccountGlyph");
        Require(account.Visibility == Visibility.Visible && AccountTextHidden(shell),
            "侧边栏模式里账号还留着文字那一格");
        Require(accountGlyph.Visibility == Visibility.Visible && accountGlyph.ActualWidth > 0,
            "侧边栏模式里账号的人像字形没有露出来");
        Require(accountGlyph.ActualWidth >= accountGlyph.FontSize - 0.5,
            $"账号的人像被内容格挤窄：{accountGlyph.ActualWidth:F1} 对字号 {accountGlyph.FontSize:F1}");
        var glyphBox = Bounds(accountGlyph, host);
        Require(VisibleArea(accountGlyph, host) >= glyphBox.Width * glyphBox.Height - 0.5,
            $"账号的人像被裁到格外交外：可见 {VisibleArea(accountGlyph, host):F1}/{glyphBox.Width * glyphBox.Height:F1} 平方像素");
        var searchBox = Get<AutoSuggestBox>(shell, "TitleSearchBox");
        if (searchBox.Visibility == Visibility.Visible && searchBox.ActualHeight > 0)
        {
            var glyphCentre = Top(accountGlyph, shell) + accountGlyph.ActualHeight / 2;
            var boxCentre = Top(searchBox, shell) + searchBox.ActualHeight / 2;
            Require(Math.Abs(glyphCentre - boxCentre) <= 1.5,
                $"账号的人像没和搜索框对齐：中线 {glyphCentre:0.#} 对 {boxCentre:0.#}");
        }
    }

    /// <summary>账号那两格文字在侧边栏模式里收着（那一档只留一颗人像）。</summary>
    private static bool AccountTextHidden(ShellPage shell) =>
        Get<Grid>(shell, "AccountText").Visibility == Visibility.Collapsed;

    private static double Left(FrameworkElement element, UIElement root) =>
        element.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point()).X;

    private static double Top(FrameworkElement element, UIElement root) =>
        element.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point()).Y;

    /// <summary>核对实际菜单项只有当前页面持有实心图标。</summary>
    private static void AssertSidebarIconSelection(ShellPage shell)
    {
        var nav = Get<NavigationView>(shell, "Sidebar");
        var icons = (Dictionary<NavigationViewItem, (IconElement Outline, IconElement Filled)>)
            typeof(ShellPage).GetField("_sidebarIcons", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(shell)!;
        foreach (var (item, pair) in icons)
            Require(ReferenceEquals(item.Icon, ReferenceEquals(item, nav.SelectedItem) ? pair.Filled : pair.Outline),
                "导航图标未随当前页面切换：" + item.Content);
    }

    /// <summary>UIA 选中一个侧栏项 —— 和用户点它是同一条路（走 <c>SelectionChanged</c>）。</summary>
    private static void SelectSidebarItem(NavigationViewItem item) =>
        ((ISelectionItemProvider)new NavigationViewItemAutomationPeer(item).GetPattern(PatternInterface.SelectionItem)).Select();

    /// <summary>
    /// 侧边栏那两条 MoviePilot 订阅入口（2026-10-13）。判据是 <c>MoviePilotService.Available</c>，所以这条
    /// 用例用假 MoviePilot 走一遍「没连上 → 连上 → 断线」：入口的出现与收起、点开落在订阅列表页、以及断线
    /// 时那一页连同它的返回历史一起退掉。
    /// </summary>
    private async Task MoviePilotSidebarAsync()
    {
        var originalAnimations = HomeMotion.PreferenceLevel;
        var originalGpu = HomeMotion.GpuPreferenceEnabled;
        using var server = new SubscriptionProbeServer { Poster = await FixtureImageAsync() };
        using var fixture = await CreateFixture(server).SelectDefaultAsync();
        fixture.Settings.Ui.AnimationsEnabled = false;
        var shell = AddSidebarShell(fixture);
        var movies = Get<NavigationViewItem>(shell, "SidebarMoviePilotMovies");
        var series = Get<NavigationViewItem>(shell, "SidebarMoviePilotSeries");
        try
        {
            HomeMotion.ApplyPreference(false);
            // 先排版一次：Loaded 那一拍才会按设置里的侧边栏开关把栏立起来。
            await LayoutAtClientSizeAsync(shell, 1240, 900);
            await EnterSidebarAsync(shell);
            Require(Get<Grid>(shell, "SidebarHost").Visibility == Visibility.Visible, "侧栏没有立起来");
            Require(movies.Visibility == Visibility.Collapsed && series.Visibility == Visibility.Collapsed,
                "MoviePilot 没连上时侧栏仍显示订阅入口");

            // **先把栏展开，再连 MoviePilot** —— 应用里那条路就是这个顺序（窗宽那一拍先把栏开起来、
            // MoviePilot 的可用性随后才到）；「媒体库」那条分区标题的内容可见性是 NavigationView 按面板
            // 模式在实现那一刻算的，标题在栏收着的时候翻成 Visible，之后展开也不回头补（2026-10-13 晚实测）。
            // 这一档顺带就是这一帧截图要的画面。
            var nav = Get<NavigationView>(shell, "Sidebar");
            var host = Get<Grid>(shell, "SidebarHost");
            nav.IsPaneOpen = true;
            await LayoutAsync(shell);
            Require(nav.IsPaneOpen && Math.Abs(host.ActualWidth - 256) < 1, "订阅那一段没有把栏展开");

            await ConnectMoviePilotAsync(fixture);
            await UntilAsync(() => movies.Visibility == Visibility.Visible && series.Visibility == Visibility.Visible);
            // Visible 是连接完成的逻辑状态；刚重建的 NavigationView 项要先排版才有真实图标尺寸。
            await LayoutAsync(shell);
            await UntilAsync(() => movies.Icon is { ActualWidth: > 0, ActualHeight: > 0 }
                && series.Icon is { ActualWidth: > 0, ActualHeight: > 0 });
            Require(movies.Content as string == HomeLayout.FixedTitle(HomeLayout.MoviePilotMovies)
                && series.Content as string == HomeLayout.FixedTitle(HomeLayout.MoviePilotSeries),
                "侧栏订阅入口的文案不是主页那两排的名字");
            // 图标是照 MoviePilot 网页端复刻的两条 16×16 路径（场记板／带底座的电视）。这里量的是
            // 「PathIcon 在栏里真占了地方、也没被栏裁掉」—— 路径画错或尺寸不对时图标会是空的或只露出一角，
            // 而截图上一眼看不出来的是「它到底画没画出来」。
            foreach (var (entry, item) in new[] { ("电影", movies), ("电视剧", series) })
            {
                Require(item.Icon is { ActualWidth: > 0, ActualHeight: > 0 },
                    $"订阅入口「{entry}」的图标没有尺寸");
                var icon = item.Icon!;
                var bounds = Bounds(icon, host);
                Require(bounds.Left >= -1 && bounds.Right <= host.ActualWidth + 1
                    && bounds.Top >= 0 && bounds.Bottom <= host.ActualHeight + 1
                    && VisibleArea(icon, host) >= bounds.Width * bounds.Height - 0.5,
                    $"订阅入口「{entry}」的图标被裁到栏外：{bounds}");
            }
            // 2026-11-18 用户令「去掉侧边栏的订阅分区，订阅按照媒体库顺序排序」：栏里不再有「订阅」那条
            // 分区标题，只剩「媒体库」一条；两条订阅入口与库项排在同一个列表里，位置由设置 → 主页版面 →
            // 「媒体库顺序」决定（见 ShellPage.Sidebar.cs 的 RebuildSidebarLibraries）。
            Require(nav.MenuItems.OfType<NavigationViewItemHeader>().All(header => (string?)header.Content != "订阅"),
                "侧栏仍留着「订阅」分区标题");
            var librariesHeader = Get<NavigationViewItemHeader>(shell, "SidebarLibrariesHeader");
            // 这个夹具不接媒体服务器，栏里可能一座库都没有；那时「媒体库」标题按规则收着，订阅项仍排在
            // 它的位置上（标题在集合里，只是不画字）。有库时标题必须露面 —— 订阅就跟在同一段里。
            Require(librariesHeader.Visibility == (shell.LibraryViews.Count > 0 ? Visibility.Visible : Visibility.Collapsed),
                "媒体库分区标题的显隐和库列表对不上");
            NavigationViewItem[] EntryItems() => [.. nav.MenuItems.OfType<NavigationViewItem>()
                .Where(item => item.Tag is string tag
                    && (tag.StartsWith("library:", StringComparison.Ordinal)
                        || HomeLayout.IsMoviePilot(tag)))];
            var stacked = EntryItems();
            Require(stacked.Length == shell.LibraryViews.Count + 2
                && stacked.All(item => nav.MenuItems.IndexOf(item) > nav.MenuItems.IndexOf(librariesHeader)),
                $"订阅入口没有和库项排在同一段：{string.Join('、', stacked.Select(item => item.Tag))}");
            // 出厂次序把两条订阅补在名单末尾（见 HomeLayout.Plan）；没有单独的分区标题把它们和库项隔开。
            Require(stacked[^2].Tag as string == HomeLayout.MoviePilotMovies
                && stacked[^1].Tag as string == HomeLayout.MoviePilotSeries,
                "出厂次序里两条订阅没有被排到名单末尾");

            // 把「订阅·电影」拖到第一位：照设置页写回设置的那条路改 HomeRows，再喊一声偏好变化，
            // 外壳应当按新次序重排 —— 从前它写死在栏尾，这一档改不动。
            var plan = HomeLayout.Plan(fixture.Settings.Ui.HomeRows, shell.LibraryViews).ToList();
            var movieRow = plan.Single(row => row.Key == HomeLayout.MoviePilotMovies);
            plan.Remove(movieRow);
            plan.Insert(0, movieRow);
            fixture.Settings.Ui.HomeRows = HomeLayout.Save(plan);
            ShellPrefs.ApplySidebar(fixture.Settings.Ui);
            await LayoutAsync(shell);
            Require(EntryItems()[0].Tag as string == HomeLayout.MoviePilotMovies,
                "订阅没有按「媒体库顺序」排到媒体库标题后的第一行");
            Require(nav.MenuItems.IndexOf(EntryItems()[0]) == nav.MenuItems.IndexOf(librariesHeader) + 1,
                "排到第一位的订阅没有紧跟媒体库分区标题");
            await SaveProbeScreenAsync("sidebar-moviepilot-1240-screen.png");

            // 读取中的转圈（2026-10-20）：先把列表那一趟扣在手里再点入口 —— 屏上这时该是一颗转圈加
            // 「正在读取订阅…」，而不是「暂无电影订阅。」（从前那一句在数据回来之前就写上了，几秒后卡片
            // 冒出来把它顶掉）。转圈与空态的判据在视图模型，这里量的是页面真接上了没有、也真画出了高度。
            var list = server.HoldList();
            SelectSidebarItem(movies);
            await UntilAsync(() => shell.Pages.Content is MoviePilotSubscriptionsPage);
            var page = (MoviePilotSubscriptionsPage)shell.Pages.Content;
            await LayoutAsync(page);
            var loadingState = Get<StackPanel>(page, "LoadingState");
            var loadingRing = Get<ProgressRing>(page, "LoadingRing");
            Require(loadingState.Visibility == Visibility.Visible && loadingRing.IsActive,
                "订阅还在读，页面上却没有转圈");
            Require(loadingState.ActualHeight > 0, $"转圈那一块没有画出高度：{loadingState.ActualHeight:0.#}");
            Require(Get<StackPanel>(page, "EmptyState").Visibility == Visibility.Collapsed,
                "订阅还在读，空态就把「暂无电影订阅。」先写上了");
            Require(Get<WrapRow>(page, "DetailToolbar").Visibility == Visibility.Collapsed, "首次读取期间提前显示了订阅计数");
            await SaveProbeScreenAsync("sidebar-moviepilot-loading-screen.png");
            // 只拒绝这一次列表读取。5xx 表示连接断开，会让外壳退回主页。
            list.SetResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
            server.PendingList = null;
            await UntilAsync(() => page.ViewModel.WallListFailed && !page.ViewModel.Busy);
            await LayoutAsync(page);
            var detailError = Get<StackPanel>(page, "DetailError");
            var detailRetry = Get<Button>(page, "DetailRetry");
            Require(detailError.Visibility == Visibility.Visible && detailRetry.ActualWidth > 0 && detailRetry.ActualHeight > 0
                && Get<StackPanel>(page, "EmptyState").Visibility == Visibility.Collapsed,
                "订阅读取失败时应显示重试并收起空态");
            await SaveProbeScreenAsync("sidebar-moviepilot-detail-error-screen.png");
            var reads = server.SubscriptionReads;
            InvokeSubscriptionButton(detailRetry);
            await UntilAsync(() => server.SubscriptionReads > reads && page.ViewModel.IsReady && !page.ViewModel.WallListFailed
                && !page.ViewModel.Busy && page.ViewModel.Movies.Count > 0);
            await LayoutAsync(page);
            Require(detailError.Visibility == Visibility.Collapsed, "订阅读取恢复后仍显示重试");
            Require(loadingState.Visibility == Visibility.Collapsed && !loadingRing.IsActive,
                "订阅读回来了，转圈还留在页面上");
            Require(shell.CurrentTag == HomeLayout.MoviePilotMovies, "订阅列表页没有落在侧栏那把钥匙上");
            var appTitle = Get<TextBlock>(shell, "AppTitleLabel");
            Require(appTitle.Visibility == Visibility.Visible && appTitle.ActualWidth > 0
                && AutomationProperties.GetHeadingLevel(appTitle) == AutomationHeadingLevel.Level1
                && appTitle.Text == HomeLayout.FixedTitle(HomeLayout.MoviePilotMovies), "标题栏没有显示电影订阅库名");
            Require(Get<NavigationView>(shell, "Sidebar").SelectedItem is NavigationViewItem { Tag: string tag }
                && tag == HomeLayout.MoviePilotMovies, "订阅列表页没有高亮对应的侧栏项");
            AssertSidebarIconSelection(shell);
            RequireSubscriptionDetail(page);
            var detailTab = Get<ToggleButton>(page, "DetailTabButton");
            RequirePageTab(detailTab);
            // 订阅与影视库的分区栏都以内容区为中心。切换列表时分区栏保持在滚动视口上方。
            var tabSurface = Get<Border>(page, "TabSurface");
            var tabBox = Bounds(tabSurface, page);
            var margin = (Thickness)Application.Current.Resources["EgLibraryHeaderMargin"];
            Require(Math.Abs((tabBox.Left + tabBox.Right - page.ActualWidth) / 2) <= 1.5
                && Math.Abs(tabBox.Top - margin.Top) <= 1.5
                && Math.Abs(Bounds(Get<ScrollViewer>(page, "Scroller"), page).Top - tabBox.Bottom - 12) <= 1.5,
                $"订阅分区栏没有按库页布局居中或与列表间距不对：分区栏 {tabBox}，内容宽 {page.ActualWidth:0.#}");
            var count = Get<TextBlock>(page, "DetailCount");
            var countBox = Bounds(count, page);
            Require(count.Text == page.ViewModel.MoviesNote && countBox.Width > 0 && ((WrapRow)count.Parent).Children.Count == 1
                && Math.Abs(countBox.Left + countBox.Right - page.ActualWidth) <= 3
                && Math.Abs(countBox.Top - tabBox.Bottom - 12) <= 1.5,
                $"电影订阅计数没有在分区栏正下方单独居中：{count.Text} {countBox}");
            var posterWall = Get<MoviePilotSubscriptionPosterWallView>(page, "PosterWall");
            await LayoutAsync(posterWall);
            var posters = Descendants(posterWall).OfType<MoviePilotSubscriptionPoster>()
                .Where(poster => poster.ActualWidth > 0).ToList();
            Require(posters.Count > 1, $"详情海报墙没有画出卡片：{posters.Count}");
            Require(posters.All(poster => poster.Card?.Subscription.IsSeries == false), "电影详情海报墙混入了电视剧");
            var posterBoxes = posters.Select(poster => Bounds(poster, posterWall)).ToList();
            var firstRowTop = posterBoxes.Min(box => box.Top);
            var firstRow = posterBoxes.Where(box => Math.Abs(box.Top - firstRowTop) <= 1).ToList();
            var cell = Get<UniformGridLayout>(posterWall, "MoviesLayout").MinItemWidth;
            Require(cell > 0 && firstRow.All(box => Math.Abs(box.Width - cell) <= 1),
                $"海报卡宽没有跟着格宽走：格宽 {cell:0.#}，首行 " + string.Join("／", firstRow.Select(box => box.Width.ToString("0.#"))));
            var rightEdge = firstRow.Max(box => box.Right);
            var packedRight = firstRow.Count * cell + (firstRow.Count - 1) * 16;
            Require(Math.Abs(rightEdge - packedRight) <= 1,
                $"海报墙首行没有按格宽＋列距排满：最右 {rightEdge:0.#}，应为 {packedRight:0.#}");
            var columns = Math.Max(1, (int)Math.Floor((posterWall.ActualWidth + 16) / (cell + 16)));
            if (firstRow.Count >= columns)
                Require(posterWall.ActualWidth - rightEdge <= 8,
                    $"海报墙最右一列没有贴住右沿：墙宽 {posterWall.ActualWidth:0.#}，最右 {rightEdge:0.#}");
            await SaveProbeScreenAsync("sidebar-moviepilot-detail-screen.png");
            var subscriptionsTab = Get<ToggleButton>(page, "SubscriptionsTabButton");
            var wall = Get<MoviePilotSubscriptionWallView>(page, "Wall");
            var tabChanges = 0;
            var visibilityToken = wall.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => tabChanges++);
            try
            {
                await ProbePageTabPairAsync("subscriptions", page, detailTab, subscriptionsTab,
                    () => wall.Visibility == Visibility.Collapsed && Get<StackPanel>(page, "DetailPanel").Visibility == Visibility.Visible,
                    () => wall.Visibility == Visibility.Visible && Get<StackPanel>(page, "DetailPanel").Visibility == Visibility.Collapsed,
                    changes: () => tabChanges);
            }
            finally { wall.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, visibilityToken); }
            await SelectSubscriptionTabAsync(page, subscriptionsTab);
            Require(Get<StackPanel>(page, "DetailPanel").Visibility == Visibility.Collapsed
                && wall.Visibility == Visibility.Visible && detailTab.IsChecked == false,
                "从「详情」切到「订阅」没有显示横幅墙");
            Require(page.ViewModel.Wall.Count > 0 && page.ViewModel.Wall.All(card => !card.Subscription.IsSeries),
                "电影订阅入口的墙里混进了电视剧");
            await SaveProbeScreenAsync("sidebar-moviepilot-page-screen.png");
            var failedList = server.HoldList();
            failedList.SetResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
            await page.ViewModel.RefreshWallListAsync(silent: true);
            server.PendingList = null;
            await LayoutAsync(page);
            var wallError = Get<Border>(wall, "WallError");
            var wallRetry = Get<Button>(wall, "WallRetry");
            Require(wallError.Visibility == Visibility.Visible && wallRetry.ActualWidth > 0 && wallRetry.ActualHeight > 0
                && page.ViewModel.Wall.Count > 0, "订阅墙后台读取失败未保留旧卡片和重试入口");
            await SaveProbeScreenAsync("sidebar-moviepilot-wall-error-screen.png");
            reads = server.SubscriptionReads;
            InvokeSubscriptionButton(wallRetry);
            await UntilAsync(() => server.SubscriptionReads > reads && !page.ViewModel.Busy && !page.ViewModel.WallListFailed);
            await LayoutAsync(page);
            Require(wallError.Visibility == Visibility.Collapsed && page.ViewModel.Wall.Count > 0, "订阅墙重试后错误提示未收起或丢失卡片");
            using var popularPosters = new SearchPosterServer(server.Poster);
            server.PopularPosterUrl = popularPosters.Url;
            await SelectSubscriptionTabAsync(page, Get<ToggleButton>(page, "PopularTabButton"));
            var popular = Get<MoviePilotSubscriptionPopularView>(page, "Popular");
            await UntilAsync(() => popular.ViewModel.Items is [{ Poster.PixelWidth: > 0 }]);
            await LayoutAsync(page);
            RequirePopularToolbar(popular);
            await SaveProbeScreenAsync("sidebar-moviepilot-popular-screen.png");
            server.FailHistoryRead = true;
            await SelectSubscriptionTabAsync(page, Get<ToggleButton>(page, "HistoryTabButton"));
            var history = Get<MoviePilotSubscriptionHistoryView>(page, "History");
            await UntilAsync(() => history.ViewModel.CanRetry);
            await LayoutAsync(page);
            var historyRetry = Get<Button>(history, "HistoryRetry");
            Require(historyRetry.Visibility == Visibility.Visible && historyRetry.ActualWidth > 0 && !history.ViewModel.Empty,
                "订阅历史首屏读取失败时没有提供重试");
            await SaveProbeScreenAsync("sidebar-moviepilot-history-error-screen.png");
            server.FailHistoryRead = false;
            InvokeSubscriptionButton(historyRetry);
            await UntilAsync(() => history.ViewModel.Empty);
            await LayoutAsync(page);
            var pickerBox = Bounds(Get<ComboBox>(history, "TypePicker"), page);
            var historyCount = Get<TextBlock>(history, "Count");
            var historyCountBox = Bounds(historyCount, page);
            Require(historyCount.Text == history.ViewModel.CountText && historyCount.ActualWidth > 0
                && ((WrapRow)historyCount.Parent).Children.Count == 2 && historyRetry.Visibility == Visibility.Collapsed
                && Math.Abs(pickerBox.Left + historyCountBox.Right - page.ActualWidth) <= 3,
                $"订阅历史工具栏未单独居中显示类型和计数：类型 {pickerBox}，计数 {historyCountBox}");
            await SaveProbeScreenAsync("sidebar-moviepilot-history-screen.png");
            nav.IsPaneOpen = false;
            await LayoutAtClientSizeAsync(shell, 360, 900);
            var narrowTabs = Bounds(tabSurface, page);
            Require(narrowTabs.Left >= 0 && Math.Abs(narrowTabs.Left + narrowTabs.Right - page.ActualWidth) <= 3,
                $"窄窗订阅分区栏越界或偏离中线：{narrowTabs}");
            foreach (var control in new FrameworkElement[] { Get<ComboBox>(history, "TypePicker"), historyCount })
            {
                var bounds = Bounds(control, page);
                Require(bounds.Width > 0 && bounds.Left >= 19 && bounds.Right <= page.ActualWidth - 19,
                    $"窄窗订阅历史 {control.Name} 越界：{bounds}");
            }
            await SaveProbeScreenAsync("sidebar-moviepilot-history-narrow-screen.png");
            await LayoutAtClientSizeAsync(shell, 1240, 900);
            nav.IsPaneOpen = true;
            await LayoutAsync(shell);
            await SelectSubscriptionTabAsync(page, detailTab);
            RequireSubscriptionDetail(page);
            await SelectSubscriptionTabAsync(page, subscriptionsTab);

            // 订阅墙的工具栏（2026-11-12 用户令）：删掉那一排带字的药丸，换成网页端订阅页头部那三个图标
            // ——筛选、拖拽排序、批量；排序项并进筛选面板。这里量的是三颗键真立起来、面板里真是
            // 「名称＋状态＋排序」、选中一行真把墙筛掉，而不是只读 XAML 文本。
            Require(wall.Visibility == Visibility.Visible, "分类页没有立起订阅墙");
            var wallFilter = Get<Button>(wall, "WallFilterButton");
            var wallSortMode = Get<Button>(wall, "WallSortModeButton");
            var wallBatch = Get<Button>(wall, "WallBatchButton");
            Require(wallFilter.ActualWidth > 0 && wallSortMode.ActualWidth > 0 && wallBatch.ActualWidth > 0,
                $"订阅墙三颗图标键没有尺寸：{wallFilter.ActualWidth:0.#}／{wallSortMode.ActualWidth:0.#}／{wallBatch.ActualWidth:0.#}");
            var tools = new[] { wallFilter, wallSortMode, wallBatch, Get<Button>(wall, "WallMaintenanceButton") }
                .Select(button => Bounds(button, page)).ToArray();
            Require(((WrapRow)wallFilter.Parent).Children.Count == tools.Length
                && tools.All(box => Math.Abs(box.Width - 32) <= 1 && Math.Abs(box.Top - tabBox.Bottom - 12) <= 1.5)
                && tools.Zip(tools.Skip(1)).All(pair => pair.First.Right < pair.Second.Left)
                && Math.Abs(tools[0].Left + tools[^1].Right - page.ActualWidth) <= 3,
                "订阅墙的四个图标没有在分区栏正下方居中排成一行：" + string.Join("、", tools.Select(box => box.ToString())));
            var pills = Descendants(wall).OfType<Button>()
                .Select(button => button.Content as string)
                .Where(text => text is "筛选订阅" or "排序订阅" or "拖拽排序" or "批量操作" or "维护" or "刷新订阅")
                .ToArray();
            Require(pills.Length == 0, "订阅墙还留着带字的药丸键：" + string.Join("、", pills));

            wallFilter.Flyout.ShowAt(wallFilter);
            var filterOptions = Get<StackPanel>(wall, "WallFilterOptions");
            var sortOptions = Get<StackPanel>(wall, "WallSortOptions");
            await UntilAsync(() => filterOptions.Children.Count == 4 && sortOptions.Children.Count == 3);
            Require(filterOptions.Children.Count == 4 && sortOptions.Children.Count == 3,
                $"筛选面板的条目不对：状态 {filterOptions.Children.Count} 项、排序 {sortOptions.Children.Count} 项（电影应为 4／3）");
            Require(filterOptions.Children.Concat(sortOptions.Children).All(row => row is Button { Content: Grid }),
                "筛选面板的行不是「图标＋标签＋勾」那种行");
            await LayoutAsync(wall);
            await SaveProbeScreenAsync("mp-wall-filter-panel-screen.png", OpenMenuPopup());
            try { await CheckWallSearchAsync(wall, (Button)filterOptions.Children[0]); }
            catch
            {
                wallFilter.Flyout.Hide();
                throw;
            }
            // 选状态：墙跟着筛、面板收起（网页端 selectFilter）。
            InvokeSubscriptionButton((Button)filterOptions.Children[3]);
            await UntilAsync(() => wall.ViewModel.WallFilter == MoviePilotSubscriptionWallFilter.Paused);
            Require(wall.ViewModel.WallFilter == MoviePilotSubscriptionWallFilter.Paused, "选中「暂停」没有改到筛选条件");
            await UntilAsync(() => !wallFilter.Flyout.IsOpen);
            Require(!wallFilter.Flyout.IsOpen, "选完状态，筛选面板没有收起");
            wall.ViewModel.SelectWallFilter(MoviePilotSubscriptionWallFilter.All);
            await LayoutAsync(wall);
            // 2026-11-16 用户令：墙上的卡片宽度要跟媒体库一样跟着窗口走（从前钉死 340／352）。
            await CheckSubscriptionWallSizingAsync(wall);
            await CheckSubscriptionWallMenuAnchorAsync(wall, "movie");

            SelectSidebarItem(series);
            await UntilAsync(() => shell.CurrentTag == HomeLayout.MoviePilotSeries);
            // 换目的地是**新的一页**（Frame 不缓存页面），旧那一页在 OnNavigatedFrom 里已经放开它的订阅数据 ——
            // 从旧实例读到的 ViewModel 已经换回它自己的备用属主，IsReady 永远是假。
            var seriesPage = (MoviePilotSubscriptionsPage)shell.Pages.Content;
            await UntilAsync(() => seriesPage.ViewModel.IsReady);
            await LayoutAsync(seriesPage);
            Require(appTitle.Text == HomeLayout.FixedTitle(HomeLayout.MoviePilotSeries), "切换订阅入口后标题栏未更新为电视剧订阅");
            RequireSubscriptionDetail(seriesPage);
            Require(Get<TextBlock>(seriesPage, "DetailCount").Text == seriesPage.ViewModel.SeriesNote
                && Get<WrapRow>(seriesPage, "DetailToolbar").Visibility == Visibility.Visible, "电视剧订阅没有显示本分类计数");
            var seriesPosters = Descendants(Get<MoviePilotSubscriptionPosterWallView>(seriesPage, "PosterWall"))
                .OfType<MoviePilotSubscriptionPoster>().Where(poster => poster.ActualWidth > 0).ToArray();
            Require(seriesPosters.Length > 0 && seriesPosters.All(poster => poster.Card?.Subscription.IsSeries == true),
                "电视剧详情海报墙没有只画电视剧");
            await SelectSubscriptionTabAsync(seriesPage, Get<ToggleButton>(seriesPage, "SubscriptionsTabButton"));
            var seriesWall = Get<MoviePilotSubscriptionWallView>(seriesPage, "Wall");
            Require(seriesWall.Visibility == Visibility.Visible
                && seriesPage.ViewModel.Wall.Count > 0
                && seriesPage.ViewModel.Wall.All(card => card.Subscription.IsSeries),
                "电视剧订阅页没有只画电视剧那一排");
            await CheckSubscriptionWallMenuAnchorAsync(seriesWall, "series");

            nav.IsPaneOpen = false;
            await LayoutAtClientSizeAsync(shell, 600, 560);
            Require(appTitle.Visibility == Visibility.Visible && appTitle.ActualWidth > 0 && !appTitle.IsTextTrimmed
                && appTitle.Text == HomeLayout.FixedTitle(HomeLayout.MoviePilotSeries), "最小浏览窗口下电视剧订阅库名没有完整显示");
            await SaveProbeScreenAsync("sidebar-moviepilot-series-minimum-screen.png");
            await LayoutAtClientSizeAsync(shell, 1240, 900);
            nav.IsPaneOpen = true;
            await LayoutAsync(shell);

            // 断线：两条入口当场收起，这一页也退掉，返回历史里不留。栏里没有「订阅」分区标题要跟着收 ——
            // 它们本来就跟库项同排（2026-11-18 起），收起来只是少两行入口。
            fixture.Settings.MoviePilot.Enabled = false;
            await UntilAsync(() => movies.Visibility == Visibility.Collapsed && series.Visibility == Visibility.Collapsed);
            Require(nav.MenuItems.OfType<NavigationViewItemHeader>().All(header => (string?)header.Content != "订阅"),
                "断线后栏里又冒出一条「订阅」分区标题");
            await UntilAsync(() => shell.Pages.Content is not MoviePilotSubscriptionsPage);
            Require(shell.Pages.BackStack.All(entry => entry.SourcePageType != typeof(MoviePilotSubscriptionsPage))
                && shell.Pages.ForwardStack.All(entry => entry.SourcePageType != typeof(MoviePilotSubscriptionsPage)),
                "断线后返回或前进历史里还留着订阅列表页");
            // 断线只收那两条入口：账号那一颗和栏底的设置照旧在各自的位置上。
            var account = Get<Button>(shell, "AccountButton");
            Require(account.Visibility == Visibility.Visible
                && Left(account, shell) > shell.ActualWidth / 2
                && Top(account, shell) + account.ActualHeight <= HomePage.ChromeHeight + 1,
                "断线后账号那一颗离开了标题栏右上角");
            Require(Get<NavigationViewItem>(shell, "SidebarSettings").Visibility == Visibility.Visible, "断线后设置入口丢了");
        }
        finally
        {
            RemoveNavigatingSidebar(shell);
            _window!.PlaybackTitleBar = false;
            _window.SetTitleBarHoles();
            HomeMotion.ApplyPreference(originalAnimations, originalGpu);
            ResizeInspect(1420, 980);
        }

        static async Task SelectSubscriptionTabAsync(MoviePilotSubscriptionsPage target, ToggleButton button)
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button)!;
            ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();
            await UntilAsync(() => button.IsChecked == true);
            await LayoutAsync(target);
            var tabs = Get<Border>(target, "TabSurface");
            await WaitForPageTabAsync(target);
            RequirePageTab(button);
            Require(Descendants(tabs).OfType<ToggleButton>().Count(tab => tab.IsChecked == true) == 1,
                "切换订阅分区后应当仅有一项选中");
        }
    }

    private async Task SidebarLibraryPreviewAsync() => await RunSidebarPreviewAsync(hover: false);
    private Task SidebarPreviewPointerAsync() => RunSidebarPreviewAsync(hover: true);

    private async Task RunSidebarPreviewAsync(bool hover)
    {
        var motion = HomeMotion.PreferenceLevel;
        var originalGpu = HomeMotion.GpuPreferenceEnabled;
        using var fixture = CreateFixture(new SubscriptionProbeServer { Poster = await FixtureImageAsync(400, 600) });
        fixture.Settings.Ui.AnimationsEnabled = false;
        fixture.Settings.Ui.SidebarExpanded = false;
        var picture = await FixtureImageAsync(400, 600);
        var release = Pending<bool>();
        var armed = false;
        async Task<HttpResponseMessage> PictureAsync(string path, CancellationToken token)
        {
            if (path.Contains("/rail-late-0/", StringComparison.Ordinal)) await release.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(picture) };
        }
        var movies = Enumerable.Range(0, 3)
            .Select(index => ProbeMovie("preview-movie-" + index, "预览影片 " + (index + 1), "poster")).ToArray();
        var late = Enumerable.Range(0, 3).Select(i => ProbeMovie("rail-late-" + i, "匿名影片 " + (i + 1), "rail")).ToArray();
        fixture.Transport.Reply = (request, token) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            Require(request.Method == HttpMethod.Get, "预览探针拒绝服务器写入");
            if (path.Contains("/Images/", StringComparison.Ordinal)) return PictureAsync(path, token);
            var items = Volatile.Read(ref armed) ? late : movies;
            if (path.EndsWith("/Views", StringComparison.Ordinal))
                return Task.FromResult(Json(new
                {
                    Items = PreviewLibraries(),
                    TotalRecordCount = 14
                }));
            if (path.EndsWith("/Items/Latest", StringComparison.Ordinal)) return Task.FromResult(Json(items));
            if (path.EndsWith("/Items", StringComparison.Ordinal) || path.EndsWith("/Items/Resume", StringComparison.Ordinal))
                return Task.FromResult(Json(new { Items = items, TotalRecordCount = items.Length }));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        await fixture.SelectAsync();
        await ConnectMoviePilotAsync(fixture);
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        Field(shell, "_window", _window);
        _root.Children.Add(shell);
        try
        {
            HomeMotion.ApplyPreference(false);
            await (Task)Call(shell, "EnterShellAsync")!;
            await UntilAsync(() => shell.ActiveContentReady && shell.LibraryViews.Count == 14);
            foreach (var width in new[] { 760, 641 })
            {
                ResizeProbeClient(width, 650);
                var navView = Get<NavigationView>(shell, "Sidebar");
                await LayoutAsync(shell);
                Require(!navView.IsPaneOpen && navView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftCompact
                    && Math.Abs(shell.ActualWidth - width) < 1, $"预览未进入 {width} DIP 图标栏");
                // 图标栏条目多到要滚动：这正是用户报「悬浮框跑到最上面」的那一档 —— 预览跟的库项在栏底。
                var scrollers = Descendants(navView).OfType<ScrollViewer>().ToArray();
                foreach (var scroller in scrollers)
                {
                    scroller.ChangeView(null, scroller.ScrollableHeight, null, true);
                }
                await Task.Delay(250);
                await LayoutAsync(shell);
                var anchor = navView.MenuItems.OfType<NavigationViewItem>()
                    .Last(item => item.Visibility == Visibility.Visible && item.Tag is string key
                        && shell.LibraryViews.Any(view => HomeLayout.LibraryKey(view) == key
                            && (!hover || view.CollectionType == "movies")));
                if (hover)
                {
                    Volatile.Write(ref armed, true);
                    await CheckSidebarPreviewPointerAsync(shell, anchor, release);
                    break;
                }
                var tag = (string)anchor.Tag!;
                await InspectLibraryPreviewAsync(shell, fixture, tag, width);
                await InspectSubscriptionPreviewAsync(shell, width);
            }
            Require(fixture.Actions.Plays == 0 && fixture.Transport.Requests.All(request => request.StartsWith("GET ", StringComparison.Ordinal)),
                "预览界面验证触发播放或服务器写入");
        }
        finally
        {
            release.TrySetResult(true);
            Call(shell, "HideLibraryPreview");
            Call(shell, "StopMoviePilotMonitoring");
            Call(shell, "ReleaseContent");
            shell.SignInRoot.Detach();
            Field(shell, "_window", null);
            _root.Children.Remove(shell);
            _window!.PlaybackTitleBar = false;
            _window.SetTitleBarHoles();
            HomeMotion.ApplyPreference(motion, originalGpu);
            ResizeInspect(1420, 980);
        }
    }

    // 由真实停驻计时器展开。封面和播放键全程只悬停，首页标题只用作移出落点。
    private async Task CheckSidebarPreviewPointerAsync(ShellPage shell, NavigationViewItem anchor, TaskCompletionSource<bool> release)
    {
        var window = _window!;
        var top = window.TopMost;
        var pointer = new ShellProbePointer(window.Handle, IsBrowsePointerHost);
        var panel = Get<Border>(shell, "LibraryPreviewPanel");
        var title = Get<TextBlock>(shell, "LibraryPreviewTitle");
        var cells = Get<Grid>(shell, "LibraryPreviewCovers");
        var samples = new List<object>();
        var scale = _root.XamlRoot.RasterizationScale;
        var moves = 0;
        Point delivered = default;
        var tracking = false;
        PointerEventHandler moved = (_, args) =>
        {
            delivered = args.GetCurrentPoint(_root).Position;
            moves++;
            _heldCapturePointer?.CheckPosition();
            if (tracking) pointer.CheckPosition();
        };
        _root.AddHandler(UIElement.PointerMovedEvent, moved, true);
        try
        {
            var away = Descendants(shell).OfType<ShelfHead>().Where(head => !head.Offer)
                .Select(head => Get<TextBlock>(head, "TitleText"))
                .First(label => label.IsLoaded && label.ActualWidth > 0 && Hit(label, Center(label)));
            Require(IsBrowsePointerHost(), "图标栏行程需要主屏匿名探针窗口");
            window.TopMost = true;
            await ActivateBrowsePointerAsync(pointer);
            tracking = true;
            await MoveAsync(away, "首页媒体库标题");
            await UntilAsync(() => panel.Visibility == Visibility.Collapsed);
            HomeMotion.ApplyPreference(true);
            var animated = HomeMotion.AnimationsEnabled;
            var start = Environment.TickCount64;
            var rail = Bounds(Get<Grid>(shell, "SidebarHost"), _root);
            await MoveAsync(anchor, "图标栏媒体库", new Point(rail.Left + rail.Width / 2, Center(anchor).Y));
            await UntilAsync(() => panel.Visibility == Visibility.Visible);
            var dwell = Environment.TickCount64 - start;
            Require(dwell >= PosterHoverDwell.DelayMs && pointer.CheckPosition() && title.Text == anchor.Content as string,
                $"图标栏未按真实停驻展开对应库，耗时 {dwell} ms");
            var surface = Get<SurfaceMotion>(shell, "_previewMotion");
            await UntilAsync(() => !surface.IsAnimating && cells.Children.Count == 3 && title.ActualWidth > 0);
            await MoveAsync(title, "预览标题");
            var open = Descendants(cells).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "SidebarLibraryPreviewOpen_0");
            var cover = (Grid)VisualTreeHelper.GetParent(open);
            var play = cover.Children.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "SidebarLibraryPreviewPlay_0");
            var content = (Grid)open.Content;
            var image = content.Children.OfType<Image>().Single();
            var shade = content.Children.OfType<Border>().Single();
            Require(open.Tag is EmbyItem { Id: "rail-late-0" } && ReferenceEquals(play.Tag, open.Tag),
                "实际停驻没有打开预留晚图的可播放封面");
            Require(HoverMask.TryGet(shade, out var attached), "预览封面未绑定遮罩");
            var mask = attached!;
            var bounds = Bounds(cover, _root);
            var inside = new Point(bounds.Left + 12, bounds.Top + 16);
            var atTitle = delivered;
            _heldCapturePointer = pointer;
            void HoldPreviewInput()
            {
                Require(pointer.CheckPosition() && pointer.Owns(ProbeScreenPoint(atTitle)),
                    $"预览取帧期间光标或前台已易主，收到 {moves} 次移动");
                var hit = Hit(title, atTitle);
                var sameCard = ReferenceEquals(open.Tag, play.Tag);
                Require(panel.Visibility == Visibility.Visible && panel.IsHitTestVisible && surface.IsShown
                    && hit && image.IsLoaded && sameCard,
                    $"指针仍停在标题时预览提前退出、改位或被回收。moves={moves} title={atTitle} last={delivered} "
                    + $"panel={panel.Visibility} interactive={panel.IsHitTestVisible} shown={surface.IsShown} "
                    + $"hit={hit} loaded={image.IsLoaded} sameCard={sameCard}");
            }
            await CheckDelayedArtworkAsync(image, () => release.TrySetResult(true), panel, "sidebar-preview", HoldPreviewInput);
            Require(!mask.Hovered && !play.IsHitTestVisible && play.Opacity == 0 && shade.Opacity == 0,
                "晚图到达时无故露出播放键");
            await CaptureAsync("before");
            await MoveAsync(open, "封面", inside);
            await UntilAsync(Held);
            await CaptureAsync("held");
            await MoveAsync(play, "播放键");
            Require(Held() && Hit(play, Center(play)), "进入播放键造成遮罩退出或播放键不可命中");
            await MoveAsync(title, "离开封面");
            await UntilAsync(Clear);
            if (animated)
            {
                // 第二次进入只停住生产时钟，不伪造事件。移出时从可见中间帧反向，随后关闭动画验证即时落定。
                async Task<(Storyboard Shade, Storyboard Play)> FreezeAsync(bool entering)
                {
                    var held = Pending<(Storyboard Shade, Storyboard Play)>();
                    void Freeze(object? sender, object args)
                    {
                        if (held.Task.IsCompleted || mask.Hovered != entering
                            || ShadeBoard() is not { } a || PlayBoard() is not { } b) return;
                        a.Pause();
                        b.Pause();
                        held.TrySetResult((a, b));
                    }
                    cover.PointerEntered += Freeze;
                    cover.PointerExited += Freeze;
                    CompositionTarget.Rendering += Freeze;
                    try
                    {
                        if (entering) await MoveAsync(open, "中断前进入封面", inside);
                        else await MoveAsync(title, "途中移出");
                        return await held.Task.WaitAsync(TimeSpan.FromSeconds(2));
                    }
                    finally
                    {
                        cover.PointerEntered -= Freeze;
                        cover.PointerExited -= Freeze;
                        CompositionTarget.Rendering -= Freeze;
                    }
                }
                var boards = await FreezeAsync(entering: true);
                foreach (var ms in new[] { 0, 44 })
                {
                    boards.Shade.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                    boards.Play.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                    await WaitForDiagnosticsFrameAsync();
                    await WaitForDiagnosticsFrameAsync();
                    Require(play.IsHitTestVisible && (ms == 0 ? shade.Opacity < .01 && play.Opacity < .01
                        : shade.Opacity is > .01 and < HoverMask.ShadeOpacity && play.Opacity is > .01 and < .99),
                        $"播放键和暗罩在 {ms} ms 未同步");
                    await CaptureAsync(ms == 0 ? "start" : "middle");
                }
                var opacity = (Shade: shade.Opacity, Play: play.Opacity);
                var reverse = await FreezeAsync(entering: false);
                Require(!ReferenceEquals(boards.Shade, reverse.Shade) && !ReferenceEquals(boards.Play, reverse.Play)
                    && !play.IsHitTestVisible, "移出时没有撤销原时钟或播放键仍接收点击");
                reverse.Shade.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(28));
                reverse.Play.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(28));
                await WaitForDiagnosticsFrameAsync();
                await WaitForDiagnosticsFrameAsync();
                Require(shade.Opacity > 0 && shade.Opacity < opacity.Shade && play.Opacity > 0 && play.Opacity < opacity.Play,
                    "遮罩和播放键未从进入中间帧同步淡出");
                await CaptureAsync("reverse");
            }
            HomeMotion.ApplyPreference(false);
            Require(Clear(), "关动画未立即撤销遮罩和播放键");
            await MoveAsync(open, "关动画进入", inside);
            Require(Held(), "关动画后播放键或暗罩没有随真实进入立即显示");
            await CaptureAsync("disabled");
            var hidden = Descendants(panel).ToHashSet();
            var former = delivered;
            var exit = System.Diagnostics.Stopwatch.StartNew();
            await MoveAsync(away, "离开预览");
            Require(Clear(), "关动画后移出未即时撤销播放键");
            var actionsOffMs = exit.Elapsed.TotalMilliseconds;
            await UntilAsync(() =>
            {
                Require(pointer.CheckPosition(), "等待图标栏预览关闭时指针或前台已易主");
                return panel.Visibility == Visibility.Collapsed;
            });
            samples.Add(new { actionsOffMs, closedMs = exit.Elapsed.TotalMilliseconds });
            VerifyClosed("closed");
            await SaveProbeScreenAsync("sidebar-preview-hover-closed-screen.png");
            VerifyClosed("closed-after-capture");
            Require(pointer.CheckPosition(), "图标栏行程结束前光标或前台已易主");
            tracking = false;
            pointer.Dispose();
            Require(pointer.Restored, "图标栏行程未归还指针");
            await WritePerformanceEvidenceAsync("sidebar-preview-pointer.json", new
            {
                animated,
                dwell,
                moves,
                samples,
                cleared = true,
                pointer.Restored,
                handle = window.Handle.ToInt64()
            });

            void VerifyClosed(string stage)
            {
                VerifyBrowseExit(pointer, away, former, hidden, samples, stage);
                Require(panel.Visibility == Visibility.Collapsed && !surface.IsShown && !surface.IsAnimating
                    && cells.Children.Count == 0 && !HoverMask.TryGet(shade, out _) && image.Source is null
                    && !ArtworkArrival.GetIsEnabled(image) && ArtworkArrival.CurrentBoard(image) is null && Clear(),
                    "预览离开后残留图片、命中或悬停时钟");
            }
            Storyboard? ShadeBoard() => Get<FeedbackMotion?>(mask, "_motion")?.Current;
            Storyboard? PlayBoard() => Get<FeedbackMotion?>(mask, "_playMotion")?.Current;
            bool Clear() => !mask.Hovered && !play.IsHitTestVisible && play.Opacity == 0 && shade.Opacity == 0
                && ShadeBoard() is null && PlayBoard() is null;
            bool Held() => mask.Hovered && play.IsHitTestVisible && play.Opacity == 1 && Math.Abs(shade.Opacity - HoverMask.ShadeOpacity) < .001
                && ShadeBoard() is null && PlayBoard() is null;
            async Task CaptureAsync(string phase)
            {
                var target = ProbeScreenPoint(delivered);
                Require(pointer.CheckPosition() && pointer.Owns(target) && panel.IsHitTestVisible && Bounds(cover, _root) == bounds
                    && !play.IsTabStop && !shade.IsHitTestVisible, $"预览 {phase} 取帧前光标、封面或焦点规则异常，收到 {moves} 次移动");
                samples.Add(new { phase, shade = shade.Opacity, play = play.Opacity, play.IsHitTestVisible, mask.Hovered, bounds.Width, bounds.Height });
                await SaveProbeScreenAsync($"sidebar-preview-hover-{phase}-screen.png");
                Require(pointer.CheckPosition() && pointer.Owns(target) && panel.IsHitTestVisible && surface.IsShown
                    && Bounds(cover, _root) == bounds, $"预览 {phase} 截图期间光标被接管或布局发生变化，收到 {moves} 次移动");
            }
        }
        catch (Exception error)
        {
            await WritePerformanceEvidenceAsync("sidebar-preview-pointer-failure.json", new
            {
                moves,
                samples,
                pointer.Interruption,
                error = error.ToString()
            });
            throw;
        }
        finally
        {
            _heldCapturePointer = null;
            _root.RemoveHandler(UIElement.PointerMovedEvent, moved);
            HomeMotion.ApplyPreference(false);
            try { pointer.Dispose(); }
            finally { window.TopMost = top; }
        }

        Point Center(FrameworkElement element) => element.TransformToVisual(_root)
            .TransformPoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
        bool Hit(FrameworkElement element, Point local) => VisualTreeHelper.FindElementsInHostCoordinates(local, _root).Contains(element);
        async Task MoveAsync(FrameworkElement element, string step, Point? at = null)
        {
            var local = at ?? Center(element);
            if (ShellProbePointer.At(ProbeScreenPoint(local))) local = new Point(local.X + 4, local.Y);
            var target = ProbeScreenPoint(local);
            var count = moves;
            Require(Hit(element, local) && pointer.TryMove(target), $"{step}未命中、被遮挡或光标已被接管");
            NativePoint actual = default;
            var pinned = false;
            await UntilAsync(() =>
            {
                Require(pointer.CheckPosition() && pointer.Owns(target), $"{step}等待移动时失去主屏前台或指针");
                Require(Native.GetCursorPos(out var observed), $"{step}读取实际指针失败");
                if (!pinned && Math.Abs(observed.X - target.X) <= 1 && Math.Abs(observed.Y - target.Y) <= 1)
                {
                    pinned = pointer.Pin(target, out actual, observed);
                    Require(pinned, $"{step}实际落点不在主窗");
                }
                return pinned && moves > count && Math.Abs(delivered.X - local.X) * scale <= 1
                    && Math.Abs(delivered.Y - local.Y) * scale <= 1;
            });
            var landed = BrowsePointerPoint(actual);
            Require(Hit(element, delivered) && Hit(element, landed) && pointer.CheckPosition(),
                $"{step}真实落点与指针回执不一致");
            samples.Add(new
            {
                step,
                moves,
                actual.X,
                actual.Y,
                xamlX = delivered.X,
                xamlY = delivered.Y,
                foreground = Native.GetForegroundWindow() == window.Handle,
                owns = pointer.Owns(actual)
            });
        }
    }

    /// <summary>
    /// 侧栏两条订阅入口的悬停预览（2026-11-18 用户令「给侧边栏的订阅也加悬浮」）：与库项同一块面板、
    /// 同一条摆位与动效；三张订阅海报，点海报进那条订阅的详情页（这里只验布局与按钮语义，不点）。
    /// </summary>
    private async Task InspectSubscriptionPreviewAsync(ShellPage shell, int width)
    {
        var preview = Get<Border>(shell, "LibraryPreviewPanel");
        var previewCovers = Get<Grid>(shell, "LibraryPreviewCovers");
        var previewTitle = Get<TextBlock>(shell, "LibraryPreviewTitle");
        var previewMore = Get<Button>(shell, "LibraryPreviewMore");
        var item = Get<NavigationViewItem>(shell, "SidebarMoviePilotMovies");
        Require(item.Visibility == Visibility.Visible, "MoviePilot 可用时侧栏没有订阅入口");
        try
        {
            await (Task)Call(shell, "ShowLibraryPreviewAsync", item, HomeLayout.MoviePilotMovies)!;
            await UntilAsync(() => preview.Visibility == Visibility.Visible && previewCovers.Children.Count == 3);
            await LayoutAsync(preview);
            Require(previewTitle.Text == "订阅·电影", $"订阅悬停预览的标题不对：{previewTitle.Text}");
            Require(previewMore.Visibility == Visibility.Visible, "聚合模式下订阅预览没有「查看更多」");
            var buttons = Descendants(previewCovers).OfType<Button>().ToArray();
            Require(buttons.Length == 3
                && buttons.All(button => button.Tag is MoviePilotSubscription)
                && buttons.All(button => AutomationProperties.GetName(button).StartsWith("打开订阅：", StringComparison.Ordinal))
                && buttons.All(button => AutomationProperties.GetAutomationId(button).StartsWith("SidebarSubscriptionPreviewOpen_", StringComparison.Ordinal)),
                "订阅悬停预览没有三颗打开订阅的封面按钮");
            var titles = previewCovers.Children.OfType<StackPanel>()
                .Select(cell => cell.Children.OfType<TextBlock>().LastOrDefault()?.Text).ToArray();
            Require(titles.Length == 3 && titles.All(title => !string.IsNullOrEmpty(title)), "订阅悬停预览的封面下没有片名");
            await UntilAsync(() => Descendants(previewCovers).OfType<Image>().Any(picture => picture.Source is not null));
            await SaveProbeScreenAsync($"sidebar-subscription-preview-{width}-screen.png");
        }
        finally
        {
            Call(shell, "HideLibraryPreview");
            await UntilAsync(() => preview.Visibility == Visibility.Collapsed);
        }
    }

    /// <summary>
    /// 图标栏条目多到装不下：末尾那一项因此落在栏底，第二次摆位（封面读完）若把上一次的 top 算进
    /// 面板高度，预览就会从那一项跳到内容区最上面（2026-11-18 用户截图）。
    /// </summary>
    private static EmbyItem[] PreviewLibraries() => Enumerable.Range(0, 14)
        .Select(index => ProbeLibrary("preview-library-" + index,
            index == 13 ? "预览音乐库" : "预览电影库 " + (index + 1), index == 13 ? "music" : "movies")).ToArray();

    private async Task InspectLibraryPreviewAsync(ShellPage shell, Fixture fixture, string moviesTag, int width)
    {
        var nav = Get<NavigationView>(shell, "Sidebar");
        var host = Get<Grid>(shell, "SidebarHost");
        // 折叠侧栏的媒体库悬停预览（2026-11-13 用户令）：沿图标栏右沿展开、不压栏，库名/封面在，
        // 聚合模式下多一颗「查看更多」。展示入口验证布局/图片，静止计时与点击抑制由源码链接夹具覆盖。
        var preview = Get<Border>(shell, "LibraryPreviewPanel");
        var previewCovers = Get<Grid>(shell, "LibraryPreviewCovers");
        var previewTitle = Get<TextBlock>(shell, "LibraryPreviewTitle");
        var previewMeta = Get<TextBlock>(shell, "LibraryPreviewMeta");
        var previewMore = Get<Button>(shell, "LibraryPreviewMore");
        var previewItem = nav.MenuItems.OfType<NavigationViewItem>().Single(item => item.Tag as string == moviesTag);
        var aggregate = fixture.Settings.AggregateMode;
        try
        {
            fixture.Settings.AggregateMode = true;
            // 明确展示入口只验布局/图片；静止计时与点击抑制由源码链接夹具验证，不冒充物理指针。
            await (Task)Call(shell, "ShowLibraryPreviewAsync", previewItem, moviesTag)!;
            await UntilAsync(() => preview.Visibility == Visibility.Visible && previewCovers.Children.Count == 3);
            await LayoutAsync(preview);
            Require(Left(preview, shell) >= host.ActualWidth + 7 && Top(preview, shell) >= HomePage.ChromeHeight - 1,
                $"媒体库悬停预览压住侧栏或跑出内容区：left={Left(preview, shell):0} rail={host.ActualWidth:0} top={Top(preview, shell):0}");
            // 摆位跟住被悬停的库项：顶边 = 项顶 − 8，只在会掉出窗口底时上移。第二次摆位（封面读完）也算过。
            var expectedTop = Math.Clamp(Top(previewItem, shell) - 8, HomePage.ChromeHeight + 8,
                Math.Max(HomePage.ChromeHeight + 8, shell.ActualHeight - preview.ActualHeight - 8));
            Require(Math.Abs(Top(preview, shell) - expectedTop) <= 1.5,
                $"媒体库悬停预览没有跟住库项：top={Top(preview, shell):0.#}，应为 {expectedTop:0.#}"
                + $"（项 {Top(previewItem, shell):0.#}、面板高 {preview.ActualHeight:0.#}、窗口高 {shell.ActualHeight:0.#}）");
            Require(previewTitle.Text == previewItem.Content as string, "媒体库悬停预览的库名不对");
            Require(previewMeta.Visibility == Visibility.Collapsed, "媒体库悬停预览仍显示服务器名副标题");
            Require(previewMore.Visibility == Visibility.Visible, "聚合模式下没有「查看更多」");
            // 一颗封面现在是一格「图 + 片名」的竖排；详情面和播放键是同一画框里的兄弟按钮，
            // 不嵌套、不互相触发。这里只核对静止态的语义，指针悬停由源码链接夹具覆盖。
            var coverButtons = Descendants(previewCovers).OfType<Button>()
                .Where(button => AutomationProperties.GetAutomationId(button).StartsWith("SidebarLibraryPreviewOpen_", StringComparison.Ordinal)).ToArray();
            var playButtons = Descendants(previewCovers).OfType<Button>()
                .Where(button => AutomationProperties.GetAutomationId(button).StartsWith("SidebarLibraryPreviewPlay_", StringComparison.Ordinal)).ToArray();
            Require(coverButtons.Length == 3 && playButtons.Length == 3, "可播放封面没有三颗详情按钮和三颗独立播放按钮");
            var coverTitles = previewCovers.Children.OfType<StackPanel>()
                .Select(cell => cell.Children.OfType<TextBlock>().LastOrDefault()?.Text).ToArray();
            Require(coverTitles.Length == 3 && coverTitles.All(title => !string.IsNullOrEmpty(title)),
                "预览封面下方没有显示片名");
            foreach (var button in coverButtons)
            {
                Require(button.Tag is EmbyItem item && AutomationProperties.GetName(button) == $"查看{item.Name}详情"
                    && new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke) is IInvokeProvider,
                    "封面详情按钮没有正确的可访问名称、定位句柄或原生调用语义");
            }
            foreach (var button in playButtons)
            {
                Require(button.Tag is EmbyItem item && AutomationProperties.GetName(button) == $"播放：{item.Name}"
                    && button.Opacity == 0 && !button.IsHitTestVisible && !button.IsTabStop
                    && new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke) is IInvokeProvider,
                    "封面播放按钮没有正确的可访问名称、静止悬停态或原生调用语义");
            }
            await UntilAsync(() => Descendants(previewCovers).OfType<Image>().Any(image => image.Source is not null));
            await SaveProbeScreenAsync($"sidebar-library-preview-{width}-screen.png");

            Call(shell, "HideLibraryPreview");
            await UntilAsync(() => preview.Visibility == Visibility.Collapsed);

            fixture.Settings.AggregateMode = false;
            await (Task)Call(shell, "ShowLibraryPreviewAsync", previewItem, moviesTag)!;
            await UntilAsync(() => preview.Visibility == Visibility.Visible);
            await LayoutAsync(preview);
            Require(previewMore.Visibility == Visibility.Collapsed, "非聚合模式仍显示「查看更多」");
        }
        finally
        {
            fixture.Settings.AggregateMode = aggregate;
            Call(shell, "HideLibraryPreview");
        }

    }


}
