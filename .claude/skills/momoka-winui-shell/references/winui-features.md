# Applying WinUI features to Momoka

Use this for Momoka-specific defaults. General WinUI 3 / Windows App SDK guidance comes from the installed `winui-app` skill (locate its `SKILL.md` in each client's user skill directory); project UI conventions, motion parameters and the surface inventory are in [前端一致性](../../../../docs/前端一致性.md). Materials have their own [detailed guide](materials.md); the [source routes](gallery-source-map.md) are references, not a standard. The techniques here are defaults to evaluate, not a blanket migration instruction.

## Native controls and command surfaces

| Need | Starting control/pattern | Preserve when adapting | Avoid |
| --- | --- | --- | --- |
| Top-level navigation | NavigationView + Frame, native pane states | Destination, history, focus, pane toggle, account/source identity and capability visibility | A separate custom navigation state that disagrees with Frame; restoring a removed mode without a product decision |
| Page/batch commands | CommandBar with primary and secondary commands | Ordering, labels, accelerators, overflow, disabled/busy state and service guards | A custom StackPanel of buttons solely to recreate built-in overflow |
| Menus / short choices | MenuFlyout; Flyout/TeachingTip for light-dismiss choices | Keyboard navigation, selection semantics, submenu boundaries, dismiss/focus return | A manually positioned Popup with no equivalent focus/accessibility support |
| Editable settings | ToggleSwitch, ComboBox, NumberBox, TextBox and appropriate selectors | Validation timing, draft values, units, error recovery, app/source lifetime | Raw pointer handlers for standard actions; saving invalid half-typed input on every keystroke |
| Confirmation or a substantial form | ContentDialog | Default/cancel/close semantics, focus containment, async submit protection, actual XamlRoot | Treating flyout light-dismiss guidance as authorization to alter dialog semantics |
| Progress / status / failure | ProgressRing/ProgressBar, InfoBar and accessible feedback | Distinguish loading, empty, partial, failure, retry and confirmed success | Hiding a failure or claiming success before a write/queue acceptance is confirmed |
| Selectable rows / high-volume lists | ListView/GridView/ItemsView; ItemsRepeater + VirtualizingLayout when suitable | Selection, keyboard/UIA patterns, realization/recycling, stable item identity | Recreating selection with Border taps; assuming ItemsRepeater supplies ListView selection |

Inspect native templates before overriding: resource aliases often suffice. A template replacement owns the full hover/pressed/checked/disabled/focused/contrast matrix. Keep custom visuals that have a real product purpose, but document where native behavior is retained or replaced. CommunityToolkit.Mvvm serves a different purpose from adding a new visual Toolkit dependency.

## Layout and DPI

Project requirements for narrow windows, breakpoints, focus, text scaling and accessibility are in [前端一致性 §8](../../../../docs/前端一致性.md#8-输入适配与可访问性); the validation matrix owns concrete sizes. Three engineering rules remain here:

- Derive breakpoints from the actual content width after sidebar, padding, title bar and music bar, in DIP. Keep one owner for each derived width/state and notify every dependent binding; do not let several `SizeChanged` handlers rebuild the same tree.
- Each scroll axis needs one clear owner; infinite measurement defeats virtualization. Preserve item identity, selection, anchor and focus on resize, and exercise breakpoint minus one / exact / plus one plus rapid crossings and open popups.
- Use DIP for XAML layout and physical pixels for native HWND geometry/swapchains; conversions belong at a narrow boundary. Monitor scaling and Windows text size are independent tests, and per-monitor DPI changes must update native hit regions, overlays and decode demand without double-scaling XAML.

## Binding, state and code ownership

- Prefer typed `x:Bind` for stable page/VM/template relationships and specify the mode intentionally: default OneTime fits immutable data, not changing playback/draft/availability state. Use `Binding` for a dynamic DataContext when it fits; TwoWay for user-editable state, OneWay for display derived from the source.
- Decide TextBox update timing from the interaction: instant search and a validated numeric draft need different commit rules; `PropertyChanged` on every field is not a universal requirement. Retain dependent notifications, collection identity and incremental updates instead of clearing/refilling for one changed card.
- Keep business commands in services/testable rules and presentation transitions near the UI. Preserve `Attach`, `Release`/`Cancel`/`Dispose`, captured account/source, permission revision, request generation and cancellation checks; a non-null service field does not establish an active page. Defer expensive work with cancellation and owner checks; moving CPU work to `Task.Run` does not make a captured UI object safe.
- Use `x:Load` only after auditing named references and animation targets. Materialize before access, release resources when detached, and keep the static guard in [xaml-pitfalls](xaml-pitfalls.md) green.

## Large collections and images

1. Distinguish network pagination, DTO storage, view-model creation, realized UI elements and decoded image memory; a virtualized panel solves only some of these.
2. Verify a finite viewport and a suitable virtualizing layout. Count realized containers during a deterministic scroll, not just the presence of an ItemsRepeater tag.
3. Attach/detach item work through real item/container ownership (`ElementPrepared`/`ElementClearing`, recycled DataContext, async completions); retest historical Loaded/Unloaded workarounds against the current layout/version.
4. Cap decode requests to intended display size/scale, cancel stale loads, keep bounded caches and release unowned holders. `BitmapSource.PixelWidth` can describe source metadata rather than decoded memory; use the right evidence.
5. Preserve the same item after insertion, removal, paging, sort/filter changes and back navigation; test failed/partial source loads and same-page account changes.
6. Bound long-lived subscriptions and queued dispatcher updates; coalesce repeated notifications where safe; keep heavy I/O, sorting and synchronous waits off the UI thread.
7. Compare CPU/frame time, realized count, allocations/working set and retained images under the same dataset and machine state. WPR/WPA (or an equivalent validated capture) is the evidence; absence of a trace is not an improvement claim.

For the video-library card wall, trace `LibraryCardMetrics.FitWall` → `LibraryViewModel.ResizeGrid` → `CardItem.Resize/RefreshPosterSize`: geometry updates together, while the page defers image-size refresh until resizing has stopped for 120ms. Preserve the visible old bitmap until replacement succeeds, and pass the current card identity to `ImageArrivalFade` so only same-card quality changes skip the arrival fade; retain ownership/cancellation guards and verify real resize continuity separately from offline tests.

## Motion, accessibility and windowing

- Motion families/parameters and input/accessibility requirements are in [前端一致性 §7](../../../../docs/前端一致性.md#7-动效的一致性) and [§8](../../../../docs/前端一致性.md#8-输入适配与可访问性). Reuse existing families and their interruption behavior; do not replace a tested helper just to obtain a native API name. A stable AutomationId is a locator, not an accessible name; a custom item must expose selected/checked/busy/disabled state and collection position.
- Prefer AppWindow and the framework Window where compatible. A main HWND/XAML-island migration is a separate engineering decision: first prove composition, fullscreen, minimize and state restoration can be preserved. Centralize lifetime/activation ownership rather than routing it through page constructors; the current `ActivationListener`, `Program`/`App` and settings hide/close semantics have tests.
- Do not confuse the app's shell `Toast` or Emby server notification settings with Windows App SDK desktop notifications. Any accepted OS notification feature needs foreground/background activation, missing/expired identity, dismissal, opt-out and safe action data; never put credentials or sensitive media URLs in activation payloads.
- Maintain unpackaged x64 unless the user chooses another distribution model. Verify package identity, runtime/bootstrap behavior, merged PRI resources, native assets/licenses and install/update behavior from actual output. Do not adopt Gallery's experimental SDK, broad meta-package or self-contained settings as a side effect of a UI refactor; dependency upgrades follow the separate project procedure.

Use the [validation matrix](../../momoka-verification/references/winui-validation.md), current source and current task requirements to turn these methods into scoped work with measurable exit criteria. Historical phase reports record past evidence rather than an active work plan.
