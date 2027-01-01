using System.Text.RegularExpressions;
using System.Xml.Linq;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 界面动效接线契约（2026-12-01 动效审查批次）：程序化滚动跟随动画开关等跨页面规则。
/// 只读实际源码文本，证明调用方的接线；滚动、淡入等运行画面仍由探针与实屏验收。
/// </summary>
internal static class MotionWiringTests
{
    internal static void Register()
    {
        Test("三处文字页签的实窗核对包含 UIA、业务先行、三个档位、反向中帧和收尾", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var probe = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.PageTabs.cs"));
            foreach (var token in new[] { "ShellProbeSections.PageTabs", "new ProbeMotionScope()", "provider.Toggle()",
                "UiAnimationLevel.Full, UiAnimationLevel.Reduced, UiAnimationLevel.Off", "new[] { false, true }",
                "selectionAtStart = Selected() && Updated()", "changes() == before + 1", "clicks == 1",
                "ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), first)",
                "ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), button)",
                "middle = await SeekAsync(forward, 38)", "Close(pose, reversed)", "RequirePageTab(first)",
                "SaveProbeScreenAsync(name, PopupContaining(dialog))", "page-tab-motion.txt", "pill.UnregisterPropertyChangedCallback" })
                Assert.Contains(token, probe);
            foreach (var (source, scene) in new[] { ("Music", "music"), ("Sidebar", "subscriptions"), ("FnNasMenu", "episodes") })
            {
                var entry = File.ReadAllText(Path.Combine(shell, $"ShellNavigationProbe.{source}.cs"));
                Assert.Contains($"await ProbePageTabPairAsync(\"{scene}\"", entry);
                Assert.Contains("await WaitForPageTabAsync(", entry);
            }
        });
        Test("Shell 探针还原临时动效时不得把三个档位压成布尔值", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var probes = Directory.GetFiles(shell, "ShellNavigationProbe*.cs");
            Assert.True(probes.Length > 0);
            var lossy = new Regex(@"\b(?:var|bool)\s+\w+\s*=\s*HomeMotion\.PreferenceEnabled\s*;");
            foreach (var path in probes)
                Assert.False(lossy.IsMatch(File.ReadAllText(path)), Path.GetFileName(path) + " 只保存开关会丢失精简档和 GPU 偏好");
        });
        Test("旧 GPU 值仅供兼容，海报保留原值，普通效果只观察档位", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var views = Path.Combine(shell, "Views");
            var probe = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.PosterMotion.cs"));
            Assert.DoesNotContain("HomeMotion.UseGpuAnimations", probe);
            Assert.Contains("var gpu = HomeMotion.GpuPreferenceEnabled;", probe);
            Assert.DoesNotContain("UseGpuAnimations", File.ReadAllText(Path.Combine(views, "HomeMotion.cs")));
            foreach (var file in new[] { "ConnectedMotionTicket.cs", "DetailPage.StickyHeader.cs", "MotionPreferenceWatch.cs", "PreviewHeadingTransition.cs" })
            {
                var source = File.ReadAllText(Path.Combine(views, file));
                Assert.DoesNotContain("HomeMotion.PreferenceChanged", source);
                Assert.Contains("HomeMotion.LevelChanged +=", source);
                Assert.Contains("HomeMotion.LevelChanged -=", source);
            }
        });
        Test("不确定等待共用减动效模板，续播和时间轴的确定进度不参与切换", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var views = Path.Combine(shell, "Views");
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var styles = XDocument.Load(Path.Combine(shell, "Theme", "Styles.xaml"));
            foreach (var kind in new[] { "Bar", "Ring" })
            {
                var native = "Progress" + kind;
                var styleKey = $"EgActivity{kind}Style";
                var templateKey = $"EgStill{native}Template";
                var controls = Directory.GetFiles(views, "*.xaml").SelectMany(file => XDocument.Load(file)
                    .Descendants().Where(c => c.Name.LocalName == native).Select(c => (file, c))).ToList();
                Assert.True(controls.Count > 0);
                foreach (var (file, control) in controls)
                {
                    var mayWait = kind == "Ring" || (string?)control.Attribute("IsIndeterminate") is not (null or "False");
                    Assert.Equal(mayWait, (string?)control.Attribute("Style") == $"{{StaticResource {styleKey}}}", file);
                    if (mayWait) Assert.Null(control.Attribute("Template"));
                }
                var style = styles.Descendants().Single(c => (string?)c.Attribute(x + "Key") == styleKey);
                Assert.Equal(native, (string?)style.Attribute("TargetType"));
                var setter = style.Elements().Single(c => (string?)c.Attribute("Property") == "local:ProgressMotion.StillTemplate");
                Assert.Equal($"{{StaticResource {templateKey}}}", (string?)setter.Attribute("Value"));
                var template = styles.Descendants().Single(c => (string?)c.Attribute(x + "Key") == templateKey);
                Assert.Equal(kind == "Bar" ? "ContentControl" : native, (string?)template.Attribute("TargetType"));
                Assert.False(template.Descendants().Any(e => e.Name.LocalName is "Storyboard" or "AnimatedVisualPlayer"));
                Assert.True(template.Descendants().Attributes().Any(a => a.Value == "{TemplateBinding Foreground}"));
            }
            var stillBar = styles.Descendants().Single(c => (string?)c.Attribute(x + "Key") == "EgStillProgressBarTemplate");
            var dots = stillBar.Descendants().Single(c => c.Name.LocalName == "StackPanel");
            Assert.Equal("4", (string?)dots.Attribute("Spacing"));
            Assert.Equal(3, dots.Elements().Count());
            Assert.True(dots.Elements().All(dot => dot.Name.LocalName == "Border" && (string?)dot.Attribute("Width") == "4"
                && (string?)dot.Attribute("Background") == "{TemplateBinding Foreground}"));
            var radii = stillBar.Descendants().Attributes("CornerRadius").Select(a => a.Value).ToArray();
            Assert.Equal(4, radii.Length);
            Assert.Equal("{StaticResource EgHairlineCornerRadius}", radii[0]);
            Assert.True(radii.Skip(1).All(value => value == "{StaticResource EgProgressCornerRadius}"));
            foreach (var radiusKey in new[] { "EgHairlineCornerRadius", "EgProgressCornerRadius" })
                Assert.True(stillBar.ElementsBeforeSelf().Any(c => (string?)c.Attribute(x + "Key") == radiusKey));
            foreach (var name in new[] { "MoviePilotSubscriptionActions", "MoviePilotSubscriptionActivityView" })
                Assert.Contains("EgActivityBarStyle", File.ReadAllText(Path.Combine(views, name + ".cs")));
            var probe = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.SearchProgress.cs"));
            Assert.Contains("UsingStill(!HomeMotion.AnimationsEnabled)", probe);
            Assert.Contains("UsingStill(false) && !ring.IsIndeterminate && !bar.IsIndeterminate && bar.Value == 54", probe);
            Assert.Contains("geometry == (Bounds(ring, _root), Bounds(bar, _root), Bounds(card, _root))", probe);
        });
        Test("音乐封面双向实屏采样先清遮挡，在关联仍有效的渲染帧拍摄并释放回调", () =>
        {
            var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.MusicMotion.cs"));
            var sample = Between(source, "async Task CaptureConnectedAsync(", "async Task VerifyMusicVolumeAsync(");
            var invoke = sample.IndexOf("Invoke(button)", StringComparison.Ordinal);
            Assert.True(invoke > 0);
            Assert.Contains("SettleUnexpectedPopupsAsync([])", sample[..invoke]);
            Assert.Contains("CompositionTarget.Rendered +=", sample[..invoke]);
            Assert.Contains("CompositionTarget.Rendered -=", sample[invoke..]);
            Assert.Contains("page.IsArtworkConnected", sample);
            Assert.Contains("OpenProbePopups()", sample);
            Assert.Contains("CaptureMotionFrame(window.Handle", sample);
            Assert.Contains("frame.Pixels.Stable", sample);
            Assert.Contains("window.TopMost = previous", sample);
            Assert.DoesNotContain("Task.Delay(", sample);
            Assert.Contains("CaptureConnectedAsync(\"expand\", Get<Button>(bar, \"CoverButton\")", source);
            Assert.Contains("CaptureConnectedAsync(\"collapse\", Get<Button>(page, \"CollapseButton\")", source);
        });
        Test("资源搜索共用一个进度入场，真实提交后换进度时不重播也不移动键盘焦点", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            XNamespace local = "using:Momoka.Shell.Views";
            foreach (var page in new[] { "MoviePilotVersionsView", "MoviePilotResourcePanel", "MoviePilotSubtitlePanel" })
            {
                var view = XDocument.Load(Path.Combine(shell, "Views", page + ".xaml"));
                var host = view.Descendants(local + "MoviePilotSearchProgressView").Single();
                Assert.False(host.AncestorsAndSelf().Any(element => element.Attribute(local + "VisibilityReveal.IsEnabled") is not null));
            }
            var probe = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.SearchProgress.cs"));
            Assert.Contains("Invoke(query)", probe);
            Assert.Contains("server.Stream != previous", probe);
            Assert.Contains("ReferenceEquals(board, VisibilityReveal.CurrentBoard(card))", probe);
            Assert.Contains("query.FocusState == FocusState.Keyboard", probe);
            Assert.Contains("Bounds(query, _root) == anchor", probe);
            Assert.Equal(2, Regex.Matches(probe, @"\bpreference\.Restore\(\);").Count);
            Assert.Contains("sharedInput: true", probe);
            Assert.Contains("fixture.Actions.Plays == 0 && server.Writes == 0", probe);
        });
        Test("媒体信息失败只呈现说明图文，重试按钮保持原地且能中途触发恢复", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var page = XDocument.Load(Path.Combine(shell, "Views", "MoviePilotSubscriptionPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            XElement Named(string id) => page.Descendants().Single(node => (string?)node.Attribute(x + "Name") == id);
            var copy = Named("DetailErrorCopy");
            Assert.True(Named("DetailErrorMessage").Ancestors().Contains(copy));
            Assert.True(ReferenceEquals(copy.Parent, Named("RetryMediaDetail").Parent));
            Assert.Equal("Polite", (string?)Named("DetailErrorMessage").Attribute("AutomationProperties.LiveSetting"));
            Assert.Equal("OnRefreshDetails", (string?)Named("RetryMediaDetail").Attribute("Click"));
            var source = File.ReadAllText(Path.Combine(shell, "Views", "MoviePilotSubscriptionPage.xaml.cs"));
            Assert.DoesNotContain("new SurfaceMotion(DetailScroll)", source);
            Assert.Contains("DetailErrorState.RegisterPropertyChangedCallback(UIElement.VisibilityProperty", source);
            Assert.Contains("StopErrorMotion();", source);
            Assert.Contains("DetailErrorCopy.Loaded += OnErrorCopyLoaded", source);
            Assert.Contains("DetailErrorCopy.Loaded -= OnErrorCopyLoaded", source);
            Assert.Contains("DetailErrorCopy", source);
            var probe = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.MediaError.cs"));
            Assert.Contains("mp-media-error-motion", probe);
            Assert.Contains("CompositionTarget.Rendering -= HoldFrame", probe);
            var resume = probe.IndexOf("board.Resume()", StringComparison.Ordinal);
            var again = probe.IndexOf("server.DetailFailure = \"mismatch\"", StringComparison.Ordinal);
            Assert.True(resume > 0 && again > resume);
            Assert.Contains("hold = false;", probe[..resume]);
            Assert.Contains("hold = true;", probe[resume..again]);
            Assert.Contains("Math.Abs(y - 8)", probe);
            Assert.Contains("y > 0 && y < lastY", probe);
            Assert.Contains("InvokeSubscriptionButton(retry)", probe);
            Assert.Contains("VisualTreeHelper.FindElementsInHostCoordinates", probe);
        });
        // @ 表示按绑定的显隐属性定位，没有必要给这些面板另外加运行时名称。
        foreach (var (page, fields) in new[]
        {
            ("AniBtResourceBrowser", "ProgressList ResourcesContent NoReleases"),
            ("AniBtScrapeDialog", "ScrapeStage"),
            ("AniBtSearchPanel", "AnimeResultsView:-10 AnimeEmptyState AnimeDetailScroll:12 @NoFilteredResults"),
            ("CollectionDialog", "Empty"),
            ("CoverDialog", "Notice"),
            ("CoverPickerDialog", "Notice PreviewNotice"),
            ("DanmakuPanel", "Results CustomResults Filters"),
            ("DashboardPage", "NoticePanel"),
            ("DiagnosticsPage", "@EmptyLogs"),
            ("FnNasLibrariesPage", "@List:-10 @Editor:12 @DirectoryBrowser @PlaylistEditor"),
            ("FnNasRemovedFilesDialog", "@Empty"),
            ("FnNasSubtitleDialog", "DeleteConfirmation NoSearchResults NoTracks ServerFileArea"),
            ("FnNasUsersPage", "@List:-10 @Editor:12"),
            ("IdentifyDialog", "ResultsArea ApplyArea"),
            ("LibraryPage", "PlexFilterPanel FnNasFilterPanel @PlexFilterError @NoRecent"),
            ("MoviePilotDownloadDialog", "DownloadAdvanced DownloadMediaSearch"),
            ("MoviePilotReorganizeDialog", "MatchedPathPanel PreviewList ConfirmationPanel"),
            ("MoviePilotResourceBrowser", "SelectedFilters @NoMatches"),
            ("MoviePilotResourcePanel", "ResourceList SubtitleResults @Empty"),
            ("MoviePilotSearchPanel", "@Empty"),
            ("MoviePilotSearchProgressView", "ProgressCard"),
            ("MoviePilotSiteDialog", "NoSearchSites"),
            ("MoviePilotSeasonPicker", "@SeasonNotice @Review"),
            ("MoviePilotSeriesReorganizeDialog", "ResourcesEmpty"),
            ("MoviePilotSubscriptionEditor", "SubscriptionSitesPanel FilterGroupsPanel RemoveConfirmation"),
            ("MoviePilotSubscriptionHistoryView", "Empty"),
            ("MoviePilotSubscriptionPopularView", "@Empty @Error"),
            ("MoviePilotSubscriptionWallView", "@WallEmpty"),
            ("MoviePilotSubscriptionsPage", "EmptyState"),
            ("MoviePilotSubtitlePanel", "SubtitleMediaResults SubtitleResults @Empty"),
            ("MoviePilotVersionsView", "@Empty"),
            ("MusicPlayerPage", "@LyricsEmpty"),
            ("NotificationsPage", "@Empty"),
            ("PersonPage", "@Empty"),
            ("ServersPage", "@AggregateOptions @Discovered ServersEmptyCard"),
            ("SettingsPage", "SettingsSearchEmpty"),
            ("SignInPage", "@Address:-12 @Credential:12 @Discovered"),
            ("SubtitleDialog", "UploadDraft DeleteConfirmation Results NoSearchResults NoTracks"),
        })
            Test(page + "：步骤、临时状态和结果面板各自只有一个入场控制者", () =>
            {
                var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
                var xml = XDocument.Load(Path.Combine(views, page + ".xaml"));
                var code = string.Join("\n", Directory.EnumerateFiles(views, page + ".*cs").Select(File.ReadAllText));
                XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
                XNamespace local = "using:Momoka.Shell.Views";
                foreach (var field in fields.Split(' '))
                {
                    var parts = field.Split(':');
                    var key = parts[0];
                    var target = xml.Descendants().Single(element => key.StartsWith('@')
                        ? (string?)element.Attribute("Visibility") == $"{{x:Bind ViewModel.{key[1..]}Visibility, Mode=OneWay}}"
                        : (string?)element.Attribute(x + "Name") == key);
                    Assert.Equal("True", (string?)target.Attribute(local + "VisibilityReveal.IsEnabled"), key);
                    Assert.Equal(parts.Length > 1 ? parts[1] : null, (string?)target.Attribute(local + "VisibilityReveal.StepOffset"), key);
                    Assert.NotNull(target.Attribute("Visibility"), key + " 没有显隐条件");
                    Assert.False(target.Ancestors().Any(node => node.Name.LocalName.EndsWith("Template", StringComparison.Ordinal)),
                        key + " 不该在回收的项目模板内整排重播");
                    foreach (var property in new[] { "Opacity", "RenderTransform", "Translation", "OpacityTransition" })
                    {
                        Assert.Null(target.Attribute(property), key + " 已有 " + property);
                        Assert.False(target.Elements().Any(node => node.Name.LocalName.EndsWith("." + property, StringComparison.Ordinal)), key);
                        if (!key.StartsWith('@')) Assert.False(Regex.IsMatch(code, @"\b" + key + @"\." + property + @"\b"), key);
                    }
                    if (!key.StartsWith('@'))
                        Assert.False(Regex.IsMatch(code, @"\b(GetElementVisual|SurfaceMotion|HomeMotion\.Reveal)\(" + key + @"\b"), key);
                }
            });
        Test("货架标题保留按钮状态和系统焦点，透明热区不再运行透明度动画", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var xml = XDocument.Load(Path.Combine(views, "ShelfHead.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var style = xml.Descendants().Single(e => (string?)e.Attribute(x + "Key") == "ShelfScopeStyle");
            var grid = style.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "ScopeChrome");
            var states = grid.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "CommonStates");
            foreach (var name in new[] { "Normal", "PointerOver", "Pressed", "Disabled" })
                Assert.True(states.Elements().Any(e => (string?)e.Attribute(x + "Name") == name));
            Assert.False(grid.Descendants().Any(e => e.Name.LocalName == "Storyboard"));
            Assert.Equal("Transparent", (string?)grid.Attribute("Background"));
            Assert.True(style.Elements().Any(e => (string?)e.Attribute("Property") == "UseSystemFocusVisuals"
                && (string?)e.Attribute("Value") == "True"));
            var source = File.ReadAllText(Path.Combine(views, "ShelfHead.xaml.cs"));
            Assert.Contains("Scope.FocusState == FocusState.Keyboard", source);
            Assert.Contains("ButtonBase.IsPressedProperty", source);
            Assert.Contains("AutomationProperties.SetName(head.Scope, head.TitleText.Text)", source);
            Assert.Contains("UpdateFeedback(reset: true)", source);
            Assert.Contains("Scope.Unloaded += (_, _) => ResetFeedback();", source);
            Assert.Contains("if (!offered) head.ResetFeedback();", source);
            Assert.Contains("if (_hovered) _hover.Leave();", source);
            Assert.Contains("if (!Scope.IsEnabled) ResetFeedback();", source);
            Assert.Contains("(float)fromWidth == width", source);
            var home = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.MotionHome.cs"));
            Assert.Contains("(float)reopenedScale == .18f && reactivated is null", home);
        });
        Test("轮播真实控件覆盖档位切换、仅切 GPU 不中断及操作区落点", () =>
        {
            var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.MotionHome.cs"));
            var path = Between(source, "var completeImage = boards", "var feedback = Pending<double>()");
            Assert.Contains("ReferenceEquals(completeImage, boards[", path);
            Assert.Contains("HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, gpu)", path);
            Assert.Contains("Invoke(previous)", path);
            Assert.Contains("shortImage.Pause()", path);
            Assert.Contains("shortImage.SeekAlignedToLastTick", path);
            Assert.Contains("ReferenceEquals(shortImage, boards[", path);
            Assert.Contains("Get<long>(banner,", path);
            Assert.Contains("motion-home-reduced-screen.png", path);
            Assert.Contains("focus.FocusState != FocusState.Unfocused", path);
            Assert.Contains("fixture.Actions.Plays == 0", path);
        });
        Test("动画偏好从当前窗口的内容根开始双向 Tab 遍历，逐步核对真实焦点", () =>
        {
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.SettingsAnimation.cs"));
            var route = Between(probe, "Control[] stops =", "预期 {AutomationProperties.GetName(target)}");
            Assert.Contains("FocusNavigationDirection.Next, FocusNavigationDirection.Previous", route);
            Assert.Contains("new FindNextElementOptions { SearchRoot = page.XamlRoot.Content }", route);
            Assert.Contains("FocusManager.TryMoveFocus(direction, navigation);", route);
            Assert.Contains("FocusManager.GetFocusedElement(page.XamlRoot)", route);
            Assert.Contains("ReferenceEquals(focused, target)", route);
            Assert.DoesNotContain("target.Focus(", route);
        });
        Test("英文重启同步原生资源，两种兼容值分别验证四条中途切档与旧回调", () =>
        {
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.SettingsAnimation.cs"));
            Assert.Contains("UiLanguage.Initialize(UiLanguages.English);", probe);
            Assert.Contains("UiLanguage.Initialize(language);", probe);
            Assert.Contains("category == \"Settings category\"", probe);
            var interrupt = Between(probe, "private async Task InterruptAnimationPreferencesAsync", "private async Task ReopenAnimationSettingsAsync");
            var cases = Between(interrupt, "foreach (var gpu in new[] { true, false })", "Require(changes == 14");
            Assert.Contains("SeedAnimationCompatibility(fixture, gpu);", cases);
            Assert.Contains("await InterruptAsync(full, gpu, reduced);", cases);
            Assert.Contains("await InterruptAsync(reduced, gpu, off);", cases);
            Assert.Contains("await InterruptAsync(full, gpu, off);", cases);
            Assert.Contains("await InterruptAsync(reduced, gpu, full);", cases);
            Assert.Contains("await SelectAnimationLevelAsync(before.Combo, to, InFlightAsync, CheckAtInput);", interrupt);
            Assert.Contains("ReferenceEquals(board, observedBoard)", interrupt);
            Assert.Contains("input >= start && end >= input && end <= stopped", interrupt);
            Assert.Contains("receipt.IsFadingIn(start, input, from == reduced, observedMs, elapsed)", interrupt);
            Assert.Contains("Stopwatch.GetElapsedTime(stopped, checkedAt).TotalMilliseconds >= 160", interrupt);
            Assert.Contains("SettingsRowsProbeExecution.Read(motion) == settled && !motion.IsAnimating && changes == count + 1", interrupt);
            Assert.Contains("ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), current.Combo)", interrupt);
            Assert.Contains("saved.AnimationLevel == to && saved.GpuAnimationsEnabled == gpu", interrupt);
            Assert.Contains("!disabled.IsAnimating && receipt.Validate(began, Stopwatch.GetTimestamp(), 1, true, false, false)", interrupt);
        });
        Test("设置下拉跨帧保留父对象，选择前重验容器，实窗另验关闭和完整回收", () =>
        {
            var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.SettingsAnimation.cs"));
            Assert.Contains("await VerifyAnimationSelectionLifetimeAsync(page, fixture);", source);
            var lifetime = Between(source, "private async Task VerifyAnimationSelectionLifetimeAsync", "private static async Task<(ItemsControl Rows,");
            Assert.Equal(3, lifetime.Split("CheckUnchanged();", StringSplitOptions.None).Length);
            Assert.Contains("ReferenceEquals(error, failure)", lifetime);
            Assert.Contains("main == Stamp(paths.SettingsFile) && backup == Stamp(paths.SettingsBackupFile)", lifetime);
            Assert.Contains("saves == 0 && changes == 0 && shellChanges == 0", lifetime);
            Assert.Contains("saves == 2 && changes == 2 && shellChanges == 0", lifetime);
            Assert.Contains("service.SaveStateChanged -= Saved;", lifetime);
            var selection = Between(source, "private static async Task ChooseAnimationProbeItemAsync", "private static async Task VerifyAnimationControlsAsync");
            Assert.Contains("new ComboBoxItemDataAutomationPeer(chosen, owner)", selection);
            Assert.Contains("ReferenceEquals(combo.ContainerFromItem(chosen), target)", selection);
            Assert.Contains("ReferenceEquals(combo.ItemFromContainer(target), chosen)", selection);
            Assert.Contains("ReferenceEquals(peer.ItemsControlAutomationPeer?.Owner, combo)", selection);
            var afterWait = selection.Split("await beforeSelect();", StringSplitOptions.None)[1];
            Assert.Contains("if (!combo.IsDropDownOpen) throw", afterWait);
            Assert.Contains("checkAtInput?.Invoke();\n            selection.Select();", afterWait.ReplaceLineEndings("\n"));
            Assert.Equal(2, selection.Split("selection.Select();", StringSplitOptions.None).Length);
            Assert.Contains("GC.KeepAlive(owner);", afterWait.Split("selection.Select();", StringSplitOptions.None)[1]);
        });
        Test("元数据锁每次使用当前控件的自动化模式，截图前后折返都要保持状态和焦点", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            Assert.Contains("toggle.Click += GlyphPulse.OnIconClick", File.ReadAllText(Path.Combine(views, "EmbyMetadataDialog.xaml.cs")));
            Assert.Contains("LockToggle.Click += GlyphPulse.OnIconClick", File.ReadAllText(Path.Combine(views, "MetadataListEditor.xaml.cs")));
            var list = XDocument.Load(Path.Combine(views, "MetadataListEditor.xaml"));
            var empty = list.Descendants().Single(element => element.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "EmptyText"));
            Assert.True(empty.Attributes().Any(a => a.Name.LocalName == "VisibilityReveal.IsEnabled" && a.Value == "True"));
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.Metadata.cs"));
            Assert.Contains("FrameworkElementAutomationPeer.CreatePeerForElement(button)?.GetPattern(PatternInterface.Toggle)", probe);
            Assert.Contains("button.IsLoaded && button.IsEnabled", probe);
            Assert.Contains("FocusManager.GetFocusedElement(button.XamlRoot)", probe);
            Assert.Contains("Math.Abs(before - after) < .003", probe);
            Assert.Equal(5, probe.Split("ToggleLock();", StringSplitOptions.None).Length);
        });
        Test("字幕翻译保存状态每次完成滚动再验收，失败与恢复实际截屏前后都可见", () =>
        {
            var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.Translation.cs"));
            var capture = source.Split("async Task CaptureAsync(", StringSplitOptions.None)[1];
            Assert.Contains("await ScrollProbeAsync(scroll, scroll.VerticalOffset", capture);
            Assert.Contains("await ScrollProbeAsync(scroll, 0)", capture);
            Assert.Contains("await ScrollProbeAsync(scroll, scroll.ScrollableHeight)", capture);
            Assert.Contains("bounds.Y >= 0 && bounds.Bottom <= scroll.ViewportHeight", capture);
            var shot = capture.IndexOf("await SaveProbeScreenAsync(", StringComparison.Ordinal);
            Assert.Contains("RequireStatusVisible();", capture[..shot]);
            Assert.Contains("RequireStatusVisible();", capture[shot..]);
            Assert.DoesNotContain("scroll.ChangeView(", capture);
        });
        Test("账号菜单等弹层内的开关与滑块按钮连续三帧就绪", () =>
        {
            var menu = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.AccountMenu.cs"));
            Assert.Contains("stable == 3 && menu.IsOpen && toggle.IsLoaded && knob.IsLoaded", menu);
            Assert.Contains("PopupContaining(toggle)", menu);
        });
        Test("媒体库多选从键盘聚焦的海报进入，等按需创建的更多按钮就绪", () =>
        {
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.LibraryMotion.cs"));
            var focus = probe.IndexOf("container.Focus(FocusState.Keyboard)", StringComparison.Ordinal);
            var ready = probe.IndexOf("Get<Button?>(card, \"MoreButton\")", StringComparison.Ordinal);
            var invoke = probe.IndexOf("new ButtonAutomationPeer(more!).Invoke();", StringComparison.Ordinal);
            Assert.True(focus >= 0 && ready > focus && invoke > ready, "海报首次聚焦前不能直接读取延迟加载的按钮");
            Assert.Contains("wall.SelectedItems.Count == 3", probe);
            Assert.Contains("wall.SelectionMode == ItemsViewSelectionMode.None && wall.SelectedItems.Count == 0", probe);
        });
        Test("媒体库选择测试给每张回收海报按需创建动作层", () =>
        {
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.LibraryBatch.cs"));
            var loop = probe.IndexOf("foreach (var card in realized)", StringComparison.Ordinal);
            var ensure = probe.IndexOf("card.EnsureActionLayer();", loop, StringComparison.Ordinal);
            var buttons = probe.IndexOf("Get<Button>(card, name)", loop, StringComparison.Ordinal);
            Assert.True(loop >= 0 && ensure > loop && buttons > ensure,
                "测量按需按钮前先实际创建该海报的动作层");
        });
        Test("媒体库九处动效有控件回执和文档，浮动高亮不接管命中", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var page = XDocument.Load(Path.Combine(shell, "Views", "LibraryPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var pill = page.Descendants().Single(node => (string?)node.Attribute(x + "Name") == "SectionPill");
            Assert.Equal("Collapsed", (string?)pill.Attribute("Visibility"));
            Assert.Equal("False", (string?)pill.Parent!.Attribute("IsHitTestVisible"));
            var guide = File.ReadAllText(Path.Combine(Root(), "docs", "前端一致性.md"));
            var probe = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.LibraryMotion.cs"))
                + File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.LibraryBrowse.cs"));
            foreach (var name in new[] { "分类滑动", "升降序翻转", "首字定位", "面板展开", "筛选徽章", "图像大小", "显示字段", "设置重排", "多选计数" })
            {
                Assert.Contains(name, guide);
                Assert.Contains($"SampleLibraryMotionAsync(\"{name}\"", probe);
            }
            Assert.Contains("library-motion.txt", File.ReadAllText(Path.Combine(Root(), "docs", "开发与验证.md")));
            Assert.Contains("媒体库局部动效", File.ReadAllText(Path.Combine(Root(), "docs", "后端能力矩阵.md")));
        });
        Test("设置搜索提示与行及圆角裁切层分开，不占布局、焦点或命中", () =>
        {
            var page = XDocument.Load(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "SettingsPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var mark = page.Descendants().Single(node => (string?)node.Attribute(x + "Name") == "SettingsSearchMark");
            Assert.Equal("0", (string?)mark.Attribute("Opacity"));
            Assert.Equal("{ThemeResource EgAccentBrush}", (string?)mark.Attribute("Background"));
            Assert.Equal("{StaticResource EgThinAccentCornerRadius}", (string?)mark.Attribute("CornerRadius"));
            var layer = mark.Parent!;
            Assert.Equal("Canvas", layer.Name.LocalName);
            Assert.Equal("0", (string?)layer.Attribute("Height"));
            foreach (var node in new[] { layer, mark })
            {
                Assert.Equal("False", (string?)node.Attribute("IsTabStop"));
                Assert.Equal("False", (string?)node.Attribute("IsHitTestVisible"));
                Assert.Equal("Raw", node.Attributes().Single(a => a.Name.LocalName == "AutomationProperties.AccessibilityView").Value);
            }
            Assert.Equal("SettingsSection", (string?)layer.Parent!.Attribute(x + "Name"));
            Assert.Equal("SettingsCardEdge", (string?)layer.Parent!.Elements().Last().Attribute(x + "Name"));
        });
        Test("条件标签仅在可见时进场，Emby 与 Jellyfin 探针验证隐藏且不占位", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var page = File.ReadAllText(Path.Combine(shell, "Views", "LibraryPage.xaml.cs"));
            Assert.True(Regex.IsMatch(page, @"if \(LibraryFilterChips.Visibility == Visibility.Visible\)\s+HomeMotion.RevealHorizontally\(LibraryFilterChips,"));
            Assert.Contains("chips.Visibility == Visibility.Collapsed && chips.ActualHeight == 0",
                File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.LibraryMotion.cs")));
            Assert.Contains("jellyfinChips.Visibility == Visibility.Collapsed && jellyfinChips.ActualHeight == 0",
                File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.JellyfinLibrary.cs")));
            Assert.Contains("Plex 分区筛选的条件行", File.ReadAllText(Path.Combine(Root(), "docs", "前端一致性.md")));
        });
        Test("搜索首批结果只淡入一次，空态和错误沿可见性安全收敛", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var views = Path.Combine(shell, "Views");
            var xaml = XDocument.Load(Path.Combine(views, "LibraryPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            XNamespace local = "using:Momoka.Shell.Views";
            var notice = xaml.Descendants().Single(node => (string?)node.Attribute(x + "Name") == "LibraryNoticeBar");
            var empty = xaml.Descendants().Single(node => (string?)node.Attribute(x + "Name") == "LibraryEmptyPanel");
            var results = xaml.Descendants().Single(node => (string?)node.Attribute(x + "Name") == "SearchGroupsScroll");
            Assert.Equal("True", (string?)notice.Attribute(local + "VisibilityReveal.IsEnabled"), "错误提示沿绑定可见性进场");
            Assert.Equal("True", (string?)empty.Attribute(local + "VisibilityReveal.IsEnabled"), "搜索空态沿绑定可见性进场");
            Assert.Null((string?)results.Attribute(local + "VisibilityReveal.IsEnabled"), "结果区不可与首批数据到达共用双重 Visibility 动画");

            var input = File.ReadAllText(Path.Combine(views, "LibraryPage.SearchInput.cs"));
            var page = File.ReadAllText(Path.Combine(views, "LibraryPage.xaml.cs"));
            Assert.Contains("ArmSearchResultReveal(text);", page);
            Assert.Contains("if (!_searchResultRevealPending) return;", input);
            Assert.Contains("_searchResultRevealPending = false;", input);
            Assert.Contains("ViewModel.SearchGroups.Count == 0 && ViewModel.MatchingSubscriptions.Count == 0", input);
            Assert.Contains("HomeMotion.Reveal(SearchGroupsScroll, 0, 150, 6);", input);
            Assert.Contains("ViewModel.PageArrived += PumpIfShort;", page);
            Assert.Contains("RevealSearchResultsIfPending();", page);
            Assert.Contains("ResetSearchResultReveal();", page);

            var probe = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.SearchMotion.cs"));
            Assert.Contains("private async Task SearchMotionAsync()", probe);
            Assert.Contains("SearchMotionServer", probe);
            Assert.Contains("SaveRenderAsync", probe);
            Assert.Contains("SampleLibraryMotionAsync(\"搜索空态\"", probe);
            Assert.Contains("SampleLibraryMotionAsync(\"搜索错误\"", probe);
        });
        Test("首窗先提交图标帧，外壳带着启动保护接替图标，启动链和动效清单一致", () =>
        {
            var app = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "App.xaml.cs"));
            var previous = -1;
            foreach (var step in new[]
            {
                "new HostWindow { Content = icon }", "_window.Show(", "await icon.WaitForFrameAsync()",
                "_window.IsClosing", "services.GetRequiredService<ShellPage>()", "shell.ShowStartup(icon.Source)",
                "_window.Content = shell;", "StartAsync(shell)"
            })
            {
                var position = app.IndexOf(step, StringComparison.Ordinal);
                Assert.True(position > previous, $"首窗步骤缺失或过早执行 {step}");
                previous = position;
            }
            foreach (var document in new[] { "架构总览.md", "前端一致性.md" })
            {
                var text = File.ReadAllText(Path.Combine(Root(), "docs", document));
                Assert.Contains("../src/Momoka.Shell/Views/StartupIconView.xaml.cs", text);
                Assert.Contains("../src/Momoka.Shell/Views/WelcomeBackdrop.xaml", text);
                Assert.Contains("StartupCover", text);
                Assert.Contains("../src/Momoka.Shell/Views/ShellPage.Startup.cs", text);
            }
        });
        Test("启动全程只显示登录光幕和静态图标，首屏提交后直接撤层", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var shell = XDocument.Load(Path.Combine(views, "ShellPage.xaml"));
            var cover = shell.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "StartupCover");
            Assert.Equal("Transparent", (string?)cover.Attribute("Background"), "启动层必须让登录画布下的窗口材质透出");
            Assert.False(cover.HasElements, "第二阶段只能挂同款图标视图，不能再叠加光环和字标");
            var view = XDocument.Load(Path.Combine(views, "StartupIconView.xaml")).Root!.Elements().Single();
            Assert.Equal("WelcomeBackdrop,Image", string.Join(",", view.Elements().Select(e => e.Name.LocalName)));
            var code = File.ReadAllText(Path.Combine(views, "ShellPage.Startup.cs"));
            Assert.Contains("StartupCover.Children.Add(new StartupIconView(icon)", code);
            Assert.Contains("TryEnqueue(DispatcherQueuePriority.Low, StopStartup)", code);
            foreach (var animation in new[] { "Storyboard", "SurfaceMotion", "MotionPreferenceWatch", "StartAnimation" })
                Assert.DoesNotContain(animation, code, "启动层仍有动效");
        });
        Test("启动读目录时拦住宽窗搜索框和窄窗按钮，首屏恢复后从按钮进入搜索", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var modal = File.ReadAllText(Path.Combine(shell, "Views", "ShellPage.MoviePilotSearch.cs"));
            Assert.Contains("SearchBackground.IsEnabled = !Starting && !MoviePilotSearch.IsOpen;", modal);
            var probe = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.Startup.cs"));
            var previous = -1;
            foreach (var step in new[]
            {
                "ResizeProbeClient(1120, 760)", "shell.ShowStartup(icon.Source)", "shell.StartAsync()",
                "Get<AutoSuggestBox>(shell, \"TitleSearchBox\")", "Get<Button>(shell, \"SearchButton\")",
                "RequireBlocked(wide)", "HomeMotion.ApplyPreference(false)", "!CanSearch(wide)",
                "ResizeProbeClient(680, 760)", "wide.Visibility == Visibility.Collapsed", "RequireBlocked(search)",
                "directory.SetResult(", "await startup", "shell.ActiveContentReady", "CanSearch(search)",
                "Invoke(search)", "shell.Pages.Content is LibraryPage", "page.SearchState.IsSearch"
            })
            {
                var next = probe.IndexOf(step, previous + 1, StringComparison.Ordinal);
                Assert.True(next > previous, $"启动保护与真实入口的执行顺序错误或缺少 {step}");
                previous = next;
            }
            Assert.Contains("hits.Contains(cover) && !hits.Contains(entry) && !entry.IsEnabled", probe);
            Assert.Contains("AtCenter(entry).Contains(entry)", probe);
        });
        Test("程序化滚动跟随动画开关：Views 里的 ChangeView／ScrollTo／BringIntoView 都显式关动画或读 HomeMotion", () =>
        {
            var violations = new List<string>();
            foreach (var path in Directory.EnumerateFiles(Path.Combine(Root(), "src", "Momoka.Shell", "Views"), "*.cs"))
                violations.AddRange(ScrollViolations(Path.GetFileName(path), File.ReadAllText(path)));
            Assert.True(violations.Count == 0, "以下滚动不看动画开关：\n" + string.Join("\n", violations));
        });
        Test("程序化滚动检查能识别旧写法", () =>
        {
            Assert.Equal(1, ScrollViolations("a.cs", "Scroll.ChangeView(null, 0, null);").Count, "三参 ChangeView 默认平滑滚动");
            Assert.Equal(1, ScrollViolations("a.cs", "Rail.ChangeView(\n    Math.Max(1, 2), null, null);").Count, "跨行三参 ChangeView");
            Assert.Equal(1, ScrollViolations("a.cs", "panel.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true });").Count);
            Assert.Equal(1, ScrollViolations("a.cs", "container.StartBringIntoView();").Count, "无参 StartBringIntoView 默认平滑");
            Assert.Equal(1, ScrollViolations("a.cs", "view.ScrollTo(0, 10);").Count, "不带选项的 ScrollTo 默认平滑");
            Assert.Equal(1, ScrollViolations("a.cs", "view.ScrollTo(0, 10, new ScrollingScrollOptions(ScrollingAnimationMode.Auto));").Count);
            Assert.Equal(0, ScrollViolations("a.cs", "Scroll.ChangeView(null, 0, null, disableAnimation: !HomeMotion.AnimationsEnabled);").Count);
            Assert.Equal(0, ScrollViolations("a.cs", "Scroll.ChangeView(null, 0, null, true);").Count);
            Assert.Equal(0, ScrollViolations("a.cs", "e.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = HomeMotion.AnimationsEnabled });").Count);
            Assert.Equal(0, ScrollViolations("a.cs",
                "v.ScrollTo(0, 1, new ScrollingScrollOptions(HomeMotion.AnimationsEnabled ? ScrollingAnimationMode.Auto : ScrollingAnimationMode.Disabled));").Count);
        });
        Test("流光和动态封面共享视口与完整动效条件，离树撤销窗口、父层和偏好观察", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var source = File.ReadAllText(Path.Combine(views, "Shimmer.xaml.cs"));
            Assert.Contains("_motion = new MotionPreferenceWatch(this, Refresh)", source);
            Assert.Contains("_viewport.SetActive((bool)args.NewValue!)", source);
            Assert.Contains("if (!_viewport.IsVisible)", source);
            Assert.Contains("_motion.Stop();", source);
            Assert.Contains("_motion.Start();", source);
            Assert.Contains("if (!_motion.AnimationsEnabled || !HomeMotion.DecorativeAnimationsEnabled)", source);
            Assert.False(source.Contains("HomeMotion.PreferenceChanged", StringComparison.Ordinal), "流光不能只挂应用开关");
            var viewport = File.ReadAllText(Path.Combine(views, "MotionViewport.cs"));
            Assert.Contains("if (_owner.XamlRoot is null)", viewport);
            Assert.Contains("_viewport = default;", viewport);
            Assert.Contains("_viewportKnown = false;", viewport);
            Assert.Contains("TransformToVisual(null).TransformBounds", viewport);
            Assert.Contains("_viewportKnown ? InViewport() : InWindow(root!)", viewport);
            Assert.Contains("Refresh(remounted: true)", viewport);
            Assert.Contains("remounted && root is not null", viewport);
            Assert.Contains("_owner.EffectiveViewportChanged -= OnViewportChanged", viewport);
            Assert.Contains("_root.Changed -= OnRootChanged", viewport);
            Assert.Contains("UnregisterPropertyChangedCallback(UIElement.VisibilityProperty", viewport);
        });
        Test("候选封面探针核对两种路径的三档与恢复，聚合货架回顶复核离屏残留", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var dialog = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.LibraryDialogChrome.cs"));
            var flatDialog = System.Text.RegularExpressions.Regex.Replace(dialog, @"\s+", " ");
            Assert.Contains("foreach (var accelerated in new[] { false, true })", dialog);
            Assert.Contains("UiAnimationLevel.Full, UiAnimationLevel.Reduced, UiAnimationLevel.Off, UiAnimationLevel.Full", dialog);
            Assert.Contains("shimmers.Length == found.Images.Count", dialog);
            Assert.Contains("expected ? running == visible : visuals.All(visual => visual is null)", dialog);
            Assert.Contains("HomeMotion.ApplyPreference(preference, gpu)", dialog);
            Assert.Contains("cover-loading-shimmer.json", dialog);
            Assert.Contains("CaptureSweepAsync(level, accelerated, false)", dialog);
            Assert.Contains("CaptureSweepAsync(UiAnimationLevel.Full, accelerated, system)", dialog);
            Assert.Contains("moving ? changed >= 3 : changed == 0", dialog);
            Assert.Contains("cover-loading-frames.json", dialog);
            Assert.Contains("ReferenceEquals(grid.ContainerFromIndex(i), slots[i])", dialog);
            Assert.Contains("ReferenceEquals(choice.Info, found.Images[i])", dialog);
            Assert.Contains("VisibleArea(shimmer, picker) >= rect.Width * rect.Height", dialog);
            Assert.Contains("ReferenceEquals(PopupContaining(picker)[0], panel)", dialog);
            Assert.Contains("root.RasterizationScale == scale", dialog);
            Assert.Contains("columns = before[i].Columns, y = before[i].Y", flatDialog);
            var scan = dialog.IndexOf("async Task<ProbeCaptureGuard.ShimmerLine[]> ScanAsync(", StringComparison.Ordinal);
            Assert.True(scan >= 0);
            var first = dialog.IndexOf("Require(Regions().SequenceEqual(regions)", scan, StringComparison.Ordinal);
            var capture = dialog.IndexOf("await SaveProbeScreenAsync(name, PopupContaining(picker))", scan, StringComparison.Ordinal);
            Assert.True(first >= scan && capture > first);
            var second = dialog.IndexOf("Require(Regions().SequenceEqual(regions)", capture, StringComparison.Ordinal);
            var read = dialog.IndexOf("ProbeCaptureGuard.ReadShimmerLines(pixels, client.Width, client.Height", capture, StringComparison.Ordinal);
            Assert.True(second > capture && read > second);
            var preview = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.LibraryHover.cs"));
            Assert.Contains("foreach (var accelerated in new[] { false, true })", preview);
            Assert.Contains("UiAnimationLevel.Full, UiAnimationLevel.Reduced, UiAnimationLevel.Full, UiAnimationLevel.Off", preview);
            Assert.Contains("MovedFrom(before)", preview);
            Assert.Contains("after.SequenceEqual(initial)", preview);
            Assert.Contains("HomeMotion.ApplyPreference(originalMotion, originalGpu)", preview);
            var rows = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.HomeRowsScroll.cs"));
            Assert.Contains("lastRow.Add(shimmer)", rows);
            Assert.Contains("offscreen.Length == 0 || stillRunning != 0", rows);
            Assert.Contains("Require(gaps.Count == 0", rows);
            var transport = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.TransportMotion.cs"));
            Assert.Contains("HomeMotion.ApplyPreference(UiAnimationLevel.Reduced, accelerated)", transport);
            Assert.Contains("Math.Abs(opacities.Sum() - 1) < .002", transport);
            Assert.Contains("fixture.Actions.Plays == 0 && handle.Presses == 12", transport);
            Assert.Contains("HomeMotion.ApplyPreference(original, originalGpu)", transport);
        });
        Test("静音实屏与计时共用匿名播放器，计时段不采图或挂渲染心跳", () =>
        {
            var shell = Path.Combine(Root(), "src", "Momoka.Shell");
            var fixture = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.TransportMotion.cs"));
            var volume = File.ReadAllText(Path.Combine(shell, "ShellNavigationProbe.VolumeMotion.cs"));
            Assert.Contains("allowPlayback: false", fixture);
            Assert.Contains("UsePerformanceMotion(fixture.Settings.Ui)", fixture);
            Assert.Contains("MuteReceived?.TrySetResult", fixture);
            Assert.Contains("glyph.LastPath == \"Rendering\" && glyph.LastRenderingCount > 0", fixture);
            Assert.Contains("glyph.LastPath == \"Storyboard\" && glyph.LastRenderingCount == 0", fixture);
            Assert.Contains("glyph.LastPath == \"Static\" && glyph.LastRenderingCount == 0", fixture);
            Assert.DoesNotContain("\"Composition\"", fixture);
            Assert.DoesNotContain("\"Composition\"", volume);
            Assert.Contains("preferenceRole = \"negative-control\"", volume);
            Assert.Contains("UiAnimationLevel.Full => (\"Rendering\", 150)", volume);
            Assert.Contains("UiAnimationLevel.Reduced => (\"Storyboard\", 90)", volume);
            Assert.Contains("_ => (\"Static\", 0)", volume);
            Assert.Contains("HomeMotion.ApplyPreference(level, !gpu)", volume);
            Assert.Contains("ReferenceEquals(driver, Get<object?>(glyph, field))", volume);
            Assert.Contains("legacyControl?.Continued(gpu, glyph.LastPath, glyph.LastRenderingCount) != true", volume);
            Assert.Contains("var finalInput = reverse ?? input", volume);
            Assert.Contains("motionPolicy.Equals(ReadPerformanceMotion(ui))", volume);
            Assert.Contains("RunTransportMotionAsync(capture)", volume);
            Assert.Contains("Get<Button>(page, \"MuteButton\")", volume);
            Assert.Contains("invoke.Invoke()", volume);
            Assert.Contains("Call(vm, \"ApplyStatus\", handle.Status)", volume);
            Assert.Contains("fixture.Actions.Plays == 0", volume);
            Assert.Contains("glyph.LastSettledAt", volume);
            Assert.Contains("CompositionPlaybackProbe.CaptureMotionFrame", volume);
            Assert.Contains("MotionProbeEvidence.VolumeFrame", volume);
            Assert.Contains("var requestQpc = reverse?.StartQpc ?? turnQpc", volume);
            Assert.Contains("frame.Pixels.At >= feedback", volume);
            Assert.Contains("x.End == triggerQpc", volume);
            Assert.Contains("MotionProbeEvidence.HasVolumeReturn(readings, requestQpc, turnEndQpc)", volume);
            Assert.Contains("readings.Any(x => !x.Shape.Intact)", volume);
            Assert.Contains("x.At >= turnEndQpc && x.Shape.Mixed", volume);
            Assert.False(volume.Contains("CompositionTarget.Rendering", StringComparison.Ordinal));
            var measured = volume[..volume.IndexOf("async Task ScreenAsync(", StringComparison.Ordinal)];
            foreach (var call in new[] { "CaptureMotionFrame(", "SaveProbeScreenAsync(", "SaveRenderAsync(", "MotionScreenSampler.", "WaitForDiagnosticsFrameAsync(" })
                Assert.False(measured.Contains(call, StringComparison.Ordinal));
        });
        Test("媒体库加载时没有顶部进度条，仍保留封面流光和失败重试", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var library = XDocument.Load(Path.Combine(views, "LibraryPage.xaml"));
            var music = XDocument.Load(Path.Combine(views, "MusicLibraryPage.xaml"));
            foreach (var page in new[] { library, music })
            {
                Assert.False(page.Descendants().Any(element => element.Name.LocalName == "ProgressBar" &&
                    (string?)element.Attribute("Visibility") is
                        "{x:Bind ViewModel.BusyVisibility, Mode=OneWay}" or "{x:Bind ViewModel.LibraryBusyVisibility, Mode=OneWay}"),
                    "媒体库不应把列表加载显示成页面顶部进度条");
            }

            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var notice = library.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "LibraryNoticeBar");
            Assert.Equal("InfoBar", notice.Name.LocalName);
            Assert.Equal("{x:Bind ViewModel.NoticeOpen, Mode=TwoWay}", (string?)notice.Attribute("IsOpen"));
            var retry = notice.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "LibraryRetryButton");
            Assert.Equal("OnLibraryRetryClicked", (string?)retry.Attribute("Click"));

            var poster = XDocument.Load(Path.Combine(views, "PosterCard.xaml"));
            Assert.True(poster.Descendants().Any(element => element.Name.LocalName == "Shimmer" &&
                (string?)element.Attribute("IsActive") == "{x:Bind Card.ImagePending, Mode=OneWay}"));
        });
        Test("媒体库占位跟随可见行列，已知总数时不画多余卡片", () =>
        {
            Assert.Equal(8, LibraryCardMetrics.VisiblePosterCount(4, 600, 300, null));
            Assert.Equal(12, LibraryCardMetrics.VisiblePosterCount(4, 601, 300, null));
            Assert.Equal(6, LibraryCardMetrics.VisiblePosterCount(3, 600, 300, null));
            Assert.Equal(2, LibraryCardMetrics.VisiblePosterCount(4, 600, 300, 2));
            Assert.Equal(0, LibraryCardMetrics.VisiblePosterCount(4, 600, 300, 0));
            Assert.Equal(8, LibraryCardMetrics.VisiblePosterCount(4, 600, 300, 20_000));
            Assert.Equal(0, LibraryCardMetrics.VisiblePosterCount(4, 0, 300, null));
        });
        Test("更新横幅实际计时判据覆盖同步关闭、退场动画与焦点中断", () =>
        {
            static Shell.UpdateFocusProbeEvidence Observe(double hold = 6500, double restart = 6000, double fade = 160,
                bool automatic = true, bool loseFocus = true)
            {
                var timing = new Shell.UpdateFocusProbeEvidence();
                timing.Focus(0);
                if (loseFocus) timing.Blur(hold);
                if (fade == 0) timing.Close(hold + restart, automatic);
                timing.Fire(hold + restart);
                if (fade != 0) timing.Close(hold + restart + fade, automatic);
                return timing;
            }

            Observe().Validate();
            Observe(restart: 8500, fade: 0).Validate();
            var interrupted = Observe();
            interrupted.Focus(2);
            foreach (var invalid in new[] { interrupted, Observe(hold: 6000), Observe(restart: 5999), Observe(restart: 8501),
                Observe(fade: 1001), Observe(automatic: false), Observe(loseFocus: false) })
                Assert.Throws<InvalidOperationException>(invalid.Validate);
        });

        Test("外壳提示条经 ToastPresence 进出：关闭钮先淡出，指针与焦点停留暂停倒计时，探针字段不变", () =>
        {
            var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ShellPage.xaml.cs"));
            // 探针按字段名停倒计时、读 InfoBar：名字和类型不能变。
            Assert.Contains("private readonly DispatcherTimer _toast = new()", source);
            Assert.Contains("_toastPresence = ToastBar.Attach(Toast, _toast);", source);
            var behavior = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "ToastBar.cs"));
            Assert.Contains("new ToastPresence(bar, timer, () => bar.IsOpen = false);", behavior);
            Assert.Contains("if (args.Reason == InfoBarCloseReason.CloseButton && presence.Hide()) args.Cancel = true;", behavior);
            Assert.Contains("bar.Closed +=", behavior);
            Assert.Contains("presence.Closed();", behavior);
            Assert.Contains("bar.ActionButton = null;", behavior);
            Assert.Contains("bar.PointerEntered += (_, _) => presence.Hover(true);", behavior);
            Assert.Contains("bar.PointerExited += (_, _) => presence.Hover(false);", behavior);
            Assert.Contains("bar.GotFocus += (_, _) => presence.Focus(true);", behavior);
            Assert.Contains("bar.LostFocus += (_, _) => presence.Focus(false);", behavior);
            Assert.Equal(1, Occurrences(behavior, "bar.IsOpen = false"), "只有退场落定那一处关提示");
            Assert.False(source.Contains("Toast.IsOpen = false", StringComparison.Ordinal), "外壳不能绕过淡出直接关");
            Assert.Contains("Toast.ActionButton = null;", source);
            Assert.Contains("if (Toast.IsOpen && DetailShowsNotice(Toast.Message, Toast.Severity)) _toastPresence.HideDuplicate();", source);
            Assert.Equal(1, Occurrences(source, "_toastPresence.HideDuplicate()"), "只有详情已显示同文同级通知才能立即收回外壳提示");
            Assert.False(source.Contains("_toast.Tick", StringComparison.Ordinal), "到点由 ToastPresence 先淡出再关");
            var notify = source[source.IndexOf("    internal void Notify(string message", StringComparison.Ordinal)..];
            notify = notify[..notify.IndexOf("    void IShellActions.Notify(", StringComparison.Ordinal)];
            Assert.True(notify.IndexOf("Toast.IsOpen = true;", StringComparison.Ordinal) < notify.IndexOf("_toastPresence.Show();", StringComparison.Ordinal)
                && notify.Contains("_toastPresence.Show();", StringComparison.Ordinal), "先打开 InfoBar 再播进场");
            Assert.False(notify.Contains("HomeMotion.Reveal(Toast)", StringComparison.Ordinal), "提示条不再用页面级 440ms 入场");
        });
        foreach (var (page, names) in new[]
        {
            ("DetailPage", new[] { "InfoPanel", "SeasonPanel", "CastPanel", "SimilarPanel" }),
            ("MoviePilotSubscriptionPage", new[] { "SeasonPanel", "PeoplePanel", "RecommendationsPanel", "SimilarPanel" }),
        })
            Test("分区随数据到达淡入 " + page + "：卡片根挂 VisibilityReveal，代码不另管它们的透明度与位移", () =>
            {
                var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
                var xml = XDocument.Load(Path.Combine(views, page + ".xaml"));
                XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
                XNamespace local = "using:Momoka.Shell.Views";
                var code = string.Join("\n", Directory.EnumerateFiles(views, page + ".*cs").Select(File.ReadAllText));
                foreach (var name in names)
                {
                    var panel = xml.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
                    Assert.Equal("True", (string?)panel.Attribute(local + "VisibilityReveal.IsEnabled"), name + " 没挂分区入场");
                    Assert.True(((string?)panel.Attribute("Visibility") ?? "").StartsWith("{x:Bind ", StringComparison.Ordinal),
                        name + " 的显隐不是视图模型绑定，入场没有可响应的收起");
                    foreach (var member in new[] { ".Opacity", ".RenderTransform", ".Translation" })
                        Assert.False(code.Contains(name + member, StringComparison.Ordinal), $"{name}{member} 由代码另管，会和分区入场抢同一组属性");
                    Assert.False(code.Contains("GetElementVisual(" + name + ")", StringComparison.Ordinal), name + " 的合成视觉另有动画");
                }
            });
        Test("歌词跟唱：换句经 LyricMotion 明暗交接、平滑居中，开页与换曲直接定位，模板不另挂隐式过渡", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var source = File.ReadAllText(Path.Combine(views, "MusicPlayerPage.xaml.cs")).Replace("\r\n", "\n");
            var changed = Between(source, "            case nameof(MusicPlaybackViewModel.ActiveLyric):", "break;");
            Assert.True(changed.IndexOf("LightActiveLyric();", StringComparison.Ordinal) is >= 0 and var light
                && light < changed.IndexOf("ScrollToActive();", StringComparison.Ordinal), "换句要先交接明暗再滚动");
            var lighting = Between(source, "    private void LightActiveLyric()", "    private UIElement? LyricText(");
            Assert.Contains("if (_litLyric is null || Visibility != Visibility.Visible || _motion?.IsShown != true)", lighting);
            Assert.Contains("if (args.InRecycleQueue) LyricMotion.Stop(LyricTextIn(args.ItemContainer));", source);
            Assert.Contains("LyricMotion.Stop(LyricTextIn(item));", source);
            Assert.Contains("_litLyric = ViewModel.ActiveLyric;", Between(source, "    internal void Open(", "    internal void Close()"));
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "ShellNavigationProbe.MusicMotion.cs"));
            Assert.Contains("await CheckLyricProgressAsync();", probe);
            Assert.Contains("Math.Abs(first.Opacity - previous) < 0.01", probe);
            Assert.Contains("AtRest() && second.Opacity == bright", probe);
            Assert.Contains("if (!_attached || _motion?.IsShown != true || !IsLoaded) return;", source);
            Assert.Contains("LyricMotion.Fade(LyricText(previous), MusicLyricLine.LitOpacity, previous.ActiveOpacity);", lighting);
            Assert.Contains("LyricMotion.Fade(LyricText(_litLyric), MusicLyricLine.DimOpacity, _litLyric.ActiveOpacity);", lighting);
            Assert.Contains("LyricsList.ContainerFromItem(line) is ListViewItem item ? LyricTextIn(item)", source);
            Assert.Contains("ContentTemplateRoot as TextBlock ?? item.FindDescendant<TextBlock>()", source);
            var scroll = Between(source, "    private void ScrollToActive(bool force = false)", "    /// <summary>\n    /// 右上角那一颗的真实状态");
            Assert.Contains("if (!LyricMotion.Glide(LyricsList.FindDescendant<ScrollViewer>(), LyricsList.ContainerFromItem(line) as FrameworkElement, force))", scroll);
            Assert.Contains("LyricsList.ScrollIntoView(line, ScrollIntoViewAlignment.Leading);", scroll);

            var xaml = XDocument.Load(Path.Combine(views, "MusicPlayerPage.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var list = xaml.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "LyricsList");
            var text = list.Descendants().Single(element => element.Name.LocalName == "TextBlock");
            Assert.Equal("{x:Bind ActiveOpacity, Mode=OneWay}", (string?)text.Attribute("Opacity"));
            Assert.False(list.Descendants().Any(element => element.Name.LocalName.EndsWith(".OpacityTransition", StringComparison.Ordinal)),
                "歌词行另挂了隐式透明度过渡，列表重填和回收复用时也会播");
        });
        Test("打开音乐播放页：淡入盖满之后才收起下面的内容与侧栏，淡入途中收起不再收", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var shell = File.ReadAllText(Path.Combine(views, "ShellPage.Music.cs")).Replace("\r\n", "\n");
            var covered = new[] { "ContentHost", "SignIn" };
            var open = Between(shell, "    private void OpenMusicPage()", "    private void CloseMusicPage()");
            Assert.Contains("MusicPlayer.Open(covered: HideCoveredContent);", open);
            foreach (var host in covered)
                Assert.False(open.Contains(host + ".Visibility = Visibility.Collapsed;", StringComparison.Ordinal),
                    host + " 在播放页盖满之前就收起，淡入途中透出空窗");
            var hide = Between(shell, "    private void HideCoveredContent()", "    private void PlaceMusicBar(");
            var guard = hide.IndexOf("if (!_musicPageOpen) return;", StringComparison.Ordinal);
            Assert.True(guard >= 0, "盖满时没有复查播放页是否还开着");
            foreach (var host in covered)
                Assert.True(hide.IndexOf(host + ".Visibility = Visibility.Collapsed;", StringComparison.Ordinal) > guard, host + " 没在盖满后收起");
            Assert.True(hide.IndexOf("ApplySidebarLayout();", StringComparison.Ordinal) > guard, "侧栏没有在播放页盖满后重算显隐");
            var sidebar = File.ReadAllText(Path.Combine(views, "ShellPage.Sidebar.cs")).Replace("\r\n", "\n");
            Assert.Contains("private bool SidebarPaneShown => SidebarShown && ContentHost.Visibility == Visibility.Visible;", sidebar);
            var sidebarLayout = Between(sidebar, "    private void ApplySidebarLayout()", "    private void OnNavToggleClicked(");
            Assert.Contains("SidebarHost.Visibility = paneShown && (!minimal || Sidebar.IsPaneOpen) ? Visibility.Visible : Visibility.Collapsed;", sidebarLayout);
            Assert.Contains("var minimalOpen = paneShown && minimal && Sidebar.IsPaneOpen;", sidebarLayout);
            Assert.Contains("SidebarDismissScrim.Visibility = minimalOpen ? Visibility.Visible : Visibility.Collapsed;", sidebarLayout);

            var page = File.ReadAllText(Path.Combine(views, "MusicPlayerPage.xaml.cs")).Replace("\r\n", "\n");
            var enter = Between(page, "    internal void Open(Action? covered = null)", "    internal void Close()");
            Assert.Equal(2, Occurrences(enter, "_motion.Enter(landed: covered);"), "两条打开路径都要把盖住的时刻交给淡入落定");
            Assert.Contains("if (_motion is null) covered?.Invoke();", enter);
        });
        Test("音乐微动效：封面双向关联、切歌和收藏共用动画偏好，并提供匿名控件检查入口", () =>
        {
            var root = Root();
            var views = Path.Combine(root, "src", "Momoka.Shell", "Views");
            var shell = File.ReadAllText(Path.Combine(views, "ShellPage.Music.cs"));
            Assert.Contains("PrepareArtworkTransition(MusicBar, returning: false)", shell);
            Assert.Contains("PrepareArtworkTransition(MusicBar, returning: true)", shell);
            Assert.Equal(2, Occurrences(shell, "MusicPlayer.StartArtworkTransition()"));
            foreach (var name in new[] { "MusicPlayerBar", "MusicPlayerPage" })
            {
                var code = File.ReadAllText(Path.Combine(views, name + ".xaml.cs"));
                Assert.Contains("GlyphPulse.Play(FavoriteIcon)", code);
                Assert.Contains("HomeMotion.Reveal(TrackTitle", code);
                Assert.Contains("_artworkCrossfade?.Dispose();", code);
                Assert.Contains("new MusicArtworkCrossfade(CoverImage, FormerCover, this,", code);
                Assert.Contains("_artworkCrossfade?.Cancel();", code);
                Assert.Contains("HomeMotion.Stop(TrackTitle);", code);
                if (name == "MusicPlayerBar") Assert.Contains("if (Visibility != Visibility.Visible) EndSurfaceFeedback();", code);
                else Assert.Contains("var showing = _motion?.IsShown == true && Visibility == Visibility.Visible", code);
                Assert.Contains("ViewModel.PropertyChanged -= OnViewModelChanged;", code);
                var xaml = XDocument.Load(Path.Combine(views, name + ".xaml"));
                XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
                XElement Named(string id) => xaml.Descendants().Single(node => (string?)node.Attribute(x + "Name") == id);
                Assert.True(Named("FavoriteIcon").Descendants().Any(node => node.Name.LocalName == "ScaleTransform"));
                Assert.True(Named("TrackTitle").Descendants().Any(node => node.Name.LocalName == "TranslateTransform"));
            }
            var music = File.ReadAllText(Path.Combine(root, "docs", "音乐媒体库.md"));
            Assert.Contains("封面双向关联", music);
            Assert.Contains("--probe-section micro-motion", music);
            var guide = File.ReadAllText(Path.Combine(root, "docs", "前端一致性.md"));
            foreach (var topic in new[] { "音乐切歌", "待播队列移除", "资源加入下载", "订阅墙搜索提交", "TransportGlyphShape" })
                Assert.Contains(topic, guide);
        });
        Test("编辑订阅换页签：新露面的那一组字段淡入，初始化那一次与选回当前页签不播", () =>
        {
            var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionEditor.xaml.cs"))
                .Replace("\r\n", "\n");
            var changed = Between(source, "    private void OnTabChanged(", "    private async void OnRetry(");
            var shown = changed.IndexOf("var switched = shown.Visibility != Visibility.Visible;", StringComparison.Ordinal);
            Assert.True(shown >= 0, "换页签前没有记下新的一组字段原先是不是收着");
            Assert.True(shown < changed.IndexOf("BasicFields.Visibility =", StringComparison.Ordinal), "要在切显隐之前记");
            Assert.Contains("if (switched) HomeMotion.Reveal(shown, 0, 150, 6);", changed);
        });
        Test("日历翻月与换来源、类型：用户入口改完后按月历实际变化淡入（翻月沿箭头横移），进页、刷新与读取落定不播", () =>
        {
            var source = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "Views", "MoviePilotCalendarPage.xaml.cs"))
                .Replace("\r\n", "\n");
            Assert.Contains("private void OnPreviousMonth(object sender, RoutedEventArgs e) => RevealAfter(() => ViewModel.MoveMonth(-1));", source);
            Assert.Contains("private void OnNextMonth(object sender, RoutedEventArgs e) => RevealAfter(() => ViewModel.MoveMonth(1));", source);
            Assert.Contains("RevealAfter(ViewModel.Today);", Between(source, "    private void OnToday(", "    private void OnRefresh("));
            Assert.Contains("RevealAfter(() => ViewModel.SelectSource((CalendarSource)CalendarSources.SelectedIndex));",
                Between(source, "    private void OnSourceChanged(", "    private void OnMediaTypeChanged("));
            Assert.Contains("RevealAfter(() => ViewModel.MediaType = MediaType.SelectedIndex);",
                Between(source, "    private void OnMediaTypeChanged(", "    private void RevealAfter("));
            Assert.Equal(6, Occurrences(source, "RevealAfter("), "只有翻月、今天、换来源、换类型这五个用户入口，加上定义本身");

            var reveal = Between(source, "    private void RevealAfter(Action change)", "    private sealed class DayCell(");
            // 按屏上月历实际换没换判断：读取没落到页面（来源不可用、请求作废）就没有可淡入的新内容。
            var before = reveal.IndexOf("var month = _renderedMonth;", StringComparison.Ordinal);
            var change = reveal.IndexOf("change();", StringComparison.Ordinal);
            Assert.True(before >= 0 && change > before, "改之前没有记下屏上那张月历");
            Assert.Contains("MoviePilotCalendarLayout.RevealOffset(month, _renderedMonth,", reveal);
            Assert.Contains("if (across != 0) HomeMotion.RevealHorizontally(MonthGrid, 0, 150, across);", reveal);
            Assert.Contains("else if (rise != 0) HomeMotion.Reveal(MonthGrid, 0, 150, rise);", reveal);
            foreach (var quiet in new[] { "    private void OnChanged()", "    internal void Attach(", "    private void OnCalendarMenuOpening(", "    internal void RefreshMonth(" })
                Assert.False(Between(source, quiet, "\n    }\n").Contains("HomeMotion", StringComparison.Ordinal), quiet.Trim() + " 不该播翻月淡入");
        });
        Test("商店预告取消时先换代，失败时先读取登录状态，登录返回只重试当前页的原条目", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var source = File.ReadAllText(Path.Combine(views, "StoreTrailerController.cs")).Replace("\r\n", "\n");
            var stop = Between(source, "    internal void StopStoreTrailer()", "\n    }\n");
            Assert.Contains("_storeTrailerGeneration++;\n        _storeTrailerCancellation.Dispose();", stop);
            Assert.Contains("CancellationTokenSource.CreateLinkedTokenSource(subject.Source!.Lifetime)", source);
            var fail = Between(source, "    private void Fail(", "\n    }\n");
            Assert.Contains("var signedIn = web?.HasSession;\n        _storeTrailerFailed = subject;\n        StopStoreTrailer();", fail);
            Assert.Contains("if (signedIn == false) viewModel.NotifyTrailerSignInRequired(", fail);
            Assert.Contains("else if (signedIn == true) viewModel.NotifyTrailerLoadFailed(", fail);
            var retry = Between(source, "    private async Task SignInYouTubeAsync(", "\n    }\n");
            Assert.Contains("if (!page.IsLoaded || !ReferenceEquals(CurrentItem(), subject)) return;\n        viewModel.DismissNotice();", retry);
            Assert.Contains("_storeTrailerFailed = null;", retry);
            Assert.Contains("Update();", retry);
        });
        Test("商店预告换片只在清空旧画刷后布局，同条目和失败条目不重开播放器", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var source = File.ReadAllText(Path.Combine(views, "StoreTrailerController.cs")).Replace("\r\n", "\n");
            var start = Between(source, "    internal void Start(EmbyItem subject)", "\n    }\n");
            var current = start.IndexOf("var current = ReferenceEquals(subject, _storeTrailerSubject);", StringComparison.Ordinal);
            Assert.True(current >= 0);
            Assert.DoesNotContain("Layout();", start[..current]);
            var stop = start.IndexOf("StopStoreTrailer();", StringComparison.Ordinal);
            Assert.True(stop > current);
            Assert.Contains("if (current || ReferenceEquals(subject, _storeTrailerFailed))\n        {\n            Layout();", start[current..stop]);
            Assert.Contains("return;", start[current..stop]);
            Assert.Equal(1, Occurrences(start[..stop], "Layout();"));
            Assert.Contains("StopStoreTrailer();\n        Layout();\n        _storeTrailerSubject = subject;", start);
            Assert.Equal(1, Occurrences(start[stop..], "Layout();"));
            Assert.Equal(1, Occurrences(start, "StartStoreTrailerAsync("));
            var prepare = Between(source, "    private async Task StartStoreTrailerAsync(", "\n    }\n");
            Assert.Contains("Layout();\n            if (preview is null)", prepare);
            var reveal = Between(source, "    private void RevealStoreTrailer()", "\n    }\n");
            Assert.Contains("Layout();\n        _storeTrailerOpened = true;", reveal);
        });
        Test("商店预告只在媒体详情监听音轨，只在订阅详情将找不到来源记为失败", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            var detail = File.ReadAllText(Path.Combine(views, "DetailPage.StoreTrailer.cs"));
            var subscription = File.ReadAllText(Path.Combine(views, "MoviePilotSubscriptionPage.Trailer.cs"));
            var source = File.ReadAllText(Path.Combine(views, "StoreTrailerController.cs")).Replace("\r\n", "\n");
            Assert.Contains("WatchTracks = WatchStoreTracks,", detail);
            Assert.Contains("ResetTracks = ResetStoreTracks,", detail);
            Assert.DoesNotContain("WatchTracks =", subscription);
            Assert.Contains("WatchTracks?.Invoke(item, generation);\n        _storeTrailerPlayer.Source = item;", source);
            Assert.Contains("if (StopIfMissing) Fail(subject);", source);
            Assert.Contains("StopIfMissing = true,", subscription);
            Assert.DoesNotContain("StopIfMissing = true,", detail);
        });
        foreach (var file in new[] { "DetailPage.StoreTrailer.cs", "MoviePilotSubscriptionPage.Trailer.cs" })
            Test("商店预告 " + file + "：起播淡入盖满才收剧照，用户关掉先摆回剧照、淡出之后才拆播放器", () =>
            {
                var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
                var page = File.ReadAllText(Path.Combine(views, file));
                var source = File.ReadAllText(Path.Combine(views, "StoreTrailerController.cs")).Replace("\r\n", "\n");
                const string prefix = "_storeTrailer";
                Assert.Contains("StoreTrailer.Start(subject);", page);
                Assert.Contains("StoreTrailer.CloseStoreTrailer();", page);
                Assert.Contains("RestoreStoreBackdrop = RestoreStoreBackdrop,", page);
                Assert.Contains("StoreTrailerFoundation, StoreTrailerFade, StoreTrailerControls, StoreBackdrop)", page);
                Assert.DoesNotContain("StoreTrailerHost.Opacity = 1;", page);
                // 网页预告的 playing 回调与本地预告的 MediaOpened 两条起播路都交给同一段淡入，不再当场摆满画面、收剧照。
                Assert.Equal(2, Occurrences(source, "RevealStoreTrailer();"), "网页与本地两条起播路都要走淡入");
                Assert.DoesNotContain("host.Opacity = 1;", source);
                var reveal = Between(source, "    private void RevealStoreTrailer()", "\n    }\n");
                var fade = reveal.IndexOf("Presence ??= new StoreTrailerPresence(host)).Reveal(() =>", StringComparison.Ordinal);
                Assert.True(fade >= 0, "起播没有交给 StoreTrailerPresence 淡入");
                Assert.False(reveal[..fade].Contains("backdrop.Visibility", StringComparison.Ordinal), "画面还没淡入就收了剧照");
                Assert.Contains("if (generation == " + prefix + "Generation) backdrop.Visibility = Visibility.Collapsed;", reveal[fade..]);

                // 淡入途中再进 UpdateStoreTrailer（同一条目的布局刷新）不抢先收剧照。
                Assert.Contains("CoversBackdrop => " + prefix + "Opened && " + prefix + "Presence?.Revealing != true;", source);
                Assert.Contains("if (current && CoversBackdrop) backdrop.Visibility = Visibility.Collapsed;",
                    Between(source, "var current = ReferenceEquals(subject, " + prefix + "Subject);", "return;"));

                // 当场收（换条目、离页、失败、窄窗）先停掉进出，待报的回调作废，剧照照旧摆回。
                var stop = Between(source, "    internal void StopStoreTrailer()", "\n    }\n");
                var reset = stop.IndexOf(prefix + "Presence?.Reset();", StringComparison.Ordinal);
                Assert.True(reset >= 0 && reset < stop.IndexOf("host.Visibility = Visibility.Collapsed;", StringComparison.Ordinal),
                    "当场收没有先停掉预告的淡入淡出");
                Assert.Contains("RestoreStoreBackdrop();", stop);

                // 用户关掉：放着的画面先摆回剧照、收控制排，作废这一支的迟到回调，淡完才走正式收尾；还没起播当场收。
                var close = Between(source, "    internal void CloseStoreTrailer()", "\n    }\n");
                Assert.Contains("if (!" + prefix + "Opened || " + prefix + "Presence is not { } presence)", close);
                Assert.Equal(2, Occurrences(close, "StopStoreTrailer();"), "关掉只有当场收与淡完收这两处");
                var dismiss = close.IndexOf("presence.Dismiss(() =>", StringComparison.Ordinal);
                Assert.True(dismiss >= 0, "关掉没有交给 StoreTrailerPresence 淡出");
                foreach (var before in new[] { "var generation = ++" + prefix + "Generation;", prefix + "Opened = false;",
                    "controls.Visibility = Visibility.Collapsed;", "RestoreStoreBackdrop();" })
                {
                    var at = close.IndexOf(before, StringComparison.Ordinal);
                    Assert.True(at >= 0 && at < dismiss, "淡出之前要先做：" + before);
                }
                Assert.Contains("if (generation == " + prefix + "Generation) StopStoreTrailer();", close[dismiss..]);
            });
        Test("商店预告与悬停预览卡的预告同档淡入；订阅详情重画剧照时淡入途中也不收", () =>
        {
            var views = Path.Combine(Root(), "src", "Momoka.Shell", "Views");
            int Milliseconds(string file, string constant) =>
                int.Parse(Regex.Match(File.ReadAllText(Path.Combine(views, file)), Regex.Escape(constant) + @" = (\d+);").Groups[1].Value);
            Assert.Equal(Milliseconds("CardPreview.xaml.cs", "ArtworkFadeMs"), Milliseconds("StoreTrailerPresence.cs", "RevealMilliseconds"));
            Assert.True(Milliseconds("StoreTrailerPresence.cs", "DismissMilliseconds") < Milliseconds("StoreTrailerPresence.cs", "RevealMilliseconds"),
                "关掉的淡出应比起播的淡入短");
            var paint = Between(File.ReadAllText(Path.Combine(views, "MoviePilotSubscriptionPage.Store.cs")).Replace("\r\n", "\n"),
                "    private void PaintStoreBackdrop()", "\n    }\n");
            Assert.Contains("StoreBackdrop.Visibility = storeShown && !TrailerCoversBackdrop ? Visibility.Visible : Visibility.Collapsed;", paint);
            Assert.DoesNotContain("!_trailerOpened", paint);
        });
        Test("诊断页实时日志清空列表自带的增删过渡：新行插到最上、旧行从末尾淘汰时整列不跟着滑", () =>
        {
            var violation = LiveLogTransitionsViolation(XDocument.Load(
                Path.Combine(Root(), "src", "Momoka.Shell", "Views", "DiagnosticsPage.xaml")));
            Assert.True(violation is null, violation ?? "");
        });
        Test("诊断页实时日志过渡检查能识别旧写法", () =>
        {
            static string? Check(string inner) => LiveLogTransitionsViolation(XDocument.Parse(
                "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">"
                + "<ListView AutomationProperties.AutomationId=\"DiagnosticsLogList\">" + inner + "</ListView></Grid>"));
            Assert.NotNull(Check("<ListView.ItemTemplate><DataTemplate /></ListView.ItemTemplate>"), "不设过渡就落回默认样式");
            Assert.NotNull(Check("<ListView.ItemContainerTransitions><TransitionCollection><AddDeleteThemeTransition />"
                + "</TransitionCollection></ListView.ItemContainerTransitions>"), "集合里留着系统增删过渡");
            Assert.NotNull(Check("<ListView.ItemContainerTransitions><EntranceThemeTransition /></ListView.ItemContainerTransitions>"),
                "不写集合、直接放过渡");
            Assert.NotNull(Check("<ListView.ItemContainerTransitions />"), "属性元素空着、不写集合");
            Assert.Null(Check("<ListView.ItemContainerTransitions><TransitionCollection /></ListView.ItemContainerTransitions>"));
        });
        Test("前端一致性动效表随页面、货架、轮播、封面和歌词的源码参数更新", () =>
        {
            var root = Root();
            var views = Path.Combine(root, "src", "Momoka.Shell", "Views");
            var guide = File.ReadAllText(Path.Combine(root, "docs", "前端一致性.md"));
            var table = Between(guide, "### 7.1 ", "### 7.2 ").Split('\n');
            void Check(string name, params string[] values)
            {
                var row = table.Single(line => line.StartsWith($"| {name} |", StringComparison.Ordinal));
                foreach (var value in values) Assert.Contains(value, row, $"{name} 缺少 {value}");
            }
            string Number(string file, string name)
            {
                var text = File.ReadAllText(Path.Combine(views, file));
                var match = Regex.Match(text, $@"\b{name}\s*=\s*(?:TimeSpan\.FromMilliseconds\()?(\d+(?:\.\d+)?)\)?;");
                Assert.True(match.Success, $"请核对动效表取值来源 {file} {name}");
                return match.Groups[1].Value;
            }
            Check("首页货架进入", $"前 {Number("HomeMotion.cs", "ShelfLimit")} 排", Number("HomeMotion.cs", "StaggerMs") + "ms");
            Check("首页轮播切换", Number("HomeBanner.xaml.cs", "CrossFade") + "ms", Number("HomeBanner.xaml.cs", "PageFade") + "ms",
                Number("HomeBanner.xaml.cs", "Lift") + "ms", Number("HomeBanner.xaml.cs", "Stagger") + "ms");
            Check("随数据出现的分区", Number("VisibilityReveal.cs", "EnterOpacity") + "→1", "首次上树");
            Check("登录步骤", Number("VisibilityReveal.cs", "StepMilliseconds") + "ms", "StepOffset");
            Check("普通页面进入", "115ms", "9 DIP", "关联成功");
            Check("来源／页签等内容切换", "侧栏收藏换账号", "150ms", "6 DIP", "重复选择", "分页追加", "RevealWallIfReset");
            Check("普通浮层与音乐栏", Number("SurfaceMotion.cs", "EnterMilliseconds") + "ms",
                Number("SurfaceMotion.cs", "ExitMilliseconds") + "ms", "反向");
            Check("分集行入口", "4 DIP", "165ms", "回收");
            Check("开合箭头", "180°", "90°", "160ms", "125ms", "65ms", "高对比度", "ChevronMotion");
            Check("设置搜索定位", "3×24 DIP", Number("SettingsSearchMarker.cs", "DurationMs") + "ms", "高对比度", "不接管命中");
            Check("侧栏媒体库预览", "160ms", "命中");
            foreach (var card in new[] { "卡片按下／悬停／退回", "订阅封面按下／悬停／退回" })
                Check(card, "不放大", "500ms", "90／185／135ms");
            Check("续播隐藏或移除", "0.92", "分集行只淡出");
            Check("歌词换句", Number("LyricMotion.cs", "FadeMilliseconds") + "ms", "关闭动画", "绑定");
            Check("悬停预览展开与收回", Number("CardPreview.xaml.cs", "EnterMs") + "ms", Number("CardPreview.xaml.cs", "ExitMs") + "ms",
                Number("CardPreview.xaml.cs", "ArtworkFadeMs") + "ms", "裁切");
            Check("模板晚到图片", Number("ImageArrivalFade.cs", "DurationMs") + "ms", "LateOnly", "滚动");
            Check("侧栏媒体库预览", Number("HoverMask.cs", "ShadeOpacity"), "FadeTo", "命中");
            Check("媒体库筛选与视图设置", "离页", "CollapseFilterOverlay");
            Check("行内筛选", "飞牛", "Plex", "160ms", "8 DIP", "VisibilityReveal");
            Check("图像大小、显示字段、设置重排、多选计数", "Jellyfin", "订阅墙", "剧集整理", "媒体管理", "7 DIP", "190ms", "初载与同数", "LibraryMotion.Count");
            Check("音乐库分区", Number("MusicLibraryPage.Paging.cs", "SectionDurationMs") + "ms",
                Number("MusicLibraryPage.Paging.cs", "SectionRise") + " DIP", "0.68→1", "分页不重播");
            Check("音乐整页退出", Number("SurfaceMotion.cs", "ExitMilliseconds") + "ms", "EndInput", "拖动");
            Check("集成播放器窗口进退", $"{Momoka.Playback.PlayerMotion.EnterMilliseconds}ms",
                $"{Momoka.Playback.PlayerMotion.CoverMilliseconds}ms", "首帧");
            var resources = Between(guide, "| 分面、多选、标签、分段选择 |", "\n");
            foreach (var brush in new[] { "EgSurfaceBrush", "EgSurfaceAltBrush", "EgAccentSoftBrush", "EgAccentBrush" })
                Assert.Contains(brush, resources);
            Assert.DoesNotContain("允许正在播放的 220ms 短过渡结束", guide);
        });
        Test("播放器中断探针在下一段开始前恢复动画档位和 GPU 偏好", () =>
        {
            var probe = File.ReadAllText(Path.Combine(Root(), "src", "Momoka.Shell", "PlayerMotionProbe.cs"));
            var stage = Between(probe, "阶段：动画中断与首帧保护", "阶段：进场半途退出再重进");
            Assert.Contains("var savedMotion = HomeMotion.PreferenceLevel;", stage);
            Assert.Contains("var savedGpu = HomeMotion.GpuPreferenceEnabled;", stage);
            Assert.Contains("finally { HomeMotion.ApplyPreference(savedMotion, savedGpu); }", stage);
        });
        Test("源码结构可定位短反馈、延迟回调和滚动命中的生产入口", () =>
        {
            var root = Root();
            var index = File.ReadAllText(Path.Combine(root, "docs", "源码结构.md"));
            foreach (var file in new[] { "FeedbackMotion", "ViewDebounce", "PhysicalCursorHit", "CoverHoverSession",
                "ArtworkArrival", "MusicPlayerPage.Input", "PlayerPoseDriver", "TrackRowPanel", "TrackRowWidths" })
            {
                var path = $"src/Momoka.Shell/Views/{file}.cs";
                Assert.Contains($"(../{path})", index);
                Assert.True(File.Exists(Path.Combine(root, path)), path);
            }
        });
    }

    /// <summary>
    /// 诊断页实时日志列表的条目过渡，合格时返回 null。只认显式的空 <c>TransitionCollection</c>：不设这一段就落回
    /// ListView 默认样式的 AddDelete/Content/Reorder/Entrance 四个系统过渡（WindowsAppSDK.WinUI 2.3.9 的
    /// Themes/generic.xaml），它们不听应用里的动画开关；属性元素里不写集合（空着或直接放过渡）的写法一律不认。
    /// </summary>
    private static string? LiveLogTransitionsViolation(XDocument xaml)
    {
        var list = xaml.Descendants().SingleOrDefault(element => element.Name.LocalName == "ListView"
            && (string?)element.Attribute("AutomationProperties.AutomationId") == "DiagnosticsLogList");
        if (list is null) return "找不到实时日志列表 DiagnosticsLogList";
        var property = list.Elements().SingleOrDefault(element => element.Name.LocalName == "ListView.ItemContainerTransitions");
        if (property is null) return "实时日志没有设 ItemContainerTransitions，落回 ListView 默认样式的系统增删过渡";
        if (property.Elements().ToList() is not [{ Name.LocalName: "TransitionCollection" } collection])
            return "ItemContainerTransitions 里应当只有一个显式的 TransitionCollection";
        return collection.HasElements
            ? "TransitionCollection 里还留着过渡：" + string.Join("、", collection.Elements().Select(element => element.Name.LocalName))
            : null;
    }

    private static List<string> ScrollViolations(string file, string source)
    {
        var violations = new List<string>();
        foreach (var (line, args) in Calls(source, ".ChangeView("))
        {
            var parts = SplitArguments(args);
            var last = parts.Count == 4 ? parts[3].Trim() : "";
            if (last is not ("true" or "disableAnimation: true") && !last.Contains("!HomeMotion.AnimationsEnabled", StringComparison.Ordinal))
                violations.Add($"{file}:{line} ChangeView 没有按动画开关关掉平滑滚动");
        }
        foreach (var name in new[] { ".ScrollTo(", ".ScrollBy(" })
            foreach (var (line, args) in Calls(source, name))
            {
                if (!args.Contains("ScrollingScrollOptions(", StringComparison.Ordinal)
                    || (Regex.IsMatch(args, @"ScrollingAnimationMode\.(Auto|Enabled)") && !args.Contains("HomeMotion.AnimationsEnabled", StringComparison.Ordinal)))
                    violations.Add($"{file}:{line} {name.Trim('.', '(')} 的动画不看开关");
            }
        foreach (var name in new[] { "StartBringIntoView(", "StartBringItemIntoView(" })
            foreach (var (line, args) in Calls(source, name))
            {
                var desired = Regex.Match(args, @"AnimationDesired\s*=\s*([^,}\s]+)");
                if (!desired.Success || desired.Groups[1].Value is not ("false" or "HomeMotion.AnimationsEnabled"))
                    violations.Add($"{file}:{line} {name.TrimEnd('(')} 没有按动画开关决定要不要平滑");
            }
        return violations;
    }

    private static IEnumerable<(int Line, string Arguments)> Calls(string source, string name)
    {
        for (var start = source.IndexOf(name, StringComparison.Ordinal); start >= 0;
             start = source.IndexOf(name, start + name.Length, StringComparison.Ordinal))
        {
            // 声明（private void ScrollGroups(...)）和别的标识符后缀不算调用。
            if (name[0] != '.' && start > 0 && (char.IsLetterOrDigit(source[start - 1]) || source[start - 1] == '_')) continue;
            var open = start + name.Length;
            var depth = 1;
            var index = open;
            for (; index < source.Length && depth > 0; index++)
            {
                if (source[index] is '(' or '[' or '{') depth++;
                else if (source[index] is ')' or ']' or '}') depth--;
            }
            yield return (source[..start].Count(c => c == '\n') + 1, source[open..(index - 1)]);
        }
    }

    private static List<string> SplitArguments(string arguments)
    {
        var parts = new List<string>();
        var depth = 0;
        var current = 0;
        for (var index = 0; index < arguments.Length; index++)
        {
            if (arguments[index] is '(' or '[' or '{') depth++;
            else if (arguments[index] is ')' or ']' or '}') depth--;
            else if (arguments[index] == ',' && depth == 0)
            {
                parts.Add(arguments[current..index]);
                current = index + 1;
            }
        }
        if (arguments[current..].Trim().Length > 0) parts.Add(arguments[current..]);
        return parts;
    }

    /// <summary>源码里从 <paramref name="start"/> 到其后第一个 <paramref name="end"/> 之间的一段；找不到即失败。</summary>
    private static string Between(string source, string start, string end)
    {
        var first = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(first >= 0, "找不到 " + start.Trim());
        var last = source.IndexOf(end, first + start.Length, StringComparison.Ordinal);
        Assert.True(last >= 0, "找不到 " + end.Trim());
        return source[first..last];
    }

    private static int Occurrences(string source, string text)
    {
        var count = 0;
        for (var index = source.IndexOf(text, StringComparison.Ordinal); index >= 0; index = source.IndexOf(text, index + text.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new AssertionException("找不到本次编译所属的工作树");
    }
}
