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
        Test("预览分区同时检查面板和动态浏览控件，两个入口检查双语并恢复语言", () =>
        {
            var entry = Read("src/Momoka.Shell/ShellNavigationProbe.cs");
            var selected = Block(entry, "if (selected.Contains(ShellProbeSections.PreviewLayout))");
            foreach (var name in new[] { "PreviewAccessibility", "BrowseAccessibility" })
            {
                Assert.Contains(name + "Async, 180, ShellProbeSections.PreviewLayout)", selected);
                var probe = Read($"src/Momoka.Shell/ShellNavigationProbe.{name}.cs");
                Assert.Contains("UiLanguages.English", probe);
                Assert.Contains("UiLanguages.Chinese", probe);
                Assert.Contains(name == "PreviewAccessibility" ? "UiLanguage.Initialize(language);" : "UiLanguage.Initialize(savedLanguage);", probe);
                Assert.Contains("ShellNavigationProbe." + name + ".cs", Read("src/Momoka.Shell/Probes.Exclude.props"));
            }
        });
        Test("预览按钮停留与长按检查在设置复位后还须单独记录并核实指针归还", () =>
        {
            var dwell = Block(Read("src/Momoka.Shell/ShellNavigationProbe.PreviewAccessibility.cs"), "Task PreviewButtonDwellAsync(");
            RequireOrder(dwell, "holdComplete=true", "restored={saved}/{gpu}", "finally", "pointer.Dispose();", "finally",
                "pointerRestored={pointer.Restored}", "pointer.Interruption", "preview-button-dwell.txt", "Require(pointer.Restored,");
        });
        Test("预览焦点从真实宿主走窗口 Tab 顺序，区分直接聚焦，退出后禁止手动回填", () =>
        {
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.PreviewAccessibility.cs");
            RequireOrder(Block(probe, "Task PreviewAccessibilityAsync("), "if (DualScreenProbe.IsSecondary) readings.Add(",
                "else await CheckPreviewFocusAsync(fixture, readings, failures);", "Require(failures.Count == 0");
            var check = Block(probe, "Task CheckPreviewFocusAsync(");
            RequireOrder(check, "Content = poster", "Get<FocusWatch>(poster, \"_focus\").HostControl", "SearchRoot = root.Content",
                "FocusManager.GetFocusedElement(root)", "FocusNavigationDirection.Next", "FocusNavigationDirection.Previous",
                "host.Focus(FocusState.Keyboard)", "await DrainAsync()", "preopen=", "Require(ReferenceEquals(Focused(), host)",
                "poster.ShowPreviewForShot()", "immediate=", "await LayoutAsync(preview)", "Descendants(preview).ToHashSet()",
                "var start = Focused();", "var fromHost = ReferenceEquals(start, host) && host.FocusState == FocusState.Keyboard",
                "while (!Inside() && popup.IsOpen && visited.Add(Focused()))", "FocusManager.TryMoveFocus(direction, navigation)",
                "await WaitForDiagnosticsFrameAsync()", "if (Inside()) route = !moved ? \"automatic\" : fromHost ? \"tab\" : origin;",
                "if (!moved || Focused() is null) break;",
                "direct-keyboard", "open.Focus(FocusState.Keyboard)", "Require(Inside()", "Call(poster, \"ClosePreview\", false)",
                "ReferenceEquals(Focused(), host)", "host.FocusState == FocusState.Keyboard", "!popup.IsOpen");
            foreach (var forbidden in new[] { "SearchRoot = preview", "IsTabStop =", "TabIndex =", "popup.IsOpen =",
                "preview.Reset()", "ShellProbePointer", "SendInput", "Get<Button>(preview, \"PlayButton\")" })
                Assert.DoesNotContain(forbidden, check);
            RequireOrder(check, "host.LosingFocus += Losing;", "object? Focused() => FocusManager.GetFocusedElement(root);",
                "start is null ? \"root-empty\" : \"root-other\"", "new HashSet<object?>", "host.LosingFocus -= Losing;");
            Assert.DoesNotContain("FocusManager.GetFocusedElement(root) as Control", check);
            Assert.Equal(1, check.Split("host.Focus(", StringSplitOptions.None).Length - 1);
        });
        Test("预览真实 Tab 和 Shift+Tab 只由独立检查台观察，拒绝程序导航、重复键和错目标", () =>
        {
            var inspect = Read("src/Momoka.Shell/ShellNavigationProbe.Inspect.cs");
            RequireOrder(inspect, "AddCheck(\"InspectPreviewKeyboard\"", "PreviewKeyboardAsync, ShellProbeSections.PreviewLayout");
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.PreviewAccessibility.cs");
            var manual = Block(probe, "Task PreviewKeyboardAsync(");
            RequireOrder(manual, "_options.InspectShell && !DualScreenProbe.IsPaired", "CheckPreviewFocusAsync(", "prompt", "finally", "File.WriteAllLines");
            var check = Block(probe, "Task CheckPreviewFocusAsync(");
            RequireOrder(check, "host.Focus(FocusState.Keyboard)", "poster.ShowPreviewForShot()", "if (prompt is not null)",
                "await ObservePreviewTabAsync(", "actions.Count == 0 && hostClicks == 0 && fixture.Actions.Plays == 0", "continue;",
                "FocusManager.TryMoveFocus(", "if (prompt is not null) return;", "await CheckOldInvokeAsync(");
            var keys = Block(probe, "Task ObservePreviewTabAsync(");
            RequireOrder(check, "await ObservePreviewTabAsync(", "await DrainAsync()", "var returned = ReferenceEquals(Focused(), host)",
                "host.FocusState == FocusState.Keyboard", "!popup.IsOpen && returned", "continue;");
            RequireOrder(keys, "var current = true;", "current &= active;", "current = current && Front() && popup.IsOpen",
                "ReferenceEquals(popup.Child, preview)", "ReferenceEquals(popup.XamlRoot, root)", "ReferenceEquals(preview.XamlRoot, root)",
                "!repeat && CheckSession()", "validMove = keys == 1 && CheckSession()", "Popup.IsOpenProperty, (_, _) => current = false",
                "window.FocusChanged += Activated;", "-start-screen.png", "Require(CheckSession() && keys == 0 && moves == 0",
                "await UntilAsync(() => !CheckSession()", "Require(CheckSession()", "await WaitForDiagnosticsFrameAsync()",
                "moves == 1 && validMove && CheckSession()", "expected.TransformToVisual(preview)", "-focus-screen.png",
                "Require(CheckSession() && keys == 1 && moves == 1", "ReferenceEquals(FocusManager.GetFocusedElement(root), expected)",
                "finally", "window.FocusChanged -= Activated;", "popup.UnregisterPropertyChangedCallback(Popup.IsOpenProperty, openToken)");
            RequireOrder(keys, "FocusNavigationDirection.Previous", "reverse ? \"PlayButton\" : \"DetailsButton\"", "ReferenceEquals(start, popup)",
                "Windows.System.VirtualKey.Tab", "Native.ShiftHeld", "Native.CtrlHeld", "Native.AltHeld", "args.KeyStatus.WasKeyDown",
                "shift == reverse", "!control && !alt && !repeat", "args.InputDevice == FocusInputDeviceKind.Keyboard",
                "ReferenceEquals(args.NewFocusedElement, expected)", "popup.AddHandler(UIElement.PreviewKeyDownEvent",
                "preview.GettingFocus += Getting;", "await UntilAsync(", "await WaitForDiagnosticsFrameAsync()", "FocusManager.GetFocusedElement(root)",
                "keys == 1 && validKey", "moves == 1 && validMove", "ReferenceEquals(actual, expected)", "expected.FocusState == FocusState.Keyboard",
                "finally", "preview.GettingFocus -= Getting;", "popup.RemoveHandler(UIElement.PreviewKeyDownEvent");
            foreach (var forbidden in new[] { ".Focus(", "TryMoveFocus(", "Invoke(", "args.Handled =", "SendInput", "SetFocus(", "IsTabStop =" })
                Assert.DoesNotContain(forbidden, keys);
        });
        Test("预览同一容器换卡后再释放匿名旧图片，确认旧图实际完成且新图和焦点从未被覆盖", () =>
        {
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.PreviewAccessibility.cs");
            Assert.Contains("if (!DualScreenProbe.IsSecondary) await CheckLatePreviewArtworkAsync(fixture, readings);",
                Block(probe, "Task PreviewAccessibilityAsync("));
            var late = Block(probe, "Task CheckLatePreviewArtworkAsync(");
            RequireOrder(late, "fixture.Transport.Reply = async", "held.TrySetResult(true)", "await release.Task.WaitAsync(token)",
                "poster.ShowPreviewForShot() == first.Title", "await held.Task.WaitAsync", "first.LoadPreviewArtworkAsync(width, CancellationToken.None)",
                "downloads.Demands == 2", "!shared.IsCompleted", "preview-late-a-held-screen.png", "poster.Card = second;",
                "oldToken.IsCancellationRequested && poster.ShowPreviewForShot() == second.Title", "PosterCache.TryGet(key, out var wide)",
                "ReferenceEquals(wide, picture.Source)", "details.Focus(FocusState.Keyboard)", "picture.RegisterPropertyChangedCallback",
                "transition.RegisterPropertyChangedCallback", "preview-late-b-ready-screen.png", "!shared.IsCompleted && downloads.Demands == 1 && Current()",
                "release.TrySetResult(true)", "await shared.WaitAsync", "old.PixelHeight > old.PixelWidth", "preview-late-b-after-screen.png",
                "oldRequests == 1 && newRequests == 1 && mutations == 0 && downloads.Demands == 0 && Current()",
                "picture.UnregisterPropertyChangedCallback", "transition.UnregisterPropertyChangedCallback", "ReferenceEquals(popup.Child, preview)",
                "ReferenceEquals(picture.Source, wide)", "ReferenceEquals(FocusManager.GetFocusedElement(preview.XamlRoot), details)",
                "actions == 0 && fixture.Actions.Plays == 0", "finally", "release.TrySetResult(true)", "fixture.Transport.Reply = original");
            foreach (var forbidden in new[] { "preview.SetArtwork(", "picture.Source =", "preview.Reset(", "PosterCache.Remember(" })
                Assert.DoesNotContain(forbidden, late);
        });
        Test("预览退出后先发旧 UIA 请求再换卡，核对实际 Click 与新卡单次详情", () =>
        {
            var check = Block(Read("src/Momoka.Shell/ShellNavigationProbe.PreviewAccessibility.cs"), "Task CheckPreviewFocusAsync(");
            RequireOrder(check, "poster.ActionRequested +=", "open.Click +=", "Call(poster, \"ClosePreview\", false)",
                "!Get<bool>(preview, \"_shown\")", "stale.Invoke();", "var synchronous = clicks;", "poster.Card = second;",
                "poster.ShowPreviewForShot()", "await DrainAsync()", "clicks == 1", "actions.Count == 0", "hostClicks == 0",
                "ReferenceEquals(Get<CardItem>(preview, \"_card\"), second)", "InvokeSubscriptionButton(open)", "await DrainAsync()",
                "clicks == 2", "actions.Count == 1", "CardAction.Details", "ReferenceEquals(actions[0].Card, second)",
                "fixture.Actions.Plays == 0", "open.Click -=");
            RequireOrder(check, "if (clicks == 1) crossed = reopened && ReferenceEquals(poster.Card, second);", "crossRound=");
            var interval = check[check.IndexOf("stale.Invoke();", StringComparison.Ordinal)..check.IndexOf("reopened = poster.ShowPreviewForShot()", StringComparison.Ordinal)];
            Assert.DoesNotContain("await ", interval);
            Assert.Contains("DispatcherQueuePriority.Low", check);
        });
        Test("预览分区独立覆盖真实弹窗反向、短淡变与切档，组合请求由媒体库只执行一次", () =>
        {
            var entry = Block(Read("src/Momoka.Shell/ShellNavigationProbe.cs"), "if (selected.Contains(ShellProbeSections.PreviewLayout))");
            RequireOrder(entry, "!selected.Contains(ShellProbeSections.Library)", "HoverPreviewAsync, 180, ShellProbeSections.PreviewLayout");
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.HoverPreview.cs");
            var check = Block(probe, "Task HoverReducedFramesAsync(");
            RequireOrder(check, "UiAnimationLevel.Reduced", "preview.PlayEnter()", "Get<Storyboard>(preview, \"_panelFade\")",
                "SeekAlignedToLastTick", "SaveProbeScreenAsync", "preview.PlayExit(", "preview.PlayEnter()", "UiAnimationLevel.Full");
            Assert.Contains("await HoverReducedFramesAsync(preview, readings)", Block(probe, "Task HoverPreviewAsync("));
            Assert.Contains("fixture.Actions.Plays == 0", probe);
        });
        Test("悬停探针的影视、专辑与最终清理均恢复原动效档位和 GPU 开关", () =>
        {
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.HoverPreview.cs");
            Assert.Contains("var originalMotion = HomeMotion.PreferenceLevel;", probe);
            Assert.Contains("var originalGpu = HomeMotion.GpuPreferenceEnabled;", probe);
            Assert.Equal(3, probe.Split("HomeMotion.ApplyPreference(originalMotion, originalGpu);", StringSplitOptions.None).Length - 1);
            Assert.DoesNotContain("HomeMotion.PreferenceEnabled", probe);
        });
        Test("叠轮播封面在真实换主后核对旧池释放前后的持有者", () =>
        {
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.HomeLibraryReturn.cs");
            var handoff = Block(probe, "foreach (var poster in OverlayPosters(home))");
            var attach = handoff.IndexOf("_root.Children.Add(stale);", StringComparison.Ordinal);
            var load = handoff.IndexOf("await LayoutAsync(stale);", StringComparison.Ordinal);
            var first = handoff.IndexOf("Owns(card, stale)", StringComparison.Ordinal);
            var resume = handoff.IndexOf("poster.ResumePoster();", StringComparison.Ordinal);
            var next = handoff.IndexOf("Owns(card, poster)", StringComparison.Ordinal);
            var release = handoff.IndexOf("stale.Card = null;", StringComparison.Ordinal);
            var final = handoff.LastIndexOf("Owns(card, poster)", StringComparison.Ordinal);
            Assert.True(attach >= 0 && load > attach && first > load && resume > first
                && next > resume && release > next && final > release);
            Assert.Contains("_root.Children.Remove(stale);", handoff);
            Assert.Contains("CoverReady(poster, covered)", handoff);
            Assert.Contains("ImageGets() == beforeHandoff", probe);
        });

        Test("预览关开在同一滚动观察器上核对挂接、解绑和恢复，字段与两类滚动面一致", () =>
        {
            var watch = Read("src/Momoka.Shell/Views/PreviewScrollWatch.cs");
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.HoverPreview.cs");
            Assert.Contains("List<FrameworkElement> _sources", watch);
            Assert.Contains("Get<List<FrameworkElement>>(scrollWatch, \"_sources\")", probe);
            Assert.DoesNotContain("\"_viewers\"", probe);
            var subscribed = probe.IndexOf("Require(sources.Contains(scroll)", StringComparison.Ordinal);
            var closed = probe.IndexOf("Require(sources.Count == 0", StringComparison.Ordinal);
            var reopened = probe.LastIndexOf("Require(sources.Contains(scroll)", StringComparison.Ordinal);
            Assert.True(subscribed >= 0 && closed > subscribed && reopened > closed);
        });
        Test("详情提示必须命中实际控件，等待岛内指针事件，主窗采样附客户区与主屏信息", () =>
        {
            var check = Block(Read("src/Momoka.Shell/ShellNavigationProbe.DetailCards.cs"), "Task CheckTitleTipAsync(");
            Assert.DoesNotContain("point.Y - 240", check);
            foreach (var contract in new[] { "TitleTipHost", "PointerMovedEvent", "FindElementsInHostCoordinates",
                "TitleText", "ShellProbePointer", "store-title-tip-screen.png", "page.ViewModel.Title" })
                Assert.Contains(contract, check);
            var capture = Block(Read("src/Momoka.Shell/ShellNavigationProbe.StoreDetailBackdrop.cs"), "Task<CompositionPlaybackProbe.ResizeScreenFrame> CaptureStoreDetailFrameAsync(");
            foreach (var contract in new[] { "ClientToScreen", "DisplayArea", "IsPrimary", "store-detail-screen.txt", "screen.Stable" })
                Assert.Contains(contract, capture);
        });
        Test("截图停放与归还仅限本窗仍有控制权，异常退出也要释放", () =>
        {
            var entry = Read("src/Momoka.Shell/ShellNavigationProbe.cs");
            var capture = Block(entry, "Task SaveProbeScreenAsync(");
            Assert.True(capture.IndexOf("try", StringComparison.Ordinal) < capture.IndexOf("await SettleUnexpectedPopupsAsync", StringComparison.Ordinal));
            Assert.Contains("RestoreParkedPointer();", capture);
            Assert.DoesNotContain("Native.SetCursorPos", entry);
            Assert.Contains("ShellProbeSections.AllowsPointer", entry);
            Assert.Contains("ShellProbePointer", entry);
        });
        Test("双屏截图只让主屏正常激活或停放指针，副屏渲染后立即返回", () =>
        {
            var entry = Read("src/Momoka.Shell/ShellNavigationProbe.cs");
            var capture = Block(entry, "Task SaveProbeScreenAsync(");
            var secondary = Block(capture, "if (DualScreenProbe.IsSecondary)");
            Assert.Contains("SaveSettledFrameAsync", secondary);
            Assert.Contains("RequirePairedWindow();", secondary);
            Assert.Contains("return;", secondary);
            Assert.DoesNotContain("TopMost", secondary);
            Assert.True(capture.IndexOf("if (DualScreenProbe.IsSecondary)", StringComparison.Ordinal)
                < capture.IndexOf("_window.Activate();", StringComparison.Ordinal));
            Assert.DoesNotContain("TopMost", capture);
            Assert.Contains("await UntilAsync(HasForeground", capture);
            Assert.Contains("_window.FocusChanged -= WatchForeground;", capture);
            Assert.Contains("DualScreenProbe.IsSecondary || !ShellProbeSections.AllowsPointer",
                Block(entry, "void CloseToolTipsAndParkPointer("));
        });
        Test("底栏、全页音量与海报墙在截图、菜单或用户接管后不再无条件点击和回位", () =>
        {
            var source = Read("src/Momoka.Shell/ShellNavigationProbe.MusicVolume.cs");
            var click = Block(source, "public static bool Click()");
            RequireOrder(click, "Flags = 0x0002", "Flags = 0x0004", "var accepted = SendInput(2, [down, up]",
                "return ShellProbePointer.CompleteClick(accepted, () => LeftButton(false));");
            Assert.Equal(2, click.Split("SendInput(", StringSplitOptions.None).Length);
            Assert.DoesNotContain("LeftButton(true)", click);
            Assert.Contains("ShellProbePointer", source);
            Assert.Contains("Require(PointerAt(element, point)", source);
            Assert.Contains("slider.AddHandler(UIElement.PointerWheelChangedEvent", source);
            Assert.Contains("panel.RemoveHandler(UIElement.PointerWheelChangedEvent", source);
            Assert.Contains("handle.VolumeCommandCount == commandCount + 1", source);
            Assert.Contains("backend.Handle?.Commands.ToArray()", source);
            Assert.DoesNotContain("Native.SetCursorPos", source);
            Assert.DoesNotContain("Native.MovePointerTo", source);
            Assert.Contains("ShellProbePointer", Read("src/Momoka.Shell/ShellNavigationProbe.MotionBrowse.cs"));
        });
        Test("图标栏和海报墙专用行程只在匿名主屏进行，拒绝聚焦点击、预告和播放", () =>
        {
            var common = Read("src/Momoka.Shell/ShellNavigationProbe.Pointer.cs");
            var host = Block(common, "bool IsBrowsePointerHost(");
            foreach (var required in new[] { "_options.ProbeShell", "_options.InspectShell", "ShellProbeSections.AllowsPointer",
                "ShellProbeSections.SidebarPointer", "ShellProbeSections.WallPointer", "DualScreenProbe.IsSecondary",
                "DualScreenProbe.IsPaired", "ScreenPlacement.Primary", "display.IsPrimary", "Native.GetWindowRect" })
                Assert.Contains(required, host);
            var focus = Block(common, "Task ActivateBrowsePointerAsync(");
            Assert.Contains("Native.GetForegroundWindow() == window.Handle", focus);
            Assert.Contains("pointer.PinAfterFocus()", focus);
            var sidebar = Read("src/Momoka.Shell/ShellNavigationProbe.Sidebar.cs");
            var browse = Read("src/Momoka.Shell/ShellNavigationProbe.MotionBrowse.cs");
            var rail = Block(sidebar, "Task CheckSidebarPreviewPointerAsync(");
            var wall = Block(browse, "Task CheckWallPointerAsync(");
            foreach (var check in new[] { rail, wall })
            {
                foreach (var required in new[] { "new ShellProbePointer(window.Handle, IsBrowsePointerHost)",
                    "await ActivateBrowsePointerAsync(pointer)", "pointer.TryMove(target)", "pointer.Pin(target, out actual,",
                    "BrowsePointerPoint(actual)", "pointer.CheckPosition()", "Require(pointer.Restored", "pointer.Interruption" })
                    Assert.Contains(required, check);
                Assert.Contains("pointer.Dispose();", check[check.LastIndexOf("catch (Exception error)", StringComparison.Ordinal)..]);
            }
            var railSetup = Block(sidebar, "Task RunSidebarPreviewAsync(");
            var wallSetup = Block(browse, "Task MotionBrowseAsync(");
            foreach (var setup in new[] { railSetup, wallSetup })
            {
                Assert.Contains("CreateFixture(", setup);
                Assert.Contains("fixture.Actions.Plays == 0", setup);
                Assert.Contains("request.Method == HttpMethod.Get", setup);
            }
            foreach (var forbidden in new[] { "FocusPointerWindowAsync(", "StoreTrailerAsync(", ".Click(", ".LeftButton(",
                ".PlayAsync(", "SendInput(", "SetCursorPos(", "Native.MovePointerTo(" })
                Assert.DoesNotContain(forbidden, focus + rail + wall + railSetup + wallSetup);
            Assert.DoesNotContain("MusicVolumeInput.", rail);
            Assert.Contains("Hit(element, delivered) && Hit(element, landed)", rail);
            Assert.Contains("landed.Contains(wall) && landed.Contains(expected)", wall);
            Assert.Contains("pointer.TryWheel(point, () => MusicVolumeInput.Wheel(-120, false))", wall);
            Assert.Equal(2, wall.Split("MusicVolumeInput.", StringSplitOptions.None).Length);
        });
        Test("指针实移离开后先验旧位置、隐藏层焦点和关闭画面，再归还指针", () =>
        {
            var rail = Block(Read("src/Momoka.Shell/ShellNavigationProbe.Sidebar.cs"), "Task CheckSidebarPreviewPointerAsync(");
            var browse = Read("src/Momoka.Shell/ShellNavigationProbe.MotionBrowse.cs");
            var wall = Block(browse, "Task CheckWallPointerAsync(");
            var verify = Block(Read("src/Momoka.Shell/ShellNavigationProbe.Pointer.cs"), "void VerifyBrowseExit(");
            RequireOrder(rail, "Descendants(panel).ToHashSet()", "await MoveAsync(away, \"离开预览\")", "Require(Clear()",
                "panel.Visibility == Visibility.Collapsed", "VerifyClosed(\"closed\")", "sidebar-preview-hover-closed-screen.png",
                "VerifyClosed(\"closed-after-capture\")", "pointer.Dispose()");
            Assert.Contains("Get<TextBlock>(page, \"LibraryItemCount\")", browse);
            RequireOrder(wall, "bareLabel.FirstOrDefault() == away", "GetOpenPopupsForXamlRoot(_root.XamlRoot).Count == 0",
                "await CaptureAsync(\"preview\")", "Descendants(hover).Concat(Descendants(preview)).ToHashSet()",
                "Require(OwnedOverlay(popup, dismiss)", "dismiss?.AddHandler(UIElement.PointerMovedEvent, onOverlay, true)",
                "preview.PointerExited += LeftPreview", "await MoveAsync(point, away, popup)", "finally", "preview.PointerExited -= LeftPreview;",
                "dismiss?.RemoveHandler(UIElement.PointerMovedEvent, onOverlay)",
                "RequireStationary(point)", "!hover.IsHitTestVisible", "!preview.IsHitTestVisible", "!popup.IsOpen",
                "VerifyClosed(\"closed\")", "await CaptureAsync(\"closed\")", "VerifyClosed(\"closed-after-capture\")", "pointer.Dispose()");
            RequireOrder(Block(wall, "Task<NativePoint> MoveAsync("), "at.Y >= leaving.VerticalOffset", "leaving.IsLightDismissEnabled",
                "ReferenceEquals(leaving.Child, leavingCard)", "open.Count == 1 && ReferenceEquals(open[0], leaving)",
                "OwnedOverlay(leaving, dismiss)", "ProbeCaptureGuard.WallExitHits(bareLabel, elements, away, dismiss)",
                "leaving.IsOpen && SafeLabel(local)", "pointer.TryMove(target)", "pointer.Pin(target, out actual, at)",
                "overlayMove is { } layerPoint && Near(layerPoint)",
                "previewExit is { } departed && Near(departed)", "arrived && received", "SafeLabel(BrowsePointerPoint(actual)) && SafeLabel(delivered)");
            Assert.Contains("ReferenceEquals(args.OriginalSource, dismiss)", wall);
            Assert.Contains("ProbeCaptureGuard.OwnsWallOverlay(popup, open, layer.Parent, parent, previewParent, inPage, inPreview,", wall);
            Assert.Contains("ProbeCaptureGuard.WallExitHits(bareLabel,", Block(wall, "void VerifyClosed("));
            foreach (var check in new[] { rail, wall })
            {
                Assert.Contains("VerifyBrowseExit(pointer, away, former, hidden,", Block(check, "void VerifyClosed("));
                Assert.Contains("actionsOffMs", check);
                Assert.Contains("closedMs", check);
                foreach (var bypass in new[] { "HideLibraryPreview", "ClosePreview(", ".IsOpen = false", ".Reset()", ".Focus(" })
                    Assert.DoesNotContain(bypass, check);
            }
            RequireOrder(verify, "pointer.CheckPosition()", "FindElementsInHostCoordinates(destination, _root).Contains(away)",
                "FindElementsInHostCoordinates(former, _root)", "hits.Any(hidden.Contains)", "FocusManager.GetFocusedElement(_root.XamlRoot)",
                "hidden.Contains(focus)", "hits.Contains(poster)", "Require(landed && originalCard && !staleHit && !staleFocus && pointer.CheckPosition()");
            var simulated = Block(Read("src/Momoka.Shell/ShellNavigationProbe.HoverPreview.cs"), "Task HoverPreviewAsync(");
            Assert.Contains("popup.IsOpen = false", simulated);
            Assert.DoesNotContain("pointer.TryMove(", simulated);
        });
        Test("海报预览关闭保留即时帧，再取两次 Rendering 后和额外静止后的画面，每次核对原卡、命中和焦点", () =>
        {
            var wall = Block(Read("src/Momoka.Shell/ShellNavigationProbe.MotionBrowse.cs"), "Task CheckWallPointerAsync(");
            RequireOrder(wall, "VerifyClosed(\"closed\")", "await CaptureAsync(\"closed\")", "VerifyClosed(\"closed-after-capture\")",
                "await WaitForDiagnosticsFrameAsync()", "VerifyClosed(\"closed-two-frames\")", "await CaptureAsync(\"closed-two-frames\")",
                "await Task.Delay(200)", "VerifyClosed(\"closed-settled\")", "await CaptureAsync(\"closed-settled\")",
                "VerifyClosed(\"closed-settled-after-capture\")", "pointer.Dispose()");
            var verify = Block(wall, "void VerifyClosed(");
            RequireOrder(verify, "VerifyBrowseExit(", "Bounds(Get<FrameworkElement>(current, \"Art\"), _root)",
                "exit.Elapsed.TotalMilliseconds", "currentArt == next", "transform.ScaleX == 1 && transform.ScaleY == 1");
            Assert.Contains("ReferenceEquals(current.Card, item)", verify);
            Assert.Contains("await CompositionPlaybackProbe.SaveScreenAsync(window,", Block(wall, "Task CaptureAsync("));
        });
        Test("真实滚轮探针在目标窗口、当前海报与实际指针都吻合时才输入，失焦或用户接管后停止", () =>
        {
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.MotionBrowse.cs");
            var move = Block(probe, "async Task<NativePoint> MoveAsync(");
            var guard = Read("src/Momoka.Shell/ShellProbePointer.cs");
            Assert.Contains("foreground == window", guard);
            Assert.Contains("pid == (uint)Environment.ProcessId", guard);
            Assert.Contains("Native.GetAncestor(handle, Native.GaRoot) == window", guard);
            Assert.Contains("pointer.Owns(target)", probe);
            Assert.Contains("pointer.TryMove(target)", move);
            Assert.Contains("hits.Contains(expected)", move);
            Assert.Contains("arrived && received", move);
            Assert.Contains("RequireStationary(point);", probe);
            Assert.Contains("pointer.Dispose();", probe);
            Assert.Contains("Native.SetCursorPos(original.X, original.Y)", guard);
            Assert.Contains("wall-pointer-failure.json", probe);
            Assert.Contains("HoverScrollGate.Shared.IsBlocked", probe);
            Assert.Contains("RecordPointer(\"moved\")", probe);
            Assert.Contains("RecordPointer(\"settled-wheel\")", probe);
            Assert.Contains("changes > count && scroll.VerticalOffset > start", probe);
            Assert.Contains("!dwell.IsPending && !dwell.IsReady && HoverScrollGate.Shared.IsBlocked", probe);
            Assert.Contains("started.ElapsedMilliseconds >= PosterHoverDwell.DelayMs", probe);
            Assert.True(probe.IndexOf("await UntilAsync(() => dwell.IsReady)", StringComparison.Ordinal)
                < probe.IndexOf("started.ElapsedMilliseconds", StringComparison.Ordinal));
            var trace = string.Join(" ", move.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            Assert.Contains("screenX = target.X, screenY = target.Y, localX = local.X, localY = local.Y, scale,", trace);
            Assert.DoesNotContain("target.X, target.Y, x = local.X", probe);
            Assert.Contains("frameP95Ms = intervals.Order().ElementAt(227)", probe);
            Assert.Contains("intervals.Count == 240", probe);
            Assert.Contains("using var resources = new ScrollProbeResources();", probe);
            Assert.Contains("var counters = resources.Snapshot(requests - requestStart)", probe);
            var counters = Read("src/Momoka.Shell/ScrollProbeResources.cs");
            Assert.Contains("GC.GetAllocatedBytesForCurrentThread() - _uiAllocated", counters);
            Assert.Contains("_process.TotalProcessorTime - _startCpu", counters);
            Assert.Contains("requiresPointer: true", Read("src/Momoka.Shell/ShellNavigationProbe.cs")
                .Split("PointerMotionBrowseAsync,", StringSplitOptions.None)[1].Split('\n')[0]);
        });

        Test("音乐遮罩实屏从匿名歌曲切到专辑，实移、反向、禁用和回收均查前台、命中与终值", () =>
        {
            var entry = Read("src/Momoka.Shell/ShellNavigationProbe.cs");
            var cases = entry.Split("MusicHoverAsync,", StringSplitOptions.None);
            Assert.Equal(3, cases.Length);
            foreach (var block in cases.Skip(1)) Assert.Contains("requiresPointer: true", block.Split('\n')[0]);
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.MusicHover.cs");
            Assert.Contains("BitmapDecoder.PngDecoderId", probe);
            Assert.Contains("MusicArtworkProbeRules.HoverPoint(", probe);
            Assert.Contains("await MoveAsync(cover, hoverPoint)", probe);
            Assert.Contains("pointer.Pin(point, out", probe);
            var pin = Block(Read("src/Momoka.Shell/ShellProbePointer.cs"), "bool Pin(NativePoint target");
            Assert.Contains("!Holds(target, out actual)", pin);
            var guard = Read("src/Momoka.Shell/ShellProbePointer.cs");
            var holds = Block(guard, "bool Holds(NativePoint point, out NativePoint actual");
            RequireOrder(holds, "Owns(point, ownedPopup)", "Owns(actual, ownedPopup)", "CheckPosition(actual)");
            Assert.Contains("parked.ConfirmParking()", entry);
            var volume = Read("src/Momoka.Shell/ShellNavigationProbe.MusicVolume.cs");
            Assert.Contains("pointer.CheckFocusPosition(titleTarget, titleLanding)", volume);
            Assert.Contains("pointer.Holds(point, out var actual, ownedPopup: true)", volume);
            Assert.Contains("pointer.Holds(target, out var actual)", volume);
            Assert.Contains("pointer.Pin(away, out _)", volume);
            Assert.Contains("_pinned = actual;", pin);
            Assert.Contains("await UntilAsync(() => !HoverScrollGate.ScrollingRecently())", probe);
            Assert.Contains("bounds.Width * .35", probe);
            Assert.Contains("Contrast(Bounds(title, _root)", probe);
            Assert.Contains("MusicArtworkProbeRules.VisibleUnderShade(pattern, lettering, originalCover, originalTitle)", probe);
            foreach (var required in new[] { "FocusPointerWindowAsync(pointer,", "pointer.Owns(point)",
                "pointer.TryMove(point)", "pointer.Holds(target)", "VisualTreeHelper.FindElementsInHostCoordinates(",
                "MusicSection.Tracks", "MusicSection.Albums", "IToggleProvider", "HoverMask.TryGet(", "CompositionTarget.Rendered +=",
                "CompositionTarget.Rendered -=", "HomeMotion.ApplyPreference(false)", "music-hover.json", "fixture.Actions.Plays == 0" })
                Assert.Contains(required, probe);
            Assert.DoesNotContain("SetCursorPos(point.", probe);
            Assert.Contains("var header = tab;", probe);
            Assert.Contains("CompositionTarget.Rendered -= AtMiddle", probe);
            Assert.Contains("middle.Task.WaitAsync", probe);
            Assert.Contains("cover.PointerEntered += OnEntered", probe);
            Assert.Contains("cover.PointerEntered -= OnEntered", probe);
            Assert.Contains("running.SeekAlignedToLastTick", probe);
            Assert.Contains("await UntilAsync(() => HomeMotion.CurrentBoard(host) is null && !HoverScrollGate.ScrollingRecently())", probe);
            Assert.DoesNotContain("shade!.Opacity is <= .01 or >= .77", probe);
            Assert.Contains("pointer.Holds(current)", probe);
        });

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
            Assert.Contains("var scale = enabled && pressed ? 0.985 : 1;", source);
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
                var animate = Block(source, name == "PosterCard" ? "private void ApplyCardMotion(" : "private void Animate(");
                Assert.Contains("_motion?.Current is not null && goal == _motionGoal", animate);
                Assert.Contains(".Play(board, Settle);", animate);
                Assert.Contains("if (shadeChanges)", animate);
                Assert.Contains("if (pressChanges)", animate);
                Assert.True(animate.IndexOf("HoverShade.Opacity = shade;", StringComparison.Ordinal) is >= 0 and var target
                    && target < animate.IndexOf("void Settle()", StringComparison.Ordinal), "中断后不变的轨道没有预置终值");
                Assert.True(animate.IndexOf("if (snapOverlay)", StringComparison.Ordinal) < animate.IndexOf("new Storyboard()", StringComparison.Ordinal));
                Assert.Contains("_motion?.Stop();", Block(source, name == "PosterCard" ? "private void ClearHoverVisual(" : "private void ResetMotion("));
                Assert.DoesNotContain("board.Begin()", animate);
            }
            var card = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            Assert.Contains("if (IsRemoving) return;", Block(card, "private void ApplyCardMotion("));
            var removal = Block(card, "internal FocusWatch.RemovalHold BeginRemoval(");
            Assert.Contains("if (!hold.First) return hold;", removal);
            Assert.Contains("Play(board, hold.Land)", removal);
            Assert.Contains("Root.Opacity = 0;", removal);
            Assert.Contains("(actionsVisible, actionsVisible || _previewOpen, pressed)", card);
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
            Assert.Contains("if (hover is null && !actionsVisible && !pressed) return;", source);
            Assert.Contains("hover ??= EnsureActionLayer();", source);
            Assert.Contains("var hover = EnsureActionLayer();", source);
            Assert.Contains("board.AddDouble(hover, \"Opacity\", from.Item2, opacity, duration);", source);
        });

        // 旧检查逐段定位卡内的 OnHoverDwellTick、SnapReveal 与按钮判断。移动、到点、滚动、
        // 补读和宽限的时序由 SidebarPreviewTests 直接编译会话验证，这里检查媒体卡向宿主提供的真实入口。
        Test("媒体卡悬停：鼠标和滚动交给同一会话，卡片根与封面物理命中分开", () =>
        {
            var source = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            var host = Read("src/Momoka.Shell/Views/WinUiCoverHoverHost.cs");
            var hit = Read("src/Momoka.Shell/Views/PhysicalCursorHit.cs");
            var constructor = Block(source, "public PosterCard()");
            Assert.Contains("new WinUiCoverHoverHost(", constructor);
            Assert.Contains("Root, supportsPreview: true, cover: Art, scrollAnchor: this", constructor);
            Assert.Contains("_hover = hoverHost.Session;", constructor);
            Assert.Contains("Root.AddHandler(PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);", constructor);
            Assert.Contains("_hover.OnPointerEntered(e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)", source);
            Assert.Contains("_hover.OnPointerMoved(e.Pointer.PointerDeviceType == PointerDeviceType.Mouse,", source);
            Assert.Contains("_hover.OnPointerExited(point.X >= 0 && point.Y >= 0 && point.X < Root.ActualWidth && point.Y < Root.ActualHeight)", source);
            Assert.Contains("PhysicalCursorHit.TryReadOver(_cover, out position, _scrollWatch)", host);
            Assert.Contains("target.TransformToVisual(content)", hit);
            Assert.Contains("position = (cursor.X, cursor.Y);", hit);
            Assert.Contains("root.RasterizationScale", hit);
            Assert.Contains("catch (ArgumentException)", hit);
            Assert.Contains("hover.IsHitTestVisible = _hovered;", source);
            Assert.DoesNotContain("_hoverDwellTimer", source);
            Assert.DoesNotContain("new PosterHoverDwell", source);
            Assert.DoesNotContain("PreviewCloseDelay", source);
        });

        Test("媒体卡预览：四颗可见操作按钮参与物理命中，补读后由会话复核原请求", () =>
        {
            var source = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            var constructor = Block(source, "public PosterCard()");
            Assert.Contains("isPointerOverActionButton: PointerOnHoverButton", constructor);
            Assert.Contains("canOpenPreview: PreviewEligible", constructor);
            Assert.Contains("isAnotherPopupOpen: AnotherPopupOpen", constructor);
            Assert.Contains("requestOpenPreview: () => _ = OpenPreviewAfterDetailsAsync()", constructor);
            Assert.Contains("requestClosePreview: ClosePreview", constructor);
            Assert.Contains("_hovered && WinUiCoverHoverHost.IsOverVisibleAction(", source);
            Assert.Contains("Hover, PlayButton, WatchedButton, FavoriteButton, MoreButton)", source);
            var open = Block(source, "private async Task OpenPreviewAfterDetailsAsync(");
            var begin = open.IndexOf("var read = _hover.BeginPreviewRead();", StringComparison.Ordinal);
            var canceled = open.IndexOf("if (read.IsCancellationRequested) return;", StringComparison.Ordinal);
            var fetch = open.IndexOf("await EnsurePreviewDetailsAsync(card, read)", StringComparison.Ordinal);
            Assert.True(begin >= 0 && canceled > begin && fetch > canceled,
                "同步重入已取代本轮补读时，不能再发起旧卡的资料请求");
            var guard = open.IndexOf("!ReferenceEquals(Card, card) || !_hover.TryCompletePreviewRead(read)", StringComparison.Ordinal);
            Assert.True(fetch >= 0 && guard > fetch && open.IndexOf("OpenPreview();", StringComparison.Ordinal) > guard,
                "补读回来先核对卡片身份与本次静止，再打开预览");
            Assert.Contains("_hover.OnPreviewOpened();", Block(source, "private void OpenPreview()"));
            Assert.Contains("PreviewPopup.Watch(_preview, _hover.OnPreviewHoverChanged)", source);
            var close = Block(source, "private void ClosePreview(");
            Assert.Contains("_hover.OnPreviewClosedExternally();", close);
            Assert.Contains("ApplyCardMotion(snapOverlay: immediately);", close);
            Assert.Contains("PreviewPopupGate.AnotherOpen(XamlRoot, _previewHost)", source);
            var gate = Read("src/Momoka.Shell/Views/PreviewPopupSupport.cs");
            Assert.Contains("if (ReferenceEquals(popup, own)) continue;", gate);
            Assert.Contains("if (popup.Child is ToolTip) continue;", gate);
        });

        Test("媒体卡回收：换卡重置，真离树与删除停用会话，重挂或取消删除可恢复", () =>
        {
            var source = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            Assert.Contains("card._hover.ResetForCardChange();", Block(source, "private static void OnCardChanged("));
            Assert.Contains("_hover.Attach();", Block(source, "private void OnLoaded("));
            var unloaded = Block(source, "private void OnUnloaded(");
            var live = unloaded.IndexOf("_live = PreviewScrollWatch.IsConnected(this);", StringComparison.Ordinal);
            var guard = unloaded.IndexOf("if (_live) return;", StringComparison.Ordinal);
            Assert.True(live >= 0 && guard > live && unloaded.IndexOf("_hover.Detach();", StringComparison.Ordinal) > guard);
            Assert.Contains("if (XamlRoot is null) Card?.ReleasePoster(this);", unloaded);
            Assert.Contains("if (!card._live && PreviewScrollWatch.IsConnected(card))", source);
            var removal = Block(source, "internal FocusWatch.RemovalHold BeginRemoval(");
            Assert.Contains("_hover.Detach();", removal);
            Assert.Contains("ClearHoverVisual();", removal);
            Assert.Contains("Hover.IsHitTestVisible = false;", Block(source, "private void ClearHoverVisual()"));
            Assert.Contains("_hover.ResumeAfterRemoval();", Block(source, "private void ResetRemoval()"));
        });

        Test("离场中清空绑定后换新海报，只恢复在树有效卡片的悬停", () =>
        {
            var source = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            var reset = Block(source, "private void ResetMotion()");
            Assert.True(reset.IndexOf("_hover.ResumeAfterRemoval();", StringComparison.Ordinal)
                > reset.IndexOf("_focus.CancelRemoval();", StringComparison.Ordinal), "先归还旧卡的离场，再恢复新卡的输入");
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.SidebarLibraryNavigation.cs");
            Assert.Contains("poster.Card = null;", probe);
            Assert.Contains("session.IsAttached && session.Hovered && hover.IsHitTestVisible", probe);
        });

        Test("媒体卡探针：保留反射字段、观察器与无参动画入口", () =>
        {
            var source = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.SidebarLibraryNavigation.cs");
            Assert.Contains("Get<HoverWatch>(poster, \"_watch\")", probe);
            Assert.Contains("Get<PosterHoverDwell>(poster, \"_hoverDwell\")", probe);
            Assert.Contains("Call(poster, \"AnimateCard\")", probe);
            Assert.Contains("_watch = hoverHost.Watch;", source);
            Assert.Contains("_hoverDwell = _hover.Dwell;", source);
            Assert.Contains("private void AnimateCard()", source);
            Assert.Contains("private void ResetMotion()", source);
            Assert.Contains("private bool _hovered;", source);
            Assert.Contains("private bool _previewOpen;", source);
            Assert.Contains("private PreviewScrollWatch? _previewScrollWatch;", source);
            Assert.Contains("_watch.Probe()", source);
            Assert.Contains("private void SuppressHoverDwell() => _hover.SuppressAndClosePreview();", source);
            Assert.Contains("internal string? ShowPreviewForShot()", source);
            Assert.Contains("internal Action RetainConnectedPoster()", source);
            Assert.Contains("internal void SettleForConnectedReturn()", source);
        });

        Test("订阅封面回收：真离树后重新加载恢复会话，换卡单独复位", () =>
        {
            var source = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionPoster.xaml.cs");
            var unloaded = Block(source, "Unloaded +=");
            Assert.Contains("if (PreviewScrollWatch.IsConnected(this)) return;", unloaded);
            Assert.Contains("DetachCard();", unloaded);
            var detach = Block(source, "private void DetachCard()");
            Assert.Contains("_hover.Detach();", detach);
            Assert.Contains("_live = false;", detach);
            Assert.Contains("ObserveCard(null);", detach);
            Assert.Contains("_requestedCard = null;", detach);
            var loaded = Block(source, "Loaded +=");
            Assert.Contains("_hover.Attach();", loaded);
            Assert.DoesNotContain("ResetForCardChange", loaded);
            var changed = Block(source, "private static void OnCardChanged(");
            Assert.Contains("poster.ResetMotion();", changed);
            Assert.Contains("poster._requestedCard = null;", changed);
            Assert.Contains("if (!PreviewScrollWatch.IsConnected(poster))", changed);
            Assert.Contains("poster.DetachCard();", changed);
            Assert.True(changed.IndexOf("poster.DetachCard();", StringComparison.Ordinal)
                < changed.IndexOf("poster.ObserveCard(poster.Card);", StringComparison.Ordinal));
            Assert.Contains("!IsLoaded && !PreviewScrollWatch.IsConnected(this)", Block(source, "private void OnCardUpdated("));
            Assert.Contains("posters == 3", Read("src/Momoka.Shell/ShellNavigationProbe.HoverPreview.cs"));
            Assert.Contains("_hover.ResetForCardChange();", Block(source, "private void ResetMotion()"));
        });

        Test("订阅封面更多按钮：指针停在右下角更多按钮上不启动静止悬浮，到点复核与收起口径一致", () =>
        {
            // 时序和物理移出由直接编译的 SubscriptionHoverTests 覆盖。这里只核对按钮和宿主接线。
            var source = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionPoster.xaml.cs");
            Assert.Contains("isPointerOverActionButton: PointerOnMoreButton", source);
            Assert.Contains("SubscriptionMore.Visibility == Visibility.Visible", source);
            Assert.Contains("&& PhysicalCursorHit.TryReadOver(SubscriptionMore, out _)", source);
            Assert.DoesNotContain("HoverScrollSensor", source);
        });

        Test("封面滚动：静止指针触发遮罩时取消悬停，未真实移动的指针不再开始静止计时", () =>
        {
            var poster = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            Assert.Contains("applyHoverVisual: (hovered, snapOverlay)", poster);
            Assert.Contains("ApplyCardMotion(snapOverlay);", poster);
            Assert.Contains("new PreviewScrollWatch(this, _hover.OnSurfaceScrolled)", poster);
            Assert.DoesNotContain("_hoverScrollWatch", poster);
            Assert.DoesNotContain("_scrollMaskShown", poster);
            Assert.DoesNotContain("HoverScrollSensor.AllowsPointer", poster);
            var animate = Block(poster, "private void ApplyCardMotion(bool snapOverlay)");
            Assert.Contains("if (snapOverlay)", animate);
            Assert.Contains("hover.Opacity = opacity;", animate);
            Assert.Contains("HoverShade.Opacity = shade;", animate);
            Assert.Contains("board.AddDouble(hover, \"Opacity\", from.Item2, opacity, duration);", animate);
            Assert.Contains("board.AddDouble(HoverShade, \"Opacity\", from.Item3, shade, duration);", animate);

            // 订阅卡只用宿主的常驻监听，媒体卡另保留面板探针检查的开关。
            var subscription = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionPoster.xaml.cs");
            Assert.Contains("Root, supportsPreview: true,", subscription);
            Assert.Contains("applyHoverVisual: OnHoverVisual", subscription);
            Assert.Contains("requestOpenPreview: OpenPreview", subscription);
            Assert.Contains("canOpenPreview: () => Card is not null", subscription);
            Assert.Contains("requestClosePreview: ClosePreview", subscription);
            Assert.Contains("_hover = hoverHost.Session;", subscription);
            foreach (var action in new[] { "Entered", "Moved", "Exited", "Pressed", "Released" })
                Assert.Contains($"_hover.OnPointer{action}(", subscription);
            Assert.DoesNotContain("new PreviewScrollWatch", subscription);
            Assert.DoesNotContain("_previewDwell", subscription);
            var host = Read("src/Momoka.Shell/Views/WinUiCoverHoverHost.cs");
            Assert.Contains("Session = new CoverHoverSession(this, supportsPreview, scrollGate);", host);
            Assert.Contains("PhysicalCursorHit.TryReadOver(_root, out position, _scrollWatch)", host);
            Assert.Contains("PhysicalCursorHit.TryReadOver(target, out position)", Read("src/Momoka.Shell/Views/ShellPage.LibraryPreview.cs"));
            Assert.Contains("new HoverWatch(root, OnWatchRevealed, _scrollWatch)", host);
            Assert.Contains("PhysicalCursorHit.TryRead(target, out var over, out _, viewport)", Read("src/Momoka.Shell/Views/HoverWatch.cs"));
            Assert.DoesNotContain("PreviewScrollWatch", Read("src/Momoka.Shell/Views/PreviewPopupSupport.cs"));
            var scrollWatch = Read("src/Momoka.Shell/Views/PreviewScrollWatch.cs");
            Assert.Contains("case ScrollViewer viewer:", scrollWatch);
            Assert.Contains("viewer.ViewChanged += OnViewerScrolled;", scrollWatch);
            Assert.Contains("case ScrollView view:", scrollWatch);
            Assert.Contains("view.ViewChanged += OnViewScrolled;", scrollWatch);
        });

        Test("封面暗罩：音乐与集页保持无文字底色，海报操作层和飞牛评分各用媒体角色", () =>
        {
            var music = Read("docs/音乐媒体库.md");
            Assert.Contains("无文字暗罩（`EgScrimBrush`、0.78）", music);
            Assert.DoesNotContain("共用媒体库封面暗罩", music);
            var detail = Read("src/Momoka.Shell/Views/DetailPage.xaml");
            var index = detail.IndexOf("x:Name=\"CoverShade\"", StringComparison.Ordinal);
            Assert.Contains("Background=\"{ThemeResource EgScrimBrush}\"", detail[index..detail.IndexOf("/>", index, StringComparison.Ordinal)]);
            Assert.Contains("CoverShadeOpacity = 0.78;", Read("src/Momoka.Shell/Views/DetailPage.CoverPlay.cs"));
            var roles = Read("docs/前端一致性.md");
            foreach (var key in new[] { "EgMediaScrimBrush", "EgMediaRatingForegroundBrush" })
            {
                Assert.Contains("`" + key + "`", roles);
                Assert.Contains("{ThemeResource " + key + "}", Read("src/Momoka.Shell/Views/PosterCard.xaml"));
            }
        });

        Test("音乐封面遮罩：曲目缩略图与封面墙都挂滚动同步暗罩", () =>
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
            Assert.Contains("!PreviewScrollWatch.IsConnected(shade)", page);
            var mask = Read("src/Momoka.Shell/Views/HoverMask.cs");
            Assert.Contains("internal const double ShadeOpacity = 0.78;", mask);
            Assert.Contains("target, supportsPreview: false, scrollAnchor: shade,", mask);
            Assert.Contains("applyHoverVisual: ApplyVisual, isLive: IsCurrent).Session;", mask);
            Assert.Contains("_session.OnPointerEntered(", mask);
            Assert.Contains("_session.OnPointerExited(inside)", mask);
            Assert.Contains("_shade.Opacity = up ? ShadeOpacity : 0", mask);
            Assert.Contains("target.PointerEntered += OnPointerEntered;", mask);
            Assert.Contains("target.PointerExited += OnPointerExited;", mask);
            Assert.Contains("point.X >= 0 && point.Y >= 0 && point.X < _target.ActualWidth", mask);
            Assert.DoesNotContain("TransformToVisual", mask);
            Assert.DoesNotContain("GetCursorPos", mask);
        });

        Test("悬停交互：指针按下和所有动作统一抑制，鼠标点击焦点不改变封面尺寸", () =>
        {
            var source = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            var pressStart = source.IndexOf("private void OnPointerPressed(", StringComparison.Ordinal);
            var pressEnd = source.IndexOf("private void OnPointerReleased(", pressStart, StringComparison.Ordinal);
            Assert.Contains("_hover.OnPointerPressed(isPrimaryOrSuppressingPress: true);", source[pressStart..pressEnd]);
            Assert.Contains("_hover.OnPointerReleased();", Block(source, "private void OnPointerReleased("));
            Assert.Contains("var pressed = _hover.IsPressed;", source);
            var raise = source[source.IndexOf("private void Raise(", StringComparison.Ordinal)..];
            Assert.True(raise.IndexOf("SuppressHoverDwell();", StringComparison.Ordinal)
                < raise.IndexOf("ActionRequested?.Invoke", StringComparison.Ordinal));
            Assert.Contains("FocusManager.GetFocusedElement(root) is Control { FocusState: FocusState.Keyboard }", source);
            // 按压后的移动、释放、捕获和真正离开的时序由 CoverHoverSessionTests 直接执行。
            Assert.Contains("_hover.SuppressAndClosePreview();", source);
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

        Test("封面前台诊断只旁观两个独选轮，原有等待和失败不变", () =>
        {
            var entry = Read("src/Momoka.Shell/ShellNavigationProbe.cs");
            var source = Read("src/Momoka.Shell/ShellNavigationProbe.LibraryHover.cs");
            var begin = Block(source, "void BeginLibraryForegroundTrace()");
            RequireOrder(begin, "!_options.ProbeShell", "_options.InspectShell", "DualScreenProbe.IsPaired",
                "_options.Screen != ScreenPlacement.Primary", "Count: 1", "ShellProbeSections.Covers",
                "ShellProbeSections.LibraryControls", "FocusChanged += ObserveLibraryActivation", "before-show");
            RequireOrder(entry, "BeginLibraryForegroundTrace();", "_window.Show(", "after-show", "host-visible");
            RequireOrder(entry, "selected is not null", "Contains(selected)", "_libraryTraceCase++;", "case-enter", "return _report.CaseAsync(");
            var trace = Block(source, "void TraceLibraryForeground(string step)");
            RequireOrder(trace, "trace.Count >= 256", "GetForegroundWindow()", "GetWindowThreadProcessId(",
                "same-process", "other-process", "GetForegroundWindow() != foreground", "changed", "seq=");
            foreach (var term in new[] { ".Activate(", "SetForegroundWindow(", "BringWindowToTop(", "GetWindowText",
                "GetProcessById", "{owner}", "{foreground}", "{window.Handle}", "Log.", "File.", "await ", "SendInput(" })
                Assert.DoesNotContain(term, trace);
            RequireOrder(entry, "DetachLibraryForegroundTrace();", "_window?.Dispose();", "FlushLibraryForegroundTrace();");
            Assert.Contains("FocusChanged -= ObserveLibraryActivation", Block(source, "void DetachLibraryForegroundTrace()"));
            RequireOrder(Block(source, "void FlushLibraryForegroundTrace()"), "_libraryForegroundTrace = null", "Log.Info(");
            var wait = Block(source, "Task ConfirmLibraryForegroundAsync()");
            RequireOrder(wait, "Record(\"waiting\"", "TraceLibraryForeground(\"waiting\")", "attempts: 120",
                "Record(\"timeout\"", "TraceLibraryForeground(\"timeout\")", "throw new TimeoutException(",
                "_window.FocusChanged += WatchLibraryFocus", "!focusLost && active", "foregroundConfirmed = true");
        });

        Test("封面实拍在展开前被动确认前台，中途失焦后不重新接管，不向键鼠或副屏发送输入", () =>
        {
            var source = Read("src/Momoka.Shell/ShellNavigationProbe.LibraryHover.cs");
            var flow = Block(source, "Task HomeLibraryHoverAsync()");
            RequireOrder(flow, "await LayoutAsync(poster);", "if (!new AccessibilitySettings().HighContrast)",
                "await ConfirmLibraryForegroundAsync();", "_window.TopMost = true;", "var preview = await ShowAsync(card);",
                "await CaptureLibraryPreviewAsync(", "finally", "_window.FocusChanged -= WatchLibraryFocus;", "library-hover-focus.txt");
            var wait = Block(source, "Task ConfirmLibraryForegroundAsync()");
            RequireOrder(wait, "!DualScreenProbe.IsSecondary", "await UntilAsync(", "attempts: 120", "_window.FocusChanged += WatchLibraryFocus;",
                "await WaitForDiagnosticsFrameAsync();", "var active = Active();", "Record(\"confirm\", active);",
                "!focusLost && active", "foregroundConfirmed = true;");
            Assert.Contains("GetForegroundWindow() == _window.Handle", flow);
            Assert.Contains("focusLost = true;", flow);
            var shot = Block(source, "Task CaptureLibraryPreviewAsync(");
            RequireOrder(shot, "foregroundConfirmed && !focusLost", "Check(\"before\");", "await SaveProbeScreenAsync(", "Check(\"after\");");
            foreach (var forbidden in new[] { ".Activate(", "SetForegroundWindow(", "BringWindowToTop(", "FocusPointerWindowAsync(",
                "ShellProbePointer", "MusicVolumeInput", "SendInput(", "SetCursorPos(" })
                Assert.DoesNotContain(forbidden, flow);
        });

        Test("覆盖封面截图前后必须仍是同一张展开的预览，等待中失焦或离树不得被新状态覆盖", () =>
        {
            var source = Read("src/Momoka.Shell/ShellNavigationProbe.LibraryHover.cs");
            var flow = Block(source, "Task HomeLibraryHoverAsync()");
            RequireOrder(flow, "var preview = await ShowAsync(card);", "var layers = Descendants(PreviewCover(preview))",
                "RequireCurrentPreview(poster, card, preview, scenario)", "await CaptureLibraryPreviewAsync(",
                "finally", "library-hover-capture.txt");
            var shot = Block(source, "Task CaptureLibraryPreviewAsync(");
            RequireOrder(shot, "window.FocusChanged += Focus;", "popup.Closed += Closed;", "preview.Unloaded += Unloaded;",
                "Check(\"before\");", "await SaveProbeScreenAsync(name, PopupContaining(preview));", "Check(\"after\");", "finally",
                "preview.Unloaded -= Unloaded;", "popup.Closed -= Closed;", "window.FocusChanged -= Focus;");
            foreach (var part in new[] { "GetForegroundWindow() == window.Handle", "poster.IsLoaded", "preview.IsLoaded",
                "IsHostVisible", "ReferenceEquals(poster.Card, card)", "ReferenceEquals(popup.Child, preview)",
                "ReferenceEquals(PreviewCover(preview).Content, cover)", "Get<bool>(poster, \"_previewOpen\")",
                "ReferenceEquals(Get<CardItem?>(preview, \"_card\"), card)", "popup.IsOpen", "interrupted ??=", "interrupted is null" })
                Assert.Contains(part, shot);
            foreach (var forbidden in new[] { "ShowPreviewForShot(", "SetForegroundWindow(", "IsLightDismissEnabled =", "popup.IsOpen =" })
                Assert.DoesNotContain(forbidden, shot);
        });

        Test("预览未准备完成时，媒体与订阅都停止停留并退出，不启动动画或加载宽图", () =>
        {
            foreach (var name in new[] { "PosterCard", "MoviePilotSubscriptionPoster" })
            {
                var open = Block(Read($"src/Momoka.Shell/Views/{name}.xaml.cs"), "private void OpenPreview()");
                RequireOrder(open, "if (PreviewPopup.Open(", "_previewWatch?.Leave();",
                    name == "PosterCard" ? "SuppressHoverDwell();" : "_hover.SuppressAndClosePreview();",
                    "return;", "_previewOpen = true;", "_hover.OnPreviewOpened();", "_preview!.PlayEnter();");
                if (name == "PosterCard") RequireOrder(open, "if (PreviewPopup.Open(", "CaptionSurface.Opacity = 1;", "return;");
            }
        });
        Test("悬停预览：两种卡片都先填内容再测量，重开后忽略迟到关闭", () =>
        {
            var homePreview = Block(Read("src/Momoka.Shell/ShellNavigationProbe.LibraryHover.cs"), "Task HomeLibraryHoverAsync()");
            RequireOrder(homePreview, "var originalTopMost = _window!.TopMost;", "try",
                "if (!DualScreenProbe.IsSecondary) _window.TopMost = true;", "var preview = await ShowAsync(card);",
                "ObservePreview(\"关闭覆盖前\")", "card.ApplyHomeLibraryCoverImages(null, [])",
                "RequireCurrentPreview(poster, card, preview, \"关闭覆盖后\")", "SetValue(card, pictures[1])",
                "ObservePreview(\"普通封面到达后\")", "RequireCurrentPreview(poster, card, preview, \"普通封面到达后\")",
                "finally", "if (!DualScreenProbe.IsSecondary) _window.TopMost = originalTopMost;");
            Assert.Contains("Interop.Native.GetForegroundWindow() == _window!.Handle", homePreview);
            Assert.Contains("ReferenceEquals(poster.Card, card)", homePreview);
            Assert.Contains("ReferenceEquals(Get<CardItem?>(preview, \"_card\"), card)", homePreview);
            var shared = Read("src/Momoka.Shell/Views/PreviewPopupSupport.cs");
            RequireOrder(shared, "preview.SetSize(width)", "show(preview, card)", "preview.Measure(",
                "preview.IsHitTestVisible = true", "popup.HorizontalOffset =", "popup.VerticalOffset =",
                "popup.IsOpen = true", "preview.Prepare(new Rect(art.Left - popup.HorizontalOffset, art.Top - popup.VerticalOffset");
            RequireOrder(shared, "popup.Closed +=", "if (!popup.IsOpen) dismissed();");
            RequireOrder(shared, "preview.IsHitTestVisible = false", "immediately || !HomeMotion.AnimationsEnabled",
                "preview.PlayExit(hover.DeferPreviewExit(Reset))", "popup.IsOpen = false", "preview.Reset();");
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
                    "_previewOpen = true", "_hover.OnPreviewOpened();", "_preview!.PlayEnter();");
                RequireOrder(source, "private void ClosePreview(", "_previewOpen = false", "_hover.OnPreviewClosedExternally();",
                    "_previewWatch?.Leave();", name == "PosterCard"
                        ? "PreviewPopup.Close(_previewHost, _preview, immediately, _hover, CaptionSurface)"
                        : "PreviewPopup.Close(_previewHost, _preview, immediately, _hover)");
                if (name == "PosterCard")
                    RequireOrder(source, "_preview!.PlayEnter();", "WatchPreviewScroll();", "private void ClosePreview(", "UnwatchPreviewScroll();");
            }
        });

        Test("悬停预览：演职人员的人物卡不弹预览面板", () =>
        {
            var source = Read("src/Momoka.Shell/Views/PosterCard.xaml.cs");
            var start = source.IndexOf("private bool PreviewEligible(", StringComparison.Ordinal);
            var end = source.IndexOf(';', start);
            Assert.True(start >= 0 && end > start, "找不到 PreviewEligible");
            Assert.Contains("IsSelecting: false", source[start..end]);
            Assert.Contains("!card.IsNavigation || card.IsSubscriptionLibrary", source[start..end]);
            Assert.Contains("!card.Item.IsDisplayOnly", source[start..end]);
            Assert.Contains("card.Item.Type != EmbyItemType.Person", source[start..end],
                "演职人员卡不是导航卡，必须按人物类型再挡一次预览");
        });

        Test("主页命中探针：缩窗后按当前卡位核对标题、封面与悬停", () =>
        {
            var source = Read("src/Momoka.Shell/ShellNavigationProbe.HomeHeader.cs");
            Assert.False(source.Contains("Descendants(strip).OfType<PosterCard>()", StringComparison.Ordinal),
                "回收池里的旧封面不应参与当前货架的几何或悬停检查");
            Assert.Contains("repeater.TryGetElement(slot)", source);
            Assert.Contains("repeater.GetElementIndex(container) == slot", source);
            Assert.Contains("ReferenceEquals(poster.Card, repeater.ItemsSourceView.GetAt(slot))", source);
            Assert.Contains("var card = RealizedCards().First();", source);
            Assert.Contains("var cards = RealizedCards().ToArray();", source);
            Assert.Contains("对齐检查未检出旧的居中布局", source);
            Assert.Contains("恢复顶部对齐后卡片仍有高低差", source);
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
            var collapsed = source.IndexOf("mp-series-group-collapsed-screen.png", StringComparison.Ordinal);
            Assert.True(collapsed >= 0, "缺少折叠分组的实屏取证");
            var expand = source.IndexOf("await InvokeGroupAsync(\"ToggleSeriesResourceGroup\")", collapsed, StringComparison.Ordinal);
            var restored = source.IndexOf("Require(group.Expanded && group.SequenceEqual", collapsed, StringComparison.Ordinal);
            Assert.True(expand > collapsed && expand < restored, "折叠取证后应先展开，再核对原始勾选项");
            Assert.DoesNotContain("UntilAsync(() => Native.GetForegroundWindow() == handle)", source);
            Assert.Contains("mp-series-menu-activation.txt", source);
            Assert.Contains("UntilAsync(() => menu.IsOpen", source);
            var close = source[source.IndexOf("async Task CloseAsync(MenuFlyout menu", StringComparison.Ordinal)..];
            Assert.Contains("var closed = !menu.IsOpen", close);
            var subscribe = close.IndexOf("menu.Closed += OnClosed", StringComparison.Ordinal);
            Assert.True(subscribe >= 0 && subscribe < close.IndexOf("request();", StringComparison.Ordinal));
            Assert.Contains("closed && !menu.IsOpen && !VisualTreeHelper.GetOpenPopupsForXamlRoot", close);
            Assert.Contains("finally { menu.Closed -= OnClosed; }", close);
            Assert.Contains("Require(vm.Sort == sort && vm.Descending", source);
            Assert.DoesNotContain(".ShowAt(", source);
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
            Assert.Contains("UiText.Format(\"查看{0}订阅详情\", card.Title)", preview);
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
            Assert.Contains("ReserveActionWidth(EditSubscriptionButton);", preview);
            Assert.Contains("ReserveActionWidth(PlayButton);", preview);
            Assert.Contains("action.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));", preview);
            Assert.Contains("action.DesiredSize.Width - action.Margin.Left - action.Margin.Right", preview);
            Assert.Contains("width + HeadingActionGap", preview);
            Assert.Contains("EditSubscriptionSlot.Visibility = Visibility.Collapsed;", preview);
            Assert.Contains("EditRequested?.Invoke", preview);

            var poster = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionPoster.xaml.cs");
            Assert.Contains("isAnotherPopupOpen: AnotherPopupOpen", poster);
            Assert.DoesNotContain("PreviewCloseDelay", poster);
            Assert.Contains("_previewHost = PreviewPopup.Create(XamlRoot, _preview, () => ClosePreview(immediately: true))", poster);
            Assert.Contains("PreviewPopup.Watch(_preview, _hover.OnPreviewHoverChanged)", poster);
            Assert.Contains("PreviewRequested?.Invoke", poster);
            Assert.Contains("DetailsRequested?.Invoke", poster);
            Assert.Contains("_preview.EditRequested += (_, _) =>", poster);
            Assert.Contains("EditRequested?.Invoke", poster);
            var shared = Read("src/Momoka.Shell/Views/PreviewPopupSupport.cs");
            Assert.Contains("new Popup", shared);
            Assert.Contains("IsLightDismissEnabled = true,", shared);
            Assert.Contains("ShouldConstrainToRootBounds = true,", shared);
            Assert.Contains("Child = preview,", shared);
            Assert.Contains("XamlRoot = root,", shared);
            Assert.Contains("internal static bool AnotherOpen(XamlRoot? root, Popup? own)", shared);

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
            Assert.Contains("var active = _hovered || _focused;", animate);
            Assert.Contains("var press = enabled && _hover.IsPressed ? 0.985 : 1;", animate);
            Assert.Contains("var shade = _hovered ? HoverShadeOpacity : 0;", animate);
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
            Assert.Contains("var read = _hover.BeginPreviewRead();", poster);
            Assert.Contains("EnsurePreviewDetailsAsync(card, read)", poster);
            Assert.Contains(".WaitAsync(TimeSpan.FromSeconds(1), read)", poster);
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
            var subscription = Read("src/Momoka.Shell/Views/MoviePilotSubscriptionPage.Trailer.cs");
            Assert.Contains("!ShellPrefs.Trailers.DetailAutoplay", subscription);
            foreach (var page in new[] { "DetailPage", "MoviePilotSubscriptionPage" })
            {
                var constructor = Read("src/Momoka.Shell/Views/" + page + ".xaml.cs");
                Assert.Equal(1, constructor.Split("StoreTrailer.WatchPreferences();").Length - 1);
                Assert.True(constructor.IndexOf("StoreTrailer = CreateStoreTrailer();", StringComparison.Ordinal)
                    < constructor.IndexOf("StoreTrailer.WatchPreferences();", StringComparison.Ordinal));
            }
            var controller = Read("src/Momoka.Shell/Views/StoreTrailerController.cs");
            Assert.Contains("page.Loaded +=", controller);
            Assert.Equal(1, controller.Split("ShellPrefs.TrailerChanged += OnTrailerPreferencesChanged;").Length - 1);
            Assert.Equal(2, controller.Split("ShellPrefs.TrailerChanged -= OnTrailerPreferencesChanged;").Length - 1);
            Assert.Contains("page.Unloaded += (_, _) => ShellPrefs.TrailerChanged -= OnTrailerPreferencesChanged;", controller);
            Assert.Contains("if (!page.IsLoaded) return;", controller);
            Assert.Contains("page.DispatcherQueue.HasThreadAccess) Update();", controller);
            Assert.Contains("page.DispatcherQueue.TryEnqueue(() => Update());", controller);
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
            Assert.Contains("HomeMotion.ConnectedAnimationsEnabled", raise[..capture]);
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
            Assert.Contains("HomeMotion.ConnectedAnimationsEnabled", flight);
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

    private static void RequireOrder(string source, params string[] parts)
    {
        var start = 0;
        foreach (var part in parts)
        {
            var index = source.IndexOf(part, start, StringComparison.Ordinal);
            Assert.True(index >= start, part);
            start = index + part.Length;
        }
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
