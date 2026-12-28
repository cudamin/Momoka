using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoreFormsContractTests
{
    internal static void Register()
    {
        Test("海报更多编辑探针从真实媒体库进入，旧版和新版共用相同匿名输入与取消条件", () =>
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) root = root.Parent;
            Assert.NotNull(root);
            string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "Momoka.Shell", name));
            var host = Read("ShellNavigationProbe.cs");
            var siblings = Read("ShellNavigationProbe.DialogControls.cs");
            Assert.Contains("FnNasSiblingFieldsAsync(person: true)", host);
            Assert.Contains("FnNasSiblingFieldsAsync(person: false)", host);
            foreach (var name in new[] { "new FnNasPersonEditDialog(", "new FnNasMatchDialog(", "MetadataInvoke(submit)",
                "await shown == ContentDialogResult.None", "calls == 1", "Math.Abs(after - before) <= 1", "GlyphElement",
                "glyphHit && gap is >= -1 and <= 12", "new[] { 540, 380 }", "LayoutAtClientSizeAsync(_root, width, height)",
                "box.Right <= search.Left + 1", "SaveProbeScreenAsync(file, PopupContaining(dialog))" })
                Assert.Contains(name, siblings);
            var code = Read("ShellNavigationProbe.MoreForms.cs");
            var inspect = Read("ShellNavigationProbe.Inspect.cs");
            Assert.Contains("InspectMoreFormsInputAsync()", inspect);
            var observe = code[code.IndexOf("private async Task ObserveMoreFormsInputAsync", StringComparison.Ordinal)..
                code.IndexOf("private async Task MoreFormRouteAsync", StringComparison.Ordinal)];
            foreach (var action in new[] { "MoreFormsInputInstruction", "PreviewKeyDownEvent", "args.OriginalSource", "args.KeyStatus.WasKeyDown",
                "PointerReleasedEvent", "DialogDismiss.Overlay(dialog)", "overlay.RemoveHandler", "page.RemoveHandler",
                "title.SelectionLength == original.Length", "closed.Result == ContentDialogResult.None", "more-forms-input.json" })
                Assert.Contains(action, observe);
            foreach (var fake in new[] { ".Focus(", "SetValue(", ".Hide()", "TryDismissFromBackdrop", "AutomationPeer", "args.Handled =", "SaveProbeScreenAsync(" })
                Assert.DoesNotContain(fake, observe);
            var stripped = Read("Probes.Exclude.props");
            var reference = Read("ShellNavigationProbe.FormReference.cs");
            foreach (var step in new[] { "invoke.Invoke();", "PlaceholderTextContentPresenter", "placeholder.Text == original",
                "input.Text.Length == 0", "ui.CarouselCount == 9", "-clear-state.json", "-empty-blurred.json",
                "double.IsNaN(number.Value)", "PatternInterface.RangeValue", "range.SetValue(9);", "input.Text == original" })
                Assert.Contains(step, reference);
            foreach (var bypass in new[] { "new TextBoxAutomationPeer(input)", "input.Text = original", "number.Value = 9;" })
                Assert.DoesNotContain(bypass, reference);
            Assert.Contains("InspectMoreFormsReferenceAsync, ShellProbeSections.MoreForms", Read("ShellNavigationProbe.Inspect.cs"));
            Assert.Contains("_options.InspectShell == _inspectMoreFormsReference", code);
            Assert.Contains("finally { _inspectMoreFormsReference = false; }", code);
            Assert.Contains("UntilAsync(Front, attempts: 120)", code);
            Assert.Contains("window.FocusChanged -= Changed;", code);
            Assert.Contains("lost is null && Primary() && Front()", code);
            Assert.Contains("more-forms-foreground.json", code);
            foreach (var boundary in new[] { "foregroundBefore", "foregroundAfter", "FocusManager.GetFocusedElement", "SaveProbeScreenAsync(file, allowed)" })
                Assert.Contains(boundary, reference);
            Assert.DoesNotContain("window.Activate()", code);
            Assert.DoesNotContain("TextBoxAutomationPeer", code);
            Assert.Contains("box.SelectAll();", code);
            Assert.Contains("box.SelectedText = value;", code);
            Assert.Contains("changed && box.Text == value", code);
            Assert.Contains("box.TextChanged -= Changed;", code);
            Assert.Contains("SelectAll+SelectedText", code);
            var picker = code[code.IndexOf("private async Task MoreRatingPickerAsync", StringComparison.Ordinal)..];
            Assert.Contains("await MoreRatingPickerAsync(dialog, prefix", code);
            foreach (var required in new[] { "OfficialRatingBox", "CustomRatingBox", "MetadataBringAsync(dialog, rating)",
                "CapturePickerSurfaceAsync(key, rating, dialog, neighbor)", "dropdown.Expand()", "dropdown.Collapse()", "selection.Select()",
                "ReferenceEquals(rating.ContainerFromIndex(to), item)", "GC.KeepAlive(owner)", "dialog.Edit.Basic.OfficialRating",
                "ReferenceEquals(neighbor.SelectedItem, adjacent)", "options.Count(item => item.IsSelected) == 1",
                "next.Equals(Bounds(neighbor, _root))", "OpenAsync(\"selected\", 1, 0)", "TakeAsync(\"returned\", 0, false)" })
                Assert.Contains(required, picker);
            foreach (var fake in new[] { "rating.SelectedIndex = 1", "rating.SelectedItem =", "rating.IsDropDownOpen = true", "dialog.Hide()" })
                Assert.DoesNotContain(fake, picker);
            Assert.DoesNotContain("host.Activate()", reference);
            Assert.Contains("(!_options.InspectShell || _inspectMoreFormsReference)", reference);
            Assert.Contains("MoreFormsAsync, 240, ShellProbeSections.MoreForms", host);
            foreach (var name in new[] { "MoreForms", "FormReference" })
                Assert.Contains($"<Compile Remove=\"ShellNavigationProbe.{name}.cs\" />", stripped);
            foreach (var action in new[] { "!DualScreenProbe.IsPaired", "CaptureSettingsFormReferenceAsync(", "CaptureFormFieldAsync(",
                "NavigateLibrary(", "EnsureActionLayer()", "MoreButton", "ItemCommand.EditMetadata", "ItemEditMetadata",
                "MenuFlyoutItemAutomationPeer", "OfType<EmbyMetadataDialog>()", "dialog.Closed +=", "ContentDialogResult.None",
                "DeleteButton", "MetadataInvoke(clear)", "Problem", "!primary.IsEnabled", "NameLock", "CreatedDateFlyout",
                "ApplyCreatedDateButton", "[.. PopupContaining(dialog), .. PopupContaining(apply)]", "ExternalIdRows", "MetadataBringAsync(", "OverviewBox", "AcceptsReturn",
                "TryDismissFromBackdrop(dialog)", "MetadataInvoke(cancel)", "fixture.Actions.Plays == 0", "writes == 0",
                "ClearAndRemoveProbeFrame(", "restore()" }) Assert.Contains(action, code);
            foreach (var forbidden in new[] { "new EmbyMetadataDialog(", "ItemCommands.Run(", "MetadataInvoke(primary)",
                "SendInput", "SetForegroundWindow(", "File.ReadAllText(", "Process.Start(", "Task.Run(" })
                Assert.DoesNotContain(forbidden, code);
        });
    }
}
