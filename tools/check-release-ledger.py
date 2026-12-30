#!/usr/bin/env python3
"""Check that a release record names its included batches and every one has a
current-version write-off decision.

The checker is deliberately run by the packaging entry points, not only by
quality.  A record written after the archive is already built is too late: the
release has to say, per included ledger item, whether it is closed or still
open and why.
"""

from __future__ import annotations

import argparse
import re
import sys
import tempfile
from pathlib import Path


HEADING_RE = re.compile(r"^###\s+(\d+)\.\s")
RECORD_RE = re.compile(r"^###\s+(\d+\.\d+\.\d+)\s+交付记录")
SCOPE_RE = re.compile(r"^-\s+\*\*本轮纳入批次\*\*")


def read_version(repo: Path) -> str:
    text = (repo / "Directory.Build.props").read_text(encoding="utf-8-sig")
    match = re.search(r"<Version>([^<]+)</Version>", text)
    if not match:
        raise ValueError("Directory.Build.props 缺少 <Version>")
    return match.group(1).strip()


def split_entries(text: str) -> list[dict]:
    entries: list[dict] = []
    current: dict | None = None
    for number, line in enumerate(text.splitlines(), 1):
        if line.startswith("### "):
            if current is not None:
                entries.append(current)
            current = {"line": number, "heading": line, "body": []}
        elif current is not None:
            current["body"].append((number, line))
    if current is not None:
        entries.append(current)
    return entries


def check(repo: Path, ledger: Path, version: str) -> list[str]:
    text = ledger.read_text(encoding="utf-8-sig")
    entries = split_entries(text)

    record = None
    for entry in entries:
        match = RECORD_RE.match(entry["heading"])
        if match and match.group(1) == version:
            record = entry
            break
    if record is None:
        return [f"缺少 `### {version} 交付记录`"]

    scope_line = None
    for _, line in record["body"]:
        if SCOPE_RE.match(line):
            scope_line = line
            break
    if scope_line is None:
        return [f"`### {version} 交付记录` 缺少「本轮纳入批次」"]

    included = sorted(
        {
            int(number)
            for number in re.findall(r"(?<![0-9])([1-9][0-9]{2})(?![0-9])", scope_line)
        }
    )
    if not included:
        return [f"`### {version} 交付记录` 的「本轮纳入批次」未列出任何批次号"]

    by_number = {}
    for entry in entries:
        match = HEADING_RE.match(entry["heading"])
        if match:
            by_number[int(match.group(1))] = entry

    errors: list[str] = []
    status_re = re.compile(rf"^\s*-\s+\*\*{re.escape(version)}\s+销账状态")
    for number in included:
        entry = by_number.get(number)
        if entry is None:
            errors.append(f"逐条销账列出了 {number}，但台账没有 `### {number}.` 条目")
            continue
        status = None
        for _, line in entry["body"]:
            if status_re.match(line):
                status = line
                break
        if status is None:
            errors.append(
                f"`### {number}.`（第 {entry['line']} 行）缺少 `**{version} 销账状态`；"
                "发布记录不能代替逐条销账"
            )
            continue
        if "本条关闭" not in status and "本条仍开放" not in status:
            errors.append(
                f"`### {number}.` 的 `**{version} 销账状态` 未写明「本条关闭」或「本条仍开放」"
            )
        elif "本条关闭" in status and "本条仍开放" in status:
            errors.append(f"第 {number} 条的 {version} 销账状态同时写了「本条关闭」和「本条仍开放」")
        if "已随" in entry["heading"] and version in entry["heading"] and "关闭" in entry["heading"]:
            if "本条关闭" not in status:
                errors.append(f"`### {number}.` 标题已关闭，但状态行没有「本条关闭」")
    return errors


def self_test(version: str) -> int:
    good = f"""# 台账

### 100. 示例（待统一验收）

- **{version} 销账状态**：发布级检查通过；真实服务器待补，本条仍开放。

### {version} 交付记录

- **本轮纳入批次**：100。
- **逐条销账**：100 已按发布级部分销账。
"""
    missing_status = good.replace(f"- **{version} 销账状态**：发布级检查通过；真实服务器待补，本条仍开放。\n", "")
    missing_record = good.replace(f"### {version} 交付记录", "### 9.9.9 旧记录")
    # 副屏核对只记录运行进度，不应改变同版发行记录的范围或补足缺失的逐条状态。
    checkpoint = (
        "### 56337143 副屏核对（首批 19 个分区）\n\n"
        "- 第 280–340 条中 54 条仍开放，未切换正式目录。\n\n"
    )
    previous = f"\n### {version} 交付记录（上轮）\n\n- **本轮纳入批次** 101。\n"
    mixed = (
        f"### 101. 本地复验\n\n- **{version} 销账状态** 本条关闭。\n\n"
        + good.replace("**本轮纳入批次**：100。", "**本轮纳入批次** 100、101。")
        + previous
    )
    # 同版增量复核须按最新交付范围判定。已结项的历史条目不应混入本轮。
    retired = f"- **{version} 销账状态** 本条关闭。功能已移除。"
    incremental = (
        "### 285. 上轮已结项\n\n"
        f"### 287. 退役核对\n\n{retired}\n\n"
        + good.replace("**本轮纳入批次**：100。", "**本轮纳入批次** 100、287。")
        + previous.replace("101。", "285。")
    )
    # 同版复验可在同一条目保留多次结论。只认最上方的状态，旧结论不能补足本轮缺失。
    latest = f"- **{version} 销账状态** 本条仍开放。候选已核对，尚未切换正式目录。"
    repeated = (
        "### 285. 已结项\n\n### 287. 已退役\n\n"
        f"### 302. 匿名复核\n\n{latest}\n\n{retired}\n\n"
        f"### 307. 重扫范围\n\n{latest}\n\n{latest}\n\n"
        f"### {version} 交付记录（本地复验）\n\n- **本轮纳入批次** 302、307。\n"
        + previous.replace("101。", "285、287、302、307。")
    )
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        cases = [
            ("完整记录", good, 0),
            ("缺逐条状态", missing_status, 1),
            ("缺交付记录", missing_record, 1),
            ("副屏阶段核对不改变发行范围", checkpoint + good, 0),
            ("副屏阶段核对不能代替逐条结论", checkpoint + missing_status, 1),
            ("副屏阶段核对不能代替交付记录", checkpoint + missing_record, 1),
            ("同版首轮记录同时包含开放与关闭批次", mixed, 0),
            ("同版旧记录不能掩盖新记录缺项", mixed.replace("100、101。", "100、101、102。"), 1),
            ("同一状态行结论矛盾", mixed.replace("本条关闭。", "本条关闭，本条仍开放。"), 1),
            ("同版退役关闭并保留上轮范围", incremental, 0),
            ("退役说明不能代替关闭结论", incremental.replace(retired, retired.replace("本条关闭。", "")), 1),
            ("误纳入无本轮状态的旧条目", incremental.replace("100、287。", "100、285、287。"), 1),
            ("同版复验只检查新范围的首条结论", repeated, 0),
            ("旧结论不能填补本轮缺项", repeated.replace("本条仍开放。", "", 1), 1),
            ("前次记录不能抵消本轮矛盾结论", repeated.replace(latest, latest + "本条关闭。", 1), 1),
        ]
        for name, content, expected in cases:
            ledger = root / "ledger.md"
            ledger.write_text(content, encoding="utf-8")
            errors = check(root, ledger, version)
            actual = 1 if errors else 0
            if actual != expected:
                print(f"自测失败：{name} 期望退出 {expected}，实际 {actual}: {errors}", file=sys.stderr)
                return 1
    print(f"check-release-ledger 自测通过（{version}，{len(cases)} 个用例）")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", type=Path, default=Path(__file__).resolve().parent.parent)
    parser.add_argument("--ledger", type=Path, default=None)
    parser.add_argument("--version", default=None)
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()

    repo = args.repo.resolve()
    ledger = (args.ledger or repo / "docs" / "待交付批次.md").resolve()
    version = args.version or read_version(repo)

    if args.self_test:
        return self_test(version)

    errors = check(repo, ledger, version)
    if errors:
        print(f"发布台账销账检查未通过（{version}）：", file=sys.stderr)
        for error in errors:
            print(f"- {error}", file=sys.stderr)
        print(
            "在打开发行包前，先把本版交付记录里的每个批次补上对应的销账状态；"
            "不能只写汇总记录。",
            file=sys.stderr,
        )
        return 1

    print(f"发布台账销账检查通过：{version} 的逐条销账覆盖完整。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
