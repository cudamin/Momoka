using Momoka.Emby;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class FilterValuesTests
{
    internal static void Register()
    {
        Test("筛选探针：每次布局标记阶段和实际几何，失败也保存弹层状态", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            Assert.NotNull(root);
            var probe = File.ReadAllText(Path.Combine(root!.FullName, "src/Momoka.Shell/ShellNavigationProbe.FilterValues.cs"));
            foreach (var stage in new[] { "调整窗口后", "面板容器就绪", "年份入口可见", "展开表面", "勾选后", "滚到底后", "主题切换后", "全选后" })
                Assert.Contains("LayoutFilterAsync(\"" + stage + "\"", probe);
            foreach (var field in new[] { "element=", "root=", "holder=", "surface=", "flyout=", "rowOpen=", "popups=" })
                Assert.Contains(field, probe);
            Assert.Contains("catch (TimeoutException error)", probe);
            Assert.Contains("filter-values-layout-observations.txt", probe);
            Assert.Contains("await ScrollProbeAsync(scroll, scroll.ScrollableHeight)", probe);
            Assert.DoesNotContain("scroll.ChangeView(null, double.MaxValue", probe);
            Assert.Equal(1, probe.Split("await LayoutAsync(", StringSplitOptions.None).Length - 1);
        });
        Test("筛选全选：只清当前字段、刷新复选且仅通知一次", () =>
        {
            var selection = new ItemFilters();
            selection.Years.AddRange(["2024", "1999"]);
            selection.Genres.Add("动画");
            var owner = new FilterPanelViewModel();
            var changes = 0;
            owner.Changed += (_, _) => changes++;
            owner.Open(selection, "mixed", new Version(4, 10, 1),
                (_, _) => Task.FromResult<IReadOnlyList<FilterValue>>([FilterValue.Named("2026"), FilterValue.Named("2024")]));
            var row = owner.Rows.OfType<FilterValuesRow>().Single(value => value.Field.ListKey == EmbyFilterBy.Keys.Years);
            row.IsOpen = true;
            Assert.Equal("2026,2024,1999", string.Join(',', row.Values.Select(value => value.Label)));
            Assert.Equal(2, row.Values.Count(value => value.IsChecked));
            row.SelectAll();
            Assert.Equal(0, selection.Years.Count);
            Assert.Equal("动画", selection.Genres.Single());
            Assert.True(row.Values.All(value => !value.IsChecked));
            Assert.Equal("全部", row.Summary);
            Assert.Equal(1, changes);
            row.SelectAll();
            Assert.Equal(1, changes, "不限时全选不能重复查询");
            row.Values[0].IsChecked = true;
            Assert.Equal("2026", selection.Years.Single());
            Assert.Equal(2, changes);
        });
        Test("筛选展开：缓存重开保留已选值且不重复读取", () =>
        {
            var selection = new ItemFilters();
            var owner = new FilterPanelViewModel();
            var reads = 0;
            owner.Open(selection, "mixed", new Version(4, 10, 1), (_, _) =>
            {
                reads++;
                return Task.FromResult<IReadOnlyList<FilterValue>>([FilterValue.Named("2026"), FilterValue.Named("2025")]);
            });
            var row = owner.Rows.OfType<FilterValuesRow>().Single(value => value.Field.ListKey == EmbyFilterBy.Keys.Years);
            row.IsOpen = true;
            row.Values[1].IsChecked = true;
            row.IsOpen = false;
            row.IsOpen = true;
            Assert.Equal(1, reads);
            Assert.Equal("2025", selection.Years.Single());
            Assert.True(row.Values[1].IsChecked);
        });
        Test("筛选读取失败：仍能清除旧年份且重开可以重试", () =>
        {
            var selection = new ItemFilters();
            selection.Years.Add("1999");
            var owner = new FilterPanelViewModel();
            var reads = 0;
            owner.Open(selection, "mixed", new Version(4, 10, 1), (_, _) =>
                ++reads == 1 ? Task.FromException<IReadOnlyList<FilterValue>>(new InvalidOperationException("离线失败"))
                    : Task.FromResult<IReadOnlyList<FilterValue>>([FilterValue.Named("2026")]));
            var row = owner.Rows.OfType<FilterValuesRow>().Single(value => value.Field.ListKey == EmbyFilterBy.Keys.Years);
            row.IsOpen = true;
            Assert.Equal(0, row.Values.Count);
            Assert.True(row.Note.Length > 0);
            row.SelectAll();
            Assert.Equal(0, selection.Years.Count);
            row.IsOpen = false;
            row.IsOpen = true;
            Assert.Equal(2, reads);
            Assert.Equal("2026", row.Values.Single().Label);
            Assert.Equal("", row.Note);
        });
        Test("筛选带 id 的类型：旧名称存档按清单补齐后按 GenreIds 发送，勾选取服务器 id（审计 D4）", () =>
        {
            var selection = new ItemFilters { Genres = ["动画"] };
            var owner = new FilterPanelViewModel();
            owner.Open(selection, EmbySortPreset.Movie, new Version(4, 10, 3), (_, _) => Task.FromResult<IReadOnlyList<FilterValue>>(
                [new FilterValue("g1", "动画"), new FilterValue("g2", "科幻")]));
            var row = owner.Rows.OfType<FilterValuesRow>().Single(value => value.Field.ListKey == EmbyFilterBy.Keys.Genres);
            row.IsOpen = true;

            // 打开一次就按服务器清单补齐旧存档的 id，已选项照旧勾着。
            Assert.Equal("动画,科幻", string.Join(',', row.Values.Select(value => value.Label)));
            Assert.True(row.Values[0].IsChecked && !row.Values[1].IsChecked);
            Assert.Contains("GenreIds=g1", new ItemQuery { Filters = selection }.ToQueryString());

            // 再勾一项：名称与 id 同下标走，线上发 GenreIds 逗号表，不发名称键。
            row.Values[1].IsChecked = true;
            var wire = new ItemQuery { Filters = selection }.ToQueryString();
            Assert.Equal("动画,科幻", string.Join(',', selection.Genres));
            Assert.Equal("g1,g2", string.Join(',', selection.GenreIds));
            Assert.Contains("GenreIds=g1%2Cg2", wire);
            Assert.DoesNotContain("Genres=", wire);
            Assert.Equal("已选 2 项", row.Summary);

            // 取消一项：名称和 id 一起移除，只剩的那一项仍带自己的 id。
            row.Values[0].IsChecked = false;
            Assert.Equal("科幻", string.Join(',', selection.Genres));
            Assert.Equal("g2", string.Join(',', selection.GenreIds));
            Assert.Contains("GenreIds=g2", new ItemQuery { Filters = selection }.ToQueryString());
            Assert.Equal("已选 1 项", row.Summary);
        });
    }

}
