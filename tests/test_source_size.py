"""Check the Git-only product, test, probe and tooling inventory."""
import subprocess
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import source_size as size


class SourceSizeTests(unittest.TestCase):
    def test_documented_examples_use_real_options_and_revisions(self):
        guide = (ROOT / "docs/开发与验证.md").read_text(encoding="utf-8")
        examples = guide.split("### 复算源代码行数\n")[1].split("### ")[0]
        self.assertIn("py tools/source_size.py HEAD --files", examples)
        self.assertIn("py tests/test_source_size.py", examples)
        self.assertIn("py tools/source_size.py 7a082a12", examples)

    def test_disjoint_categories_include_shipped_scripts_and_test_tools(self):
        names = {
            "src/Momoka.Core/Playback/Probe.cs": "product",
            "src/Momoka.Core/test_data.cs": "product",
            "src/Momoka.Shell/ProbeEntry.Disabled.cs": "product",
            "src/Momoka.Shell/Views/详情.xaml": "product",
            "src/Momoka.Shell/Views/Read.cs": "probe",
            "assets/mpv-ui/scripts/uosc/main.lua": "product",
            "assets/shaders/sample.hook": "product",
            "assets/shaders/sample.glsl": "product",
            "tests/Project/Extract.targets": "test",
            "tests/Project/Test.cs": "test",
            "tools/test-mpv.py": "test",
            ".claude/skills/x/scripts/test_control.py": "test",
            ".claude/skills/x/scripts/control.ps1": "tool",
            "tools/publish.ps1": "tool",
            "Directory.Build.props": "tool",
            "src/Momoka.Shell/Strings/en-US/Resources.resw": None,
            "assets/mpv-runtime/vulkan-1.dll": None,
            "docs/record.md": None,
        }
        probes = size.exclusions(br'<Project><ItemGroup><Compile Remove="Views\Read.cs"/></ItemGroup></Project>', names)
        self.assertEqual({p: size.role(p, probes) for p in names}, names)

    def test_probe_manifest_cannot_silently_change_the_count(self):
        path = "src/Momoka.Shell/Shared.cs"
        for value in ["Missing.cs", "../Momoka.Core/Shared.cs", "*.cs", "Shared.cs;Other.cs", "Shared.xaml"]:
            with self.subTest(value=value), self.assertRaises(ValueError):
                size.exclusions(f'<Project><Compile Remove="{value}"/></Project>'.encode(), {path})
        with self.assertRaises(ValueError):
            size.exclusions(b'<Project/>', {path})
        with self.assertRaises(ValueError):
            size.exclusions(b'<Project><Compile Remove="Shared.cs"/><Compile Remove="Shared.cs"/></Project>', {path})

    def test_count_keeps_unterminated_lines_and_ignores_standalone_notes(self):
        self.assertEqual((4, 2), size.lines(".cs", b"// note\n\nclass A {}\nclass B {}"))
        self.assertEqual((3, 2), size.lines(".xaml", b"<Page><!--\nnote\n--></Page>\n"))
        self.assertEqual((2, 1), size.lines(".lua", b"-- note\nreturn 1\n"))
        self.assertEqual((3, 2), size.lines(".hook", b"// note\n//!HOOK MAIN\nfloat x;"))
        self.assertEqual((0, 0), size.lines(".cs", b""))

    def test_bad_revision_fails_instead_of_falling_back_to_worktree(self):
        result = subprocess.run([sys.executable, str(ROOT / "tools/source_size.py"), "--", "--help"],
                                cwd=ROOT, capture_output=True)
        self.assertNotEqual(0, result.returncode)
        self.assertEqual(b"", result.stdout)

    def test_committed_tree_totals_equal_independent_per_file_counts(self):
        report = size.inventory("HEAD")
        files = report["files"]
        self.assertEqual("product", files["src/Momoka.Shell/ProbeEntry.Disabled.cs"]["role"])
        self.assertEqual("probe", files["src/Momoka.Shell/ProbeEntry.cs"]["role"])
        for role, totals in report["totals"].items():
            rows = [row for row in files.values() if row["role"] == role]
            self.assertGreater(len(rows), 0)
            self.assertEqual(len(rows), totals["files"])
            for key in ("physical", "active"):
                self.assertEqual(sum(row[key] for row in rows), totals[key])
        path = "src/Momoka.Shell/Views/DetailPage.xaml"
        expected = size.git("show", report["commit"] + ":" + path).count(b"\n")
        self.assertEqual(expected, files[path]["physical"])


if __name__ == "__main__":
    unittest.main(verbosity=2)
