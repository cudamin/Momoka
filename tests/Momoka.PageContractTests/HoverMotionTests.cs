using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 封面悬停与预览动效：2026-12-18 用户令移除媒体卡与订阅封面的放大动画，悬停与滚动只保留暗罩与操作层，
/// 预览面板仍用弹簧撑开。这里钉住「不再放大」与预览路径；实际手感、遮挡和减弱动效下的落定仍靠运行截图与探针。
/// </summary>
internal static class HoverMotionTests
{
    internal static void Register()
    {
        Test("悬浮预览：封面和徽标播放动图，过渡层不提前播放且保留动态封面", () =>
        {
            var source = Read("src/Momoka.Shell/Views/CardPreview.xaml.cs");
            Assert.Contains("_previewAnimation = new AnimatedPoster(PreviewImage, preview: true);", source);
            Assert.DoesNotContain("new AnimatedPoster(TransitionImage", source);
            Assert.Contains("new AnimatedPoster(LogoImage, preview: true)", source);
            Assert.Contains("ReferenceEquals(_previewAnimation.OriginalSource, artwork)", source);
            Assert.Contains("_pendingArtwork ?? TransitionImage.Source", source);
            Assert.Contains("if (Poster is { } poster && PosterCache.IsAnimated(poster))",
                Read("src/Momoka.Shell/Presentation/CardItem.cs"));
            Assert.Contains("PreviewImage.Source = TransitionImage.Source = LogoImage.Source = null;", source);
            var loader = Read("src/Momoka.Shell/Media/PosterLoader.cs");
            Assert.Contains("DecodePixelWidth = PosterDecodeSize.Width(bytes, logicalWidth)", loader);
        });
        Test("悬停放大：媒体卡已移除整卡与封面放大，只保留遮罩、播放键与按下回弹", () =>
        {
            // 2026-12-18 用户令「谁让你自作主张添加封面放大的动画了去掉」。
            var xaml = Read("src/Momoka.Shell/Views/PosterCard.xaml");
            Assert.DoesNotContain("PosterMotion", xaml);
            var posterStart = xaml.IndexOf("x:Name=\"Poster\"", StringComparison.Ordinal);
            Assert.True(posterStart >= 0, "找不到媒体卡封面图片");
            var posterTag = xaml[posterStart..xaml.IndexOf('>', posterStart)];
            Assert.DoesNotContain("RenderTransform", posterTag);
            Assert.Contains("CardMotion", xaml);
            var source = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            Assert.Contains("var actionsVisible = _hovered || keyboardFocused;", source);
            Assert.Contains("var scale = enabled && _pressed ? 0.985 : 1;", source);
            Assert.Contains("board.AddDouble(CardMotion, \"ScaleX\", from.Item1, scale, duration);", source);
            Assert.DoesNotContain("HoverScale", source);
            Assert.DoesNotContain("PosterMotion", source);
            Assert.DoesNotContain("_maskLifted", source);
            Assert.DoesNotContain("1.045", source);
            Assert.DoesNotContain("new BackEase", source);
            Assert.DoesNotContain("XamlCompInterop", source);
        });

        Test("普通和订阅海报的遮罩可打断，滚动跳过建表，移除与悬停不能同时操作卡片", () =>
        {
            foreach (var name in new[] { "PosterCard", "MoviePilotSubscriptionPoster" })
            {
                var source = Read($"src/Momoka.Shell/Views/{name}.xaml.cs");
                var animate = Block(source, name == "PosterCard" ? "private void AnimateCard(" : "private void Animate(");
                Assert.Contains("_motion?.Current is not null && goal == _motionGoal", animate);
                Assert.Contains(".Play(board, Settle);", animate);
                Assert.Contains("if (shadeChanges)", animate);
                Assert.Contains("if (pressChanges)", animate);
                Assert.True(animate.IndexOf("HoverShade.Opacity = shade;", StringComparison.Ordinal) is >= 0 and var target
                    && target < animate.IndexOf("void Settle()", StringComparison.Ordinal), "中断后不变的轨道没有预置终值");
                Assert.True(animate.IndexOf("if (snapOverlay)", StringComparison.Ordinal) < animate.IndexOf("new Storyboard()", StringComparison.Ordinal));
                Assert.Contains("_motion?.Stop();", Block(source, "private void ResetMotion("));
                Assert.DoesNotContain("board.Begin()", animate);
            }
            var card = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            Assert.Contains("if (IsRemoving) return;", Block(card, "private void AnimateCard("));
            var removal = Block(card, "internal FocusWatch.RemovalHold BeginRemoval(");
            Assert.Contains("if (!hold.First) return hold;", removal);
            Assert.Contains("Play(board, hold.Land)", removal);
            Assert.Contains("Root.Opacity = 0;", removal);
            Assert.Contains("(actionsVisible, actionsVisible || _previewOpen, _pressed)", card);
            var home = Read("src/Momoka.Shell/Views/HomePage.Removal.cs");
            Assert.Contains("holds.Add(poster.BeginRemoval())", home);
            Assert.Contains("foreach (var hold in holds) hold.Dispose();", home);
            var resume = Read("src/Momoka.Shell/Views/ResumeRemoval.cs");
            Assert.Contains("using var hold = element is PosterCard poster ? poster.BeginRemoval() : ((EpisodeRow)element).BeginRemoval();", resume);
            Assert.Contains("hold.Completion.WaitAsync(token)", resume);
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.SidebarLibraryNavigation.cs");
            Assert.Contains("stale.Dispose()", probe);
            Assert.Contains("!next.Completion.IsCompleted", probe);
        });

        Test("移除卡片屏蔽宿主指针与二次调用，旧的等待者不得改写新容器的状态", () =>
        {
            var poster = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            Assert.Contains("_focus.HoldForRemoval(ResetRemoval)", Block(poster, "internal FocusWatch.RemovalHold BeginRemoval("));
            Assert.Contains("_focus.CancelRemoval()", Block(poster, "private void ResetMotion("));
            var row = Read("src/Momoka.Shell/Views/EpisodeRow.xaml.cs");
            Assert.Contains("row._focus.CancelRemoval()", Block(row, "private static void OnCardChanged("));
            Assert.Contains("if (!hold.First) return hold;", Block(row, "internal FocusWatch.RemovalHold BeginRemoval("));
            Assert.Contains("IsRemoving", Block(poster, "private void Raise("));
            var home = Read("src/Momoka.Shell/Views/HomePage.xaml.cs");
            Assert.Contains("IsRemoving", Block(home, "private void OnCardClicked("));
            Assert.Contains("IsRemoving", Block(home, "private void OnCardContextRequested("));
            var library = Read("src/Momoka.Shell/Views/LibraryPage.xaml.cs");
            var wall = Block(library, "private void OnItemInvoked(");
            var shelf = Block(library, "private void OnShelfCardClicked(");
            Assert.Contains("IsRemoving", wall);
            Assert.Contains("IsRemoving: false", shelf);
            foreach (var entry in new[] { wall, shelf })
            {
                Assert.Contains("_selecting", entry);
                Assert.Contains("ConsumeActionInvoke(card)", entry);
                Assert.Contains("OpenCard(card,", entry);
            }
            var open = Block(library, "private void OpenCard(");
            Assert.Contains("CardDetailTransition.Navigate(this, poster,", open);
            Assert.Contains("NavigationTiming.Click(\"card\");", open);
            Assert.Contains("ViewModel.Open(card);", open);
            Assert.Contains("IsRemoving", Block(library, "private void OnCardContextRequested("));
            var resume = Read("src/Momoka.Shell/Views/ResumeRemoval.cs");
            Assert.DoesNotContain("host.IsHitTestVisible = hit", resume);
            Assert.Contains("!host.IsHitTestVisible", Read("src/Momoka.Shell/ShellNavigationProbe.SidebarLibraryNavigation.cs"));
        });

        Test("悬停按钮：静止卡不创建操作树，首次指针或键盘动作才加载", () =>
        {
            var xaml = Read("src/Momoka.Shell/Views/PosterCard.xaml");
            var source = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            Assert.Contains("x:Name=\"Hover\" x:Load=\"False\"", xaml);
            Assert.Contains("internal Grid EnsureActionLayer()", source);
            Assert.Contains("if (hover is null && !actionsVisible && !_pressed) return;", source);
            Assert.Contains("hover ??= EnsureActionLayer();", source);
            Assert.Contains("var hover = EnsureActionLayer();", source);
            Assert.Contains("board.AddDouble(hover, \"Opacity\", from.Item2, opacity, duration);", source);
        });

        Test("悬停放大：鼠标移动与计时都核对真实封面位置，保留按钮即时反馈", () =>
        {
            var source = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            var sensor = Read("src/Momoka.Shell/Views/HoverScrollSensor.cs");
            Assert.Contains("Root.AddHandler(PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);", source);
            Assert.Contains("e.Pointer.PointerDeviceType != PointerDeviceType.Mouse", source);
            Assert.Contains("HoverScrollSensor.TryReadPointerOver(Art, out position)", source);
            Assert.Contains("target.TransformToVisual(content)", sensor);
            Assert.Contains("position = (cursor.X, cursor.Y);", sensor);
            var tickStart = source.IndexOf("private void OnHoverDwellTick(", StringComparison.Ordinal);
            var tickEnd = source.IndexOf("private void OpenPreview(", tickStart, StringComparison.Ordinal);
            var tick = source[tickStart..tickEnd];
            Assert.Contains("AnotherPopupOpen() || !TryReadCoverPointer(out var position)", tick);
            Assert.Contains("CancelHoverDwell();", tick);
            Assert.Contains("_hoverDwell.Observe(position.X, position.Y, now);", tick);
            Assert.Contains("_hoverDwell.TryComplete(now)", tick);
            Assert.Contains("hover.IsHitTestVisible = _hovered;", source);
            Assert.DoesNotContain("ArmPreview()", source);
            Assert.DoesNotContain("PreviewDwellMs = 1000", source);
            var watchStart = source.IndexOf("_watch = new HoverWatch(", StringComparison.Ordinal);
            var watchEnd = source.IndexOf("_focus = new FocusWatch(", watchStart, StringComparison.Ordinal);
            Assert.Contains("CancelHoverDwell();", source[watchStart..watchEnd]);

            foreach (var (start, end) in new[]
            {
                ("private static void OnCardChanged(", "private void OnLoaded("),
                ("private void OnUnloaded(", "private void AnimateCard("),
                ("private void ResetMotion(", "internal FocusWatch.RemovalHold BeginRemoval(")
            })
            {
                var first = source.IndexOf(start, StringComparison.Ordinal);
                var last = source.IndexOf(end, first, StringComparison.Ordinal);
                Assert.Contains("CancelHoverDwell();", source[first..last]);
            }
        });

        Test("封面操作层：指针停在播放键与已看／收藏／更多按钮上保留遮罩与按钮，不启动静止悬浮", () =>
        {
            // 2026-12-21 用户令「鼠标停在封面的播放按钮上的时候不触发悬浮」，
            // 随后又令「鼠标停在这三个按钮上的时候不要触发悬停」（已看／收藏／更多）。
            var source = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            var helperStart = source.IndexOf("private bool PointerOnHoverButton()", StringComparison.Ordinal);
            Assert.True(helperStart >= 0, "找不到操作层按钮命中判定");
            var helperEnd = source.IndexOf("private void OnPointerExited(", helperStart, StringComparison.Ordinal);
            Assert.True(helperEnd > helperStart, "操作层按钮命中判定缺少结尾边界");
            var helper = source[helperStart..helperEnd];
            Assert.Contains("_hovered", helper);
            Assert.Contains("Hover is { Visibility: Visibility.Visible }", helper);
            foreach (var button in new[] { "PlayButton", "WatchedButton", "FavoriteButton", "MoreButton" })
                Assert.Contains("PointerOverButton(" + button + ")", helper);
            Assert.Contains("button is { Visibility: Visibility.Visible }", helper);
            Assert.Contains("HoverScrollSensor.TryReadPointerOver(button, out _)", helper);

            var moved = Block(source, "private void OnPointerMoved(");
            var enter = moved.IndexOf("_watch.Enter();", StringComparison.Ordinal);
            var onButton = moved.IndexOf("if (PointerOnHoverButton())", StringComparison.Ordinal);
            var ready = moved.IndexOf("if (_pressed || _previewOpen || _hoverDwell.IsReady) return;", StringComparison.Ordinal);
            Assert.True(enter >= 0 && onButton > enter && ready > onButton,
                "指针进入封面先露出遮罩，再在操作层按钮上取消静止计时，最后才判断已就绪");
            Assert.Contains("CancelHoverDwell();", moved[onButton..ready]);
            Assert.Contains("return;", moved[onButton..ready]);

            var tick = Block(source, "private void OnHoverDwellTick(");
            Assert.Contains("|| PointerOnHoverButton()", tick);
            Assert.Contains("CancelHoverDwell();", tick);
            var open = Block(source, "private async Task OpenPreviewAfterDetailsAsync(");
            Assert.Contains("!_hovered || !_hoverDwell.IsReady || PointerOnHoverButton()", open);
        });

        Test("订阅封面更多按钮：指针停在右下角更多按钮上不启动静止悬浮，到点复核与收起口径一致", () =>
        {
            // 2026-12-21 用户令「停在订阅列表封面右下角的更多按钮的时候也不要触发悬停」。
            var source = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionPoster.xaml.cs");
            var helperStart = source.IndexOf("private bool PointerOnMoreButton()", StringComparison.Ordinal);
            Assert.True(helperStart >= 0, "找不到订阅封面更多按钮命中判定");
            var helperEnd = source.IndexOf("private void OnPointerMoved(", helperStart, StringComparison.Ordinal);
            Assert.True(helperEnd > helperStart, "订阅封面更多按钮命中判定缺少结尾边界");
            var helper = source[helperStart..helperEnd];
            Assert.Contains("_hovered", helper);
            Assert.Contains("SubscriptionMore.Visibility == Visibility.Visible", helper);
            Assert.Contains("HoverScrollSensor.TryReadPointerOver(SubscriptionMore, out _)", helper);

            var moved = Block(source, "private void OnPointerMoved(");
            var enter = moved.IndexOf("_watch.Enter();", StringComparison.Ordinal);
            var onMore = moved.IndexOf("if (PointerOnMoreButton())", StringComparison.Ordinal);
            var open = moved.IndexOf("if (_previewOpen) return;", StringComparison.Ordinal);
            Assert.True(enter >= 0 && onMore > enter && open > onMore,
                "指针进入封面先露出暗罩与更多按钮，再在更多按钮上取消静止计时，最后才判断预览已开");
            Assert.Contains("_previewDwellTimer?.Stop();", moved[onMore..open]);
            Assert.Contains("_previewDwell.Cancel();", moved[onMore..open]);
            Assert.Contains("return;", moved[onMore..open]);

            var tick = Block(source, "private void OnPreviewDwellTick(");
            Assert.Contains("|| PointerOnMoreButton()", tick);
            Assert.Contains("_previewDwell.Cancel();", tick);
        });

        Test("封面滚动：静止指针触发遮罩时取消悬停，未真实移动的指针不再开始静止计时", () =>
        {
            var poster = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            Assert.Contains("private readonly PreviewScrollWatch _hoverScrollWatch;", poster);
            Assert.Contains("_hoverScrollWatch = new PreviewScrollWatch(this, OnSurfaceScrolled);", poster);
            var loaded = Block(poster, "private void OnLoaded(");
            Assert.Contains("_hoverScrollWatch.Watch();", loaded);
            var cardChanged = Block(poster, "private static void OnCardChanged(");
            Assert.Contains("card._hoverScrollWatch.Watch();", cardChanged);
            var unloaded = Block(poster, "private void OnUnloaded(");
            Assert.Contains("_hoverScrollWatch.Stop();", unloaded);
            var scrolled = Block(poster, "private void OnSurfaceScrolled(");
            Assert.Contains("HoverScrollSensor.Scrolled();", scrolled);
            Assert.Contains("HoverScrollSensor.TryReadPointerOver(Root, out _)", scrolled);
            Assert.Contains("SnapReveal();", scrolled);
            Assert.Contains("_scrollMaskShown = true;", scrolled);
            Assert.Contains("CancelHoverDwell();", scrolled);
            Assert.Contains("AnimateCard(snapOverlay: true);", scrolled);
            Assert.Contains("_watch.Leave();", scrolled);
            var snapReveal = Block(poster, "private void SnapReveal()");
            Assert.Contains("_scrollMaskShown = true;", snapReveal);
            Assert.Contains("_snapHoverOverlay = true;", snapReveal);
            Assert.Contains("_watch.Enter();", snapReveal);
            Assert.Contains("_scrollMaskShown = false;", Block(poster, "private void ResetMotion()"));
            var watchCtor = poster[poster.IndexOf("_watch = new HoverWatch(", StringComparison.Ordinal)..poster.IndexOf("_focus = new FocusWatch(", StringComparison.Ordinal)];
            Assert.Contains("_scrollMaskShown = false;", watchCtor);
            Assert.Contains("HoverScrollSensor.ScrollingRecently()", watchCtor);
            var entered = Block(poster, "private void OnPointerEntered(");
            Assert.Contains("HoverScrollSensor.AllowsPointer()", entered);
            Assert.Contains("SnapReveal();", entered);
            var blockedEntry = entered[entered.IndexOf("if (!HoverScrollSensor.AllowsPointer())", StringComparison.Ordinal)..];
            Assert.True(blockedEntry.IndexOf("SnapReveal();", StringComparison.Ordinal)
                < blockedEntry.IndexOf("_watch.Enter();", StringComparison.Ordinal),
                "滚动后静止指针进入时先立即亮遮罩再看是否放行静止计时");
            var moved = Block(poster, "private void OnPointerMoved(");
            Assert.True(moved.IndexOf("if (!HoverScrollSensor.AllowsPointer())", StringComparison.Ordinal)
                < moved.IndexOf("_watch.Enter();", StringComparison.Ordinal),
                "滚动闸门先于静止计时，补发事件只走 SnapReveal 遮罩");
            Assert.Contains("SnapReveal();", moved);
            var tickStart = poster.IndexOf("private void OnHoverDwellTick(", StringComparison.Ordinal);
            var tick = Block(poster, "private void OnHoverDwellTick(", tickStart);
            Assert.Contains("HoverScrollSensor.AllowsPointer()", tick);
            var animate = Block(poster, "private void AnimateCard(bool snapOverlay = false)");
            Assert.Contains("if (snapOverlay)", animate);
            Assert.Contains("hover.Opacity = opacity;", animate);
            Assert.Contains("HoverShade.Opacity = shade;", animate);
            Assert.Contains("board.AddDouble(hover, \"Opacity\", from.Item2, opacity, duration);", animate);
            Assert.Contains("board.AddDouble(HoverShade, \"Opacity\", from.Item3, shade, duration);", animate);

            var subscription = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionPoster.xaml.cs");
            Assert.Contains("private readonly PreviewScrollWatch _hoverScrollWatch;", subscription);
            Assert.Contains("_hoverScrollWatch = new PreviewScrollWatch(this, OnSurfaceScrolled);", subscription);
            Assert.Contains("_hoverScrollWatch.Watch();", subscription);
            Assert.Contains("_hoverScrollWatch.Stop();", subscription);
            var subScrolled = Block(subscription, "private void OnSurfaceScrolled(");
            Assert.Contains("HoverScrollSensor.Scrolled();", subScrolled);
            Assert.Contains("HoverScrollSensor.TryReadPointerOver(Root, out _)", subScrolled);
            Assert.Contains("_previewDwell.Cancel();", subScrolled);
            Assert.Contains("_watch.Enter();", subScrolled);
            Assert.Contains("_watch.Leave();", subScrolled);
            Assert.Contains("Animate(snapOverlay: true);", subScrolled);
            Assert.Contains("if (_previewOpen) ClosePreview(immediately: true);", subScrolled);
            var subReveal = Block(subscription, "private void RevealScrollMask()");
            Assert.Contains("_snapHoverShade = true;", subReveal);
            Assert.Contains("Animate(snapOverlay: true);", subReveal);
            Assert.Contains("HoverScrollSensor.TryReadPointerOver(Root, out _)", subReveal);
            var subEntered = Block(subscription, "private void OnPointerEntered(");
            Assert.Contains("HoverScrollSensor.AllowsPointer()", subEntered);
            Assert.Contains("RevealScrollMask();", subEntered);
            var subMoved = Block(subscription, "private void OnPointerMoved(");
            Assert.Contains("HoverScrollSensor.AllowsPointer()", subMoved);
            Assert.Contains("RevealScrollMask();", subMoved);
            Assert.DoesNotContain("_lifted", subscription);
            Assert.DoesNotContain("_maskOnly", subscription);
            var subTick = Block(subscription, "private void OnPreviewDwellTick(");
            Assert.Contains("HoverScrollSensor.AllowsPointer()", subTick);
            Assert.Contains("!_hovered", subTick);
            var subAnimate = Block(subscription, "private void Animate(bool snapOverlay = false)");
            Assert.Contains("var active = _hovered || _focused;", subAnimate);
            Assert.Contains("var shade = _hovered ? HoverShadeOpacity : 0;", subAnimate);
            Assert.Contains("if (snapOverlay)", subAnimate);
            Assert.Contains("HoverShade.Opacity = shade;", subAnimate);
            Assert.Contains("board.AddDouble(HoverShade, \"Opacity\", fromShade, shade, duration);", subAnimate);
            var subRevealed = Block(subscription, "private void OnHoverRevealed(bool up)");
            Assert.Contains("HoverScrollSensor.ScrollingRecently()", subRevealed);
            Assert.Contains("ApplyHovered(up, snap);", subRevealed);

            var sensor = Read("src/Momoka.Shell/Views/HoverScrollSensor.cs");
            Assert.Contains("Native.GetCursorPos(out var cursor)", sensor);
            Assert.Contains("HoverScrollGate.Shared.Scrolled(cursor.X, cursor.Y);", sensor);
            Assert.Contains("gate.Allows(cursor.X, cursor.Y);", sensor);
            Assert.Contains("internal static bool ScrollingRecently()", sensor);
            Assert.Contains("HoverScrollGate.Shared.ScrolledWithin(Environment.TickCount64, ScrollSnapWindowMs)", sensor);
            Assert.Contains("TryReadPointerOver(FrameworkElement target", sensor);
            Assert.Contains("target.TransformToVisual(content)", sensor);
            Assert.DoesNotContain("PreviewScrollWatch", Read("src/Momoka.Shell/Views/PreviewPopupSupport.cs"));
            var scrollWatch = Read("src/Momoka.Shell/Views/PreviewScrollWatch.cs");
            Assert.Contains("case ScrollViewer viewer:", scrollWatch);
            Assert.Contains("viewer.ViewChanged += OnViewerScrolled;", scrollWatch);
            Assert.Contains("case ScrollView view:", scrollWatch);
            Assert.Contains("view.ViewChanged += OnViewScrolled;", scrollWatch);
        });

        Test("音乐封面遮罩：曲目缩略图与封面墙都挂滚动同步暗罩，与媒体卡共用遮罩色", () =>
        {
            var xaml = Read("src/Momoka.Shell/Views/MusicLibraryPage.xaml");
            foreach (var name in new[] { "TrackHoverShade", "TileHoverShade" })
            {
                Assert.Contains($"x:Name=\"{name}\"", xaml);
                var start = xaml.IndexOf($"x:Name=\"{name}\"", StringComparison.Ordinal);
                var tag = xaml[start..xaml.IndexOf("/>", start, StringComparison.Ordinal)];
                Assert.Contains("Background=\"{ThemeResource EgScrimBrush}\"", tag);
                Assert.Contains("IsHitTestVisible=\"False\"", tag);
                Assert.Contains("Opacity=\"0\"", tag);
                Assert.Contains("Loaded=\"OnCoverShadeLoaded\"", tag);
                Assert.Contains("Unloaded=\"OnCoverShadeUnloaded\"", tag);
            }
            var page = Read("src/Momoka.Shell/Views/MusicLibraryPage.Hover.cs");
            Assert.Contains("HoverMask.Attach(shade)", page);
            Assert.Contains("HoverMask.Detach(shade)", page);
            Assert.Contains("{ XamlRoot: null }", page);
            var mask = Read("src/Momoka.Shell/Views/HoverMask.cs");
            Assert.Contains("internal const double ShadeOpacity = 0.78;", mask);
            Assert.Contains("new PreviewScrollWatch(shade, OnSurfaceScrolled)", mask);
            Assert.Contains("HoverScrollSensor.Scrolled();", mask);
            Assert.Contains("HoverScrollSensor.AllowsPointer()", mask);
            Assert.Contains("HoverScrollSensor.TryReadPointerOver(_target, out _)", mask);
            Assert.Contains("_shade.Opacity = up ? ShadeOpacity : 0;", mask);
            Assert.Contains("target.PointerEntered += OnPointerEntered;", mask);
            Assert.Contains("target.PointerExited += OnPointerExited;", mask);
            Assert.Contains("point.X >= 0 && point.Y >= 0 && point.X < _target.ActualWidth", mask);
        });

        Test("悬停交互：指针按下和所有动作统一抑制，鼠标点击焦点不改变封面尺寸", () =>
        {
            var source = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            var pressStart = source.IndexOf("private void OnPointerPressed(", StringComparison.Ordinal);
            var pressEnd = source.IndexOf("private void OnPointerReleased(", pressStart, StringComparison.Ordinal);
            Assert.Contains("SuppressHoverDwell();", source[pressStart..pressEnd]);
            var raise = source[source.IndexOf("private void Raise(", StringComparison.Ordinal)..];
            Assert.True(raise.IndexOf("SuppressHoverDwell();", StringComparison.Ordinal)
                < raise.IndexOf("ActionRequested?.Invoke", StringComparison.Ordinal));
            Assert.Contains("FocusManager.GetFocusedElement(root) is Control { FocusState: FocusState.Keyboard }", source);
            Assert.Contains("if (!TryReadCoverPointer(out _)) _hoverDwell.Reset();", source);
        });

        Test("悬停预览：Popup独立于缩放卡片且屏幕像素加回弹窗偏移", () =>
        {
            var source = Read("src/Momoka.Shell/Views/PreviewPopupSupport.cs");
            Assert.DoesNotContain("Children.Add(popup)", source);
            Assert.Contains("cover.TransformToVisual(content).TransformBounds", source);
            Assert.Contains("CardPreviewPlacement.Horizontal(art.Left, art.Width, width, rootWidth, margin) + art.Left", source);
            Assert.Contains("CardPreviewPlacement.Vertical(art.Top, art.Height, height, rootHeight, margin) + art.Top", source);
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.HoverPreview.cs");
            Assert.Contains("var localBounds = Bounds(cover, preview);", probe);
            Assert.Contains("popup.HorizontalOffset + localBounds.Left", probe);
            Assert.Contains("popup.VerticalOffset + localBounds.Top", probe);
            var capture = probe.IndexOf("SaveProbeScreenAsync(\"hover-preview-subscription-screen.png\", popup)", StringComparison.Ordinal);
            var sample = probe.IndexOf("CheckPicture(preview, popup, 360, \"subscription\")", StringComparison.Ordinal);
            var invoke = probe.IndexOf("InvokeSubscriptionButton(Get<Button>(preview, name))", StringComparison.Ordinal);
            Assert.True(capture >= 0 && capture < sample && sample < invoke, "订阅面板在点击前须验证截图与图片实际可见");
        });

        Test("悬停预览：两种卡片都先填内容再测量，重开后忽略迟到关闭", () =>
        {
            var shared = Read("src/Momoka.Shell/Views/PreviewPopupSupport.cs");
            RequireOrder(shared, "preview.SetSize(width)", "show(preview, card)", "preview.Measure(",
                "preview.IsHitTestVisible = true", "popup.HorizontalOffset =", "popup.VerticalOffset =",
                "popup.IsOpen = true", "preview.Prepare(new Rect(art.Left - popup.HorizontalOffset, art.Top - popup.VerticalOffset");
            RequireOrder(shared, "popup.Closed +=", "if (!popup.IsOpen) dismissed();");
            RequireOrder(shared, "preview.IsHitTestVisible = false", "immediately || !HomeMotion.AnimationsEnabled",
                "preview.PlayExit(", "if (!reopened()) Reset();", "popup.IsOpen = false", "preview.Reset();");
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.HoverPreview.cs");
            RequireOrder(probe, "var originalTopMost = _window!.TopMost;", "try", "_window.TopMost = true;",
                "Require(ShowPreview() == card.Title", "foreach (var theme in UiThemes.All)", "ThemeHost.Apply(theme)",
                "RequireCurrentPreview(poster, card, preview, theme.Id", "SaveProbeScreenAsync($\"hover-preview-{theme.Id}-screen.png\", PopupContaining(preview))",
                "RequireCurrentPreview(poster, card, preview, theme.Id", "CheckPicture(preview, popup, width, theme.Id)", "await CheckSubscriptionAsync();",
                "finally", "_window.TopMost = originalTopMost;");
            RequireOrder(Read("src/Momoka.Shell/ShellNavigationProbe.LibraryHover.cs"),
                "void RequireCurrentPreview(", "popup.IsOpen", "Get<bool>(poster, \"_previewOpen\")",
                "ReferenceEquals(popup.Child, preview)", "ReferenceEquals(Get<CardItem?>(preview, \"_card\"), card)");
            foreach (var name in new[] { "PosterCard", "MoviePilotSubscriptionPoster" })
            {
                var source = Read($"src/Momoka.Shell/Views/{name}.xaml.cs");
                Assert.DoesNotContain("Root.Children.Add(_previewHost);", source);
                RequireOrder(source, "private void OpenPreview()", "PreviewPopup.Watch(_preview,", "PreviewPopup.Create(XamlRoot",
                    "PreviewPopup.Open(_previewHost, _preview!", "Root, Art,", name == "PosterCard" ? "preview.Show(card)" : "preview.ShowSubscription(subscription)",
                    "_previewOpen = true", "_preview!.PlayEnter();", "WatchPreviewScroll();");
                RequireOrder(source, "private void ClosePreview(", "_previewOpen = false", "_previewWatch?.Leave();",
                    "UnwatchPreviewScroll();", "PreviewPopup.Close(_previewHost, _preview, immediately, () => _previewOpen)");
            }

            static void RequireOrder(string source, params string[] parts)
            {
                var start = 0;
                foreach (var part in parts)
                {
                    var index = source.IndexOf(part, start, StringComparison.Ordinal);
                    Assert.True(index >= start, part);
                    start = index + part.Length;
                }
            }
        });

        Test("悬停预览：演职人员的人物卡不弹预览面板", () =>
        {
            var source = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            var start = source.IndexOf("private bool PreviewEligible(", StringComparison.Ordinal);
            var end = source.IndexOf("private void StartHoverDwellTimer(", start, StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start, "找不到 PreviewEligible");
            Assert.Contains("card.Item.Type != EmbyItemType.Person", source[start..end],
                "演职人员卡不是导航卡，必须按人物类型再挡一次预览");
        });

        Test("主页命中探针：显式打开分隔线后量边界，保留原主页无通栏线检查", () =>
        {
            var source = Read("src/Momoka.Shell/ShellNavigationProbe.HomeHeader.cs");
            Assert.Contains("!initialRule && rule.Visibility == Visibility.Collapsed", source);
            Assert.True(source.IndexOf("head.ShowRule = true;", StringComparison.Ordinal)
                < source.IndexOf("!HitsScope(Center(rule))", StringComparison.Ordinal));
            Assert.Contains("head.ShowRule = initialRule;", source);
            Assert.Contains("负向检查没有检测到整行点击回归", source);
            Assert.Contains("Get<Grid>(card, \"Root\").IsHitTestVisible = false;", source);
            Assert.Contains("Call(card, \"ResetMotion\");", source);
            Assert.Contains("对齐检查未检出旧的居中布局", source);
        });
        Test("外壳队列：初始空ViewModel安全隐藏，独占Detach后保留队列", () =>
        {
            var source = Read("src/Momoka.Shell/Views/ShellPage.xaml.cs");
            var start = source.IndexOf("bool IShellActions.CanQueueVideo(", StringComparison.Ordinal);
            var end = source.IndexOf("/// <summary>进播放前", start, StringComparison.Ordinal);
            var queue = source[start..end];
            Assert.DoesNotContain("Player.Attached", queue);
            Assert.Contains("Player.ViewModel?.CanQueue(item) == true", queue);
            Assert.Contains("Player.ViewModel?.Queue(item, next) == true", queue);
            Assert.Contains("Player.ViewModel?.HasPendingQueue == true", queue);
            Assert.Contains("Player.ViewModel?.CanResumeQueue == true", queue);
            Assert.Contains("Player.ViewModel is not { CanResumeQueue: true } player", queue);
            Assert.Contains("Player.ViewModel?.ClearQueue()", queue);
            Assert.Contains("Player.ViewModel is { } player", queue);
            var page = Read("src/Momoka.Shell/Views/PlayerPage.xaml.cs");
            var detach = page[page.IndexOf("internal void Detach()", StringComparison.Ordinal)..];
            detach = detach[..detach.IndexOf("// ---- 输出尺寸", StringComparison.Ordinal)];
            Assert.DoesNotContain("ViewModel = null", detach);
        });
        Test("整理菜单探针：保留真实菜单验收并记录激活结果，不强求前台", () =>
        {
            var source = Read("src/Momoka.Shell/ShellNavigationProbe.SeriesResourceBrowser.cs");
            Assert.DoesNotContain("UntilAsync(() => Native.GetForegroundWindow() == handle)", source);
            Assert.Contains("mp-series-menu-activation.txt", source);
            Assert.Contains("UntilAsync(() => menu.IsOpen", source);
            Assert.Contains("整理清单菜单超出窗口可用边界", source);
            Assert.Contains("菜单缺少运行时UIA句柄或名称", source);
        });

        Test("标题栏自检：切换前后取同一真实拖动点，避开按钮洞", () =>
        {
            var run = Read("src/Momoka.Shell/ShellSelfCheck.Run.cs");
            var frame = Read("src/Momoka.Shell/ShellSelfCheck.Frame.cs");
            Assert.DoesNotContain("HitAt(window, 8, 16)", run);
            Assert.Contains("CaptionDragPoint(window)", run);
            Assert.Contains("window.TitleBarMetrics.Height / scale - 2", frame);
            Assert.Contains("captionBefore.Hit == Native.HitCaption", frame);
            Assert.Contains("HitAt(window, captionBefore.Point.X, captionBefore.Point.Y) == Native.HitCaption", frame);
            Assert.Contains("centre == Native.HitClient", frame);
            Assert.Contains("beyond == Native.HitCaption", frame);
        });
        Test("订阅封面悬浮：主页两排与订阅列表共用同一条静止计时和预览面板", () =>
        {
            var preview = Read("src/Momoka.Shell/Views/CardPreview.xaml.cs");
            Assert.Contains("internal void ShowSubscription(MoviePilotSubscriptionCard card)", preview);
            Assert.Contains("SubscriptionBlock.Visibility = Visibility.Visible;", preview);
            Assert.Contains("PlayButton.Visibility = Visibility.Collapsed;", preview);
            Assert.Contains("card.ProgressCount", preview);
            Assert.Contains("card.SubscriberName", preview);
            Assert.Contains("查看{card.Title}订阅详情", preview);
            // 同日后续用户令「去掉 订阅状态 订阅中 那一行」：状态行连标签带值整行删除，不再按值显隐。
            Assert.DoesNotContain("SubscriptionStateRow", Read("src/Momoka.Shell/Views/CardPreview.xaml"));
            Assert.DoesNotContain("SubscriptionStateText", preview);
            Assert.DoesNotContain("CardPreview_SubscriptionState.Text", Read("src/Momoka.Shell/Strings/zh-Hans/Resources.resw"));
            Assert.DoesNotContain("CardPreview_SubscriptionState.Text", Read("src/Momoka.Shell/Strings/en-US/Resources.resw"));
            Assert.Contains("CardPreview_SubscriptionUpdated.Text", Read("src/Momoka.Shell/Strings/zh-Hans/Resources.resw"));
            Assert.Contains("CardPreview_SubscriptionUpdated.Text", Read("src/Momoka.Shell/Strings/en-US/Resources.resw"));

            // 2026-11-24 用户令「右上角添加一个编辑订阅按钮」：媒体预播放键的位置在订阅模式换成编辑键，
            // 标题按它的实际宽度让位；点它抛出 EditRequested，由宿主接上同一条订阅编辑窗口。
            // 2026-11-28 用户令「这个编辑订阅按钮改为 图标+订阅」，随后「订阅改为编辑」：可见字只剩「编辑」，
            // 动作语义交给铅笔图标和仍写「编辑订阅」的无障碍名称／悬停提示；中英资源键一一对齐。
            var cardXaml = Read("src/Momoka.Shell/Views/CardPreview.xaml");
            Assert.Contains("AutomationProperties.AutomationId=\"CardPreviewEditSubscription\"", cardXaml);
            Assert.Contains("x:Name=\"EditSubscriptionSlot\"", cardXaml);
            var editButton = cardXaml[cardXaml.IndexOf("x:Name=\"EditSubscriptionButton\"", StringComparison.Ordinal)..];
            editButton = editButton[..editButton.IndexOf("</Button>", StringComparison.Ordinal)];
            Assert.Contains("Glyph=\"&#xE70F;\"", editButton);
            Assert.Contains("x:Uid=\"CardPreview_EditSubscriptionLabel\"", editButton);
            Assert.Contains("Text=\"编辑\"", editButton);
            Assert.Contains("Spacing=\"8\"", editButton);
            Assert.DoesNotContain("Content=\"编辑订阅\"", editButton);
            foreach (var locale in new[] { "zh-Hans", "en-US" })
            {
                var resw = Read($"src/Momoka.Shell/Strings/{locale}/Resources.resw");
                Assert.Contains("CardPreview_EditSubscriptionLabel.Text", resw);
                Assert.Contains("CardPreview_EditSubscription.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name", resw);
                Assert.Contains("CardPreview_EditSubscription.[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip", resw);
                Assert.DoesNotContain("CardPreview_EditSubscription.Content", resw);
            }
            Assert.Contains("internal event EventHandler? EditRequested;", preview);
            Assert.Contains("EditSubscriptionSlot.Visibility = Visibility.Visible;", preview);
            Assert.Contains("EditSubscriptionButton.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));", preview);
            Assert.Contains("EditSubscriptionButton.DesiredSize.Width + HeadingActionGap", preview);
            Assert.Contains("EditSubscriptionSlot.Visibility = Visibility.Collapsed;", preview);
            Assert.Contains("EditRequested?.Invoke", preview);

            var poster = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionPoster.xaml.cs");
            Assert.Contains("private readonly PosterHoverDwell _previewDwell = new();", poster);
            Assert.Contains("AnotherPopupOpen()", poster);
            Assert.Contains("_previewHost = PreviewPopup.Create(XamlRoot, _preview, () => ClosePreview(immediately: true))", poster);
            Assert.Contains("PreviewRequested?.Invoke", poster);
            Assert.Contains("DetailsRequested?.Invoke", poster);
            Assert.Contains("_preview.EditRequested += (_, _) =>", poster);
            Assert.Contains("EditRequested?.Invoke", poster);
            Assert.Contains("PreviewScrollWatch", poster);
            Assert.Contains("new PreviewCloseDelay(() => ClosePreview(), () => _hovered || _previewHovered)", poster);
            var shared = Read("src/Momoka.Shell/Views/PreviewPopupSupport.cs");
            Assert.Contains("new Popup", shared);
            Assert.Contains("IsLightDismissEnabled = true,", shared);
            Assert.Contains("ShouldConstrainToRootBounds = true,", shared);
            Assert.Contains("Child = preview,", shared);
            Assert.Contains("XamlRoot = root,", shared);
            Assert.Contains("if (keep()) return;", shared);
            Assert.Contains("GraceMilliseconds = 180", shared);
            Assert.Contains("internal static bool AnotherOpen(XamlRoot? root, Popup? own)", shared);
            var scrollWatch = Read("src/Momoka.Shell/Views/PreviewScrollWatch.cs");
            Assert.Contains("case ScrollViewer viewer:", scrollWatch);
            Assert.Contains("viewer.ViewChanged += OnViewerScrolled;", scrollWatch);
            Assert.Contains("case ScrollView view:", scrollWatch);
            Assert.Contains("view.ViewChanged += OnViewScrolled;", scrollWatch);

            var view = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionsView.xaml");
            Assert.Contains("PreviewRequested=\"OnPosterPreviewRequested\"", view);
            Assert.Contains("DetailsRequested=\"OnPosterDetailsRequested\"", view);
            Assert.Contains("EditRequested=\"OnPosterEditRequested\"", view);
            Assert.Contains("private void OnPosterEditRequested(", Read("src/Momoka.Shell/Views/MoviePilotSubscriptionsView.xaml.cs"));
            var page = Read("src/Momoka.Shell/Views/LibraryPage.xaml.cs");
            Assert.Contains("OnSubscriptionMatchPreviewRequested", page);
            Assert.Contains("ViewModel.OpenMatchingSubscription(card);", page[page.IndexOf("OnSubscriptionMatchPreviewDetails", StringComparison.Ordinal)..]);
            Assert.Contains("OnSubscriptionMatchPreviewEdit", page);
            Assert.Contains("EditRequested=\"OnSubscriptionMatchPreviewEdit\"", Read("src/Momoka.Shell/Views/LibraryPage.xaml"));
            var model = Read("src/Momoka.Shell/ViewModels/MoviePilotSubscriptionsViewModel.cs");
            Assert.Contains("public Task LoadPreviewBackdropAsync(MoviePilotSubscriptionCard card)", model);
        });
        Test("订阅封面悬停：只保留暗罩、管理按钮与按下反馈，封面图片不再放大", () =>
        {
            // 2026-12-18 用户令「去掉订阅列表 鼠标移到封面上时封面会稍微放大的动画」。
            // 主页两排、订阅列表页与订阅海报墙共用这一张封面，图片缩放的变换与动画分支全部移除；
            // 暗罩、更多按钮、按下回弹和悬停预览照旧。
            var xaml = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionPoster.xaml");
            Assert.DoesNotContain("PosterMotion", xaml);
            Assert.DoesNotContain("ScaleTransform", xaml);
            var pictureStart = xaml.IndexOf("x:Name=\"Picture\"", StringComparison.Ordinal);
            Assert.True(pictureStart >= 0, "找不到订阅封面图片容器");
            var pictureTag = xaml[pictureStart..xaml.IndexOf('>', pictureStart)];
            Assert.DoesNotContain("RenderTransform", pictureTag);
            Assert.Contains("HoverShade", xaml);

            var source = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionPoster.xaml.cs");
            Assert.DoesNotContain("PosterMotion", source);
            Assert.DoesNotContain("1.045", source);
            Assert.Contains("internal double Zoom => (Picture.RenderTransform as ScaleTransform)?.ScaleX ?? 1;", source);
            var animate = Block(source, "private void Animate(bool snapOverlay = false)");
            Assert.Contains("if (snapOverlay) { Settle(); return; }", animate);
            Assert.Contains("board.AddDouble(PressMotion, \"ScaleX\"", animate);
            Assert.Contains("board.AddDouble(HoverShade, \"Opacity\"", animate);
            Assert.DoesNotContain("AddDouble(Picture", animate);
            Assert.DoesNotContain("Zoom", animate);
            var reset = Block(source, "private void ResetMotion()");
            Assert.Contains("PressMotion.ScaleX = PressMotion.ScaleY = 1;", reset);
            Assert.DoesNotContain("PosterMotion", reset);

            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.Subscriptions.cs");
            Assert.Contains("Require(Math.Abs(poster.Zoom - 1) < 0.001, \"悬停仍放大了订阅封面\");", probe);
            Assert.Contains("悬停改变了订阅封面画面尺寸或位置", probe);
            Assert.DoesNotContain("poster.Zoom > 1", probe);
        });
        Test("悬停放大：预览面板用弹簧驱动 Progress，不再用关键帧", () =>
        {
            var source = Read("src/Momoka.Shell/Views/CardPreview.xaml.cs");
            Assert.Contains("CreateSpringScalarAnimation()", source);
            Assert.Contains("spring.Target = \"Progress\";", source);
            Assert.Contains("spring.DampingRatio", source);
            Assert.Contains("spring.Period", source);
            Assert.Contains("6de91fe", source);
            Assert.DoesNotContain("CreateScalarKeyFrameAnimation", source);
        });
        Test("悬停预览：媒体库补齐资料并在面板内静音循环播放预告", () =>
        {
            var poster = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            Assert.Contains("OpenPreviewAfterDetailsAsync", poster);
            Assert.Contains("EnsurePreviewDetailsAsync(card, CancellationToken.None)", poster);
            Assert.Contains("client.GetItemAsync(card.Item.Id, token, EmbyFields.Preview)", poster);
            Assert.Contains("card.ApplyPreviewDetails(detail);", poster);
            Assert.Contains("StoreTrailerPreview.CreateAsync(subject, cts.Token)", poster);
            Assert.Contains("preview.PlayTrailer(trailer);", poster);

            Assert.Contains("if (!ShellPrefs.Trailers.HoverAutoplay) return;", poster);
            var preview = Read("src/Momoka.Shell/Views/CardPreview.xaml.cs");
            Assert.Contains("internal void PlayTrailer(StoreTrailerPreview preview)", preview);
            Assert.Contains("IsMuted = preferences.HoverMuted,", preview);
            Assert.Contains("IsLoopingEnabled = preferences.HoverLoop,", preview);
            Assert.Contains("AutoPlay = true", preview);
            Assert.Contains("AreTransportControlsEnabled = false", preview);
            Assert.Contains("internal void StopTrailer()", preview);
            Assert.Contains("StopTrailer();", preview[preview.IndexOf("internal void Reset(", StringComparison.Ordinal)..]);

            var fields = Read("src/Momoka.Core/Emby/ItemQuery.cs");
            var start = fields.IndexOf("public const string Preview", StringComparison.Ordinal);
            var end = fields.IndexOf(';', start);
            var previewFields = fields[start..end];
            foreach (var name in new[] { "Overview", "Genres", "CommunityRating", "ProductionYear", "PremiereDate" })
                Assert.Contains(name, previewFields);
        });
        Test("悬停预告：设置页「界面 → 预告片」四项与当场生效的接线", () =>
        {
            var settings = Read("src/Momoka.Shell/ViewModels/SettingsViewModel.cs");
            var interfaceEntry = settings.IndexOf("(\"界面\", static vm =>", StringComparison.Ordinal);
            Assert.True(interfaceEntry >= 0, "找不到界面分类建卡入口");
            var interfaceEnd = settings.IndexOf("}),", interfaceEntry, StringComparison.Ordinal);
            Assert.True(interfaceEnd > interfaceEntry, "找不到界面分类建卡入口的结尾");
            Assert.Contains("Sections.Add(vm.TrailerCard());", settings[interfaceEntry..interfaceEnd]);
            Assert.Contains("private SettingSection TrailerCard()", settings);
            Assert.Contains("new SettingSection(\"界面\", \"预告片\"", settings);
            foreach (var label in new[] { "封面悬停自动播放", "悬停预告片静音", "悬停预告片循环", "详情页自动播放" })
                Assert.Contains($"Toggle(\"{label}\"", settings);
            Assert.Contains("ShellPrefs.ApplyTrailers(Settings.Trailer);", settings);
            Assert.Contains("rows.RemoveAll(row => row.Label is \"悬停预告片静音\" or \"悬停预告片循环\");", settings);

            var prefs = Read("src/Momoka.Shell/ShellPrefs.cs");
            Assert.Contains("public static TrailerSettings Trailers { get; private set; } = new();", prefs);
            Assert.Contains("public static void ApplyTrailers(TrailerSettings trailer)", prefs);
            Assert.Contains("TrailerChanged?.Invoke(Trailers);", prefs);

            var app = Read("src/Momoka.Shell/App.xaml.cs");
            Assert.Contains("ShellPrefs.ApplyTrailers(settings.Settings.Trailer);", app);

            var preview = Read("src/Momoka.Shell/Views/CardPreview.xaml.cs");
            Assert.Contains("ShellPrefs.TrailerChanged += OnTrailerPreferenceChanged;", preview);
            Assert.Contains("if (!preferences.HoverAutoplay)", preview);
            Assert.Contains("player.IsMuted = preferences.HoverMuted;", preview);
            Assert.Contains("player.IsLoopingEnabled = preferences.HoverLoop;", preview);

            var detail = Read("src/Momoka.Shell/Views/DetailPage.StoreTrailer.cs");
            Assert.Contains("!ShellPrefs.Trailers.DetailAutoplay", detail);
            Assert.Contains("ShellPrefs.TrailerChanged += OnTrailerPreferencesChanged;", detail);
            var subscription = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionPage.Trailer.cs");
            Assert.Contains("!ShellPrefs.Trailers.DetailAutoplay", subscription);
            Assert.Contains("ShellPrefs.TrailerChanged += OnTrailerPreferencesChanged;", subscription);
        });
        Test("悬停详情：徽标与片名带着面板里的最后位置飞进详情页", () =>
        {
            var preview = Read("src/Momoka.Shell/Views/CardPreview.xaml.cs");
            Assert.Contains("internal PreviewHeadingCapture? CaptureHeading(double offsetX, double offsetY, EmbyItem item)", preview);
            Assert.Contains("element.TransformToVisual(Panel)", preview);
            Assert.Contains("TitleText.FontSize", preview);
            Assert.Contains("ItemArtwork.Plate(item)", preview);

            var poster = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            var raise = poster[poster.IndexOf("private void Raise(", StringComparison.Ordinal)..];
            var capture = raise.IndexOf("CaptureHeading(", StringComparison.Ordinal);
            Assert.True(capture >= 0 && capture < raise.IndexOf("SuppressHoverDwell();", StringComparison.Ordinal),
                "位置只能在面板收起之前量");
            Assert.Contains("internal PreviewHeadingCapture? TakePreviewHeading()", poster);

            Assert.Contains("PreviewHeadingTransition.Prepare(Frame, poster);", Read("src/Momoka.Shell/Views/HomePage.xaml.cs"));
            Assert.Contains("PreviewHeadingTransition.Prepare(Frame, poster);", Read("src/Momoka.Shell/Views/LibraryPage.xaml.cs"));
            var detail = Read("src/Momoka.Shell/Views/DetailPage.xaml.cs");
            Assert.Contains("PreviewHeadingTransition.Attach(this, request.Item);", detail);
            Assert.Contains("StopPreviewHeadingMotion();", detail);

            var flight = Read("src/Momoka.Shell/Views/DetailPage.PreviewHeading.cs");
            Assert.Contains("PreviewHeadingPlacement.Scale(capture.TitleFontSize, TitleText.FontSize)", flight);
            Assert.Contains("SeedConnectedLayoutWidth();", flight);
            Assert.Contains("ForceConnectedLayout();", flight);
            Assert.Contains("HomeMotion.AnimationsEnabled", flight);
            Assert.Contains("StopConnectedPlateArrival();", flight);

            var transition = Read("src/Momoka.Shell/Views/PreviewHeadingTransition.cs");
            Assert.Contains("ReferenceEquals(Item.Source?.UserStateOwner, other.Source?.UserStateOwner)", transition);
            Assert.Contains("Capture.Matches(request.Item)", transition);
        });
        Test("悬浮预览：右上角操作键共用主题色样式，侧栏预览的「查看更多」在标题行右端", () =>
        {
            // 2026-11-27 用户令「查看更多移到右上角、按钮用主题色、圆角与封面悬浮一致」与「封面悬浮右上角的按钮用主题色」。
            // 两块浮层的同一颗键因此共用一份几何；底色交给强调键模板，标记里不另写颜色 —— 换主题时跟着 ThemeHost 走。
            var styles = Read("src/Momoka.Shell/Theme/Styles.xaml");
            var shared = styles[styles.IndexOf("x:Key=\"EgPreviewActionButtonStyle\"", StringComparison.Ordinal)..];
            shared = shared[..shared.IndexOf("</Style>", StringComparison.Ordinal)];
            Assert.Contains("BasedOn=\"{StaticResource EgPrimaryButtonStyle}\"", shared);
            Assert.Contains("<Setter Property=\"CornerRadius\" Value=\"{StaticResource EgMediaActionCornerRadius}\" />", shared);
            // 2026-11-28 用户报「按钮边缘感觉有锯齿」：底色和 1 DIP 边线交给同一颗圆角 Rectangle 画，
            // 不再让 ContentPresenter 的圆角蒙版把两层分别裁剪；三态仍换强调键资源，半径跟按钮的 CornerRadius 走。
            Assert.Contains("<ControlTemplate TargetType=\"Button\">", shared);
            Assert.Contains("<Rectangle x:Name=\"Surface\"", shared);
            Assert.Contains("StrokeThickness=\"1\"", shared);
            Assert.Contains("Converter={StaticResource TopLeftCornerRadiusDoubleValueConverter}", shared);
            Assert.Contains("<Setter Target=\"Surface.Fill\" Value=\"{ThemeResource AccentButtonBackgroundPointerOver}\" />", shared);
            Assert.Contains("<Setter Target=\"Surface.Fill\" Value=\"{ThemeResource AccentButtonBackgroundDisabled}\" />", shared);

            var card = Read("src/Momoka.Shell/Views/CardPreview.xaml");
            Assert.DoesNotContain("EgSecondaryButtonStyle", card);
            const string action = "Style=\"{StaticResource EgPreviewActionButtonStyle}\"";
            var first = card.IndexOf(action, StringComparison.Ordinal);
            Assert.True(first >= 0 && card.IndexOf(action, first + 1, StringComparison.Ordinal) > first,
                "封面悬浮的播放键与编辑订阅键没有共用主题色样式");

            // 「查看更多」在库名那一行的最后一列，不再占封面下面整行；聚合模式关掉时整颗收起。
            var shell = Read("src/Momoka.Shell/Views/ShellPage.xaml");
            var more = shell[shell.IndexOf("x:Name=\"LibraryPreviewMore\"", StringComparison.Ordinal)..];
            more = more[..more.IndexOf("/>", StringComparison.Ordinal)];
            Assert.Contains("Grid.Column=\"1\"", more);
            Assert.Contains(action, more);
            Assert.DoesNotContain("Grid.Row=\"2\"", more);
            Assert.DoesNotContain("HorizontalAlignment=\"Stretch\"", more);
        });
    }

    private static string Block(string source, string marker, int start = 0)
    {
        var at = source.IndexOf(marker, start, StringComparison.Ordinal);
        Assert.True(at >= 0, "找不到方法：" + marker);
        var open = source.IndexOf('{', at);
        Assert.True(open > at, "方法缺少方法体：" + marker);
        var depth = 0;
        for (var index = open; index < source.Length; index++)
        {
            if (source[index] == '{') depth++;
            if (source[index] == '}' && --depth == 0) return source[open..(index + 1)];
        }
        Assert.True(false, "方法体未闭合：" + marker);
        return "";
    }

    private static string Read(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory, "找不到方案根目录");
        if (relativePath.StartsWith("src/Momoka.Shell/ViewModels/", StringComparison.Ordinal)
            && relativePath.EndsWith("ViewModel.cs", StringComparison.Ordinal))
            return TestHarness.ViewModelSource(directory!.FullName, Path.GetFileName(relativePath));
        return File.ReadAllText(Path.Combine(directory!.FullName, relativePath));
    }
}
