"""Offline checks for the full-review documentation fixes; never reads user data."""
from __future__ import annotations

import argparse
import ipaddress
import json
from pathlib import Path
import re

DANMAKU_GUIDE = "docs/弹幕与快捷键.md"
DANDAN = ".claude/skills/momoka-danmaku/SKILL.md"
ENDPOINT = ".claude/skills/momoka-danmaku/references/credential-endpoint.md"
PROTOCOL = ".claude/skills/momoka-danmaku/references/protocol.md"
PLAYBACK = ".claude/skills/momoka-playback/SKILL.md"
VERIFICATION = ".claude/skills/momoka-verification/SKILL.md"
FNNAS_TRANSPORT = ".claude/skills/momoka-fnnas-media-api/references/http-and-auth.md"
IMAGE_PERFORMANCE = "tests/Momoka.ImagePerformanceTests/README.md"
PAGE_CONTRACT = "tests/Momoka.PageContractTests/README.md"
README_EN = "README_EN.md"
LOCAL_MEDIA_NOTES = "docs/本机整理.md"
AUDIO_SKILL = ".claude/skills/momoka-audio-output/SKILL.md"
AUDIO_SETTINGS = "src/Momoka.Core/Configuration/AppSettings.cs"
PLAYBACK_PLANNER = "src/Momoka.Core/Playback/PlaybackPlanner.cs"
MPV_OPTIONS = "src/Momoka.Core/Mpv/MpvOutputOptions.cs"
SUBTITLES_SKILL = ".claude/skills/momoka-subtitles/SKILL.md"
VIDEO_SKILL = ".claude/skills/momoka-video-output/SKILL.md"
SHADER_SKILL = ".claude/skills/mpv-shader-quality/SKILL.md"
PLEX_TRANSPORT = ".claude/skills/momoka-plex-api/references/http-and-auth.md"
PLEX_REALTIME = "src/Momoka.Core/Emby/EmbyRealtimeConnection.cs"
MOVIEPILOT_SEARCH = ".claude/skills/momoka-moviepilot/references/search-identity.md"
MOVIEPILOT_SERVICE = "src/Momoka.Core/MoviePilot/MoviePilotService.cs"
FNNAS_SKILL = ".claude/skills/momoka-fnnas-media-api/SKILL.md"
FNNAS_ENDPOINTS = ".claude/skills/momoka-fnnas-media-api/references/endpoints.md"
FNNAS_MANAGEMENT = "src/Momoka.Core/FnNas/FnNasClient.Management.cs"
FNNAS_SUPPORT = "docs/飞牛影视.md"
MPV_PITFALLS = ".claude/skills/momoka-playback/references/mpv-pitfalls.md"
JELLYFIN_ENDPOINTS = ".claude/skills/momoka-jellyfin-api/references/endpoints.md"
EMBY_SDK = ".claude/skills/momoka-emby-api/references/official-sdk.md"
EMBY_MENU = "docs/Emby封面菜单.md"
EMBY_ENDPOINTS = ".claude/skills/momoka-emby-api/references/endpoints.md"
EMBY_SKILL = ".claude/skills/momoka-emby-api/SKILL.md"
BACKEND_MATRIX = "docs/后端能力矩阵.md"
SKIP_MARKERS = ".claude/skills/momoka-playback/references/skip-markers.md"
VIDEO_SOURCES = ".claude/skills/momoka-video-output/references/sources.md"
MPV_PAYLOAD = "assets/mpv-runtime/approved-payload.json"
MPV_NOTICE = "assets/mpv-runtime/NOTICE.txt"
GALLERY_ROUTES = ".claude/skills/momoka-winui-shell/references/gallery-source-map.md"
WINUI_SKILL = ".claude/skills/momoka-winui-shell/SKILL.md"
WINUI_MATERIALS = ".claude/skills/momoka-winui-shell/references/materials.md"
WINUI_FEATURES = ".claude/skills/momoka-winui-shell/references/winui-features.md"
WINUI_VALIDATION = ".claude/skills/momoka-verification/references/winui-validation.md"
PROGRESS_ARCHIVE_DIR = "docs/archive/progress"
PROGRESS_ARCHIVE = tuple(
    f"{PROGRESS_ARCHIVE_DIR}/{path.name}"
    for path in sorted((Path(__file__).resolve().parent.parent / PROGRESS_ARCHIVE_DIR).glob("PROGRESS-*.md"))
)

FILES = (
    "PRIVACY.md", "README.md",
    "docs/开发与验证.md", "docs/MoviePilot订阅.md", "docs/Plex支持.md",
    DANMAKU_GUIDE, DANDAN, ENDPOINT, PROTOCOL, PLAYBACK, VERIFICATION, FNNAS_TRANSPORT,
    IMAGE_PERFORMANCE, PAGE_CONTRACT, "PROGRESS.md", *PROGRESS_ARCHIVE,
    README_EN, LOCAL_MEDIA_NOTES, AUDIO_SKILL, AUDIO_SETTINGS, PLAYBACK_PLANNER, MPV_OPTIONS,
    SUBTITLES_SKILL, VIDEO_SKILL, SHADER_SKILL,
    PLEX_TRANSPORT, PLEX_REALTIME, MOVIEPILOT_SEARCH, MOVIEPILOT_SERVICE,
    FNNAS_SKILL, FNNAS_ENDPOINTS, FNNAS_MANAGEMENT, FNNAS_SUPPORT,
    MPV_PITFALLS, JELLYFIN_ENDPOINTS, EMBY_SDK, EMBY_MENU, EMBY_ENDPOINTS, EMBY_SKILL, BACKEND_MATRIX, SKIP_MARKERS,
    VIDEO_SOURCES, MPV_PAYLOAD, MPV_NOTICE, WINUI_SKILL, WINUI_MATERIALS, WINUI_FEATURES, WINUI_VALIDATION,
)


def progress_text_clean(name: str, text: str) -> bool:
    """Current-month progress log and every archived monthly volume must stay free of private URLs or query tokens."""
    return not private_urls(text) and not re.search(
        r"https?://[^\s`\"]*[?&](?:api_key|token)=(?!\[redacted\]|placeholder)[^&\s`\"]+", text
    )


def private_urls(text: str) -> list[str]:
    hosts = re.findall(r"https?://(\d{1,3}(?:\.\d{1,3}){3})(?=[:/\s\"<>]|$)", text)
    ranges = tuple(ipaddress.ip_network(value) for value in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"))
    return [host for host in hosts if any(ipaddress.ip_address(host) in network for network in ranges)]


def video_sources_match_payload(sources: str, payload: str, notice: str) -> bool:
    approved = json.loads(payload)
    version = next((entry["version"] for entry in approved["native"] if entry["path"] == "libmpv-2.dll"), "")
    revision = re.search(r"-g([0-9a-f]{7,40})$", version)
    upstream = re.search(r"https://github\.com/mpv-player/mpv/tree/([0-9a-f]{40})", notice)
    if not revision or not upstream or not upstream[1].startswith(revision[1]) or version not in sources:
        return False
    refs = re.findall(r"https://github\.com/mpv-player/mpv/blob/([^/]+)/DOCS/man/(options|vf)\.rst", sources)
    return {page for _, page in refs} == {"options", "vf"} and all(
        commit == upstream[1] for commit, _ in refs
    )


def emby_menu_conversion_docs_match(texts: dict[str, str]) -> bool:
    menu_heading = "## 9. 当前菜单与转换边界（2026-12-30）"
    endpoint_heading = "## 服务器后台媒体转换（2026-12-30）"
    menu = texts[EMBY_MENU].partition(menu_heading)[2]
    endpoints = texts[EMBY_ENDPOINTS].partition(endpoint_heading)[2].split("\n## ", 1)[0]
    required = (
        (menu, ("Web 应用版本，不是服务器版本", "getCommandOptions", "dividerAfter",
                "详细信息", "从这里播放", "媒体信息", "打开所属剧集", "打开所属季",
                "不是全局删除五项", "不套用此处 Emby 条件", "getPlaylistListOptionsFn",
                "isGetInfoVisible", "showGetInfo", "Jellyfin封面菜单.md", "飞牛影视-更多菜单对照.md",
                "playAllFromHere:!item.IsFolder", "playAllFromHere:false", "gotoItem:true",
                "更多」菜单不再显示「连播」", "UserData.Played", "断点不增加第二行",
                "当前继续观看容器", "只有相邻非空组之间显示一条分隔线",
                "MoviePilot 与 AniBT", "EnableMediaConversion=true",
                "缺字段和权限尚未确认均隐藏并阻止提交", "含混合库", "Jellyfin、飞牛影视和 Plex 不显示",
                "不能撤销已经接受的任务", "当前没有真实服务器写入或转换完成的验收证据")),
        (endpoints, ("源码协议证据，不是任务写入或文件生成成功的实证", "EnableMediaConversion=true",
                     "含混合库", "GET Sync/Options", "IncludeProviders=ConvertSyncProvider", "TargetId",
                     "ProfileOptions/QualityOptions", "EnableQualityOptions", "POST Sync/Jobs", "JSON 正文",
                     "UserId", "ItemIds", "Profile/Quality/Bitrate/Container/VideoCodec/AudioCodec/UnwatchedOnly/SyncNewContent/ItemLimit",
                     "缺失或超时正文不能触发重复创建", "已接受任务须在服务器转换管理中停止或删除")),
        (texts[EMBY_SKILL], ("EnableMediaConversion=true", "未知、缺字段和 `false` 都拒绝",
                             "含混合库", "references/endpoints.md#服务器后台媒体转换2026-12-30",
                             "../../../docs/Emby封面菜单.md#9-当前菜单与转换边界2026-12-30")),
        (texts[BACKEND_MATRIX], ("EnableMediaConversion=true", "含混合库", "真实任务写入待验",
                                "不全局删除", "其他来源保留各自网页端的原生能力判断",
                                "按来源保留非空组分隔", "退出多选后重新核对入口", "空菜单隐藏",
                                "MoviePilot 与 AniBT 既有功能保留",
                                "Emby封面菜单.md#9-当前菜单与转换边界2026-12-30")),
    )
    privacy_sections = (
        ("**Emby 后台媒体转换。**", ("同一服务器", "只在内存中", "服务器保存和管理", "不能撤销任务")),
        ("**Emby background media conversion.**", ("same server", "held in memory", "stores and manages", "cannot cancel it")),
        ("**影视自动播放偏好。**", ("settings.json", "不发送网络请求", "不创建转换", "更多菜单不再提供此开关")),
        ("**Video autoplay preference.**", ("settings.json", "no network request", "no conversion",
                                                 "More menus no longer contain the switch")),
    )
    retired = ("有「从头开始」时紧随其后", "行末右侧显示勾", "详情页与卡片共用普通菜单行")
    return not any(word in menu for word in retired) and all(
        all(word in content for word in words) for content, words in required
    ) and all(
        all(word in next((line for line in texts["PRIVACY.md"].splitlines() if line.startswith(heading)), "")
            for word in words) for heading, words in privacy_sections
    )


def check(root: Path) -> dict[str, bool]:
    texts = {name: (root / name).read_text(encoding="utf-8") for name in FILES}
    privacy = texts["PRIVACY.md"]
    cn, en = privacy.split("# Momoka Privacy Policy", 1)
    dandan = texts[DANDAN]
    endpoint = texts[ENDPOINT]
    protocol = texts[PROTOCOL]
    dev = texts["docs/开发与验证.md"]
    moviepilot = texts["docs/MoviePilot订阅.md"]
    playback = texts[PLAYBACK]
    verification = texts[VERIFICATION]
    reference = root / FNNAS_TRANSPORT
    reference_text = texts[FNNAS_TRANSPORT]
    reference_links = re.findall(r"\]\(([^)]+)\)", reference_text)
    readme_en_features, _, readme_en_history = texts[README_EN].partition("## Development and verification")
    audio_skill = texts[AUDIO_SKILL]
    plex_cn = next((line for line in cn.splitlines() if "https://plex.tv/api/v2/users/signin" in line), "")
    plex_en = next((line for line in en.splitlines() if "https://plex.tv/api/v2/users/signin" in line), "")
    return {
        "Emby menu and conversion documentation": emby_menu_conversion_docs_match(texts),
        "Plex privacy disclosure": all(re.search(r"https://plex\.tv/api/v2/user\b", line) for line in (plex_cn, plex_en))
        and all(word in plex_cn for word in ("播放列表", "合集", "匿名", "令牌", "设备 ID", "应用版本"))
        and all(word in plex_en.lower() for word in ("playlist", "collection", "anonymous", "token", "device id", "app version")),
        "Plex WebSocket ownership": f"](../../../../{PLEX_REALTIME})" in texts[PLEX_TRANSPORT]
        and "WebSocket" in texts[PLEX_TRANSPORT]
        and "new ClientWebSocket()" in texts[PLEX_REALTIME],
        "MoviePilot subscription rejection": "../../../../docs/rules/安全与凭据.md#凭据" in texts[MOVIEPILOT_SEARCH]
        and "服务器自己的拒绝话术" not in texts[MOVIEPILOT_SEARCH]
        and "服务器自己的话" not in texts[MOVIEPILOT_SERVICE],
        "fnOS management endpoints": f"](../../../../{FNNAS_MANAGEMENT})" in texts[FNNAS_ENDPOINTS]
        and "api/v1/mdb/create" in texts[FNNAS_MANAGEMENT]
        and "随原生管理页退役" not in texts[FNNAS_ENDPOINTS],
        "fnOS multi-server settings": f"](../../../{FNNAS_SUPPORT})" in texts[FNNAS_SKILL]
        and any(all(word in paragraph for word in ("多服务器", "默认收起", "帐号", "管理员", "影视服务器"))
                for paragraph in texts[FNNAS_SKILL].split("\n\n"))
        and "两组一起收起" not in texts[FNNAS_SKILL],
        "mpv video manuals match approved payload": video_sources_match_payload(
            texts[VIDEO_SOURCES], texts[MPV_PAYLOAD], texts[MPV_NOTICE]),
        "WinUI shell skill omits Gallery source references": not (root / GALLERY_ROUTES).exists()
        and all(
            re.search(r"\bgallery\b|gallery-source-map\.md", texts[path], re.I) is None
            for path in (WINUI_SKILL, WINUI_MATERIALS, WINUI_FEATURES, WINUI_VALIDATION)
        )
        and "as needed" in next((line for line in texts[WINUI_SKILL].splitlines()
                                 if line.startswith("| Plan further UI work |")), ""),
        "R13-001": "[English](README_EN.md)" in texts["README.md"]
        and "[简体中文](README.md)" in texts[README_EN]
        and not re.search(r"\blocal (?:libraries|files can also be identified)\b", readme_en_features, re.I)
        and "local file organization and its associated media libraries" in readme_en_history
        and f"]({LOCAL_MEDIA_NOTES})" in readme_en_history
        and "主树移除本机整理及关联本地媒体库" in texts[LOCAL_MEDIA_NOTES],
        "R13-004": "](../momoka-playback/references/mpv-pitfalls.md#volume-and-audio-devices)" in audio_skill
        and "`AudioSettings.MaxVolume` = 130" in texts[MPV_PITFALLS] and "`volume-max=100`" in texts[MPV_PITFALLS]
        and all(f"const int {name} = {value};" in texts[AUDIO_SETTINGS]
                for name, value in (("MaxVolume", 130), ("MusicVolumeMaximum", 100)))
        and re.search(r"\bMpvOutputOptions\.BuildAudio\(\s*settings\.Audio, audioDevice, AudioSettings\.MusicVolumeMaximum\)",
                      texts[PLAYBACK_PLANNER]) is not None
        and 'Add(options, "volume-max", ceiling.' in texts[MPV_OPTIONS],
        "R18-001": all(word in cn for word in ("danmu_api", "字幕翻译", "路径", "取消"))
        and all(word in en for word in ("danmu_api", "Translation", "directory", "cancel", "charges"))
        and "you may instead enter your own AppId" not in en
        and "不上传、不分享你的" not in texts["README.md"],
        "R18-002": "共享目录" in cn and "只删除" in cn and "视频" in cn and "Momoka 子目录" in cn
        and "shared folder" in en and "only files" in en
        and "以及你自己设置的截图目录与下载目录" not in cn
        and "(and any screenshot or download folders you configured)" not in en,
        "R18-003": all(
            progress_text_clean(name, text)
            for name, text in texts.items()
            if name == "PROGRESS.md" or name.startswith(PROGRESS_ARCHIVE_DIR + "/")
        ),
        "R18-004": "`api_key` 与 `deviceId` 进查询串" not in dev
        and "deviceId" in dev and "Handshake" in dev,
        "R18-005": "用户可改用自定义凭据" not in endpoint
        and "等功能恢复或改用自定义凭据" not in endpoint
        and "自定义凭据只映射" not in protocol
        and "内置来源或自定义凭据齐全" not in dandan,
        "R18-006": "MoviePilot 开启期间" in moviepilot and "五个来源始终显示" in moviepilot
        and "未连接或断线时保留选中项，不自动改选" in moviepilot
        and "关闭 MoviePilot 时隐藏来源分段栏并回到媒体库" in moviepilot
        and "搜索页回到媒体库" not in moviepilot
        and "搜索页的 AniBT 来源、版本来源" not in moviepilot,
        "R18-007": "与飞牛影视同样待遇" not in texts["docs/Plex支持.md"],
        "R18-008": "narrows the result back to one season" not in playback
        and "whole-series" in playback and "全剧列表" in dev,
        "R18-009": "共 38 个可重绑动作" not in texts["README.md"]
        and "专项48/48" not in texts[IMAGE_PERFORMANCE] and "六份产品源码" not in texts[IMAGE_PERFORMANCE]
        and "默认 116 项" not in texts[PAGE_CONTRACT] and "三张卡**" not in dandan
        and "danmu_api" in dandan and "all nine library" not in verification
        and "设置页把这一套拆成四张卡" in texts[DANMAKU_GUIDE]
        and "Emby 的七种视图" in dev and "LibraryDisplayCatalog.EmbyViews" in dev,
        "R18-010": "../../momoka-playback/SKILL.md" in reference_text
        and all((reference.parent / target.split("#", 1)[0]).is_file()
                for target in reference_links if not re.match(r"[a-z][a-z0-9+.-]*:", target, re.I)
                and not target.startswith("#")),
        "R18-011 playback subdomain reference entries": "](../../../docs/开发与验证.md#音频输出离线验证)" in audio_skill
        and "](scripts/probe-audio-native.py)" in audio_skill
        and "](scripts/test-probe-audio-native.py)" in audio_skill
        and "](references/test-matrix.md" in texts[SUBTITLES_SKILL]
        and "](references/sources.md)" in texts[VIDEO_SKILL]
        and "](../../../assets/shaders/README.md)" in texts[SHADER_SKILL],
        "Jellyfin media-segment source evidence": all(word in texts[JELLYFIN_ENDPOINTS] for word in (
            "MediaSegmentsController", "MediaSegmentDto", "2026-11-03", "StartTicks", "EndTicks",
            "`Recap`", "`Preview`", "`Commercial`", "`Unknown`", "treats 404 as no server markers")),
        "fnOS management bundle evidence": all(bundle in reference_text for bundle in (
            "7dfb4cf67742cb0660305e56ef816c53-BJTi2E5L.js", "b3eacd33433b31b5252351032c9b3e7a-DRui1aGd.js",
            "0ebb429fa86d481c2630fac53db1c91c-Bc6lVx_J.js")),
        "WinUI detail material decision": any(all(word in line for word in (
            "2026-11-28", "detail action buttons", "closed selectors", "semi-transparent overlay"))
            for line in texts[WINUI_MATERIALS].splitlines()),
        "Emby SDK version evidence": all(word in texts[EMBY_SDK] for word in (
            "4.10.1.0 Release", "2026-09-29", "2026-10-17", "4.10.2.0 Release", "2026-11-02")),
        "Emby SDK license boundary": "Autogenerated Code. No license applied." in texts[EMBY_SDK]
        and "](../../../../docs/第三方组件许可合规.md)" in texts[EMBY_SDK]
        and "不要复制或引入 SDK 代码" in texts[EMBY_SDK] and "按 MIT 分发" not in texts[EMBY_SDK],
        "non-overlapping player chapters remain eligible": "Non-overlapping chapters still fill gaps" in texts[SKIP_MARKERS]
        and "fill only the kinds" not in texts[SKIP_MARKERS],
    }


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1])
    args = parser.parse_args()
    try:
        results = check(args.root.resolve())
    except (OSError, ValueError) as error:
        print(f"Documentation input rejected: {type(error).__name__}")
        return 1
    for name, passed in results.items():
        print(f"{'PASS' if passed else 'FAIL'} {name}")
    print(f"Documentation checks: {sum(results.values())}/{len(results)}; offline")
    return 0 if all(results.values()) else 1


if __name__ == "__main__":
    raise SystemExit(main())
