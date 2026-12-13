# Measured mpv/libass pitfalls and user rulings

Probe-verified behavior and dated decisions. The main skill keeps the one-line rules; do not re-derive these defaults from the manual or old comments.

## Subtitle appearance

- **One writer per option.** `MpvOutputOptions.SubtitleAppearance` is the single appearance writer; `Build` adds the two launch-only options (`sub-codepage`, image-sub stretch). Do not add a second path for `sub-font`; `FontFamilies.Resolve` decides 「族名还是文件路径」.
- **Live changes must reach the playing film.** On a running player "don't send it" means "keep what I sent a minute ago", so a row returned to 「不设置」 must ask mpv for its default. `SubtitleStyleOptions` is the reset list; a test asserts it covers everything `SubtitleAppearance` can emit.
- **`sub-ass-override` defaults to `scale`, so ASS/SSA ignores font, size, bold, colour, outline, shadow and plate.** Only `sub-scale` gets through. That emptied nine rows of the 字幕 card for fansubbed releases; 设置 → 字幕 → 外观应用范围 = 强制 sends `force`. A PGS/VOBSUB track is a picture and takes none of them either way.
- **Box styles are not interchangeable.** `opaque-box` uses outline-coloured boxes per line plus back-coloured shadow boxes; `background-box` wraps all lines, uses back colour, and uses the shadow offset as padding. Empty back colour uses black but keeps the chosen opacity. Preview is an approximation: test two different-length lines against libass, not old preview assertions.
- **Lifecycle is part of subtitle correctness.** Restore/import must push appearance like individual edits. Inline switching resets main visibility and secondary selection/visibility/delay/position/style; bare mpv does not. `--probe-subtitles` uses isolated defaults and fake operations; limits are in `docs/开发与验证.md`.

## Ask the shipped libmpv, not the manual

- `option-info/<name>/default-value` and `/choices` are readable off a bare context (no file, no window). That is how these were pinned and how three stale comments were caught: `sub-font-size` is 38 (not 55), `sub-border-size` is 1.65 (not 3), `sub-codepage` is `auto`.
- To inspect subtitle rendering use `vo=null` plus `screenshot-to-file … subtitles`; `vo=image` writes the bare frame with no subtitles.
- **Do not trust a property-existence claim because it sounds plausible.** "The properties do not exist until a frame is decoded" sat in the aspect-poll comment for months; a 404'd or remuxed file never exercised it.

## Subtitle codepage

- **字幕编码 defaults to 自动识别, not `gb18030`** (schema v11 clears a stored `gb18030`). Naming a codepage switches mpv's detection off; the old default read Big5 繁体 as 简体 and produced mojibake, while detection handles GBK identically. Measured both ways, 2026-09-05.

## Volume and audio devices

- **The volume ceiling is `AudioSettings.MaxVolume` = 130**, also mpv's own `volume-max` default. Video never sends `volume-max`, so the ceiling has no second source; music sends its own `volume-max=100`, and tests keep that out of video.
- `MpvOutputOptions` sends `volume` only when `>= 0 and <= MaxVolume and not 100`. The old `< 100` test sent nothing for a stored 130, so mpv started at 100 while the slider showed 130. The upper bound is not a duplicate clamp: a value above mpv's `volume-max` makes `mpv.exe` exit.
- **`AudioDeviceCatalogue` opens a throwaway libmpv handle purely to read `audio-device-list`** (`video=no`, `vo=null`, no window), then terminates it. It is a concrete class because it has one public method.
- `AutoDevice` is `"auto"`, mpv's always-first entry; `Selectable` filters it so the empty-string 「跟随系统默认设备」 row is the only one with that meaning. A stored `"auto"` normalises to empty in migration.
- `UsableDevice` returns mpv's spelling when the stored device exists, otherwise empty. This is the settings page's promised fallback (2026-09-30), not the kernel's. The kernel reports `Could not open/initialize audio device -> no sound` and `forced with the --audio-device option … Try unsetting it`.
- **`LibMpvNodes` is the one reader of mpv node trees** (`track-list`, `audio-device-list`). Three invisible traps: an int64 lives *in* the union, not at what it points to; a flag is a 4-byte int whose upper half is leftover heap; map keys/values are parallel arrays. It also owns the free.
- **`PlaybackService.AudioDeviceInUse` records the requested value plus the active output driver, not the Windows endpoint.** `NoteAudioDeviceAsync` polls `audio-device` and waits for `current-ao`; `auto（wasapi）` identifies neither headphones nor speakers. Label diagnostics 「请求值与驱动」; do not infer endpoint selection from launch options.

## Screenshots

- `PlaybackPlanner.ScreenshotDirectory` comes from `AppPaths.ResolveScreenshotDirectory` (`MpvSettings.ScreenshotDirectory`, falling back to the app-data `screenshots` folder). Changing the setting calls `PlaybackService.ApplyScreenshotDirectoryAsync` for current playback.
- **User rulings 2026-10-11** (「参考文档新增自定义选项」, then 「默认要用png」「PNG（默认）排第一个 jpg第二webp第三，另外两个删掉」「jpg呢？不用压缩吗？」 plus lossless hiding):
  - Default PNG; catalogue exactly PNG（默认）/ JPG / WebP; jxl/avif removed, stored value normalises back to png.
  - WebP reveals 无损（default off）/ 质量（85）/ 压缩（6）; 无损 on hides the quality/compression pair.
  - JPG reveals 质量（default 100 = the reference preset; mpv's own is 90）.
- `MpvBaseline.ScreenshotOptions` owns clamps, format normalisation (unknown/removed → png, never mpv's jpg) and `ToMpvOptions()`: WebP trio only under webp (lossless still sends quality/compression because a live push's 「don't send」 keeps last minute's); jpeg quality only under jpg; tag-colorspace always. Launch options and `ApplyScreenshotOptionsAsync` both consume it; `SettingsMigration.Normalize` clamps with the same constants, because an out-of-range value makes external `mpv.exe` refuse to start. Conditional rows rebuild via the same after-hook as 渲染管线.
- A format mpv cannot tag (or tagging off) is converted to sRGB before writing, so HDR stills come out sRGB.
- **`MpvBaseline.ScreenshotTemplate` is a constant**: `%{media-title}-%wH.%wM.%wS.%wT-%n`. mpv expands the title at shutter time from `force-media-title` (the same OSD headline, so an inline switch needs no rewrite) and sanitises `: / ?` → `_`, verified against the shipped DLL. The dot timecode is the preset's `%P` with Windows-illegal colons respelled; `%n` hunts a free name when a paused film's millisecond timecode ties. Constant means it sits in the launch baseline and the old per-file rewrite list is retired.
- Confirm the screenshot command's result; do not assume a file was saved.

## Video and window

- `FillWideSources` sends `panscan=1.0` only when `AspectRatio > MpvOutputOptions.WideAspect` (1.79). A 16:9 file would just be cropped; 1.79 also served the subtitle-stretch line — both mean "the picture does not fill this frame".
- `OutputWatch` / `ShaderSurface` report physical pixels. If a size cannot be read, log one line and **do not remember the monitor resolution as a known size**.
- **Never use `dwidth`/`dheight` to shape the window.** They are VO-level and fall back to the output size:
  - 2026-09-12 上下黑边: a slowly decoding mp4 answered the aspect poll with the window's shape.
  - Gating on `video-params/w` did not prevent the 2026-11-01 recurrence at `playback-restart`: the gate passed while `dwidth`/`dheight` answered 0.889 for a 16:9 film (a 1230×1384 window), and `FitToPicture` made the window that tall with black bands.
  - `ApplyAspectAsync` now reads `video-params/aspect` (fallback `video-params/w`/`h` + `par`; explicit `video-aspect-override` wins) and still waits for `video-params/w`. Don't reintroduce the display pair; `PlaybackTests` has a source guard.

## Custom mpv.conf

- Playback normally starts with `--no-config` / `config=no`. Built-in playback can opt into **自定义 mpv.conf** under 设置 → 播放器.
- `MpvCustomConfig` stages the file and includes, expands `~~/` against its directory, and removes host-owned transport, logging, history, scripts and window-contract options from every profile; mpv parses the rest. The file overrides planner options, then Momoka applies UI, per-file state and the required pipeline contract.
- The card is shown for built-in only (`IsBuiltInBackend`, user ruling 2026-10-16). Inside it only **standalone** is usable (`IsAvailable`): integrated shows a fixed-off read-only row, external hides the card and ignores the saved preference.
- Custom sessions restart on episode changes so conditions/file edits reload; staged includes live until native handle destruction. No automatic `input.conf` or script-directory loading; switch and path default off/empty and do not reuse retired `ConfigPath` fields.
