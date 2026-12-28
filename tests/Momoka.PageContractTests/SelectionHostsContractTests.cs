using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class SelectionHostsContractTests
{
    internal static void Register()
    {
        Test("同一设置夹具在 ShellPage 页内和正式独立窗分别取下拉和数字框实屏", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            Assert.NotNull(root);
            string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "Momoka.Shell", name));
            Assert.Contains("SelectionHostsAsync, 240, ShellProbeSections.SelectionHosts", Read("ShellNavigationProbe.cs"));
            Assert.Contains("InspectSelectionHostsAsync, ShellProbeSections.SelectionHosts", Read("ShellNavigationProbe.Inspect.cs"));
            Assert.Contains("<Compile Remove=\"ShellNavigationProbe.SelectionHosts.cs\" />", Read("Probes.Exclude.props"));
            var flow = Read("ShellNavigationProbe.SelectionHosts.cs");
            foreach (var step in new[] { "_options.AnonymousProbe", "_options.InspectShell == _inspectSelectionHosts", "ScreenPlacement.Primary",
                "InlineSettingsHostAsync(theme)", "SettingsOpeningAsync(inspect: false, selectionTheme: theme)", "SettingsWindowState.Created",
                "ReferenceEquals(page, settings.Page)", "ReferenceEquals(page, shell.SettingsRoot)", "official.Activated -= OnWindow",
                "island.FocusChanged -= OnIsland", "WindowActivationState.Deactivated", "Native.GetForegroundWindow() == handle",
                "CarouselLayout.Store", "CarouselMediaType.All", "number.Value == 9", "dropdown.Expand()", "dropdown.Collapse()",
                "input.Focus(FocusState.Keyboard)", "CapturePickerSurfaceAsync(key, media, page, layout, settings)", "ContentHost",
                "_canvas", "canvasAlpha", "micaAssigned", "islandConnected", "selection-hosts.json" }) Assert.Contains(step, flow);
            foreach (var forbidden in new[] { "window.Activate()", "SetForegroundWindow(", "SendInput(", "new SettingsPage()", "new SolidColorBrush(" })
                Assert.DoesNotContain(forbidden, flow);
            var opening = Read("ShellNavigationProbe.SettingsOpening.cs");
            Assert.Contains("CaptureSelectionHostAsync(page, fixture.Settings.Ui, selectionTheme, shell, null)", opening);
            Assert.Contains("CaptureSelectionHostAsync(page, fixture.Settings.Ui, selectionTheme, null, window)", opening);
            var common = Read("ShellNavigationProbe.SelectionSurfaces.cs");
            foreach (var stage in new[] { "SelectionHostVariants = [\"dark\", \"light\", \"blue\", \"separate\", \"large\"]",
                "variants = SelectionHostVariants", "ApplySelectionAppearance(ui, theme)", "if (variant == \"dark\") await SwitchThemeAsync()",
                "ApplySelectionAppearance(new UiSettings(), \"separate\")", "ReferenceEquals(first, media.ContainerFromIndex(0))",
                "ReferenceEquals(current, media.SelectedItem)", "await TakeAsync(\"during-skin\")", "await TakeAsync(\"returned-skin\")",
                "theme = frameTheme", "ThemeHost.Capture()", "_root.RequestedTheme = requested" }) Assert.Contains(stage, flow);
            Assert.Equal(2, flow.Split("foreach (var theme in SelectionHostVariants)").Length - 1);
            foreach (var stage in new[] { "ApplySelectionAppearance(ui, variant)", "SeparateModes = variant == \"separate\"",
                "#252B3D", "#E4EDF8", "profileSize = ThemeHost.CurrentProfile.FontSize", "rowLabelSize = rowLabel?.FontSize",
                "15d * 20 / 14", "rowLabelRect =", "fontSize = control.FontSize", "size = label.FontSize" }) Assert.Contains(stage, common);
            foreach (var guard in new[] { "SaveSettingsScreenAsync(handle, surfaceRoot", "SaveProbeScreenAsync(file, allowed)",
                "GetOpenPopupsForXamlRoot(surfaceRoot.XamlRoot)", "IsFocusVisualPopup(element)", "!allowed.Contains(element)",
                "allowOwnedPopups: open", "combo.XamlRoot == surfaceRoot.XamlRoot", "foregroundBefore", "foregroundAfter" })
                Assert.Contains(guard, common);
        });
    }
}
