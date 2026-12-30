using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class SearchSitePreferenceTests
{
    internal static void Register()
    {
        Test("搜索站点摘要按当前语言显示，不翻译用户的站点名", () =>
        {
            var language = UiText.Language;
            try
            {
                using var sites = new MoviePilotSitePickerViewModel();
                UiText.Language = UiLanguages.English;
                Assert.Equal("Default sites", sites.Summary);
                sites.UseDefault = false;
                Assert.Equal("No sites", sites.Summary);
                sites.Sites.Add(new(new(1, "站点甲"), _ => { }) { Selected = true });
                Assert.Equal("站点甲", sites.Summary);
                sites.Sites.Add(new(new(2, "站点乙"), _ => { }) { Selected = true });
                Assert.Equal("2 sites", sites.Summary);
                UiText.Language = UiLanguages.Chinese;
                Assert.Equal("已选 2 个站点", sites.Summary);
            }
            finally { UiText.Language = language; }
        });
        Test("搜索站点：未读目录时用已存数量，读完只显示可用站点且不扩大搜索", () =>
        {
            var language = UiText.Language;
            try
            {
                using var fixture = new SiteFixture();
                fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
                using var vm = new MoviePilotResourceViewModel();
                vm.Attach(fixture.Service, ResourceFixture.Media, new FixtureLauncher());
                vm.PrepareSearch();
                UiText.Language = UiLanguages.Chinese;
                Assert.Equal("已选 1 个站点", vm.SearchSites.Summary);
                UiText.Language = UiLanguages.English;
                Assert.Equal("1 site", vm.SearchSites.Summary);
                Assert.False(vm.SearchSites.HasSelection || vm.SearchSites.CanSearch);
                fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [1, 2]);
                Assert.Equal("2 sites", vm.SearchSites.Summary);
                Assert.Equal("Sites changed. Select “Search releases” to apply.", vm.EmptyNotice);
                Assert.Equal(0, fixture.Transport.Requests.Count);
                fixture.Transport.Catalogue = "[]";
                ResourceFixture.Complete(vm.SearchAsync());
                Assert.Equal("No sites", vm.SearchSites.Summary);
                Assert.Equal("The selected sites are unavailable. Choose other sites or use the MoviePilot defaults.", vm.EmptyNotice);
                Assert.False(vm.SearchSites.HasSelection || vm.SearchSites.CanSearch);
                Assert.True(fixture.Transport.Requests.Single().Contains("/site/media/tv"));
                Assert.Equal(0, fixture.Transport.StreamReads);
                fixture.Transport.Catalogue = SiteTransport.FullCatalogue;
                ResourceFixture.Complete(vm.SearchSites.ReloadAsync());
                Assert.Equal("2 sites", vm.SearchSites.Summary);
                Assert.Equal("1,2", vm.SearchSites.Selection!.QueryValue());
                Assert.Equal(2, fixture.Saves);
            }
            finally { UiText.Language = language; }
        });

        Test("搜索站点：首次草稿取消或保存失败不污染宿主，重试成功只通知一次且目录已就绪", () =>
        {
            using var fixture = new SiteFixture();
            using var owner = fixture.Picker();
            var changes = new List<(string Summary, bool Ready, int Count)>();
            owner.SelectionChanged += () => changes.Add((owner.Summary, owner.CanSearch, owner.Sites.Count));
            using (var cancelled = owner.CreateDraft())
            {
                ResourceFixture.Complete(cancelled.ReloadAsync());
                cancelled.Sites[0].Selected = true;
                cancelled.Cancel();
                Assert.False(cancelled.CommitSelection());
            }
            Assert.Equal(0, fixture.Saves);
            using var draft = owner.CreateDraft();
            ResourceFixture.Complete(draft.ReloadAsync());
            draft.Sites[1].Selected = true;
            fixture.FailSave = true;
            Assert.False(draft.CommitSelection());
            Assert.True(draft.NoticeOpen && draft.Sites[1].Selected);
            Assert.True(owner.UseDefault && fixture.Service.SearchSitePreference().UseDefault);
            Assert.Equal(0, owner.Sites.Count);
            Assert.Equal(0, changes.Count);

            fixture.FailSave = false;
            Assert.True(draft.CommitSelection());
            Assert.Equal(("站点乙", true, 2), changes.Single());
            Assert.Equal("2", owner.Selection!.QueryValue());
            Assert.Equal(2, fixture.Saves);
            Assert.Equal(2, fixture.Transport.Requests.Count);
        });

        Test("搜索站点：先注册的窗口在确认广播中恢复默认，不把旧值当成确认成功", () =>
        {
            using var fixture = new SiteFixture();
            using var first = fixture.Picker();
            using var owner = fixture.Picker();
            using var draft = owner.CreateDraft();
            ResourceFixture.Complete(draft.ReloadAsync());
            draft.Sites[1].Selected = true;
            first.SelectionChanged += () =>
            {
                if (!first.UseDefault) fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, true, []);
            };
            Assert.False(draft.CommitSelection(), "另一个窗口先恢复默认，旧确认不能触发后续搜索");
            Assert.False(draft.IsDraftOwnerCurrent || draft.CanComplete);
            Assert.True(owner.UseDefault && first.UseDefault && fixture.Service.SearchSitePreference().UseDefault);
            Assert.Equal(0, owner.Sites.Count);
            Assert.Equal(2, fixture.Saves);
        });

        Test("搜索站点：先注册窗口触发草稿重读与改选，宿主仍显示按下确认时的目录和选择", () =>
        {
            using var fixture = new SiteFixture();
            using var first = fixture.Picker();
            using var owner = fixture.Picker();
            using var draft = owner.CreateDraft();
            ResourceFixture.Complete(draft.ReloadAsync());
            draft.Sites[1].Selected = true;
            first.SelectionChanged += () =>
            {
                fixture.Transport.Catalogue = SiteTransport.FullCatalogue.Replace("站点乙", "改名站点", StringComparison.Ordinal);
                ResourceFixture.Complete(draft.ReloadAsync());
                draft.Sites[0].Selected = true;
            };
            Assert.True(draft.CommitSelection(), "广播期间变化的草稿不能否定已保存的站点");
            Assert.Equal("1,2", draft.Selection!.QueryValue());
            Assert.Equal("改名站点", draft.Sites[1].Name);
            Assert.Equal("站点乙", owner.Summary);
            Assert.Equal("2", owner.Selection!.QueryValue());
            Assert.True(owner.CanSearch && fixture.Service.SearchSitePreference().SiteIds.SequenceEqual([2]));
            Assert.Equal(0, first.Sites.Count, "另一个窗口不能借用确认窗口的目录");
            Assert.Equal(1, fixture.Saves);
        });

        Test("搜索站点：新页面自动恢复选项并在首次搜索前读取目录", () =>
        {
            using var fixture = new SiteFixture();
            var picker = fixture.Picker();
            ResourceFixture.Complete(picker.EnsureLoadedAsync());
            picker.UseDefault = false;
            picker.Sites.Single(site => site.Id == 2).Selected = true;
            Assert.Equal(2, fixture.Saves);
            fixture.Transport.Requests.Clear();
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            Assert.False(vm.SearchSites.UseDefault);
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.Equal(2, fixture.Transport.Requests.Count);
            Assert.True(fixture.Transport.Requests[0].Contains("/site/"));
            Assert.True(fixture.Transport.Requests[1].Contains("sites=2"));
            Assert.False(vm.Busy);
            Assert.True(vm.IsReady);
            Assert.Equal(2, fixture.Saves, "恢复目录不应写盘或取消发起搜索");
        });

        foreach (var (locale, summary, changed, retry) in new[]
        {
            (UiLanguages.Chinese, "已选 1 个站点", "搜索站点已更改，按回车或点击搜索图标重新搜索", "读取搜索站点失败，按回车或点击搜索图标重试"),
            (UiLanguages.English, "1 site", "Sites changed. Press Enter or click Search to search again.", "Couldn’t load search sites. Press Enter or click Search to retry.")
        })
        {
            Test("关键词搜索：其他窗口改站后未读目录，显示已存数量和重搜提示，恢复同词仍一致 " + locale, () =>
            {
                var language = UiText.Language;
                try
                {
                    UiText.Language = locale;
                    using var fixture = new SiteFixture();
                    var cache = new MoviePilotResourceSearchCache();
                    using var vm = new MoviePilotVersionsViewModel();
                    vm.Attach(fixture.Service, new FixtureLauncher());
                    vm.UseCache(cache);
                    ResourceFixture.Complete(vm.SearchAsync("Target"));
                    var before = (fixture.Transport.Requests.Count, fixture.Transport.StreamReads);
                    fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
                    Assert.True(vm.ShowEmptyNotice && !vm.SearchSites.HasSelection);
                    Assert.Equal(summary, vm.SearchSites.Summary);
                    Assert.Equal(changed, vm.EmptyNotice);
                    using var restored = new MoviePilotVersionsViewModel();
                    restored.Attach(fixture.Service, new FixtureLauncher());
                    restored.UseCache(cache);
                    Assert.True(restored.RestoreCached("Target"));
                    Assert.Equal(changed, restored.EmptyNotice);
                    Assert.Equal(before, (fixture.Transport.Requests.Count, fixture.Transport.StreamReads));
                }
                finally { UiText.Language = language; }
            });

            Test("关键词搜索：保存的站点读取失败，原地重试只搜索已选站点 " + locale, () =>
            {
                var language = UiText.Language;
                try
                {
                    UiText.Language = locale;
                    using var fixture = new SiteFixture();
                    fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
                    fixture.Transport.FailCatalogue = true;
                    // 整台服务不可达时来源会收起。这里单独验证目录读取超时后仍可操作的页面。
                    fixture.Transport.CatalogueFailure = HttpStatusCode.RequestTimeout;
                    var cache = new MoviePilotResourceSearchCache();
                    using var vm = new MoviePilotVersionsViewModel();
                    vm.Attach(fixture.Service, new FixtureLauncher());
                    vm.UseCache(cache);
                    ResourceFixture.Complete(vm.SearchAsync("Target"));
                    Assert.True(vm.IsReady && vm.ShowEmptyNotice && !vm.Busy && !vm.NoticeOpen);
                    Assert.Equal(summary, vm.SearchSites.Summary);
                    Assert.Equal(retry, vm.EmptyNotice);
                    vm.Cancel();
                    using var restored = new MoviePilotVersionsViewModel();
                    restored.Attach(fixture.Service, new FixtureLauncher());
                    restored.UseCache(cache);
                    Assert.True(restored.RestoreCached("Target"), "同词返回应恢复失败时的重试提示");
                    Assert.Equal(retry, restored.EmptyNotice);
                    Assert.True(fixture.Transport.Requests.Single().EndsWith("/site/", StringComparison.Ordinal));
                    Assert.Equal(0, fixture.Transport.StreamReads);
                    fixture.Transport.FailCatalogue = false;
                    fixture.Transport.SearchResults = "[" + Result("Target", "站点乙") + "]";
                    ResourceFixture.Complete(restored.SearchAsync("Target"));
                    Assert.Equal("站点乙", restored.SearchSites.Summary);
                    Assert.True(fixture.Transport.Requests.Last().Contains("sites=2", StringComparison.Ordinal));
                    Assert.Equal(1, restored.Versions.Count);
                    Assert.False(restored.ShowEmptyNotice || restored.SearchSites.NoticeOpen || restored.Busy);
                    Assert.Equal(1, fixture.Saves);
                }
                finally { UiText.Language = language; }
            });
        }

        foreach (var web in new[] { false, true })
        {
            Test("资源缓存：只键入新词再确认换站，保留上次的卡片和筛选 " + (web ? "网页预读" : "关键词"), () =>
            {
                using var fixture = new SiteFixture();
                var cache = new MoviePilotResourceSearchCache();
                var keyword = web ? "" : "Target";
                var hits = "[" + Result("Target", "站点甲") + "]";
                fixture.Transport.SearchResults = web ? "{\"success\":true,\"data\":{\"params\":{},\"results\":" + hits + "}}" : hits;
                using var first = new MoviePilotVersionsViewModel();
                first.Attach(fixture.Service, new FixtureLauncher());
                first.UseCache(cache);
                ResourceFixture.Complete(web ? first.LoadCachedResultsAsync() : first.SearchAsync(keyword));
                first.Browser.SiteFacet.Choices.Single().Selected = true;
                Assert.Equal("Target", first.Versions.Single().Title);
                var revision = cache.Revision;

                // LibraryPage.SearchTypingAsync 键入时先把面板收为空态，用户还没提交新词。
                ResourceFixture.Complete(first.SearchAsync(""));
                Assert.False(first.Browser.HasResults);
                using var draft = first.SearchSites.CreateDraft();
                ResourceFixture.Complete(draft.ReloadAsync());
                draft.Sites[1].Selected = true;
                Assert.True(draft.CommitSelection());
                Assert.Equal("站点乙", first.SearchSites.Summary);
                Assert.Equal(revision, cache.Revision, "确认站点不能把未提交的空词写成一批新结果");
                first.Cancel();

                using var restored = new MoviePilotVersionsViewModel();
                restored.Attach(fixture.Service, new FixtureLauncher());
                restored.UseCache(cache);
                Assert.True(restored.RestoreCached(keyword));
                Assert.Equal("Target", restored.Versions.Single().Title);
                Assert.Equal("站点甲", restored.Browser.SiteFacet.Selected.Single());
                Assert.Equal(!web, restored.NoticeOpen, "只有明确知道原查询范围时才提示换站");
                Assert.Equal((2, web ? 0 : 1, 1), (fixture.Transport.Requests.Count, fixture.Transport.StreamReads, fixture.Saves));
            });
        }

        const string unavailable = "所选站点暂不可用，请重新选择或使用 MoviePilot 默认站点";
        foreach (var cleared in new[] { true, false })
        {
            Test("关键词搜索：同词返回时区分站点未选与暂不可用 " + (cleared ? "显式清空" : "全部停用"), () =>
            {
                using var fixture = new SiteFixture();
                fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, cleared ? [] : [2]);
                fixture.Transport.Catalogue = "[]";
                var cache = new MoviePilotResourceSearchCache();
                var expected = cleared ? "请先选择搜索站点，或使用 MoviePilot 默认站点" : unavailable;
                using (var first = new MoviePilotVersionsViewModel())
                {
                    first.Attach(fixture.Service, new FixtureLauncher());
                    first.UseCache(cache);
                    ResourceFixture.Complete(first.SearchAsync("Target"));
                    Assert.True(first.ShowEmptyNotice);
                    Assert.Equal(expected, first.EmptyNotice);
                    first.Cancel();
                }
                using var restored = new MoviePilotVersionsViewModel();
                restored.Attach(fixture.Service, new FixtureLauncher());
                restored.UseCache(cache);
                Assert.True(restored.RestoreCached("Target") && restored.ShowEmptyNotice);
                Assert.Equal(cleared ? "未选择站点" : "已选 1 个站点", restored.SearchSites.Summary);
                Assert.Equal(expected, restored.EmptyNotice);
                Assert.False(restored.NoticeOpen || restored.SearchSites.HasSelection);
                Assert.Equal(1, fixture.Transport.Requests.Count);
                using var draft = restored.SearchSites.CreateDraft();
                ResourceFixture.Complete(draft.ReloadAsync());
                Assert.True(draft.CommitSelection());
                Assert.Equal(expected, restored.EmptyNotice);
                Assert.Equal(2, fixture.Transport.Requests.Count);
                Assert.Equal(0, fixture.Transport.StreamReads);
            });
        }

        foreach (var (issue, useDefault) in new[]
        {
            ("显式清空", true), ("全部停用", true), ("目录超时", true), ("全部停用", false), ("目录超时", false)
        })
        {
            Test($"关键词搜索：离页后{(useDefault ? "改回默认" : "再次确认原站点")}，同词恢复不保留旧提示 {issue}", () =>
            {
                using var fixture = new SiteFixture();
                var service = fixture.Service;
                var transport = fixture.Transport;
                service.SaveSearchSitePreference(service.ConnectionStamp, null, false, issue == "显式清空" ? [] : [2]);
                transport.Catalogue = "[]";
                transport.FailCatalogue = issue == "目录超时";
                transport.CatalogueFailure = HttpStatusCode.RequestTimeout;
                var cache = new MoviePilotResourceSearchCache();
                var blocked = transport.FailCatalogue ? "读取搜索站点失败" : issue == "全部停用" ? unavailable : "请先选择";
                using (var first = new MoviePilotVersionsViewModel())
                {
                    first.Attach(service, new FixtureLauncher());
                    first.UseCache(cache);
                    ResourceFixture.Complete(first.SearchAsync("Target"));
                    Assert.Contains(blocked, first.EmptyNotice);
                    first.Cancel();
                }
                if (useDefault) service.SaveSearchSitePreference(service.ConnectionStamp, null, true, []);
                using var restored = new MoviePilotVersionsViewModel();
                restored.Attach(service, new FixtureLauncher());
                restored.UseCache(cache);
                Assert.True(restored.RestoreCached("Target"));
                restored.SearchSites.ReloadPreference();
                if (!useDefault)
                {
                    Assert.Contains(blocked, restored.EmptyNotice);
                    transport.Catalogue = SiteTransport.FullCatalogue;
                    transport.FailCatalogue = false;
                    restored.SearchSites.RefreshSelection();
                    using var draft = restored.SearchSites.CreateDraft();
                    ResourceFixture.Complete(draft.ReloadAsync());
                    Assert.True(draft.Sites[1].Selected && draft.CommitSelection());
                }
                Assert.Equal(useDefault ? "默认站点" : "站点乙", restored.SearchSites.Summary);
                Assert.True(restored.IsReady && !restored.Busy && restored.ShowEmptyNotice && !restored.NoticeOpen);
                Assert.Equal("搜索站点已更改，按回车或点击搜索图标重新搜索", restored.EmptyNotice);
                Assert.Equal(restored.EmptyNotice, cache.Match(service.ConnectionStamp, "Target")!.EmptyNotice);
                Assert.Equal((useDefault ? 1 : 2, 0, 2), (transport.Requests.Count, transport.StreamReads, fixture.Saves));
            });
        }

        foreach (var fromDefault in new[] { true, false })
        {
            Test("关键词搜索：同词返回保留原结果，只有明确换站才提示重搜 " + (fromDefault ? "默认转手选" : "部分站点停用"), () =>
            {
                using var fixture = new SiteFixture();
                if (!fromDefault) fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [1, 2]);
                fixture.Transport.Catalogue = """[{"id":1,"name":"站点甲","is_active":true}]""";
                fixture.Transport.SearchResults = "[" + Result("已缓存", "站点甲") + "]";
                var cache = new MoviePilotResourceSearchCache();
                using (var first = new MoviePilotVersionsViewModel())
                {
                    first.Attach(fixture.Service, new FixtureLauncher());
                    first.UseCache(cache);
                    ResourceFixture.Complete(first.SearchAsync("Target"));
                }
                var before = (fixture.Transport.Requests.Count, fixture.Transport.StreamReads);
                using (var same = new MoviePilotVersionsViewModel())
                {
                    same.Attach(fixture.Service, new FixtureLauncher());
                    same.UseCache(cache);
                    Assert.True(same.RestoreCached("Target"));
                    Assert.False(same.NoticeOpen, "站点偏好未变时不应误报换站");
                }
                fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
                using var restored = new MoviePilotVersionsViewModel();
                restored.Attach(fixture.Service, new FixtureLauncher());
                restored.UseCache(cache);
                Assert.True(restored.RestoreCached("Target"));
                Assert.Equal("已缓存", restored.Versions.Single().Title);
                Assert.True(restored.NoticeOpen && !restored.ShowEmptyNotice, "恢复旧站卡片时缺少换站提示");
                Assert.Equal("搜索站点已更改", restored.NoticeTitle);
                Assert.True(restored.NoticeMessage!.Contains("按回车"));
                Assert.Equal(before, (fixture.Transport.Requests.Count, fixture.Transport.StreamReads));
            });
        }

        Test("关键词搜索：网页缓存无站点信息，重进时不把手选偏好误报成换站", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            fixture.Transport.SearchResults = """
                {"success":true,"data":{"params":{},"results":[{"torrent_info":{"title":"网页缓存","site_name":"站点甲"}}]}}
                """;
            var cache = new MoviePilotResourceSearchCache();
            using (var first = new MoviePilotVersionsViewModel())
            {
                first.Attach(fixture.Service, new FixtureLauncher());
                first.UseCache(cache);
                ResourceFixture.Complete(first.LoadCachedResultsAsync());
            }
            using var restored = new MoviePilotVersionsViewModel();
            restored.Attach(fixture.Service, new FixtureLauncher());
            restored.UseCache(cache);
            Assert.True(restored.RestoreCached(""));
            Assert.Equal("网页缓存", restored.Versions.Single().Title);
            Assert.False(restored.NoticeOpen || restored.ShowEmptyNotice);
            Assert.Equal(1, fixture.Transport.Requests.Count);
        });

        Test("关键词搜索：搜索超时后改站点，收起上次错误且不自动重试", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.FailSearch = true;
            fixture.Transport.SearchFailure = HttpStatusCode.RequestTimeout;
            using var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.True(fixture.Service.Available && vm.NoticeOpen && !vm.ShowEmptyNotice);
            using var draft = vm.SearchSites.CreateDraft();
            ResourceFixture.Complete(draft.ReloadAsync());
            draft.Sites[0].Selected = true;
            var before = (fixture.Transport.Requests.Count, fixture.Transport.StreamReads);
            Assert.True(draft.CommitSelection());
            Assert.Equal("站点甲", vm.SearchSites.Summary);
            Assert.False(vm.NoticeOpen, "确认换站后不应继续显示上次的搜索错误");
            Assert.Equal(Visibility.Collapsed, vm.NoticeVisibility);
            Assert.True(vm.ShowEmptyNotice && !vm.Busy);
            Assert.Equal("搜索站点已更改，按回车或点击搜索图标重新搜索", vm.EmptyNotice);
            Assert.Equal(before, (fixture.Transport.Requests.Count, fixture.Transport.StreamReads));
        });

        Test("关键词搜索：英文界面换站保留原卡片，操作提示对应回车和搜索图标", () =>
        {
            var language = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                using var fixture = new SiteFixture();
                fixture.Transport.SearchResults = "[" + Result("Target", "站点甲") + "]";
                using var vm = new MoviePilotVersionsViewModel();
                vm.Attach(fixture.Service, new FixtureLauncher());
                ResourceFixture.Complete(vm.SearchAsync("Target"));
                var row = vm.Versions.Single();
                using var draft = vm.SearchSites.CreateDraft();
                ResourceFixture.Complete(draft.ReloadAsync());
                draft.Sites[1].Selected = true;
                var before = (fixture.Transport.Requests.Count, fixture.Transport.StreamReads);
                Assert.True(draft.CommitSelection());
                Assert.Equal("站点乙", vm.SearchSites.Summary);
                Assert.True(ReferenceEquals(row, vm.Versions.Single()));
                Assert.True(vm.NoticeOpen && !vm.ShowEmptyNotice);
                Assert.Equal("Search sites changed", vm.NoticeTitle);
                Assert.Equal("These results are from your last search. Press Enter or click Search to use the new sites.", vm.NoticeMessage);
                Assert.Equal(before, (fixture.Transport.Requests.Count, fixture.Transport.StreamReads));
            }
            finally { UiText.Language = language; }
        });

        Test("搜索站点：使用默认站点省略sites且不强制读取目录", () =>
        {
            using var fixture = new SiteFixture();
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.Equal(1, fixture.Transport.Requests.Count);
            Assert.False(fixture.Transport.Requests[0].Contains("sites="));
        });

        Test("搜索站点：未配置服务Attach仍保留默认且不读取网络", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Settings.MoviePilot.Url = "";
            var picker = fixture.Picker();
            Assert.True(picker.UseDefault);
            Assert.Equal(0, fixture.Transport.Requests.Count);
            Assert.Equal(0, fixture.Saves);
        });

        Test("搜索站点：更改站点不清空关键词结果，下一次搜索才应用", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[" + Result("旧结果", "站点甲") + "," + Result("旧结果二", "站点乙") + "]";
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.Equal(2, vm.Versions.Count);

            vm.SearchSites.UseDefault = false;
            Assert.Equal(2, vm.Versions.Count);
            Assert.True(vm.NoticeOpen && vm.NoticeTitle == "搜索站点已更改" && vm.NoticeMessage?.Contains("重搜") == true,
                "取消勾选默认站点没有说明要重新搜索才生效");
            ResourceFixture.Complete(vm.SearchSites.EnsureLoadedAsync());
            vm.SearchSites.Sites[0].Selected = true;
            Assert.Equal(2, vm.Versions.Count);
            Assert.False(vm.ShowEmptyNotice);

            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.Equal(2, vm.Versions.Count);
            Assert.True(fixture.Transport.Requests.Last().Contains("sites=1", StringComparison.Ordinal));
            Assert.False(vm.Busy);
        });

        Test("搜索站点：离页取消在飞搜索后，重新进入仍可下载留下的卡片", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[" + Result("留下的资源", "站点甲") + "]";
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            var row = vm.Versions.Single();
            var chosen = 0;
            vm.UseDownloadPicker((_, _) => { chosen++; return Task.FromResult<MoviePilotDownloadSubmission?>(null); });

            vm.Cancel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(row.DownloadCommand.ExecuteAsync(null));
            Assert.Equal(1, chosen);
        });

        Test("搜索站点：默认与手动切换保留已勾选编号", () =>
        {
            using var fixture = new SiteFixture();
            var picker = fixture.Picker();
            ResourceFixture.Complete(picker.EnsureLoadedAsync());
            picker.UseDefault = false;
            picker.Sites[1].Selected = true;
            picker.UseDefault = true;
            var restored = fixture.Picker();
            Assert.True(restored.UseDefault);
            ResourceFixture.Complete(restored.EnsureLoadedAsync());
            Assert.True(restored.Sites[1].Selected);
            restored.UseDefault = false;
            Assert.Equal("2", restored.Selection!.QueryValue());
        });

        Test("搜索站点：清空持久化为显式空选择而非默认站点", () =>
        {
            using var fixture = new SiteFixture();
            var picker = fixture.Picker();
            ResourceFixture.Complete(picker.EnsureLoadedAsync());
            picker.SelectAllCommand.Execute(null);
            picker.ClearSelectionCommand.Execute(null);
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            fixture.Transport.Requests.Clear();
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.False(vm.SearchSites.UseDefault);
            Assert.False(vm.SearchSites.HasSelection);
            Assert.Equal(1, fixture.Transport.Requests.Count);
            Assert.True(vm.EmptyNotice.Contains("请先选择"));
            Assert.False(vm.Busy);
        });

        Test("精确搜索：返回后换片，不把上部片的站点提示和卡片带进新搜索", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[" + Result("Target.S01E01", "站点甲") + "]";
            using var vm = new MoviePilotResourceViewModel();
            vm.Attach(fixture.Service, ResourceFixture.Media, new FixtureLauncher());
            vm.PrepareSearch();
            ResourceFixture.Complete(vm.SearchAsync());
            vm.SearchSites.UseDefault = false;
            Assert.Equal(1, vm.Resources.Count);
            Assert.True(vm.NoticeOpen && vm.NoticeTitle == "搜索站点已更改");
            var before = (fixture.Transport.Requests.Count, fixture.Transport.StreamReads, fixture.Saves);

            vm.Cancel();
            vm.Attach(fixture.Service, ResourceFixture.Media with { Title = "另一部电影", MediaId = "43", Type = "电影", Season = null }, new FixtureLauncher());
            vm.PrepareSearch();
            Assert.True(vm.Heading.Contains("另一部电影"));
            Assert.Equal(0, vm.Resources.Count);
            Assert.False(vm.NoticeOpen, "新片未搜索就显示了上部片的提示");
            Assert.Equal(Visibility.Collapsed, vm.NoticeVisibility);
            Assert.True(vm.ShowEmptyNotice && vm.EmptyNotice == "选择搜索站点后，点击“搜索资源”开始");
            Assert.Equal(before, (fixture.Transport.Requests.Count, fixture.Transport.StreamReads, fixture.Saves));
        });

        Test("精确搜索：英文空态、改站点和保留旧结果的操作提示对应实际搜索按钮", () =>
        {
            var language = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                using var fixture = new SiteFixture();
                using var vm = new MoviePilotResourceViewModel();
                vm.Attach(fixture.Service, ResourceFixture.Media, new FixtureLauncher());
                vm.PrepareSearch();
                Assert.Equal("Choose sites, then select “Search releases” to start.", vm.EmptyNotice);
                Assert.Equal(0, fixture.Transport.Requests.Count);
                ResourceFixture.Complete(vm.SearchAsync());
                Assert.True(vm.ShowEmptyNotice);
                Assert.Equal("No releases found. Try another title or try again later.", vm.EmptyNotice);

                ResourceFixture.Complete(vm.SearchSites.EnsureLoadedAsync());
                vm.SearchSites.ClearSelectionCommand.Execute(null);
                Assert.Equal("Select search sites first, or use the MoviePilot default sites", vm.EmptyNotice);
                var before = (fixture.Transport.Requests.Count, fixture.Transport.StreamReads);
                ResourceFixture.Complete(vm.SearchAsync());
                Assert.Equal("Select search sites first, or use the MoviePilot default sites", vm.EmptyNotice);
                vm.SearchSites.Sites[0].Selected = true;
                Assert.Equal("Sites changed. Select “Search releases” to apply.", vm.EmptyNotice);
                Assert.Equal(before, (fixture.Transport.Requests.Count, fixture.Transport.StreamReads));

                fixture.Transport.SearchResults = "[" + Result("Target.S01E01", "站点甲") + "]";
                ResourceFixture.Complete(vm.SearchAsync());
                Assert.True(fixture.Transport.Requests.Last().Contains("sites=1"));
                var row = vm.Resources.Single();
                before = (fixture.Transport.Requests.Count, fixture.Transport.StreamReads);
                vm.SearchSites.UseDefault = true;
                Assert.True(ReferenceEquals(row, vm.Resources.Single()));
                Assert.True(vm.NoticeOpen && !vm.ShowEmptyNotice);
                Assert.Equal("Search sites changed", vm.NoticeTitle);
                Assert.Equal("These results are from your last search. Select “Search releases” to use the new sites.", vm.NoticeMessage);
                Assert.Equal(before, (fixture.Transport.Requests.Count, fixture.Transport.StreamReads));
            }
            finally { UiText.Language = language; }
        });

        foreach (var (locale, retry) in new[]
        {
            (UiLanguages.Chinese, "读取搜索站点失败，点击“搜索资源”重试"),
            (UiLanguages.English, "Couldn’t load search sites. Select “Search releases” to retry.")
        })
        {
            Test("精确搜索：已存站点目录读取失败，原地重试只搜索原选站点 " + locale, () =>
            {
                var language = UiText.Language;
                try
                {
                    UiText.Language = locale;
                    using var fixture = new SiteFixture();
                    fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, "电视剧", false, [2]);
                    fixture.Transport.FailCatalogue = true;
                    using var vm = new MoviePilotResourceViewModel();
                    vm.Attach(fixture.Service, ResourceFixture.Media, new FixtureLauncher());
                    vm.PrepareSearch();
                    var summary = vm.SearchSites.Summary;
                    ResourceFixture.Complete(vm.SearchAsync());
                    Assert.True(vm.IsReady && vm.ShowEmptyNotice && !vm.Busy && !vm.NoticeOpen);
                    Assert.Equal(retry, vm.EmptyNotice);
                    Assert.Equal(summary, vm.SearchSites.Summary);
                    Assert.True(fixture.Transport.Requests.Single().Contains("/site/media/tv"));
                    Assert.Equal(0, fixture.Transport.StreamReads);

                    fixture.Transport.FailCatalogue = false;
                    fixture.Transport.SearchResults = "[" + Result("Target.S01E01", "站点乙") + "]";
                    ResourceFixture.Complete(vm.SearchAsync());
                    Assert.Equal("站点乙", vm.SearchSites.Summary);
                    Assert.Equal(1, vm.Resources.Count);
                    Assert.False(vm.Busy || vm.ShowEmptyNotice || vm.NoticeOpen || vm.SearchSites.NoticeOpen);
                    Assert.Equal(3, fixture.Transport.Requests.Count);
                    Assert.True(fixture.Transport.Requests[1].Contains("/site/media/tv"));
                    Assert.True(fixture.Transport.Requests[2].Contains("sites=2"));
                    Assert.Equal(1, fixture.Saves);
                }
                finally { UiText.Language = language; }
            });
        }

        Test("精确搜索：搜索失败后改站点，收起上次错误且不自动重试", () =>
        {
            var language = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                using var fixture = new SiteFixture();
                fixture.Transport.FailSearch = true;
                using var vm = new MoviePilotResourceViewModel();
                vm.Attach(fixture.Service, ResourceFixture.Media, new FixtureLauncher());
                vm.PrepareSearch();
                ResourceFixture.Complete(vm.SearchAsync());
                Assert.True(vm.NoticeOpen && !vm.ShowEmptyNotice);
                Assert.Equal("Release search failed", vm.NoticeTitle);
                using var draft = vm.SearchSites.CreateDraft();
                ResourceFixture.Complete(draft.ReloadAsync());
                draft.Sites[0].Selected = true;
                var before = (fixture.Transport.Requests.Count, fixture.Transport.StreamReads);
                Assert.True(draft.CommitSelection());
                Assert.Equal("站点甲", vm.SearchSites.Summary);
                Assert.True(vm.ShowEmptyNotice && !vm.NoticeOpen);
                Assert.Equal("Sites changed. Select “Search releases” to apply.", vm.EmptyNotice);
                Assert.Equal(before, (fixture.Transport.Requests.Count, fixture.Transport.StreamReads));
            }
            finally { UiText.Language = language; }
        });

        Test("搜索站点：分类搜索沿用设置里的默认站点", () =>
        {
            using var fixture = new SiteFixture();
            // 设置页写的是「不限类型」那一份（mediaType=null）；精确资源那一支按媒体类型读，
            // 自己没存过时要照它起步，而不是退回 MoviePilot 的默认站点。
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            var vm = new MoviePilotResourceViewModel();
            vm.Attach(fixture.Service, ResourceFixture.Media, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync());
            Assert.True(fixture.Transport.Requests[0].Contains("/site/media/tv"));
            Assert.True(fixture.Transport.Requests[1].Contains("sites=2"));
            Assert.False(vm.Busy);

            // 同一类里单独改过之后以自己那份为准，设置页那份不再覆盖它。
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, "电视剧", false, [1]);
            fixture.Transport.Requests.Clear();
            var second = new MoviePilotResourceViewModel();
            second.Attach(fixture.Service, ResourceFixture.Media, new FixtureLauncher());
            ResourceFixture.Complete(second.SearchAsync());
            Assert.True(fixture.Transport.Requests[1].Contains("sites=1"));
        });

        Test("搜索站点：别处改了选择，已经挂着的选择器当场跟上", () =>
        {
            using var fixture = new SiteFixture();
            var settings = fixture.Picker();
            ResourceFixture.Complete(settings.EnsureLoadedAsync());
            var search = fixture.Picker();
            ResourceFixture.Complete(search.EnsureLoadedAsync());

            // 设置页那一颗改了 → 写同一份设置 → 搜索框那一颗不必重开就显示新选择。
            settings.UseDefault = false;
            settings.Sites.Single(site => site.Id == 2).Selected = true;
            Assert.False(search.UseDefault);
            Assert.True(search.Sites.Single(site => site.Id == 2).Selected);
            Assert.Equal("站点乙", search.Summary);
            Assert.Equal(2, fixture.Saves, "只该由设置页那一颗写盘");

            // 往回拨也一样：搜索框里改回默认站点，设置页那一颗跟着回到「默认站点」。
            search.UseDefault = true;
            Assert.True(settings.UseDefault);
            Assert.Equal("默认站点", settings.Summary);
            Assert.Equal(3, fixture.Saves);
        });

        foreach (var away in new[] { false, true })
        {
            Test("搜索站点：别处确认新增站点，复用旧目录的搜索页只刷新一次 " + (away ? "离页返回" : "在线广播"), () =>
            {
                using var fixture = new SiteFixture();
                var transport = fixture.Transport;
                transport.Catalogue = """[{"id":1,"name":"站点甲","is_active":true}]""";
                using var vm = new MoviePilotVersionsViewModel();
                vm.Attach(fixture.Service, new FixtureLauncher());
                ResourceFixture.Complete(vm.SearchSites.EnsureLoadedAsync());
                if (away) vm.SearchSites.Cancel();

                transport.Catalogue = SiteTransport.FullCatalogue;
                using var subscription = fixture.Picker();
                using var draft = subscription.CreateDraft();
                ResourceFixture.Complete(draft.ReloadAsync());
                draft.Sites.Single(site => site.Id == 2).Selected = true;
                Assert.True(draft.CommitSelection());
                vm.SearchSites.ReloadPreference();
                Assert.Equal(2, transport.Requests.Count, "同步选择不能抢先发出请求");

                transport.Requests.Clear();
                ResourceFixture.Complete(vm.SearchAsync("Target S01 E02"));
                Assert.Equal("站点乙", vm.SearchSites.Summary);
                vm.SearchSites.ReloadPreference();
                ResourceFixture.Complete(vm.SearchAsync("Next"));
                Assert.Equal(3, transport.Requests.Count);
                Assert.True(transport.Requests[0].EndsWith("/site/", StringComparison.Ordinal));
                Assert.True(transport.Requests.Skip(1).All(path => path.Contains("sites=2")));
                Assert.Equal(1, fixture.Saves);
            });
        }

        Test("搜索站点：旧目录只覆盖部分新选择，迟到响应不覆盖新站点也不打断搜索", () =>
        {
            using var fixture = new SiteFixture();
            var transport = fixture.Transport;
            transport.Catalogue = """[{"id":1,"name":"站点甲","is_active":true}]""";
            using var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchSites.EnsureLoadedAsync());
            var stale = new TaskCompletionSource<HttpResponseMessage>();
            transport.PendingCatalogue = stale;
            var old = vm.SearchSites.ReloadAsync();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [1, 2]);
            Assert.True(vm.SearchSites.HasPendingSelection && !vm.SearchSites.HasSelection);
            var latest = new TaskCompletionSource<HttpResponseMessage>();
            transport.PendingCatalogue = latest;
            var first = vm.SearchAsync("Old");
            var second = vm.SearchAsync("New");
            Assert.Equal(3, transport.Requests.Count, "两个搜索应合用一次新目录请求");
            latest.SetResult(SiteTransport.CatalogueResponse());
            CompletePending(Task.WhenAll(first, second));
            stale.SetResult(new(HttpStatusCode.OK) { Content = new StringContent(transport.Catalogue, Encoding.UTF8, "application/json") });
            CompletePending(old);
            Assert.Equal("1,2", vm.SearchSites.Selection!.QueryValue());
            Assert.Equal(4, transport.Requests.Count);
            Assert.True(transport.Requests.Last().Contains("keyword=New") && transport.Requests.Last().Contains("sites=1%2C2"));
        });

        Test("搜索站点：目录暂缺所选站点不扩大搜索并在恢复后重选", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            fixture.Transport.Catalogue = "[{\"id\":1,\"name\":\"站点甲\",\"is_active\":true}]";
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            vm.SearchSites.ReloadPreference();
            ResourceFixture.Complete(vm.SearchAsync("Next"));
            Assert.False(vm.SearchSites.HasSelection);
            Assert.Equal(1, fixture.Transport.Requests.Count);
            fixture.Transport.Catalogue = SiteTransport.FullCatalogue;
            ResourceFixture.Complete(vm.SearchSites.ReloadAsync());
            Assert.Equal("2", vm.SearchSites.Selection!.QueryValue());
            Assert.Equal(1, fixture.Saves, "目录消失或恢复不覆盖用户偏好");
        });

        Test("搜索站点：目录读取失败不降级全站搜索", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            fixture.Transport.FailCatalogue = true;
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.True(vm.SearchSites.NoticeOpen);
            Assert.Equal(1, fixture.Transport.Requests.Count);
            Assert.False(vm.Busy);
        });

        Test("搜索站点：精确资源在首次搜索前恢复对应媒体目录", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, "电视剧", false, [2]);
            var vm = new MoviePilotResourceViewModel();
            vm.Attach(fixture.Service, ResourceFixture.Media, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync());
            Assert.True(fixture.Transport.Requests[0].Contains("/site/media/tv"));
            Assert.True(fixture.Transport.Requests[1].Contains("sites=2"));
            Assert.False(vm.Busy);
            Assert.True(vm.IsReady);
        });

        Test("搜索站点：换账号与服务隔离，密码轮换与重连保留", () =>
        {
            using var fixture = new SiteFixture();
            var originalStamp = fixture.Service.ConnectionStamp;
            fixture.Service.SaveSearchSitePreference(originalStamp, null, false, [2, 2, -1, 0]);
            fixture.Settings.MoviePilot.ProtectedPassword = "rotated-placeholder";
            fixture.Settings.MoviePilot.Enabled = false;
            fixture.Settings.MoviePilot.Enabled = true;
            Assert.False(fixture.Service.SearchSitePreference().UseDefault);
            Assert.Equal("2", string.Join(',', fixture.Service.SearchSitePreference().SiteIds));
            Assert.Throws<MoviePilotOperationBlockedException>(() => fixture.Service.SaveSearchSitePreference(originalStamp, null, true, []));
            fixture.Settings.MoviePilot.Username = "another-user";
            Assert.True(fixture.Service.SearchSitePreference().UseDefault);
            fixture.Settings.MoviePilot.Username = "anonymous-fixture";
            fixture.Settings.MoviePilot.Url = "http://192.0.2.20:3001";
            Assert.True(fixture.Service.SearchSitePreference().UseDefault);
            fixture.Settings.MoviePilot.Url = "HTTP://192.0.2.10:3001/api/v1/";
            Assert.False(fixture.Service.SearchSitePreference().UseDefault);
            var json = JsonSerializer.Serialize(fixture.Settings.MoviePilot.SearchSitePreferences);
            Assert.False(json.Contains("placeholder"));
            Assert.False(json.Contains(originalStamp));
            Assert.False(json.Contains("anonymous-fixture"));
        });

        Test("搜索站点：保存失败保留当前选择并显示失败原因", () =>
        {
            using var fixture = new SiteFixture();
            var picker = fixture.Picker();
            ResourceFixture.Complete(picker.EnsureLoadedAsync());
            fixture.FailSave = true;
            picker.UseDefault = false;
            picker.Sites[1].Selected = true;
            Assert.True(picker.NoticeOpen);
            Assert.True(picker.NoticeTitle!.Contains("未能保存"));
            Assert.Equal("2", picker.Selection!.QueryValue());
        });

        Test("资源搜索缓存：本次运行内同词复原、不同词不冒充、新搜索整份换掉", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[" + Result("缓存命中", "站点甲") + "]";
            var cache = new MoviePilotResourceSearchCache();
            var first = new MoviePilotVersionsViewModel();
            first.Attach(fixture.Service, new FixtureLauncher());
            first.UseCache(cache);
            ResourceFixture.Complete(first.SearchAsync("Target"));
            var requests = fixture.Transport.Requests.Count;
            Assert.Equal(1, first.Versions.Count);

            var restored = new MoviePilotVersionsViewModel();
            restored.Attach(fixture.Service, new FixtureLauncher());
            restored.UseCache(cache);
            Assert.True(restored.RestoreCached(" Target "));
            Assert.Equal("缓存命中", restored.Versions.Single().Title);
            Assert.Equal(requests, fixture.Transport.Requests.Count, "复原缓存不发请求");
            Assert.False(restored.ShowEmptyNotice);

            var other = new MoviePilotVersionsViewModel();
            other.Attach(fixture.Service, new FixtureLauncher());
            other.UseCache(cache);
            Assert.False(other.RestoreCached("Other"), "搜别的片不许拿上一部的结果顶上");
            Assert.Equal(0, other.Versions.Count);

            fixture.Transport.SearchResults = "[" + Result("新词结果", "站点乙") + "]";
            ResourceFixture.Complete(other.SearchAsync("Other"));
            Assert.False(restored.RestoreCached("Target"), "新搜索已把缓存整份换掉");
            Assert.True(other.RestoreCached("Other"));
        });

        Test("MoviePilot 字幕来源：片名找片后点一部读字幕，带身份可直接读", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Transport.SearchResults = "[{\"title\":\"Target\",\"type\":\"电视剧\",\"media_source\":\"themoviedb\",\"media_id\":\"42\"}]";
            var vm = new MoviePilotSubtitleSearchViewModel();
            vm.Attach(fixture.Service);
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.Equal(1, vm.MediaResults.Count);
            Assert.Equal(Visibility.Visible, vm.MediaListVisibility);
            Assert.Equal("MoviePilot 字幕", vm.Heading);

            fixture.Transport.SearchResults = "[{\"title\":\"示例字幕\",\"site\":8,\"language\":\"简中\",\"enclosure\":\"https://fixture.invalid/signed\"}]";
            var media = vm.MediaResults.Single().Media;
            ResourceFixture.Complete(vm.LoadSubtitlesAsync(media, null));
            Assert.Equal(1, vm.Subtitles.Count);
            Assert.Equal(Visibility.Visible, vm.SubtitlesVisibility);
            Assert.Equal("Target · 字幕", vm.Heading);
            Assert.Equal("1 个字幕", vm.CountText);
            Assert.Contains("/api/v1/search/subtitle/media/42", fixture.Transport.Requests.Last());
        });

        Test("MoviePilot 字幕来源：找片失败、重试、选片、返回和离页按原顺序通知列表与计数", () =>
        {
            using var fixture = new SiteFixture();
            using var vm = new MoviePilotSubtitleSearchViewModel();
            vm.Attach(fixture.Service);
            const string selection = "Heading,MediaListVisibility,SubtitlesVisibility,BackVisibility,CountText";
            const string results = "MediaListVisibility,BackVisibility,CountText";
            var changes = new List<string>();
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is "Heading" or "MediaListVisibility" or "SubtitlesVisibility" or "BackVisibility" or "CountText")
                    changes.Add(args.PropertyName);
            };

            fixture.Transport.FailSearch = true;
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Check(selection + "," + results);
            Assert.True(vm.NoticeOpen);
            Assert.Equal(Visibility.Collapsed, vm.MediaListVisibility);
            Assert.False(fixture.Service.Available);
            ResourceFixture.Complete(vm.ReloadAsync());
            Check("");
            Assert.Equal(1, fixture.Transport.Requests.Count);

            fixture.Transport.FailSearch = false;
            ResourceFixture.Complete(fixture.Service.RefreshAvailabilityAsync());
            Assert.True(fixture.Service.Available);
            fixture.Transport.SearchResults = "[{\"title\":\"Target\",\"type\":\"电视剧\",\"media_source\":\"themoviedb\",\"media_id\":\"42\"}]";
            ResourceFixture.Complete(vm.ReloadAsync());
            Check(selection + "," + results);
            Assert.Equal("1 部影片", vm.CountText);
            Assert.Equal(fixture.Transport.Requests.First(), fixture.Transport.Requests.Last());
            fixture.Transport.SearchResults = "[]";
            vm.MediaResults.Single().OpenCommand.Execute(null);
            Check(selection + ",CountText");
            Assert.Equal(Visibility.Visible, vm.BackVisibility);
            Assert.Equal("Target · 字幕", vm.Heading);
            Assert.True(vm.ShowEmptyNotice);
            Assert.Contains("/api/v1/search/subtitle/media/42", fixture.Transport.Requests.Last());
            vm.BackToMediaListCommand.Execute(null);
            Check(selection);
            Assert.Equal(Visibility.Visible, vm.MediaListVisibility);
            Assert.Equal("1 部影片", vm.CountText);
            vm.Clear();
            Check(selection);
            Assert.Equal("", vm.CountText);
            ResourceFixture.Complete(vm.ReloadAsync());
            Check(selection);
            vm.Release();
            Check(selection);
            Assert.True(vm.IsReady && vm.ShowEmptyNotice);
            Assert.Equal(4, fixture.Transport.Requests.Count);

            void Check(string expected)
            {
                Assert.Equal(expected, string.Join(",", changes));
                changes.Clear();
            }
        });

        Test("MoviePilot 字幕来源：空词回到提示、不读网络", () =>
        {
            using var fixture = new SiteFixture();
            var vm = new MoviePilotSubtitleSearchViewModel();
            vm.Attach(fixture.Service);
            ResourceFixture.Complete(vm.SearchAsync(""));
            Assert.Equal(0, fixture.Transport.Requests.Count);
            Assert.True(vm.ShowEmptyNotice);
        });

        Test("搜索站点：真实设置文件重读后新服务恢复选择", () =>
        {
            using (var temp = new FixtureDirectory())
            {
                var directory = temp.FullName;
                using (var fixture = new SiteFixture(directory: directory))
                    fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
                using var restored = new SiteFixture(directory: directory);
                var vm = new MoviePilotVersionsViewModel();
                vm.Attach(restored.Service, new FixtureLauncher());
                ResourceFixture.Complete(vm.SearchAsync("Target"));
                Assert.True(restored.Transport.Requests.Last().Contains("sites=2"));
                Assert.Equal(0, restored.Saves);
            }
        });

        Test("搜索站点：挂起目录共享给新搜索，旧关键词不再发出请求", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            fixture.Transport.PendingCatalogue = new();
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            var first = vm.SearchAsync("Old");
            var second = vm.SearchAsync("New");
            Assert.Equal(1, fixture.Transport.Requests.Count);
            fixture.Transport.PendingCatalogue.SetResult(SiteTransport.CatalogueResponse());
            CompletePending(Task.WhenAll(first, second));
            Assert.Equal(2, fixture.Transport.Requests.Count);
            Assert.True(fixture.Transport.Requests[1].Contains("keyword=New"));
            Assert.False(fixture.Transport.Requests.Any(path => path.Contains("keyword=Old")));
        });

        Test("搜索站点：弹窗确认新目录后，宿主迟到的旧目录不能覆盖选择或打断重搜", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [1]);
            var oldCatalogue = new TaskCompletionSource<HttpResponseMessage>();
            fixture.Transport.PendingCatalogue = oldCatalogue;
            using var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            var old = vm.SearchAsync("Old");
            Assert.True(vm.Busy && vm.SearchSites.Busy);
            fixture.Transport.PendingCatalogue = null;
            using var draft = vm.SearchSites.CreateDraft();
            ResourceFixture.Complete(draft.ReloadAsync());
            draft.Sites[0].Selected = false;
            draft.Sites[1].Selected = true;
            Assert.True(draft.CommitSelection() && draft.IsDraftOwnerCurrent);
            Assert.Equal("站点乙", vm.SearchSites.Summary);
            var newSearch = new TaskCompletionSource<HttpResponseMessage>();
            fixture.Transport.StreamReply = (_, _) => newSearch.Task;
            fixture.Transport.SearchResults = "[" + Result("新搜索", "站点乙") + "]";
            var current = vm.SearchAsync("New");
            Assert.True(vm.Busy && fixture.Transport.StreamReads == 1);
            oldCatalogue.SetResult(new(HttpStatusCode.OK)
            {
                Content = new StringContent("""[{"id":1,"name":"旧目录甲","is_active":true}]""", Encoding.UTF8, "application/json")
            });
            CompletePending(old);
            var afterLateResponse = (vm.SearchSites.Summary, vm.Busy, vm.SearchSites.CanSearch);
            newSearch.SetResult(new(HttpStatusCode.NotFound));
            CompletePending(current);
            Assert.Equal(("站点乙", true, true), afterLateResponse);
            Assert.Equal("新搜索", vm.Versions.Single().Title);
            Assert.Equal(3, fixture.Transport.Requests.Count);
            Assert.True(fixture.Transport.Requests.Last().Contains("keyword=New") && fixture.Transport.Requests.Last().Contains("sites=2"));
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, true, []);
            Assert.True(vm.SearchSites.UseDefault, "接收新目录后宿主仍应接收其他窗口的选择");
        });

        Test("搜索站点：已存站点重新可用时确认同一选择，更新空态且同值刷新不误报", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            fixture.Transport.Catalogue = "[]";
            using var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.True(vm.ShowEmptyNotice && vm.EmptyNotice == unavailable);
            var changes = 0;
            vm.SearchSites.SelectionChanged += () => changes++;
            fixture.Transport.Catalogue = SiteTransport.FullCatalogue;
            using var draft = vm.SearchSites.CreateDraft();
            ResourceFixture.Complete(draft.ReloadAsync());
            Assert.True(draft.Sites[1].Selected && draft.CommitSelection());
            Assert.Equal("站点乙", vm.SearchSites.Summary);
            Assert.Equal("搜索站点已更改，按回车或点击搜索图标重新搜索", vm.EmptyNotice);
            Assert.Equal(1, changes);
            using var same = vm.SearchSites.CreateDraft();
            ResourceFixture.Complete(same.ReloadAsync());
            Assert.True(same.CommitSelection());
            Assert.Equal(1, changes);
            Assert.Equal(0, fixture.Transport.StreamReads);
            Assert.Equal(3, fixture.Transport.Requests.Count);
        });

        Test("搜索站点：宿主读取超时后弹窗读到已存站点，直接完成可收起重试提示", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            fixture.Transport.FailCatalogue = true;
            fixture.Transport.CatalogueFailure = HttpStatusCode.RequestTimeout;
            using var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("Target"));
            Assert.True(vm.SearchSites.NoticeOpen && vm.EmptyNotice.Contains("重试"));
            fixture.Transport.FailCatalogue = false;
            using var draft = vm.SearchSites.CreateDraft();
            ResourceFixture.Complete(draft.ReloadAsync());
            Assert.True(draft.CommitSelection());
            Assert.True(vm.SearchSites.CanSearch && !vm.SearchSites.NoticeOpen);
            Assert.Equal("站点乙", vm.SearchSites.Summary);
            Assert.Equal("搜索站点已更改，按回车或点击搜索图标重新搜索", vm.EmptyNotice);
            Assert.Equal(0, fixture.Transport.StreamReads);
        });

        Test("搜索站点：离页取消挂起目录后不搜索，再进入可重新读取", () =>
        {
            using var fixture = new SiteFixture();
            fixture.Service.SaveSearchSitePreference(fixture.Service.ConnectionStamp, null, false, [2]);
            fixture.Transport.PendingCatalogue = new();
            var oldResponse = fixture.Transport.PendingCatalogue;
            var vm = new MoviePilotVersionsViewModel();
            vm.Attach(fixture.Service, new FixtureLauncher());
            var oldSearch = vm.SearchAsync("Old");
            vm.Cancel();
            fixture.Transport.PendingCatalogue = null;
            vm.Attach(fixture.Service, new FixtureLauncher());
            ResourceFixture.Complete(vm.SearchAsync("New"));
            oldResponse.SetResult(SiteTransport.CatalogueResponse());
            CompletePending(oldSearch);
            Assert.Equal(3, fixture.Transport.Requests.Count);
            Assert.True(fixture.Transport.Requests.Last().Contains("keyword=New"));
            Assert.False(fixture.Transport.Requests.Any(path => path.Contains("keyword=Old")));
            Assert.Equal("2", vm.SearchSites.Selection!.QueryValue());
        });
    }

    private static void CompletePending(Task task)
    {
        using var completion = new ManualResetEventSlim();
        _ = task.ContinueWith(_ => completion.Set(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        Assert.True(completion.Wait(TimeSpan.FromSeconds(5)), "挂起的匿名任务没有完成");
        ResourceFixture.Complete(task);
    }

    /// <summary>匿名资源行：只带标题、站点与体积，足够铺一张卡。</summary>
    internal static string Result(string title, string site) =>
        JsonSerializer.Serialize(new { torrent_info = new { title, site_name = site, size = 1024L } });
}

internal sealed class SiteFixture : IDisposable
{
    internal AppSettings Settings { get; }
    internal SiteTransport Transport { get; } = new();
    internal MoviePilotService Service { get; }
    internal int Saves { get; private set; }
    internal bool FailSave { get; set; }
    private readonly MoviePilotClient _client;

    internal SiteFixture(string? directory = null)
    {
        var protector = new SiteProtector();
        var store = directory is null ? null : new SettingsStore(new AppPaths(directory), protector);
        Settings = store is not null && File.Exists(store.Paths.SettingsFile) ? store.LoadStrict() : new();
        Settings.MoviePilot.Enabled = true;
        Settings.MoviePilot.Url = "http://192.0.2.10:3001";
        Settings.MoviePilot.Username = "anonymous-fixture";
        Settings.MoviePilot.ProtectedPassword = "placeholder-password";
        _client = new MoviePilotClient(Transport);
        Service = new(_client, new MoviePilotCredentials(protector), Settings, () =>
        {
            Saves++;
            if (FailSave) throw new IOException("fixture save failure");
            store?.Save(Settings);
        });
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var identity = typeof(MoviePilotService).GetMethod("CaptureIdentity", flags)!.Invoke(Service, null)!;
        var sessionType = typeof(MoviePilotService).GetNestedType("CachedSession", BindingFlags.NonPublic)!;
        var session = Activator.CreateInstance(sessionType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [identity, new MoviePilotSession(new Uri("http://192.0.2.10:3001/"), "anonymous-token", "anonymous-fixture", true)], null);
        typeof(MoviePilotService).GetField("_session", flags)!.SetValue(Service, session);
        typeof(MoviePilotService).GetField("_availableIdentity", flags)!.SetValue(Service, identity);
    }

    internal MoviePilotSitePickerViewModel Picker()
    {
        var vm = new MoviePilotSitePickerViewModel();
        vm.Attach(Service);
        return vm;
    }

    public void Dispose() { Service.Dispose(); _client.Dispose(); }

    private sealed class SiteProtector : ISecretProtector
    {
        public string Protect(string text) => throw new AssertionException("站点夹具不保护凭据");
        public string Unprotect(string text) => throw new AssertionException("站点夹具不解密或登录");
    }
}

internal sealed class SiteTransport : HttpMessageHandler
{
    internal const string FullCatalogue = "[{\"id\":1,\"name\":\"站点甲\",\"is_active\":true},{\"id\":2,\"name\":\"站点乙\",\"is_active\":true}]";
    internal List<string> Requests { get; } = [];
    internal string Catalogue { get; set; } = FullCatalogue;
    internal string SearchResults { get; set; } = "[]";
    internal bool FailCatalogue { get; set; }
    internal HttpStatusCode CatalogueFailure { get; set; } = HttpStatusCode.ServiceUnavailable;
    internal bool FailSearch { get; set; }
    internal HttpStatusCode SearchFailure { get; set; } = HttpStatusCode.InternalServerError;
    internal TaskCompletionSource<HttpResponseMessage>? PendingCatalogue { get; set; }
    internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? StreamReply { get; set; }
    internal int StreamReads { get; private set; }

    internal static HttpResponseMessage CatalogueResponse() => new(HttpStatusCode.OK)
    { Content = new StringContent(FullCatalogue, Encoding.UTF8, "application/json") };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Method != HttpMethod.Get) throw new AssertionException("站点夹具拒绝登录或任何写请求");
        var uri = request.RequestUri!;
        if (uri.AbsolutePath.EndsWith("/stream", StringComparison.Ordinal))
        {
            StreamReads++;
            return StreamReply?.Invoke(request, cancellationToken) ?? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
        Requests.Add(uri.PathAndQuery);
        if (uri.AbsolutePath == "/api/v1/dashboard/system")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("{}", Encoding.UTF8, "application/json") });
        var sites = uri.AbsolutePath.StartsWith("/api/v1/site/", StringComparison.Ordinal);
        if (!sites && !uri.AbsolutePath.StartsWith("/api/v1/search/", StringComparison.Ordinal)
            && !uri.AbsolutePath.Equals("/api/v1/media/search", StringComparison.Ordinal))
            throw new AssertionException("站点夹具拒绝未登记读取");
        if (sites && PendingCatalogue is { } pending) return pending.Task;
        if (!sites && FailSearch)
            return Task.FromResult(new HttpResponseMessage(SearchFailure)
            { Content = new StringContent("{\"message\":\"服务器明确拒绝\"}", Encoding.UTF8, "application/json") });
        return Task.FromResult(new HttpResponseMessage(sites && FailCatalogue ? CatalogueFailure : HttpStatusCode.OK)
        { Content = new StringContent(sites ? Catalogue : SearchResults, Encoding.UTF8, "application/json") });
    }
}
