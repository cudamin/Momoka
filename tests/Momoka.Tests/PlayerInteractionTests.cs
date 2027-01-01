using System.Globalization;
using System.Xml.Linq;
using Momoka.Emby;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Presentation;
using Momoka.Shell.Views;

namespace Momoka.Tests;

internal static class PlayerInteractionTests
{
    private static XElement SkipButtonMarkup()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        var document = XDocument.Load(Path.Combine(directory!.FullName, "src", "Momoka.Shell", "Views", "PlayerPage.xaml"));
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        return document.Descendants().Single(element => element.Name.LocalName == "Button" && element.Attribute(xaml + "Name")?.Value == "SkipButton");
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return directory!.FullName;
    }

    internal static void Register()
    {
        TestHarness.Test("播放码率文档：支持范围、菜单位置、数据用途和离线验收入口一致", () =>
        {
            string Read(string path) => File.ReadAllText(Path.Combine(RepositoryRoot(), path));
            foreach (var path in new[] { "README.md", "docs/后端能力矩阵.md" })
                Assert.Contains("播放菜单与工具.md#选择码率", Read(path));
            var menu = Read("docs/播放菜单与工具.md");
            foreach (var phrase in new[] { "## 选择码率", "字幕左侧", "原画直放", "隐藏且不占位", "720p · 4 Mbps", "保留当前播放位置和暂停状态" })
                Assert.Contains(phrase, menu);
            foreach (var path in new[] { "README.md", "docs/Jellyfin支持.md", "docs/Plex支持.md", "docs/飞牛影视.md" })
            {
                Assert.Contains("字幕左侧", Read(path));
                Assert.Contains("离线", Read(path));
            }
            Assert.Contains("immediately left of Subtitles", Read("README_EN.md"));
            Assert.Contains("关闭进度上报后仍需这些播放请求", Read("PRIVACY.md"));
            Assert.Contains("temporary loopback URLs", Read("PRIVACY.md"));
            var guide = Read("docs/开发与验证.md");
            foreach (var command in new[] { "--group TranscodingTests", "transcode-native-probe", "-Section playback -SingleScreen -CopyScreenshots",
                "player-bitrate.json", "tools/test-uosc.py" }) Assert.Contains(command, guide);
            Assert.Contains("player-bitrate.json", Read(".claude/skills/momoka-runtime-proof/features/playback.md"));
        });

        TestHarness.Test("播放页实时网速：十进制单位、零读数和未知值分别呈现", () =>
        {
            foreach (var (rate, expected) in new (double Rate, string Expected)[]
            {
                (0, "↓ 0 B/s"),
                (1, "↓ 1 B/s"),
                (999, "↓ 999 B/s"),
                (1000, "↓ 1.0 KB/s"),
                (1260, "↓ 1.3 KB/s"),
                (1_000_000, "↓ 1.0 MB/s"),
                (12_345_678, "↓ 12.3 MB/s"),
                (1_000_000_000, "↓ 1.0 GB/s"),
                (1_000_000_000_000, "↓ 1000.0 GB/s")
            })
                Assert.Equal(expected, NetworkSpeedDisplay.Format(rate));

            foreach (var rate in new double?[] { null, -1, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
                Assert.Null(NetworkSpeedDisplay.Format(rate), "未知或无效速率不得伪装成零下载");

            var previousCulture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                Assert.Equal("↓ 1.3 KB/s", NetworkSpeedDisplay.Format(1260));
            }
            finally
            {
                CultureInfo.CurrentCulture = previousCulture;
            }
        });

        TestHarness.Test("播放页实时网速：关闭开关或本地播放立即隐藏，网络零读数保持可见", () =>
        {
            foreach (var enabled in new[] { false, true })
                foreach (var network in new[] { false, true })
                    foreach (var (rate, readout) in new (double? Rate, string? Readout)[]
                    {
                (null, null),
                (0, "↓ 0 B/s"),
                (1260, "↓ 1.3 KB/s"),
                (-1, null),
                (double.NaN, null)
                    })
                        Assert.Equal(enabled && network ? readout : null,
                            NetworkSpeedDisplay.Readout(enabled, network, rate));

            Assert.Equal("↓ 1.0 MB/s", NetworkSpeedDisplay.Readout(true, true, 1_000_000));
            Assert.Null(NetworkSpeedDisplay.Readout(false, true, 1_000_000));
            Assert.Null(NetworkSpeedDisplay.Readout(true, false, 1_000_000));
            Assert.Null(NetworkSpeedDisplay.Readout(true, true, null));
            Assert.Equal("↓ 0 B/s", NetworkSpeedDisplay.Readout(true, true, 0));
        });

        TestHarness.Test("播放页组名：仅电影在片名后使用独立信息块", () =>
        {
            Assert.True(PlayerFileInfoLayout.HasInlineGroup(new EmbyItem { Type = EmbyItemType.Movie }));
            foreach (var type in new[] { EmbyItemType.Episode, EmbyItemType.Video, EmbyItemType.Series, EmbyItemType.Trailer, "" })
                Assert.False(PlayerFileInfoLayout.HasInlineGroup(new EmbyItem { Type = type }));
            Assert.False(PlayerFileInfoLayout.HasInlineGroup(null));
        });

        TestHarness.Test("播放页电影组名：短标题紧邻独立组名，长标题和窄窗共享可用宽度", () =>
        {
            Assert.Equal(new PlayerFileInfoLayout(100, 104, 200), PlayerFileInfoLayout.Fit(600, 100, 200, 1));
            Assert.Equal(new PlayerFileInfoLayout(135, 139, 161), PlayerFileInfoLayout.Fit(300, 1000, 1000, 1));
            Assert.Equal(new PlayerFileInfoLayout(120, 124, 41), PlayerFileInfoLayout.Fit(165, 1000, 1000, 1));
            foreach (var scale in new[] { 1d, 1.3 })
                foreach (var available in new[] { 0d, 80, 165, 300, 760 })
                    foreach (var title in new[] { 40d, 1000 })
                        foreach (var file in new[] { 100d, 1000 })
                        {
                            var layout = PlayerFileInfoLayout.Fit(available, title, file, scale);
                            Assert.True(layout.TitleWidth >= 0 && layout.TitleWidth <= Math.Min(title, available));
                            Assert.True(layout.TitleWidth >= Math.Min(title, Math.Min(available, 120 * scale)));
                            Assert.True(layout.FileLeft >= layout.TitleWidth && layout.FileWidth >= 0);
                            Assert.True(layout.FileWidth <= file && layout.FileLeft + layout.FileWidth <= available);
                        }
            var fullscreen = PlayerFileInfoLayout.Fit(165 * 1.3, 1000, 1000, 1.3);
            Assert.True(Math.Abs(fullscreen.TitleWidth - 156) < 0.01 && Math.Abs(fullscreen.FileLeft - 161.2) < 0.01);
        });

        TestHarness.Test("播放页辅助信息：网速独立挂在右上层，电影文件信息复用标题区控件", () =>
        {
            var root = RepositoryRoot();
            var views = Path.Combine(root, "src", "Momoka.Shell", "Views");
            var document = XDocument.Load(Path.Combine(views, "PlayerPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            XElement Named(string name) => document.Descendants().Single(node => (string?)node.Attribute(x + "Name") == name);
            var layer = Named("NetworkSpeedLayer");
            Assert.True(ReferenceEquals(layer.Parent, Named("TitleStrip").Parent));
            Assert.Equal("False", (string?)layer.Attribute("IsHitTestVisible"));
            Assert.Equal("Top", (string?)layer.Attribute("VerticalAlignment"));
            Assert.Equal("Collapsed", (string?)layer.Attribute("Visibility"));
            var box = Named("NetworkSpeedBox");
            Assert.True(ReferenceEquals(box.Parent, layer));
            Assert.Equal("Right", (string?)box.Attribute("HorizontalAlignment"));
            Assert.Null(box.Attribute("Background"));
            Assert.Equal("{x:Bind ViewModel.NetworkSpeedVisibility, Mode=OneWay}", (string?)box.Attribute("Visibility"));
            var speed = Named("NetworkSpeedText");
            Assert.True(speed.Ancestors().Contains(box));
            Assert.Equal("{x:Bind ViewModel.NetworkSpeedText, Mode=OneWay}", (string?)speed.Attribute("Text"));
            Assert.Equal("Right", (string?)speed.Attribute("TextAlignment"));
            Assert.Equal("NoWrap", (string?)speed.Attribute("TextWrapping"));
            var file = Named("SubtitleText");
            Assert.True(file.Ancestors().Contains(Named("PlayerFileInfo")));
            var group = Named("FileGroupBox");
            Assert.True(ReferenceEquals(group.Parent, Named("TitleBox").Parent));
            Assert.Equal("{x:Bind ViewModel.FileGroupVisibility, Mode=OneWay}", (string?)group.Attribute("Visibility"));
            Assert.True(Named("FileGroupText").Ancestors().Contains(group));
            Assert.Equal("{x:Bind ViewModel.FileGroup, Mode=OneWay}", (string?)Named("FileGroupText").Attribute("Text"));
            Assert.Equal("{StaticResource PlayerGlassTopBrush}", (string?)group.Attribute("Background"));
            Assert.Contains("TitleBox.Margin.Top + TitleBox.Height - FileGroupBox.Height",
                File.ReadAllText(Path.Combine(views, "PlayerPage.Danmaku.cs")));
            Assert.Contains("FileGroupInk.Visibility =", File.ReadAllText(Path.Combine(views, "PlayerPage.Palette.cs")));
            Assert.Equal("{x:Bind ViewModel.FileInfoPrefix, Mode=OneWay}",
                (string?)file.Elements().First(node => node.Name.LocalName == "Run").Attribute("Text"));
            var model = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ViewModels", "PlayerViewModel.cs"));
            Assert.Contains("OnPropertyChanged(nameof(IsMovieFileInfo));", model);
            Assert.Contains("OnPropertyChanged(nameof(FileInfoPrefix));", model);
            var cover = File.ReadAllText(Path.Combine(views, "PlayerPage.Cover.cs"));
            Assert.Contains("case nameof(PlayerViewModel.IsMovieFileInfo):", cover);
            Assert.Contains("case nameof(PlayerViewModel.FileGroup):", cover);
            Assert.Contains("case nameof(PlayerViewModel.FileGroupVisibility):", cover);
        });

        TestHarness.Test("集成播放标题和底排的淡出不移动时间轴，三档与键盘同一次收尾", () =>
        {
            var shell = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell");
            var views = Path.Combine(shell, "Views");
            var chrome = File.ReadAllText(Path.Combine(views, "PlayerPage.Chrome.cs"));
            var page = File.ReadAllText(Path.Combine(views, "PlayerPage.xaml.cs"));
            foreach (var token in new[] { "_barInput.Present(state.Bar, exit)",
                "_titleStripInput.Present(state.Title, TransportMenuOpen ? 0 : exit)",
                "FadeStrip(TitleStrip, state.Title ? _chrome.TitleStrength : 0)", "RenderNetworkSpeed(state.Title ? _chrome.TitleStrength : 0)",
                "SeekTrack.Opacity = seekOpacity", "!_chrome.Silenced", "!_chrome.WindowDragging", "!_chrome.PictureMenuOpen",
                "HomeMotion.ShortFadeMilliseconds", "_railInput.AllowInput(wanted > 0)", "!_timelineAccessibility.HighContrast" })
                Assert.Contains(token, chrome);
            Assert.DoesNotContain("Bar.Visibility = state.Bar ?", chrome);
            Assert.DoesNotContain("TitleStrip.Visibility = state.Title ?", chrome);
            Assert.Equal(3, page.Split("ResetChromeStrips();").Length - 1);
            var init = page[page.IndexOf("_titleStripInput = new", StringComparison.Ordinal)..page.IndexOf("WireButtonBrushes();", StringComparison.Ordinal)];
            var xml = XDocument.Load(Path.Combine(views, "PlayerPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            foreach (var host in new[] { "TitleStrip", "Bar", "Rail" })
            {
                var surface = xml.Descendants().Single(element => (string?)element.Attribute(x + "Name") == host);
                foreach (var control in surface.Descendants().Where(element => element.Name.LocalName is "Button" or "TextBox" or "PlayerSlider"))
                    Assert.True(init.Split([' ', ',', '[', ']', '(', ')']).Contains(control.Attribute(x + "Name")!.Value), host);
            }
        });

        TestHarness.Test("播放标题使用可用宽度，文件信息独立分层", () =>
        {
            var page = XDocument.Load(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views", "PlayerPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            XElement Named(string name) => page.Descendants().Single(node => (string?)node.Attribute(x + "Name") == name);
            // 标题由返回与窗口键之间的星宽列约束。内层 Auto 列会令长片名溢出。
            var title = Named("PlayerTitle");
            Assert.True(ReferenceEquals(Named("TitleBox").Parent, title));
            Assert.Null(title.Attribute("ColumnDefinitions"));
            Assert.False(title.Elements().Any(node => node.Name.LocalName == "Grid.ColumnDefinitions"));
            Assert.Equal("96", (string?)Named("TitleStrip").Attribute("MinHeight"));
            Assert.Null(Named("TitleStrip").Attribute("Height"));
        });

        TestHarness.Test("关动画时播放器三条边仍由 XAML 独占过渡，不能再向 WinUI 索取同一个 Visual", () =>
        {
            var shell = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell");
            var chrome = File.ReadAllText(Path.Combine(shell, "Views", "PlayerPage.Chrome.cs"));
            var start = chrome.IndexOf("private void ApplyChromeDuration(", StringComparison.Ordinal);
            var end = chrome.IndexOf("private void Render()", start, StringComparison.Ordinal);
            var block = chrome[start..end];
            Assert.DoesNotContain("GetElementVisual", block);
            Assert.Contains("OpacityTransition.Duration = duration", block);
            foreach (var name in new[] { "TitleStrip", "TransportRow", "Rail" })
                Assert.Contains($"Apply({name});", block);
            foreach (var name in new[] { "Danmaku" })
            {
                var probe = File.ReadAllText(Path.Combine(shell, $"ShellNavigationProbe.{name}.cs"));
                Assert.DoesNotContain("_danmakuPanel", probe);
                Assert.Contains("_danmakuFlyout", probe);
                Assert.Contains(".Content", probe);
            }
        });

        TestHarness.Test("集成播放器：跳过提示入场沿用绑定，页面中断、等待、静态暂停反馈都按原语义收尾", () =>
        {
            var button = SkipButtonMarkup();
            Assert.Equal("True", button.Attribute(XName.Get("VisibilityReveal.IsEnabled", "using:Momoka.Shell.Views"))?.Value);
            Assert.Equal("-6", button.Attribute(XName.Get("VisibilityReveal.ContentOffset", "using:Momoka.Shell.Views"))?.Value);
            Assert.True(button.Attribute("IsHitTestVisible") is null && button.Attribute("RenderTransform") is null);
            var views = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views");
            var page = File.ReadAllText(Path.Combine(views, "PlayerPage.xaml.cs"));
            var transition = File.ReadAllText(Path.Combine(views, "PlayerPage.Transition.cs"));
            Assert.Contains("_playerPreferences.Start();", page);
            Assert.Contains("_playerPreferences.Stop();", transition);
            Assert.Contains("if (!ReferenceEquals(_browseWait, wait))", transition);
            Assert.Contains("_poseDriver.Finish();", transition);
            Assert.Contains("_poseDriver.Start(entering, from, landed, progress)", transition);
            Assert.Contains("_poseDriver.Stop();", transition);
            Assert.Contains("_playerPreferences.AnimationsEnabled && XamlRoot is not null", page);
            Assert.Contains("if (_coverFade is not null", transition);
            Assert.Contains("_pulse.SeekAlignedToLastTick(elapsed)", page);
            Assert.Contains("_pulse.GetCurrentState() != ClockState.Active", page);
        });

        TestHarness.Test("集成跳过按钮：与独占一样只有图标和标题的一行", () =>
        {
            var button = SkipButtonMarkup();
            var row = button.Elements().Single(element => element.Name.LocalName == "StackPanel");
            Assert.Equal("Horizontal", row.Attribute("Orientation")?.Value);
            Assert.Equal("8", row.Attribute("Spacing")?.Value);
            Assert.Equal("FontIcon,TextBlock", string.Join(',', row.Elements().Select(element => element.Name.LocalName)));
            Assert.Equal("14,8", button.Attribute("Padding")?.Value);
            Assert.Equal("40", button.Attribute("MinHeight")?.Value);
            Assert.Equal("0,0,20,0", button.Attribute("Margin")?.Value);
            Assert.True(button.Attribute("Height") is null, "放大文字时不能锁死单行按钮高度");
            Assert.Equal("{StaticResource EgPlayerControlCornerRadius}", button.Attribute("CornerRadius")?.Value);
            Assert.Equal("Bold", row.Elements().Last().Attribute("FontWeight")?.Value);
            Assert.False(button.Descendants().Any(element => element.Name.LocalName == "ProgressBar"));
            Assert.False(button.Descendants().Any(element => element.Attributes().Any(attribute => attribute.Value.Contains("SkipTip", StringComparison.Ordinal))));
        });

        TestHarness.Test("跳过按钮与音量条共用右边线，连续缩放无跳位且始终留出滑杆和静音键", () =>
        {
            // 标题条 96、底栏 89，760×500 的可用空间 315。宽窗保持居中，矮窗保留原长。
            var wide = ChromeReveal.RailPlacement(495, 40, 60, 8);
            Assert.Equal((87.5, 320.0, 0.0), wide);
            var narrow = ChromeReveal.RailPlacement(315, 40, 60, 8);
            Assert.Equal((3.0, 252.0, 0.0), narrow);
            foreach (var (size, reserve, gap) in new[] { (40.0, 60.0, 8.0), (52.0, 78.4, 10.4) })
            {
                double last = 0;
                for (var room = 0; room <= 720; room++)
                {
                    var (top, height, left) = ChromeReveal.RailPlacement(room, size, reserve, gap);
                    Assert.True(Math.Abs(last - left) <= 1.001, $"{room} DIP 临界处跳位 {last} → {left}");
                    last = left;
                    Assert.True(top >= 0 && top + height <= room + 0.5);
                    if (Math.Floor(room * 0.8 + 0.5) <= size * 2) continue;
                    Assert.True(height > 2 * size && height <= size * 8);
                    Assert.True(top + height <= room - reserve + 0.01 || left >= size + gap - 0.01,
                        $"{room} DIP 跳过按钮和音量热区重叠");
                }
            }
        });

        TestHarness.Test("跳过按钮放大文字时逐步让位，提示显隐不移动音量轨道", () =>
        {
            foreach (var (size, reserve, gap) in new[] { (40.0, 60.0, 8.0), (52.0, 78.4, 10.4) })
            {
                var last = new double[81];
                for (var room = 0; room <= 720; room++)
                {
                    var baseline = ChromeReveal.RailPlacement(room, size, reserve, gap);
                    var previous = baseline.SkipOffset;
                    for (var extra = 1; extra < last.Length; extra++)
                    {
                        var (top, height, left) = ChromeReveal.RailPlacement(room, size, reserve, gap, extra);
                        Assert.Equal((baseline.Top, baseline.Height), (top, height));
                        Assert.True(Math.Abs(last[extra] - left) <= 1.001 && Math.Abs(previous - left) <= 4.001,
                            "实高增加或调整窗口时跳过按钮突然跳位");
                        previous = last[extra] = left;
                        if (Math.Floor(room * 0.8 + 0.5) <= size * 2) continue;
                        var vertical = room - top - height - (reserve - 2 * gap + extra);
                        Assert.True(vertical >= gap / 2 - 0.01 || left >= size + gap - 0.01, "大字按钮占用音量热区");
                    }
                }
            }
        });

        TestHarness.Test("集成跳过按钮：简化后保留动态文案、显隐、命令和悬停画刷", () =>
        {
            var button = SkipButtonMarkup();
            Assert.Equal("{x:Bind ViewModel.TakeSkipCommand}", button.Attribute("Command")?.Value);
            Assert.Equal("{x:Bind ViewModel.SkipVisibility, Mode=OneWay}", button.Attribute("Visibility")?.Value);
            Assert.Equal("{x:Bind ViewModel.SkipCaption, Mode=OneWay}", button.Attribute("AutomationProperties.Name")?.Value);
            var caption = button.Descendants().Single(element => element.Name.LocalName == "TextBlock");
            Assert.Equal("{x:Bind ViewModel.SkipCaption, Mode=OneWay}", caption.Attribute("Text")?.Value);
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            var presentation = button.Name.Namespace;
            foreach (var theme in new[] { "Dark", "Light", "HighContrast" })
            {
                var dictionary = button.Descendants(presentation + "ResourceDictionary")
                    .Single(element => (string?)element.Attribute(xaml + "Key") == theme);
                var resources = dictionary.Elements(presentation + "StaticResource")
                    .ToDictionary(element => element.Attribute(xaml + "Key")!.Value, element => element.Attribute("ResourceKey")!.Value);
                Assert.Equal("PlayerSkipHoverBrush", resources["ButtonBackgroundPointerOver"], theme);
                Assert.Equal("PlayerSkipPressedBrush", resources["ButtonBackgroundPressed"], theme);
                foreach (var state in new[] { "PointerOver", "Pressed" })
                {
                    Assert.Equal("PlayerEdgeStrongBrush", resources["ButtonBorderBrush" + state], theme);
                    Assert.Equal(theme == "HighContrast" ? "PlayerStripHoverInkBrush" : null,
                        resources.GetValueOrDefault("ButtonForeground" + state), theme);
                }
            }
        });

        TestHarness.Test("集成播放器的静音按钮使用播放页圆角，标题沿用玻璃背景", () =>
        {
            var page = XDocument.Load(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views", "PlayerPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var ui = page.Root!.Name.Namespace;
            XElement Named(string name) => page.Descendants().Single(node => (string?)node.Attribute(x + "Name") == name);
            const string corners = "{StaticResource EgPlayerControlCornerRadius}";
            var osd = page.Descendants(ui + "Style").Single(node => (string?)node.Attribute(x + "Key") == "OsdButtonStyle");
            Assert.Equal(corners, (string?)osd.Elements(ui + "Setter").Single(node => (string?)node.Attribute("Property") == "CornerRadius").Attribute("Value"));
            Assert.Equal("{StaticResource OsdButtonStyle}", (string?)Named("MuteButton").Attribute("Style"));
            Assert.Null(Named("MuteButton").Attribute("CornerRadius"));
            Assert.Equal("{StaticResource PlayerGlassTopBrush}", (string?)Named("TitleBox").Attribute("Background"));
        });

        TestHarness.Test("集成按钮：模板挂接前的三组直属按钮包含文字倍速，关闭键保留专属底色", () =>
        {
            var views = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views");
            var page = XDocument.Load(Path.Combine(views, "PlayerPage.xaml"));
            var constructor = File.ReadAllText(Path.Combine(views, "PlayerPage.xaml.cs"));
            var load = constructor.IndexOf("InitializeComponent();", StringComparison.Ordinal);
            var wire = constructor.IndexOf("WireButtonBrushes();", StringComparison.Ordinal);
            Assert.True(load >= 0 && load < wire && wire < constructor.IndexOf("PaintPalette();", StringComparison.Ordinal));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var ui = page.Root!.Name.Namespace;
            XElement Named(string name) => page.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
            foreach (var name in new[] { "TitleStrip", "Bar" })
                Assert.Equal("Collapsed", (string?)Named(name).Attribute("Visibility"), name);
            var buttons = new[] { "TransportLeft", "TransportMiddle", "TransportRight" }
                .SelectMany(name => Named(name).Elements(ui + "Button")).ToArray();
            Assert.Equal("PreviousButton,PlayButton,NextButton,TransportStatsButton,DanmakuButton,DanmakuToggleButton,"
                + "ChapterButton,EpisodeButton,VersionButton,PreviousChapterButton,SpeedButton,NextChapterButton,"
                + "BitrateButton,SubtitleButton,AudioButton,FullscreenButton", string.Join(',', buttons.Select(b => b.Attribute(x + "Name")!.Value)));
            Assert.Equal("Collapsed", (string?)Named("BitrateButton").Attribute("Visibility"));
            Assert.Equal(Named("BitrateMenu"), Named("BitrateButton").Element(ui + "Button.Flyout")?.Element(ui + "MenuFlyout"));
            Assert.Equal("OnBitrateMenuOpening", (string?)Named("BitrateMenu").Attribute("Opening"));
            Assert.Equal("{StaticResource PlayerMenuPresenterStyle}", (string?)Named("BitrateMenu").Attribute("MenuFlyoutPresenterStyle"));
            Assert.Equal((string?)Named("SubtitleMenu").Attribute("MenuFlyoutPresenterStyle"),
                (string?)Named("BitrateMenu").Attribute("MenuFlyoutPresenterStyle"));
            Assert.Equal("{x:Bind ViewModel.SpeedLabel, Mode=OneWay}", (string?)Named("SpeedButton").Attribute("Content"));
            foreach (var button in buttons.Concat([Named("PinButton"), Named("MinimizeButton"), Named("MaximizeButton")]))
                Assert.Null(button.Element(ui + "Button.Resources"), button.Attribute(x + "Name")!.Value);
            var close = Named("CloseButton").Element(ui + "Button.Resources")?.Element(ui + "ResourceDictionary")
                ?? throw new InvalidOperationException("关闭键缺少按主题区分普通和高对比度前景的资源字典");
            var backgrounds = close.Elements(ui + "StaticResource")
                .ToDictionary(b => b.Attribute(x + "Key")!.Value, b => b.Attribute("ResourceKey")!.Value);
            Assert.Equal(2, backgrounds.Count);
            Assert.Equal("PlayerCloseHoverBrush", backgrounds["ButtonBackgroundPointerOver"]);
            Assert.Equal("PlayerClosePressedBrush", backgrounds["ButtonBackgroundPressed"]);
            Assert.Equal("{StaticResource PlayerInkBrush}", (string?)Named("CloseButton").Attribute("Foreground"));
            foreach (var theme in new[] { "Dark", "Light", "HighContrast" })
            {
                var foregrounds = close.Descendants(ui + "ResourceDictionary").Single(element => (string?)element.Attribute(x + "Key") == theme)
                    .Elements(ui + "StaticResource").ToDictionary(key => key.Attribute(x + "Key")!.Value, key => key.Attribute("ResourceKey")!.Value);
                Assert.Equal(2, foregrounds.Count, theme);
                foreach (var state in new[] { "PointerOver", "Pressed" })
                    Assert.Equal(theme == "HighContrast" ? "PlayerStripHoverInkBrush" : "PlayerInkBrush", foregrounds["ButtonForeground" + state], theme);
            }
            foreach (var name in new[] { "PinButton", "MinimizeButton", "MaximizeButton", "CloseButton" })
                Assert.Equal("True", (string?)Named(name).Attribute("UseSystemFocusVisuals"), name);
            foreach (var name in new[] { "WindowButtons", "TransportRow" })
            {
                Assert.Null(Named(name).Attribute("PointerMoved"), name);
                Assert.Null(Named(name).Attribute("PointerExited"), name);
            }
            foreach (var name in new[] { "PlayMotion", "MuteMotion" })
                Assert.Equal(2, Named(name).Elements(ui + "FontIcon").Count(), name);
            Assert.Null(Named("CloseGlyph").Attribute("Foreground"));
            var input = File.ReadAllText(Path.Combine(views, "PlayerPage.Input.cs"));
            Assert.Contains("transport.Append(BackButton).Append(MuteButton)", input);
            Assert.Contains("button.Resources[\"ButtonForegroundDisabled\"] = disabled;", input);
            foreach (var icon in buttons.Concat([Named("PinButton"), Named("MinimizeButton"), Named("MaximizeButton"),
                Named("BackButton"), Named("MuteButton"), Named("CloseButton")]).SelectMany(button => button.Descendants())
                .Where(element => element.Name.LocalName is "FontIcon" or "PathIcon"))
                Assert.Null(icon.Attribute("Foreground"));
            Assert.DoesNotContain("SetStripGlyphInk", input);
            Assert.DoesNotContain("SetTransportGlyphInk", input);
            var pinProbe = File.ReadAllText(Path.Combine(views, "..", "ShellNavigationProbe.PlayerPin.cs"));
            Assert.Contains("await PlayerButtonInkAsync(page);", pinProbe);
            foreach (var name in new[] { "Title", "Subtitle" })
            {
                var plate = Named(name + "Box");
                Assert.Equal("{StaticResource PlayerGlassTopBrush}", (string?)plate.Attribute("Background"));
                Assert.Equal("False", (string?)plate.Attribute("IsHitTestVisible"));
                var layers = plate.Element(ui + "Grid")?.Elements().ToArray()
                    ?? throw new InvalidOperationException($"{name} 缺少亮底上的字形影子");
                Assert.Equal(2, layers.Length);
                Assert.Equal(Named(name + "Ink"), layers[0]);
                Assert.Equal("False", (string?)layers[0].Attribute("IsHitTestVisible"));
                Assert.Equal(Named(name + "Text"), layers[1]);
                Assert.Contains($"TextInk.Attach({name}Ink, {name}Text,", constructor);
            }
            var shadows = File.ReadAllText(Path.Combine(views, "PlayerPage.Ink.cs"));
            Assert.Contains("? PinInkBlur : ButtonInkBlur;", shadows);
            Assert.Contains("private const double GlyphInkBlur = 5;", shadows);
            Assert.Contains("TextInk.Attach(SpeedInk, SpeedReadout, GlyphInkBlur);",
                File.ReadAllText(Path.Combine(views, "PlayerPage.InlineSpeed.cs")));
            Assert.Contains("Math.Abs(shadow.BlurRadius - 2)", pinProbe);
            Assert.Contains("Require(failures.Count == 0", pinProbe);
            Assert.Contains("ProbePlayerChromeSlice(page);", pinProbe);
            var start = pinProbe.IndexOf("private void ProbePlayerChromeSlice(", StringComparison.Ordinal);
            var end = pinProbe.IndexOf("private async Task PlayerButtonInkAsync(", StringComparison.Ordinal);
            Assert.True(start > 0 && end > start);
            var slice = pinProbe[start..end];
            Assert.True(slice.IndexOf("page.ProbeRailFade();", StringComparison.Ordinal) >= 0
                && slice.IndexOf("page.ProbeRailFade();", StringComparison.Ordinal) < slice.IndexOf("page.ShowChromeForShot(", StringComparison.Ordinal));
            foreach (var required in new[] { "page.ProbeClearance();", "missing = page.ProbeGlyphInk();",
                "finally { list.Insert(index, pin); }", "restored = page.ProbeGlyphInk();", "!missing.Ok && restored.Ok",
                "chrome.WindowFocused = false;", "chrome.WindowFocused = focused;", "player-chrome-slice.txt" })
                Assert.Contains(required, slice);
            foreach (var excluded in new[] { "ShellSelfCheck", "ResizeProbeClient(", "SetCursorPos(", "SetFullscreen(", "PlayAsync(" })
                Assert.DoesNotContain(excluded, slice);
            var chromeSlice = File.ReadAllText(Path.Combine(views, "PlayerPage.SelfCheck.Chrome.cs"));
            Assert.Equal(2, chromeSlice.Split("CheckMuteShape(40, 2);").Length - 1);
            Assert.Contains("CheckMuteShape(52, 3);", chromeSlice);
            Assert.Contains("wrongSizeRejected && wrongRadiusRejected", chromeSlice);
            Assert.Contains("transport.Contains(BitrateButton)", chromeSlice);
            Assert.Contains("comparedStates == glyphSets.Count * 5 && neighborMismatchRejected", chromeSlice);
        });

        TestHarness.Test("播放控件取景接管并恢复框架三键，匿名图保留正常输入，命令行仍可采样悬停态", () =>
        {
            var shell = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell");
            var chrome = File.ReadAllText(Path.Combine(shell, "Views", "PlayerPage.Chrome.cs"));
            Assert.Contains("ShowChromeForShot(string? state, bool sampleMinimize = true)", chrome);
            var early = chrome.IndexOf("if (!sampleMinimize) return;", StringComparison.Ordinal);
            Assert.True(early > 0 && early < chrome.IndexOf("VisualStateManager.GoToState(MinimizeButton", StringComparison.Ordinal));
            var transport = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.PlayerTransport.cs"));
            Assert.Contains("window.PlaybackTitleBar = true;", transport);
            Assert.Contains("window.UsesCustomTitleBar && window.PlaybackTitleBar && current is (0, 0)", transport);
            Assert.Contains("return new ProbePageScope(Restore);", transport);
            Assert.Contains("window.PlaybackTitleBar = previous;", transport);
            Assert.Contains("restored == before", transport);
            foreach (var name in new[] { "PlayerPin", "PlayerSkip", "PlayerSpeed", "PlayerTransport", "PlayerQueue",
                "HdrPlayback", "DanmakuHeat", "TransportMotion", "ChapterPointer" })
            {
                var probe = File.ReadAllText(Path.Combine(shell, $"ShellNavigationProbe.{name}.cs"));
                var hosts = probe.Split('\n').Select(line => line.Trim())
                    .Where(line => line.StartsWith("using var playerTitle = UsePlayerProbeTitleBar(", StringComparison.Ordinal)).ToList();
                Assert.Equal(1, hosts.Count, name);
                Assert.Equal(1, hosts.Count(line => line == "using var playerTitle = UsePlayerProbeTitleBar();"), name);
                var shots = probe.Split('\n').Where(line => line.Contains("page.ShowChromeForShot(", StringComparison.Ordinal)).ToList();
                Assert.True(shots.Count > 0 && shots.All(line => line.Contains("sampleMinimize: false", StringComparison.Ordinal)), name);
            }
        });

        TestHarness.Test("集成播放页的七个按钮菜单与键盘倍速菜单各注册一次，画面右键仍走独立规则", () =>
        {
            var views = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views");
            var page = File.ReadAllText(Path.Combine(views, "PlayerPage.xaml.cs"));
            Assert.Contains("WireTransportMenus();", page);
            Assert.Contains("PictureMenu.Opened += (_, _) => HoldPictureMenu(true);", page);
            Assert.Contains("PictureMenu.Closed += (_, _) => HoldPictureMenu(false);", page);

            var markup = XDocument.Load(Path.Combine(views, "PlayerPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var bar = markup.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "Bar");
            var menus = bar.Descendants(bar.Name.Namespace + "Button.Flyout")
                .Select(element => element.Elements().Single().Attribute(x + "Name")!.Value).Order(StringComparer.Ordinal);
            var input = File.ReadAllText(Path.Combine(views, "PlayerPage.MenuInput.cs"));
            var wire = input.Split("private void WireTransportMenus()", StringSplitOptions.None)[1].Split("\n    }", StringSplitOptions.None)[0];
            var registered = wire.Split("_transportMenus = [", StringSplitOptions.None)[1].Split(']')[0]
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Order(StringComparer.Ordinal);
            const string expected = "AudioMenu,BitrateMenu,ChapterMenu,EpisodeMenu,SpeedWheelFlyout,SubtitleMenu,VersionMenu";
            Assert.Equal(expected, string.Join(',', menus));
            Assert.Equal(expected + ",_speedMenu", string.Join(',', registered));
            Assert.Contains("flyout.Opened += (_, _) => RefreshTransportMenuHold();", wire);
            Assert.Contains("flyout.Closed += (_, _) => RefreshTransportMenuHold();", wire);
        });

        TestHarness.Test("集成码率菜单：本次打开的选项经统一输入检查后再切换码率", () =>
        {
            var menus = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views", "PlayerPage.Menus.cs"));
            var opening = menus.Split("private void OnBitrateMenuOpening(", StringSplitOptions.None)[1].Split("\n    }", StringSplitOptions.None)[0];
            Assert.Contains("var input = BeginMenuInput(BitrateMenu);", opening);
            Assert.Contains("input.Bind(row, () => ViewModel.Bitrates.Select(choice));", opening);
            Assert.DoesNotContain(".Click +=", opening);
        });

        TestHarness.Test("集成倍速菜单：键盘单选校验本轮归属，窄窗章节用底栏定位", () =>
        {
            var views = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views");
            var menus = File.ReadAllText(Path.Combine(views, "PlayerPage.Menus.cs"));
            var speed = menus.Split("private MenuFlyout BuildSpeedMenu()", StringSplitOptions.None)[1].Split("\n    }", StringSplitOptions.None)[0];
            Assert.Contains("var input = BeginMenuInput(_speedMenu);", speed);
            Assert.Contains("input.Bind(row, () => ViewModel.SetSpeed(speed));", speed);
            Assert.DoesNotContain(".Click +=", speed);
            var input = File.ReadAllText(Path.Combine(views, "PlayerPage.MenuInput.cs"));
            Assert.Contains("ChapterButton.Visibility == Visibility.Visible ? ChapterButton : Bar", input);
        });

        TestHarness.Test("字幕和选集先唤醒控制条再定位菜单，窄窗仍可从底栏打开", () =>
        {
            var shell = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell");
            var menu = File.ReadAllText(Path.Combine(shell, "Views", "PlayerPage.Menus.cs"));
            var open = menu.Split("private void OpenSelectionMenu(", StringSplitOptions.None)[1].Split("\n    }", StringSplitOptions.None)[0];
            var wake = open.IndexOf("_chrome.WakeFully(Now)", StringComparison.Ordinal);
            var layout = open.IndexOf("UpdateLayout();", StringComparison.Ordinal);
            var show = open.IndexOf("menu.ShowAt(anchor", StringComparison.Ordinal);
            Assert.True(wake >= 0 && layout > wake && show > layout, "折叠的控制条应先恢复布局再打开菜单");
            Assert.Contains("? button : Bar", open);
        });

        TestHarness.Test("播放器多版本场景沿用匿名拒播边界和真实菜单按钮，不注入桌面按键", () =>
        {
            var shell = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell");
            var probe = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.PlayerVersionMenu.cs"));
            Assert.Contains("using var playerTitle = UsePlayerProbeTitleBar();", probe);
            Assert.Contains("page.ShowChromeForShot(null, sampleMinimize: false)", probe);
            Assert.Contains("new ButtonAutomationPeer(button).Invoke()", probe);
            Assert.Contains("allowPlayback: false", probe);
            Assert.DoesNotContain("SendInput", probe);
            Assert.Contains("PlayerVersionMenuAsync, 45, section: ShellProbeSections.Playback", File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.cs")));
            Assert.Contains("ShellNavigationProbe.PlayerVersionMenu.cs", File.ReadAllText(Path.Combine(shell, "Probes.Exclude.props")));
        });

        TestHarness.Test("自检媒体库视图：只轮巡 Emby 的七种，不掺入 Jellyfin 专属布局", () =>
        {
            var root = RepositoryRoot();
            var text = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "LibraryPage.xaml.cs"));
            Assert.Contains("foreach (var view in LibraryDisplayCatalog.EmbyViews)", text);
            Assert.DoesNotContain("foreach (var view in Enum.GetValues<LibraryView>())", text);
            Assert.Equal(7, Momoka.Emby.LibraryDisplayCatalog.EmbyViews.Count);
        });
        TestHarness.Test("播放器键位：退出和两类提示走可重绑目录，预览接线先于焦点控件", () =>
        {
            var views = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views");
            var code = File.ReadAllText(Path.Combine(views, "PlayerPage.Input.cs"))
                + "\n" + File.ReadAllText(Path.Combine(views, "PlayerPage.InputRecovery.cs"));

            Assert.Contains("ShortcutCatalog.Lookup(ViewModel.ShortcutBindings, stroke, ViewModel.SkipOffered, NoticeShown)", code);
            Assert.Contains("[ShortcutCatalog.ExitPlayback] = ExitFullscreenOrStop", code);
            Assert.Contains("[ShortcutCatalog.DismissNotice] = () => _shell?.DismissNotice()", code);
            Assert.Contains("[ShortcutCatalog.DismissSkip] = () => ViewModel.DismissSkip()", code);
            Assert.Contains("[ShortcutCatalog.TakeSkip] = () => ViewModel.TakeSkip()", code);
            Assert.DoesNotContain("fixedFallback", code);
            Assert.Contains("respectFocusedControl: true", code);
            Assert.Contains("ReleaseShortcutKey(e.Key, e.KeyStatus.IsExtendedKey, out var wake)", code);
            Assert.Contains("ViewModel.ReleaseSeekKey((int)key)", code);
            var page = File.ReadAllText(Path.Combine(
                RepositoryRoot(), "src", "Momoka.Shell", "Views", "PlayerPage.xaml.cs"));
            Assert.Contains("PreviewKeyDown += OnPreviewShortcut;", page);
            Assert.Contains("PreviewKeyUp += OnPreviewShortcutKeyUp;", page);
            Assert.DoesNotContain("AddHandler(KeyDownEvent", page);
            var shell = File.ReadAllText(Path.Combine(views, "ShellPage.xaml.cs"));
            Assert.Contains("Toast.PreviewKeyDown += Player.OnPreviewShortcut;", shell);
            Assert.Contains("Toast.PreviewKeyUp += Player.OnPreviewShortcutKeyUp;", shell);

            // 焦点掉出 XAML 岛时，钩子需转发按下和松开。未绑定的按键也要能取消待定修饰键。
            var host = File.ReadAllText(Path.Combine(
                RepositoryRoot(), "src", "Momoka.Shell", "Windowing", "HostWindow.cs"));
            Assert.Contains("vk is > 0 and <= 0xFF", host);
            Assert.Contains("sink.Handle(vk, extended, released)", host);
            Assert.Contains("code == HcAction", host);
        });
        TestHarness.Test("快捷键派发：音量滑条未改绑的方向键仍归滑条自己", () =>
        {
            // 焦点优先级由匿名回归执行，主测试另外钉住 XamlRoot 查询和页面可见性。
            var views = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views");
            var input = File.ReadAllText(Path.Combine(views, "PlayerPage.Input.cs"))
                + "\n" + File.ReadAllText(Path.Combine(views, "PlayerPage.InputRecovery.cs"));
            // WinUI 3 的无参 GetFocusedElement() 恒返回 null（靠 CoreWindow 的 API 桌面岛没有），
            // 只能走 XamlRoot 重载。用错时窗口键盘兜底永远以为「岛内没人接键」，会把播放器快捷键里
            // 的字母从搜索框手里抢走（2026-11-25 用户报搜索框无法直接输入字母）。
            Assert.Contains("FocusManager.GetFocusedElement(root)", input);
            Assert.DoesNotContain("FocusManager.GetFocusedElement() is", input);
            // 播放层不在屏上时一概不接键，浏览页的输入框才拿得回自己的字母。
            Assert.Contains("Visibility == Visibility.Visible", input);

            var page = File.ReadAllText(Path.Combine(
                RepositoryRoot(), "src", "Momoka.Shell", "Views", "PlayerPage.xaml.cs"));
            Assert.DoesNotContain("VolumeSlider.AddHandler", page);
        });
        TestHarness.Test("服务器渲染计数：按实际模板根标识，不依赖框架容器类型", () =>
        {
            var root = RepositoryRoot();
            var xaml = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "ServersPage.xaml"));
            var code = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "ServersPage.xaml.cs"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var page = XDocument.Parse(xaml);
            foreach (var (key, type) in new[] { ("AccountTemplate", "Border"), ("ServerTemplate", "Grid") })
            {
                var template = page.Descendants().Single(node => node.Name.LocalName == "DataTemplate"
                    && node.Attribute(x + "Key")?.Value == key);
                var row = template.Elements().Single();
                Assert.Equal(type, row.Name.LocalName);
                Assert.Equal("{x:Bind}", row.Attribute("Tag")?.Value);
            }
            Assert.Contains("FrameworkElement { Tag: ServerRow }", code);
            Assert.Contains("FrameworkElement { Tag: AccountRow }", code);
            Assert.DoesNotContain("ServerPrimaryAccount", code);
            Assert.DoesNotContain("ItemsSource=\"{x:Bind Others}\"", xaml);
        });
        TestHarness.Test("集页首屏检查：无静止描边且仍检查内容次序与可视范围", () =>
        {
            var root = RepositoryRoot();
            var code = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "DetailPage.xaml.cs"));
            Assert.Contains("var bareFrame = !Rings(EpisodePanel);", code);
            Assert.Contains("ok &= order && below && bareFrame;", code);
            Assert.Contains("ok &= inside || !roomy;", code);
        });
        TestHarness.Test("窄窗控制条：不足以显示倍速条时保留播放和右侧操作", () =>
        {
            var code = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views", "PlayerPage.Transport.cs"));
            Assert.Contains("FullscreenTransportCell : WindowTransportCell", code);
            Assert.Contains("var logicalWidth = width / ChromeFactor;", code);
            Assert.Contains("var compact = logicalWidth < 680;", code);
            Assert.Contains("var tiny = logicalWidth < 520;", code);
            Assert.Contains("DanmakuButton.Visibility == Visibility.Visible ? cell + gap : 0", code);
            Assert.Contains("SpeedStrip.Width > speedRoom", code);
            Assert.Contains("SpeedStrip.Visibility = Visibility.Collapsed", code);
        });
        TestHarness.Test("版本按钮：悬停提示与可访问名称统一为短句「切换版本」", () =>
        {
            // 2026-12-11 用户令：原先那句「这个条目的其他版本（4K / 1080p / 导演剪辑版），换版后从当前位置
            // 接着放」太长，悬停提示简化为「切换版本」，与可访问名称同一句；中英文资源同步。
            var root = RepositoryRoot();
            var document = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Views", "PlayerPage.xaml"));
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            var button = document.Descendants().Single(element => element.Name.LocalName == "Button"
                && element.Attribute(xaml + "Name")?.Value == "VersionButton");
            Assert.Equal("PlayerPage_VersionButton", button.Attribute(xaml + "Uid")?.Value);
            foreach (var (locale, expected) in new[] { ("zh-Hans", "切换版本"), ("en-US", "Switch version") })
            {
                var resources = XDocument.Load(Path.Combine(root, "src", "Momoka.Shell", "Strings", locale, "Resources.resw"));
                foreach (var property in new[]
                {
                    "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
                    "[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip"
                })
                    Assert.Equal(expected, resources.Descendants("data").Single(element =>
                        element.Attribute("name")?.Value == "PlayerPage_VersionButton." + property).Element("value")?.Value);
            }
        });

        TestHarness.Test("暂停/播放徽标：136 的方框外面套着两档用的 Viewbox", () =>
        {
            // 用户令 2026-11-17「点击屏幕暂停/开始时出现的图标全屏时要放大 1.3 倍」。形状是 PulseArt 里写死的
            // 136 坐标，不吃字号，所以大档只能落在外面那层框上（与置顶那颗图钉的 PinGlyphBox 同一个手法）。
            // 崩起来是静默的：Viewbox 被谁去掉、或者 Canvas 的宽高跟着被挪走，屏上那颗徽标就永远是窗口档那一档
            // 大小，编译、单测与自检以外的任何一条路都看不出来。
            var document = XDocument.Load(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views", "PlayerPage.xaml"));
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

            var badge = document.Descendants()
                .Single(element => element.Name.LocalName == "Border" && element.Attribute(xaml + "Name")?.Value == "PulseBadge");

            // 属性元素（Border.RenderTransform）也是 XML 的子元素，所以按名字挑那颗 Viewbox。
            var box = badge.Elements().Single(element => element.Name.LocalName == "Viewbox");
            Assert.Equal("PulseZoomBox", box.Attribute(xaml + "Name")?.Value);
            Assert.Equal("Uniform", box.Attribute("Stretch")?.Value);

            // 宽高就是这一档的方框，初值必须是窗口档 —— 只 build 不经过 ApplyPulseScale 的那几条路（探针、
            // --show-osd）也还是对的。
            Assert.Equal(PulseArt.Box.ToString(), box.Attribute("Width")?.Value);
            Assert.Equal(PulseArt.Box.ToString(), box.Attribute("Height")?.Value);

            var canvas = box.Elements().Single(element => element.Name.LocalName == "Canvas");
            Assert.Equal("PulseArtBox", canvas.Attribute(xaml + "Name")?.Value);
            Assert.Equal(PulseArt.Box.ToString(), canvas.Attribute("Width")?.Value);
            Assert.Equal(PulseArt.Box.ToString(), canvas.Attribute("Height")?.Value);
            Assert.Equal("Path", canvas.Elements().Single().Name.LocalName);
        });

        TestHarness.Test("暂停/播放徽标：全屏/最大化档挂在 ApplyTitleScale 上，倍率就是那 1.3", () =>
        {
            var root = RepositoryRoot();
            var code = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "PlayerPage.Chrome.cs"));

            // 两档的方框：窗口档就是 PulseArt 认过的那一档，大档乘 1.3 —— 与浮层其余控件同一把尺。
            Assert.Contains("private const double WindowPulseBox = PulseArt.Box;", code);
            Assert.Contains("private const double FullscreenPulseBox = PulseArt.Box * 1.3;", code);

            // 摆的是 Viewbox，不是 PulseScale（那是 PulseStoryboard 的动画属性，摆上去一帧就被抹掉）。
            Assert.Contains("PulseZoomBox.Width = box;", code);
            Assert.Contains("PulseZoomBox.Height = box;", code);
            Assert.DoesNotContain("PulseScale.ScaleX = box", code);

            // 进出全屏与进页面只有 ApplyTitleScale 一条路 —— 它不带这一档，全屏时徽标就不跟着长。
            Assert.Contains("ApplyPulseScale(fullscreen);", code);
        });

        TestHarness.Test("独占快捷键：默认动作完整且清除旧键与新增键同时下发", () =>
        {
            var defaults = VideoWindowShortcuts.Bindings(new Dictionary<string, string>());
            var nativeActions = ShortcutCatalog.Actions.Where(action => action.Id != ShortcutCatalog.DismissNotice && !ShortcutCatalog.IsBrowsing(action.Id)).ToArray();
            Assert.Equal(nativeActions.Length, defaults.Count);
            Assert.True(nativeActions.Where(action => !ShortcutCatalog.IsSkipPrompt(action.Id))
                .All(action => defaults.Values.Contains(action.Id)));
            Assert.Equal("", defaults["ENTER"]);
            Assert.Equal("", defaults["DEL"]);
            Assert.Equal(ShortcutCatalog.ExitPlayback, defaults["ESC"]);
            var offered = VideoWindowShortcuts.Bindings(new Dictionary<string, string>(), skipOffered: true);
            Assert.True(nativeActions.All(action => offered.Values.Contains(action.Id)));
            Assert.False(offered.Values.Contains(ShortcutCatalog.DismissNotice));
            Assert.Equal(ShortcutCatalog.TakeSkip, offered["KP_ENTER"]);
            var changed = VideoWindowShortcuts.Bindings(new Dictionary<string, string>
            {
                ["toggle-pause"] = "Ctrl+F9",
                ["toggle-fullscreen"] = ""
            });
            Assert.Equal("", changed["SPACE"]);
            Assert.Equal("", changed["f"]);
            Assert.Equal("toggle-pause", changed["Ctrl+F9"]);
            Assert.Equal(ShortcutCatalog.ExitPlayback, changed["ESC"]);
            Assert.Equal("", changed["ENTER"]);
            Assert.Equal("", changed["DEL"]);
        });
        TestHarness.Test("独占快捷键：大小写修饰符及标点只走受支持的键名", () =>
        {
            Assert.Equal("Z", VideoWindowShortcuts.Key(new KeyStroke("Z", false, false, true)));
            Assert.Equal("Ctrl+Alt+F12", VideoWindowShortcuts.Key(new KeyStroke("F12", true, true, false)));
            Assert.Equal("[", VideoWindowShortcuts.Key(new KeyStroke("BracketLeft", false, false, false)));
            Assert.Equal("F24", VideoWindowShortcuts.Key(new KeyStroke("F24", false, false, false)));
            Assert.Equal("KP7", VideoWindowShortcuts.Key(new KeyStroke("NumPad7", false, false, false)));
            Assert.Equal("KP_ENTER", VideoWindowShortcuts.Key(new KeyStroke("NumPadEnter", false, false, false)));
            Assert.Equal("VOLUME_UP", VideoWindowShortcuts.Key(new KeyStroke("VolumeUp", false, false, false)));
            Assert.Null(VideoWindowShortcuts.Key(new KeyStroke("VkFF", false, false, false)),
                "当前 Windows mpv 窗口输入不支持通用 VK 别名");
            Assert.Equal("RECORD", VideoWindowShortcuts.Key(new KeyStroke("MediaRecord", false, false, false)));
            Assert.Equal("FORWARD", VideoWindowShortcuts.Key(new KeyStroke("MediaFastForward", false, false, false)));
            Assert.Null(VideoWindowShortcuts.Key(new KeyStroke("x;quit", false, false, false)));
        });
        TestHarness.Test("快捷键令牌：常用特殊键、数字键盘与键盘范围按预期生成", () =>
        {
            Assert.Equal("NumPad7", ShortcutKeyCatalog.Token(0x67));
            Assert.Equal("NumPadAdd", ShortcutKeyCatalog.Token(0x6B));
            Assert.Equal("F24", ShortcutKeyCatalog.Token(0x87));
            Assert.Equal("CapsLock", ShortcutKeyCatalog.Token(0x14));
            Assert.Equal("VolumeUp", ShortcutKeyCatalog.Token(0xAF));
            Assert.Equal("BrowserBack", ShortcutKeyCatalog.Token(0xA6));
            Assert.Equal("Semicolon", ShortcutKeyCatalog.Token(0xBA));
            Assert.Equal("Slash", ShortcutKeyCatalog.Token(0xBF));
            Assert.Equal("Backslash", ShortcutKeyCatalog.Token(0xDC));
            Assert.Equal("Oem8", ShortcutKeyCatalog.Token(0xDF));
            Assert.Equal("OemClear", ShortcutKeyCatalog.Token(0xFE));
            Assert.Equal("Vk88", ShortcutKeyCatalog.Token(0x88));
            Assert.Equal("VkE3", ShortcutKeyCatalog.Token(0xE3));
            Assert.Equal("NumPadLeft", ShortcutKeyCatalog.Token(0x25));
            Assert.Equal("Left", ShortcutKeyCatalog.Token(0x25, extended: true));
            Assert.Equal("NumPadEnter", ShortcutKeyCatalog.Token(0x0D, extended: true));
            Assert.Equal("Enter", ShortcutKeyCatalog.Token(0x0D));
            Assert.Null(ShortcutKeyCatalog.Token(0));
            Assert.True(Enumerable.Range(1, 0xFF).All(code => ShortcutKeyCatalog.Token(code) is not null),
                "每个可见的 Windows VirtualKey 都必须能录制成一个 token");
            Assert.Equal("NumPadSeparator", ShortcutKeyCatalog.Token(0x6C));
        });

        TestHarness.Test("独占快捷键：宿主只接受已知动作不接受任意命令", () =>
        {
            foreach (var action in ShortcutCatalog.Actions)
                if (ShortcutCatalog.IsBrowsing(action.Id))
                    Assert.Null(VideoWindowContract.Parse([VideoWindowContract.Shortcut, action.Id]));
                else Assert.NotNull(VideoWindowContract.Parse([VideoWindowContract.Shortcut, action.Id]));
            Assert.Null(VideoWindowContract.Parse([VideoWindowContract.Shortcut, "quit"]));
            Assert.Null(VideoWindowContract.Parse([VideoWindowContract.Shortcut, "seek 20"]));
        });

        TestHarness.Test("播放器菜单：同一行号不得跨菜单或重开复用", () =>
        {
            var first = new VideoMenuSnapshot<string>(["A1", "A2"]);
            var second = new VideoMenuSnapshot<string>(["B1", "B2"]);
            var value = first.ValueAt(1);
            Assert.True(first.TryResolve(value, out var selected));
            Assert.Equal("A2", selected);
            Assert.False(second.TryResolve(value, out _));
            Assert.False(first.TryResolve("2", out _));
        });

        TestHarness.Test("播放器菜单：列表原地替换不改旧菜单的条目快照", () =>
        {
            var items = new List<string> { "A1", "A2" };
            var menu = new VideoMenuSnapshot<string>(items);
            var value = menu.ValueAt(1);
            items[1] = "B2";
            Assert.True(menu.TryResolve(value, out var selected));
            Assert.Equal("A2", selected);
            Assert.False(menu.TryResolve(value[..33] + "3", out _));
            Assert.False(menu.TryResolve(value[..33] + "0", out _));
            Assert.False(VideoMenuSnapshot<string>.IsSelection(value + ";quit"));
        });

        TestHarness.Test("播放器菜单：契约接受带快照的选择且拒绝损坏的值", () =>
        {
            var menu = new VideoMenuSnapshot<string>(["A"]);
            var value = menu.ValueAt(0);
            foreach (var key in new[] { VideoWindowContract.EpisodeIndex, VideoWindowContract.VersionIndex, VideoWindowContract.MenuIndex })
            {
                Assert.NotNull(VideoWindowContract.Parse([key, value]));
                Assert.Null(VideoWindowContract.Parse([key, "not-a-snapshot:1"]));
                Assert.Null(VideoWindowContract.Parse([key, value + " extra"]));
            }
        });

        TestHarness.Test("播放器输入：静止位置重报不延后首次隐藏", () =>
        {
            var chrome = new ChromeReveal();
            chrome.Pointer(500, 1000, ChromePart.None, -1, 1000);
            for (var now = 1100; now <= 2000; now += 100)
                chrome.Pointer(500, 1000, ChromePart.None, -1, now, moved: false);
            Assert.True(chrome.CursorHidden);
            Assert.Equal(1000L, chrome.IdleAgo(2000));
        });

        TestHarness.Test("播放器输入：静止重排不撤掉键盘反馈宽限", () =>
        {
            var chrome = new ChromeReveal();
            chrome.Pointer(500, 1000, ChromePart.None, -1, 1000);
            chrome.WakeFully(2000);
            chrome.Pointer(400, 800, ChromePart.None, -1, 2100, moved: false);
            Assert.Equal(new ChromeState(true, true, true), chrome.State);
            chrome.Tick(2000 + ChromeReveal.GraceMilliseconds);
            Assert.Equal(new ChromeState(false, false, false), chrome.State);
        });

        TestHarness.Test("播放器输入：真移动仍取消键盘反馈并唤醒光标", () =>
        {
            var chrome = new ChromeReveal();
            chrome.Pointer(500, 1000, ChromePart.None, -1, 1000);
            chrome.Tick(2000);
            Assert.True(chrome.CursorHidden);
            chrome.WakeFully(2100);
            chrome.Pointer(500, 1000, ChromePart.None, -1, 2200, moved: true);
            Assert.False(chrome.CursorHidden);
            Assert.Equal(new ChromeState(false, false, false), chrome.State);
        });

        TestHarness.Test("播放器输入：控件本体保留光标但唤出带不保留", () =>
        {
            var chrome = new ChromeReveal();
            chrome.Pointer(950, 1000, ChromePart.Bar, -1, 1000);
            chrome.Pointer(950, 1000, ChromePart.Bar, -1, 3000, moved: false);
            Assert.False(chrome.CursorHidden);
            Assert.True(chrome.State.Bar);
            chrome.Pointer(850, 1000, ChromePart.None, -1, 3001, moved: false);
            Assert.True(chrome.CursorHidden);
            Assert.True(chrome.State.Bar);
        });

        TestHarness.Test("集成置顶图钉：同一外轮廓挖出中空双轮廓", () =>
        {
            // 2026-12-18 用户令「把播放页面的置顶按钮的图标改成中空的，顺便改下阴影」：外轮廓与 9.793×14 的
            // 墨框一个数没动，只在里面多挖一条内孔（F0 偶奇填充、两条子路径）；退回实心、改错填充规则、内孔
            // 不居中或外框被撑大都在这里拦住。
            var document = XDocument.Load(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views", "PlayerPage.xaml"));
            XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
            XElement Named(string name) => document.Descendants().Single(element => element.Attribute(xaml + "Name")?.Value == name);
            var glyph = Named("PinGlyph");
            Assert.Equal("PathIcon", glyph.Name.LocalName);
            Assert.Equal("9.793", glyph.Attribute("Width")?.Value);
            Assert.Equal("14", glyph.Attribute("Height")?.Value);
            var data = glyph.Attribute("Data")?.Value ?? string.Empty;
            Assert.True(data.StartsWith("F0 M 9.793 7.624 ", StringComparison.Ordinal), "置顶图钉应是偶奇填充，且外轮廓起点不变");
            Assert.Equal(2, data.Count(character => character == 'M'));
            const string hole = " Z M 3.303 1.38 V 4.897 C 3.303 5.95 2.68 6.82 2.347 7.213 H 7.446 "
                + "C 7.113 6.82 6.49 5.95 6.49 4.897 V 1.38 Z";
            Assert.True(data.EndsWith(hole, StringComparison.Ordinal), "置顶图钉的内孔轮廓或镜像位置不对");
            // 2026-12-18 用户令「感觉图标有点偏小了」：几何坐标框（PathIcon 与 Data）仍是 9.793×14，显示框
            // （PinGlyphBox）等比放大 1.2 倍到 11.75×16.8（全屏档 15.275×21.84 由 ApplyWindowGlyphScale 摆）。
            var box = Named("PinGlyphBox");
            Assert.Equal("11.75", box.Attribute("Width")?.Value);
            Assert.Equal("16.8", box.Attribute("Height")?.Value);
        });

        TestHarness.Test("集成置顶图钉：影子收紧并跟随姿势重摆", () =>
        {
            // 中空轮廓照通用那档 5／0.9 会把孔糊成一团灰，这一颗单独收紧；姿势变角度（RotateTransform）不触发
            // SizeChanged，SetPinned 拨完角度必须调 RefreshGlyphInk，TextInk 必须把精灵的旋转按
            // TransformToVisual 摆上并留下 Refresh 入口 —— 否则影子停在初次落位那一格，或与图钉转反方向。
            // Composition 的 RotationAngle 是弧度：2026-12-18 第一次改完把 35 写进 RotationAngle，实际转了
            // 35 rad ≈ 205°，实屏斜着时影子整颗倒过来（用户截图「斜着的时候阴影对不上」）；必须写
            // RotationAngleInDegrees，这里连弧度属性不许再出现一起钉住。
            var views = Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "Views");
            var ink = File.ReadAllText(Path.Combine(views, "PlayerPage.Ink.cs"));
            Assert.Contains("internal const double PinInkBlur = 2.2;", ink);
            Assert.Contains("internal const float PinInkOpacity = 0.65f;", ink);
            Assert.Contains("TextInk.AttachGlyph(host, source, InkBlurOf(button), InkOpacityOf(button));", ink);
            Assert.Contains("TextInk.Refresh(host)", ink);
            Assert.Contains("RefreshGlyphInk(PinButton);", File.ReadAllText(Path.Combine(views, "PlayerPage.Input.cs")));
            var textInk = File.ReadAllText(Path.Combine(views, "TextInk.cs"));
            Assert.Contains("Placements.Add(host, Place);", textInk);
            Assert.Contains("sprite.RotationAngleInDegrees = (float)angle;", textInk);
            Assert.DoesNotContain("sprite.RotationAngle =", textInk, "Composition 的 RotationAngle 是弧度，写度数会让影子转过约 205°");
            Assert.Contains("sprite.RotationAngleInDegrees, shadow.BlurRadius", ink);
            Assert.Contains("internal static void Refresh(FrameworkElement host)", textInk);
        });
    }
}
