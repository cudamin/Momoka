"""Check shared visual roles across library, detail and poster families.

Run: py tools/check-frontend-families.py
Test: py tools/test_frontend_families.py
Only reads source files. Matching references prove wiring, not rendered appearance.
"""
from __future__ import annotations

import argparse
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

UI = "http://schemas.microsoft.com/winfx/2006/xaml/presentation"
XAML = "http://schemas.microsoft.com/winfx/2006/xaml"
LOCAL = "using:Momoka.Shell.Views"
NAME = f"{{{XAML}}}Name"
KEY = f"{{{XAML}}}Key"
SHELL = Path("src/Momoka.Shell")

# Compare the same role, including absent overrides, instead of pinning old values.
# MaxLines, poster Padding and other content/layout differences are deliberately absent.
ROLES = (
    ("库页签轨道", ("Style", "Background", "Padding", "CornerRadius"), (
        ("LibraryPage", "LibrarySectionsSurface"), ("MusicLibraryPage", "SectionSurface"),
        ("MoviePilotSubscriptionsPage", "TabSurface"))),
    ("库页签选中表面", ("Background", "CornerRadius"), (
        ("LibraryPage", "SectionPill"), ("MusicLibraryPage", "SectionPill"),
        ("MoviePilotSubscriptionsPage", "SectionPill"))),
    ("详情标题", ("Style", "FontFamily", "FontSize", "FontWeight", "LineHeight"), (
        ("DetailPage", "TitleText"), ("MoviePilotSubscriptionPage", "MediaTitle"))),
    ("详情封面", ("CornerRadius",), (
        ("DetailPage", "PosterSurface"), ("MoviePilotSubscriptionPage", "DetailPosterSurface"))),
    ("海报外框", ("Style", "CornerRadius"), (
        ("PosterCard", "Art"), ("MoviePilotSubscriptionPoster", "Art"))),
)
FAMILIES = {
    "库列表": ("LibraryPage", "MusicLibraryPage", "MoviePilotSubscriptionsPage"),
    "媒体详情": ("DetailPage", "MoviePilotSubscriptionPage"),
    "海报卡": ("PosterCard", "MoviePilotSubscriptionPoster"),
}
RESOURCE = re.compile(r"\{(?:StaticResource|ThemeResource)\s+([^{}\s]+)\s*\}")
THEME_RESOURCE = re.compile(r"\{ThemeResource\s+([^{}\s]+)\s*\}")
PACKAGE_DICTIONARIES = {"CommunityToolkit.WinUI.Controls.Segmented"}


def normalize(node: ET.Element):
    """Ignore attribute order/formatting without dropping actual property values."""
    return (node.tag, tuple(sorted(node.attrib.items())), (node.text or "").strip(),
            tuple(normalize(child) for child in node))


def property_value(node: ET.Element, name: str):
    elements = [child for child in node if child.tag.rsplit("}", 1)[-1].endswith("." + name)]
    return node.get(name), tuple(normalize(child) for child in elements)


def check(root: Path) -> tuple[list[str], dict[str, list[str]]]:
    # Match resolved dictionary paths even when TEMP uses a Windows short name.
    root = root.resolve()
    failures: list[str] = []
    cache: dict[Path, ET.Element | None] = {}

    def read(path):
        if path not in cache:
            try:
                cache[path] = ET.parse(path).getroot()
            except FileNotFoundError:
                failures.append(f"缺少前端家族文件：{path.relative_to(root).as_posix()}")
                cache[path] = None
            except (ET.ParseError, OSError) as error:
                failures.append(f"无法解析 {path.relative_to(root).as_posix()}：{error}")
                cache[path] = None
        return cache[path]

    def resources(path, container, visited):
        identity = (path, id(container))
        if identity in visited:
            return []
        visited.add(identity)
        result = []
        source = container.get("Source") if container.tag == f"{{{UI}}}ResourceDictionary" else None
        if source:
            relative = source.removeprefix("ms-appx:///")
            target = ((root / SHELL / relative) if source.startswith("ms-appx:///") else path.parent / source).resolve()
            if not target.is_relative_to((root / SHELL).resolve()):
                failures.append(f"资源字典超出 Shell：{path.relative_to(root).as_posix()} → {source}")
                return result
            if not target.is_file() and source.startswith("ms-appx:///") and relative.split("/")[0] in PACKAGE_DICTIONARIES:
                return result
            contents = read(target)
            if contents is not None:
                result.extend(resources(target, contents, visited))
        for node in container:
            if node.tag in {f"{{{UI}}}ResourceDictionary", f"{{{UI}}}ResourceDictionary.MergedDictionaries",
                            f"{{{UI}}}ResourceDictionary.ThemeDictionaries"}:
                result.extend(resources(path, node, visited))
            elif node.get(KEY):
                # A resource's own template/resources belong to another lookup scope.
                result.append((path, node))
        return result

    application = read(root / SHELL / "App.xaml")
    shared = {}
    if application is not None:
        for container in application:
            if container.tag.endswith(".Resources"):
                for _, node in resources(root / SHELL / "App.xaml", container, set()):
                    shared.setdefault(node.get(KEY), []).append(node)

    def consumed_resources(direct):
        # StaticResource is resolved where its shared definition lives. ThemeResource
        # dependencies can be re-evaluated at the consuming element's local scope.
        result, visited = set(direct), set()
        pending = list(direct)
        while pending:
            key = pending.pop()
            if key in visited:
                continue
            visited.add(key)
            for definition in shared.get(key, []):
                source = ET.tostring(definition, encoding="unicode")
                result.update(THEME_RESOURCE.findall(source))
                pending.extend(RESOURCE.findall(source))
        return result

    for role, attributes, members in ROLES:
        nodes = []
        for view, name in members:
            path = root / SHELL / "Views" / f"{view}.xaml"
            tree = read(path)
            if tree is None:
                continue
            found = [node for node in tree.iter() if node.get(NAME) == name]
            if len(found) != 1:
                failures.append(f"{role}：{view}#{name} 应唯一，实际 {len(found)} 个")
                continue
            nodes.append((f"{view}#{name}", found[0]))
            references = consumed_resources({match for attribute in attributes
                                            for match in RESOURCE.findall(str(property_value(found[0], attribute)))})
            parents = {child: parent for parent in tree.iter() for child in parent}
            owner = found[0]
            while owner is not None:
                local_resources = [child for child in owner if child.tag.endswith(".Resources")]
                for container in local_resources:
                    for dictionary, node in resources(path, container, set()):
                        if node.get(KEY) in references:
                            failures.append(f"{role}：{view}#{name} 的共享资源 {node.get(KEY)} 被局部字典遮蔽："
                                            f"{dictionary.relative_to(root).as_posix()}")
                owner = parents.get(owner)
        for attribute in attributes:
            values = [(label, property_value(node, attribute)) for label, node in nodes]
            if values and any(value != values[0][1] for _, value in values[1:]):
                detail = "；".join(f"{label}={value!r}" for label, value in values)
                failures.append(f"同族 {role}.{attribute} 接线不一致：{detail}；请同步共享角色及订阅库调用者。")

    scopes = {}
    for family, members in FAMILIES.items():
        pending = list(members)
        visited = set()
        while pending:
            view = pending.pop()
            if view in visited:
                continue
            visited.add(view)
            tree = read(root / SHELL / "Views" / f"{view}.xaml")
            if tree is None:
                continue
            for node in tree.iter():
                if not node.tag.startswith(f"{{{LOCAL}}}"):
                    continue
                child = node.tag.split("}", 1)[1]
                # Attached property elements are not controls. Code-only controls have no XAML to expand.
                if "." in child:
                    continue
                path = root / SHELL / "Views" / f"{child}.xaml"
                if path.is_file() or not path.with_suffix(".cs").is_file():
                    pending.append(child)
        scopes[family] = sorted(visited)
    return sorted(set(failures)), scopes


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1])
    args = parser.parse_args()
    failures, scopes = check(args.root)
    for family, members in scopes.items():
        print(f"前端复核范围 [{family}]：{'、'.join(members)}")
    for failure in failures:
        print(f"[失败] {failure}")
    print(f"前端页面家族：{len(ROLES)} 个共享角色，{len(failures)} 个问题；仅验证接线，画面和交互仍按运行验收。")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    raise SystemExit(main())
