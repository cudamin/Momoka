"""Offline unit tests for the upstream sync guide and check_upstream.py.

Run:
  py -B -X utf8 tools/upstream-sync/test_check_upstream.py -v
"""
from __future__ import annotations

import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

SCRIPT_DIR = Path(__file__).resolve().parent
REPO_ROOT = SCRIPT_DIR.parents[1]

if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

import check_upstream as cu  # noqa: E402


class UpstreamSyncUnitTests(unittest.TestCase):
    @patch.object(cu.shutil, "which", return_value=None)
    def test_real_baseline_doctor_passes(self, _which) -> None:
        rc = cu.main(["doctor"])
        self.assertEqual(rc, 0)

    @patch.object(cu.shutil, "which", return_value=None)
    def test_doctor_rejects_missing_service_or_broken_doc(self, _which) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            broken = cu.load_baseline(cu.DEFAULT_BASELINE)
            del broken["services"]["plex"]
            broken_file = tmp_path / "baseline.json"
            cu.save_baseline(broken_file, broken)
            rc = cu.main(["doctor", "--baseline", str(broken_file), "--repo-root", str(REPO_ROOT)])
            self.assertEqual(rc, 1)

            legacy = cu.load_baseline(cu.DEFAULT_BASELINE)
            legacy["schema_version"] = 1
            cu.save_baseline(broken_file, legacy)
            self.assertEqual(cu.main(["doctor", "--baseline", str(broken_file)]), 1)

            for field in ("momoka_doc", "momoka_guide"):
                with self.subTest(field=field):
                    broken = cu.load_baseline(cu.DEFAULT_BASELINE)
                    broken["services"]["emby"][field] = "docs/不存在的文件.md"
                    cu.save_baseline(broken_file, broken)
                    self.assertEqual(cu.main(["doctor", "--baseline", str(broken_file)]), 1)

    def test_version_comparison_and_prerelease_detection(self) -> None:
        self.assertTrue(cu.is_newer_version("v3.3.6", "v3.2.17"))
        self.assertFalse(cu.is_newer_version("v3.2.17", "v3.2.17"))
        self.assertFalse(cu.is_newer_version("4.10.1.0", "4.10.1.0"))
        self.assertTrue(cu.is_newer_version("4.11.0.22", "4.10.1.0"))
        self.assertTrue(cu.is_newer_version("12.4", "12.2.0"))
        self.assertTrue(cu.is_newer_version("1.43.6.11212-fa660d0cd", "1.42.0.1000"))

        self.assertTrue(cu.is_prerelease_tag("4.11.0.26-beta"))
        self.assertTrue(cu.is_prerelease_tag("v12.5.0-rc1"))
        self.assertFalse(cu.is_prerelease_tag("4.11.0.22"))
        self.assertFalse(cu.is_prerelease_tag("v3.3.6"))

    def test_screening_policy_boundaries(self) -> None:
        # MoviePilot: existing feature -> in_scope, large excluded -> excluded_no_new_features, ambiguous -> needs_user_decision
        self.assertEqual(cu.classify_change("moviepilot", "修复订阅日历跨月分页字段")[0], "in_scope")
        self.assertEqual(cu.classify_change("moviepilot", "新增工作流节点编排与插件市场卡片")[0], "excluded_no_new_features")
        self.assertEqual(cu.classify_change("moviepilot", "调整全局外观圆角样式")[0], "needs_user_decision")

        # Emby / Jellyfin / fnnas-media / Plex: transcoding -> excluded_transcoding
        for svc in ("emby", "jellyfin", "fnnas-media", "plex"):
            with self.subTest(service=svc):
                self.assertEqual(cu.classify_change(svc, "Improve NVENC hardware acceleration transcoding pipeline")[0], "excluded_transcoding")
                self.assertEqual(cu.classify_change(svc, "Fix OpenAPI authentication token header handling")[0], "in_scope")

        # FnNas Music: no new features, compatibility only
        self.assertEqual(cu.classify_change("fnnas-music", "新增 OAuth 登录与物理目录漫游")[0], "excluded_no_new_features")
        self.assertEqual(cu.classify_change("fnnas-music", "修复 authx 签名与 lyric 接口兼容问题")[0], "in_scope")

    def test_offline_check_end_to_end_and_prerelease_filtering(self) -> None:
        fixture = {
            "github": {
                "jxxghp/MoviePilot": [
                    {
                        "tag": "v3.3.6",
                        "title": "v3.3.6",
                        "published_at": "2026-12-17T07:00:00Z",
                        "url": "https://github.com/jxxghp/MoviePilot/releases/tag/v3.3.6",
                        "prerelease": False,
                        "body": "- 修复订阅活动接口分页参数\n- 新增工作流可视化编排\n- 调整首页卡片默认密度",
                        "channel": "fixture",
                    },
                    {
                        "tag": "v3.2.17",
                        "title": "v3.2.17",
                        "published_at": "2026-11-30T00:00:00Z",
                        "url": "https://github.com/jxxghp/MoviePilot/releases/tag/v3.2.17",
                        "prerelease": False,
                        "body": "- 旧版本不应再次列出",
                        "channel": "fixture",
                    },
                ],
                "jxxghp/MoviePilot-Frontend": [],
                "MediaBrowser/Emby.Releases": [
                    {
                        "tag": "4.11.0.26-beta",
                        "title": "4.11.0.26-beta",
                        "published_at": "2026-12-16T01:00:00Z",
                        "url": "https://github.com/MediaBrowser/Emby.Releases/releases/tag/4.11.0.26",
                        "prerelease": True,
                        "body": "- Beta only change",
                        "channel": "fixture",
                    },
                    {
                        "tag": "4.11.0.22",
                        "title": "4.11.0.22",
                        "published_at": "2026-11-30T06:00:00Z",
                        "url": "https://github.com/MediaBrowser/Emby.Releases/releases/tag/4.11.0.22",
                        "prerelease": False,
                        "body": "- Fix FFmpeg hardware transcoding crash\n- Fix WebSocket LibraryChanged notification",
                        "channel": "fixture",
                    },
                ],
                "jellyfin/jellyfin": [
                    {
                        "tag": "v12.4",
                        "title": "12.4",
                        "published_at": "2026-10-26T21:00:00Z",
                        "url": "https://github.com/jellyfin/jellyfin/releases/tag/v12.4",
                        "prerelease": False,
                        "body": "- Update HLS transcoding defaults\n- Fix API route regression in UserViews",
                        "channel": "fixture",
                    }
                ],
                "jellyfin/jellyfin-web": [],
            },
            "plex": {
                "latest_version": "1.43.6.11212-fa660d0cd",
                "published_at": "2026-12-10T00:00:00Z",
                "url": "https://plex.tv/api/downloads/5.json",
                "channel": "fixture",
                "change_lines": [
                    "[Fixed] Hardware transcoding regression on Windows",
                    "[Fixed] Metadata API token validation issue",
                ],
            },
        }

        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            fixture_path = tmp_path / "fixture.json"
            fixture_path.write_text(json.dumps(fixture, ensure_ascii=False), encoding="utf-8")
            out_dir = tmp_path / "out"

            # Historical releases must be compared to the same starting versions on every run.
            baseline_path = tmp_path / "baseline.json"
            baseline = cu.load_baseline(cu.DEFAULT_BASELINE)
            for service, version in {
                "moviepilot": "v3.2.17",
                "emby": "4.10.1.0",
                "jellyfin": "12.2.0",
                "plex": "web 4.163.0",
            }.items():
                baseline["services"][service]["adapted_version"] = version
            cu.save_baseline(baseline_path, baseline)
            rc = cu.main(["check", "--baseline", str(baseline_path), "--offline-fixture", str(fixture_path), "--out", str(out_dir)])
            self.assertEqual(rc, 0)

            report = json.loads((out_dir / "report.json").read_text(encoding="utf-8"))
            checklist = (out_dir / "screening-checklist.md").read_text(encoding="utf-8")

            by_id = {s["service_id"]: s for s in report["services"]}
            self.assertEqual(set(by_id.keys()), set(cu.REQUIRED_SERVICES))

            # Emby skipped beta and picked 4.11.0.22
            self.assertEqual(by_id["emby"]["latest_version"], "4.11.0.22")
            emby_verdicts = {c["verdict"] for c in by_id["emby"]["screened_changes"]}
            self.assertIn("excluded_transcoding", emby_verdicts)
            self.assertIn("in_scope", emby_verdicts)

            # MoviePilot stopped before baseline v3.2.17
            self.assertEqual(by_id["moviepilot"]["adapted_version"], "v3.2.17")
            self.assertEqual([r["tag"] for r in by_id["moviepilot"]["releases"]], ["v3.3.6"])
            mp_verdicts = {c["verdict"] for c in by_id["moviepilot"]["screened_changes"]}
            self.assertEqual(mp_verdicts, {"in_scope", "excluded_no_new_features", "needs_user_decision"})
            self.assertNotIn("旧版本不应再次列出", checklist)

            # Plex baseline is "web 4.163.0" (not PMS 1.x), so PMS 1.43.x must still surface as update_available
            self.assertEqual(by_id["plex"]["status"], "update_available")
            plex_verdicts = {c["verdict"] for c in by_id["plex"]["screened_changes"]}
            self.assertEqual(plex_verdicts, {"excluded_transcoding", "in_scope"})

            # FnNas services default to needs_live_capture when no live URL provided
            self.assertEqual(by_id["fnnas-media"]["status"], "needs_live_capture")
            self.assertEqual(by_id["fnnas-music"]["status"], "needs_live_capture")
            self.assertIn("needs_user_decision", checklist)
            self.assertIn("needs_live_capture", checklist)

    def test_update_baseline_atomic_write(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            copy_path = tmp_path / "baseline.json"
            cu.save_baseline(copy_path, cu.load_baseline(cu.DEFAULT_BASELINE))

            rc = cu.main(
                [
                    "update-baseline",
                    "--baseline",
                    str(copy_path),
                    "--service",
                    "moviepilot",
                    "--version",
                    "v3.3.6",
                    "--upstream-ref",
                    "tag v3.3.6",
                    "--date",
                    "2026-12-17",
                    "--notes",
                    "测试更新",
                ]
            )
            self.assertEqual(rc, 0)
            updated = cu.load_baseline(copy_path)
            self.assertEqual(updated["services"]["moviepilot"]["adapted_version"], "v3.3.6")
            self.assertEqual(updated["services"]["moviepilot"]["adapted_ref"], "tag v3.3.6")
            self.assertEqual(updated["services"]["moviepilot"]["adapted_date"], "2026-12-17")
            self.assertEqual(updated["updated_at"], "2026-12-17")

    def test_update_only_selected_services_and_reject_empty_version(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "baseline.json"
            expected = cu.load_baseline(cu.DEFAULT_BASELINE)
            expected["services"]["moviepilot"]["adapted_version"] = "v3.2.17"
            expected["services"]["fnnas-media"]["adapted_version"] = "web 0.9.8 / mediasrv 0.8.45"
            cu.save_baseline(path, expected)
            for service, version in (("moviepilot", "v3.3.8"), ("fnnas-media", "web 0.9.9 / mediasrv 0.8.46")):
                with self.subTest(service=service):
                    args = ["update-baseline", "--baseline", str(path), "--service", service, "--version"]
                    before = path.read_bytes()
                    self.assertEqual(cu.main([*args, "  "]), 2)
                    self.assertEqual(path.read_bytes(), before)
                    notes = expected["services"][service]["notes"] + " 仅核对已确认的兼容项。"
                    self.assertEqual(cu.main([*args, version, "--upstream-ref", version,
                                              "--notes", notes, "--date", "2026-12-23"]), 0)
                    expected["updated_at"] = "2026-12-23"
                    expected["services"][service].update(adapted_version=version, adapted_ref=version,
                                                         adapted_date="2026-12-23", notes=notes)
                    self.assertEqual(cu.load_baseline(path), expected)

    def test_guide_references_current_tool_and_baseline(self) -> None:
        guide_text = (REPO_ROOT / "docs/guides/upstream-sync/README.md").read_text(encoding="utf-8")
        self.assertIn("tools/upstream-sync/check_upstream.py doctor", guide_text)
        self.assertIn(cu.DEFAULT_BASELINE.relative_to(REPO_ROOT).as_posix(), guide_text)
        self.assertIn("references/service-rules.md", guide_text)
        for heading in ("## Baseline", "## Doctor", "## Check & Screen", "## Capture", "## Adapt", "## Evidence & Baseline Update", "## Helpers"):
            with self.subTest(heading=heading):
                self.assertIn(heading, guide_text)


if __name__ == "__main__":
    unittest.main()
