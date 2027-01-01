using System.Net;
using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>真实站点 VM 与本树 XAML 契约；不以源码断言冒充 WinUI 渲染或真实输入。</summary>
internal static class SiteGridContractTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Register(string sourceRoot)
    {
        Test("站点说明：关键词与精确搜索的重试入口和匿名取证路径", () => CheckSiteGuide(sourceRoot));
        Test("默认站点说明与设置页显隐探针一致，选择时可沿用服务端设置", () =>
        {
            var shell = Path.Combine(sourceRoot, "src/Momoka.Shell");
            var page = XDocument.Load(Path.Combine(shell, "Views/SettingsPage.xaml"));
            var note = Named(page, "DefaultSearchSites").ElementsAfterSelf().Single(element => element.Name.LocalName == "TextBlock");
            var text = note.Attribute("Text")!.Value;
            Assert.Contains("选择「默认站点」可沿用 MoviePilot 的站点设置", text);
            var probe = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.SettingsRecovery.cs"));
            Assert.Contains(text, probe);
            Assert.Contains("AssertNote(sitesNote, hidden)", probe);
        });
        Test("站点取证：漏掉手动重试、换站后原词恢复或停用提示时拒绝通过", () =>
        {
            var probe = ExactSiteScenario(sourceRoot);
            CheckRetryEvidence(probe);
            foreach (var step in new[] { "RecordAsync(\"failed\")", "Press(retry);", "RecordAsync(\"retry\")", "await RetrySeriesAsync();",
                "search-keyword-sites-pending-screen.png",
                "search-keyword-sites-failed-screen.png", "search-keyword-sites-retry-screen.png", "search-keyword-sites-reconnected.png",
                "Press(submit);", "search-keyword-sites-reconnected-retry-screen.png", "reconnected-retry keyword=",
                "editor.Text = typed;", "await OpenSearchConfirmationAsync(submit, sites);",
                "search-keyword-sites-confirm-screen.png", "Press(Get<Button>(dialog, \"CloseSiteDialog\"));",
                "search-keyword-sites-typed-screen.png", "typed keyword=", "page.Release();", "LibraryRequest.Search(fixture.Services, keyword)",
                "search-keyword-sites-restored-screen.png", "restored keyword=", "Press(resubmit);",
                "search-keyword-sites-unavailable-screen.png", "unavailable keyword=",
                "var confirmation = await OpenSearchConfirmationAsync(resubmit, originalSites);", "ClickDialogPrimary(confirmation);",
                "var subtitleSites = await OpenSearchConfirmationAsync(resubmit, originalSites);",
                "search-subtitle-sites-dialog-screen.png", "ClickDialogPrimary(subtitleSites);" })
            {
                // 只移去最后一次提交，前面几次同名按钮操作不能替重连后的重试作证。
                var index = probe.LastIndexOf(step, StringComparison.Ordinal);
                Assert.True(index >= 0, step);
                var missing = probe.Remove(index, step.Length);
                Assert.Throws<AssertionException>(() => CheckRetryEvidence(missing), step);
            }
        });

        foreach (var clear in new[] { false, true })
        {
            Test("站点网格：已读目录的同词搜索断线后" + (clear ? "尊重明确清空" : "重试沿用原站点"), () =>
            {
                using var fixture = new SiteFixture();
                var service = fixture.Service;
                var transport = fixture.Transport;
                service.SaveSearchSitePreference(service.ConnectionStamp, null, false, [2]);
                using var vm = new MoviePilotVersionsViewModel();
                var cache = new MoviePilotResourceSearchCache();
                vm.Attach(service, new FixtureLauncher());
                vm.UseCache(cache);
                transport.SearchResults = "[" + SearchSitePreferenceTests.Result("旧结果", "站点乙") + "]";
                ResourceFixture.Complete(vm.SearchAsync("Target"));
                Assert.Equal("旧结果", vm.Versions.Single().Title);
                Assert.Equal("站点乙", vm.SearchSites.Summary);

                // 服务在失败回执到达搜索面板之前通知断线。来源收起时沿用页面的取消路径。
                service.AvailabilityChanged += (_, _) => { if (!service.Available) vm.Cancel(); };
                transport.FailSearch = true;
                transport.SearchFailure = HttpStatusCode.ServiceUnavailable;
                ResourceFixture.Complete(vm.SearchAsync("Target"));
                Assert.False(service.Available || vm.Busy || vm.NoticeOpen);
                Assert.True(vm.ShowEmptyNotice && vm.Versions.Count == 0);
                Assert.Contains("上次搜索没有完成", vm.EmptyNotice);
                if (clear) service.SaveSearchSitePreference(service.ConnectionStamp, null, false, []);

                transport.FailSearch = false;
                var requests = transport.Requests.Count;
                var streams = transport.StreamReads;
                ResourceFixture.Complete(service.RefreshAvailabilityAsync());
                vm.ResumeDiagnostics();
                vm.SearchSites.ReloadPreference();
                Assert.True(service.Available && !vm.SearchSites.UseDefault && vm.ShowEmptyNotice);
                Assert.Equal(vm.EmptyNotice, cache.Match(service.ConnectionStamp, "Target")?.EmptyNotice);
                Assert.Equal((requests + 1, streams), (transport.Requests.Count, transport.StreamReads), "仅检查连接");
                Assert.Equal(clear ? "未选择站点" : "站点乙", vm.SearchSites.Summary);
                transport.SearchResults = "[" + SearchSitePreferenceTests.Result("重试结果", "站点乙") + "]";
                ResourceFixture.Complete(vm.SearchAsync("Target"));
                if (clear)
                {
                    Assert.True(vm.ShowEmptyNotice && vm.Versions.Count == 0 && !vm.SearchSites.HasSelection);
                    Assert.Contains("请先选择搜索站点", vm.EmptyNotice);
                    Assert.Equal((requests + 1, streams), (transport.Requests.Count, transport.StreamReads));
                    return;
                }
                Assert.Equal((requests + 2, streams + 1), (transport.Requests.Count, transport.StreamReads));
                Assert.Contains("/search/title?keyword=Target", transport.Requests.Last());
                Assert.Contains("sites=2", transport.Requests.Last());
                Assert.False(vm.ShowEmptyNotice || vm.NoticeOpen);
                Assert.Equal("重试结果", vm.Versions.Single().Title);
            });
        }

        Test("站点网格：入口是原生按钮，内容由单一ContentDialog承载", () =>
        {
            var picker = Load(sourceRoot, "Views/MoviePilotSitePicker.xaml");
            Assert.Equal("Button", Named(picker, "ChooseSites").Name.LocalName);
            Assert.False(picker.Descendants().Any(node => node.Name.LocalName is "Flyout" or "ListView" or "ItemsControl"));
            var dialog = Load(sourceRoot, "Views/MoviePilotSiteDialog.xaml");
            Assert.Equal("ContentDialog", dialog.Root!.Name.LocalName);
            Assert.Equal("None", dialog.Root.Attribute("DefaultButton")?.Value);
            Assert.Equal("关闭站点选择", Named(dialog, "CloseSiteDialog").Attribute("AutomationProperties.Name")?.Value);
            Assert.Equal("选择站点", Named(dialog, "SiteDialogHeader").Descendants()
                .Single(node => node.Name.LocalName == "TextBlock").Attribute("Text")?.Value);
            var styles = Load(sourceRoot, "Theme/Styles.xaml");
            Assert.Equal("{StaticResource EgPosterDialogStyle}", styles.Descendants().Single(node =>
                node.Name.LocalName == "Style" && node.Attribute("TargetType")?.Value == "local:MoviePilotSiteDialog")
                .Attribute("BasedOn")?.Value);
        });

        Test("站点网格：三列自适应、原生整卡Toggle与横向操作条", () => CheckGrid(Load(sourceRoot, "Views/MoviePilotSiteDialog.xaml")));
        Test("站点网格：默认选项始终可见，每次打开自动重读且没有刷新入口", () =>
        {
            var dialog = Load(sourceRoot, "Views/MoviePilotSiteDialog.xaml");
            Assert.True(Named(dialog, "UseDefaultSites").Ancestors().All(node => node.Attribute("Visibility") is null),
                "默认站点不能因详情搜索模式隐藏");
            Assert.False(dialog.Descendants().Any(node => node.Attribute(Xaml + "Name")?.Value == "ReloadSites"));
            Assert.False(dialog.Descendants().Any(node => node.Attribute("Command")?.Value.Contains("RefreshCommand", StringComparison.Ordinal) == true));
            var code = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/MoviePilotSiteDialog.xaml.cs"));
            Assert.Contains("_ = ViewModel.ReloadAsync();", code);
            Assert.DoesNotContain("_ = ViewModel.EnsureLoadedAsync();", code);
            Assert.False(typeof(Momoka.Shell.ViewModels.MoviePilotSitePickerViewModel).GetProperties()
                .Any(property => property.Name == "RefreshCommand"));
        });
        Test("站点网格：退回竖表或固定卡宽被拒绝", () =>
        {
            var dialog = Load(sourceRoot, "Views/MoviePilotSiteDialog.xaml");
            Named(dialog, "SiteChoices").Name = dialog.Root!.Name.Namespace + "ItemsControl";
            Assert.Throws<AssertionException>(() => CheckGrid(dialog));
            dialog = Load(sourceRoot, "Views/MoviePilotSiteDialog.xaml");
            Named(dialog, "SelectSite").SetAttributeValue("Width", "240");
            Assert.Throws<AssertionException>(() => CheckGrid(dialog));
        });

        Test("站点网格：局部主题保留原生模板和三种字典，无截图固定色", () =>
        {
            var controls = Load(sourceRoot, "Theme/MoviePilotSiteControls.xaml");
            var scope = Load(sourceRoot, "Theme/DialogControls.xaml");
            var dialog = Load(sourceRoot, "Views/MoviePilotSiteDialog.xaml");
            Assert.False(dialog.Descendants().Concat(controls.Descendants()).Attributes().Any(attr => attr.Value.StartsWith('#')),
                "站点弹窗及其局部样式应使用主题色");
            Assert.True(dialog.Descendants().Any(node =>
                (string?)node.Attribute("Source") == "ms-appx:///Theme/DialogControls.xaml"));
            Assert.True(scope.Descendants().Any(node => (string?)node.Attribute("Source") == "ms-appx:///Theme/OptionSelection.xaml"));
            Assert.False(controls.Descendants().Any(node => node.Name.LocalName == "ResourceDictionary.ThemeDictionaries"));
            var dictionaries = Load(sourceRoot, "Theme/OptionSelection.xaml").Descendants().Where(node => node.Name.LocalName == "ResourceDictionary"
                && node.Attribute(Xaml + "Key") is not null).ToArray();
            Assert.Equal("Dark|Light|HighContrast", string.Join('|', dictionaries.Select(node => node.Attribute(Xaml + "Key")!.Value)));
            Assert.Equal("44", controls.Descendants().Single(node => (string?)node.Attribute("Property") == "MinHeight").Attribute("Value")?.Value);
            Assert.Equal("{StaticResource EgFilterChoiceStyle}", controls.Descendants().Single(node =>
                node.Attribute(Xaml + "Key")?.Value == "SiteCardToggleStyle").Attribute("BasedOn")?.Value);
            Assert.False(controls.Descendants().Any(node => node.Name.LocalName is "ControlTemplate" or "Color" or "SolidColorBrush"));
            foreach (var dictionary in dictionaries.Where(node => node.Attribute(Xaml + "Key")!.Value != "HighContrast"))
                Assert.Equal("EgAccentSoftBrush", dictionary.Elements().Single(node =>
                    node.Attribute(Xaml + "Key")?.Value == "ToggleButtonBackgroundChecked").Attribute("ResourceKey")?.Value);
        });

        Test("站点网格：草稿按卡退出默认，计数与圆形标识通知，取消零保存", () =>
        {
            using var fixture = new SiteFixture();
            var owner = fixture.Picker();
            using var draft = owner.CreateDraft();
            ResourceFixture.Complete(draft.EnsureLoadedAsync());
            var notified = new List<string>();
            draft.Sites[0].PropertyChanged += (_, args) => notified.Add(args.PropertyName!);
            Assert.True(draft.CanPick && draft.UseDefault);
            draft.Sites[0].Selected = true;
            Assert.False(draft.UseDefault);
            Assert.Equal("已选择 1/2", draft.SelectionText);
            Assert.Equal(Visibility.Visible, draft.Sites[0].SelectedVisibility);
            Assert.Equal(Visibility.Collapsed, draft.Sites[0].UnselectedVisibility);
            Assert.True(notified.Contains("SelectedVisibility") && notified.Contains("UnselectedVisibility"));
            draft.Cancel();
            Assert.False(draft.CommitSelection());
            Assert.True(owner.UseDefault);
            Assert.Equal(0, fixture.Saves);
        });

        Test("站点网格：确认保存一次、同步宿主目录和偏好，保留已有资源", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[" + SearchSitePreferenceTests.Result("既有资源", "站点甲") + "]";
            var vm = new Momoka.Shell.ViewModels.MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            var owner = vm.SearchSites;
            using var draft = owner.CreateDraft();
            ResourceFixture.Complete(draft.EnsureLoadedAsync());
            draft.Sites[1].Selected = true;
            Assert.True(draft.CommitSelection());
            Assert.True(draft.IsDraftOwnerCurrent, "本次保存的同步服务事件不应使草稿过期");
            Assert.Equal(1, fixture.Saves);
            Assert.Equal("2", owner.Selection!.QueryValue());
            Assert.Equal(2, owner.Sites.Count);
            Assert.Equal(1, vm.Versions.Count);
            Assert.Equal(2, fixture.Transport.Requests.Count, "确认只保存，不由VM擅自发出搜索");
        });

        Test("站点网格：全选总是显式选择，清空不退默认且设置可确认", () =>
        {
            using var fixture = new SiteFixture();
            using var draft = fixture.Picker().CreateDraft();
            ResourceFixture.Complete(draft.EnsureLoadedAsync());
            draft.SelectAllCommand.Execute(null);
            draft.SelectAllCommand.Execute(null);
            Assert.False(draft.UseDefault);
            Assert.Equal("1,2", draft.Selection!.QueryValue());
            draft.ClearSelectionCommand.Execute(null);
            Assert.False(draft.UseDefault);
            Assert.False(draft.CanSearch);
            Assert.True(draft.CanComplete);
            Assert.True(draft.CommitSelection());
            Assert.Equal(1, fixture.Saves);
        });

        Test("站点网格：忙态禁操作，读取失败关闭后重开，空态不扩大显式搜索", () =>
        {
            using var fixture = new SiteFixture();
            using var owner = fixture.Picker();
            using var draft = owner.CreateDraft();
            draft.Busy = true;
            Assert.False(draft.CanComplete || draft.CanSearch || draft.CanPick);
            Assert.False(draft.SelectAllCommand.CanExecute(null));
            draft.Busy = false;
            fixture.Transport.FailCatalogue = true;
            ResourceFixture.Complete(draft.EnsureLoadedAsync());
            Assert.True(draft.NoticeOpen);
            Assert.Contains("重新打开", draft.NoticeTitle!);
            draft.Cancel();
            fixture.Transport.FailCatalogue = false;
            fixture.Transport.Catalogue = "[]";
            using var reopened = owner.CreateDraft();
            ResourceFixture.Complete(reopened.ReloadAsync());
            reopened.UseDefault = false;
            Assert.Equal(Visibility.Visible, reopened.EmptyVisibility);
            Assert.Equal("已选择 0/0", reopened.SelectionText);
            Assert.False(reopened.CanSearch);
            Assert.Equal(0, fixture.Saves);
        });

        Test("站点网格：未出现的偏好刷新不覆盖，默认切换保留手动编号", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            var owner = fixture.Picker();
            using var draft = owner.CreateDraft();
            fixture.Transport.Catalogue = "[{\"id\":1,\"name\":\"甲\",\"is_active\":true}]";
            ResourceFixture.Complete(draft.EnsureLoadedAsync());
            Assert.False(draft.CanSearch);
            fixture.Transport.Catalogue = SiteTransport.FullCatalogue;
            ResourceFixture.Complete(draft.ReloadAsync());
            Assert.Equal("2", draft.Selection!.QueryValue());
            draft.UseDefault = true;
            draft.UseDefault = false;
            Assert.Equal("2", draft.Selection!.QueryValue());
            Assert.Equal(1, fixture.Saves);
        });

        Test("站点网格：切连接、宿主重新Attach、离页使旧草稿确认失效", () =>
        {
            using var fixture = new SiteFixture();
            var owner = fixture.Picker();
            using var old = owner.CreateDraft();
            ResourceFixture.Complete(old.EnsureLoadedAsync());
            old.Sites[0].Selected = true;
            owner.Attach(fixture.Service);
            Assert.False(old.CanComplete || old.CommitSelection());
            using var detached = owner.CreateDraft();
            owner.Cancel();
            Assert.False(detached.CommitSelection());
            owner.Attach(fixture.Service);
            using var changed = owner.CreateDraft();
            fixture.Settings.MoviePilot.Username = "different-anonymous-user";
            Assert.False(changed.CanComplete || changed.CommitSelection());
            Assert.Equal(0, fixture.Saves);
        });

        Test("站点网格：保存失败留下草稿和原因，不误报搜索确认", () =>
        {
            using var fixture = new SiteFixture();
            using var draft = fixture.Picker().CreateDraft();
            ResourceFixture.Complete(draft.EnsureLoadedAsync());
            draft.Sites[0].Selected = true;
            fixture.FailSave = true;
            Assert.False(draft.CommitSelection());
            Assert.True(draft.NoticeOpen && draft.NoticeTitle!.Contains("未能保存"));
            fixture.FailSave = false;
            Assert.True(draft.CommitSelection());
            Assert.Equal(2, fixture.Saves);
        });

        Test("站点网格：打开后外部偏好更改拒绝旧草稿覆盖", () =>
        {
            using var fixture = new SiteFixture();
            var owner = fixture.Picker();
            using var draft = owner.CreateDraft();
            ResourceFixture.Complete(draft.EnsureLoadedAsync());
            draft.Sites[0].Selected = true;
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            Assert.False(draft.CanComplete || draft.CommitSelection());
            Assert.Equal(1, fixture.Saves);
            Assert.Equal("2", string.Join(',', fixture.Service.SearchSitePreference().SiteIds));
        });
        Test("站点确认：精确资源、版本、关键词和字幕走同一原生确认入口，直搜遵守本地选择", () =>
        {
            var source = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SearchSites.cs"));
            Assert.Contains("dialog.PrimaryButtonText == UiText.Translate(\"搜索\")", source);
            Assert.Contains("!PanelVisible(Get<Grid>(dialog, \"SearchNowFooter\"))", source);
            var probe = ExactSiteScenario(sourceRoot);
            Assert.Contains("await OpenSearchConfirmationAsync(submitExact, picker)", probe);
            Assert.Contains("await ChangeSiteAsync(cancel: true, replace: true)", probe);
            Assert.Contains("await ChangeSiteAsync(cancel: false, replace: true)", probe);
            Assert.Contains("fixture.Settings.MoviePilot.DirectSearchWithDefaultSites = true", probe);
            Assert.Contains("picker.CurrentDialog is null && MatchesSiteSearch", probe);
            Assert.DoesNotContain("\"ChooseSites\"", probe);
            Assert.DoesNotContain("\"CompleteButton\"", probe);
            Assert.Contains("await OpenSearchConfirmationAsync(submit, picker)", source);
        });

        Test("站点网格：兼容底栏保留旧版按钮布局", () =>
        {
            var dialog = Load(sourceRoot, "Views/MoviePilotSiteDialog.xaml");
            var footer = Named(dialog, "SearchNowFooter");
            var searchNow = Named(dialog, "SearchNowButton");
            var complete = Named(dialog, "CompleteButton");
            Assert.True(footer.Ancestors().Contains(dialog.Root!), "底栏必须挂在弹窗内容里");
            Assert.True(searchNow.Ancestors().Contains(footer) && complete.Ancestors().Contains(footer));
            Assert.Equal("立即搜索", searchNow.Attribute("Content")?.Value);
            Assert.Equal("完成", complete.Attribute("Content")?.Value);
            Assert.Equal("1", complete.Attribute("Grid.Column")?.Value, "完成在右，立即搜索在它左边");
            Assert.Equal("{x:Bind SearchNowVisibility}", footer.Attribute("Visibility")?.Value);
            // 2026-12-05 弹窗表面统一：底栏两颗键改用弹窗那一档的按钮样式（32 高、4 DIP 圆角），
            // 不再借用页面级 EgSecondaryButtonStyle。
            Assert.Equal("{StaticResource EgDialogSecondaryButtonStyle}", searchNow.Attribute("Style")?.Value);
            Assert.Equal("{StaticResource EgDialogPrimaryButtonStyle}", complete.Attribute("Style")?.Value);
        });

        Test("站点网格：确认只保存，由宿主接续搜索", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[" + SearchSitePreferenceTests.Result("既有资源", "站点甲") + "]";
            var vm = new Momoka.Shell.ViewModels.MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            var owner = vm.SearchSites;
            using var draft = owner.CreateDraft();
            ResourceFixture.Complete(draft.EnsureLoadedAsync());
            draft.Sites[1].Selected = true;
            Assert.True(draft.CommitSelection());
            Assert.True(draft.IsDraftOwnerCurrent, "本次保存的同步服务事件不应使草稿过期");
            Assert.Equal(1, fixture.Saves);
            Assert.Equal("2", owner.Selection!.QueryValue());
            Assert.Equal(1, vm.Versions.Count);
            Assert.Equal(2, fixture.Transport.Requests.Count, "确认只保存，不由VM擅自发出搜索");
        });
    }

    private static void CheckSiteGuide(string root)
    {
        var guide = File.ReadAllText(Path.Combine(root, "docs/MoviePilot订阅.md"));
        foreach (var step in new[] { "默认搜索站点", "按回车或点击搜索图标重试", "点击“搜索资源”重试",
            "不会改用默认站点", "确认后搜索", "保留当前结果", "不带入上一部影片的结果和提示",
            "重新连接后显示重试提示", "保留原关键词和站点选择", "离开搜索页后，以原关键词重新进入" })
            Assert.Contains(step, guide);

        var verification = File.ReadAllText(Path.Combine(root, "docs/开发与验证.md"));
        var probe = ExactSiteScenario(root);
        foreach (var output in new[] { "search-exact-sites.txt", "search-exact-sites-failed-screen.png", "search-exact-sites-retry-screen.png",
            "search-keyword-sites-pending-screen.png", "search-keyword-sites-failed-screen.png", "search-keyword-sites-retry-screen.png",
            "search-keyword-sites-reconnected.png", "search-keyword-sites-reconnected-retry-screen.png", "`reconnected-retry`",
            "search-keyword-sites-confirm-screen.png", "search-keyword-sites-typed-screen.png", "search-keyword-sites-restored-screen.png",
            "search-keyword-sites-unavailable-screen.png", "search-subtitle-sites-dialog-screen.png" })
            Assert.Contains(output, verification);
        Assert.Contains("离开搜索页后，以原关键词重新进入", verification);
        CheckRetryEvidence(probe);
    }

    // 同一文件的其他场景也会离页，不能拿它们的 Release 证明本次换站后重进。
    private static string ExactSiteScenario(string root)
    {
        var source = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.SearchSites.cs"));
        var start = source.IndexOf("private async Task ExactResourceSitesAsync()", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("\n    private ", start, StringComparison.Ordinal);
        return end < 0 ? source[start..] : source[start..end];
    }

    private static void CheckRetryEvidence(string probe)
    {
        Assert.Contains("search-exact-sites.txt", probe);
        Assert.Contains("search-exact-sites-{step}-screen.png", probe);
        var offset = 0;
        foreach (var step in new[] { "RecordAsync(\"failed\")", "Press(retry);", "RecordAsync(\"retry\")", "await RetrySeriesAsync();",
            "search-keyword-sites-pending-screen.png", "Press(submit);", "search-keyword-sites-failed-screen.png",
            "Press(submit);", "search-keyword-sites-retry-screen.png", "Press(submit);", "HttpStatusCode.ServiceUnavailable",
            "search-keyword-sites-reconnected.png", "reconnected keyword=", "Press(submit);",
            "search-keyword-sites-reconnected-retry-screen.png", "reconnected-retry keyword=",
            "editor.Text = typed;", "await OpenSearchConfirmationAsync(submit, sites);",
            "search-keyword-sites-confirm-screen.png", "Press(Get<Button>(dialog, \"CloseSiteDialog\"));",
            "search-keyword-sites-typed-screen.png", "typed keyword=", "page.Release();", "LibraryRequest.Search(fixture.Services, keyword)",
            "search-keyword-sites-restored-screen.png", "restored keyword=", "Press(resubmit);",
            "search-keyword-sites-unavailable-screen.png", "unavailable keyword=",
            "var confirmation = await OpenSearchConfirmationAsync(resubmit, originalSites);", "ClickDialogPrimary(confirmation);",
            "var subtitleSites = await OpenSearchConfirmationAsync(resubmit, originalSites);",
            "search-subtitle-sites-dialog-screen.png", "ClickDialogPrimary(subtitleSites);" })
        {
            var index = probe.IndexOf(step, offset, StringComparison.Ordinal);
            Assert.True(index >= 0, "缺少站点取证步骤或顺序错误：" + step);
            offset = index + step.Length;
        }
    }

    private static void CheckGrid(XDocument dialog)
    {
        var grid = Named(dialog, "SiteChoices");
        Assert.Equal("ItemsRepeater", grid.Name.LocalName);
        var layout = grid.Descendants().Single(node => node.Name.LocalName == "UniformGridLayout");
        Assert.Equal("3", layout.Attribute("MaximumRowsOrColumns")?.Value);
        Assert.Equal("168", layout.Attribute("MinItemWidth")?.Value);
        Assert.Equal("Fill", layout.Attribute("ItemsStretch")?.Value);
        Assert.Equal("OnGridSizeChanged", grid.Attribute("SizeChanged")?.Value);
        var card = Named(dialog, "SelectSite");
        Assert.Equal("ToggleButton", card.Name.LocalName);
        Assert.Equal("{x:Bind Selected, Mode=TwoWay}", card.Attribute("IsChecked")?.Value);
        Assert.True(card.Attribute("Width") is null);
        Assert.Equal("WrapRow", Named(dialog, "SiteActions").Name.LocalName);
        foreach (var name in new[] { "SelectAllSites", "ClearSelectedSites", "SelectedSiteCount" })
            Assert.True(Named(dialog, name).Ancestors().Contains(Named(dialog, "SiteActions")));
        Assert.False(dialog.Descendants().Any(node => node.Attribute(Xaml + "Name")?.Value == "ReloadSites"));
        Assert.False(dialog.Descendants().Any(node => node.Name.LocalName is "ListView" or "ItemsControl" or "StackLayout"));
    }

    private static XDocument Load(string root, string relative) => XDocument.Load(Path.Combine(root, "src/Momoka.Shell", relative));
    private static XElement Named(XDocument xml, string name) => xml.Descendants().Single(node => node.Attribute(Xaml + "Name")?.Value == name);
}
