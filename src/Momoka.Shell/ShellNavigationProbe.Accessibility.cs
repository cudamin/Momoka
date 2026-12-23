using System.Net;
using System.Text;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task EpisodePlayMotionAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var bytes = await FixtureImageAsync(640, 360);
        fixture.Transport.Reply = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.Contains("/Images/", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) } : FakeTransport.Standard(request));
        var saved = HomeMotion.PreferenceEnabled;
        var readings = new List<string>();
        var exit = new Button { Content = "焦点移出", VerticalAlignment = VerticalAlignment.Top };
        var panel = new StackPanel { Height = 880, Padding = new Thickness(12, 28, 12, 0) };
        var scroll = new ScrollView { Content = panel, Height = 240, Width = 760 };
        _root.Children.Add(exit);
        _root.Children.Add(scroll);
        try
        {
            ResizeProbeClient(820, 510);
            _window!.SynchronizeContentLayout();
            HomeMotion.ApplyPreference(true);
            foreach (var container in new[] { false, true })
            {
                var name = container ? "item" : "button";
                var item = ProbeMovie("row-" + name, "第 1 集   初次相遇", "picture");
                item.Overview = "晨光从湖面升起，小镇迎来了新一天。";
                var card = new CardItem(item, fixture.Images, 208, wide: true);
                var row = new EpisodeRow { Card = card, IsHitTestVisible = false, ShowTrailingPlay = !container };
                Control host = container ? new ItemContainer { Child = row, IsTabStop = true }
                    : new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                host.Width = 690;
                panel.Children.Add(host);
                await LayoutAsync(panel);
                await UntilAsync(() => card.RowPoster is not null && row.IsLoaded);
                var play = Get<Button>(row, "HoverPlayButton");
                var glyph = (FontIcon)play.Content;
                var overlay = Get<Grid>(row, "Hover");
                Storyboard? Current() => Get<FeedbackMotion?>(row, "_playMotion")?.Current;
                async Task FocusAsync(bool enter)
                {
                    if (enter) await UntilAsync(() => !HoverScrollSensor.ScrollingRecently());
                    var target = enter ? host : exit;
                    Require(target.Focus(FocusState.Keyboard), name + " 无法转移键盘焦点");
                    await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(host.XamlRoot), target)
                        && Get<bool>(row, "_focused") == enter);
                    Require(overlay.Visibility == (enter ? Visibility.Visible : Visibility.Collapsed) && overlay.Opacity == 1,
                        name + " 浮层未立即显隐");
                    if (!enter) Require(Current() is null, name + " 离焦后时钟未撤销");
                }

                await FocusAsync(false);
                await FocusAsync(true);
                Require(play.IsTabStop == container && play.Visibility == Visibility.Visible, name + " 播放热区或 Tab 顺序改变");
                if (HomeMotion.AnimationsEnabled)
                {
                    var clock = Current() ?? throw new InvalidOperationException(name + " 箭头没有开始移动");
                    clock.Pause();
                    var drift = (TranslateTransform)glyph.RenderTransform;
                    await LayoutAsync(row);
                    var button = Bounds(play, host);
                    foreach (var ms in new[] { 0, 48, 100, 170 })
                    {
                        clock.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
                        var expected = -4 * Math.Pow(Math.Max(0, 1 - ms / 165d), 3);
                        await UntilAsync(() => Math.Abs(drift.X - expected) < .08);
                        Require(button == Bounds(play, host) && overlay.Opacity == 1 && play.Opacity == 1,
                            name + " 按钮随字形位移或淡出");
                        readings.Add($"{name} {ms}ms glyph={drift.X:F3} button={button} alpha={overlay.Opacity}");
                        if (!container) await SaveProbeScreenAsync($"row-play-{ms:000}-screen.png");
                    }
                    await FocusAsync(false);
                    await FocusAsync(true);
                    Current()!.Pause();
                    card.IsSelecting = true;
                    await UntilAsync(() => play.Visibility == Visibility.Collapsed && Current() is null);
                    card.IsSelecting = false;
                    await UntilAsync(() => play.Visibility == Visibility.Visible);
                    Require(drift.X == 0 && Current() is null, name + " 退出多选重播旧动画");
                    await FocusAsync(false);
                    await FocusAsync(true);
                    Current()!.Pause();
                    await ScrollProbeAsync(scroll, 18);
                    await UntilAsync(() => Current() is null && drift.X == 0);
                    await ScrollProbeAsync(scroll, 0);
                    await FocusAsync(false);
                    await FocusAsync(true);
                    Current()!.Pause();
                    HomeMotion.ApplyPreference(false);
                    Require(drift.X == 0 && Current() is null && overlay.Visibility == Visibility.Visible,
                        name + " 关闭动画仍有偏移或丢失播放键");
                    await FocusAsync(false);
                    await FocusAsync(true);
                    Require(Current() is null && drift.X == 0, name + " 关动画后重新聚焦启动了时钟");
                    HomeMotion.ApplyPreference(true);
                    await FocusAsync(false);
                    await FocusAsync(true);
                    using var first = row.BeginRemoval();
                    using var second = row.BeginRemoval();
                    first.Dispose();
                    Require(!host.IsHitTestVisible && !second.Completion.IsCompleted && Current() is null,
                        name + " 行离场没有接管图标或未共享等待");
                    row.Card = new CardItem(ProbeMovie("next-" + name, "下一集", "image"), fixture.Images, 208, wide: true);
                    Require(second.Completion.IsCompletedSuccessfully && host.IsHitTestVisible && !row.IsRemoving
                        && Get<Grid>(row, "Root").Opacity == 1 && drift.X == 0, name + " 换卡后残留离场姿态");
                }
                await FocusAsync(false);
                await FocusAsync(true);
                panel.Children.Remove(host);
                await UntilAsync(() => !row.IsLoaded && Current() is null);
            }
            Require(fixture.Actions.Plays == 0, "移动焦点意外触发了播放");
        }
        finally
        {
            HomeMotion.ApplyPreference(saved);
            _root.Children.Remove(scroll);
            _root.Children.Remove(exit);
            await File.WriteAllLinesAsync(Path.Combine(_options.Paths.LogDirectory, "row-play.txt"), readings);
        }
    }

    /// <summary>真实卡片与设置模板；只移动键盘焦点，不调用卡片动作、设置服务或网络。</summary>
    private async Task CardFocusAndSettingNamesAsync()
    {
        await EpisodePlayMotionAsync();
        ResizeInspect(1100, 900);
        var content = new StackPanel { Spacing = 12, Margin = new Thickness(24) };
        var exit = new Button { Name = "FocusProbeExit", Content = "焦点移出卡片" };
        content.Children.Add(exit);
        _root.Children.Add(content);
        var readings = new StringBuilder();
        try
        {
            foreach (var poster in new[] { true, false })
                foreach (var itemContainer in new[] { false, true })
                {
                    UserControl card = poster ? new PosterCard() : new EpisodeRow();
                    var name = card.GetType().Name + (itemContainer ? "/ItemContainer" : "/Button");
                    Control host = itemContainer
                        ? new ItemContainer { Child = card, IsTabStop = true }
                        : new Button { Content = card };
                    host.Width = 320;
                    host.Height = 120;
                    content.Children.Add(host);
                    try
                    {
                        await LayoutAsync(content);
                        await UntilAsync(() => card.IsLoaded);
                        var watch = Get<FocusWatch>(card, "_focus");
                        Require(ReferenceEquals(Get<Control>(watch, "_host"), host), name + " 焦点监听没有绑定外层单项容器");
                        Require(exit.Focus(FocusState.Keyboard), "离焦目标不能取得焦点");
                        await UntilAsync(() => !Get<bool>(card, "_focused"));
                        Require(host.Focus(FocusState.Keyboard), name + " 宿主不能取得焦点");
                        await UntilAsync(() => ReferenceEquals(FocusManager.GetFocusedElement(host.XamlRoot), host)
                            && Get<bool>(card, "_focused"));
                        Require(watch.Probe(), name + " 当前宿主诊断失败");
                        Require(exit.Focus(FocusState.Keyboard), "离焦目标不能再次取得焦点");
                        await UntilAsync(() => !Get<bool>(card, "_focused"));
                        readings.AppendLine(name + "：宿主身份、键盘进入和离开均通过");
                    }
                    finally
                    {
                        content.Children.Remove(host);
                        // ItemContainer.Child does not accept null. Removing the whole temporary host
                        // ends its visual lifetime; no child is reused by the next case.
                        await LayoutAsync(content);
                    }
                }

            // 将真实设置 DataTemplate 交给 ItemsControl 实例化，既验证绑定结果，也验证 UIA peer 的最终名称。
            var page = new SettingsPage();
            var selector = (SettingRowTemplates)page.Resources["EgSettingRows"];
            var writes = 0;
            SettingRow[] rows =
            [
                new SettingSliderRow("字号", null, 10, 100, 1, 50, _ => writes++, () => writes++),
                new SettingSliderRow("字幕缩放（%）", null, 50, 200, 5, 100, _ => writes++, () => writes++),
                new SettingColorRow("文字颜色", null, "#FFFFFF", _ => writes++, () => writes++),
                new SettingColorRow("描边颜色", null, "#000000", _ => writes++, () => writes++)
            ];
            var list = new ItemsControl { ItemsSource = rows, ItemTemplateSelector = selector };
            content.Children.Add(list);
            await LayoutAsync(content);
            var controls = Descendants(list).OfType<Control>()
                .Where(control => control is Slider || control is Button { Flyout: not null }).ToArray();
            Require(controls.Length == rows.Length, $"设置控件数量不符：{controls.Length}");
            foreach (var row in rows)
            {
                var control = controls.SingleOrDefault(candidate => AutomationProperties.GetName(candidate) == row.Label);
                Require(control is not null, "设置控件未使用具体名称：" + row.Label);
                Require(FrameworkElementAutomationPeer.CreatePeerForElement(control!)?.GetName() == row.Label,
                    "UIA peer 没有暴露具体名称：" + row.Label);
                Require(control!.Focus(FocusState.Keyboard), "设置控件不能接受键盘焦点：" + row.Label);
                readings.AppendLine("设置名称：" + row.Label);
            }
            Require(writes == 0, "只读取名称和改变焦点却提交了设置");

            // 负向用例：退回旧的统一名称时，同一断言必须能检测到差异。
            var first = controls.OfType<Slider>().First();
            var originalName = AutomationProperties.GetName(first);
            AutomationProperties.SetName(first, "mpv 参数滑块");
            Require(FrameworkElementAutomationPeer.CreatePeerForElement(first)?.GetName() != originalName,
                "名称检查未能识别旧的通用名称");
            AutomationProperties.SetName(first, originalName);
            await SaveProbeScreenAsync("card-focus-setting-names-screen.png");
            await File.WriteAllTextAsync(Path.Combine(_options.Paths.LogDirectory, "card-focus-setting-names.txt"), readings.ToString());
        }
        finally
        {
            _root.Children.Remove(content);
        }
    }
}
