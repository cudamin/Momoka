# Mica, Acrylic and surface composition

Read for every material/background change, including a new opacity slider or a restyled control. Project rules live in [CLAUDE.md](../../../../CLAUDE.md) and [前端一致性](../../../../docs/前端一致性.md); evidence sources and the Gallery revision are in the [source map](gallery-source-map.md). This guide specifies selection, implementation and verification methods. It does not silently authorize replacing existing product choices.

## 1. Name the material correctly

| Material | What it renders | Intended starting point | What it does not establish |
| --- | --- | --- | --- |
| Mica / MicaKind.Base | An opaque, theme-aware foundation derived from desktop wallpaper | Long-lived application/settings window foundation; let it remain visible around content and in the title region | It is not live frosted glass over other windows, and does not blur an application's poster or video behind a control. |
| Mica Alt / MicaKind.BaseAlt | A different Mica foundation treatment, providing stronger differentiation for layered/tabbed chrome | A hierarchy needing distinction between title/tabs/command areas and content | It is not exclusively legal for tabbed applications, and not a fixed brightness/opacity formula. Verify both themes and actual wallpaper. |
| Desktop Acrylic / DesktopAcrylicBackdrop | System background Acrylic, with translucency, blur, tint and texture | Transient menus, flyouts and appropriate light-dismiss surfaces | A public API allowing it on a Window does not make it the recommended background for a large permanent application. |
| In-app Acrylic / AcrylicBrush | Frosted material sampling content behind it within the XAML composition context | Overlaid supporting panes where preserving underlying page context is useful | In WinUI 3 it has no UWP BackgroundSource switch and does not promise sampling of unrelated HWNDs, WebView2 or an mpv swapchain. |
| Solid or low-opacity theme brush | A painted color layer, possibly alpha-blended | Content cards, persistent panes, controls, readable text surfaces and deterministic fallback | A translucent SolidColorBrush alone is neither Mica nor Acrylic. |
| Scrim/gradient or image blur | Contrast support over known image/video content | Hero captions, playback controls, transitions where the content source is known | A processed bitmap or blurred screenshot is an application effect, not evidence of a system material. |

Mica's wallpaper personalization can be subtle. Do not increase layers or disable fallback just because a screenshot looks nearly solid. `MicaBackdrop` being assigned proves configuration, not current pixels or the absence of an opaque covering layer.

## 2. Technical support versus design advice

Use these labels in a proposal:

- **Technical constraint:** the target/API/version/compositor cannot do the requested operation. Confirm with the actual package and implementation. User agreement cannot make an unsupported combination work.
- **Official recommendation:** technically possible, but Microsoft recommends a different usage. Present the reason and ask under CLAUDE before adopting the conflicting request.
- **Supported option:** a documented choice such as controller tint/luminosity or unpackaged deployment. Assess costs; a non-default value is not automatically against guidance.
- **Momoka choice:** product-specific behavior, defaults or retained workaround. Identify its scope and history; it is not a Microsoft rule.
- **Unverified:** incomplete/version-conflicting evidence. Investigate or use a supported alternative; do not invent certainty.

### Version-sensitive local backdrops

The older Mica design page says "Don't apply backdrop material to a UI element" and "Don't apply backdrop material more than once in an application." The newer system-backdrop documentation describes `SystemBackdropElement` for a bounded card/panel and explicitly allows coexistence with a window backdrop, stating Windows App SDK 2.0 or later. Gallery demonstrates the element. Read the new API as an explicit supported mechanism; do not turn the older broad recommendation into a permanent API prohibition.

For the 2026-11-12 planning base, public `SystemBackdropElement`, `SystemBackdrop` and `CornerRadius` members were found by metadata inspection in Momoka's restored WinUI 2.3.9 `.winmd`; its XML comments did not list the type. This establishes a reference API, not successful rendering in Momoka. The framework source at `2a73274618c3f1042ee617dca5f64be782f93261`, `controls/dev/SystemBackdropElement/SystemBackdropElement.cpp`, sizes a placement visual, applies a rectangular/corner clip and connects/disconnects its target with lifecycle. That framework revision is not proven to be the exact installed binary source.

Use a bounded system backdrop only for an identified need after checking package, target, theme propagation, lifetime, clipping and cost. Avoid instantiating one controller/target for every recycled poster; its existence does not make per-card Mica or a wall of Acrylic the preferred design. Gallery's note says theme changes come from app/OS changes, not arbitrary parent `RequestedTheme`; Momoka's custom role updates therefore need an explicit runtime test.

## 3. Surface choices live in 前端一致性

Use [前端一致性 §3](../../../../docs/前端一致性.md#3-材质与表面分层) as the authority for project surfaces: it names the actual brushes/styles for the main window, page root/sidebar, settings window, cards, buttons/closed selectors, dialogs, standard flyouts/menus, the detail More menu exception, playback surfaces and high contrast. Do not infer a material from an old resource name or from Gallery; read the actual control Background -> style/template -> local resource -> theme resource -> runtime override -> system fallback.

On 2026-11-28 the user chose a semi-transparent overlay for detail action buttons and closed selectors and retired the button Acrylic option. See the [original decision](../../../../PROGRESS.md#2026-11-28-详情按钮改为半透明叠层按钮亚克力档退役主树-master已合并待统一验证).

- An opaque child does not disable a window backdrop; it covers the result. Count visual layers before changing opacity.
- Controller attachment, the system fallback and a presenter's XAML solid fallback are separate results; a log that says "solid fallback" is not proof a brush was painted.
- A XAML material cannot sample native mpv or WebView pixels; do not restore the retired timeline capture/blur chain.
- Keep title-bar/caption colors coherent with actual theme and activation; do not set input-active true forever to keep a material bright.
- A direct solid fallback can be the right product choice; Gallery's Mica -> Acrylic -> solid chain is an example, not a requirement.

## 4. Selecting and wiring the API

General framework setup and samples are in the `winui-app` skill and the [source map](gallery-source-map.md). Momoka-specific implementation rules:

- **Framework Window:** confirm the owner really is `Microsoft.UI.Xaml.Window`; prefer its `SystemBackdrop` with MicaBackdrop/DesktopAcrylicBackdrop when the scenario fits. Use per-window state: a second window must not move the first window's controller/target or assume the same `XamlRoot`.
- **HWND/XAML island:** read `Windowing/HostWindow.cs`, its `DesktopWindowXamlSource`, DWM attributes, `ApplyBackdrop`, `UseBackdrop` and `VideoVisible` with `CompositionVideoTarget`. Apply the backdrop to the real supported target; do not paste `Window.As<ICompositionSupportsSystemBackdrop>()` into a host that is not that object. Keep native frame treatment separate from client layers and playback visuals; old comments about a child video HWND may describe retired pipelines. A framework-Window migration needs a focused compatibility investigation for composition, resizing, fullscreen, HDR/color and state restoration; do not bundle it into a brush cleanup.
- **Custom controller:** check `MicaController.IsSupported`/`DesktopAcrylicController.IsSupported`; use a valid `ICompositionSupportsSystemBackdrop` target and the UI-thread dispatcher queue. Create/configure, add the target, set `SystemBackdropConfiguration` from real active/theme/high-contrast state. In a SystemBackdrop subclass, assess the framework default configuration before building a parallel observer system. A failed attachment cannot count as success. Store removable handlers; repeated open/switch must not accumulate subscriptions. On disconnect, remove the target, release configuration, unsubscribe and dispose exactly once; never share a controller across unrelated lifetimes just because the brush color matches. Custom tint/luminosity/fallback properties transfer theme adaptation to you; `configuration.Theme` does not restore stock defaults. For menus, track each connected target and nested popup and verify open -> close -> reopen plus theme changes while open.
- **In-app AcrylicBrush:** prefer the installed theme resource over a hardcoded UWP name; require a real XAML background behind it. Scope a custom brush to the component, with theme-aware `TintColor`, readable `FallbackColor` and disabled/high-contrast resources. Do not add UWP's `BackgroundSource=HostBackdrop`; background/system Acrylic uses the controller route. Test animation/scroll/repeated containers for GPU cost.

`MaterialLifecycleTests` exercises the controller/fallback contract with inert framework boundaries; still keep the ownership rules above, because the fixture is not real GPU/power/pixel evidence.

## 5. Parameters: what each setting actually controls

| Property | Meaning / default ownership | Implementation precautions |
| --- | --- | --- |
| MicaKind Base / BaseAlt | Selects a system Mica treatment | Start with the system choice, not a hand-built imitation. Compare hierarchy rather than assigning a universal transparency percentage. |
| DesktopAcrylicKind Base / Thin | Selects a system Acrylic treatment | "Thin" is a supported appearance variant, not a guarantee of readable text or lower GPU cost. |
| TintColor | Color contributing to the material's tint | Alpha participates in some brush calculations; inspect the implementation. Use theme roles and test all states. |
| TintOpacity | Strength of the color tint | Typical API input range is 0–1; verify setters/clamping and reject invalid saved values. It is not whole-element opacity. |
| AcrylicBrush.TintLuminosityOpacity | Explicit luminosity tint setting; nullable behavior allows system-derived treatment when unset | Do not confuse it with `controller.LuminosityOpacity`. Reset must distinguish "unset/system-derived" from numeric zero. |
| Controller.LuminosityOpacity | Controller's luminosity treatment | Once custom properties are set, manually maintain their theme values as the implementation guide requires. |
| FallbackColor | Color shown when material effects cannot/should not render | Treat it as a first-class state, with sufficient foreground contrast and an appropriate solid appearance. A transparent fallback can defeat readability. |
| Brush.Opacity / UIElement.Opacity | Opacity of the whole brush/element; element opacity includes descendants | Not a material tint control. Lowering an entire button's opacity also fades its label/focus cues; do not label it "Acrylic tint." |
| AlwaysUseFallback, where supported on AcrylicBrush | Forces the brush's fallback for a deliberate scenario | Useful for a controlled fixture or product fallback; it is not proof of actual battery-saver/system-policy behavior. |

The API supports custom settings; exposing every parameter as a product preference is a separate usability decision. Group only settings the user can understand, hide ineffective dependents under CLAUDE and preserve saved values when hiding. A reset must return to the real chosen default, not the last previewed value; temporary previews use isolated/app-owned state and must not silently persist. `AlwaysUseFallback=false` does not override the system's decision to disable effects; it only stops explicitly forcing the brush to fallback.

Do not use a formula such as `(1 - luminosity) * (1 - tint)` as an exact Acrylic transparency or contrast measurement. The inspected framework [AcrylicBrush.cpp](https://github.com/microsoft/microsoft-ui-xaml/blob/2a73274618c3f1042ee617dca5f64be782f93261/controls/dev/Materials/Acrylic/AcrylicBrush.cpp) combines tint, luminosity, blur/noise and blending; system materials are composited effects. A tint number and a screenshot sample answer different questions. The bounded-material lifecycle reference is [SystemBackdropElement.cpp](https://github.com/microsoft/microsoft-ui-xaml/blob/2a73274618c3f1042ee617dca5f64be782f93261/controls/dev/SystemBackdropElement/SystemBackdropElement.cpp).

Current Momoka canvas/sidebar alpha constants and `DetailMenuBackdrop`'s 0.65/0.45 are application choices, not Microsoft recommendations. First-frame `Palette.xaml` values and `ThemeHost` updates must agree; do not add an independent "global opacity" setting that multiplies the same layers again.

## 6. System states and fallback

| Condition | Required engineering behavior | Evidence limitation |
| --- | --- | --- |
| Light/dark/system mode and Momoka palettes | Readable background, foreground, borders, selected/hover/pressed states and caption buttons | Exercise the shipped dark/light/system selection modes across the five fixed dark palettes and `SystemLight`; label any synthetic fixture as a fixture rather than a product mode. |
| High contrast | System foreground/background/highlight roles; no forced decorative tint defeating contrast | A nonempty HighContrast dictionary does not prove every popup/custom controller uses it. |
| Transparency effects off | Respect the actual API/system fallback, maintain contrast | Do not force active material or fake blur to defeat the preference. A simulated bool is only logic coverage. |
| Inactive desktop window | Preserve the system's material policy and readable controls; restore on reactivation | Background Acrylic and in-app Acrylic need not behave identically. |
| Battery/energy saver | Respect the API's actual policy; verify Acrylic fallback and observe Mica separately | Older Mica design docs list a solid fallback in Battery Saver; the newer material API overview says Battery Saver disables Acrylic while Mica is unaffected. Record OS/build/API and actual result; do not hardcode one universal Mica outcome from conflicting pages. |
| Windows version/support unavailable, low-end GPU, remote session | Functional readable fallback; no crash/retry loop or transparent unreadable window | Different APIs/support checks have different limits. In-app Acrylic, Mica and bounded system backdrop are not interchangeable. Record untested environments. |
| Resize/DPI/monitor move | Correct bounds, clip, corner scaling, text and input-region alignment; no stale backdrop target | A static screenshot on one monitor does not prove transitions between scales. |
| Hidden/minimized/closed/rapidly reopened window or popup | No orphan target/controller/observer; correct material on reopen | Checking `Dispose` source alone does not establish no runtime leak. |
| Video active then stopped | Video pixels and controls remain correct; browsing material restored according to current state | Integrated local probes do not validate standalone uosc or external-mpv behavior. |

An explicitly chosen application policy may use a more conservative solid background, for example during energy saver. Treat that as an application feature with its own decision and tests, not a correction to a supposed universal OS rule. It must still respect transparency-off/high-contrast choices, and no energy saving can be claimed without measurement.

Never change the user's global Windows accessibility/power settings silently for a screenshot. Prefer an isolated fixture for application logic; when real system-state verification is needed, use an agreed test environment or ask for the required change and record what was actually exercised.

## 7. Combinations to reject or pause

- Reject a nonexistent API/unsupported target rather than manufacturing a successful fallback claim. Offer a supported route and its visual difference.
- When no valid informed confirmation already covers the same proposal, scope and conditions, pause for the user's choice before using Desktop Acrylic as the entire long-lived app background, tiling adjacent frosted panes, or placing low-contrast accent text over Acrylic contrary to design guidance. Reuse a still-valid confirmation under CLAUDE.
- Do not layer blur-on-blur merely to intensify an effect. Inspect native template Acrylic, custom backdrop, solid overlay and element opacity separately.
- Do not create decorative geometry that steals hit testing, clips focus, hides a disabled state, makes a dialog click-through or allows unsafe activation behind a modal surface.
- Do not use a material change to reinstate removed themes, restore the retired video-sampling timeline, upgrade to experimental packages or alter server-side settings.
- Do not categorize a normal documented controller parameter, Mica Alt on a nontabbed window, or a correctly supported SystemBackdropElement as impossible solely from an old broad recommendation.

## 8. Verification and change record

`MaterialLifecycleTests` exercises the real controller/fallback paths with inert framework boundaries: unsupported runtime, initialization failure, `AddSystemBackdropTarget` returning false, same-intent retry, transparency off, Remove/Dispose failures, theme changes while open, per-target menus and the XAML solid presenter. Read it before editing that ownership; it enforces attach/cleanup/retry rather than leaving those steps as prose. `SettingsAppearanceTests` covers the copied canvas/caption observation flow.

One distinction is not test-verifiable: `DetailMenuSurface`'s target interface takes `Windows.UI.Composition.CompositionBrush`, while the XAML compositor returns `Microsoft.UI.Composition` objects. Identical short names do not make them ABI compatible; Momoka uses the XAML fallback without an unverified compositor bridge, and establishes the opaque fallback before querying system colors.

`SettingsAppearanceTests` and the anonymous system-window probe verify control flows and real OS caption/canvas states. Neither is full self-check, GPU/power, accessibility or exact-binary framework-source proof.

Use the detailed [WinUI validation matrix](../../momoka-verification/references/winui-validation.md). For a material change record the surface and owner, background source, selected API/version, template/resource layers, default and overridden properties, lifecycle/fallback behavior, official rationale or confirmed deviation, and current screenshots/measurements.

At minimum inspect initial render, theme change, active/inactive state, fallback, repeated opening/closing, relevant sizes/scales, text and input states. For pictures/video include dark, bright and busy synthetic/local content. Use real screen captures for system material; `RenderTargetBitmap` does not prove desktop composition. Match screenshots to the executable/commit and environment. Tests of tint constants, resource keys or mocked policy cannot be reported as actual material, GPU, power or accessibility verification.
