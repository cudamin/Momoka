using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Playback;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    /// <summary>
    /// 置顶图钉：中空轮廓与跟着姿势走的影子（2026-12-18 用户令「把播放页面的置顶按钮的图标改成中空的，顺便改下阴影」）。
    /// <para>
    /// 走真实按钮（<see cref="ButtonAutomationPeer.Invoke"/> → <c>OnTogglePin</c> → <c>SetPinned</c>）把未置顶斜 35°
    /// 与已置顶立正两档都拨一遍，核对：几何是同一外轮廓里的中空双轮廓（两条子路径、偶奇填充、几何框仍是 9.793×14），
    /// 显示实框是它的 1.2 倍（窗口档 11.75×16.8、全屏档 15.275×21.84）；
    /// 合成树上的影子精灵旋转跟着姿势走（未置顶 35°、置顶 0°、再拨回仍是 35°），模糊与不透明度是图钉那一档；
    /// 并在亮底上各留一张实屏 —— 影子压在亮画面上才看得出来，而中空窗口有没有被影子糊住也只有照片能回答。
    /// 匿名夹具、不登录、不播放、不写服务器。
    /// </para>
    /// </summary>
    private async Task PlayerPinInkAsync()
    {
        using var playerTitle = UsePlayerProbeTitleBar();
        using var fixture = await CreateFixture().SelectDefaultAsync();
        var settings = fixture.Settings;
        settings.Mpv.Pipeline = VideoPipelineKind.Integrated;
        settings.Danmaku.Enabled = false;
        var paths = CreateProbePaths("player-pin");
        using var client = new DandanPlayClient(settings, paths.Root, new RejectNetwork());
        var shaders = new ShaderGroupResolver(settings.Shaders);
        var playback = new PlaybackService(fixture.Session, settings, () => throw new InvalidOperationException("置顶图钉检查禁止真实播放"),
            new PlaybackPlanner(settings, shaders), allowPlayback: false);
        var vm = new PlayerViewModel(playback, fixture.SettingsService, fixture.Session, fixture.Images, shaders, fixture.Dispatcher, client)
        { Title = "置顶图钉 · 离线验证" };
        var handle = AttachControlHandle(fixture, playback);
        var page = new PlayerPage();
        page.Attach(vm, new ShellPage(), _window!);
        _root.Children.Add(page);
        var trace = new List<string>();
        try
        {
            // 亮底：与用户截图里那帧近白画面同一档，白图标只剩影子勾边，中空孔里有没有被糊住一眼可见。
            Get<Grid>(page, "VideoHost").Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF2, 0xF2, 0xF2));
            page.Visibility = Visibility.Visible;
            await LayoutAtClientSizeAsync(page, 1100, 640);
            ProbePlayerChromeSlice(page);
            await LayoutAsync(page);

            var pin = Get<Button>(page, "PinButton");
            var glyph = Get<PathIcon>(page, "PinGlyph");
            var box = Get<Viewbox>(page, "PinGlyphBox");

            var hollow = glyph.Data is PathGeometry { Figures.Count: 2 } geometry && geometry.FillRule == FillRule.EvenOdd;
            var bounds = glyph.Data?.Bounds ?? default;
            trace.Add($"geometry hollow={hollow} bounds={bounds.Width:0.###}x{bounds.Height:0.###}@({bounds.X:0.###},{bounds.Y:0.###})");
            Require(hollow, "置顶图钉不是中空双轮廓（两条子路径、偶奇填充）");
            Require(Math.Abs(bounds.Width - 9.793) < 0.02 && Math.Abs(bounds.Height - 14) < 0.02 && Math.Abs(bounds.X) < 0.02 && Math.Abs(bounds.Y) < 0.02,
                $"置顶图钉墨框不是几何那一对 9.793×14：{bounds.Width:0.###}×{bounds.Height:0.###}@({bounds.X:0.###},{bounds.Y:0.###})");
            trace.Add($"box window={box.ActualWidth:0.###}x{box.ActualHeight:0.###}");
            // PinGlyphBox 关掉布局取整（UseLayoutRounding=False），两档读到的都是精确的 1.2 / 1.56 倍。
            Require(Math.Abs(box.ActualWidth - 11.75) < 0.2 && Math.Abs(box.ActualHeight - 16.8) < 0.2,
                $"窗口档图钉实框不是 11.75×16.8（几何 9.793×14 的 1.2 倍）：{box.ActualWidth:0.###}×{box.ActualHeight:0.###}");

            var inkCheck = page.ProbeGlyphInk();
            trace.Add("glyph-ink " + inkCheck.Detail);
            Require(inkCheck.Ok, "图标影子名单不完整：" + inkCheck.Detail);

            // 第一档：未置顶（出厂默认，斜 35°）。
            Require(!_window!.TopMost && Math.Abs(Tilt(box) - PlayerPage.PinTiltDegrees) < 0.01,
                $"起步应为未置顶斜 {PlayerPage.PinTiltDegrees}°（TopMost={_window!.TopMost}，角度 {Tilt(box):0.#}）");
            CheckPinInk("未置顶", PlayerPage.PinTiltDegrees);
            await SaveProbeScreenAsync("player-pin-hollow-unpinned-screen.png");

            // 真实按钮拨到已置顶：窗口置顶、图钉立正、影子跟着回正。
            new ButtonAutomationPeer(pin).Invoke();
            await LayoutAsync(page);
            Require(_window.TopMost && Math.Abs(Tilt(box)) < 0.01,
                $"按下置顶键后窗口未置顶或图钉未立正（TopMost={_window.TopMost}，角度 {Tilt(box):0.#}）");
            CheckPinInk("已置顶", 0);
            await SaveProbeScreenAsync("player-pin-hollow-pinned-screen.png");

            // 全屏档（1.3 倍）：同一份几何与影子随 Viewbox 放大。
            _window.Fullscreen = true;
            page.ApplyChromeScale();
            await LayoutAsync(page);
            trace.Add($"box fullscreen={box.ActualWidth:0.###}x{box.ActualHeight:0.###}");
            Require(Math.Abs(box.ActualWidth - 15.275) < 0.2 && Math.Abs(box.ActualHeight - 21.84) < 0.2,
                $"全屏档图钉实框不是 15.275×21.84：{box.ActualWidth:0.###}×{box.ActualHeight:0.###}");
            CheckPinInk("全屏已置顶", 0);
            await SaveProbeScreenAsync("player-pin-hollow-fullscreen-screen.png");
            _window.Fullscreen = false;
            page.ApplyChromeScale();
            await LayoutAsync(page);

            // 再拨回未置顶：影子必须重新斜回去，不能停在立正那一格（这是改前旧写法最明显的一处：精灵只在
            // 初次量到尺寸时落位一次，之后角度怎么变影子都不跟）。
            new ButtonAutomationPeer(pin).Invoke();
            await LayoutAsync(page);
            Require(!_window.TopMost && Math.Abs(Tilt(box) - PlayerPage.PinTiltDegrees) < 0.01,
                $"再按一次置顶键后窗口未取消置顶或图钉未放斜（TopMost={_window.TopMost}，角度 {Tilt(box):0.#}）");
            CheckPinInk("再次未置顶", PlayerPage.PinTiltDegrees);
            await SaveProbeScreenAsync("player-pin-hollow-unpinned-again-screen.png");

            // 换回探针标准假图（右上角是偏暖的亮底）：白色笔画与影子同时看得见，看的是日常画面上的观感。
            var image = new BitmapImage();
            using (var stream = new MemoryStream(await FixtureImageAsync(640, 360)).AsRandomAccessStream()) await image.SetSourceAsync(stream);
            Get<Grid>(page, "VideoHost").Background = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
            await LayoutAsync(page);
            await SaveProbeScreenAsync("player-pin-hollow-scene-unpinned-screen.png");
            new ButtonAutomationPeer(pin).Invoke();
            await LayoutAsync(page);
            Require(_window.TopMost && Math.Abs(Tilt(box)) < 0.01, "假图背景下拨回置顶后图钉未立正");
            CheckPinInk("假图已置顶", 0);
            await SaveProbeScreenAsync("player-pin-hollow-scene-pinned-screen.png");

            await PlayerButtonInkAsync(page);
            Require(fixture.Actions.Plays == 0, "置顶图钉检查不应触发播放");
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "player-pin.txt"), trace);

            void CheckPinInk(string state, double wantRotation)
            {
                var ink = page.ReadPinInk();
                trace.Add($"{state}: topmost={_window.TopMost} tilt={Tilt(box):0.#} ink="
                    + (ink is { } reading
                        ? $"rotation={reading.Rotation:0.##} blur={reading.Blur:0.##} opacity={reading.Opacity:0.##} offsetY={reading.OffsetY:0.##}"
                        : "无"));
                Require(ink is { } value, $"{state}：读不到置顶图钉的影子精灵");
                Require(Math.Abs(ink!.Value.Rotation - wantRotation) < 0.5,
                    $"{state}：影子没有跟着图钉姿势走（要 {wantRotation:0.#}°，读到 {ink.Value.Rotation:0.##}°）");
                Require(Math.Abs(ink.Value.Blur - PlayerPage.PinInkBlur) < 0.01 && Math.Abs(ink.Value.Opacity - PlayerPage.PinInkOpacity) < 0.01,
                    $"{state}：图钉影子参数不是收紧后的那一档（要 {PlayerPage.PinInkBlur}/{PlayerPage.PinInkOpacity}，"
                    + $"读到 {ink.Value.Blur:0.##}/{ink.Value.Opacity:0.##}）");

                // 精灵的中心必须落在图钉框心上：2026-12-18 第一次改完把角度 35 写进了弧度属性
                // （Composition 的 RotationAngle 是弧度，35 rad ≈ 205°），读数仍像 35°，实屏斜着时影子
                // 却整颗倒过来。角度现在读 RotationAngleInDegrees，中心也一起量，别再让单位把读数骗过去。
                if (Get<Dictionary<Button, FrameworkElement>>(page, "_inkHosts").TryGetValue(pin, out var host)
                    && Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementChildVisual(host) is Microsoft.UI.Composition.SpriteVisual sprite)
                {
                    var glyphCentre = box.TransformToVisual(host)
                        .TransformPoint(new Windows.Foundation.Point(box.ActualWidth / 2, box.ActualHeight / 2));
                    var spriteCentreX = sprite.Offset.X + sprite.CenterPoint.X;
                    var spriteCentreY = sprite.Offset.Y + sprite.CenterPoint.Y;
                    trace.Add($"{state} 影子落位：精灵中心 ({spriteCentreX:0.##},{spriteCentreY:0.##})，图钉框心 ({glyphCentre.X:0.##},{glyphCentre.Y:0.##})");
                    Require(Math.Abs(spriteCentreX - glyphCentre.X) < 0.75 && Math.Abs(spriteCentreY - glyphCentre.Y) < 0.75,
                        $"{state}：影子精灵没有落在图钉框心上（精灵 ({spriteCentreX:0.##},{spriteCentreY:0.##})，"
                        + $"图钉 ({glyphCentre.X:0.##},{glyphCentre.Y:0.##})）");
                }
            }
        }
        finally
        {
            _window!.Fullscreen = false;
            _window.TopMost = false;
            Field(playback, "_active", null);
            Field(playback, "_current", null);
            page.Detach();
            page.Shutdown();
            _root.Children.Remove(page);
            await vm.ShutdownAsync();
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "player-pin.txt"), trace.Concat(handle.Commands));
        }
    }

    // 使用上面已经挂入的匿名播放器。侧轨需要自由显隐，故先量它，再固定浮层供原取景流程使用。
    private void ProbePlayerChromeSlice(PlayerPage page)
    {
        var chrome = Get<ChromeReveal>(page, "_chrome");
        Require(_window is { Fullscreen: false, IsMaximized: false }
            && !chrome.HoldChrome && !chrome.KeepChrome && !Get<bool>(page, "_cursorHidden"),
            "播放器控件检查需要普通窗口与未固定的浮层");
        var trace = new List<string>();
        var focused = chrome.WindowFocused;
        try
        {
            // 只给本页显隐模型喂坐标。按失焦窗口采样，合成的空闲时间不能触发系统光标隐藏。
            chrome.WindowFocused = false;
            var rail = page.ProbeRailFade();
            trace.Add($"ProbeRailFade ok={rail.Ok} {rail.Detail}");
            page.ShowChromeForShot(null, sampleMinimize: false);
            var clearance = page.ProbeClearance();
            trace.Add($"ProbeClearance ok={clearance.Ok} {clearance.Detail}");

            // 暂从自检名单拿掉图钉模拟漏挂，不拆真实合成树。随后恢复原位置并重复验收。
            var pin = Get<Button>(page, "PinButton");
            var inked = Get<List<Button>>(page, "_inked");
            var list = inked.Contains(pin) ? inked : Get<List<Button>>(page, "_haloed");
            var index = list.IndexOf(pin);
            Require(index >= 0, "控件检查前图钉已经缺影");
            list.RemoveAt(index);
            (bool Ok, string Detail) missing;
            try { missing = page.ProbeGlyphInk(); }
            finally { list.Insert(index, pin); }
            var restored = page.ProbeGlyphInk();
            trace.Add($"ProbeGlyphInk missingRejected={!missing.Ok} {missing.Detail} restored={restored.Ok} {restored.Detail}");
            Require(rail.Ok && clearance.Ok && !missing.Ok && restored.Ok
                && !chrome.CursorHidden && !Get<bool>(page, "_cursorHidden"),
                "匿名播放器控件检查未通过：" + string.Join("；", trace));
        }
        finally
        {
            chrome.WindowFocused = focused;
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "player-chrome-slice.txt"), trace);
        }
    }

    // 逐颗驱动 WinUI 的 CommonStates。只读取图标本身，不能替页面先调着墨函数。
    // Focus(Keyboard) 和模板按下态分别取景，日志明确区分它们与真实键盘输入。
    private async Task PlayerButtonInkAsync(PlayerPage page)
    {
        // 播放/暂停只在窄窗显示，原来的 1100 DIP 档会把它收起。
        await LayoutAtClientSizeAsync(page, 620, 540);
        var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        var keys = new[] { "BackButton", "PinButton", "MinimizeButton", "MaximizeButton", "CloseButton",
            "MuteButton", "PlayButton", "AudioButton", "SubtitleButton", "FullscreenButton" };
        var trace = new List<string> { $"input=CommonStates+Focus(Keyboard) contrast={contrast}" };
        var failures = new List<string>();
        var buttons = keys.Select(name => Get<Button>(page, name)).ToArray();
        var glyphs = buttons.ToDictionary(button => button, button => Descendants(button).OfType<IconElement>().ToArray());
        var focus = Get<Button>(page, "PlayButton");
        try
        {
            var focused = focus.Focus(FocusState.Keyboard);
            await LayoutAsync(page);
            trace.Add($"PlayButton focus={focused}/{focus.FocusState} visuals={focus.UseSystemFocusVisuals}");
            if (!focused || focus.FocusState != FocusState.Keyboard || !focus.UseSystemFocusVisuals) failures.Add("PlayButton focus");
            await SaveProbeScreenAsync("player-button-focus-screen.png");
            foreach (var role in new[] { "TitleInk", "SubtitleInk" })
            {
                var layer = Get<Border>(page, role);
                if (layer.IsHitTestVisible || (layer.Visibility == Visibility.Visible) == contrast
                    || ElementCompositionPreview.GetElementChildVisual(layer) is not Microsoft.UI.Composition.SpriteVisual
                        { Shadow: Microsoft.UI.Composition.DropShadow { Mask: not null } })
                    failures.Add($"{role}/mask");
                trace.Add($"{role} visible={layer.Visibility} hit={layer.IsHitTestVisible}");
            }
            var hosts = Get<Dictionary<Button, FrameworkElement>>(page, "_inkHosts");
            foreach (var key in new[] { "PlayButton", "AudioButton", "SubtitleButton", "FullscreenButton",
                "MinimizeButton", "MaximizeButton", "CloseButton" })
            {
                var button = Get<Button>(page, key);
                if (!hosts.TryGetValue(button, out var host)
                    || ElementCompositionPreview.GetElementChildVisual(host) is not Microsoft.UI.Composition.SpriteVisual
                        { Shadow: Microsoft.UI.Composition.DropShadow shadow } || shadow.Mask is null)
                {
                    failures.Add($"{key}/mask");
                    continue;
                }
                trace.Add($"{key} blur={shadow.BlurRadius} opacity={shadow.Opacity} offsetY={shadow.Offset.Y}");
                if (Math.Abs(shadow.BlurRadius - 2) > 0.01 || Math.Abs(shadow.Opacity - 0.9) > 0.01
                    || Math.Abs(shadow.Offset.Y - 1) > 0.01) failures.Add($"{key}/shadow");
            }

            foreach (var button in buttons)
            {
                var presenter = PanelPart<ContentPresenter>(button, "ContentPresenter");
                var states = VisualStateManager.GetVisualStateGroups(presenter).Single(group => group.Name == "CommonStates");
                var previous = states.CurrentState?.Name ?? (button.IsEnabled ? "Normal" : "Disabled");
                var expectedCount = button.Name is "MuteButton" or "PlayButton" ? 2 : 1;
                var others = buttons.Where(other => other != button).SelectMany(other => glyphs[other])
                    .Select(glyph => (Glyph: glyph, Ink: glyph.Foreground)).ToArray();
                try
                {
                    foreach (var state in new[] { "Normal", "PointerOver", "Pressed", "Disabled", "Normal" })
                    {
                        var moved = VisualStateManager.GoToState(button, state, false);
                        var hot = state is "PointerOver" or "Pressed";
                        var close = button.Name == "CloseButton";
                        var key = state == "Disabled" ? "PlayerInkDimBrush"
                            : hot && (!close || contrast) ? "PlayerStripHoverInkBrush" : "PlayerInkBrush";
                        var fillKey = (close ? "PlayerClose" : "PlayerStrip") + (state == "Pressed" ? "PressedBrush" : "HoverBrush");
                        var expected = page.Resources[key];
                        var actual = glyphs[button];
                        var isolated = others.All(pair => ReferenceEquals(pair.Ink, pair.Glyph.Foreground));
                        var ok = moved && states.CurrentState?.Name == state && isolated && actual.Length == expectedCount
                            && actual.All(glyph => ReferenceEquals(glyph.Foreground, expected))
                            && ReferenceEquals(presenter.Foreground, expected)
                            && (!hot || ReferenceEquals(presenter.Background, page.Resources[fillKey]));
                        trace.Add($"{button.Name} {state} actual={states.CurrentState?.Name} expected={key}/{Tone(expected as Brush)}"
                            + $" face={Tone(presenter.Foreground)} glyphs={string.Join(',', actual.Select(glyph => Tone(glyph.Foreground)))}"
                            + $" fill={Tone(presenter.Background)} isolated={isolated} ok={ok}");
                        if (!ok) failures.Add($"{button.Name}/{state}");
                        if (state == "Pressed" && button.Name is "PlayButton" or "MuteButton" or "BackButton" or "CloseButton")
                        {
                            await SaveProbeScreenAsync($"player-button-{button.Name}-pressed-screen.png");
                            if (button.Name is "PlayButton" or "MuteButton") CheckPressedGlyph(button, expected);
                        }
                    }
                }
                finally
                {
                    if (!VisualStateManager.GoToState(button, previous, false) || states.CurrentState?.Name != previous)
                        failures.Add($"{button.Name}/restore");
                }
            }
        }
        finally
        {
            trace.Add($"failures={failures.Count} {string.Join(',', failures)}");
            File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "player-button-ink.txt"), trace);
        }

        Require(failures.Count == 0, $"播放按钮模板与图标前景不一致：{string.Join('、', failures)}");

        // 静态暂停符是两道中空笔画。取景结束时必须只剩一帧，且内部文字笔画也要跟随前景。
        void CheckPressedGlyph(Button button, object expected)
        {
            var motion = Descendants(button).OfType<MorphingStateGlyph>().Single();
            var current = Get<FontIcon>(page, button.Name == "PlayButton" ? "PlayGlyph" : "MuteGlyph");
            var text = Descendants(current).OfType<TextBlock>().ToArray();
            var settled = !motion.IsAnimating && ReferenceEquals(motion.CurrentGlyph, current)
                && motion.Glyphs.Count == 2 && current.Opacity == 1 && motion.Glyphs[1].Opacity == 0
                && motion.MorphPath?.Visibility != Visibility.Visible;
            var painted = text.Length == 1 && text[0].Text == current.Glyph && text[0].Opacity == 1
                && expected is SolidColorBrush ink && text[0].Foreground is SolidColorBrush actual && actual.Color == ink.Color;
            trace.Add($"{button.Name} captured={current.Name} opacity={string.Join(',', motion.Glyphs.Select(icon => icon.Opacity))}"
                + $" animating={motion.IsAnimating} morph={motion.MorphPath?.Visibility.ToString() ?? "none"}"
                + $" text={string.Join(',', text.Select(part => Tone(part.Foreground)))} settled={settled} painted={painted}");
            if (!settled || !painted) failures.Add($"{button.Name}/captured");
        }

        static string Tone(Brush? value) => value is SolidColorBrush solid ? solid.Color.ToString() : value?.GetType().Name ?? "null";
    }

    private static double Tilt(FrameworkElement element) =>
        element.RenderTransform is Microsoft.UI.Xaml.Media.RotateTransform tilt ? tilt.Angle : -1;
}
