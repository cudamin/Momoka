"""Inline Markdown links and ATX headings used by the repository's documentation checks."""
from __future__ import annotations

import re
from collections.abc import Iterator
from pathlib import Path
from urllib.parse import unquote

FENCE = re.compile(r"^ {0,3}(`{3,}|~{3,})(.*)$")
QUOTE = re.compile(r"^(?: {0,3}> ?)+")
HEADING = re.compile(r"^ {0,3}(#{1,6})\s+(.*)$")
INLINE_CODE = re.compile(r"(?<!`)(`+)(?!`).*?(?<!`)\1(?!`)", re.DOTALL)
LINK = re.compile(r"(?<![!\\])(!?)\[([^\]]*)\]\(([^)]+)\)")


def manual_only(text: str) -> bool:
    """Only a top-level opt-out in the opening skill frontmatter counts."""
    header = re.match(r"\A---[ \t]*\n(.*?)^---[ \t]*$", text, re.M | re.S)
    return bool(header and re.search(r"^disable-model-invocation:[ \t]+true[ \t]*(?:#.*)?$", header[1], re.M))


def visible_lines(text: str) -> Iterator[tuple[int, str]]:
    """Keep original line numbers. A shorter or different fence cannot close a block."""
    fence = ""
    quoted_fence = False
    comment = False
    lines = text.splitlines()
    start = 0
    if lines and lines[0].rstrip() == "---":
        start = next((i + 1 for i, line in enumerate(lines[1:], 1) if line.rstrip() == "---"), 0)
    for number, line in enumerate(lines[start:], start + 1):
        content = QUOTE.sub("", line)
        quoted = content != line
        marker = FENCE.match(content)
        if quoted_fence and not quoted:
            fence = ""
        if fence:
            if marker and quoted == quoted_fence and marker[1].startswith(fence) and not marker[2].strip():
                fence = ""
            continue
        if not comment and marker:
            fence = marker[1]
            quoted_fence = quoted
            continue
        if comment:
            _, end, line = line.partition("-->")
            if not end:
                continue
            comment = False
        if "<!--" in line:
            # A comment opener inside a code span must not hide the following lines.
            line = INLINE_CODE.sub("_", line)
            while "<!--" in line:
                before, _, rest = line.partition("<!--")
                _, end, after = rest.partition("-->")
                comment = not end
                line = before + " " + after
        yield number, line


def headings(path: Path) -> set[str]:
    values: set[str] = set()
    for _, line in visible_lines(path.read_text(encoding="utf-8-sig")):
        if match := HEADING.match(line):
            base = re.sub(r"[^\w -]", "", match[2].strip().lower()).replace(" ", "-")
            anchor = base
            suffix = 0
            while anchor in values:
                suffix += 1
                anchor = f"{base}-{suffix}"
            values.add(anchor)
    return values


def links(text: str, section: str | None = None, *, index: bool = False) -> Iterator[tuple[int, str]]:
    """Indexes require a visible label. General link checks include images too."""
    active = section is None
    source = list(visible_lines(text))
    visible = "\n".join(line for _, line in source)
    # Code spans may wrap inside a paragraph. Keep the line numbers for broken-link diagnostics.
    def mask(match: re.Match[str]) -> str:
        return "_" + "\n" * match[0].count("\n")

    masked = "\n\n".join(INLINE_CODE.sub(mask, block) for block in visible.split("\n\n"))
    for (number, _), line in zip(source, masked.split("\n")):
        if section is not None and (heading := HEADING.match(line)) and len(heading[1]) <= 2:
            active = heading[1] == "##" and heading[2].strip() == section
            continue
        if not active or "](" not in line or (index and line.startswith(("    ", "\t"))):
            continue
        for match in LINK.finditer(line):
            if index and (match[1] or not match[2].strip()):
                continue
            target = match[3].strip()
            if target.startswith("<") and target.endswith(">"):
                target = target[1:-1]
            elif " " in target:
                target, _, title = target.partition(" ")
                if index and not re.fullmatch(r"\"[^\"]*\"|'[^']*'", title.strip()):
                    continue
            if target:
                yield number, target


def link_targets(text: str, section: str | None = None) -> set[str]:
    """Keep literal fragment delimiters distinct from percent-encoded path characters."""
    targets = set()
    for _, target in links(text, section, index=True):
        relative, separator, anchor = target.partition("#")
        path = unquote(relative).removeprefix("./")
        if "#" not in path:
            targets.add(path + separator + unquote(anchor))
    return targets


def reference_links(path: Path, section: str | None = None) -> set[str]:
    """A broken anchor cannot satisfy an index, even when the file exists."""
    targets = set()
    for target in link_targets(path.read_text(encoding="utf-8-sig"), section):
        relative, _, anchor = target.partition("#")
        if not relative.endswith(".md") or ":" in relative or Path(relative).anchor:
            continue
        destination = path.parent / relative
        if anchor and (not destination.is_file() or anchor.lower() not in headings(destination)):
            continue
        targets.add(relative)
    return targets
