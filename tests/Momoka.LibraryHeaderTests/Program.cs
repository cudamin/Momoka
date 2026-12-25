using Microsoft.UI.Xaml;
using Momoka.Emby;
using Momoka.Shell.Views;
using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main()
    {
        Test("点标题框只导航一次并备好关联动画", () =>
        {
            TitleSearchTransition.Prepared = 0;
            var shell = new ShellPage();
            shell.FocusTitle();
            Assert.Equal(1, shell.Navigations);
            Assert.Equal(1, TitleSearchTransition.Prepared);
            shell.FocusTitle();
            Assert.Equal(1, shell.Navigations);
        });
        Test("搜索页输入框与来源栏常驻，页头恢复40DIP安全区", () =>
        {
            var page = new LibraryPage();
            page.ViewModel.MoviePilotTabsVisibility = Visibility.Visible;
            page.Apply(search: true);
            Assert.Equal(Visibility.Visible, page.SearchEntry.Visibility);
            Assert.Equal(0d, page.SearchForm.RowSpacing);
            Assert.Equal(8d, page.SourceTabs.Margin.Top);
            Assert.Equal(40d, page.PageRoot.Margin.Top);
        });
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin })
            Test($"{kind}继续观看保留小标题和28DIP间距", () =>
            {
                var page = new LibraryPage();
                page.ViewModel.SourceServerKind = kind;
                page.Apply(resume: true);
                Assert.Equal(0d, page.PageRoot.RowSpacing);
                Assert.Equal(0d, page.HeaderGrid.RowSpacing);
                Assert.Equal(0d, page.HeaderLayout.RowSpacing);
                Assert.Equal(0d, ((Microsoft.UI.Xaml.Controls.Grid)page.UpcomingScroll.Parent!).RowSpacing);
                Assert.Equal(28d, page.EmbyContent.Margin.Top);
                Assert.Equal(12d, page.ToolbarSurface.Margin.Top);
                Assert.Equal(12d, page.LibraryNoticeBar.Margin.Top);
                Assert.Equal("EgPageTitleStyle", page.LibraryTitle.Style!.Key);
                Assert.Equal(Visibility.Visible, page.LibraryTitle.Visibility);
                Assert.Equal(HorizontalAlignment.Left, page.ToolbarSurface.HorizontalAlignment);
            });
        foreach (var kind in new[] { MediaServerKind.FnNas, MediaServerKind.Plex })
            Test($"{kind}继续观看保持原有页头规则与工具栏对齐", () =>
            {
                var page = new LibraryPage();
                page.ViewModel.SourceServerKind = kind;
                page.Apply(resume: true);
                Assert.Equal(kind == MediaServerKind.FnNas ? 20d : 0d, page.EmbyContent.Margin.Top);
                Assert.Equal("EgPageTitleStyle", page.LibraryTitle.Style!.Key);
                Assert.Equal(Visibility.Visible, page.LibraryTitle.Visibility);
                Assert.Equal(kind == MediaServerKind.FnNas ? 0d : 20d, page.PageRoot.RowSpacing);
                Assert.Equal(kind == MediaServerKind.FnNas ? HorizontalAlignment.Center : HorizontalAlignment.Left,
                    page.ToolbarSurface.HorizontalAlignment);
            });
        Test("Emby和Jellyfin媒体库详情页收起页内标题，分区与工具栏保持20DIP与居中", () =>
        {
            foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin })
            {
                var page = new LibraryPage();
                page.ViewModel.SourceServerKind = kind;
                page.ViewModel.IsSectionLibrary = true;
                page.ViewModel.IsLibraryDetailPage = true;
                page.Apply();
                Assert.Equal(Visibility.Collapsed, page.LibraryTitle.Visibility);
                Assert.Equal(0d, page.HeaderLayout.RowSpacing);
                Assert.Equal(12d, page.LibrarySectionsSurface.Margin.Top);
                Assert.Equal(12d, page.ToolbarSurface.Margin.Top);
                Assert.Equal(20d, page.EmbyContent.Margin.Top);
                Assert.Equal(HorizontalAlignment.Center, page.LibrarySectionsSurface.HorizontalAlignment);
                Assert.Equal(HorizontalAlignment.Center, page.ToolbarSurface.HorizontalAlignment);
                Assert.True(page.Toolbar.CenterRows);
            }
        });
        Test("非分区媒体库详情页（如Emby家庭视频）同样收起标题且不残留20DIP行距", () =>
        {
            var page = new LibraryPage();
            page.ViewModel.SourceServerKind = MediaServerKind.Emby;
            page.ViewModel.IsLibraryDetailPage = true;
            page.Apply();
            Assert.Equal(Visibility.Collapsed, page.LibraryTitle.Visibility);
            Assert.Equal(0d, page.PageRoot.RowSpacing);
            Assert.Equal(0d, page.HeaderGrid.RowSpacing);
            Assert.Equal(0d, page.HeaderLayout.RowSpacing);
            Assert.Equal(1, page.ToolbarSurface.Row);
            Assert.Equal(12d, page.ToolbarSurface.Margin.Top);
            Assert.Equal(20d, page.EmbyContent.Margin.Top);
            Assert.Equal(20d, page.PageRoot.Margin.Top);
        });
        Test("飞牛与Jellyfin列表库根同样只留标题栏库名，工具栏直接落第一行", () =>
        {
            foreach (var kind in new[] { MediaServerKind.FnNas, MediaServerKind.Jellyfin })
            {
                var page = new LibraryPage();
                page.ViewModel.SourceServerKind = kind;
                page.ViewModel.UsesListLayoutPage = kind == MediaServerKind.Jellyfin;
                page.ViewModel.IsLibraryDetailPage = true;
                page.Apply();
                Assert.Equal(Visibility.Collapsed, page.LibraryTitle.Visibility);
                Assert.Equal(0d, page.HeaderLayout.RowSpacing);
                Assert.Equal(1, page.ToolbarSurface.Row);
                Assert.Equal(12d, page.ToolbarSurface.Margin.Top);
                Assert.Equal(20d, page.EmbyContent.Margin.Top);
            }
        });
        Test("收藏与预告恢复原有4DIP外层行距", () =>
        {
            foreach (var upcoming in new[] { false, true })
            {
                var page = new LibraryPage();
                page.ViewModel.IsSectionLibrary = true;
                page.ViewModel.IsLibraryDetailPage = true;
                page.ViewModel.IsFavoritesPage = !upcoming;
                page.ViewModel.IsUpcomingPage = upcoming;
                page.Apply();
                Assert.Equal(Visibility.Collapsed, page.LibraryTitle.Visibility);
                Assert.Equal(4d, page.PageRoot.RowSpacing);
                Assert.Equal(12d, page.HeaderLayout.RowSpacing);
                Assert.Equal(0d, page.EmbyContent.Margin.Top);
            }
        });
        Test("普通浏览与继续观看来回切换不会遗留小标题和新间距", () =>
        {
            var page = new LibraryPage();
            page.Apply(resume: true);
            Assert.Equal(Visibility.Visible, page.LibraryTitle.Visibility);
            page.Apply();
            page.ViewModel.IsLibraryDetailPage = true;
            page.Apply();
            Assert.Equal(Visibility.Collapsed, page.LibraryTitle.Visibility);
            Assert.Equal(0d, page.PageRoot.RowSpacing);
            Assert.Equal(0d, page.HeaderGrid.RowSpacing);
            Assert.Equal(20d, page.EmbyContent.Margin.Top);
            Assert.Equal("EgPageTitleStyle", page.LibraryTitle.Style!.Key);
            page.ViewModel.IsLibraryDetailPage = false;
            page.Apply(resume: true);
            Assert.Equal(Visibility.Visible, page.LibraryTitle.Visibility);
            Assert.Equal(28d, page.EmbyContent.Margin.Top);
            Assert.Equal("EgPageTitleStyle", page.LibraryTitle.Style!.Key);
        });
        // 2026-11-12 用户令：参考 emby 媒体库左上角标题的大小，统一其他库左上角标题的大小。
        // 从前分类库、飞牛库根、Jellyfin list、继续观看各落到 20 那一档；现在库页只认 36 这一档。
        Test("所有库页标题同一档（Emby 媒体库那一档）", () =>
        {
            foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
            {
                foreach (var section in new[] { false, true })
                {
                    var page = new LibraryPage();
                    page.ViewModel.SourceServerKind = kind;
                    page.ViewModel.IsSectionLibrary = section;
                    page.Apply();
                    Assert.Equal("EgPageTitleStyle", page.LibraryTitle.Style!.Key);

                    var resume = new LibraryPage();
                    resume.ViewModel.SourceServerKind = kind;
                    resume.Apply(resume: true);
                    Assert.Equal("EgPageTitleStyle", resume.LibraryTitle.Style!.Key);
                }
            }
        });
        Test("文件夹恢复原有面包屑和居中工具条", () =>
        {
            var page = new LibraryPage();
            page.ViewModel.IsFolderDrillDown = true;
            page.Apply();
            Assert.Equal(Visibility.Collapsed, page.LibraryTitle.Visibility);
            Assert.Equal(12d, page.ToolbarSurface.Margin.Top);
            Assert.Equal(0, page.ToolbarSurface.Row);
            Assert.Equal(20d, page.EmbyContent.Margin.Top);
            Assert.Equal(HorizontalAlignment.Center, page.ToolbarSurface.HorizontalAlignment);
        });
        Test("搜索保留40DIP安全区和8DIP内容间距", () =>
        {
            var page = new LibraryPage();
            page.Apply(search: true);
            Assert.Equal(40d, page.PageRoot.Margin.Top);
            Assert.Equal(8d, page.EmbyContent.Margin.Top);
            Assert.Equal(-page.PageRoot.Margin.Right, page.EmbyContent.Margin.Right);
            Assert.Equal(Visibility.Collapsed, page.LibraryTitle.Visibility);
            Assert.Equal(900d, page.SearchSurface.Width);
            // 五个来源平分这一条；上限从四个时的 480 提到 600，单格宽度不变。
            Assert.Equal(600d, page.SourceTabs.Width);
        });
        Test("Attach未结束或布局未测量时不提前改动页头", () =>
        {
            var page = new LibraryPage();
            page.Apply(attaching: true);
            Assert.Equal(0, page.HeaderApplies);
            page.HeaderLayout.ActualWidth = 0;
            page.Apply();
            Assert.Equal(0, page.HeaderApplies);
        });
        Test("商店媒体库按窗口而非页内宽度切换对称边距，滚动视口仍铺到右边", () =>
        {
            var page = new LibraryPage { ActualWidth = 510, XamlRoot = new XamlRoot() };
            page.HeaderLayout.ActualWidth = 440;
            page.ViewModel.IsSectionLibrary = true;
            foreach (var (windowWidth, inset) in new[] { (1100d, 35d), (719.99, 25d), (720d, 35d), (720.01, 35d), (719d, 25d) })
            {
                page.XamlRoot.Size = (windowWidth, 800);
                page.Apply();
                Assert.Equal(new Thickness(inset, 20, inset, 20), page.PageRoot.Margin);
                Assert.Equal(-inset, page.EmbyContent.Margin.Right);
                Assert.Equal(inset, page.CardWall.Padding.Right);
                Assert.Equal(0d, page.TableScroll.Margin.Right);
                Assert.Equal(inset, page.LibraryBatchSurface.Margin.Right);
                Assert.Equal(24d + inset, page.LibraryEmptyPanel.Margin.Right);
                foreach (var group in new[] { page.RecommendedRows, page.FavoritesGroups, page.UpcomingGroups })
                    Assert.Equal(new Thickness(0, 0, inset, 32), group.Margin);
            }
        });
        // 2026-12-24 用户令「选择栏两边太宽了，特别是右边宽过头了，改成两边空位对齐」：栏留在右侧，
        // 两侧空档统一 10 DIP（栏外边距 8 + 栏杆自带 2），不再跟随商店页 25／35 的右边距；卡片墙让位 48。
        Test("字母栏两侧空档同宽10并固定让位48，不再跟随商店页边距，隐藏与搜索时恢复原布局", () =>
        {
            var page = new LibraryPage { XamlRoot = new XamlRoot { Size = (720, 800) } };
            page.ViewModel.AlphaVisibility = Visibility.Visible;
            page.Alpha.Drawn = true;
            page.Apply();
            Assert.Equal(10d, page.Alpha.Margin.Right + page.Alpha.RailRightInset);
            Assert.Equal(48d, page.CardWall.Padding.Right);

            // 换到宽窗那一档商店边距（35）：栏的两侧空档仍是 10，不再被页边距撑宽。
            page.XamlRoot.Size = (1100, 800);
            page.Apply();
            Assert.Equal(new Thickness(35, 28, 35, 28), page.PageRoot.Margin);
            Assert.Equal(10d, page.Alpha.Margin.Right + page.Alpha.RailRightInset);
            Assert.Equal(48d, page.CardWall.Padding.Right);

            page.ViewModel.View = LibraryView.Table;
            page.ApplyGridView();
            Assert.Equal(48d, page.TableScroll.Margin.Right);
            Assert.Equal(0d, page.CardWall.Padding.Right);
            Assert.Equal(10d, page.Alpha.Margin.Right + page.Alpha.RailRightInset);
            page.ViewModel.View = LibraryView.Poster;
            page.ApplyGridView();
            Assert.Equal(0d, page.TableScroll.Margin.Right);
            Assert.Equal(48d, page.CardWall.Padding.Right);

            // 2026-12-21 沉浸模式退役后不再有显示模式分支；栏收起与搜索仍回到商店页边距／滚动条车道。
            page.ViewModel.AlphaVisibility = Visibility.Collapsed;
            page.Apply();
            page.ApplyGridView();
            Assert.Equal(new Thickness(35, 28, 35, 28), page.PageRoot.Margin);
            Assert.Equal(35d, page.CardWall.Padding.Right);
            page.Apply(search: true);
            Assert.Equal(new Thickness(32, 40, 32, 28), page.PageRoot.Margin);
            Assert.Equal(20d, page.CardWall.Padding.Right);
        });
        // 2026-12-24 用户令「两边空位对齐」：网格列宽由 FitWall 向下取整，最右一列后面的余量由栏杆右移半个
        // 平分进左右两条空档。左空档 = 让位 48 − 栏杆 28 − (外边距 + 2) + 尾差 − 右移量；右空档 = 外边距 + 2。
        Test("网格取整尾差平分进两侧空档：栏杆右移半个余量，左右空档相等", () =>
        {
            const double rail = 28;
            var page = new LibraryPage { XamlRoot = new XamlRoot { Size = (1100, 800) } };
            page.ViewModel.Section = LibrarySection.Items;
            page.ViewModel.AlphaVisibility = Visibility.Visible;
            page.Alpha.Drawn = true;
            page.ViewModel.GridColumns = 5;
            page.ViewModel.CellWidth = 152;      // 5 × 152 + 4 × 16 = 824
            page.TableScroll.ActualWidth = 900;  // 墙 900 − 48 = 852，尾差 28
            page.Apply();
            Assert.Equal(48d, page.CardWall.Padding.Right);
            Assert.Equal(22d, page.Alpha.Margin.Right); // 8 + 28 / 2

            var wall = page.TableScroll.ActualWidth - page.CardWall.Padding.Right;
            var used = page.ViewModel.GridColumns * page.ViewModel.CellWidth
                + (page.ViewModel.GridColumns - 1) * LibraryCardMetrics.ColumnSpacing;
            var slack = wall - used;
            Assert.Equal(28d, slack);
            var leftGap = page.CardWall.Padding.Right + slack - page.Alpha.Margin.Right - page.Alpha.RailRightInset - rail;
            var rightGap = page.Alpha.Margin.Right + page.Alpha.RailRightInset;
            Assert.Equal(24d, leftGap);
            Assert.Equal(24d, rightGap);
            Assert.Equal(leftGap, rightGap);

            // 文件夹页的卡片整行居中，尾差本来就左右各一半：栏杆只需再右移余量的四分之一。
            page.ViewModel.Section = LibrarySection.Folders;
            page.ApplyGridView();
            Assert.Equal(15d, page.Alpha.Margin.Right); // 8 + 28 / 4
            Assert.Equal(17d, page.Alpha.Margin.Right + page.Alpha.RailRightInset);

            // 表格与列表没有格宽取整：即使 VM 还留着旧的列数／格宽，也不该平移栏杆。
            page.ViewModel.Section = LibrarySection.Items;
            page.ViewModel.View = LibraryView.Table;
            page.ApplyGridView();
            Assert.Equal(8d, page.Alpha.Margin.Right);
            page.ViewModel.View = LibraryView.List;
            page.ApplyGridView();
            Assert.Equal(8d, page.Alpha.Margin.Right);
        });
        Test("详情音频与字幕标签保留中文冒号", () =>
        {
            var document = XDocument.Load(Path.Combine(Root(), "src/Momoka.Shell/Strings/zh-Hans/Resources.resw"));
            string Value(string name) => document.Root!.Elements("data")
                .Single(element => (string?)element.Attribute("name") == name).Element("value")!.Value;
            Assert.Equal("音频：", Value("DetailPage_TextBlock3.Text"));
            Assert.Equal("字幕：", Value("DetailPage_TextBlock4.Text"));
        });
        AgreementsTests.Register();
        return Run();
    }

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("找不到当前工作树");
    }
}
