using Microsoft.UI.Xaml;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class FilterValuesTests
{
    internal static void Register()
    {
        RegisterCompact();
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
        Test("筛选探针：每个主题从年份按钮重开并在截图后核对同一弹层、勾选和缓存", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            var probe = File.ReadAllText(Path.Combine(root!.FullName, "src/Momoka.Shell/ShellNavigationProbe.FilterValues.cs"));
            var themes = probe.Split("foreach (var theme in UiThemes.All)", StringSplitOptions.None)[1];
            var hide = themes.IndexOf("flyout.Hide();", StringComparison.Ordinal);
            var apply = themes.IndexOf("ThemeHost.Apply(theme.Id);", StringComparison.Ordinal);
            var open = themes.IndexOf("await OpenValuesAsync();", StringComparison.Ordinal);
            Assert.True(hide >= 0 && hide < apply && apply < open);
            Assert.Contains("!flyout.IsOpen && !row.IsOpen", themes[hide..apply]);
            Assert.Contains("Invoke(button);", probe);
            Assert.Contains("RequirePanelCheck(options[0], NativePanelContrast);", themes);
            Assert.DoesNotContain("ThemeHost.ToColor(theme.Colors.AccentSoft)", themes);
            var disabled = themes.IndexOf("transparencyEnabled: false", StringComparison.Ordinal);
            var reopen = themes.IndexOf("await OpenValuesAsync();", disabled, StringComparison.Ordinal);
            Assert.True(disabled > 0 && reopen > disabled && themes.IndexOf("presenter.Background", reopen, StringComparison.Ordinal) > reopen);
            Assert.Contains("AlwaysUseFallback: true", themes);
            Assert.Contains("options[0].IsChecked == true", themes);
            Assert.Contains("reads == 1 && changes == before + 1", themes);
            Assert.Contains("PopupContaining(surface)", probe);
            Assert.Contains("flyout.IsOpen && row.IsOpen && surface.IsLoaded", probe);
            Assert.Contains("ReferenceEquals(popup, PopupContaining(surface).Single())", probe);
            Assert.DoesNotContain("OpenMenuPopups()", probe);
        });
        Test("筛选取证：先卸下上一页，逐次核实换肤后的年份入口和同层打开状态", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            Assert.NotNull(root);
            var shell = Path.Combine(root!.FullName, "src/Momoka.Shell");
            var jellyfin = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.JellyfinFilterPanel.cs"));
            var retire = jellyfin.IndexOf("ClearAndRemoveProbeFrame(frame", StringComparison.Ordinal);
            var emby = jellyfin.IndexOf("await FilterValuesAsync();", StringComparison.Ordinal);
            Assert.True(retire >= 0 && retire < emby, "Jellyfin 片库还在接收焦点和窗口变化时就打开了独立的 Emby 筛选");
            var probe = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.FilterValues.cs"));
            Assert.Contains("ThemeHost.Capture()", probe);
            Assert.Contains("ThemeHost.Register(panel)", probe);
            Assert.Contains("!surface.IsLoaded", probe);
            var focus = probe.IndexOf("button.Focus(FocusState.Programmatic)", StringComparison.Ordinal);
            var invoke = probe.IndexOf("Invoke(button);", StringComparison.Ordinal);
            Assert.True(focus >= 0 && focus < invoke);
            var settled = probe.IndexOf("await LayoutFilterAsync(\"展开表面\", surface);", StringComparison.Ordinal);
            var owner = probe.IndexOf("PopupContaining(surface)", StringComparison.Ordinal);
            Assert.True(settled >= 0 && owner > settled);
            Assert.Contains("flyout.IsOpen && row.IsOpen && surface.IsLoaded && surface.ActualHeight > 0", probe[settled..owner]);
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

    internal static void RegisterCompact()
    {
        Test("Jellyfin 紧凑筛选：胶囊互斥、已选计数、清除全部与组距", () =>
        {
            var selection = new ItemFilters();
            var owner = new FilterPanelViewModel();
            var changes = 0;
            owner.Changed += (_, _) => changes++;
            var fields = JellyfinLibrary.FilterFields(null, LibrarySection.Items);
            owner.Open(selection, "mixed", new Version(10, 10, 11),
                (_, _) => Task.FromResult<IReadOnlyList<FilterValue>>([new FilterValue("g1", "动画")]),
                MediaServerKind.Jellyfin, fields);

            Assert.True(owner.Compact, "compact");
            Assert.Equal("播放状态,类型,视频类型,功能", string.Join(',', owner.RowLabels));
            Assert.Equal("已选 0 项", owner.SelectedCountText);
            Assert.False(owner.ClearCommand.CanExecute(null), "cannot clear when blank");

            var status = owner.Rows.OfType<FilterChecksRow>().First();
            Assert.True(status.Compact, "status compact");
            Assert.Equal(Visibility.Collapsed, status.CheckBoxVisibility);
            Assert.Equal(Visibility.Visible, status.PillVisibility);
            Assert.False(status.Divider);
            Assert.Equal(new Thickness(0), status.RowMargin);
            Assert.Equal(36, status.ControlHeight);
            var second = owner.Rows[1];
            Assert.True(second.Divider, "second row spacing");
            Assert.Equal(new Thickness(0, 16, 0, 0), second.RowMargin);

            var unplayed = status.Values.Single(check => check.Label == "未播放");
            var played = status.Values.Single(check => check.Label == "已播放");
            unplayed.IsChecked = true;
            Assert.Equal("unplayed", string.Join(',', selection.Toggles));
            Assert.Equal("已选 1 项", owner.SelectedCountText);
            Assert.True(owner.ClearCommand.CanExecute(null), "can clear after unplayed");
            Assert.Equal(1, changes);

            played.IsChecked = true;
            Assert.Equal("played", string.Join(',', selection.Toggles));
            Assert.False(unplayed.IsChecked);
            Assert.True(played.IsChecked, "played stays checked");
            Assert.Equal("已选 1 项", owner.SelectedCountText);
            Assert.Equal(2, changes);

            owner.ClearCommand.Execute(null);
            Assert.True(selection.IsBlank, "selection blank after clear");
            Assert.Equal("已选 0 项", owner.SelectedCountText);
            Assert.Equal("全部内容", owner.Summary);
            Assert.False(owner.Rows.OfType<FilterChecksRow>().First().Values.Any(check => check.IsChecked), "checks reset");
            Assert.False(owner.ClearCommand.CanExecute(null), "cannot clear after clear");
            Assert.Equal(3, changes);
        });

        Test("Jellyfin 类型值浮层：双列网格参数、GUID 写回/显示名/全选清空与未提供已选值保留", () =>
        {
            var selection = new ItemFilters();
            selection.SetValue(EmbyFilterBy.Keys.GenreIds, "g1", true, "动画");
            selection.SetValue(EmbyFilterBy.Keys.GenreIds, "g9", true, "已停用");
            var owner = new FilterPanelViewModel();
            var changes = 0;
            owner.Changed += (_, _) => changes++;
            owner.Open(selection, "mixed", new Version(10, 10, 11),
                (_, _) => Task.FromResult<IReadOnlyList<FilterValue>>(
                    [new FilterValue("g2", "动作"), new FilterValue("g1", "动画")]),
                MediaServerKind.Jellyfin, JellyfinLibrary.FilterFields(null, LibrarySection.Items));

            var row = owner.Rows.OfType<FilterValuesRow>().Single(value => value.Field.ListKey == EmbyFilterBy.Keys.GenreIds);
            Assert.True(row.UsesGrid);
            Assert.Equal(Visibility.Collapsed, row.SingleColumnVisibility);
            Assert.Equal(Visibility.Visible, row.GridVisibility);
            Assert.Equal(36, row.PickerHeight);
            Assert.Equal(36, row.SelectAllHeight);
            Assert.Equal(316, row.ScrollMaxHeight);
            Assert.Equal("已选 2 项", row.Summary);

            row.IsOpen = true;
            Assert.Equal("动作= g2|动画= g1|已停用= g9".Replace(" ", ""),
                string.Join('|', row.Values.Select(check => $"{check.Label}={check.Value}")));
            Assert.Equal("False,True,True", string.Join(',', row.Values.Select(check => check.IsChecked)));
            Assert.Equal(0, changes);

            row.Values.Single(check => check.Value == "g2").IsChecked = true;
            Assert.Equal("g1,g9,g2", string.Join(',', selection.ListGenreIds));
            Assert.Equal("动画,已停用,动作", string.Join(',', selection.ListGenreIds.Select(id => selection.DisplayValue(EmbyFilterBy.Keys.GenreIds, id))));
            Assert.Equal("已选 3 项", row.Summary);
            Assert.Equal("已选 3 项", owner.SelectedCountText);
            Assert.Equal(1, changes);

            row.SelectAll();
            Assert.Equal(0, selection.ListGenreIds.Count);
            Assert.Equal(0, selection.ListGenreNames.Count);
            Assert.True(selection.IsBlank);
            Assert.True(row.Values.All(check => !check.IsChecked));
            Assert.Equal("全部", row.Summary);
            Assert.Equal("已选 0 项", owner.SelectedCountText);
            Assert.Equal(2, changes);
            row.SelectAll();
            Assert.Equal(2, changes, "不限时全选不能重复通知");
        });

        Test("Emby 筛选面板：保持单列值列表与项高，行距与 Jellyfin 同一档，不走 Jellyfin 紧凑版式", () =>
        {
            var selection = new ItemFilters();
            var owner = new FilterPanelViewModel();
            owner.Open(selection, "movies", new Version(4, 10, 1),
                (_, _) => Task.FromResult<IReadOnlyList<FilterValue>>([FilterValue.Named("动画")]),
                MediaServerKind.Emby);
            Assert.False(owner.Compact);
            var rows = owner.Rows;
            Assert.True(rows.Count > 1);
            Assert.False(rows[0].Compact);
            Assert.False(rows[0].Divider);
            Assert.Equal(new Thickness(0), rows[0].RowMargin);
            Assert.Equal(32, rows[0].ControlHeight);
            Assert.True(rows[1].Divider);
            Assert.Equal(new Thickness(0, 16, 0, 0), rows[1].RowMargin);

            var legacyChecks = new FilterChecksRow(
                JellyfinLibrary.AllFields.First(field => field.Kind == FilterKind.Checks),
                null, selection, () => { }, compact: false, divider: false);
            Assert.False(legacyChecks.Compact);
            Assert.Equal(Visibility.Visible, legacyChecks.CheckBoxVisibility);
            Assert.Equal(Visibility.Collapsed, legacyChecks.PillVisibility);

            var values = rows.OfType<FilterValuesRow>().First();
            Assert.False(values.UsesGrid);
            Assert.Equal(Visibility.Visible, values.SingleColumnVisibility);
            Assert.Equal(Visibility.Collapsed, values.GridVisibility);
            Assert.Equal(32, values.PickerHeight);
            Assert.Equal(32, values.SelectAllHeight);
            Assert.Equal(320, values.ScrollMaxHeight);
        });
    }

}
