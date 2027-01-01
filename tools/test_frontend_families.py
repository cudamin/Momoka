"""Regression tests for cross-page frontend roles, including subscription-library views."""
from __future__ import annotations

import importlib.util
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SCRIPT = ROOT / "tools/check-frontend-families.py"
SPEC = importlib.util.spec_from_file_location("frontend_families", SCRIPT)
guard = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(guard)


class FrontendFamiliesTests(unittest.TestCase):
    def setUp(self):
        self.fixture = tempfile.TemporaryDirectory()
        self.addCleanup(self.fixture.cleanup)
        self.root = Path(self.fixture.name)
        # Real XAML and dictionaries keep these tests on the production selectors.
        for folder in ("Views", "Theme"):
            for source in (ROOT / "src/Momoka.Shell" / folder).glob("*.xaml"):
                destination = self.root / source.relative_to(ROOT)
                destination.parent.mkdir(parents=True, exist_ok=True)
                destination.write_bytes(source.read_bytes())
        for source in (ROOT / "src/Momoka.Shell/Views").glob("*.cs"):
            (self.root / source.relative_to(ROOT)).touch()
        (self.root / "src/Momoka.Shell/App.xaml").write_bytes((ROOT / "src/Momoka.Shell/App.xaml").read_bytes())

    def view(self, name):
        return self.root / "src/Momoka.Shell/Views" / f"{name}.xaml"

    def mutate(self, view, name, attribute, value):
        path = self.view(view)
        tree = ET.parse(path)
        node = next(node for node in tree.iter() if node.get(guard.NAME) == name)
        if value is None:
            node.attrib.pop(attribute, None)
        else:
            node.set(attribute, value)
        tree.write(path, encoding="utf-8", xml_declaration=True)

    def check(self):
        return guard.check(self.root)[0]

    def test_current_roles_pass_and_scope_includes_every_subscription_tab(self):
        failures, scopes = guard.check(self.root)
        self.assertEqual([], failures)
        library = scopes["库列表"]
        for view in ("MoviePilotSubscriptionsPage", "MoviePilotSubscriptionPosterWallView",
                     "MoviePilotSubscriptionWallView", "MoviePilotSubscriptionPopularView",
                     "MoviePilotSubscriptionHistoryView"):
            self.assertIn(view, library)
        self.assertIn("MoviePilotSubscriptionPage", scopes["媒体详情"])

    def test_only_ordinary_library_or_detail_or_poster_changed_fails(self):
        for view, name, attribute, value in (
            ("LibraryPage", "LibrarySectionsSurface", "Style", "{StaticResource ChangedTrack}"),
            ("DetailPage", "TitleText", "Style", "{StaticResource ChangedTitle}"),
            ("PosterCard", "Art", "CornerRadius", "16"),
        ):
            with self.subTest(view=view):
                original = self.view(view).read_bytes()
                self.mutate(view, name, attribute, value)
                failures = self.check()
                self.assertTrue(any("同族" in failure and view in failure and "MoviePilotSubscription" in failure
                                    for failure in failures), failures)
                self.view(view).write_bytes(original)

    def test_subscription_only_override_and_missing_member_fail(self):
        self.mutate("MoviePilotSubscriptionPage", "MediaTitle", "FontSize", "99")
        self.assertTrue(any("FontSize" in failure for failure in self.check()))
        self.view("MoviePilotSubscriptionsPage").unlink()
        self.assertTrue(any("MoviePilotSubscriptionsPage" in failure and "缺少" in failure
                            for failure in self.check()))

    def test_property_element_override_is_not_missed(self):
        path = self.view("MoviePilotSubscriptionsPage")
        tree = ET.parse(path)
        node = next(node for node in tree.iter() if node.get(guard.NAME) == "TabSurface")
        ET.SubElement(node, f"{{{guard.UI}}}Border.Padding").text = "99"
        tree.write(path, encoding="utf-8")
        self.assertTrue(any("Padding" in failure for failure in self.check()))

    def test_shared_resource_edit_needs_no_page_touches(self):
        styles = self.root / "src/Momoka.Shell/Theme/Styles.xaml"
        before = styles.read_text(encoding="utf-8")
        after = before.replace('<Setter Property="LineHeight" Value="45" />',
                               '<Setter Property="LineHeight" Value="48" />')
        self.assertNotEqual(before, after)
        styles.write_text(after, encoding="utf-8")
        self.assertEqual([], self.check())

    def test_local_resource_shadow_including_merged_dictionary_fails(self):
        path = self.view("MoviePilotSubscriptionPoster")
        original = path.read_bytes()
        for merged in (False, True):
            with self.subTest(merged=merged):
                tree = ET.ElementTree(ET.fromstring(original))
                resources = ET.SubElement(tree.getroot(), f"{{{guard.UI}}}UserControl.Resources")
                if merged:
                    resources = ET.SubElement(resources, f"{{{guard.UI}}}ResourceDictionary")
                    dictionaries = ET.SubElement(resources, f"{{{guard.UI}}}ResourceDictionary.MergedDictionaries")
                    ET.SubElement(dictionaries, f"{{{guard.UI}}}ResourceDictionary", Source="../Theme/LocalTest.xaml")
                    resources = ET.Element(f"{{{guard.UI}}}ResourceDictionary")
                ET.SubElement(resources, f"{{{guard.UI}}}Style", {guard.KEY: "EgFrameStyle"})
                if merged:
                    ET.ElementTree(resources).write(self.root / "src/Momoka.Shell/Theme/LocalTest.xaml", encoding="utf-8")
                tree.write(path, encoding="utf-8")
                self.assertTrue(any("遮蔽" in failure and "EgFrameStyle" in failure for failure in self.check()))

    def test_added_child_is_discovered_and_missing_child_fails(self):
        path = self.view("MoviePilotSubscriptionsPage")
        tree = ET.parse(path)
        ET.SubElement(tree.getroot(), "{using:Momoka.Shell.Views}MoviePilotSubscriptionNewView")
        tree.write(path, encoding="utf-8")
        self.assertTrue(any("MoviePilotSubscriptionNewView" in failure for failure in self.check()))
        self.view("MoviePilotSubscriptionNewView").write_text(f'<UserControl xmlns="{guard.UI}" />', encoding="utf-8")
        failures, scopes = guard.check(self.root)
        self.assertEqual([], failures)
        self.assertIn("MoviePilotSubscriptionNewView", scopes["库列表"])

    def test_unrelated_resources_do_not_shadow_the_role(self):
        path = self.view("MoviePilotSubscriptionPoster")
        tree = ET.parse(path)
        sibling = ET.SubElement(tree.getroot(), f"{{{guard.UI}}}Grid")
        resources = ET.SubElement(sibling, f"{{{guard.UI}}}Grid.Resources")
        ET.SubElement(resources, f"{{{guard.UI}}}Style", {guard.KEY: "EgFrameStyle"})
        tree.write(path, encoding="utf-8")
        self.assertEqual([], self.check())

    def test_shared_style_theme_dependency_cannot_be_shadowed(self):
        path = self.view("MoviePilotSubscriptionsPage")
        tree = ET.parse(path)
        resources = ET.SubElement(tree.getroot(), f"{{{guard.UI}}}Page.Resources")
        ET.SubElement(resources, f"{{{guard.UI}}}SolidColorBrush",
                      {guard.KEY: "CardBackgroundFillColorDefaultBrush", "Color": "Red"})
        tree.write(path, encoding="utf-8")
        self.assertTrue(any("遮蔽" in failure and "CardBackgroundFillColorDefaultBrush" in failure
                            for failure in self.check()))

    def test_local_dictionary_outside_theme_folder_is_checked(self):
        # A different spelling of the same root reproduces the Windows short TEMP path
        # without requiring 8.3 aliases or permission to create directory links.
        alias = self.root / "src" / ".."
        self.assertEqual(self.root.resolve(), alias.resolve())
        path = self.view("MoviePilotSubscriptionPoster")
        tree = ET.parse(path)
        resources = ET.SubElement(tree.getroot(), f"{{{guard.UI}}}UserControl.Resources")
        ET.SubElement(resources, f"{{{guard.UI}}}ResourceDictionary", Source="ms-appx:///Resources/Local.xaml")
        tree.write(path, encoding="utf-8")
        local = self.root / "src/Momoka.Shell/Resources/Local.xaml"
        failures, _ = guard.check(alias)
        self.assertIn("缺少前端家族文件：src/Momoka.Shell/Resources/Local.xaml", failures)
        local.parent.mkdir()
        dictionary = ET.Element(f"{{{guard.UI}}}ResourceDictionary")
        ET.SubElement(dictionary, f"{{{guard.UI}}}Style", {guard.KEY: "EgFrameStyle"})
        ET.ElementTree(dictionary).write(local, encoding="utf-8")
        failures, _ = guard.check(alias)
        self.assertTrue(any("遮蔽" in failure and "EgFrameStyle" in failure
                            and failure.endswith("src/Momoka.Shell/Resources/Local.xaml") for failure in failures))

    def test_existing_content_differences_are_allowed(self):
        self.mutate("MoviePilotSubscriptionPage", "MediaTitle", "MaxLines", "3")
        self.mutate("MoviePilotSubscriptionPoster", "Art", "Padding", "8")
        self.assertEqual([], self.check())

    def test_dictionary_cycle_terminates_and_escape_is_rejected(self):
        path = self.view("MoviePilotSubscriptionPoster")
        original = path.read_bytes()
        tree = ET.ElementTree(ET.fromstring(original))
        resources = ET.SubElement(tree.getroot(), f"{{{guard.UI}}}UserControl.Resources")
        ET.SubElement(resources, f"{{{guard.UI}}}ResourceDictionary", Source="../Theme/Cycle.xaml")
        tree.write(path, encoding="utf-8")
        cycle = ET.Element(f"{{{guard.UI}}}ResourceDictionary")
        merged = ET.SubElement(cycle, f"{{{guard.UI}}}ResourceDictionary.MergedDictionaries")
        ET.SubElement(merged, f"{{{guard.UI}}}ResourceDictionary", Source="Cycle.xaml")
        ET.ElementTree(cycle).write(self.root / "src/Momoka.Shell/Theme/Cycle.xaml", encoding="utf-8")
        self.assertEqual([], self.check())
        tree = ET.ElementTree(ET.fromstring(original))
        resources = ET.SubElement(tree.getroot(), f"{{{guard.UI}}}UserControl.Resources")
        ET.SubElement(resources, f"{{{guard.UI}}}ResourceDictionary", Source="../../../../outside.xaml")
        tree.write(path, encoding="utf-8")
        self.assertTrue(any("超出 Shell" in failure for failure in self.check()))

    def test_missing_or_ambiguous_selector_and_invalid_xaml_fail(self):
        path = self.view("MoviePilotSubscriptionPage")
        original = path.read_bytes()
        self.mutate("MoviePilotSubscriptionPage", "MediaTitle", guard.NAME, "Renamed")
        self.assertTrue(any("MediaTitle" in failure and "0 个" in failure for failure in self.check()))
        tree = ET.ElementTree(ET.fromstring(original))
        ET.SubElement(tree.getroot(), f"{{{guard.UI}}}TextBlock", {guard.NAME: "MediaTitle"})
        tree.write(path, encoding="utf-8")
        self.assertTrue(any("MediaTitle" in failure and "2 个" in failure for failure in self.check()))
        path.write_text("<invalid", encoding="utf-8")
        self.assertTrue(any("无法解析" in failure for failure in self.check()))

    def test_cli_succeeds_and_returns_nonzero_on_drift(self):
        def invoke():
            return subprocess.run([sys.executable, str(SCRIPT), "--root", str(self.root)],
                                  capture_output=True, text=True, encoding="utf-8")
        clean = invoke()
        self.assertEqual(0, clean.returncode, clean.stderr)
        self.assertIn("MoviePilotSubscriptionHistoryView", clean.stdout)
        self.mutate("DetailPage", "TitleText", "FontSize", "99")
        broken = invoke()
        self.assertEqual(1, broken.returncode, broken.stderr)
        self.assertIn("MoviePilotSubscriptionPage#MediaTitle", broken.stdout)

    def test_quality_ci_and_review_map_use_the_guard(self):
        for file in ("tools/quality.ps1", ".github/workflows/windows-ci.yml"):
            text = (ROOT / file).read_text(encoding="utf-8-sig")
            self.assertIn("check-frontend-families.py", text)
            self.assertIn("test_frontend_families.py", text)
        self.assertIn("check-frontend-families.py", (ROOT / "docs/前端一致性.md").read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main(verbosity=2)
