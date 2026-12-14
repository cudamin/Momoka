using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Momoka.Theming;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task SignInAppearanceAsync()
    {
        using var fixture = CreateFixture();
        var page = new SignInPage();
        page.Attach(fixture.Services);
        var vm = page.ViewModel;
        var motion = HomeMotion.PreferenceEnabled;
        HomeMotion.ApplyPreference(false);
        _root.Children.Add(page);
        // 壳里这页跟着 ShellPage 那棵登记过的树翻深浅；探针把它直接挂在 _root 上，不登记的话浅色那一遍是
        // 「浅色的面配框架的深色控件」（2026-12-01 首轮浅色截图：地址框占位和发现键都是白字）。
        ThemeHost.Register(page);
        try
        {
            page.Prepare();
            ResizeProbeClient(1280, 800);
            await LayoutAsync(page);
            Require(vm.Address.Length == 0 && vm.SavedVisibility == Visibility.Collapsed,
                "首次连接不应出现保存服务器入口");

            page.ShowRestoring("离线影院");
            await LayoutAsync(page);
            var progress = Descendants(page).OfType<ProgressBar>().Single();
            Require(progress.IsIndeterminate && progress.Visibility == Visibility.Visible
                && vm.AddressVisibility == Visibility.Collapsed && vm.CredentialVisibility == Visibility.Collapsed,
                "自动登录未显示进度或仍保留可提交的表单");
            await SaveProbeScreenAsync("signin-restoring.png");
            page.Prepare();

            // 五套深色色板共用一本 Dark 字典，光幕需要跟着强调色重画。高对比度只核浓度。
            var backdrop = Get<WelcomeBackdrop>(page, "WelcomeBackground");
            var art = Get<Grid>(backdrop, "WelcomeArt");
            var wash = Get<RadialGradientBrush>(backdrop, "WelcomeWashBrush");
            var beam = Get<RadialGradientBrush>(backdrop, "WelcomeBeamBrush");
            var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
            static bool Fades(RadialGradientBrush brush, Windows.UI.Color accent) =>
                brush.GradientStops.All(stop => stop.Color.R == accent.R && stop.Color.G == accent.G && stop.Color.B == accent.B)
                && brush.GradientStops.Zip(brush.GradientStops.Skip(1)).All(pair => pair.First.Color.A >= pair.Second.Color.A)
                && brush.GradientStops[0].Color.A > 0 && brush.GradientStops[^1].Color.A == 0;
            static bool Blends(double seen, double floor, byte ink, double reach)
            {
                var expected = floor + reach * (ink - floor);
                return Math.Abs(seen - expected) <= 10 + 0.15 * Math.Abs(expected - floor);
            }

            // 置顶拍一帧实屏：先改好要比的那一层、等布局落定，拍完原样放回。
            async Task<CompositionPlaybackProbe.ResizeScreenFrame> FrameAsync(Action prepare, Action restore)
            {
                prepare();
                await LayoutAsync(page);
                var topMost = _window!.TopMost;
                try
                {
                    _window.TopMost = true;
                    await Task.Delay(300);
                    var frame = CompositionPlaybackProbe.CaptureResizeFrame(_window.Handle, 0);
                    Require(frame.Stable, "光幕取样过程中客户区发生变化");
                    return frame;
                }
                finally
                {
                    _window.TopMost = topMost;
                    restore();
                }
            }

            // 屏上真画出来的颜色：同一点先藏起光幕取底色，再放出来取一次。只核画刷属性抓不到「换了主题、屏上
            // 还是第一次上墨的那套颜色」：2026-12-01 首轮实屏五套深色的顶边同为 (33,68,128)，浅色那张也是同一道
            // 蓝光，画刷上的停点颜色却全都对。
            async Task<(double R, double G, double B)> TopAsync(bool lit)
            {
                var frame = await FrameAsync(() => art.Visibility = lit ? Visibility.Visible : Visibility.Collapsed,
                    () => art.Visibility = Visibility.Visible);
                // 顶边中点往下 6 DIP：躲开窗口那道 1px 边框，仍在两支画刷的光心上。
                var scale = _root.XamlRoot.RasterizationScale;
                var at = page.TransformToVisual(_root).TransformPoint(new Point(page.ActualWidth / 2, 6));
                var left = (int)Math.Round(at.X * scale) - 2;
                var top = (int)Math.Round(at.Y * scale) - 2;
                Require(left >= 0 && top >= 0 && left + 5 <= frame.Width && top + 5 <= frame.Height,
                    "光幕取样点不在客户区内");
                double red = 0, green = 0, blue = 0;
                for (var y = top; y < top + 5; y++)
                    for (var x = left; x < left + 5; x++)
                    {
                        var index = (y * frame.Width + x) * 4;
                        blue += frame.Bytes[index];
                        green += frame.Bytes[index + 1];
                        red += frame.Bytes[index + 2];
                    }
                return (red / 25, green / 25, blue / 25);
            }

            // WCAG 2.x：sRGB 去伽马后按 0.2126／0.7152／0.0722 加权得相对亮度，对比度 = (亮 + 0.05) / (暗 + 0.05)。
            static double Luminance(double red, double green, double blue)
            {
                static double Linear(double channel)
                {
                    var value = channel / 255;
                    return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
                }
                return 0.2126 * Linear(red) + 0.7152 * Linear(green) + 0.0722 * Linear(blue);
            }

            // 两行次要字（品牌说明、表单说明）压在画布和光幕上的对比度：只把这两行的不透明度拨到 0（版面不动）
            // 拍一帧，在各自字框里找对字色最不利的那一点，按正文 4.5:1 要求。字色读控件自己的前景画刷。
            var captions = new[] { Get<TextBlock>(page, "BrandCaption"), Get<TextBlock>(page, "FormCaption") };
            async Task CaptionsAsync(string where)
            {
                var opacity = captions.Select(caption => caption.Opacity).ToArray();
                var frame = await FrameAsync(() => { foreach (var caption in captions) caption.Opacity = 0; },
                    () => { for (var index = 0; index < captions.Length; index++) captions[index].Opacity = opacity[index]; });
                var scale = _root.XamlRoot.RasterizationScale;
                foreach (var caption in captions)
                {
                    var ink = ((SolidColorBrush)caption.Foreground).Color;
                    var text = Luminance(ink.R, ink.G, ink.B);
                    var box = caption.TransformToVisual(_root).TransformBounds(new Rect(0, 0, caption.ActualWidth, caption.ActualHeight));
                    var left = (int)Math.Floor(box.Left * scale);
                    var top = (int)Math.Floor(box.Top * scale);
                    var right = (int)Math.Ceiling(box.Right * scale);
                    var bottom = (int)Math.Ceiling(box.Bottom * scale);
                    Require(caption.ActualHeight > 0 && left >= 0 && top >= 0 && right <= frame.Width && bottom <= frame.Height,
                        $"{where}：{caption.Name} 不在客户区内（{box}）");
                    var worst = double.MaxValue;
                    (byte R, byte G, byte B) under = default;
                    for (var y = top; y < bottom; y++)
                        for (var x = left; x < right; x++)
                        {
                            var index = (y * frame.Width + x) * 4;
                            var ground = Luminance(frame.Bytes[index + 2], frame.Bytes[index + 1], frame.Bytes[index]);
                            var ratio = (Math.Max(text, ground) + 0.05) / (Math.Min(text, ground) + 0.05);
                            if (ratio >= worst) continue;
                            worst = ratio;
                            under = (frame.Bytes[index + 2], frame.Bytes[index + 1], frame.Bytes[index]);
                        }
                    File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "signin-contrast.txt"),
                        $"{where} {ThemeHost.Current.Id} {caption.Name} 字色={ink.R},{ink.G},{ink.B} "
                        + $"最不利处={under.R},{under.G},{under.B} {worst:0.00}:1{Environment.NewLine}");
                    Require(worst >= 4.5,
                        $"{where}：{caption.Name} 在 {ThemeHost.Current.Id} 下对比度不足 4.5:1（{worst:0.00}:1，"
                        + $"字色={ink.R},{ink.G},{ink.B} 最不利处={under.R},{under.G},{under.B}）");
                }
            }

            async Task GlowAsync(string shot)
            {
                await LayoutAsync(page);
                var viewport = Get<ScrollView>(page, "FormScroll");
                var content = Get<StackPanel>(page, "FormContent");
                var origin = content.TransformToVisual(viewport).TransformPoint(new Point());
                Require(Math.Abs(origin.Y + content.ActualHeight / 2 - viewport.ActualHeight / 2) < 1,
                    "宽窗表单未在视口中居中");
                var accent = ThemeHost.ToColor(ThemeHost.Current.Colors.Accent);
                Require(art.Opacity == (contrast ? 0 : 1)
                    && Math.Abs(art.ActualWidth - page.ActualWidth) < 1 && Math.Abs(art.ActualHeight - page.ActualHeight) < 1,
                    $"光幕没有铺满整页或高对比度下没有让开：opacity={art.Opacity} art={art.ActualWidth:0}x{art.ActualHeight:0} page={page.ActualWidth:0}x{page.ActualHeight:0}");
                Require(contrast || Fades(wash, accent) && Fades(beam, accent),
                    $"光幕没有按 {ThemeHost.Current.Id} 的强调色从光心淡到透明");
                var under = await TopAsync(lit: false);
                var shown = await TopAsync(lit: true);
                // 取样点就在两层的光心，总浓度是两层第一个停点叠出来的那份；高对比度整层归零，亮暗两次应当一样。
                var reach = contrast ? 0
                    : 1 - (1 - wash.GradientStops[0].Color.A / 255.0) * (1 - beam.GradientStops[0].Color.A / 255.0);
                Require(Blends(shown.R, under.R, accent.R, reach) && Blends(shown.G, under.G, accent.G, reach)
                    && Blends(shown.B, under.B, accent.B, reach),
                    $"光幕屏上颜色没有跟着 {ThemeHost.Current.Id} 的强调色：底={under.R:0},{under.G:0},{under.B:0} "
                    + $"亮={shown.R:0},{shown.G:0},{shown.B:0} 强调色={accent.R},{accent.G},{accent.B} 浓度={reach:0.000}");
                await CaptionsAsync("宽窗地址页");
                await SaveProbeScreenAsync(shot);
            }

            foreach (var theme in UiThemes.All)
            {
                ThemeHost.Apply(theme.Id);
                await GlowAsync($"signin-{theme.Id}.png");
            }
            var darkPeak = wash.GradientStops[0].Color.A;

            // 浅色一档单独走一遍：跟随系统在本机多半落在深色，覆盖不到浅色那组峰值。
            var light = new UiSettings
            {
                Theme = UiThemes.DefaultId,
                AppearanceMode = UiThemes.ModeLight,
                TransparencyEffects = ThemeHost.TransparencyEnabled
            };
            ThemeHost.Apply(light);
            Require(!ThemeHost.Current.IsDark && page.ActualTheme == ElementTheme.Light, "浅色模式没有生效");
            await GlowAsync("signin-light.png");
            Require(contrast || wash.GradientStops[0].Color.A < darkPeak, "浅色模式的光幕没有降到浅色那一档浓度");

            ThemeHost.Apply(_options.Theme ?? "midnight");
            var mark = Get<Image>(page, "BrandMark");
            var wordmark = Get<TextBlock>(page, "BrandWordmark");
            // 999／1000 留着：旧版在这里切左右分栏，现在两边必须是同一套居中版式。
            foreach (var width in new[] { 1280, 1000, 999, 760, 600 })
            {
                ResizeProbeClient(width, 720);
                await LayoutAsync(page);
                var middle = page.ActualWidth / 2;
                var icon = mark.TransformToVisual(page).TransformPoint(new Point());
                var text = wordmark.TransformToVisual(page).TransformPoint(new Point());
                Require(Math.Abs(icon.X + mark.ActualWidth / 2 - middle) < 1
                    && Math.Abs(text.X + wordmark.ActualWidth / 2 - middle) < 1
                    && icon.Y >= 48 && text.Y >= icon.Y + mark.ActualHeight
                    && Math.Abs(art.ActualWidth - page.ActualWidth) < 1,
                    $"品牌没有居中站在光束下、侵入标题栏或光幕没铺满：width={width} icon={icon.X:0.0},{icon.Y:0.0} text={text.X:0.0},{text.Y:0.0} page={page.ActualWidth:0} art={art.ActualWidth:0}");
                await SaveProbeScreenAsync($"signin-address-{width}.png");
            }

            fixture.Settings.Servers.Add(new ServerProfile { Name = "客厅媒体库", Url = "https://cinema.invalid" });
            fixture.Settings.Servers.Add(new ServerProfile { Name = "家庭收藏", Url = "https://collection.invalid" });
            page.Prepare();
            Require(vm.SavedVisibility == Visibility.Visible && page.SavedMenuCount == 2,
                "保存服务器菜单没有跟随设置刷新");
            await LayoutAsync(page);
            var saved = Descendants(page).OfType<DropDownButton>().Single();
            Require(saved.ActualWidth > 0 && saved.ActualHeight > 0, "保存服务器入口尚未布局");
            try
            {
                saved.Flyout.ShowAt(saved);
                await SettleAsync();
                await SaveProbeScreenAsync("signin-saved.png", OpenMenuPopup());
            }
            finally { saved.Flyout.Hide(); }

            fixture.Transport.Reply = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/Users/Public", StringComparison.Ordinal)
                ? Task.FromResult(Json(new[]
                {
                    new EmbyUser { Id = "cinema", Name = "影院用户", HasPassword = true },
                    new EmbyUser { Id = "family", Name = "家人共享的媒体收藏账号", HasPassword = true }
                })) : Task.FromResult(FakeTransport.Standard(request));
            vm.Address = "https://cinema.invalid";
            await vm.ConnectCommand.ExecuteAsync(null);
            await LayoutAsync(page);
            Require(vm.Step == SignInStep.Credential && vm.Users.Count == 2 && !vm.Busy,
                "连接后未呈现账号页");
            var passwordHint = Descendants(Get<PasswordBox>(page, "PasswordInput")).OfType<TextBlock>()
                .Single(text => text.Name == "PlaceholderTextContentPresenter");
            Require(passwordHint.TextAlignment == TextAlignment.Center,
                "首次进入账号页时密码占位符未居中");
            await SaveProbeScreenAsync("signin-credential.png");

            // Reject an artificial password through the same command and error presentation used by
            // the form. The fixture transport never reaches a real server or credential store.
            fixture.Transport.Reply = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("/Users/AuthenticateByName", StringComparison.Ordinal)
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)) : Task.FromResult(FakeTransport.Standard(request));
            vm.Username = "影院用户";
            vm.Password = "fixture-password";
            await vm.SignInCommand.ExecuteAsync(null);
            await LayoutAsync(page);
            Require(Get<InfoBar>(page, "SignInNotice").IsOpen && vm.Step == SignInStep.Credential,
                "登录失败后未保留可重试的账号页");
            Require(ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(page.XamlRoot), Get<PasswordBox>(page, "PasswordInput")),
                "登录失败后焦点未回到密码框");

            ResizeProbeClient(600, 560);
            await LayoutAsync(page);
            var scroll = Get<ScrollView>(page, "FormScroll");
            Require(scroll.ScrollableHeight > 0, "短窗口中的错误及账号表单没有滚动空间");
            await ScrollProbeAsync(scroll, 0);
            // 最小窗口滚在顶上，整列贴着光心：两行说明文字离光最近就在这里。深色按探针主题，浅色余量最薄，另核一遍。
            await CaptionsAsync("最小窗口账号页顶部");
            ThemeHost.Apply(light);
            await CaptionsAsync("最小窗口账号页顶部");
            ThemeHost.Apply(_options.Theme ?? "midnight");
            await SaveProbeScreenAsync("signin-error-top.png");
            await ScrollProbeAsync(scroll, scroll.ScrollableHeight);
            var back = Descendants(page).OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "SignInBackButton");
            var top = back.TransformToVisual(scroll).TransformPoint(new Point());
            var bottom = back.TransformToVisual(scroll).TransformPoint(new Point(0, back.ActualHeight));
            Require(back.ActualHeight > 0 && top.Y >= 0 && bottom.Y <= scroll.ActualHeight + 1,
                $"短窗口滚到底部仍无法换服务器：back={back.ActualHeight:0.0} top={top.Y:0.0} bottom={bottom.Y:0.0} viewport={scroll.ActualHeight:0.0}/{scroll.ViewportHeight:0.0} offset={scroll.VerticalOffset:0.0}/{scroll.ScrollableHeight:0.0} state={scroll.State}");
            await SaveProbeScreenAsync("signin-error-bottom.png");

            vm.BackToAddressCommand.Execute(null);
            await LayoutAsync(page);
            // 内容收短后，滚动视图在随后的帧里把偏移夹回新的上限；地址页在最小窗口里一屏放得下，上限就是 0。
            // 有界等它落定，再严格核对。
            for (var attempt = 0; attempt < 40 && scroll.VerticalOffset >= 1; attempt++) await Task.Delay(25);
            Require(vm.Step == SignInStep.Address && !vm.NoticeOpen && scroll.VerticalOffset < 1 && scroll.ScrollableHeight < 1,
                $"返回地址页未恢复表单、错误或滚动位置（最小窗口里地址页须一屏放下）：step={vm.Step} notice={vm.NoticeOpen} "
                + $"offset={scroll.VerticalOffset:0.0}/{scroll.ScrollableHeight:0.0} viewport={scroll.ViewportHeight:0.0} state={scroll.State}");
            fixture.Settings.Servers.RemoveAt(1);
            page.Prepare();
            Require(vm.SavedVisibility == Visibility.Collapsed && page.SavedMenuCount == 1,
                "只剩一个保存服务器时未收起入口");
        }
        finally
        {
            page.Detach();
            _root.Children.Remove(page);
            vm.Dispose();
            HomeMotion.ApplyPreference(motion);
            ThemeHost.Apply(_options.Theme ?? "midnight");
            ResizeProbeClient(1420, 980);
        }
    }
}
