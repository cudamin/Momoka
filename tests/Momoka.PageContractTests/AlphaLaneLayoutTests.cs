using System.Xml.Linq;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 字母跳转条与网格右缘（2026-12-10 用户令「这个侧边筛选栏不要压在封面上，给它留空位」）。
/// <para>
/// 栏仍照网页端 <c>alphaPicker-fixed</c> 那样浮在结果区右缘、不占列 —— 用户要的次序是「封面 → 栏 →
/// 滚动条」，滚动条留在最右边。栏显示时卡片墙让出「左空档 10 + 栏宽 28 + 右空档 10」整条，两侧等宽；网格
/// 取整留下的尾差由栏杆在让位带里平移平分（2026-12-24 用户令「选择栏两边太宽了，特别是右边宽过头了，
/// 改成两边空位对齐」）。
/// </para>
/// <para>
/// 这里钉住接线：栏不在任何列里、留白和让位由页面提供；真屏上的坐标（最右一张封面
/// 停在栏左沿之前）由自检「媒体库视图与字母条」与探针 <c>AlphaClearance</c> 量活的控件证明。
/// </para>
/// </summary>
internal static class AlphaLaneLayoutTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Register()
    {
        Test("首字改选与重建只保留当前文字反馈，不接管模板变换或改动整条样式", () =>
        {
            var code = Read("src/Momoka.Shell/Views/AlphaBar.xaml.cs");
            Assert.DoesNotContain("label.RenderTransform =", code);
            var select = code.Split("public void SetCurrent(string? letter)")[1].Split("private void OnSizeChanged")[0];
            Assert.DoesNotContain("ApplyButtonStyles();", select);
            Assert.Contains("StopPulse();", select);
            Assert.Contains("GlyphPulse.Play(label)", select);
            Assert.Contains("GlyphPulse.Stop(", code);
            Assert.True(code.IndexOf("StopPulse();", StringComparison.Ordinal) < code.IndexOf("Letters.Children.Clear();", StringComparison.Ordinal));
            var check = Read("src/Momoka.Shell/ShellNavigationProbe.LibraryBrowse.cs");
            Assert.Contains("library-alpha-peak-screen.png", check);
            Assert.Contains("GlyphPulse.CurrentBoard(", check);
            Assert.Contains("ReferenceEquals(", check);
        });
        Test("首字栏高度变化只增删尾部，真实缩窗探针检查焦点、停靠与选中恢复", () =>
        {
            var code = Read("src/Momoka.Shell/Views/AlphaBar.xaml.cs");
            var resize = code.Split("private void UpdateState()")[1].Split("private void OnLetterKeyDown")[0];
            Assert.DoesNotContain("Build();", resize);
            Assert.DoesNotContain("_currentLetter = null", resize);
            Assert.Contains("Letters.Children.RemoveAt(", resize);
            Assert.Contains("FocusState.Unfocused", resize);
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.LibraryBrowse.cs");
            Assert.Contains("library-alpha-trim-screen.png", probe);
            Assert.Contains("library-alpha-restored-screen.png", probe);
            var firstFocus = probe.Split("var button = Letter(\"八\");")[1].Split("button.Focus(FocusState.Keyboard)")[0];
            Assert.Contains("ClickLetter(\"八\");", firstFocus);
            Assert.Contains("&& button.IsTabStop", firstFocus);
            Assert.Contains("CheckAlphaFocus(4, button, button, \"八\")", probe);
            Assert.Contains("CheckAlphaFocus(4, edge, edge, \"红\")", probe);
            Assert.Contains("CheckAlphaFocus(alphaPrefixes.Length, sort, edge, \"红\")", probe);
        });

        Test("集页同列扩窗时封面变宽，三列换四列后重新填满格子", () =>
        {
            var target = LibraryCardMetrics.Width(LibraryView.Poster, LibraryCardSize.Default, LibrarySection.Episodes);
            Assert.Equal(300, target);
            // 沉浸夹具仅一集，没有字母栏。左边距 20，右侧滚动条车道 20。
            (int Columns, int Cell) Fit(int window, int previous) => LibraryCardMetrics.FitWall(
                window - 20 - 20, target, LibraryCardMetrics.ColumnSpacing, previous);
            var at920 = Fit(920, 1);
            var at1100 = Fit(1100, at920.Columns);
            var at1280 = Fit(1280, at1100.Columns);
            Assert.Equal((3, 282), at920);
            Assert.Equal((3, 342), at1100);
            Assert.Equal((4, 298), at1280);
            Assert.True(at1100.Cell > at920.Cell + 20);
            Assert.False(at1280.Cell > at1100.Cell + 20, "旧探针在正确加列后也会等到超时");
            Assert.Equal(3, Fit(1145, 3).Columns);
            Assert.Equal(4, Fit(1146, 3).Columns);
            Assert.Equal(4, Fit(1115, 4).Columns);
            Assert.Equal(3, Fit(1114, 4).Columns);

            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.LibraryBrowse.cs");
            Assert.Contains("MeasureEpisodeGridAsync(page, 920, 3)", probe);
            Assert.Contains("MeasureEpisodeGridAsync(page, 1100, 3)", probe);
            Assert.Contains("MeasureEpisodeGridAsync(page, 1280, 4)", probe);
            Assert.Contains("at1100.Model > at920.Model + 20 && at1100.Card > at920.Card + 20", probe);
            Assert.Contains("at1280.Model < at1100.Model - 20 && at1280.Card < at1100.Card - 20", probe);
            Assert.DoesNotContain("> at1100.Card + 20", probe);
            Assert.Contains("model.GridColumns == columns && layout.MaximumRowsOrColumns == columns", probe);
            Assert.Contains("Math.Abs(live.Cell - fit.Cell) <= 1 && Math.Abs(live.Card - live.Cell) <= 1", probe);
        });

        Test("字母条浮在右缘不占列：网格与滚动器仍铺满结果区，滚动条留在最右边", () =>
        {
            var layout = ResultLayout();

            // 结果区只有行、没有列：栏一旦搬进某一列，滚动器就跟着变窄，滚动条跑到栏左边去。
            Assert.True(!layout.Elements().Any(element => element.Name.LocalName == "Grid.ColumnDefinitions"),
                "结果区不该有列定义");

            var alpha = layout.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "Alpha");
            Assert.Null(alpha.Attribute("Grid.Column"));
            // 右空档 10：栏杆自己还有 2 的右边距（AlphaBar.xaml 的 Rail Margin），栏外边距 8 合上去才是 10。
            // 2026-12-24 用户令「两边空档收窄对齐」把从前的 16（右空档 18）与商店页边距 25／35 一起收掉了。
            Assert.Equal(8d, Right((string?)alpha.Attribute("Margin")));

            // 网格住在这层最外面的滚动器里，它自己不能被限定到某一列，否则右侧那条滚动条就离开窗口边。
            var table = layout.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "TableScroll");
            Assert.Null(table.Attribute("Grid.Column"));
            Assert.Null(table.Attribute("Grid.ColumnSpan"));
        });

        Test("网格右缘按字母栏显隐让位，收起回到当前页面留白", () =>
        {
            var source = Read("src/Momoka.Shell/Views/LibraryPage.xaml.cs");
            var layout = Read("src/Momoka.Shell/Views/AlphaLaneLayout.cs");

            // 卡片墙让位固定为整条 左空档 10 + 栏宽 28 + 右空档 10 = 48，不再由栏的外边距与商店页边距推出来。
            // 常量与计算放进无 UI 的 AlphaLaneLayout（LibraryPage 类型族卡在冻结基线 3882 行，不能再堆）。
            Assert.Contains("public const double RailWidth = 28;", layout);
            Assert.Contains("public const double Gap = 10;", layout);
            Assert.Contains("public const double Reserve = Gap + RailWidth + Gap;", layout);
            Assert.Contains("var right = shown ? AlphaLaneLayout.Reserve : _storeInset ?? _lanePadding.Right;", source);
            Assert.DoesNotContain("Alpha.Margin.Right + Alpha.RailRightInset + AlphaReserve", source);
            Assert.Contains("_lanePadding = CardWall.Padding;", source);
            Assert.Contains("CardWall.Padding = wanted;", source);
            // 改了内边距要当场重算格宽（滚动器宽度没变，SizeChanged 不会替它发通知）。
            Assert.Contains("TableScroll.ActualWidth - CardWall.Padding.Right", source);
            Assert.Contains("RefreshWallMetrics();", source);
            // 三个入口都要接上：栏显隐、Attach 收尾（连同这一列的字）、栏自己太矮收起／恢复。
            Assert.Contains("if (e.PropertyName == nameof(LibraryViewModel.AlphaVisibility)) ApplyAlphaResize();", source);
            Assert.Contains("ApplyAlphaResize();\n        Alpha.SetLetters(ViewModel.AlphaLetters);", source);
            Assert.Contains("Alpha.SizeChanged += (_, _) => ApplyAlphaResize();", source);
        });

        Test("栏太矮整条收起时不留空档：网格认的是栏真画出来没有", () =>
        {
            var source = Read("src/Momoka.Shell/Views/LibraryPage.xaml.cs");
            Assert.Contains("ViewModel.AlphaVisibility == Visibility.Visible && Alpha.Drawn", source);
            // 量的是栏杆，不是那个撑满整行的透明外壳 —— 外壳原点在结果区左端，会量出一个假的负数。
            // 两端都要：左沿算「压没压到封面」，右沿算「栏到自己那条空档有多宽」。
            Assert.Contains("var (left, railRight) = Alpha.RailBounds(this);", source);
            Assert.Contains("var rightGap = outer - railRight;", source);

            var bar = Read("src/Momoka.Shell/Views/AlphaBar.xaml.cs");
            Assert.Contains("internal bool Drawn => Root.Visibility == Visibility.Visible && Rail.Visibility == Visibility.Visible;", bar);
            Assert.Contains("internal (double Left, double Right) RailBounds(FrameworkElement ancestor)", bar);
            Assert.Contains("Rail.TransformToVisual(ancestor).TransformPoint", bar);
        });

        Test("字母栏两侧空档统一 10：栏外边距 8 加栏杆自带的 2，不再跟随商店页边距", () =>
        {
            var bar = XDocument.Load(Path.Combine(RepositoryRoot(), "src/Momoka.Shell/Views/AlphaBar.xaml"));
            var rail = bar.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "Rail");
            Assert.Equal(2d, Right((string?)rail.Attribute("Margin")));
            Assert.Equal(8d, Right((string?)ResultLayout().Descendants()
                .Single(element => (string?)element.Attribute(X + "Name") == "Alpha").Attribute("Margin")));

            var source = Read("src/Momoka.Shell/Views/LibraryPage.xaml.cs");
            var layout = Read("src/Momoka.Shell/Views/AlphaLaneLayout.cs");
            Assert.Contains("return Gap - railInset + slack / 2;", layout);
            Assert.Contains("AlphaLaneLayout.RailRight(", source);
            Assert.Contains("Alpha.RailRightInset)", source);
            Assert.DoesNotContain("alphaInset - Alpha.RailRightInset", source);
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.LibraryDiscoveryFilters.cs");
            Assert.Contains("lane.LeftGap, lane.RightGap", probe);
            Assert.Contains("Math.Abs(lane.LeftGap - lane.RightGap) <= 1", probe);
            var selfCheck = Read("src/Momoka.Shell/ShellSelfCheck.Pages.cs");
            Assert.Contains("clearance.LeftGap:0.#} / {clearance.RightGap:0.#", selfCheck);
            Assert.Contains("Math.Abs(clearance.LeftGap - clearance.RightGap) <= 1", selfCheck);
        });

        Test("字母栏两侧空档按网格取整尾差平分对齐，网格与表格都接上", () =>
        {
            // 2026-12-24 用户令「选择栏两边太宽了，特别是右边宽过头了，改成两边空位对齐」：只有名义 10／10
            // 不够 —— FitWall 向下取整会在最右一列后面留下尾差，栏杆必须在这条 48 的让位带里平移半个尾差，
            // 左右才严格等宽。文件夹页整行居中，尾差已各分一半，只需再挪四分之一。
            var source = Read("src/Momoka.Shell/Views/LibraryPage.xaml.cs");
            var layout = Read("src/Momoka.Shell/Views/AlphaLaneLayout.cs");
            Assert.Contains("private void ApplyAlphaAlignment()", source);
            Assert.Contains("var used = columns * cell + (columns - 1) * LibraryCardMetrics.ColumnSpacing;", layout);
            Assert.Contains("else if (section == LibrarySection.Folders)", layout);
            Assert.Contains("slack /= 2;", layout);
            Assert.Contains("return Gap - railInset + slack / 2;", layout);
            Assert.Contains("Alpha.Margin = new Thickness(0, _alphaMargin.Top, right, _alphaMargin.Bottom);", source);
            // 窗口宽度变化（滚动器 SizeChanged → RefreshWallMetrics）与栏显隐／视图切换（ApplyAlphaResize）都要重摆。
            var refresh = source.IndexOf("private void RefreshWallMetrics()", StringComparison.Ordinal);
            var refreshBody = source[refresh..source.IndexOf("private void RebuildWall()", StringComparison.Ordinal)];
            Assert.Contains("ResizeGrid(width)", refreshBody);
            Assert.Contains("ApplyAlphaAlignment();", refreshBody);
            var resize = source.IndexOf("private void ApplyAlphaResize()", StringComparison.Ordinal);
            var resizeBody = source[resize..source.IndexOf("private void ApplyAlphaAlignment()", StringComparison.Ordinal)];
            Assert.Contains("ApplyAlphaAlignment();", resizeBody);
            // ApplyResultInsets 不再按商店页边距设栏的外边距。
            Assert.DoesNotContain("Alpha.Margin = inset is double", source);
        });

        Test("字母条照网页端：纯字无底板，写哪几个字由服务器给", () =>
        {
            // 2026-12-10 用户令「emby库的侧边筛选栏要和网页端一致」，给的是网页端那一列的中文首字。
            // 网页端 alphaPicker 没有底板也没有边框（字直接落在页面上，右边就是滚动条），所以这里
            // 钉住「透明」这一条：再填回 EgSurface 就成了自己发明的胶囊，不是网页端。
            var bar = XDocument.Load(Path.Combine(RepositoryRoot(), "src/Momoka.Shell/Views/AlphaBar.xaml"));
            var rail = bar.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "Rail");
            Assert.Equal("Transparent", (string?)rail.Attribute("Background"));
            Assert.Null(rail.Attribute("BorderBrush"));
            Assert.Null(rail.Attribute("BorderThickness"));

            // 字表不是写死的：控制接受外部给的列表，默认仍是 #、A…Z（Plex／Jellyfin／飞牛与没问到的时候）。
            var code = Read("src/Momoka.Shell/Views/AlphaBar.xaml.cs");
            Assert.Contains("public void SetLetters(IReadOnlyList<string>? letters)", code);
            Assert.Contains("private static readonly string[] DefaultAlphabet = [\"#\", \"A\"", code);

            // 上限 27 格、放不下就裁、不缩不滚 —— 三条都对着 alphapicker.js 的原文：
            // `setPrefixes` 第一句 `27 < prefixes.length && (prefixes.length = 27)`；竖排那一行的
            // `hiddenScrollY` 把纵向滚动关掉（2026-12-11 用户实测「网页端滚不了」）。上一版既压过字号
            // 又套过可滚的 ScrollViewer，都是望文生义：类名里有 scrollY 不等于滚得动。
            var letters = bar.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "Letters");
            Assert.Equal("StackPanel", letters.Name.LocalName);
            // 垂直居中：网页端 `.alphaPicker-fixed` 的 `justify-content:center`（2026-12-11 用户令）。
            Assert.Equal("Center", (string?)letters.Attribute("VerticalAlignment"));
            Assert.True(bar.Descendants().All(element => element.Name.LocalName != "ScrollViewer"),
                "这一列不该再有滚动器：网页端 hiddenScrollY 下滚不动，我们也不滚");

            Assert.Contains("private const int MaxRows = 27;", code);
            Assert.Contains("if (next.Count > MaxRows) next = [.. next.Take(MaxRows)];", code);
            Assert.Contains("private const double MinStripHeight = 3 * RowHeight;", code);
            Assert.Contains("_shown = [.. _letters.Take(capacity)];", code);

            // 这一列的内容由视图模型决定（Emby 上是 /Items/Prefixes 的首字），页面只负责转交。
            var viewModel = Read("src/Momoka.Shell/ViewModels/LibraryViewModel.cs");
            Assert.Contains("public IReadOnlyList<string> AlphaLetters => _alphaLetters;", viewModel);
            Assert.Contains("GetAlphaPrefixesAsync", viewModel);
            var page = Read("src/Momoka.Shell/Views/LibraryPage.xaml.cs");
            Assert.Contains("if (e.PropertyName == nameof(LibraryViewModel.AlphaLetters)) Alpha.SetLetters(ViewModel.AlphaLetters);", page);
            Assert.Contains("Alpha.SetLetters(ViewModel.AlphaLetters);", page);
            Assert.Contains("Alpha.SetCurrent(ViewModel.AlphaPrefix);\n        NavigationTiming.Mark(\"attach-end\");", page);
        });

        Test("切排序再切回标题：字表原样留着，不回落成 # A…Z", () =>
        {
            // 2026-12-11 用户实测：选了别的排序再切回标题，这一列变回 # A B C…。原因是清空与「暂时不画」
            // 共用一条分支 —— 字表被抹成空，指纹却留着，切回来时指纹相同、不再问服务器，SetLetters 就
            // 落到了它自己的 A–Z 兜底。这条钉的是两件事：平台分支才清空（并连指纹一起清），
            // 「栏此刻不该出现」只 return。
            var viewModel = Read("src/Momoka.Shell/ViewModels/LibraryViewModel.cs");
            var start = viewModel.IndexOf("private void RefreshAlphaLetters()", StringComparison.Ordinal);
            var end = viewModel.IndexOf("private static string AlphaKeyOf", StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start, "找不到 RefreshAlphaLetters 的主体");

            var body = viewModel[start..end];
            Assert.Equal(1, body.Split("PublishAlphaLetters([])").Length - 1);
            Assert.Contains("_alphaKey = null;", body);
            Assert.Contains(
                "if (AlphaVisibility != Visibility.Visible || _scope is not { IsAvailable: true } scope\n"
                + "            || BuildQuery(0) is not { } source)\n"
                + "        {\n"
                + "            return;\n"
                + "        }",
                body);
        });

        Test("字母条各自照网页端：Jellyfin 精准筛选、Emby 跳转，不跟滚动", () =>
        {
            // 2026-12-11 用户令「复刻 emby 和 Jellyfin 各自的媒体库侧边栏筛选功能，点击结果和网页端一致」。
            // 两边不是同一套：
            //  - Jellyfin Web 10.10.7（src/components/alphaPicker/alphaPicker.js、src/controllers/movies/movies.js、
            //    src/controllers/list.js）：点一格把 NameStartsWith（`#` 写 NameLessThan='A'）写进查询，整份重查；
            //    点同一格取消（onAlphaPickerClick 的三元）；高亮只读这个参数。
            //  - Emby 4.10.1.0（web/modules/tabbedview/listcontroller.js、web/modules/alphapicker/alphapicker.js）：
            //    点一格交给 trySelectValue，用 NameStartsWithOrGreater 数行后 scrollToIndex，是跳转不是筛选。
            var query = Read("src/Momoka.Core/Emby/ItemQuery.cs");
            Assert.Contains("public string? NamePrefix { get; set; }", query);
            Assert.Contains("parameters.Add((\"NameStartsWith\", NamePrefix!.Trim()))", query);
            Assert.Contains("public string? NameBefore { get; set; }", query);
            Assert.Contains("parameters.Add((\"NameLessThan\", NameBefore!.Trim()))", query);
            Assert.DoesNotContain("PreferRootItems", query);

            var viewModel = Read("src/Momoka.Shell/ViewModels/LibraryViewModel.cs");
            Assert.Contains("internal bool ChooseAlphaPrefix(string letter)", viewModel);
            // 点同一格＝取消，点别的＝换成它（onAlphaPickerClick 的三元）。
            Assert.Contains("var next = string.Equals(AlphaPrefix, letter, StringComparison.Ordinal) ? null : letter;", viewModel);
            // 只有 Jellyfin 走精准筛选；Emby 与 Plex 仍交给调用方的 JumpToAsync。
            Assert.Contains("private bool CanFilterByAlpha => _active && Caps.FiltersAlphaByPrefix && (IsSectionLibrary || UsesListLayoutPage)", viewModel);
            // `#` 那一格照网页端写 NameLessThan='A'；其余字母写 NameStartsWith。
            Assert.Contains("if (prefix == \"#\") query.NameBefore = \"A\";", viewModel);
            Assert.Contains("else query.NamePrefix = prefix;", viewModel);
            // 筛着的时候总数可能只剩几部，这一列要留着，否则取消不掉。
            Assert.Contains("(AlphaPrefix is not null || _total is > 30)", viewModel);
            // 换排序、切分类撤掉筛选（藏起来的筛选没法取消；见 ClearAlphaPrefix 的说明）。
            Assert.Contains("ClearAlphaPrefix();", viewModel);

            var page = Read("src/Momoka.Shell/Views/LibraryPage.xaml.cs");
            Assert.Contains("if (ViewModel.ChooseAlphaPrefix(letter)) return;", page);
            Assert.Contains("if (await ViewModel.JumpToAsync(letter).ConfigureAwait(true) is not { } jump) return;", page);
            Assert.Contains("Alpha.SetCurrent(ViewModel.AlphaPrefix);", page);
            Assert.DoesNotContain("SyncAlphaFromScroll", page);
            Assert.DoesNotContain("SyncAlphaFromScroll", Read("src/Momoka.Shell/Views/LibraryPage.Anchor.cs"));

            // 前缀列表不受筛选影响：Emby 点过一格之后整列首字仍在（getPrefixes 也会抹掉这两个参数）。
            var prefixes = Read("src/Momoka.Core/Emby/EmbyClient.Prefixes.cs");
            Assert.Contains("\"NameStartsWith\"", prefixes);
            Assert.Contains("\"NameLessThan\"", prefixes);
        });
    }

    private static XElement ResultLayout()
    {
        var page = XDocument.Load(Path.Combine(RepositoryRoot(), "src/Momoka.Shell/Views/LibraryPage.xaml"));
        return page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "LibraryResultLayout");
    }

    private static double Right(string? value)
    {
        if (string.IsNullOrEmpty(value)) return 0;
        var parts = value.Split(',');
        if (parts.Length < 4) return 0;
        return double.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string Read(string relativePath)
    {
        if (relativePath.StartsWith("src/Momoka.Shell/ViewModels/", StringComparison.Ordinal)
            && relativePath.EndsWith("ViewModel.cs", StringComparison.Ordinal))
            return TestHarness.ViewModelSource(RepositoryRoot(), Path.GetFileName(relativePath));
        if (relativePath == "src/Momoka.Shell/Views/LibraryPage.xaml.cs")
            return string.Join("\n",
                File.ReadAllText(Path.Combine(RepositoryRoot(), "src/Momoka.Shell/Views/LibraryPage.Header.cs")),
                File.ReadAllText(Path.Combine(RepositoryRoot(), "src/Momoka.Shell/Views/LibraryPage.SearchLifecycle.cs")),
                File.ReadAllText(Path.Combine(RepositoryRoot(), relativePath)));
        return File.ReadAllText(Path.Combine(RepositoryRoot(), relativePath));
    }

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Momoka.sln"))) return folder.FullName;
        throw new AssertionException("未找到当前测试工作树");
    }
}
