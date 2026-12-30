---
name: "momoka-winui-shell"
description: "Plan, implement or review Momoka C# and WinUI XAML: native controls, official Microsoft Learn guidance, Mica/Acrylic placement and fallback, themes, DPI, adaptive layout, bindings, virtualization, input, animation and window lifetimes. Use for UI refactoring and feature/settings design; platform-deviation confirmation is governed by CLAUDE.md and docs/rules/架构与代码规范.md. Backend protocol details belong to the server skills."
---

# Momoka — WinUI shell

先适用 [用户自行验收](../../../CLAUDE.md#用户自行验收)。用户明确自行验收时，以下行为测试、最小加载和实窗验证要求不触发；改好直接提供用户所需结果。

Read [CLAUDE.md](../../../CLAUDE.md), [架构与代码规范](../../../docs/rules/架构与代码规范.md) (especially [project configuration checks](../../../docs/rules/架构与代码规范.md#动手前核对项目配置) and [UI material & platform-conflict confirmation](../../../docs/rules/架构与代码规范.md#界面材质与平台冲突确认)), and [前端一致性](../../../docs/前端一致性.md) before proposing or editing a UI change. Versions and runtime behavior come from the current worktree, not old comments or this skill. Enumerate affected views instead of assuming an old inventory is complete.

## Before editing

1. Identify the surface, lifetime, users, input modes and current behavior; trace XAML, code-behind, VM, service and tests only as far as the task needs. Preserve server-specific video-library capabilities and the shared music UI.
2. Classify the change before opening external sources. A new control type, a new gesture/drag/popup/navigation pattern, or replication of third-party UI **requires** the applicable Learn guidance. Text, spacing, color values, reuse of existing project controls/styles/wrappers, and bug fixes that do not change the interaction model follow current project patterns. When external code is actually copied, record its source, version/commit and license under [参考与复刻先读源码](../../../docs/rules/架构与代码规范.md#参考与复刻先读源码). Distinguish technical constraints, official recommendations, supported options and Momoka choices (see [materials §2](references/materials.md#2-technical-support-versus-design-advice)).
3. When a conflict triggers [界面材质与平台冲突确认](../../../docs/rules/架构与代码规范.md#界面材质与平台冲突确认), finish the read-only comparison and present the actual tradeoff before implementation. A general request to modernize does not approve a new deviation or the reversal of an existing product choice.
4. Make the smallest coherent change with its behavioral tests. Preserve Attach/identity/cancellation ownership, stable collections, input semantics and settings migrations. Avoid mechanical replacement just to increase the count of native APIs.
5. For a new control base style, a key resolved across resource dictionaries, or a dictionary load-order change, trace the actual application/page/theme resource scope rather than assuming a key in SDK generic.xaml is public. Follow [the high-risk XAML minimum-load rule](../../../docs/rules/验证与交付.md#四道闸门与日常交付): instantiate the affected production view/dialog and apply its template in anonymous isolation. Compilation or text contracts do not establish resource lookup.

Module or cross-layer reviews start from [架构总览](../../../docs/架构总览.md); file roles are in [源码结构](../../../docs/源码结构.md), and the [document map](../../../docs/架构总览.md#14-文档地图) lists existing feature, animation, sticky-header and image-search notes. Maintain or retire those notes under [the documentation policy](../../../docs/rules/协作与文档.md#文档查阅与维护).

## Read by task

| Task | Required reference |
| --- | --- |
| Mica, Acrylic, transparency, materials on any surface, fallback or backdrop settings | [Detailed materials guide](references/materials.md), then the affected entries of the [WinUI validation matrix](../momoka-verification/references/winui-validation.md) |
| Choose controls, adapt window sizes, DPI/text scaling, keyboard/Narrator, motion, deployment | [WinUI feature guidance](references/winui-features.md) |
| DI, view models, bindings, source-linked contracts or moving business rules | [Architecture and binding ownership](references/architecture.md) |
| Async paging, session changes, settings reentry, startup or report completion | [Page lifetimes and regression contracts](references/page-lifetimes.md) |
| Capability visibility, dialog dismissal, images, namescopes, recycling or popup geometry | [Measured XAML pitfalls](references/xaml-pitfalls.md) |
| Plan further UI work | Start from the current request and source; use the [validation matrix](../momoka-verification/references/winui-validation.md) for the affected surface as needed. |

## Capability-dependent visibility

Product policy and search-source exceptions are in [架构与代码规范](../../../docs/rules/架构与代码规范.md#功能可用性与显隐). Read the [implementation and failure cases](references/xaml-pitfalls.md#capability-dependent-visibility), then the [runtime validation](../momoka-verification/SKILL.md#capability-dependent-visibility). Preserve command-side guards as well as UI hiding.

## Dialogs close on outside click

This is an existing Momoka requirement, not a claim about default ContentDialog behavior. [DialogChromeTests](../../../tests/Momoka.Tests/DialogChromeTests.cs) pins the shared surface, the per-concrete-type registration and the overlay wiring; read [the measured overlay lifecycle](references/xaml-pitfalls.md#dialogs-close-on-outside-click) before touching `DialogDismiss`. Changing this behavior requires the policy decision first; retaining it does not authorize additional custom modal behavior.

## Themes and material ownership

Read [materials](references/materials.md) before touching a brush or backdrop. Keep first-frame `Palette.xaml` values aligned with `ThemeHost` updates to `Dark` and `Light`. `HighContrast` uses system roles. The [appearance contract](../../../docs/前端一致性.md#25-色彩和主题角色) covers system, light and dark modes with shared or separate colors and typography. Use `AppearancePalette` for previews and runtime colors. The legacy palette catalog remains available for migration and diagnostics. Controller attachment, the system fallback and a presenter's XAML solid fallback are three separate results; diagnostics are not pixel evidence. A XAML material must not be assumed to sample native mpv video or a WebView surface. Use [momoka-playback](../momoka-playback/SKILL.md) for the integrated/standalone and backend boundaries; do not restore the retired timeline capture/blur chain as a side effect of UI modernization, and do not add a second global-opacity multiplier.
