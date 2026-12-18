"""Query, screen, and track upstream versions for Momoka's 6 integrated services.

Services:
  moviepilot, emby, jellyfin, fnnas-media, fnnas-music, plex

Commands:
  py -X utf8 .claude/skills/momoka-upstream-sync/scripts/check_upstream.py doctor
  py -X utf8 .claude/skills/momoka-upstream-sync/scripts/check_upstream.py check [--service ...] [--out ...]
  py -X utf8 .claude/skills/momoka-upstream-sync/scripts/check_upstream.py update-baseline --service <id> --version <ver>
"""
from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import html
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import urllib.error
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any

SCRIPT_DIR = Path(__file__).resolve().parent
SKILL_DIR = SCRIPT_DIR.parent
REPO_ROOT = SKILL_DIR.parents[2]
DEFAULT_BASELINE = SKILL_DIR / "references" / "baseline.json"
DEFAULT_OUT_ROOT = REPO_ROOT / "artifacts" / "upstream-sync"

REQUIRED_SERVICES = (
    "moviepilot",
    "emby",
    "jellyfin",
    "fnnas-media",
    "fnnas-music",
    "plex",
)

USER_AGENT = "Momoka-Upstream-Sync/1.0"
PLEX_DOWNLOADS_URL = "https://plex.tv/api/downloads/5.json"

TRANSCODING_KEYWORDS = (
    "transcod",
    "转码",
    "ffmpeg",
    "nvenc",
    "qsv",
    "vaapi",
    "rkmpp",
    "videotoolbox",
    "amf",
    "hardware acceleration",
    "硬件加速",
    "tone-mapping",
    "tone mapping",
    "色调映射",
    "hls",
    "dash",
    "remux",
    "burn-in",
    "烧录",
    "gpu 转码",
    "gpu转码",
    "网盘直链",
)

MP_EXCLUDED_LARGE_KEYWORDS = (
    "工作流",
    "workflow",
    "插件市场",
    "插件",
    "plugin",
    "站点管理",
    "刷流",
    "签到",
    "整理队列",
    "下载进度",
    "下载器管理",
    "任务中心",
    "定时任务管理",
    "推荐广场",
    "榜单",
    "探索",
    "用户管理",
    "通知渠道",
    "系统设置",
    "媒体服务器同步",
)

MP_EXISTING_FEATURE_KEYWORDS = (
    "订阅",
    "subscribe",
    "日历",
    "calendar",
    "洗版",
    "搜索",
    "search",
    "诊断",
    "diagnostic",
    "ai推荐",
    "ai 推荐",
    "字幕",
    "subtitle",
    "下载",
    "download",
    "存储",
    "storage",
    "整理",
    "transfer",
    "二步验证",
    "2fa",
    "otp",
    "登录",
    "login",
    "cookie",
    "token",
    "活动",
    "activity",
    "历史",
    "history",
    "日志",
    "log",
    "文件统计",
    "缺集",
)

FNMUSIC_NEW_FEATURE_KEYWORDS = (
    "新增",
    "feat",
    "feature",
    "add ",
    "new ",
    "支持",
    "oauth",
    "漫游",
    "物理目录",
    "歌单编辑",
    "创建歌单",
    "转码",
    "hls",
    "ttml",
    "yrc",
    "管理后台",
)

COMPAT_KEYWORDS = (
    "fix",
    "bug",
    "修复",
    "兼容",
    "compat",
    "breaking",
    "deprecat",
    "remove",
    "移除",
    "废弃",
    "auth",
    "token",
    "cookie",
    "login",
    "登录",
    "签名",
    "authx",
    "api",
    "openapi",
    "endpoint",
    "route",
    "路由",
    "websocket",
    "socket",
    "notification",
    "通知",
    "security",
    "安全",
    "stream",
    "lyric",
    "歌词",
    "metadata",
    "元数据",
    "subtitle",
    "字幕",
    "playlist",
    "collection",
    "合集",
)

PRERELEASE_RE = re.compile(r"(?:^|[._\-])(alpha|beta|rc|pre|preview|dev|nightly)(?:[._\-]?\d*)?$", re.IGNORECASE)
VERSION_NUMS_RE = re.compile(r"\d+")
HTML_TAG_RE = re.compile(r"<[^>]+>")
SCRIPT_SRC_RE = re.compile(r"""<script[^>]+src=["']([^"']+\.js(?:\?[^"']*)?)["']""", re.IGNORECASE)


def load_baseline(path: Path) -> dict[str, Any]:
    with path.open("r", encoding="utf-8-sig") as handle:
        data = json.load(handle)
    if not isinstance(data, dict):
        raise ValueError("baseline.json 顶层必须是对象")
    return data


def save_baseline(path: Path, data: dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    rendered = json.dumps(data, ensure_ascii=False, indent=2) + "\n"
    fd, tmp_name = tempfile.mkstemp(prefix=".baseline-", suffix=".tmp", dir=str(path.parent))
    try:
        with os.fdopen(fd, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(rendered)
        os.replace(tmp_name, path)
    except Exception:
        try:
            os.unlink(tmp_name)
        except OSError:
            pass
        raise


def parse_version_tuple(raw: str) -> tuple[int, ...]:
    if not raw:
        return ()
    # Prefer the first dotted version-like token (e.g. "v3.2.17" or "4.10.1.0" or "1.43.6.11212-fa660d0cd")
    match = re.search(r"\d+(?:\.\d+)+", raw)
    target = match.group(0) if match else raw
    return tuple(int(part) for part in VERSION_NUMS_RE.findall(target))


def is_newer_version(candidate: str, baseline: str) -> bool | None:
    cand_tuple = parse_version_tuple(candidate)
    base_tuple = parse_version_tuple(baseline)
    if not cand_tuple or not base_tuple:
        return None
    max_len = max(len(cand_tuple), len(base_tuple))
    cand_padded = cand_tuple + (0,) * (max_len - len(cand_tuple))
    base_padded = base_tuple + (0,) * (max_len - len(base_tuple))
    return cand_padded > base_padded


def is_prerelease_tag(tag_or_title: str, explicit_flag: bool = False) -> bool:
    if explicit_flag:
        return True
    cleaned = tag_or_title.strip()
    return bool(PRERELEASE_RE.search(cleaned)) or ("beta" in cleaned.lower()) or ("alpha" in cleaned.lower())


def strip_html(text: str) -> str:
    if not text:
        return ""
    text = re.sub(r"</(?:p|li|div|br|h[1-6]|tr)>", "\n", text, flags=re.IGNORECASE)
    text = re.sub(r"<br\s*/?>", "\n", text, flags=re.IGNORECASE)
    text = HTML_TAG_RE.sub("", text)
    return html.unescape(text)


def extract_change_lines(body: str, limit: int = 40) -> list[str]:
    if not body:
        return []
    plain = strip_html(body) if ("<" in body and ">" in body) else body
    items: list[str] = []
    seen: set[str] = set()
    for raw_line in plain.splitlines():
        line = raw_line.strip()
        if not line:
            continue
        if line.startswith("#") or line.startswith("---") or line.startswith("Full Changelog"):
            continue
        line = re.sub(r"^[-*•+]\s+", "", line).strip()
        line = re.sub(r"^\d+\.\s+", "", line).strip()
        if len(line) < 4:
            continue
        if line.startswith("http://") or line.startswith("https://"):
            continue
        key = line.lower()
        if key in seen:
            continue
        seen.add(key)
        items.append(line)
        if len(items) >= limit:
            break
    return items


def classify_change(service_id: str, line: str) -> tuple[str, str]:
    lower = line.lower()

    if service_id in ("emby", "jellyfin", "fnnas-media", "plex"):
        if any(kw in lower for kw in TRANSCODING_KEYWORDS):
            return "excluded_transcoding", "涉及服务端转码/硬件加速（或飞牛网盘直链），按规则暂不做"
        if any(kw in lower for kw in COMPAT_KEYWORDS):
            return "in_scope", "涉及协议/认证/接口或兼容性修复，建议复核后纳入"
        return "needs_user_decision", "非转码改动但边界不明确，需用户确认是否纳入适配"

    if service_id == "fnnas-music":
        if any(kw in lower for kw in TRANSCODING_KEYWORDS):
            return "excluded_no_new_features", "飞牛音乐只保可用，不新增转码/新能力"
        if any(kw in lower for kw in COMPAT_KEYWORDS) and not any(kw in lower for kw in ("新增", "feat", "new ", "oauth", "漫游")):
            return "in_scope", "涉及飞牛音乐现有协议/鉴权/播放兼容性，需保证可用"
        if any(kw in lower for kw in FNMUSIC_NEW_FEATURE_KEYWORDS):
            return "excluded_no_new_features", "飞牛音乐暂不新增功能，默认排除"
        return "needs_live_capture", "需结合实机抓包确认是否影响现有飞牛音乐可用性"

    if service_id == "moviepilot":
        if any(kw in lower for kw in MP_EXCLUDED_LARGE_KEYWORDS):
            return "excluded_no_new_features", "属于 Momoka 当前未接入的 MoviePilot 大型功能，默认排除"
        if any(kw in lower for kw in MP_EXISTING_FEATURE_KEYWORDS):
            return "in_scope", "匹配 Momoka 已有 MoviePilot 功能或子功能，建议核对源码后纳入"
        return "needs_user_decision", "无法直接判定属于已有子功能还是新大型功能，需停下来询问用户"

    return "needs_user_decision", "未知服务策略，需人工确认"


def http_get_text(url: str, timeout: int = 15, accept: str | None = None) -> str:
    headers = {"User-Agent": USER_AGENT}
    if accept:
        headers["Accept"] = accept
    request = urllib.request.Request(url, headers=headers)
    with urllib.request.urlopen(request, timeout=timeout) as response:
        charset = response.headers.get_content_charset() or "utf-8"
        return response.read().decode(charset, errors="replace")


def fetch_github_releases_via_gh(repo: str) -> list[dict[str, Any]] | None:
    gh_bin = shutil.which("gh")
    if not gh_bin:
        return None
    try:
        proc = subprocess.run(
            [gh_bin, "api", f"repos/{repo}/releases?per_page=10"],
            capture_output=True,
            text=True,
            encoding="utf-8",
            timeout=20,
            check=False,
        )
        if proc.returncode != 0 or not proc.stdout.strip():
            return None
        payload = json.loads(proc.stdout)
        if not isinstance(payload, list):
            return None
        releases: list[dict[str, Any]] = []
        for item in payload:
            releases.append(
                {
                    "tag": str(item.get("tag_name") or item.get("name") or "").strip(),
                    "title": str(item.get("name") or item.get("tag_name") or "").strip(),
                    "published_at": str(item.get("published_at") or item.get("created_at") or "").strip(),
                    "url": str(item.get("html_url") or "").strip(),
                    "prerelease": is_prerelease_tag(
                        str(item.get("tag_name") or item.get("name") or ""),
                        bool(item.get("prerelease")),
                    ),
                    "body": str(item.get("body") or ""),
                    "channel": "gh_api",
                }
            )
        return releases
    except Exception:
        return None


def fetch_github_releases_via_atom(repo: str) -> list[dict[str, Any]]:
    url = f"https://github.com/{repo}/releases.atom"
    xml_text = http_get_text(url, timeout=15)
    root = ET.fromstring(xml_text)
    ns = {"a": "http://www.w3.org/2005/Atom"}
    releases: list[dict[str, Any]] = []
    for entry in root.findall("a:entry", ns)[:10]:
        title = (entry.findtext("a:title", "", ns) or "").strip()
        updated = (entry.findtext("a:updated", "", ns) or "").strip()
        link_el = entry.find("a:link", ns)
        href = link_el.attrib.get("href", "").strip() if link_el is not None else ""
        tag = href.rsplit("/", 1)[-1] if "/tag/" in href else title
        content = entry.findtext("a:content", "", ns) or ""
        releases.append(
            {
                "tag": tag,
                "title": title or tag,
                "published_at": updated,
                "url": href,
                "prerelease": is_prerelease_tag(title or tag, False),
                "body": content,
                "channel": "github_atom",
            }
        )
    return releases


def fetch_github_releases(repo: str) -> list[dict[str, Any]]:
    via_gh = fetch_github_releases_via_gh(repo)
    if via_gh is not None:
        return via_gh
    return fetch_github_releases_via_atom(repo)


def fetch_plex_downloads() -> dict[str, Any]:
    raw = http_get_text(PLEX_DOWNLOADS_URL, timeout=15, accept="application/json")
    data = json.loads(raw)
    computer = data.get("computer", {}) if isinstance(data, dict) else {}
    target = computer.get("Linux") or computer.get("Windows") or {}
    version = str(target.get("version") or "").strip()
    release_ts = target.get("release_date")
    published = ""
    if isinstance(release_ts, (int, float)) and release_ts > 0:
        published = dt.datetime.fromtimestamp(release_ts, tz=dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    added = str(target.get("items_added") or "").strip()
    fixed = str(target.get("items_fixed") or "").strip()
    lines: list[str] = []
    if added:
        lines.extend([f"[Added] {x}" for x in extract_change_lines(added, limit=25)])
    if fixed:
        lines.extend([f"[Fixed] {x}" for x in extract_change_lines(fixed, limit=25)])
    return {
        "latest_version": version,
        "published_at": published,
        "url": PLEX_DOWNLOADS_URL,
        "channel": "plex_downloads_api",
        "change_lines": lines,
    }


def probe_fnnas_anonymous(service_id: str, raw_url: str) -> dict[str, Any]:
    parsed = urllib.parse.urlsplit(raw_url.strip())
    if parsed.scheme not in ("http", "https") or not parsed.netloc:
        raise ValueError("实机探测地址必须是合法的 http(s) URL")
    origin = f"{parsed.scheme}://{parsed.netloc}"
    path_prefix = parsed.path.rstrip("/")

    result: dict[str, Any] = {
        "channel": "live_anonymous_probe",
        "redacted_target": "<redacted-host>",
        "latest_version": "",
        "script_assets": [],
        "raw_notes": [],
    }

    if service_id == "fnnas-music":
        mount = path_prefix if path_prefix.endswith("/music") else (path_prefix + "/music")
        cfg_url = origin + mount + "/api/v1/sys/config"
        cfg_raw = http_get_text(cfg_url, timeout=15, accept="application/json")
        cfg = json.loads(cfg_raw)
        data = cfg.get("data", cfg) if isinstance(cfg, dict) else {}
        srv_ver = str(data.get("serverVersion") or "").strip()
        media_ver = str(data.get("mediasrvVersion") or "").strip()
        result["latest_version"] = f"server {srv_ver or '?'} / mediasrv {media_ver or '?'}"
        result["raw_notes"].append(f"匿名 /api/v1/sys/config 返回 serverVersion={srv_ver or '?'} mediasrvVersion={media_ver or '?'}")
        html_text = http_get_text(origin + mount + "/", timeout=15)
        scripts = sorted(set(SCRIPT_SRC_RE.findall(html_text)))
        result["script_assets"] = [Path(urllib.parse.urlsplit(s).path).name for s in scripts]
        result["script_list_sha256"] = hashlib.sha256("\n".join(result["script_assets"]).encode("utf-8")).hexdigest()[:16]
    else:
        mount = path_prefix if path_prefix.endswith("/v") else (path_prefix + "/v")
        html_text = http_get_text(origin + mount + "/", timeout=15)
        scripts = sorted(set(SCRIPT_SRC_RE.findall(html_text)))
        result["script_assets"] = [Path(urllib.parse.urlsplit(s).path).name for s in scripts]
        result["script_list_sha256"] = hashlib.sha256("\n".join(result["script_assets"]).encode("utf-8")).hexdigest()[:16]
        ver_match = re.search(r"""["']?version["']?\s*[:=]\s*["'](\d+\.\d+\.\d+(?:\.\d+)?)["']""", html_text)
        result["latest_version"] = f"web {ver_match.group(1)}" if ver_match else f"assets_hash:{result['script_list_sha256']}"
        result["raw_notes"].append(
            f"匿名读取 /v/ 入口发现 {len(result['script_assets'])} 个 JS 产物（清单摘要 {result['script_list_sha256']}），需进一步比对 JS 或实机抓包确认接口变化"
        )
    return result


def evaluate_service(
    service_id: str,
    cfg: dict[str, Any],
    fixture: dict[str, Any] | None = None,
    include_prereleases: bool = False,
    fnnas_media_url: str | None = None,
    fnnas_music_url: str | None = None,
) -> dict[str, Any]:
    adapted_version = str(cfg.get("adapted_version") or "")
    entry: dict[str, Any] = {
        "service_id": service_id,
        "display_name": cfg.get("display_name", service_id),
        "adapted_version": adapted_version,
        "adapted_date": cfg.get("adapted_date", ""),
        "scope_policy": cfg.get("scope_policy", ""),
        "scope_summary": cfg.get("scope_summary", ""),
        "latest_version": "",
        "published_at": "",
        "status": "unknown",
        "channel": "",
        "releases": [],
        "screened_changes": [],
        "error": None,
    }

    source_type = cfg.get("source_type", "")
    allow_pre = include_prereleases or bool(cfg.get("include_prereleases", False))

    try:
        if source_type == "github":
            repos = cfg.get("repos", [])
            all_lines: list[tuple[str, str, str]] = []
            primary_latest = ""
            primary_published = ""
            channels: set[str] = set()
            for idx, repo in enumerate(repos):
                if fixture is not None:
                    releases = list(fixture.get("github", {}).get(repo, []))
                else:
                    releases = fetch_github_releases(repo)
                filtered = [r for r in releases if allow_pre or not r.get("prerelease", False)]
                if not filtered:
                    continue
                for r in filtered:
                    channels.add(str(r.get("channel") or "github"))
                if idx == 0:
                    primary_latest = str(filtered[0].get("tag") or filtered[0].get("title") or "")
                    primary_published = str(filtered[0].get("published_at") or "")
                newer_releases: list[dict[str, Any]] = []
                for rel in filtered:
                    rel_ver = str(rel.get("tag") or rel.get("title") or "")
                    cmp_res = is_newer_version(rel_ver, adapted_version)
                    if cmp_res is False:
                        break
                    newer_releases.append(rel)
                    if cmp_res is None:
                        break
                for rel in newer_releases:
                    rel_tag = str(rel.get("tag") or rel.get("title") or "")
                    entry["releases"].append(
                        {
                            "repo": repo,
                            "tag": rel_tag,
                            "published_at": rel.get("published_at", ""),
                            "url": rel.get("url", ""),
                        }
                    )
                    for line in extract_change_lines(str(rel.get("body") or ""), limit=25):
                        all_lines.append((repo, rel_tag, line))

            entry["latest_version"] = primary_latest
            entry["published_at"] = primary_published
            entry["channel"] = ",".join(sorted(channels)) or "github"

            cmp_top = is_newer_version(primary_latest, adapted_version)
            if not primary_latest:
                entry["status"] = "query_failed"
                entry["error"] = "未获取到任何符合条件的正式发布"
            elif cmp_top is False or primary_latest.lstrip("v") == adapted_version.lstrip("v"):
                entry["status"] = "up_to_date"
            else:
                entry["status"] = "update_available"
                for repo, rel_tag, line in all_lines:
                    verdict, reason = classify_change(service_id, line)
                    entry["screened_changes"].append(
                        {
                            "source": f"{repo}@{rel_tag}",
                            "change": line,
                            "verdict": verdict,
                            "reason": reason,
                        }
                    )

        elif source_type == "plex_downloads":
            if fixture is not None:
                plex_data = fixture.get("plex", {})
            else:
                plex_data = fetch_plex_downloads()
            entry["latest_version"] = str(plex_data.get("latest_version") or "")
            entry["published_at"] = str(plex_data.get("published_at") or "")
            entry["channel"] = str(plex_data.get("channel") or "plex_downloads_api")
            if plex_data.get("url"):
                entry["releases"].append(
                    {
                        "repo": "plex.tv",
                        "tag": entry["latest_version"],
                        "published_at": entry["published_at"],
                        "url": plex_data.get("url", ""),
                    }
                )
            lines = list(plex_data.get("change_lines") or [])
            if adapted_version.lower().startswith(("web ", "unverified")):
                cmp_top = None
            else:
                cmp_top = is_newer_version(entry["latest_version"], adapted_version)
            if not entry["latest_version"]:
                entry["status"] = "query_failed"
                entry["error"] = "未从 plex.tv 获取到版本号"
            elif cmp_top is False:
                entry["status"] = "up_to_date"
            else:
                entry["status"] = "update_available"
                for line in lines:
                    verdict, reason = classify_change(service_id, line)
                    entry["screened_changes"].append(
                        {
                            "source": f"pms@{entry['latest_version']}",
                            "change": line,
                            "verdict": verdict,
                            "reason": reason,
                        }
                    )

        elif source_type == "fnnas_live":
            live_url = fnnas_music_url if service_id == "fnnas-music" else fnnas_media_url
            if fixture is not None and service_id in fixture.get("fnnas", {}):
                probe = fixture["fnnas"][service_id]
                entry["latest_version"] = str(probe.get("latest_version") or "")
                entry["channel"] = str(probe.get("channel") or "fixture_fnnas")
                raw_changes = list(probe.get("change_lines") or [])
                if entry["latest_version"] and entry["latest_version"] == adapted_version and not raw_changes:
                    entry["status"] = "up_to_date"
                else:
                    entry["status"] = "needs_live_capture" if not raw_changes else "update_available"
                    for line in raw_changes:
                        verdict, reason = classify_change(service_id, line)
                        entry["screened_changes"].append(
                            {
                                "source": f"{service_id}@{entry['latest_version'] or 'live'}",
                                "change": line,
                                "verdict": verdict,
                                "reason": reason,
                            }
                        )
            elif live_url:
                probe = probe_fnnas_anonymous(service_id, live_url)
                entry["latest_version"] = probe["latest_version"]
                entry["channel"] = probe["channel"]
                if probe["latest_version"] == adapted_version:
                    entry["status"] = "up_to_date"
                else:
                    entry["status"] = "needs_live_capture"
                    for note in probe.get("raw_notes", []):
                        entry["screened_changes"].append(
                            {
                                "source": f"{service_id}@<redacted-host>",
                                "change": note,
                                "verdict": "needs_live_capture",
                                "reason": "实机版本或前端产物变化，需实机抓包并比对新版 JS 源码确认协议差异",
                            }
                        )
            else:
                entry["status"] = "needs_live_capture"
                entry["channel"] = "manual_or_live_capture"
                entry["screened_changes"].append(
                    {
                        "source": service_id,
                        "change": "公开渠道无精确接口发布日志，需用户提供实机地址与抓包授权后进行只读探测与实机抓包",
                        "verdict": "needs_live_capture",
                        "reason": "飞牛服务无公开 GitHub Release API，禁止靠猜测修改协议",
                    }
                )
        else:
            entry["status"] = "query_failed"
            entry["error"] = f"不支持的 source_type: {source_type}"
    except Exception as exc:
        entry["status"] = "query_failed"
        entry["error"] = str(exc)

    return entry


def render_checklist_markdown(report: dict[str, Any]) -> str:
    lines: list[str] = [
        "# Momoka 上游版本筛选清单",
        "",
        f"- 生成时间：{report['generated_at']}",
        f"- 基线文件：`{report['baseline_path']}`",
        "- 执行原则：**先输出筛选清单；任何 `needs_user_decision`（边界模糊）或 `needs_live_capture`（飞牛实机抓包）项必须先停下来向用户确认，再改代码。**",
        "",
        "## 总览",
        "",
        "| 服务 | 当前基线 | 最新版本 | 状态 | 待纳入 | 排除(转码) | 排除(非范围) | 待用户确认 | 需实机抓包 |",
        "| --- | --- | --- | --- | --- | --- | --- | --- | --- |",
    ]

    for svc in report["services"]:
        counts = {
            "in_scope": 0,
            "excluded_transcoding": 0,
            "excluded_no_new_features": 0,
            "needs_user_decision": 0,
            "needs_live_capture": 0,
        }
        for item in svc["screened_changes"]:
            v = item["verdict"]
            if v in counts:
                counts[v] += 1
        lines.append(
            f"| {svc['display_name']} (`{svc['service_id']}`) "
            f"| {svc['adapted_version']} "
            f"| {svc['latest_version'] or '-'} "
            f"| `{svc['status']}` "
            f"| {counts['in_scope']} "
            f"| {counts['excluded_transcoding']} "
            f"| {counts['excluded_no_new_features']} "
            f"| {counts['needs_user_decision']} "
            f"| {counts['needs_live_capture']} |"
        )

    lines.append("")
    for svc in report["services"]:
        lines.append(f"## {svc['display_name']} (`{svc['service_id']}`)")
        lines.append("")
        lines.append(f"- 范围规则：{svc['scope_summary']}")
        lines.append(f"- 基线版本：`{svc['adapted_version']}`（更新于 {svc['adapted_date'] or '未知'}）")
        lines.append(f"- 最新版本：`{svc['latest_version'] or '未获取'}`（通道：`{svc['channel'] or '-'}`）")
        if svc.get("error"):
            lines.append(f"- 查询错误：{svc['error']}")
        if svc["releases"]:
            lines.append("- 检测到的新发布：")
            for rel in svc["releases"]:
                lines.append(f"  - `{rel['repo']}@{rel['tag']}` ({rel.get('published_at', '')}) {rel.get('url', '')}")
        if svc["screened_changes"]:
            lines.append("")
            lines.append("| 判定 | 来源 | 更新条目 | 理由 |")
            lines.append("| --- | --- | --- | --- |")
            for item in svc["screened_changes"]:
                safe_change = item["change"].replace("|", "\\|").replace("\n", " ")
                safe_reason = item["reason"].replace("|", "\\|").replace("\n", " ")
                lines.append(f"| `{item['verdict']}` | `{item['source']}` | {safe_change} | {safe_reason} |")
        else:
            lines.append("- 本次无待筛选变更条目。")
        lines.append("")

    return "\n".join(lines).rstrip() + "\n"


def cmd_doctor(args: argparse.Namespace) -> int:
    baseline_path = Path(args.baseline).resolve()
    repo_root = Path(args.repo_root).resolve()
    failures: list[str] = []

    if not baseline_path.is_file():
        print(f"FAIL: 基线文件不存在：{baseline_path}")
        return 1

    try:
        data = load_baseline(baseline_path)
    except Exception as exc:
        print(f"FAIL: 基线文件解析失败：{exc}")
        return 1

    if data.get("schema_version") != 1:
        failures.append(f"schema_version 应为 1，实际为 {data.get('schema_version')!r}")

    services = data.get("services")
    if not isinstance(services, dict):
        failures.append("baseline.json 缺少 services 对象")
        services = {}

    for svc_id in REQUIRED_SERVICES:
        if svc_id not in services:
            failures.append(f"基线缺少必需服务：{svc_id}")
            continue
        cfg = services[svc_id]
        for field in ("display_name", "source_type", "adapted_version", "scope_policy", "momoka_skill", "momoka_doc"):
            if not cfg.get(field):
                failures.append(f"{svc_id} 缺少必需字段：{field}")
        for rel_field in ("momoka_skill", "momoka_doc"):
            rel_val = cfg.get(rel_field)
            if rel_val and not (repo_root / rel_val).is_file():
                failures.append(f"{svc_id} 引用的文件不存在：{rel_val}")

    gh_bin = shutil.which("gh")
    gh_status = "未安装（将自动回退 GitHub Atom）"
    if gh_bin:
        proc = subprocess.run([gh_bin, "auth", "status"], capture_output=True, text=True, check=False)
        gh_status = "已登录可用" if proc.returncode == 0 else "已安装但未登录（将回退 GitHub Atom）"

    print(f"Doctor 基线：{baseline_path.relative_to(repo_root).as_posix() if baseline_path.is_relative_to(repo_root) else baseline_path}")
    print(f"GitHub CLI：{gh_status}")
    for svc_id in REQUIRED_SERVICES:
        if svc_id in services:
            cfg = services[svc_id]
            print(f"  - {svc_id:12s} | {cfg.get('adapted_version', ''):28s} | {cfg.get('scope_policy', '')}")

    if failures:
        for item in failures:
            print(f"FAIL: {item}")
        return 1

    print(f"Doctor 通过：{len(REQUIRED_SERVICES)} 个服务基线与关联文档均完整。")
    return 0


def cmd_check(args: argparse.Namespace) -> int:
    baseline_path = Path(args.baseline).resolve()
    data = load_baseline(baseline_path)
    services_map = data.get("services", {})

    selected = args.service if args.service else list(REQUIRED_SERVICES)
    unknown = [s for s in selected if s not in services_map]
    if unknown:
        print(f"错误：未知服务名：{', '.join(unknown)}", file=sys.stderr)
        return 2

    fixture: dict[str, Any] | None = None
    if args.offline_fixture:
        with Path(args.offline_fixture).open("r", encoding="utf-8-sig") as handle:
            fixture = json.load(handle)

    results = [
        evaluate_service(
            svc_id,
            services_map[svc_id],
            fixture=fixture,
            include_prereleases=args.include_prereleases,
            fnnas_media_url=args.fnnas_media_url,
            fnnas_music_url=args.fnnas_music_url,
        )
        for svc_id in selected
    ]

    timestamp = dt.datetime.now().strftime("%Y%m%d-%H%M%S")
    out_dir = Path(args.out).resolve() if args.out else (DEFAULT_OUT_ROOT / timestamp)
    out_dir.mkdir(parents=True, exist_ok=True)

    rel_baseline = (
        baseline_path.relative_to(REPO_ROOT).as_posix()
        if baseline_path.is_relative_to(REPO_ROOT)
        else str(baseline_path)
    )
    report = {
        "generated_at": dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "baseline_path": rel_baseline,
        "services": results,
    }

    report_path = out_dir / "report.json"
    checklist_path = out_dir / "screening-checklist.md"
    report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    checklist_path.write_text(render_checklist_markdown(report), encoding="utf-8")

    print(f"已生成报告：{report_path}")
    print(f"已生成筛选清单：{checklist_path}")
    for svc in results:
        print(
            f"  - {svc['service_id']:12s} | 基线={svc['adapted_version']} -> 最新={svc['latest_version'] or '-'} "
            f"| 状态={svc['status']} | 变更条目={len(svc['screened_changes'])}"
        )
    return 0


def cmd_update_baseline(args: argparse.Namespace) -> int:
    baseline_path = Path(args.baseline).resolve()
    data = load_baseline(baseline_path)
    services = data.get("services", {})
    if args.service not in services:
        print(f"错误：未知服务 {args.service}", file=sys.stderr)
        return 2
    if not args.version.strip():
        print("错误：--version 不能为空", file=sys.stderr)
        return 2

    svc = services[args.service]
    old_ver = svc.get("adapted_version", "")
    today = args.date or dt.date.today().isoformat()
    svc["adapted_version"] = args.version.strip()
    if args.upstream_ref:
        svc["adapted_ref"] = args.upstream_ref.strip()
    svc["adapted_date"] = today
    if args.notes:
        svc["notes"] = args.notes.strip()
    data["updated_at"] = today
    save_baseline(baseline_path, data)
    print(f"已更新基线 {args.service}: {old_ver} -> {svc['adapted_version']} ({today})")
    return 0


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Momoka 上游服务版本查询与筛选工具")
    sub = parser.add_subparsers(dest="command", required=True)

    p_doc = sub.add_parser("doctor", help="只读预检基线、关联文档和查询环境")
    p_doc.add_argument("--baseline", default=str(DEFAULT_BASELINE))
    p_doc.add_argument("--repo-root", default=str(REPO_ROOT))
    p_doc.set_defaults(func=cmd_doctor)

    p_chk = sub.add_parser("check", help="查询上游最新版本并生成筛选清单")
    p_chk.add_argument("--service", nargs="*", help="指定要查询的服务 ID，默认全部 6 个")
    p_chk.add_argument("--baseline", default=str(DEFAULT_BASELINE))
    p_chk.add_argument("--out", help="输出目录，默认 artifacts/upstream-sync/<时间戳>")
    p_chk.add_argument("--offline-fixture", help="离线夹具 JSON 路径（测试用，不联网）")
    p_chk.add_argument("--include-prereleases", action="store_true", help="包含预发布/beta 版本")
    p_chk.add_argument("--fnnas-media-url", help="可选：用户授权的飞牛影视实机地址（仅内存只读探测，报告自动脱敏）")
    p_chk.add_argument("--fnnas-music-url", help="可选：用户授权的飞牛音乐实机地址（仅内存只读探测，报告自动脱敏）")
    p_chk.set_defaults(func=cmd_check)

    p_upd = sub.add_parser("update-baseline", help="适配验证完成后更新 baseline.json")
    p_upd.add_argument("--service", required=True, choices=REQUIRED_SERVICES)
    p_upd.add_argument("--version", required=True)
    p_upd.add_argument("--upstream-ref", default="")
    p_upd.add_argument("--notes", default="")
    p_upd.add_argument("--date", default="")
    p_upd.add_argument("--baseline", default=str(DEFAULT_BASELINE))
    p_upd.set_defaults(func=cmd_update_baseline)

    return parser


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    return int(args.func(args))


if __name__ == "__main__":
    raise SystemExit(main())
