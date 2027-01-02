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

    def test_reduction_report_reconciles_the_checkpoint_and_each_round(self):
        import re
        report = (ROOT / "docs/产品精简实验.md").read_text(encoding="utf-8")
        self.assertIn("py tools/source_size.py bc3fea049e98ef4936fd2289c4dba2ee6b93138b --files", report)
        self.assertIn("py tools/source_size.py HEAD --files", report)
        self.assertIn("codex/halve-momoka-jan", report)
        volumes = [ROOT / "PROGRESS.md", *ROOT.glob("docs/archive/progress/PROGRESS-*.md")]
        progress = "\n".join(file.read_text(encoding="utf-8") for file in volumes)
        self.assertIn("产品精简实验.md", progress)
        self.assertIn("788a/Momoka", progress)
        for label in ("产品", "测试", "探针", "工具"):
            self.assertRegex(report, rf"(?m)^\| {label} \| (?:\d+ \| ){{3}}\d+ \|$")
        original, final = map(int, re.search(r"\| 产品 \| (\d+) \| \d+ \| (\d+) \|", report).groups())
        rows = re.findall(r"(?m)^\| (\d+) `([0-9a-f]{8})` \| ([-+]?\d+) \|", report)
        self.assertEqual(list(range(1, 25)), [int(number) for number, _, _ in rows])
        self.assertEqual(24, len({commit for _, commit, _ in rows}))
        self.assertEqual(final, original + sum(int(net) for _, _, net in rows))
        self.assertIn(f"至少减去 {(original + 1) // 2:,} 行", report)
        self.assertIn(f"净减 {original - final} 行", report)
        self.assertIn("原生版仅 123/124", report)
        self.assertIn("侧栏 200/200、详情图片 152/152", report)
        self.assertIn("独立朴素参照核对 84 组输入", report)

    def test_followup_rounds_keep_separate_scope_and_unresolved_results(self):
        import re
        report = (ROOT / "docs/产品精简实验.md").read_text(encoding="utf-8")
        chapter = report.split("## 第 25 至 32 轮对账\n", 1)[1].split("\n## ", 1)[0]
        rows = re.findall(r"(?m)^\| (\d+) \| `([0-9a-f]{8})` \| ([-+]?\d+) \|", chapter)
        self.assertEqual(list(range(25, 33)), [int(number) for number, _, _ in rows])
        self.assertEqual(8, len({commit for _, commit, _ in rows}))
        original, earlier = map(int, re.search(r"\| 产品 \| (\d+) \| \d+ \| (\d+) \|", report).groups())
        for label in ("产品", "测试", "探针", "工具"):
            self.assertRegex(chapter, rf"(?m)^\| {label} \| \d+ \| \d+ \|$")
        current = int(re.search(r"\| 产品 \| (\d+) \|", chapter)[1])
        self.assertEqual(current, earlier + sum(int(net) for _, _, net in rows))
        self.assertIn(f"累计净减 {original - current} 行", chapter)
        self.assertIn(f"还差 {current - original // 2:,} 行", chapter)
        for evidence in ("86/87", "8/8", "首次未命中原因未证实", "49 次合计", "未计为清理完成"):
            self.assertIn(evidence, chapter)

    def test_local_merge_counts_include_all_followup_rounds_without_counting_sync(self):
        import re
        report = (ROOT / "docs/产品精简实验.md").read_text(encoding="utf-8")
        previous, chapter = report.split("## 第 33 至 35 轮与本地合并\n")
        chapter = chapter.split("\n## ", 1)[0]
        earlier = int(re.search(r"\| 产品 \| (\d+) \|", previous.split("## 第 25 至 32 轮对账")[1])[1])
        rounds = re.findall(r"(?m)^\| (\d+) \| `([0-9a-f]{8})` \| ([-+]?\d+) \|", chapter)
        self.assertEqual([33, 34, 35], [int(number) for number, _, _ in rounds])
        self.assertEqual(3, len({commit for _, commit, _ in rounds}))
        totals = re.findall(r"(?m)^\| (产品|测试|探针|工具) \| (\d+) \| (\d+) \| (\d+) \| (\d+) \|$", chapter)
        self.assertEqual(["产品", "测试", "探针", "工具"], [row[0] for row in totals])
        original, _, final, _ = map(int, totals[0][1:])
        self.assertEqual(earlier + sum(int(net) for _, _, net in rounds), final)
        self.assertIn(f"累计净减 {original - final:,} 行", chapter)
        self.assertIn(f"还差 {final - original // 2:,} 行", chapter)
        for evidence in ("23/24", "68/73", "66/70", "8/9", "没有整合实屏验收", "master-76bdfca2.json"):
            self.assertIn(evidence, chapter)
        volumes = [ROOT / "PROGRESS.md", *ROOT.glob("docs/archive/progress/PROGRESS-*.md")]
        progress = "\n".join(file.read_text(encoding="utf-8") for file in volumes)
        self.assertIn("`76bdfca2` 已合入本地 master", progress)
        self.assertIn(f"从 {original:,} 降至 {final:,}", progress)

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
            "tools/verification/control.ps1": "tool",
            "tools/offline-verification/test_verify.py": "test",
            "tools/audio-output/test-probe-audio-native.py": "test",
            "tools/upstream-sync/check_upstream.py": "tool",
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
