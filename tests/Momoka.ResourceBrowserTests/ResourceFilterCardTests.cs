using System.Text.Json;
using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Theming;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>执行真实筛选 VM/命令，并核对本树原生控件和主题槽；不冒充运行中的布局/UIA。</summary>
internal static class ResourceFilterCardTests
{
    public static void Register(string sourceRoot)
    {
        Test("资源计数徽标：完整、筛选、零匹配和恢复时更新计数，支持中英文", () =>
        {
            var previousLanguage = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.Chinese;
                var vm = Browser();
                Assert.Equal("4 个资源", vm.CountText);
                Assert.Equal("3 / 4 个资源", vm.WidestFilteredCountText);
                var updates = new List<string>();
                vm.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(vm.CountText)) updates.Add(vm.CountText);
                };

                vm.Text = "Chinese";
                vm.Text = "absent";
                vm.ResetCommand.Execute(null);
                Assert.Equal("1 / 4 个资源|0 / 4 个资源|4 个资源", string.Join('|', updates));

                UiText.Language = UiLanguages.English;
                Assert.Equal("4 resources", vm.CountText);
                Assert.Equal("3 / 4 resources", vm.WidestFilteredCountText);
                vm.Text = "Chinese";
                Assert.Equal("1 / 4 resources", vm.CountText);
                vm.SetResults([vm.Rows.Single()]);
                Assert.Equal("1 resource", vm.CountText);
                Assert.Equal("0 / 1 resources", vm.WidestFilteredCountText);
                vm.SetResults(Enumerable.Range(1, 20).Select(i => Row(Season($"第 {i} 集", $"S{i:00}", i))));
                Assert.Equal("19 / 20 resources", vm.WidestFilteredCountText);
                Assert.Equal("Season · 20", vm.SeasonFacet.WidestSummary);
                Assert.Equal("Season", vm.SeasonFacet.Summary);
                vm.SeasonFacet.SelectAllCommand.Execute(null);
                Assert.Equal(vm.SeasonFacet.WidestSummary, vm.SeasonFacet.Summary);
                vm.ResetCommand.Execute(null);
                Assert.Equal("Season", vm.SeasonFacet.Summary);
                UiText.Language = UiLanguages.Chinese;
                Assert.Equal("季 · 20", vm.SeasonFacet.WidestSummary);
                Assert.Equal("季", vm.SeasonFacet.Summary);
            }
            finally { UiText.Language = previousLanguage; }
        });
        Test("资源搜索：英文排序、筛选恢复和发布时间只翻译程序文案", () =>
        {
            var language = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                var vm = new MoviePilotResourceBrowserViewModel();
                var data = Season("默认排序", "S01", 1) with { SiteName = "站点", Labels = ["时间"], PublishedAt = null, PublishedText = "字幕" };
                var row = Row(data);
                vm.SetResults([row]);
                Assert.Equal("Default", vm.SortLabel);
                Assert.Equal("Sort releases: Default, Descending", vm.SortAutomationName);
                Assert.Equal("All filters", vm.AdvancedSummary);
                Assert.Equal("Site,Season,Source,Subtitles,Promotion,Video codec,Quality,Resolution,Release group",
                    string.Join(',', vm.Facets.Select(facet => facet.Label)));
                Assert.Equal("默认排序", row.Title);
                Assert.Equal("Published 字幕", row.PublishedLine);
                Assert.Equal("Publication time unavailable", Row(data with { PublishedText = " " }).PublishedLine);
                var when = new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);
                Assert.Equal($"Published {when.ToLocalTime():yyyy-MM-dd HH:mm}", Row(data with { PublishedAt = when }).PublishedLine);
                var site = vm.SiteFacet.Choices.Single();
                Assert.Equal("Site · 站点", site.FilterLabel);
                Assert.Equal("Remove filter: Site · 站点", site.RemoveName);
                site.Selected = true;
                Assert.Equal("Site · 1", vm.SiteFacet.Summary);
                Assert.Equal("站点", vm.CaptureFilter().Sites.Single());
                var fields = new[] { "Default", "Site", "Size", "Seeders", "Published" };
                for (var i = 0; i < fields.Length; i++)
                {
                    vm.SortIndex = i;
                    Assert.Equal(fields[i], vm.SortLabel);
                }
                vm.RestoreFilter(new MoviePilotResourceFilter
                {
                    Text = "默认排序",
                    Label = "时间",
                    Episode = 1,
                    PublishedWithinDays = 7,
                    SeededOnly = true,
                    ExcludeHitAndRun = true,
                    Sort = MoviePilotResourceSort.Seeders,
                    SortDescending = false
                });
                Assert.Equal("Sort releases: Seeders, Ascending", vm.SortAutomationName);
                Assert.Equal("Filters · E01 · Keyword · 时间 · Time · Seeded only · Exclude HR", vm.AdvancedSummary);
                Assert.Equal("默认排序", vm.CaptureFilter().Text);
                Assert.Equal("时间", vm.CaptureFilter().Label);
                vm.ResetCommand.Execute(null);
                Assert.Equal("All filters", vm.AdvancedSummary);
                UiText.Language = UiLanguages.Chinese;
                Assert.Equal("综合筛选", vm.AdvancedSummary);
                Assert.Equal("发布于 字幕", row.PublishedLine);
            }
            finally { UiText.Language = language; }
        });
        Test("资源筛选卡片：坏季集字段不阻断整批铺设，筛选与清除保留集合", () =>
        {
            var vm = new MoviePilotResourceBrowserViewModel();
            var rows = vm.Rows;
            vm.SetResults(new[] { Season("正常", "S02", 2), Season("超长", "S2147483648", 1),
                Season("Unicode", "S０１E０２", 1), Season("范围", "S01-S99999999999999999", 1) }.Select(Row));
            Assert.Equal(4, vm.Rows.Count);
            Choice(vm.SeasonFacet.Choices, "S02").Selected = true;
            Assert.Equal("正常", Titles(vm));
            vm.ResetCommand.Execute(null);
            Assert.Equal(4, vm.Rows.Count);
            Assert.True(ReferenceEquals(rows, vm.Rows));
        });
        Test("资源筛选卡片：同维度多选并集、跨维度交集、X只移除本项", () =>
        {
            var vm = Browser();
            var rows = vm.Rows;
            var active = vm.ActiveChoices;
            var siteA = Choice(vm.SiteFacet.Choices, "A");
            var siteB = Choice(vm.SiteFacet.Choices, "B");
            var hd = Choice(vm.ResolutionFacet.Choices, "1080p");
            siteA.Selected = siteB.Selected = true;
            Assert.Equal(3, vm.Rows.Count);
            hd.Selected = true;
            Assert.Equal("Chinese,Effects", Titles(vm));
            Assert.Equal(3, vm.ActiveChoices.Count);
            Assert.True(ReferenceEquals(rows, vm.Rows) && ReferenceEquals(active, vm.ActiveChoices));
            siteB.RemoveCommand.Execute(null);
            Assert.Equal("Chinese", Titles(vm));
            Assert.False(siteB.Selected);
            Assert.True(siteA.Selected && hd.Selected);
            Assert.Equal("站点 · A", siteA.FilterLabel);
            Assert.Equal("移除筛选：站点 · A", siteA.RemoveName);
            Assert.DoesNotContain("×", siteA.FilterLabel, "X属于独立原生按钮而非标签字符串");
        });
        Test("资源筛选卡片：原生选中提示通知、取消和重选", () =>
        {
            var calls = 0;
            var card = new MoviePilotResourceChoice("v", "选项", "质量", () => calls++);
            var notifications = new List<string>();
            card.PropertyChanged += (_, e) => notifications.Add(e.PropertyName ?? "");
            Assert.Equal(Visibility.Collapsed, card.CheckVisibility);
            card.Selected = true;
            Assert.Equal(Visibility.Visible, card.CheckVisibility);
            Assert.True(notifications.Contains(nameof(card.CheckVisibility)));
            card.RemoveCommand.Execute(null);
            Assert.Equal(Visibility.Collapsed, card.CheckVisibility);
            Assert.Equal(2, calls);
            card.Selected = true;
            Assert.Equal(3, calls);
        });
        Test("资源筛选卡片：无命中不清空多选、取消恢复、清除保留排序和下载反馈", () =>
        {
            var vm = Browser();
            var first = vm.Rows[0];
            first.State = MoviePilotDownloadState.Done;
            vm.SortIndex = (int)MoviePilotResourceSort.Size;
            vm.SortDescending = false;
            Choice(vm.SiteFacet.Choices, "A").Selected = true;
            Choice(vm.SiteFacet.Choices, "C").Selected = true;
            Choice(vm.ResolutionFacet.Choices, "2160p").Selected = true;
            Choice(vm.SiteFacet.Choices, "A").Selected = false;
            Assert.Equal(0, vm.Rows.Count);
            Assert.Equal(Visibility.Visible, vm.NoMatchesVisibility);
            Assert.Equal(2, vm.ActiveChoices.Count);
            Choice(vm.ResolutionFacet.Choices, "2160p").RemoveCommand.Execute(null);
            Assert.Equal("Voice", Titles(vm));
            vm.ResetCommand.Execute(null);
            Assert.Equal(4, vm.Rows.Count);
            Assert.Equal(0, vm.ActiveChoices.Count);
            Assert.Equal((int)MoviePilotResourceSort.Size, vm.SortIndex);
            Assert.False(vm.SortDescending);
            Assert.True(first.State == MoviePilotDownloadState.Done && vm.Rows.Contains(first));
        });
        foreach (var value in new[] { "E02", "E03" })
        {
            Test("综合筛选卡片：集单选与原标量双向、移除返回全部 " + value, () =>
            {
                var vm = Browser();
                var cards = vm.EpisodeCards;
                Choice(cards, value).Selected = true;
                Assert.Equal(value, vm.SelectedEpisode);
                Assert.Equal(1, cards.Count(card => card.Selected));
                var selected = Choice(cards, value);
                Assert.True(vm.ActiveChoices.Contains(selected));
                vm.SelectedEpisode = "E01";
                Assert.True(Choice(cards, "E01").Selected && !selected.Selected);
                Assert.True(ReferenceEquals(cards, vm.EpisodeCards));
                Choice(cards, "E01").RemoveCommand.Execute(null);
                Assert.Equal(MoviePilotResourceBrowserViewModel.AllEpisodes, vm.SelectedEpisode);
                Assert.True(Choice(cards, MoviePilotResourceBrowserViewModel.AllEpisodes).Selected);
                Assert.Equal(0, vm.ActiveChoices.Count);
                var all = Choice(cards, MoviePilotResourceBrowserViewModel.AllEpisodes);
                all.Selected = false;
                Assert.True(all.Selected, "不限项保持唯一选中态，不允许没有选中状态");
            });
        }
        Test("综合筛选卡片：季联动原地保留仍可选卡片、撤销旧选择", () =>
        {
            var vm = Browser();
            var e01 = Choice(vm.EpisodeCards, "E01");
            var e03 = Choice(vm.EpisodeCards, "E03");
            e03.Selected = true;
            Choice(vm.SeasonFacet.Choices, "S01").Selected = true;
            Assert.False(vm.Episodes.Contains("E03"));
            Assert.Equal(MoviePilotResourceBrowserViewModel.AllEpisodes, vm.SelectedEpisode);
            Assert.True(ReferenceEquals(e01, Choice(vm.EpisodeCards, "E01")));
            e03.Selected = false;
            e03.Selected = true;
            Assert.Equal(MoviePilotResourceBrowserViewModel.AllEpisodes, vm.SelectedEpisode, "已退役的旧卡不能再改本批条件");
        });
        Test("季筛选：网页端 season_episode 原值含集，整季优先、同类按季集降序", () =>
        {
            var vm = new MoviePilotResourceBrowserViewModel();
            var rows = new[]
            {
                Row(Season("Whole.S10", "S10", 10)),
                Row(Season("Whole.S02", "S02", 2)),
                Row(Season("Whole.S01", "S01", 1)),
                Row(Season("Episode.S10E01E03", "S10E01-E03", 10)),
                Row(Season("Episode.S02E12", "S02E12", 2)),
                Row(Season("Episode.S01E05", "S01E05", 1))
            };
            vm.SetResults(rows);
            Assert.Equal("S10,S02,S01,S10E01-E03,S02E12,S01E05",
                string.Join(',', vm.SeasonFacet.Choices.Select(choice => choice.Value)));
            Choice(vm.SeasonFacet.Choices, "S01E05").Selected = true;
            Assert.Equal("Episode.S01E05", Titles(vm));
            Choice(vm.SeasonFacet.Choices, "S01E05").Selected = false;
            Choice(vm.SeasonFacet.Choices, "S01").Selected = true;
            Assert.Equal("Whole.S01", Titles(vm), "整季选项按原值精确匹配，不吞掉同一季的单集");
            Assert.Equal(MoviePilotResourceBrowserViewModel.AllEpisodes, vm.SelectedEpisode);
            Assert.Equal("季 · S01", Choice(vm.SeasonFacet.Choices, "S01").FilterLabel);
        });
        Test("季筛选：缺 season_episode 的旧回包退回季号仍可选", () =>
        {
            var vm = Browser();
            Assert.Equal("S02,S01", string.Join(',', vm.SeasonFacet.Choices.Select(choice => choice.Value)));
            Choice(vm.SeasonFacet.Choices, "S02").Selected = true;
            Assert.Equal("Voice", Titles(vm));
        });
        Test("综合筛选卡片：meta缺集号的目标集可清除并选回，新结果撤销旧卡", () =>
        {
            var vm = new MoviePilotResourceBrowserViewModel();
            var resource = new MoviePilotResource { Title = "Target.S01E05.1080p", TorrentInfo = JsonSerializer.SerializeToElement(new { title = "anonymous" }) };
            vm.SetResults([Row(resource)], 5);
            Assert.True(Choice(vm.EpisodeCards, "E05").Selected);
            Assert.Equal(1, vm.Rows.Count);
            var seeded = Choice(vm.EpisodeCards, "E05");
            seeded.RemoveCommand.Execute(null);
            Assert.Equal(MoviePilotResourceBrowserViewModel.AllEpisodes, vm.SelectedEpisode);
            seeded.Selected = true;
            Assert.Equal("E05", vm.SelectedEpisode);
            vm.SetResults([Row(resource with { Title = "Target.S01E06.1080p" })], 6);
            Assert.True(Choice(vm.EpisodeCards, "E06").Selected);
            Assert.False(vm.EpisodeCards.Contains(seeded));
            seeded.Selected = false;
            seeded.Selected = true;
            Assert.Equal("E06", vm.SelectedEpisode);
        });
        Test("综合筛选卡片：上游中字与特效只取显式标签，不由片名或国语猜测", () =>
        {
            var vm = Browser();
            Choice(vm.LabelCards, "中字").Selected = true;
            Assert.Equal("Chinese,Dual", Titles(vm));
            Choice(vm.LabelCards, "特效").Selected = true;
            Assert.Equal("Effects,Dual", Titles(vm));
            Assert.False(Choice(vm.LabelCards, "中字").Selected, "标签单选保持独立，字幕分组是另一维多选");
            Assert.Equal(1, vm.LabelCards.Count(card => card.Selected));
            Choice(vm.LabelCards, "特效").RemoveCommand.Execute(null);
            Assert.Equal(MoviePilotResourceBrowserViewModel.AllLabels, vm.SelectedLabel);
            vm.SelectedLabel = "国语";
            Assert.Equal("Voice", Titles(vm));
            Assert.True(Choice(vm.LabelCards, "国语").Selected);
        });
        Test("综合筛选分区：网页端九组齐全，源/字幕/促销可多选，全选与清除只动本组", () =>
        {
            var vm = Browser();
            Assert.Equal("站点,季,源,字幕,促销状态,视频编码,质量,分辨率,制作组",
                string.Join(',', vm.DialogFacets.Select(facet => facet.Label)));
            var source = vm.DialogFacets.Single(facet => facet.Label == "源");
            Assert.Equal("Netflix,AMZN", string.Join(',', source.Choices.Select(choice => choice.Value)));
            Assert.Equal(Visibility.Collapsed, source.SelectionVisibility);
            Choice(source.Choices, "Netflix").Selected = true;
            Assert.Equal("Chinese,Dual", Titles(vm));
            Assert.Equal(Visibility.Visible, source.SelectionVisibility);
            var subtitle = vm.DialogFacets.Single(facet => facet.Label == "字幕");
            Assert.Equal("中字,特效", string.Join(',', subtitle.Choices.Select(choice => choice.Value)));
            subtitle.SelectAllCommand.Execute(null);
            Assert.Equal("Chinese,Dual", Titles(vm), "字幕全选后仍受已选源的约束");
            Assert.Equal("Netflix", string.Join(',', source.Selected), "全选字幕不应改动其它分组");
            subtitle.ClearCommand.Execute(null);
            Assert.Equal("Chinese,Dual", Titles(vm));
            var promotion = vm.DialogFacets.Single(facet => facet.Label == "促销状态");
            Assert.False(promotion.Choices.Any(choice => choice.Value == "50%"), "其它源才有的促销应随源筛选收起");
            Choice(source.Choices, "AMZN").Selected = true;
            Choice(promotion.Choices, "50%").Selected = true;
            Choice(source.Choices, "AMZN").Selected = false;
            Assert.Equal(0, vm.Rows.Count, "源和促销是不同维度的交集");
            Assert.Equal(Visibility.Visible, promotion.SelectionVisibility);
            source.ClearCommand.Execute(null);
            Assert.Equal("Effects", Titles(vm), "清除源只放开源，不影响已选促销");
            promotion.ClearCommand.Execute(null);
            Assert.Equal(4, vm.Rows.Count);
        });
        foreach (var (index, count) in new[] { (0, 4), (1, 2), (2, 3), (3, 3), (4, 3) })
        {
            Test("综合筛选卡片：时间选项保持原天数口径与移除 index=" + index, () =>
            {
                var vm = Browser();
                var key = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                Choice(vm.DateCards, key).Selected = true;
                Assert.Equal(index, vm.DateIndex);
                Assert.Equal(count, vm.Rows.Count);
                Assert.Equal(1, vm.DateCards.Count(card => card.Selected));
                Choice(vm.DateCards, key).RemoveCommand.Execute(null);
                Assert.Equal(0, vm.DateIndex);
                Assert.Equal(4, vm.Rows.Count);
                Assert.True(Choice(vm.DateCards, "0").Selected);
            });
        }
        Test("综合筛选卡片：文本/做种/HR组合与重置、新搜索默认排序", () =>
        {
            var vm = Browser();
            vm.Text = "1080p";
            vm.SeededOnly = true;
            vm.ExcludeHitAndRun = true;
            Assert.Equal("Chinese", Titles(vm));
            Assert.Equal(Visibility.Visible, vm.ResetVisibility);
            vm.ResetCommand.Execute(null);
            Assert.Equal(4, vm.Rows.Count);
            Assert.Equal(Visibility.Collapsed, vm.ResetVisibility);
            Assert.True(vm.EpisodeCards[0].Selected && vm.LabelCards[0].Selected && vm.DateCards[0].Selected);
            vm.SortIndex = 2;
            vm.SortDescending = false;
            vm.SetResults(Resources().Select(Row));
            Assert.Equal(0, vm.SortIndex);
            Assert.True(vm.SortDescending);
        });
        Test("资源筛选卡片：新空结果收起完整组但保留清除后的不限投影", () =>
        {
            var vm = Browser();
            vm.SetResults([]);
            Assert.Equal(Visibility.Collapsed, vm.FiltersVisibility);
            Assert.Equal(Visibility.Collapsed, vm.EpisodeVisibility);
            Assert.Equal(Visibility.Collapsed, vm.LabelVisibility);
            Assert.Equal(0, vm.ActiveChoices.Count);
            Assert.Equal(1, vm.EpisodeCards.Count);
            Assert.Equal(1, vm.LabelCards.Count);
            Assert.Equal(5, vm.DateCards.Count);
        });
        Test("资源筛选卡片：模板原生Toggle/系统焦点/勾号/换行而非纵向Checkbox", () =>
        {
            var picker = Load(sourceRoot, "MoviePilotResourceFacetPicker.xaml");
            var styles = Load(sourceRoot, "MoviePilotResourceFilterStyles.xaml");
            var browser = Load(sourceRoot, "MoviePilotResourceBrowser.xaml");
            var dialog = Load(sourceRoot, "MoviePilotResourceFilterDialog.xaml");
            Assert.False(picker.Descendants().Any(node => node.Name.LocalName == "CheckBox"));
            Assert.False(browser.Descendants().Any(node => node.Name.LocalName == "CheckBox"));
            Assert.False(dialog.Descendants().Any(node => node.Name.LocalName == "CheckBox"));
            Assert.False(styles.Descendants().Any(node => node.Name.LocalName == "ControlTemplate"), "不替换原生模板");
            var option = Named(picker, "SelectChoice");
            Assert.True(XNode.DeepEquals(Keyed(picker, "ResourceFilterOptionTemplate"), Keyed(dialog, "ResourceFilterOptionTemplate")),
                "两处轻量内容模板一致，保持旧SelectChoice的文件定位契约，不引入额外控件生命周期");
            Assert.Equal("ToggleButton", option.Name.LocalName);
            Assert.Equal("{x:Bind Selected, Mode=TwoWay}", option.Attribute("IsChecked")?.Value);
            Assert.Equal("{x:Bind FilterLabel}", option.Attribute("AutomationProperties.Name")?.Value);
            Assert.True(option.Descendants().Any(node => node.Attribute("Visibility")?.Value == "{x:Bind CheckVisibility, Mode=OneWay}"));
            Assert.False(option.Descendants().Any(node => node.Attribute("Foreground") is not null), "文字/图标继承原生选中态字色");
            var style = Keyed(styles, "ResourceFilterOptionStyle");
            Assert.Equal("{StaticResource EgFilterChoiceStyle}", style.Attribute("BasedOn")?.Value);
            Assert.Equal("Auto", (string?)style.Elements().Single(e => (string?)e.Attribute("Property") == "Height").Attribute("Value"));
            Assert.Equal("240", (string?)style.Elements().Single(e => (string?)e.Attribute("Property") == "MaxWidth").Attribute("Value"));
            var choice = Keyed(Load(sourceRoot, "../Theme/Styles.xaml"), "EgFilterChoiceStyle");
            Assert.Equal("{StaticResource DefaultToggleButtonStyle}", choice.Attribute("BasedOn")?.Value);
            Assert.True(choice.Elements().Any(node => node.Attribute("Property")?.Value == "UseSystemFocusVisuals" && node.Attribute("Value")?.Value == "True"));
            Assert.True(choice.Elements().Any(node => node.Attribute("Property")?.Value == "IsThreeState" && node.Attribute("Value")?.Value == "False"));
            Assert.True(option.Descendants().Any(e => (string?)e.Attribute("TextWrapping") == "Wrap"));
            foreach (var (xml, name, source) in new[] { (picker, "FacetChoices", "Facet.Choices"),
                (dialog, "EpisodeFilter", "ViewModel.EpisodeCards"), (dialog, "LabelFilter", "ViewModel.LabelCards"), (dialog, "DateFilter", "ViewModel.DateCards") })
            {
                var items = Named(xml, name);
                Assert.Equal("ItemsControl", items.Name.LocalName);
                Assert.Equal("{x:Bind " + source + ", Mode=OneWay}", items.Attribute("ItemsSource")?.Value);
                Assert.Equal("{StaticResource ResourceFilterOptionTemplate}", items.Attribute("ItemTemplate")?.Value);
                Assert.True(items.Descendants().Any(node => node.Name.LocalName == "WrapRow"));
            }
            foreach (var xml in new[] { picker, dialog })
                Assert.True(xml.Descendants().Where(node => node.Name.LocalName == "ScrollViewer").All(node =>
                    node.Attribute("HorizontalScrollBarVisibility")?.Value == "Disabled" && node.Attribute("HorizontalScrollMode")?.Value == "Disabled"));
            foreach (var name in new[] { "SeededFilter", "HitAndRunFilter" })
            {
                var toggle = Named(dialog, name);
                Assert.Equal("ToggleButton", toggle.Name.LocalName);
                Assert.NotNull(toggle.Attribute("AutomationProperties.Name"));
                Assert.Contains("Mode=TwoWay", toggle.Attribute("IsChecked")?.Value);
            }
        });
        Test("资源筛选：综合与快捷选项用小圆角和柔和控件底，保留原生选中态与高对比度边线", () =>
        {
            var styles = Load(sourceRoot, "MoviePilotResourceFilterStyles.xaml");
            var option = Keyed(styles, "ResourceFilterOptionStyle");
            var setters = option.Elements().ToDictionary(node => (string)node.Attribute("Property")!, node => (string?)node.Attribute("Value"));
            Assert.Equal("{StaticResource EgSmallSurfaceCornerRadius}", setters.GetValueOrDefault("CornerRadius"));
            Assert.Equal("{ThemeResource ControlFillColorQuarternaryBrush}", setters.GetValueOrDefault("Background"));
            Assert.Equal("{ThemeResource EgCardStrokeBrush}", setters.GetValueOrDefault("BorderBrush"));
            Assert.Equal("{StaticResource EgPickerRowHeight}", setters.GetValueOrDefault("MinHeight"));
            Assert.Equal("92", setters.GetValueOrDefault("MinWidth"));
            Assert.Equal("5,5", setters.GetValueOrDefault("Padding"));
            Assert.False(setters.ContainsKey("Width") || setters.ContainsKey("Template") || setters.ContainsKey("Foreground"));
        });
        Test("资源筛选：季集与长标签居中换行，勾号出现与收起均保留双侧间距", () =>
        {
            var styles = Load(sourceRoot, "MoviePilotResourceFilterStyles.xaml");
            var picker = Load(sourceRoot, "MoviePilotResourceFacetPicker.xaml");
            var dialog = Load(sourceRoot, "MoviePilotResourceFilterDialog.xaml");
            foreach (var toggle in new[] { Named(picker, "SelectChoice"), Named(dialog, "SelectChoice"),
                Named(dialog, "SeededFilter"), Named(dialog, "HitAndRunFilter") })
            {
                Assert.Equal("{StaticResource ResourceFilterOptionStyle}", (string?)toggle.Attribute("Style"));
                var content = toggle.Elements().Single();
                Assert.Equal("Grid", content.Name.LocalName);
                var label = content.Elements().Single(node => node.Name.LocalName == "TextBlock");
                var check = content.Elements().Single(node => node.Name.LocalName == "FontIcon");
                Assert.Equal("{StaticResource ResourceFilterLabelStyle}", (string?)label.Attribute("Style"));
                Assert.Equal("Wrap", (string?)label.Attribute("TextWrapping"));
                Assert.Equal("{StaticResource ResourceFilterCheckStyle}", (string?)check.Attribute("Style"));
                Assert.Contains("Mode=OneWay", (string?)check.Attribute("Visibility"));
                Assert.False(content.Descendants().Attributes().Any(a => a.Name.LocalName is "Foreground" or "Margin" or "Width" or "MaxLines"));
            }
            var labelStyle = Keyed(styles, "ResourceFilterLabelStyle");
            var checkStyle = Keyed(styles, "ResourceFilterCheckStyle");
            Assert.Equal("15,0", Setting(labelStyle, "Margin"));
            Assert.Equal("Center", Setting(labelStyle, "TextAlignment"));
            Assert.Equal("True", Setting(labelStyle, "theme:InterfaceTypography.Enabled"));
            Assert.Equal("{StaticResource EgEyebrowFontSize}", Setting(checkStyle, "FontSize"));
            Assert.Equal("False", Setting(checkStyle, "IsTextScaleFactorEnabled"));
            Assert.Equal("Left", Setting(checkStyle, "HorizontalAlignment"));
            Assert.Equal("Center", Setting(checkStyle, "VerticalAlignment"));
            foreach (var style in new[] { labelStyle, checkStyle })
                Assert.False(style.Elements().Any(node => (string?)node.Attribute("Property") == "Foreground"));

            static string? Setting(XElement style, string property) => (string?)style.Elements().SingleOrDefault(node =>
                (string?)node.Attribute("Property") == property)?.Attribute("Value");
        });
        foreach (var (file, buttonName, style) in new[]
        {
            ("MoviePilotResourceBrowser.xaml", "FilterExpander", "EgPanelToolbarButtonStyle"),
            ("MoviePilotResourceFacetPicker.xaml", "OpenFacet", "EgPanelFacetButtonStyle")
        })
            Test($"资源筛选入口 {buttonName} 拒绝私有悬停与按下画刷", () =>
            {
                var button = Named(Load(sourceRoot, file), buttonName);
                // SDK 的 Button 与 DropDownButton 在这两种状态都读取同一组键。
                string[] keys = ["ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ButtonForegroundPointerOver", "ButtonForegroundPressed"];
                CheckAction(button);
                foreach (var role in keys)
                {
                    var copy = new XElement(button);
                    var ns = button.Name.Namespace;
                    var paint = new XElement(ns + "StaticResource", new XAttribute(X + "Key", role), new XAttribute("ResourceKey", "EgAccentSoftBrush"));
                    var light = new XElement(ns + "ResourceDictionary", new XAttribute(X + "Key", "Light"), paint);
                    var themes = new XElement(ns + "ResourceDictionary.ThemeDictionaries", light);
                    copy.AddFirst(new XElement(ns + (button.Name.LocalName + ".Resources"), new XElement(ns + "ResourceDictionary", themes)));
                    Assert.Throws<AssertionException>(() => CheckAction(copy), buttonName + "/" + role);
                }

                foreach (var property in new[] { "Foreground", "Style" })
                {
                    var copy = new XElement(button);
                    var label = copy.Elements().Single(e => e.Name.LocalName == "StackPanel").Elements().Single(e => e.Name.LocalName == "TextBlock");
                    label.SetAttributeValue(property, property == "Style" ? "{StaticResource EgCaptionStyle}" : "{ThemeResource EgTextBrush}");
                    Assert.Throws<AssertionException>(() => CheckAction(copy), buttonName + "/" + property);
                }

                void CheckAction(XElement action)
                {
                    Assert.Equal("{StaticResource " + style + "}", (string?)action.Attribute("Style"));
                    Assert.Equal("{ThemeResource AccentTextFillColorPrimaryBrush}", (string?)action.Attribute("Foreground"));
                    var resources = action.AncestorsAndSelf().SelectMany(owner => owner.Elements()
                        .Where(e => e.Name.LocalName == owner.Name.LocalName + ".Resources"));
                    foreach (var resource in resources.Descendants().Attributes(X + "Key"))
                        Assert.False(keys.Contains(resource.Value, StringComparer.Ordinal), buttonName + "/" + resource.Value);
                    var content = action.Elements().Single(e => e.Name.LocalName == "StackPanel");
                    var label = content.Descendants().Single(e => e.Name.LocalName == "TextBlock");
                    Assert.Equal("{StaticResource EgCaptionFontSize}", (string?)label.Attribute("FontSize"));
                    var icon = content.Descendants().Single(e => e.Name.LocalName is "FontIcon" or "PathIcon");
                    foreach (var child in new[] { icon, label })
                    {
                        Assert.Null(child.Attribute("Foreground"));
                        Assert.Null(child.Attribute("Style"));
                    }
                }
            });

        Test("综合筛选弹窗：综合筛选打开弹窗，分面按钮和下方浮层各自合入选项主题", () =>
        {
            var browser = Load(sourceRoot, "MoviePilotResourceBrowser.xaml");
            var picker = Load(sourceRoot, "MoviePilotResourceFacetPicker.xaml");
            var dialog = Load(sourceRoot, "MoviePilotResourceFilterDialog.xaml");
            Assert.Equal("ContentDialog", dialog.Root!.Name.LocalName);
            Assert.Equal("BottomEdgeAlignedLeft", Named(picker, "ChoicesFlyout").Attribute("Placement")?.Value,
                "筛选项又展开到按钮上方了");
            var expander = Named(browser, "FilterExpander");
            Assert.Equal("Button", expander.Name.LocalName, "综合筛选应打开弹窗而不是下拉");
            Assert.Equal("OnAdvancedFilters", expander.Attribute("Click")?.Value);
            var flyout = Named(picker, "ChoicesFlyout");
            foreach (var owner in new[] { picker.Root!, flyout.Elements().Single() })
            {
                var resources = owner.Elements().Single(e => e.Name.LocalName == owner.Name.LocalName + ".Resources");
                Assert.Equal(1, resources.Descendants().Count(e => (string?)e.Attribute("Source") == "ms-appx:///Theme/OptionSelection.xaml"));
            }
            Assert.True(dialog.Descendants().Any(e => (string?)e.Attribute("Source") == "ms-appx:///Theme/DialogControls.xaml"));
            Assert.False(dialog.Descendants().Any(e => e.Name.LocalName == "Button.Resources"));
            foreach (var (name, source) in new[] { ("WebSourceFilter", "ViewModel.WebSourceFacet"), ("SubtitleFilter", "ViewModel.SubtitleFacet") })
            {
                var facet = Named(browser, name);
                Assert.Equal("MoviePilotResourceFacetPicker", facet.Name.LocalName);
                Assert.Equal("{x:Bind " + source + ", Mode=OneWay}", facet.Attribute("Facet")?.Value);
            }
            var groups = Named(dialog, "DialogFacetGroups");
            Assert.Equal("ItemsRepeater", groups.Name.LocalName);
            Assert.Equal("{x:Bind ViewModel.DialogFacets, Mode=OneWay}", groups.Attribute("ItemsSource")?.Value);
            Assert.Equal("{StaticResource ResourceFilterGroupTemplate}", groups.Attribute("ItemTemplate")?.Value);
            Assert.False(dialog.Descendants().Any(node => node.Attribute(X + "Uid")?.Value == "MoviePilotResourceFilterDialog_MoreFilters"),
                "更多条件不应再单独包成一张卡");
            foreach (var name in new[] { "FilterText", "EpisodeFilter", "LabelFilter", "DateFilter", "SeededFilter", "HitAndRunFilter" })
                Assert.NotNull(Named(dialog, name), "合并后仍需保留筛选控件：" + name);
            var layout = groups.Descendants().Single(node => node.Name.LocalName == "ItemsRepeater.Layout").Elements().Single();
            Assert.Equal("SubscriptionFactsLayout", layout.Name.LocalName, "分组卡按宽度换列，每行容纳本行最高分组");
            Assert.Equal("12", layout.Attribute("Spacing")?.Value);
            Assert.Equal("True", layout.Attribute("Stretch")?.Value);
            Assert.True(groups.Ancestors().Contains(Named(dialog, "AdvancedFilterScroll")), "末行须在对话框正文的滚动范围内");
            var group = Keyed(dialog, "ResourceFilterGroupTemplate");
            Assert.Equal("{x:Bind Choices}", group.Descendants().Single(node => node.Name.LocalName == "ItemsControl").Attribute("ItemsSource")?.Value);
            Assert.Equal("{x:Bind SelectAllCommand}", Named(group, "SelectAllGroup").Attribute("Command")?.Value);
            Assert.Equal("{x:Bind ClearCommand}", Named(group, "ClearGroup").Attribute("Command")?.Value);
            Assert.Equal("{x:Bind SelectionVisibility, Mode=OneWay}", Named(group, "ClearGroup").Attribute("Visibility")?.Value,
                "分组清除只在这一组有选中时出现");
        });
        Test("资源筛选卡片：已有句柄保留原文件归属，不靠移动句柄或修改基线洗绿", () =>
        {
            foreach (var file in new[] { "MoviePilotResourceBrowser.xaml", "MoviePilotResourceFacetPicker.xaml", "MoviePilotResourceFilterDialog.xaml" })
            {
                var names = Load(sourceRoot, file).Descendants().Attributes(X + "Name").Select(attribute => attribute.Value).ToHashSet();
                var prefix = "handle  Views/" + file + "  ";
                foreach (var line in File.ReadLines(Path.Combine(sourceRoot, "tests/Momoka.Tests/Agreements.txt")).Where(line => line.StartsWith(prefix, StringComparison.Ordinal)))
                    Assert.True(names.Contains(line[prefix.Length..]), "旧句柄消失：" + line);
            }
        });
        Test("资源快捷筛选：浮层按内容收窄，长标签保留换行宽度和滚动安全带", () =>
        {
            var picker = Load(sourceRoot, "MoviePilotResourceFacetPicker.xaml");
            var flyout = Named(picker, "ChoicesFlyout");
            var body = flyout.Elements().Single(node => node.Name.LocalName == "StackPanel");
            var items = Named(body, "FacetChoices");
            var scroll = items.Parent!;
            Assert.Equal("ScrollViewer", scroll.Name.LocalName);
            Assert.Equal("280", (string?)body.Attribute("MaxWidth"));
            Assert.Equal("{StaticResource EgScrollBarLane}", (string?)scroll.Attribute("Padding"));
            Assert.Equal("Auto", (string?)scroll.Attribute("VerticalScrollBarVisibility"));
            var wrap = items.Descendants().Single(node => node.Name.LocalName == "WrapRow");
            Assert.Equal("8", (string?)wrap.Attribute("Spacing"));
            foreach (var element in new[] { body, scroll, items, wrap })
                Assert.False(element.Attributes().Any(a => a.Name.LocalName is "Width" or "MinWidth"),
                    $"{element.Name.LocalName} 固定宽度会在两列短集号右侧留下整块空白");
        });
        Test("资源筛选：快捷下拉和综合筛选的选项在各自弹出树内共用选中、悬停、按下配色", () =>
        {
            const string styles = "MoviePilotResourceFilterStyles.xaml";
            var browser = Load(sourceRoot, "MoviePilotResourceBrowser.xaml");
            Assert.False(browser.Descendants().Any(node => node.Attribute("Source")?.Value == styles),
                "选项字典不应在两个弹出树以外覆盖浏览器内其他 ToggleButton 的原生配色");
            var picker = Load(sourceRoot, "MoviePilotResourceFacetPicker.xaml");
            var dialog = Load(sourceRoot, "MoviePilotResourceFilterDialog.xaml");
            foreach (var (xml, host, target) in new[]
            {
                (picker, Named(picker, "ChoicesFlyout"), Named(picker, "FacetChoices")),
                (dialog, dialog.Root!, Named(dialog, "DialogFacetGroups"))
            })
            {
                var sources = xml.Descendants().Where(node => node.Attribute("Source")?.Value == styles).ToArray();
                Assert.Equal(1, sources.Length, $"{host.Name.LocalName} 的选项只应加载一份共享样式字典");
                var scope = Keyed(xml, "ResourceFilterOptionTemplate").Ancestors()
                    .First(node => node.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal));
                Assert.True(scope.Descendants().Contains(sources[0]) && scope.Ancestors().Contains(host)
                    && target.Ancestors().Contains(scope.Parent),
                    $"{host.Name.LocalName} 的选项会退回平台原色，按下已选项时文字过淡");
            }
        });
        Test("资源筛选：入口使用可读前景，图标和摘要随模板，分组使用共享链接和原生禁用态", () =>
        {
            var browser = Load(sourceRoot, "MoviePilotResourceBrowser.xaml");
            var picker = Load(sourceRoot, "MoviePilotResourceFacetPicker.xaml");
            var dialog = Load(sourceRoot, "MoviePilotResourceFilterDialog.xaml");
            var expander = Named(browser, "FilterExpander");
            var summary = expander.Descendants().Single(node => node.Attribute("Text")?.Value == "{x:Bind ViewModel.AdvancedSummary, Mode=OneWay}");
            foreach (var button in new[] { Named(picker, "OpenFacet"), expander })
                Assert.Equal("{ThemeResource AccentTextFillColorPrimaryBrush}", (string?)button.Attribute("Foreground"));
            foreach (var child in new[] { Named(picker, "FacetSummary"), summary })
                Assert.Null(child.Attribute("Foreground"));
            var label = Named(browser, "ActiveFilterTag").Descendants().Single(node => node.Attribute("Text")?.Value == "{x:Bind FilterLabel}");
            Assert.Equal("{ThemeResource EgPanelAccentTextBrush}", (string?)label.Attribute("Foreground"));
            CheckNativeFilterButton(sourceRoot, Named(dialog, "SelectAllGroup"), false);
            foreach (var name in new[] { "ClearGroup", "ResetAdvancedFilters" })
                CheckNativeFilterButton(sourceRoot, Named(dialog, name), true);
        });
        Test("资源筛选：按实际输入玻璃回退色、原生按钮合成色和选项主题检查各色板可读性", () =>
        {
            foreach (var theme in UiThemes.All.Prepend(UiThemes.System(false)))
            {
                var c = theme.Colors;
                var danger = Momoka.Shell.InputControlTheme.Brushes.Single(pair => pair.Key == "EgPanelDangerTextBrush").Pick(theme);
                var panel = theme.IsDark ? c.Accent : c.AccentHover;
                var control = Momoka.Shell.InputControlTheme.ControlFill(theme);
                foreach (var background in new[] { Momoka.Shell.InputControlTheme.Glass(theme), c.Surface.Mix(control, control.A / 255d), c.SurfaceAlt })
                {
                    var ratio = ThemeColor.Contrast(c.AccentHover, background);
                    Assert.True(ratio >= 4.5, $"{theme.Id} 快捷、综合和全选文字在 {background} 上仅 {ratio:F2}:1");
                    Assert.True(ThemeColor.Contrast(c.AccentHover, background) >= 3, $"{theme.Id} 快捷筛选图标过淡");
                }
                Assert.True(ThemeColor.Contrast(panel, c.AccentSoft) >= 4.5, $"{theme.Id} 选项和已选标签文字过淡");
                Assert.True(ThemeColor.Contrast(c.Text, c.SurfaceHover) >= 4.5, $"{theme.Id} 悬停文字过淡");
                foreach (var surface in new[] { c.Surface, c.SurfaceAlt })
                {
                    Assert.True(ThemeColor.Contrast(danger, surface) >= 4.5, $"{theme.Id} 清除或清除全部文字过淡");
                    // WinUI 2.7.0 ControlFillColorQuarternaryBrush。浅色快捷浮层为白底，白色控件面会与它合并。
                    var rest = ThemeColor.Parse(theme.IsDark ? "#0FFFFFFF" : "#C2F3F3F3");
                    var choice = surface.Mix(rest, rest.A / 255d);
                    Assert.False(surface.Equals(choice), $"{theme.Id} 未选项与承载面同色");
                    Assert.False(c.SurfaceHover.Equals(choice) || c.AccentSoft.Equals(choice), $"{theme.Id} 未选项和悬停或选中同色");
                    Assert.True(ThemeColor.Contrast(c.Text, choice) >= 4.5, $"{theme.Id} 未选项文字过淡");
                    var selected = surface.Mix(c.AccentMuted, c.AccentMuted.A / 255d);
                    Assert.True(ThemeColor.Contrast(c.Text, selected) >= 4.5, $"{theme.Id} 选项按下文字过淡");
                }
                // 原生按钮按下态，WinUI 2.7.0 generic.xaml 的 ControlFillColorTertiary 和 TextFillColorSecondary。
                // 此处只校验固定模板配色，实际运行画刷由 ResourceFilterContrastAsync 读取。
                var fill = ThemeColor.Parse(theme.IsDark ? "#08FFFFFF" : "#4DF9F9F9");
                var text = ThemeColor.Parse(theme.IsDark ? "#C5FFFFFF" : "#9E000000");
                foreach (var surface in new[] { c.SurfaceAlt, c.Surface })
                {
                    var pressed = surface.Mix(fill, fill.A / 255d);
                    var ink = pressed.Mix(text, text.A / 255d);
                    Assert.True(ThemeColor.Contrast(ink, pressed) >= 4.5, $"{theme.Id} 全选、清除或清除全部按下文字过淡");
                }
            }
        });
        Test("资源筛选卡片：深浅主题继承媒体库柔光底和强调字，高对比度走系统高亮", () =>
        {
            var styles = Load(sourceRoot, "MoviePilotResourceFilterStyles.xaml");
            Assert.False(styles.Descendants().Any(node => node.Name.LocalName is "SolidColorBrush" or "ResourceDictionary.ThemeDictionaries"));
            Assert.False(styles.Descendants().Attributes().Any(attribute => attribute.Name.LocalName == "HighContrastAdjustment"));
            var options = Load(sourceRoot, "../Theme/OptionSelection.xaml");
            foreach (var mode in new[] { "Light", "Dark", "HighContrast" })
            {
                var entries = Keyed(options, mode).Elements().ToDictionary(node => node.Attribute(X + "Key")!.Value);
                foreach (var (part, brush, system) in new[] { ("Background", "EgAccentSoftBrush", "Highlight"),
                    ("Foreground", "EgPanelAccentTextBrush", "HighlightText"), ("BorderBrush", "EgAccentMutedBrush", "Highlight") })
                {
                    var key = "ToggleButton" + part + "Checked";
                    if (mode == "HighContrast")
                        Assert.Equal("{ThemeResource SystemColor" + system + "Color}", (string?)entries[key].Attribute("Color"));
                    else Assert.Equal(brush, (string?)entries[key].Attribute("ResourceKey"));
                    foreach (var state in new[] { "PointerOver", "Pressed" }) Assert.True(entries.ContainsKey(key + state));
                }
            }
        });
        Test("资源卡和其他来源使用同一套季集标签及可读的强调色小字", () =>
        {
            const string ink = "{ThemeResource EgPanelAccentTextBrush}";
            var controls = Load(sourceRoot, "../Theme/DialogControls.xaml");
            var tag = Keyed(controls, "EgPanelResourceTagStyle");
            var text = Keyed(controls, "EgPanelResourceTagTextStyle");
            Assert.Equal("{StaticResource EgResourceTagCornerRadius}", Setting(tag, "CornerRadius"));
            Assert.Equal("{ThemeResource EgSurfaceAltBrush}", Setting(tag, "Background"));
            Assert.Equal("{StaticResource EgCaptionStyle}", (string?)text.Attribute("BasedOn"));
            Assert.Equal(ink, Setting(text, "Foreground"));
            foreach (var view in new[] { "MoviePilotResourceBrowser.xaml", "MoviePilotMoreSourcesDialog.xaml" })
            {
                var xml = Load(sourceRoot, view);
                Assert.False(xml.Descendants().Any(e => (string?)e.Attribute(X + "Key") is "SourceTag" or "ResourceTag" or "SourceTagText" or "ResourceTagText"));
                var season = xml.Descendants().Single(e => (string?)e.Attribute("Text") == "{x:Bind SeasonEpisode}");
                Assert.Equal("{StaticResource EgPanelResourceTagTextStyle}", (string?)season.Attribute("Style"));
                Assert.True(season.Attribute("Foreground") is null);
                Assert.Equal("{StaticResource EgPanelResourceTagStyle}", (string?)season.Parent!.Attribute("Style"));
                Assert.Equal("{ThemeResource EgAccentSoftBrush}", (string?)season.Parent!.Attribute("Background"));
            }
            foreach (var (file, binding) in new[]
            {
                ("MoviePilotResourceBrowser", "FilterLabel"), ("MoviePilotResourceBrowser", "Seeders"),
                ("MoviePilotResourceBrowser", "LabelsText"), ("MoviePilotResourceBrowser", "SizeText"),
                ("MoviePilotReorganizeDialog", "MatchedPathText"), ("MoviePilotDownloadDialog", "ViewModel.PromotionText, Mode=OneWay"),
                ("MoviePilotSeriesReorganizeDialog", "TargetStorage"), ("MoviePilotMediaSeasonsView", "SeasonHeaderStatus")
            })
            {
                var view = Load(sourceRoot, file + ".xaml");
                var label = view.Descendants().Single(e => (string?)e.Attribute(X + "Name") == binding
                    || (string?)e.Attribute("Text") == "{x:Bind " + binding + "}");
                Assert.Equal(ink, (string?)label.Attribute("Foreground"), file + "/" + binding);
            }
            var shared = Load(sourceRoot, "../Theme/Styles.xaml");
            Assert.Equal("{ThemeResource AccentTextFillColorPrimaryBrush}", Setting(Keyed(shared, "EgPanelLinkButtonStyle"), "Foreground"));
            var seasonRow = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ViewModels/MoviePilotMediaViewModel.cs"));
            Assert.Contains("\"已入库\" => Paint(\"AccentTextFillColorPrimaryBrush\")", seasonRow);

            static string? Setting(XElement style, string property) => (string?)style.Elements().Single(node =>
                (string?)node.Attribute("Property") == property).Attribute("Value");
        });

        Test("资源快捷筛选：实测宽度决定收起，短窗留给结果的高度不被第三排挤掉", () =>
        {
            // 20 个结果中选中一条，含九组已选条件。计数比季或源宽，不能按等宽列估算。
            (double Width, double Height)[] boxes = [(122, 28), (98, 32), (100, 30), (88, 30), (88, 30),
                (100, 30), (124, 30), (124, 30), (100, 30), (112, 30), (112, 30), (86, 30), (78, 30)];
            int Limit(double width, double height = 251, double cardHeight = 184) =>
                MoviePilotResourceBrowserViewModel.ShortcutLimit(boxes, width, height, 6, 6, cardHeight);
            Assert.Equal(1, Limit(532, 263, 376), "只能容纳部分正文时保留原有一排中的站点");
            Assert.Equal(1, Limit(532, 443, 376));
            Assert.Equal(5, Limit(532, 444, 376), "两排和一张完整长卡");
            Assert.Equal(9, Limit(532, 480, 376));
            Assert.Equal(1, Limit(325, 263), "393 宽时再加两项会挤出第三行");
            Assert.Equal(0, Limit(507));
            Assert.Equal(1, Limit(507.5), "沿用 WrapLayout 的半像素容差");
            Assert.Equal(1, Limit(508));
            Assert.Equal(1, Limit(532), "单排保留站点和所有固定操作");
            Assert.Equal(1, Limit(601));
            Assert.Equal(2, Limit(602));
            Assert.Equal(2, Limit(603));
            Assert.Equal(5, Limit(532, 252), "还有一排时补齐快捷分组");
            Assert.Equal(5, Limit(532, 263));
            Assert.Equal(5, Limit(532, 287));
            Assert.Equal(8, Limit(755, 263));
            Assert.Equal(9, Limit(756, 263));
            Assert.Equal(9, Limit(757, 263));
            Assert.Equal(9, Limit(972, 263));
            Assert.Equal(9, Limit(532, 288), "刚好容下三排和一张短卡");
            Assert.Equal(9, Limit(532, 289));
            Assert.Equal(9, Limit(292, 583), "窄而高时仍能完整展开");
            Assert.Equal(2, MoviePilotResourceBrowserViewModel.ShortcutLimit(
                [boxes[0], boxes[1], boxes[6], boxes[10], boxes[^2], boxes[^1]], 360, 263, 6, 6, 184),
                "缺少其他字段时只计算有内容的两组");
            Assert.Equal(0, MoviePilotResourceBrowserViewModel.ShortcutLimit(
                [boxes[0], boxes[1], boxes[^2], boxes[^1]], 325, 120, 6, 6, 184));
            // 同批可到 19 / 20 个资源、季 · 20。按最宽字样预留，允许逐排恢复，不能一次挤入两排。
            boxes[0] = (129, 28);
            boxes[3] = (95, 30);
            Assert.Equal(1, Limit(532, 263, 376));
            Assert.Equal(5, Limit(535, 444, 376));
            Assert.Equal(6, Limit(536, 444, 376));
            Assert.Equal(8, Limit(769, 444, 376));
            Assert.Equal(9, Limit(770, 444, 376));
            Assert.Equal(5, Limit(532, 479, 376));
            Assert.Equal(9, Limit(532, 480, 376));
            // 对每个换行位置复用实际排版算法核验，宽度极限处也不能把操作挤进结果区。
            foreach (var cardHeight in new[] { MoviePilotResourceBrowserViewModel.CompactCardHeight, 184 })
                foreach (var height in new[] { 252, 263, 287, 288, 324, 360, 396 })
                    for (var width = 292; width <= 1000; width++)
                    {
                        var limit = Limit(width, height, cardHeight);
                        var visible = boxes.Take(2 + limit).Concat(boxes.TakeLast(2)).ToArray();
                        var layout = WrapLayout.Place(visible, width, 6, 6);
                        Assert.True(layout.Height + cardHeight <= height);
                        if (limit == 9) continue;
                        var more = boxes.Take(3 + limit).Concat(boxes.TakeLast(2)).ToArray();
                        Assert.True(WrapLayout.Place(more, width, 6, 6).Height + cardHeight > height);
                    }
        });
        Test("资源已选标签：柔和主题边线、独立X/UIA/Command，扩展单选标签", () =>
        {
            var xml = Load(sourceRoot, "MoviePilotResourceBrowser.xaml");
            var active = Named(xml, "ActiveFilters");
            Assert.Equal("{x:Bind ViewModel.ActiveChoices, Mode=OneWay}", active.Attribute("ItemsSource")?.Value);
            var viewport = Named(xml, "SelectedFilters");
            Assert.Equal("ScrollViewer", viewport.Name.LocalName);
            Assert.True(ReferenceEquals(viewport, active.Parent));
            Assert.Equal("74", viewport.Attribute("MaxHeight")?.Value);
            Assert.Equal("Auto", viewport.Attribute("VerticalScrollBarVisibility")?.Value);
            Assert.Equal("Disabled", viewport.Attribute("HorizontalScrollMode")?.Value);
            Assert.Equal("Disabled", viewport.Attribute("HorizontalScrollBarVisibility")?.Value);
            Assert.Equal("{x:Bind ViewModel.ActiveChoicesVisibility, Mode=OneWay}", viewport.Attribute("Visibility")?.Value);
            Assert.False(Named(xml, "ResourceList").Ancestors().Contains(viewport), "滚动已选条件不能卷走结果列表");
            var tag = Named(xml, "ActiveFilterTag");
            Assert.Equal("{ThemeResource EgAccentSoftBrush}", tag.Attribute("Background")?.Value);
            Assert.Equal("{ThemeResource EgAccentMutedBrush}", tag.Attribute("BorderBrush")?.Value);
            Assert.Equal("1", tag.Attribute("BorderThickness")?.Value);
            var remove = Named(xml, "RemoveFilter");
            Assert.Equal("Button", remove.Name.LocalName);
            Assert.Equal("{x:Bind RemoveCommand}", remove.Attribute("Command")?.Value);
            Assert.Equal("{x:Bind RemoveName}", remove.Attribute("AutomationProperties.Name")?.Value);
            Assert.Null(remove.Attribute("Content"), "标签不是可误触的整颗移除按钮");
            Assert.True(remove.Descendants().Any(node => node.Name.LocalName == "FontIcon" && node.Attribute("Glyph")?.Value == "\uE711"));
            Assert.Equal("True", remove.Attribute("UseSystemFocusVisuals")?.Value);
            Assert.Equal("0", remove.Attribute("FocusVisualMargin")?.Value);
        });
        Test("资源卡按 MoviePilot 的顺序读取副标题，原始描述与下载正文保持不变", () =>
        {
            var input = JsonSerializer.SerializeToElement(new[]
            {
                new { torrent_info = new { title = "Star S01 2160p", description = "原始描述 第5集" },
                    meta_info = new { name = "星光", subtitle = "  中字全八集  " } }
            });
            var resource = MoviePilotMediaParser.ParseResources(input, null, null).Single();
            var row = Row(resource);
            Assert.Equal("星光", row.DisplayTitle);
            Assert.Equal("Star S01 2160p", row.Title);
            Assert.Equal("中字全八集", row.Description);
            Assert.Equal(Visibility.Visible, row.DescriptionVisibility);
            Assert.Equal("原始描述 第5集", resource.Description);
            using var fixture = new ResourceFixture();
            var dialog = new MoviePilotDownloadViewModel();
            dialog.Attach(fixture.Service, resource);
            Assert.Equal(resource.Description, dialog.Description);
            var body = MoviePilotMediaParser.DownloadBody(resource);
            Assert.Equal(input[0].GetProperty("torrent_info").GetRawText(), ((JsonElement)body["torrent_in"]!).GetRawText());
            Assert.True(new MoviePilotResourceFilter { Text = "中字 原始描述", Episode = 5 }.Matches(resource, DateTimeOffset.Now));
        });
        Test("资源卡支持只有副标题、空白回退、无描述和旧式扁平回包", () =>
        {
            using var input = JsonDocument.Parse("""
                [
                  {"meta_info":{"subtitle":"全8集 | 杜比视界"}, "torrent_info":{"title":"A"}},
                  {"meta_info":{"subtitle":"  "}, "torrent_info":{"title":"B","description":"站点描述"}},
                  {"meta_info":{"subtitle":null}, "torrent_info":{"title":"C","description":"  "}},
                  {"title":"D", "description":"旧版描述"},
                  {"meta_info":{"subtitle":["无效"]}, "torrent_info":{"title":"E","description":"备用描述"}}
                ]
                """);
            var rows = MoviePilotMediaParser.ParseResources(input.RootElement, null, null).Select(Row).ToArray();
            Assert.Equal("全8集 | 杜比视界|站点描述||旧版描述|备用描述", string.Join('|', rows.Select(row => row.Description)));
            Assert.Equal(Visibility.Collapsed, rows[2].DescriptionVisibility);
            var browser = new MoviePilotResourceBrowserViewModel();
            browser.SetResults(rows);
            browser.Text = "杜比视界";
            Assert.Equal("A", Titles(browser));
        });
        Test("资源卡标题相同时只显示一次，识别片名不同则保留原始发布名", () =>
        {
            var xml = Load(sourceRoot, "MoviePilotResourceBrowser.xaml");
            var card = Named(xml, "ResourceCard");
            var title = card.Descendants().Single(node => node.Name.LocalName == "TextBlock" && node.Attribute("Text")?.Value == "{x:Bind Title}");
            Assert.Equal("{x:Bind ReleaseTitleVisibility}", title.Attribute("Visibility")?.Value);
            Assert.Null(card.Attribute("Height"), "统一网格应是行高的唯一来源");
            var resource = new MoviePilotResource { Title = "星光 S01E02", TorrentInfo = JsonSerializer.SerializeToElement(new { }) };
            foreach (var recognized in new[] { null, "  ", resource.Title, "  星光 S01E02 " })
            {
                var row = Row(resource with { RecognizedTitle = recognized });
                Assert.Equal(Visibility.Collapsed, row.ReleaseTitleVisibility);
                Assert.Equal(resource.Title, row.DisplayTitle.Trim());
                Assert.Contains(resource.Title, row.CardAutomationName);
            }
            var distinct = Row(resource with { RecognizedTitle = "星光" });
            Assert.Equal(Visibility.Visible, distinct.ReleaseTitleVisibility);
            Assert.Equal("星光", distinct.DisplayTitle);
            Assert.Equal(resource.Title, distinct.Title);
        });
        Test("资源卡保留质量标签，仅省略其中已包含的完整类型或特效，原值仍可筛选", () =>
        {
            var item = new MoviePilotResource { Title = "资源", ResourceType = "WEB-DL", Edition = " web-dl ", TorrentInfo = JsonSerializer.SerializeToElement(new { }) };
            var row = Row(item);
            Assert.Equal(Visibility.Collapsed, row.ResourceTypeVisibility);
            Assert.Equal(Visibility.Visible, row.EditionVisibility);
            Assert.Equal(item.Edition, row.Edition);
            Assert.Equal(Visibility.Visible, Row(item with { ResourceType = "BluRay" }).ResourceTypeVisibility);
            Assert.Equal(Visibility.Visible, Row(item with { ResourceType = null }).EditionVisibility);
            Assert.Equal(Visibility.Collapsed, Row(item with { Edition = null }).EditionVisibility);
            Assert.Equal(Visibility.Visible, Row(item with { Edition = null }).ResourceTypeVisibility);
            var full = Row(item with { Edition = "WEB-DL DV", ResourceEffect = "dv" });
            Assert.Equal(Visibility.Collapsed, full.ResourceTypeVisibility);
            Assert.Equal(Visibility.Collapsed, full.EffectVisibility);
            Assert.Equal("WEB-DL DV", full.Edition);
            Assert.Equal("dv", full.ResourceEffect);
            Assert.Equal("WEB-DL", full.ResourceType);
            var vm = new MoviePilotResourceBrowserViewModel();
            vm.SetResults([full, Row(item with { Title = "另一资源", Edition = "REMUX" })]);
            vm.EditionFacet.Choices.Single(choice => choice.Value == "WEB-DL DV").Selected = true;
            Assert.Equal("资源", Titles(vm));
            foreach (var edition in new[] { "HDR10", "UHD-HDR", "HDR+", "XHDR10" })
                Assert.Equal(Visibility.Visible, Row(item with { Edition = edition, ResourceEffect = "HDR" }).EffectVisibility);
            foreach (var edition in new[] { "HDR10 HDR", "WEB-DL\tHDR\tDV", " HDR ", "HDR10　HDR" })
                Assert.Equal(Visibility.Collapsed, Row(item with { Edition = edition, ResourceEffect = "HDR" }).EffectVisibility);
            Assert.Equal(Visibility.Collapsed, Row(item with { ResourceEffect = "  " }).EffectVisibility);
        });
        Test("资源卡标题、原始发布名和说明独立换行，长文与站点可查看原文", () =>
        {
            var xml = Load(sourceRoot, "MoviePilotResourceBrowser.xaml");
            var card = Named(xml, "ResourceCard");
            XElement Label(string field) => card.Descendants().Single(node => node.Name.LocalName == "TextBlock"
                && node.Attribute("Text")?.Value == "{x:Bind " + field + "}");
            foreach (var field in new[] { "DisplayTitle", "Title", "Description", "SiteName", "SeasonEpisode", "WebSource",
                "Edition", "ResourceType", "Resolution", "VideoCodec", "ReleaseGroup", "ResourceEffect", "LabelsText", "PublishedLine" })
            {
                Assert.Equal("OnCardTextTrimmedChanged", Label(field).Attribute("IsTextTrimmedChanged")?.Value, field);
                Assert.True(Label(field).Attribute("ToolTipService.ToolTip") is null, "未截断时保留卡片动作说明");
            }
            Assert.Equal("{x:Bind TitleMaxLines}", Label("DisplayTitle").Attribute("MaxLines")?.Value);
            Assert.Equal("4", Label("Title").Attribute("MaxLines")?.Value);
            Assert.Equal("WrapRow", Label("DisplayTitle").Parent!.Name.LocalName);
            Assert.True(ReferenceEquals(Label("DisplayTitle").Parent, Label("SeasonEpisode").Parent!.Parent));
            foreach (var field in new[] { "Title", "Description" })
            {
                Assert.Equal("Wrap", Label(field).Attribute("TextWrapping")?.Value);
                Assert.Equal("{StaticResource EgBodyStyle}", Label(field).Attribute("Style")?.Value);
                Assert.Equal("CharacterEllipsis", Label(field).Attribute("TextTrimming")?.Value);
            }
            Assert.Equal("{ThemeResource EgTextDimBrush}", Label("Description").Attribute("Foreground")?.Value);
            Assert.Equal("{x:Bind DescriptionVisibility}", Label("Description").Attribute("Visibility")?.Value);
            Assert.Equal("Top", Label("Description").Parent!.Attribute("VerticalAlignment")?.Value);
            var raw = new MoviePilotResource { Title = "A Very Long Release Name S01 2026 NF WEB-DL HEVC 2160p", TorrentInfo = JsonSerializer.SerializeToElement(new { }) };
            Assert.Equal(4, Row(raw).TitleMaxLines);
            Assert.Equal(2, Row(raw with { RecognizedTitle = "片名" }).TitleMaxLines);
            Assert.Equal(2, Row(raw with { Title = "短标题" }).TitleMaxLines);
        });
        Test("资源卡小字在五个深色主题和系统深浅配色上达到 4.5 比 1", () =>
        {
            var xml = Load(sourceRoot, "MoviePilotResourceBrowser.xaml");
            var style = Keyed(Load(sourceRoot, "../Theme/DialogControls.xaml"), "EgPanelResourceTagTextStyle");
            const string accent = "{ThemeResource EgPanelAccentTextBrush}";
            Assert.Equal(accent, style.Elements().Single(e => e.Attribute("Property")?.Value == "Foreground").Attribute("Value")?.Value);
            Assert.Equal("CharacterEllipsis", style.Elements().Single(e => e.Attribute("Property")?.Value == "TextTrimming").Attribute("Value")?.Value);
            var measure = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/MoviePilotResourceBrowser.xaml.cs"));
            Assert.Contains("Resources[\"EgPanelResourceTagTextStyle\"]", measure);
            Assert.DoesNotContain("Resources[\"ResourceTagText\"]", measure);
            foreach (var field in new[] { "Seeders", "SizeText" })
                Assert.Equal(accent, Named(xml, "ResourceCard").Descendants().Single(node => node.Attribute("Text")?.Value == "{x:Bind " + field + "}").Attribute("Foreground")?.Value);
            var more = Named(xml, "MoreSources");
            Assert.Equal("{StaticResource EgPanelLinkButtonStyle}", (string?)more.Attribute("Style"));
            Assert.Null(more.Descendants().Single(node => (string?)node.Attribute("Text") == "{x:Bind MoreLabel, Mode=OneWay}").Attribute("Foreground"));
            foreach (var theme in UiThemes.All.Append(UiThemes.System(false)).Append(UiThemes.System(true)))
            {
                var c = theme.Colors;
                var panel = theme.IsDark ? c.Accent : c.AccentHover;
                var info = Momoka.Shell.InputControlTheme.Brushes.Single(pair => pair.Key == "EgPanelInfoTextBrush").Pick(theme);
                var risk = Momoka.Shell.InputControlTheme.Brushes.Single(pair => pair.Key == "EgPanelDangerTextBrush").Pick(theme);
                foreach (var ink in new[] { panel, c.AccentHover, c.TextDim, c.Warning, c.Text, info, risk })
                    Assert.True(ThemeColor.Contrast(ink, c.SurfaceAlt) >= 4.5, $"{theme.Id} {ink} 在规格底色上过淡");
                Assert.True(ThemeColor.Contrast(panel, c.AccentSoft) >= 4.5, $"{theme.Id} 季集文字过淡");
                Assert.True(ThemeColor.Contrast(c.TextOnAccent, c.Warning) >= 4.5, $"{theme.Id} 优惠角标文字过淡");
            }
        });
        Test("资源卡按可见规格预留换行，常见三项和重复版本不额外空出一整行", () =>
        {
            var vm = new MoviePilotResourceBrowserViewModel();
            var item = new MoviePilotResource
            {
                Title = "离线资源 S01E01",
                Resolution = "1080p",
                SeasonEpisode = "S01E01",
                VideoCodec = "H.264",
                ResourceType = "WEB-DL",
                TorrentInfo = JsonSerializer.SerializeToElement(new { })
            };
            vm.SetResults([Row(item)]);
            var normal = RowHeight(vm);
            vm.SetResults([Row(item with { Edition = "WEB-DL" })]);
            Assert.Equal(normal, RowHeight(vm));
            vm.AppendResults([Row(item with { WebSource = "平台", ReleaseGroup = "发布组", ResourceEffect = "HDR10" })]);
            Assert.True(RowHeight(vm) > normal, "三项常用规格不应与六项规格占用同样行高");
            var wide = item with
            {
                ResourceType = "WEB-DL Remux Extended",
                Resolution = "2160p 4K UHD 10bit HDR",
                VideoCodec = "Dolby Vision HEVC Main 10"
            };
            vm.SetResults([Row(wide)]);
            Assert.True(RowHeight(vm) >= normal + 24, "三条长规格在窄卡各占一行，末行不能压入底栏");
            var threeRows = RowHeight(vm);
            vm.SetResults([Row(wide with { ReleaseGroup = "特别长的发布组名称" })]);
            Assert.True(RowHeight(vm) >= threeRows + 24, "第四行长规格也要留足空间");
        });
        Test("资源卡按标签的实际显示宽度和内边距换行，省去的字段不参与计宽", () =>
        {
            var vm = new MoviePilotResourceBrowserViewModel();
            vm.SetResults([Row(new MoviePilotResource { Title = "星光", Edition = "WEB-DL DV", ResourceType = "WEB-DL",
                ResourceEffect = "DV", Labels = ["中字"], TorrentInfo = JsonSerializer.SerializeToElement(new { }) })]);
            var seen = new List<(string, bool)>();
            double Height(double labelWidth) => MoviePilotResourceBrowserViewModel.GridRowHeight(vm.UnfilteredRows, (text, plain) =>
            {
                seen.Add((text, plain));
                return plain ? labelWidth : 100;
            });
            var one = Height(94);
            Assert.True(seen.SequenceEqual([("WEB-DL DV", false), ("中字", true)]));
            Assert.Equal(one, Height(94 + WrapLayout.Slack), "换行容差应与实际布局相同");
            Assert.Equal(one + 24, Height(95), "标签本身不带边距，208 能放下，209 要换行");
        });
        Test("资源卡按实测行高给大字标题、说明、站点与换行规格留位，固定间距不放大", () =>
        {
            var item = new MoviePilotResource { Title = "短片", Resolution = "4K", Labels = ["中字"], TorrentInfo = JsonSerializer.SerializeToElement(new { }) };
            var vm = new MoviePilotResourceBrowserViewModel();
            vm.SetResults([Row(item)]);
            double Height(double label, double title, double body, double caption) =>
                MoviePilotResourceBrowserViewModel.GridRowHeight(vm.UnfilteredRows, (_, plain) => plain ? label : 100, title, body, caption);
            var compact = Height(94, 21, 18, 16);
            Assert.Equal(compact, Height(94, 18, 16, 14));
            var large = Height(94, 30, 26, 23);
            Assert.True(large > compact, "切到大字号后紧凑卡仍未增加行高");
            Assert.Equal(large + 31, Height(95, 30, 26, 23), "23 DIP 文字、4 DIP 标签内距和 4 DIP 行距");
            vm.SetResults([Row(item with { SeasonEpisode = "S01E01", RecognizedTitle = "识别片名", Description = "说明" })]);
            Assert.Equal(large + 31 + 6 + 4 * 26 + 6 + 2 * 26, Height(94, 30, 26, 23));
            vm.SetResults([Row(item with { Title = "A Very Long Release Name S01 2026 NF WEB-DL HEVC 2160p" })]);
            Assert.Equal(large + 60, Height(94, 30, 26, 23));
            Assert.Equal(compact + 42, Height(94, 21, 18, 16));
        });
        Test("360×880 的六条短资源保留全部快捷项并露出三张完整卡片", () =>
        {
            var xml = Load(sourceRoot, "MoviePilotResourceBrowser.xaml");
            var toolbar = Named(xml, "FilterToolbar");
            var badge = Named(toolbar, "ResultCountBadge");
            var padding = badge.Attribute("Padding")!.Value.Split(',').Select(System.Xml.XmlConvert.ToDouble).ToArray();
            var layout = Named(xml, "ResourceList").Descendants().Single(node => node.Name.LocalName == "UniformGridLayout");
            // search-persistent-resources，100% 缩放。图标和六项计数合宽 69，余下为排序、站点、季、分辨率和筛选。
            (double Width, double Height)[] boxes = [(69 + padding[0] + padding[2], (double)badge.Attribute("MinHeight")!),
                (110, 32), (84, 32), (72, 32), (96, 32), (84, 32)];
            WrapPlan Plan(int width) => WrapLayout.Place(boxes, width - 68, (double)toolbar.Attribute("Spacing")!,
                (double)toolbar.Attribute("RowSpacing")!);
            var vm = new MoviePilotResourceBrowserViewModel();
            vm.SetResults(Enumerable.Range(1, 6).Select(i => Row(new MoviePilotResource
            {
                Title = $"离线资源 S01E{i:00} 1080p WEB-DL",
                SiteName = "站点甲",
                Seeders = 12,
                Size = 2147483648,
                Resolution = "1080p",
                Seasons = [1],
                Episodes = [i],
                TorrentInfo = JsonSerializer.SerializeToElement(new { title = "fixture" })
            })).ToArray());
            var narrow = Plan(360);
            // 扣去系统栏、搜索区、结果标题、外边距和滚动器留白，工具栏与卡片共用 661 DIP。
            var needed = narrow.Height + 3 * RowHeight(vm) + 2 * (double)layout.Attribute("MinRowSpacing")!;
            Assert.True(needed <= 661, $"工具栏 {narrow.Rows} 行，三张完整短卡合计需要 {needed} DIP，超过 661 DIP");
            Assert.Equal(2, narrow.Rows);
            Assert.Equal(1, Plan(1040).Rows);
        });
        Test("短资源用紧凑网格，补齐详情后留足空间，筛选和排序不反复改行高", () =>
        {
            var xml = Load(sourceRoot, "MoviePilotResourceBrowser.xaml");
            var list = Named(xml, "ResourceList");
            var layout = list.Descendants().Single(node => node.Name.LocalName == "UniformGridLayout");
            Assert.Equal("{x:Bind MeasureRowHeight(ViewModel.UnfilteredRows), Mode=OneWay}", layout.Attribute("MinItemHeight")?.Value);
            var vm = new MoviePilotResourceBrowserViewModel();
            var item = new MoviePilotResource { Title = "短标题", Resolution = "1080p", TorrentInfo = JsonSerializer.SerializeToElement(new { }) };
            vm.SetResults([Row(item)]);
            var compact = RowHeight(vm);
            // 360×880 实窗：搜索栏、来源和三排快捷筛选下方，列表从 y=299 到 y=851。
            var spacing = (double)layout.Attribute("MinRowSpacing")!;
            Assert.True(compact * 3 + spacing * 2 <= 552, "在 360×880 的紧凑搜索结果中应能看到三张完整短卡");
            // 两行标题、站点、日期、规格和带 32 高按钮的底栏都要放得下。
            var card = Named(xml, "ResourceCard");
            var body = card.Elements().First(node => node.Attribute("Padding") != null);
            var title = body.Descendants().First(node => node.Name.LocalName == "WrapRow");
            var inset = int.Parse(title.Attribute("Margin")!.Value.Split(',')[1]) + int.Parse(body.Attribute("Padding")!.Value.Split(',')[3]);
            Assert.True(compact >= inset + 2 * 21 + 6 + 20 + 6 + 16 + 6 + 20 + 1 + 8 + 32, "底栏按钮不能挤占上方两行标题与规格");
            vm.SetResults([Row(item with { Labels = ["中字"], ReleaseGroup = "组" })]);
            Assert.Equal(compact, RowHeight(vm), "标签可同行时不应增加整行空白");
            var changes = 0;
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.UnfilteredRows)) changes++; };
            foreach (var detail in new[] { item with { Description = "描述" }, item with { RecognizedTitle = "识别名" },
                item with { SeasonEpisode = "S01E02" }, item with { Labels = [new string('字', 25)] }, item with { ReleaseGroup = new string('组', 21) } })
            {
                vm.AppendResults([Row(detail with { Title = "详情" })]);
                var expanded = RowHeight(vm);
                Assert.True(expanded > compact && expanded < 364, "单行规格或一项说明不应撑开全部未显示的行");
                var afterAppend = changes;
                vm.Text = "短标题";
                vm.SortIndex = 2;
                Assert.Equal(1, vm.Rows.Count);
                Assert.Equal(expanded, RowHeight(vm));
                vm.SortDescending = false;
                vm.ResetCommand.Execute(null);
                Assert.Equal(afterAppend, changes, "筛选、排序和清除不得触发整批规格重测");
                vm.SetResults([Row(item)]);
                Assert.Equal(compact, RowHeight(vm));
            }
            Assert.Equal(10, changes);
            vm.AppendResults([Row(item with { Title = "完整发布名", RecognizedTitle = "片名", SeasonEpisode = "S01E02", Description = "简介",
                Labels = ["字幕"], ReleaseGroup = "发布组", ResourceType = "WEB-DL", ResourceEffect = "HDR10" })]);
            var full = RowHeight(vm);
            Assert.True(full > compact && full < 364, "完整的常见发布名与简介不应撑出额外的空行");
            vm.AppendResults([Row(item with { Title = "六项发布名", RecognizedTitle = "片名", SeasonEpisode = "S01E03", Description = "简介",
                Labels = ["字幕"], ReleaseGroup = "发布组", ResourceType = "WEB-DL", ResourceEffect = "HDR10", WebSource = "平台", VideoCodec = "H.264" })]);
            var withExtraTags = RowHeight(vm);
            Assert.True(withExtraTags >= full, "续页不能缩短已有结果");
            vm.ResetCommand.Execute(null);
            Assert.Equal(withExtraTags, RowHeight(vm));
        });
        Test("资源筛选：实屏用例直接读按钮内容的标签，核对真实状态和取证入口", () =>
        {
            string Read(string path) => File.ReadAllText(Path.Combine(sourceRoot, path));
            const string file = "ShellNavigationProbe.ResourceContrast.cs";
            var probe = Read("src/Momoka.Shell/" + file);
            Assert.Contains("button.Content is Panel panel", probe);
            Assert.Contains("panel.Children.OfType<TextBlock>().Single().Foreground", probe);
            Assert.DoesNotContain("Descendants(button).OfType<TextBlock>().Single()", probe);
            Assert.DoesNotContain("Descendants(expander).OfType<TextBlock>().Single()", probe);
            Assert.Contains("VisualStateManager.GetVisualStateGroups(root)", probe);
            Assert.Contains("group.Name == \"CommonStates\"", probe);
            Assert.Contains("CurrentState?.Name", probe);
            Assert.Contains("Require(actual == expected", probe);
            Assert.Contains("\"checked\" or \"flyout-checked\" ? CheckedState(state) : state", probe);
            Assert.Contains("Screen(\"flyout\", state)", probe);
            Assert.Contains("Screen(\"toolbar\", state)", probe);
            Assert.Contains("ratio < 4.5", probe);
            Assert.Contains(file, Read("src/Momoka.Shell/Probes.Exclude.props"));
            Assert.Contains("ResourceFilterContrastAsync", Read("src/Momoka.Shell/ShellNavigationProbe.cs"));
            Assert.Contains("EgPanelDangerTextBrush", Read("docs/前端一致性.md"));
            Assert.Contains("AcrylicBrush acrylic => acrylic.FallbackColor", probe);
            Assert.Contains("background=acrylic-fallback", probe);
            Assert.Contains("glass.TintColor == glass.FallbackColor", probe);
            Assert.DoesNotContain("(SolidColorBrush)brush", probe);
            var guide = Read("docs/开发与验证.md");
            foreach (var marker in new[] { "search-contrast.txt", "search-contrast-", "PointerOver", "Pressed" })
            {
                Assert.Contains(marker, probe);
                Assert.Contains(marker, guide);
            }
        });
        Test("资源筛选：色板取证按主题和状态逐项核销，不能混入系统高对比度或重复取色", () =>
        {
            var probe = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.ResourceContrast.cs"));
            Assert.Contains("UiThemes.All.Select(theme => theme.Id).Append(\"light\")", probe);
            Assert.Contains("[\"PointerOver\", \"Pressed\", \"Normal\"]", probe);
            foreach (var name in new[] { "flyout", "flyout-checked", "quick", "advanced", "choice", "checked", "all", "clear", "reset" })
                Assert.Contains($"Measure(\"{name}\", state,", probe);
            Assert.Contains("MeasureColor(\"active\",", probe);
            Assert.Contains("Require(!accessibility.HighContrast", probe);
            Assert.Contains("Require(pending.Remove((id, name))", probe);
            Assert.Contains("Require(pending.Count == 0", probe);
        });
        Test("资源筛选：实屏取色的各个内容面板只有一个直接标签，图标和移除按钮不参与", () =>
        {
            var picker = Load(sourceRoot, "MoviePilotResourceFacetPicker.xaml");
            var browser = Load(sourceRoot, "MoviePilotResourceBrowser.xaml");
            var dialog = Load(sourceRoot, "MoviePilotResourceFilterDialog.xaml");
            foreach (var (button, binding) in new[]
            {
                (Named(picker, "OpenFacet"), "{x:Bind Facet.Summary, Mode=OneWay}"),
                (Named(browser, "FilterExpander"), "{x:Bind ViewModel.AdvancedSummary, Mode=OneWay}"),
                (Named(picker, "SelectChoice"), "{x:Bind Label}"),
                (Named(dialog, "SelectChoice"), "{x:Bind Label}"),
                (Named(browser, "ActiveFilterTag"), "{x:Bind FilterLabel}")
            })
            {
                var content = button.Elements().Single(node => node.Name.LocalName is "StackPanel" or "Grid");
                var label = content.Elements().Single(node => node.Name.LocalName == "TextBlock");
                Assert.Equal(binding, label.Attribute("Text")?.Value);
                Assert.True(content.Descendants().Any(node => node.Name.LocalName == "FontIcon"));
            }
            foreach (var name in new[] { "SelectAllGroup", "ClearGroup", "ResetAdvancedFilters" })
                Assert.True(!string.IsNullOrWhiteSpace(Named(dialog, name).Attribute("Content")?.Value));
        });

        Test("快捷筛选：重开前等待旧面板卸载，每次展开都核对全部选项字号与选中状态", () =>
        {
            var probe = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.SearchCards.cs"));
            var start = probe.IndexOf("async Task CheckFacetPopupAsync(", StringComparison.Ordinal);
            var end = probe.IndexOf("async Task InspectAsync(string stage", start, StringComparison.Ordinal);
            var check = probe[start..end];
            var offset = 0;
            foreach (var step in new[] { "await InspectAsync(\"checked\", true)", "await DismissAsync()", "await ExpandAsync()",
                "await InspectAsync(\"reopen\", true)", "await InspectAsync(\"clear\", false)", "await DismissAsync()",
                "drop.Focus(FocusState.Keyboard)", "flyout.Opened += OnOpened", "PatternInterface.ExpandCollapse", "await opened.Task.WaitAsync(",
                "flyout.IsOpen && panel.IsLoaded && Choices(panel).Length == total", "finally { flyout.Opened -= OnOpened; }",
                "flyout.Closed += OnClosed", "flyout.Hide()", "await closed.Task.WaitAsync(",
                "!flyout.IsOpen && !panel.IsLoaded && OpenMenuPopups().Length == 0", "finally { flyout.Closed -= OnClosed; }" })
            {
                var index = check.IndexOf(step, offset, StringComparison.Ordinal);
                Assert.True(index >= 0, step);
                offset = index + step.Length;
            }
            var inspect = probe[end..probe.IndexOf("async Task CheckScalarFiltersAsync()", end, StringComparison.Ordinal)];
            Assert.Contains("buttons.Select(button => Label(button).FontSize)", inspect);
            Assert.Contains("fonts.Any(size => Math.Abs(size - ThemeHost.CurrentProfile.FontSize) > 0.1)", inspect);
            Assert.Contains("""fonts={string.Join(",", fonts)}""", inspect);
        });

        Test("资源卡说明和定向实跑入口保持一致", () =>
        {
            string Read(string path) => File.ReadAllText(Path.Combine(sourceRoot, path));
            var guide = Read("docs/MoviePilot订阅.md");
            foreach (var text in new[] { "meta_info.subtitle", "torrent_info.description", "WEB-DL DV", "HDR10", "悬停查看原文", "收起快捷入口", "已选条件可独立滚动" })
                Assert.Contains(text, guide);
            var styles = Read("docs/前端一致性.md");
            Assert.Contains("MoviePilotResourceBrowser", styles);
            Assert.Contains("重测规格字宽与各级行高", styles);
            Assert.Contains("AccentTextFillColorPrimaryBrush", styles);
            Assert.Contains("焦点回到综合筛选", styles);
            var runner = Read("src/Momoka.Shell/ShellNavigationProbe.cs");
            Assert.Contains("? ShellProbeSections.MoviePilotResources : ShellProbeSections.Search", runner);
            var evidence = Read("docs/开发与验证.md");
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.SearchCards.cs");
            Assert.Contains("search-release-type-", probe);
            foreach (var file in new[] { "search-release-", "search-stress-", "search-grid-frame-", "search-filters-", "search-filters-frame-", "search-filters.txt", "search-exact.txt" })
            {
                Assert.Contains(file, evidence);
                Assert.Contains(file, probe);
            }
        });
        Test("资源筛选卡片：材质、站点图标与交互绑定保持", () =>
        {
            var xml = Load(sourceRoot, "MoviePilotResourceBrowser.xaml");
            var document = new XDocument(xml);
            var structure = Named(document, "ResourceList").Elements().Single(node => node.Name.LocalName == "ItemsView.ItemTemplate");
            // Only the three reviewed localization identifiers are neutral to this structural
            // baseline. Assert their targets and both resources before removing them from the clone.
            foreach (var (uid, property, chinese, english) in new[]
            {
                ("MoviePilotResourceBrowser_Localization8", "[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip", "做种人数", "Seeders"),
                ("MoviePilotResourceBrowser_Localization9", "[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip", "下载人数", "Leechers"),
                ("MoviePilotResourceBrowser_Localization10", "Text", "身份待核对", "Identity needs verification")
            })
            {
                var target = structure.Descendants().Single(node => node.Attribute(X + "Uid")?.Value == uid);
                Assert.Equal(chinese, target.Attribute(property == "Text" ? "Text" : "ToolTipService.ToolTip")?.Value);
                foreach (var (language, value) in new[] { ("zh-Hans", chinese), ("en-US", english) })
                {
                    var resources = XDocument.Load(Path.Combine(sourceRoot, "src/Momoka.Shell/Strings", language, "Resources.resw"));
                    Assert.Equal(value, resources.Root!.Elements("data").Single(entry => entry.Attribute("name")?.Value == uid + "." + property).Element("value")?.Value);
                }
                target.Attribute(X + "Uid")!.Remove();
            }
            Assert.Equal("{ThemeResource CardBackgroundFillColorDefaultBrush}", Named(xml, "ResourceCard").Attribute("Background")?.Value);
            Assert.Equal("{StaticResource EgSmallSurfaceCornerRadius}", Named(xml, "ResourceCard").Attribute("CornerRadius")?.Value);
            Assert.Equal("OnResourceInvoked", Named(xml, "ResourceList").Attribute("ItemInvoked")?.Value);
            var container = structure.Descendants().Single(node => node.Name.LocalName == "ItemContainer");
            Assert.Equal("{x:Bind CardAutomationName, Mode=OneWay}", container.Attribute("AutomationProperties.Name")?.Value);
            Assert.Equal("{x:Bind CardHint, Mode=OneWay}", container.Attribute("AutomationProperties.HelpText")?.Value);
            var siteIcon = structure.Descendants().Single(node => node.Name.LocalName == "MoviePilotSiteIcon");
            Assert.Equal("{x:Bind}", siteIcon.Attribute("Row")?.Value);
            Assert.Equal("20", siteIcon.Attribute("Width")?.Value);
            Assert.Equal("20", siteIcon.Attribute("Height")?.Value);
            Assert.Equal("{x:Bind MoreVisibility, Mode=OneWay}", Named(xml, "MoreSources").Attribute("Visibility")?.Value);
            Assert.Equal("OnMoreSources", Named(xml, "MoreSources").Attribute("Click")?.Value);
            Assert.Equal("{x:Bind OpenDetailsCommand}", Named(xml, "OpenTorrentPage").Attribute("Command")?.Value);
        });
        foreach (var width in new[] { 240d, 280d })
        {
            Test("资源筛选卡片：复用WrapLayout按有限宽度分行 width=" + width, () =>
            {
                var boxes = new[] { (Width: 76d, Height: 32d), (Width: 108d, Height: 32d), (Width: 92d, Height: 32d) };
                var plan = WrapLayout.Place(boxes, width, 8, 8);
                Assert.True(plan.Height > 32);
                for (var index = 0; index < boxes.Length; index++)
                    Assert.True(plan.Spots[index].Left >= 0 && plan.Spots[index].Left + boxes[index].Width <= width);
            });
        }
    }

    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static void CheckNativeFilterButton(string sourceRoot, XElement button, bool danger)
    {
        var name = danger ? "EgPanelDangerLinkStyle" : "EgPanelLinkButtonStyle";
        Assert.Equal("{StaticResource " + name + "}", (string?)button.Attribute("Style"));
        Assert.Null(button.Attribute("Background"));
        Assert.Null(button.Attribute("Foreground"));
        Assert.False(button.Descendants().Any(node => node.Name.LocalName == "Button.Resources"), "分组按钮必须保留原生状态");
        var styles = Load(sourceRoot, "../Theme/Styles.xaml");
        var link = Keyed(styles, "EgPanelLinkButtonStyle");
        var action = Keyed(styles, name);
        if (danger) Assert.Equal("{StaticResource EgPanelLinkButtonStyle}", (string?)action.Attribute("BasedOn"));
        Assert.Equal("{StaticResource EgDialogSecondaryButtonStyle}", (string?)link.Attribute("BasedOn"));
        Assert.Equal("{StaticResource DefaultButtonStyle}", (string?)Keyed(styles, "EgDialogSecondaryButtonStyle").Attribute("BasedOn"));
        Assert.Equal("Transparent", (string?)link.Elements().Single(e => (string?)e.Attribute("Property") == "Background").Attribute("Value"));
        var ink = danger ? "EgPanelDangerTextBrush" : "AccentTextFillColorPrimaryBrush";
        Assert.Equal("{ThemeResource " + ink + "}", (string?)action.Elements().Single(e => (string?)e.Attribute("Property") == "Foreground").Attribute("Value"));
    }

    private static XDocument Load(string sourceRoot, string file) => XDocument.Load(Path.Combine(sourceRoot, "src/Momoka.Shell/Views", file));
    private static XElement Named(XContainer xml, string name) => xml.Descendants().Single(node => node.Attribute(X + "Name")?.Value == name);
    private static XElement Keyed(XDocument xml, string key) => xml.Descendants().Single(node => node.Attribute(X + "Key")?.Value == key);
    private static MoviePilotResourceChoice Choice(IEnumerable<MoviePilotResourceChoice> cards, string value) => cards.Single(card => card.Value == value);
    // 固定文字宽度只验证换行和换批规则，实际字体在 search 探针上验证。
    private static double RowHeight(MoviePilotResourceBrowserViewModel browser) =>
        MoviePilotResourceBrowserViewModel.GridRowHeight(browser.UnfilteredRows,
            (text, _) => text.Sum(c => char.IsAscii(c) ? 7 : 12));

    private static string Titles(MoviePilotResourceBrowserViewModel vm) => string.Join(',', vm.Rows.Select(row => row.Title));
    private static MoviePilotResourceBrowserViewModel Browser()
    {
        var vm = new MoviePilotResourceBrowserViewModel();
        vm.SetResults(Resources().Select(Row));
        return vm;
    }
    private static MoviePilotResourceRow Row(MoviePilotResource resource) => new(resource, _ => Task.CompletedTask);
    private static MoviePilotResource Season(string title, string seasonEpisode, int season) => new()
    {
        Title = title,
        SeasonEpisode = seasonEpisode,
        Seasons = [season],
        Episodes = [1],
        Size = 10,
        TorrentInfo = JsonSerializer.SerializeToElement(new { title = "anonymous" })
    };
    private static MoviePilotResource[] Resources()
    {
        var now = DateTimeOffset.Now;
        var first = new MoviePilotResource
        {
            Title = "Chinese",
            Description = "1080p",
            SiteName = "A",
            Resolution = "1080p",
            VideoCodec = "H264",
            Edition = "WEB-DL",
            ReleaseGroup = "GROUP",
            WebSource = "Netflix",
            Promotion = "普通",
            Labels = ["中字"],
            Seasons = [1],
            Episodes = [1],
            Size = 10,
            Seeders = 10,
            PublishedAt = now.AddHours(-1),
            TorrentInfo = JsonSerializer.SerializeToElement(new { title = "anonymous" })
        };
        return [first, first with { Title = "Effects", SiteName = "B", Labels = ["特效"], Episodes = [2], Size = 20, Seeders = 0, PublishedAt = now.AddDays(-2),
                VideoCodec = "H265", Edition = "BluRay", ReleaseGroup = "OTHER", WebSource = "AMZN", Promotion = "50%" },
            first with { Title = "Dual", SiteName = "A", Description = "2160p", Resolution = "2160p", Labels = ["中字", "特效"], Episodes = [2],
                Size = 30, PublishedAt = now.AddDays(-100) },
            first with { Title = "Voice", Description = "片名含中字不代表字幕 1080p", SiteName = "C", Labels = ["国语"], Seasons = [2], Episodes = [3],
                Size = 40, HitAndRun = true, WebSource = "AMZN" }];
    }
}
