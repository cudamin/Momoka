using System.Globalization;
using System.Xml.Linq;

namespace Momoka.Tests;

/// <summary>第四阶段重构契约：卡片/剧集行键盘焦点与无障碍、AlphaBar 单 Tab 停靠、AniBT ItemsView 导航及最小 32 DIP 命中热区。</summary>
internal static class KeyboardFocusNavigationTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Register()
    {
        TestHarness.Test("显示设置更换视图只在同步换模板时拦截回收焦点，拍屏后仍检查原卡并允许主动移焦", () =>
        {
            var display = ReadSource("src/Momoka.Shell/Views/LibraryPage.Display.cs");
            var change = display.Split("private void ChangeView(")[1].Split("private void StopViewSwitch()")[0];
            Assert.Contains("try { LibraryViewFocus.Apply(CardWall, SettingsOverlay.Visibility == Visibility.Visible, apply); }", change);
            Assert.Contains("finally { _revealViewSwitch = false; }", change);
            Assert.DoesNotContain("CardWall.GettingFocus", change);
            Assert.DoesNotContain("CardWall.IsEnabled =", change);
            var probe = ReadSource("src/Momoka.Shell/ShellNavigationProbe.LibraryViewSwitch.cs");
            Assert.Contains("ReferenceEquals(current, panel.ViewCombo)", probe);
            Assert.Contains("CheckPanelFocus(\"切换后\", next)", probe);
            Assert.Contains("CheckPanelFocus(\"关闭前\", view.View)", probe);
            Assert.Contains("new ComboBoxItemDataAutomationPeer(option, new ComboBoxAutomationPeer(combo))", probe);
            Assert.Contains("ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select()", probe);
            var enter = probe.IndexOf("entry.Focus(FocusState.Keyboard)", StringComparison.Ordinal);
            var first = probe.IndexOf("entryIndex == target && ReferenceEquals(entry", StringComparison.Ordinal);
            var move = probe.IndexOf("active.Focus(FocusState.Keyboard)", StringComparison.Ordinal);
            Assert.True(enter >= 0 && enter < first && first < move);
            Assert.Contains("entryIndex, targetIndex, currentIndex, focusIndex", probe);
            Assert.Contains("currentIndex == focusIndex && active.FocusState == FocusState.Keyboard && active.IsSelected", probe);
            Assert.Contains("panelFocus, keyboardEntry", probe);
            foreach (var (view, shot) in new[] { ("List", "list"), ("Poster", "poster") })
            {
                var after = probe.Split($"await SaveProbeScreenAsync(\"library-switch-{shot}-screen.png\");")[1].TrimStart();
                Assert.True(after.StartsWith($"CheckReading(phase + \"拍屏后\", LibraryView.{view});", StringComparison.Ordinal));
            }
            Assert.Contains("ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), other)", probe);
            Assert.Contains("fixture.Actions.Plays == 0", probe);
        });

        TestHarness.Test("卡片与剧集行：键盘焦点显示快捷操作并同步中英文 HelpText 到宿主容器", () =>
        {
            var cardXaml = LoadView("PosterCard.xaml");
            var cardRoot = Named(cardXaml, "Root");
            Assert.Equal("PosterCard_Root", (string?)cardRoot.Attribute(Xaml + "Uid"));

            var cardCode = ReadSource("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            Assert.Contains("var actionsVisible = _hovered || keyboardFocused;", cardCode);
            Assert.Contains("hover ??= EnsureActionLayer();", cardCode);
            Assert.Contains("if (actionsVisible) hover.Visibility = Visibility.Visible;", cardCode);
            Assert.Contains("if (!actionsVisible) hover.Visibility = Visibility.Collapsed;", cardCode);
            Assert.Contains("IsDescendantOf(focusedControl, Root)", cardCode);
            Assert.Contains("AutomationProperties.SetHelpText(host, help);", cardCode);

            var rowXaml = LoadView("EpisodeRow.xaml");
            var rowRoot = Named(rowXaml, "Root");
            Assert.Equal("EpisodeRow_Root", (string?)rowRoot.Attribute(Xaml + "Uid"));
            var rowPlay = Named(rowXaml, "HoverPlayButton");
            Assert.Equal("{x:Bind Card.PlayActionTip, Mode=OneWay}",
                (string?)rowPlay.Attribute("AutomationProperties.Name"));
            Assert.Equal("{x:Bind local:EpisodeRow.HoverPlayTabStop(ShowTrailingPlay), Mode=OneWay}",
                (string?)rowPlay.Attribute("IsTabStop"));

            var rowCode = ReadSource("src/Momoka.Shell/Views/EpisodeRow.xaml.cs");
            Assert.Contains("HoverPlayTabStop(bool showTrailingPlay) => !showTrailingPlay;", rowCode);
            Assert.Contains("UpdateHover();", rowCode);
            Assert.Contains("IsDescendantOf(focusedControl, Root)", rowCode);
            Assert.Contains("AutomationProperties.SetHelpText(host, help);", rowCode);

            foreach (var locale in new[] { "zh-Hans", "en-US" })
            {
                var resw = LoadResw(locale);
                foreach (var key in new[]
                {
                    "PosterCard_Root.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.HelpText",
                    "EpisodeRow_Root.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.HelpText"
                })
                {
                    var value = resw.Descendants("data")
                        .Single(item => (string?)item.Attribute("name") == key)
                        .Element("value")?.Value;
                    Assert.True(!string.IsNullOrWhiteSpace(value), $"{locale} 缺少 {key}");
                }
            }
        });

        TestHarness.Test("单集播放键保持即时显隐与固定热区，只移动内部箭头并随滚动和换卡复位", () =>
        {
            var row = ReadSource("src/Momoka.Shell/Views/EpisodeRow.xaml.cs");
            var start = row.IndexOf("private void UpdateHover()", StringComparison.Ordinal);
            var body = row[start..row.IndexOf("private static bool IsDescendantOf", start, StringComparison.Ordinal)];
            Assert.Contains("if (Hover.Visibility == Visibility.Visible) return;", body);
            Assert.Contains("Hover.Visibility = Visibility.Collapsed;", body);
            Assert.Contains("HoverPlayButton.Content is not FontIcon glyph", body);
            Assert.Contains("HomeMotion.DriftFor(glyph)", body);
            Assert.DoesNotContain("Opacity", body);
            Assert.DoesNotContain("DriftFor(Hover", body);
            Assert.Contains("HoverScrollGate.ScrollingRecently()", body);
            Assert.Contains("HoverPlayButton.UnregisterPropertyChangedCallback", body);
            Assert.Contains("row.StopPlayMotion();", row);
        });

        TestHarness.Test("字母导航条：启用单 Tab 停靠与漫游焦点，一列只穿一次", () =>
        {
            var xaml = LoadView("AlphaBar.xaml");
            Assert.Equal("False", (string?)Named(xaml, "Letters").Attribute("IsTabStop"));

            var code = ReadSource("src/Momoka.Shell/Views/AlphaBar.xaml.cs");
            // 这两个属性 2026-12-11 随「居中」搬到了 XAML 上：那一列现在是 markup 里的 StackPanel
            // （原先由代码 new 出来），键盘漫游的约定没变。
            Assert.Equal("Once", (string?)Named(xaml, "Letters").Attribute("TabFocusNavigation"));
            Assert.Equal("Enabled", (string?)Named(xaml, "Letters").Attribute("XYFocusKeyboardNavigation"));
            // 一列只留一个 Tab 停靠：字表长短由服务器定（Emby 上是首字，上限 27 格），
            // 停靠点仍是「画出来的第一个按钮」，不是写死的第 0 个字母。
            Assert.Contains("IsTabStop = false", code);
            Assert.Contains("if (previous == 0 && _shown.Count > 0) _buttons[_shown[0]].IsTabStop = true;", code);
            Assert.Contains("if (focus != FocusState.Unfocused) last.Focus(focus);", code);
            Assert.DoesNotContain("TabIndex = Array.IndexOf", code);
            Assert.Contains("ActivateTabStop(target);", code);
            var activateAt = code.IndexOf("ActivateTabStop(target);", StringComparison.Ordinal);
            var focusAt = code.IndexOf("target.Focus(FocusState.Keyboard)", StringComparison.Ordinal);
            Assert.True(activateAt >= 0 && focusAt > activateAt, "方向键切换焦点前须先启用目标按钮 IsTabStop");
        });

        TestHarness.Test("主页轮播：左右翻页键键盘可达且底部分页圆点放宽横向热区", () =>
        {
            var banner = LoadView("HomeBanner.xaml");
            foreach (var name in new[] { "PrevButton", "NextButton" })
            {
                var button = Named(banner, name);
                Assert.True(button.Attribute("IsTabStop") is null, $"{name} 不应禁用 Tab 停靠");
            }
            var dotStyle = banner.Descendants()
                .Single(element => (string?)element.Attribute(Xaml + "Key") == "EgBannerDotButtonStyle");
            var minWidth = dotStyle.Elements()
                .Single(setter => (string?)setter.Attribute("Property") == "MinWidth")
                .Attribute("Value")?.Value;
            Assert.True(double.Parse(minWidth ?? "0", CultureInfo.InvariantCulture) >= 28d);
        });

        TestHarness.Test("AniBT 面板：Results 使用 ItemsView + ItemContainer 单层焦点容器", () =>
        {
            var anibt = LoadView("AniBtSearchPanel.xaml");
            var results = Named(anibt, "AnimeResults");
            Assert.Equal("ItemsView", results.Name.LocalName);
            Assert.Equal("True", (string?)results.Attribute("IsItemInvokedEnabled"));
            Assert.Equal("OnAnimeItemInvoked", (string?)results.Attribute("ItemInvoked"));
            var itemTemplate = results.Descendants().Single(element => element.Name.LocalName == "DataTemplate");
            var container = itemTemplate.Elements().Single();
            Assert.Equal("ItemContainer", container.Name.LocalName);
            Assert.Equal("OpenAnimeResources", (string?)container.Attribute(Xaml + "Name"));
            Assert.False(itemTemplate.Descendants().Any(element => element.Name.LocalName == "Button"),
                "ItemsView 模板内不应再嵌套独立 Button 造成双重焦点");

            var code = ReadSource("src/Momoka.Shell/Views/AniBtSearchPanel.xaml.cs");
            Assert.Contains("UniformGridLayout", code);
            Assert.Contains("OnAnimeItemInvoked", code);
        });

        TestHarness.Test("订阅加载不截获输入，全仓交互热区满足 >= 32 DIP 下限", () =>
        {
            var mp = LoadView("MoviePilotSubscriptionPage.xaml");
            var loadingStatus = Named(mp, "DetailLoadingStatus");
            var progress = Named(mp, "DetailLoadingProgress");
            Assert.True(ReferenceEquals(progress.Parent, loadingStatus));
            Assert.Equal("False", (string?)loadingStatus.Attribute("IsHitTestVisible"));
            Assert.False(loadingStatus.Descendants().Any(element => element.Name.LocalName == "Button"),
                "加载提示不应添加假的操作焦点");
            Assert.False(mp.Descendants().Any(element => (string?)element.Attribute(Xaml + "Name") == "DetailLoadingSkeleton"),
                "订阅页不应再用整页骨架覆盖真实操作");
            var shimmer = LoadView("Shimmer.xaml").Root!;
            Assert.Equal("False", (string?)shimmer.Attribute("IsHitTestVisible"));
            Assert.Equal("False", (string?)shimmer.Attribute("IsTabStop"));
            Assert.Equal("Raw", (string?)shimmer.Attribute("AutomationProperties.AccessibilityView"));

            var diagnostics = LoadView("DiagnosticsPage.xaml");
            var detailsButton = Named(diagnostics, "DiagnosticsDetailsButton");
            Assert.True(double.Parse((string?)detailsButton.Attribute("MinHeight") ?? "0", CultureInfo.InvariantCulture) >= 32d);
            Assert.True(double.Parse((string?)detailsButton.Attribute("MinWidth") ?? "0", CultureInfo.InvariantCulture) >= 32d);

            var player = LoadView("PlayerPage.xaml");
            var danmakuInput = Named(player, "DanmakuInputBox");
            var danmakuSend = Named(player, "SendDanmakuButton");
            foreach (var part in new[] { danmakuInput, danmakuSend })
            {
                Assert.Null(part.Attribute("Height")); // 不封顶，正文放大时允许原生控件按内容长高。
                Assert.True(double.Parse((string?)part.Attribute("MinHeight") ?? "0", CultureInfo.InvariantCulture) >= 32d);
            }
            var inputLayout = ReadSource("src/Momoka.Shell/Views/PlayerPage.Danmaku.cs");
            Assert.Contains("DanmakuInputBox.MinHeight = BigChrome ? 40 : 32;", inputLayout);
            Assert.Contains("SendDanmakuButton.MinHeight = DanmakuInputBox.MinHeight;", inputLayout);

            var settings = LoadView("SettingsPage.xaml");
            var searchButton = Named(settings, "SettingsSearchButton");
            Assert.Equal("Center", (string?)searchButton.Attribute("VerticalAlignment"));
            Assert.Equal("False", (string?)searchButton.Attribute("IsTabStop"));

            foreach (var file in new[] { "MusicPlayerBar.xaml", "MusicPlayerPage.xaml" })
            {
                var doc = LoadView(file);
                var sliderHeight = Named(doc, "SeekSlider").Descendants()
                    .Single(element => (string?)element.Attribute(Xaml + "Key") == "SliderHorizontalHeight")
                    .Value;
                Assert.True(double.Parse(sliderHeight, CultureInfo.InvariantCulture) >= 32d,
                    file + " SeekSlider 命中高度低于 32 DIP");
            }
        });
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                return directory.FullName;
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }

    private static XDocument LoadView(string file) =>
        XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", file));

    private static XDocument LoadResw(string culture) =>
        XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Strings", culture, "Resources.resw"));

    private static string ReadSource(string relative) =>
        File.ReadAllText(Path.Combine(FindRoot(), relative.Replace('/', Path.DirectorySeparatorChar)));

    private static XElement Named(XDocument document, string name) =>
        document.Descendants().Single(element => (string?)element.Attribute(Xaml + "Name") == name);
}
