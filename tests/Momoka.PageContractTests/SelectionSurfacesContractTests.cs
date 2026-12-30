using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class SelectionSurfacesContractTests
{
    internal static void Register()
    {
        Test("轮播下拉实屏在匿名主屏核对相邻闭合框、原生弹层、选项及回读", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            Assert.NotNull(root);
            string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "Momoka.Shell", name));
            static string Squash(string value) => System.Text.RegularExpressions.Regex.Replace(value, @"\s+", " ");
            Assert.Contains("SelectionSurfacesAsync, 240, ShellProbeSections.SelectionSurfaces", Read("ShellNavigationProbe.cs"));
            Assert.Contains("InspectSelectionSurfacesAsync, ShellProbeSections.SelectionSurfaces", Read("ShellNavigationProbe.Inspect.cs"));
            Assert.Contains("<Compile Remove=\"ShellNavigationProbe.SelectionSurfaces.cs\" />", Read("Probes.Exclude.props"));
            var code = Read("ShellNavigationProbe.SelectionSurfaces.cs");
            var manual = Read("ShellNavigationProbe.SelectionInput.cs");
            Assert.Contains("InspectSelectionInputAsync()", Read("ShellNavigationProbe.Inspect.cs"));
            Assert.Contains("InspectSelectionInputAsync(keyboardOnly: true)", Read("ShellNavigationProbe.Inspect.cs"));
            Assert.Contains("if (keyboardOnly) Require(layout.Focus(FocusState.Keyboard)", code);
            foreach (var step in new[] { "!keyboardOnly || On(layout)", "entry-tab", "entry-space", "layout-fixture",
                "selection-keyboard.json", "new SelectionInputWitness(keyboardOnly)" }) Assert.Contains(step, manual);
            Assert.Contains("<Compile Remove=\"ShellNavigationProbe.SelectionInput.cs\" />", Read("Probes.Exclude.props"));
            Assert.Contains("await ObserveSelectionInputAsync(page, layout, media, ui", code);
            Assert.Contains("manual || banner.Focus(FocusState.Keyboard)", code);
            Assert.Contains("_inspectSelectionInput", code);
            foreach (var step in new[] { "_options.InspectShell", "_options.AnonymousProbe", "!DualScreenProbe.IsPaired",
                "!DualScreenProbe.IsSecondary", "ScreenPlacement.Primary", "window.FocusChanged -= Changed;", "KeyboardManualPrompt",
                "UIElement.PointerPressedEvent", "UIElement.PointerReleasedEvent", "PointerMovedEvent", "PreviewKeyDownEvent",
                "args.OriginalSource", "args.KeyStatus.WasKeyDown", "ReferenceEquals(prior, args)", "ReferenceEquals(item, Row(1))",
                "PointerOver", "On(layout)", "On(movie)", "On(media)", "CarouselMediaType.Movies", "CarouselMediaType.All",
                "CapturePickerSurfaceAsync(key, media, page, layout)", "witness.Confirm(valid)", "item.RemoveHandler", "page.RemoveHandler",
                "_root.Children.Remove(prompt.Surface)", "selection-input.json", "_inspectSelectionInput = false;" })
                Assert.Contains(step, manual);
            foreach (var fake in new[] { ".Focus(", "AutomationPeer", "Dropdown.Expand(", "SendInput(", "args.Handled =",
                ".SelectedIndex = 1;", ".SelectedItem =", ".IsDropDownOpen = true;", "ui.CarouselMedia = CarouselMediaType.Movies;" })
                Assert.DoesNotContain(fake, manual);
            foreach (var step in new[] { "_options.AnonymousProbe", "_options.InspectShell == _inspectSelectionSurfaces", "ScreenPlacement.Primary",
                "!DualScreenProbe.IsPaired", "!DualScreenProbe.IsSecondary", "window.FocusChanged -= Changed;", "lost is null && Front()",
                "selection-foreground.json", "stage, confirmed, lost, trace", "Primary()", "attempts: 1200", "other-process",
                "Record(\"waiting\")", "Record(\"timeout\")", "Record(\"pending\")", "轮播图版式", "轮播图用什么媒体", "商店版式", "全部媒体", "只看电影", "dropdown.Expand();",
                "dropdown.Collapse();", "ChooseAnimationProbeItemAsync(", "ui.CarouselMedia == CarouselMediaType.Movies",
                "media.SelectedIndex == 0 && ui.CarouselMedia == CarouselMediaType.All", "CapturePickerSurfaceAsync(", "SettingsSectionCard",
                "PopupBorder", "LayoutRoot", "CheckGlyph", "Pill", "GetBoundingRectangle()", "ReferenceEquals(beforeFocus, focus)",
                "frame.Shadow?.GetType().Name", "Translation(frame)", "element.Translation", "ApplyElevationEffect",
                "OfType<SystemBackdropElement>().SingleOrDefault()", "backdropElement?.SystemBackdrop ?? popup.SystemBackdrop",
                "backdropTarget = backdropElement?.GetType().Name", "backdrop = material?.GetType().Name",
                "material as MicaBackdrop", "veil = Paint(veil?.Background)", "Box(Bounds(backdropElement, surfaceRoot))",
                "popup.ShouldConstrainToRootBounds",
                "SaveProbeScreenAsync(file, allowed)", "foregroundAfter", "OpenAsync(\"layout-open\"", "SeparateModes", "restore();" })
                Assert.Contains(Squash(step), Squash(code));
            foreach (var step in new[] { "extras: true", "media.IsEnabled = false", "SwitchSkinAsync", "SameOpenItem()",
                "ReferenceEquals(active, media.ContainerFromIndex(0))", "await SelectAnimationLevelAsync(controls.Combo, next)",
                "HomeMotion.SystemAnimationsEnabled", "HomeMotion.ApplyPreference(prior, priorGpu)",
                "ReferenceEquals(controls.Combo, ReadAnimationControls(page).Combo)" }) Assert.Contains(step, code);
            foreach (var fake in new[] { "combo.IsDropDownOpen = true;", "media.SelectedIndex = 1;", "media.SelectedItem =",
                "ui.CarouselMedia = CarouselMediaType.Movies;", "window.Activate()", "SetForegroundWindow(", "SendInput(" })
                Assert.DoesNotContain(fake, code);
        });
    }
}
