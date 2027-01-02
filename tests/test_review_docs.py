"""Content regressions and negative checks; no service calls or real account data."""
import importlib.util
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("review_docs", ROOT / "tools/check-review-docs.py")
docs = importlib.util.module_from_spec(spec)
spec.loader.exec_module(docs)


class ReviewDocsTests(unittest.TestCase):
    def test_current_documents(self):
        for finding, passed in docs.check(ROOT).items():
            with self.subTest(finding=finding):
                self.assertTrue(passed, finding)

    def copy_inputs(self, root):
        for name in docs.FILES:
            target = root / name
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(ROOT / name, target)

    def run_checker(self, root):
        return subprocess.run([sys.executable, str(ROOT / "tools/check-review-docs.py"),
                               "--root", str(root)], capture_output=True, text=True, check=False)

    def test_anonymous_checkout_needs_no_machine_history(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.copy_inputs(root)
            self.assertFalse((root / ".qoder").exists())
            result = self.run_checker(root)
            self.assertEqual(0, result.returncode, result.stdout + result.stderr)

    def test_missing_required_document_is_controlled_failure(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.copy_inputs(root)
            (root / "README.md").unlink()
            result = self.run_checker(root)
            self.assertEqual(1, result.returncode)
            self.assertIn("Documentation input rejected: FileNotFoundError", result.stdout)
            self.assertEqual("", result.stderr)

    def mutate(self, path, old, new, finding):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.copy_inputs(root)
            # The referenced playback guide is already one of the exact fixture inputs.
            target = root / path
            content = target.read_text(encoding="utf-8")
            self.assertIn(old, content)
            target.write_text(content.replace(old, new), encoding="utf-8", newline="\n")
            self.assertFalse(docs.check(root)[finding])

    def test_retired_local_library_claim(self):
        self.mutate(docs.README_EN, "## Features", "## Features\n\n- **Local libraries:** Browse local files.", "R13-001")

    def test_local_library_retirement_link(self):
        self.mutate(docs.README_EN, f"]({docs.LOCAL_MEDIA_NOTES})", "](docs/missing.md)", "R13-001")

    def test_music_limit_matches_playback_chain(self):
        self.mutate(docs.AUDIO_GUIDE, "#volume-and-audio-devices", "#missing", "R13-004")
        self.mutate(docs.MPV_PITFALLS, "`volume-max=100`", "`volume-max=130`", "R13-004")
        self.mutate(docs.MPV_PITFALLS, "`AudioSettings.MaxVolume` = 130", "`AudioSettings.MaxVolume` = 100", "R13-004")
        self.mutate(docs.AUDIO_SETTINGS, "MusicVolumeMaximum = 100", "MusicVolumeMaximum = 130", "R13-004")

    def test_external_data_disclosure(self):
        self.mutate("PRIVACY.md", "Translation", "REDACTED", "R18-001")

    def test_plex_privacy_disclosure_in_each_language(self):
        for absent in ("播放列表或合集", "playlists or collections"):
            with self.subTest(absent=absent):
                self.mutate("PRIVACY.md", absent, "[omitted]", "Plex privacy disclosure")

    def test_plex_socket_owner_link(self):
        self.mutate(docs.PLEX_TRANSPORT, f"](../../../../{docs.PLEX_REALTIME})",
                    "](../README.md)", "Plex WebSocket ownership")

    def test_shared_folder_deletion(self):
        self.mutate("PRIVACY.md", "shared folder", "folder", "R18-002")

    def test_private_address_rejected_without_echo(self):
        self.mutate("PROGRESS.md", "#", "# https://192.168.2.5:8096/Items/fixture", "R18-003")

    def test_historical_webhook_credential_rejected(self):
        self.mutate("PROGRESS.md", "#", "# https://fixture.invalid/webhook?api_key=fixture-secret", "R18-003")

    def test_archived_progress_private_address_rejected(self):
        self.assertTrue(docs.PROGRESS_ARCHIVE)
        self.mutate(docs.PROGRESS_ARCHIVE[0], "#", "# https://192.168.2.5:8096/Items/fixture", "R18-003")

    def test_realtime_token_in_query(self):
        self.mutate("docs/开发与验证.md", "Handshake", "`api_key` 与 `deviceId` 进查询串", "R18-004")

    def test_retired_credentials(self):
        self.mutate(docs.ENDPOINT, "未过期缓存可继续用", "用户可改用自定义凭据", "R18-005")

    def test_search_navigation_exception(self):
        self.mutate("docs/MoviePilot订阅.md", "五个来源始终显示", "来源隐藏", "R18-006")

    def test_search_navigation_disabled(self):
        self.mutate("docs/MoviePilot订阅.md", "关闭 MoviePilot 时隐藏来源分段栏并回到媒体库", "关闭后仍显示所有来源", "R18-006")

    def test_search_navigation_disconnected(self):
        self.mutate("docs/MoviePilot订阅.md", "未连接或断线时保留选中项，不自动改选", "断线后自动改选", "R18-006")

    def test_plex_fnnas_scope(self):
        self.mutate("docs/Plex支持.md", "# Plex\n", "# Plex\n\n与飞牛影视同样待遇。\n", "R18-007")

    def test_fnnas_management_is_current(self):
        self.mutate(docs.FNNAS_ENDPOINTS, "对应服务端路由见", "随原生管理页退役，原路由见",
                    "fnOS management endpoints")

    def test_fnnas_multi_server_entries(self):
        self.mutate(docs.FNNAS_GUIDE, "每台飞牛一个可折叠组，默认收起", "两组一起收起", "fnOS multi-server settings")

    def test_mpv_manuals_match_the_approved_revision(self):
        version = "mpv v0.43.0-400-g1234abc"
        payload = json.dumps({"native": [{"path": "libmpv-2.dll", "version": version}]})
        sha = "1234abc" + "0" * 33
        upstream = f"https://github.com/mpv-player/mpv/tree/{sha}"
        urls = [f"https://github.com/mpv-player/mpv/blob/{sha}/DOCS/man/{page}.rst" for page in ("options", "vf")]
        sources = "\n".join([version, *urls])
        self.assertTrue(docs.video_sources_match_payload(sources, payload, upstream))
        for url in urls:
            with self.subTest(url=url):
                stale = sources.replace(url, url.replace(sha, "1" * 40))
                self.assertFalse(docs.video_sources_match_payload(stale, payload, upstream))
        self.assertFalse(docs.video_sources_match_payload("\n".join([version, urls[0]]), payload, upstream))
        self.assertFalse(docs.video_sources_match_payload(sources, payload, upstream.replace(sha, "1" * 40)))

    def test_moviepilot_subscription_rejection(self):
        self.mutate(docs.MOVIEPILOT_SEARCH, "显示客户端生成的提示", "让服务器自己的拒绝话术上屏",
                    "MoviePilot subscription rejection")
        self.mutate(docs.MOVIEPILOT_SERVICE, "由客户端根据 HTTP 状态或业务拒绝回执生成",
                    "由客户端优先带上服务器自己的话", "MoviePilot subscription rejection")

    def test_winui_shell_guide_omits_gallery_source_references(self):
        finding = "WinUI shell guide omits Gallery source references"
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.copy_inputs(root)
            retired = root / docs.GALLERY_ROUTES
            retired.parent.mkdir(parents=True, exist_ok=True)
            retired.write_text("# Retired Gallery source map\n", encoding="utf-8", newline="\n")
            self.assertFalse(docs.check(root)[finding])
        self.mutate(docs.WINUI_GUIDE, "as needed", "before any change", finding)
        self.mutate(docs.WINUI_GUIDE, "official Microsoft Learn guidance",
                    "official guidance with Gallery source as a reference", finding)
        self.mutate(docs.WINUI_MATERIALS, "winui-app` skill.",
                    "winui-app` skill and the [source map](gallery-source-map.md).", finding)
        self.mutate(docs.WINUI_FEATURES, "detailed guide](materials.md).",
                    "detailed guide](materials.md); see [source routes](gallery-source-map.md).", finding)
        self.mutate(docs.WINUI_VALIDATION, "Source / package metadata",
                    "Source / fixed Gallery commit / package metadata", finding)

    def test_whole_series_playback(self):
        self.mutate(docs.PLAYBACK, "whole-series", "one-season", "R18-008")

    def test_view_coverage(self):
        self.mutate("docs/开发与验证.md", "Emby 的七种视图", "所有九种视图", "R18-009")
        self.mutate(docs.DANMAKU_GUIDE, "拆成四张卡", "拆成三张卡", "R18-009")
        self.mutate(docs.VERIFICATION, "# Momoka", "all nine library views", "R18-009")
        self.mutate(docs.DANDAN, "# Momoka", "**三张卡**", "R18-009")

    def test_jellyfin_media_segment_evidence(self):
        self.mutate(docs.JELLYFIN_ENDPOINTS, "MediaSegmentDto", "unrecorded DTO", "Jellyfin media-segment source evidence")
        self.mutate(docs.JELLYFIN_ENDPOINTS, "`Commercial`", "", "Jellyfin media-segment source evidence")

    def test_fnnas_management_bundle_evidence(self):
        self.mutate(docs.FNNAS_TRANSPORT, "b3eacd33433b31b5252351032c9b3e7a-DRui1aGd.js",
                    "unrecorded.js", "fnOS management bundle evidence")

    def test_winui_detail_material_decision(self):
        self.mutate(docs.WINUI_MATERIALS, "2026-11-28", "undated", "WinUI detail material decision")
        self.mutate(docs.WINUI_MATERIALS, "semi-transparent overlay", "Acrylic", "WinUI detail material decision")

    def test_emby_sdk_version_evidence(self):
        self.mutate(docs.EMBY_SDK, "4.10.1.0 Release", "unrecorded", "Emby SDK version evidence")
        self.mutate(docs.EMBY_SDK, "2026-11-02", "undated", "Emby SDK version evidence")

    def test_emby_menu_conversion_contract(self):
        for path, required in (
            (docs.EMBY_MENU, "更多」菜单不再显示「连播」"),
            (docs.EMBY_MENU, "UserData.Played"),
            (docs.EMBY_MENU, "断点不增加第二行"),
            (docs.EMBY_MENU, "当前继续观看容器"),
            (docs.EMBY_MENU, "只有相邻非空组之间显示一条分隔线"),
            (docs.EMBY_MENU, "不是全局删除五项"),
            (docs.EMBY_MENU, "gotoItem:true"),
            (docs.EMBY_MENU, "isGetInfoVisible"),
            (docs.EMBY_GUIDE, "未知、缺字段和 `false` 都拒绝"),
            (docs.EMBY_ENDPOINTS, "缺失或超时正文不能触发重复创建"),
            (docs.BACKEND_MATRIX, "Emby封面菜单.md#9-当前菜单与转换边界2026-12-30"),
            (docs.BACKEND_MATRIX, "退出多选后重新核对入口"),
            ("PRIVACY.md", "**Emby background media conversion.**"),
            ("PRIVACY.md", "不能撤销任务"),
            ("PRIVACY.md", "更多菜单不再提供此开关"),
            ("PRIVACY.md", "More menus no longer contain the switch"),
        ):
            with self.subTest(path=path, required=required):
                self.mutate(path, required, "[omitted]", "Emby menu and conversion documentation")

    def test_emby_menu_rejects_retired_autoplay_controls(self):
        for retired in ("有「从头开始」时紧随其后", "行末右侧显示勾", "详情页与卡片共用普通菜单行"):
            with self.subTest(retired=retired):
                current = "更多」菜单不再显示「连播」"
                self.mutate(docs.EMBY_MENU, current, current + "\n" + retired,
                            "Emby menu and conversion documentation")

    def test_emby_sdk_license_boundary(self):
        self.mutate(docs.EMBY_SDK, "不要复制或引入 SDK 代码", "允许复制", "Emby SDK license boundary")
        self.mutate(docs.EMBY_SDK, "Momoka 自身授权", "本项目按 MIT 分发；Momoka 自身授权", "Emby SDK license boundary")

    def test_non_overlapping_player_chapters_remain_eligible(self):
        self.mutate(docs.SKIP_MARKERS, "Non-overlapping chapters still fill gaps",
                    "Player chapters fill only the kinds the server did not provide", "non-overlapping player chapters remain eligible")

    def test_reference_link_target(self):
        self.mutate(docs.FNNAS_TRANSPORT, "../../playback/README.md", "../playback/README.md", "R18-010")

    def test_playback_subdomain_reference_entries(self):
        self.mutate(docs.AUDIO_GUIDE, "](../../开发与验证.md#音频输出离线验证)",
                    "](../../开发与验证.md#missing)", "R18-011 playback subdomain reference entries")
        self.mutate(docs.AUDIO_GUIDE, "](../../../tools/audio-output/probe-audio-native.py)",
                    "](scripts/missing.py)", "R18-011 playback subdomain reference entries")
        self.mutate(docs.AUDIO_GUIDE, "](../../../tools/audio-output/test-probe-audio-native.py)",
                    "](scripts/missing.py)", "R18-011 playback subdomain reference entries")
        self.mutate(docs.SUBTITLES_GUIDE, "](references/test-matrix.md",
                    "](references/missing.md", "R18-011 playback subdomain reference entries")
        self.mutate(docs.VIDEO_GUIDE, "](references/sources.md)",
                    "](references/missing.md)", "R18-011 playback subdomain reference entries")
        self.mutate(docs.SHADER_GUIDE, "](../../../assets/shaders/README.md)",
                    "](../../../assets/shaders/missing.md)", "R18-011 playback subdomain reference entries")


if __name__ == "__main__":
    unittest.main()
