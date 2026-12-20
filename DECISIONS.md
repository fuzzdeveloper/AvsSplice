# Key decisions

Current choices worth preserving, not a feature history or roadmap. Behaviour is in
[DESIGN.md](DESIGN.md); code locations are in [IMPLEMENTATION.md](IMPLEMENTATION.md).

## Platform and rendering

- Windows x64, .NET 10/WPF and AviSynth+ C API interface 11. The C API avoids C++ ABI
  coupling; out-of-process preview isolates plugin crashes from the editor.
- `.avsproj` is the editing format; readable `.avs` is the render format. Preview uses
  the same composition as export, with display conversions outside generated output.
- Preview playback runs an invisible animation so WPF composites every vsync. WPF renders
  on demand; without a continuous change, frame presentation drops and stutters even when
  decoding and UI work are fast.
- Generated names use `avssplice_` and sanitized file stems/group labels. Timeline
  bodies use implicit `last`, chained expressions and non-nested joins; group media
  dependencies are explicit parameters, not globals that leak into imported scripts.
- Project files are unreleased: avoid speculative compatibility machinery, while
  retaining explicit saved choices and the load normalization already required by code.

## Timing, sources and composition

- Store times as project frames at rational fps, with inclusive In/Out. Mixed-fps/VFR
  video loads at project fps by timestamp; no pre-conversion or per-media fps overrides.
- Source loader is project-wide FFMS2 or L-SMASH Works, with no automatic fallback on
  decode failure. Last Advanced choice seeds new projects when available; opening a
  saved project preserves its choice. Plugin paths are app options.
- Main sources normalize before joining; overlays keep native size unless stretched.
  BilinearResize is the lightweight default, not a preview-only substitute.
- Dissolves overlap; FadeOut→FadeIn and the two one-sided fade kinds do not. Use
  FadeIn0/FadeOut0 so fades add no frames. Global fade-in/out colours are independent.
- Composition order is main → audio levels/mix → overlays → text → global fades.
  Text/audio/overlays stay pinned when main-track edits change placement or duration,
  unless explicitly opted into a playhead trim. Before trims prompt for all pinned items
  because rebasing affects even items outside the deleted range; after trims prompt only
  for items extending into that range.
- Audio controls are gain factors, not mix presets or lane master volumes. Overlapping
  MainVolume requests use the lowest level; replacement audio is per media item and
  source-aligned. Mute means zero gain, not removing the audio stream.
- Speed drops/repeats frames and changes audio pitch; freeze frames are one-frame loops.
  Other effects use custom code, not built-in effect stacks.
- Frame-size changes scale overlay/text layout and font size, not custom code. Native
  overlays acquire explicit stretches; sizes within 5% of native revert to native sizing.

## Groups and editing UI

- Groups are one-occurrence nested timelines, not reusable assets. Clip Label is the
  group's name; sanitized names must be unique. Copying creates a fresh group subtree.
- A group-edge transition fades the whole composite (including text/audio), unlike an
  ordinary main-track transition. Group/flat equivalence tests must respect this difference.
- Empty groups remain openable for repair; silent colour bars preserve the parent's stored
  window without hiding errors or allowing export/edge resizing. Undo restores the timeline/view
  where the edit occurred; closing a group follows the current content frame into the parent.
- Undo uses whole-project JSON snapshots. The single-item clipboard is in-process and
  survives New/Open; cross-project paste resolves media by path and rescales frame values.
- Simple mode changes visibility and timing units only, never project content. Hidden
  features keep rendering/saving and Advanced preferences survive Simple exports.
- Main-track trims are right-edge-only; inspector owns source In. Overlay/audio edge
  trims also keep In fixed. Drag bounds prevent overhang; inspector overhang remains a warning.
- No persistent auto-fit mode: fit on explicit request/open, zoom out for content growth,
  never auto-fit on shrink. Right-edge growth beyond the initial viewport is capped to
  prevent zoom/drag feedback without restricting on-screen trims.
- Position keyframes are relative to Start; start trims retain hidden keys to preserve
  motion. Turning Animate off removes keys, confirming edited motion first. Size/style
  remain fixed; opacity animation is already covered by fades.
- Preview text bounds come from AviSynth Subtitle, not WPF font approximations. Text
  moves but does not resize from preview; overlay resize commits explicit pixel sizes.
- Always-dark shell/control styling is local; native dialogs stay system-styled.
  Timeline reports one plain-language problem; Script retains the full detailed list.

## Custom code, export and persistence

- Custom code has project Start/End blocks and isolated item functions receiving `last`.
  Start follows portable source helpers; End follows the complete project, not group previews.
- Item code processes only its contribution. Overlay masks become input alpha and returned
  alpha drives composition; text gets a local anchor-centred padded RGB32 canvas, not the
  parent picture. Output duration/format/alpha correctness is the user's responsibility.
- Relative custom-code assets resolve from the project folder, or first media folder
  when unsaved. Preview, group waveforms and export must use the same base context.
- Export windows snapshot the whole composition when opened and are modeless, one at a
  time. Cancellation/cleanup completes before releasing the window for another export.
- Advanced range is inclusive, dialog-local and applied once to the final composition;
  every encoder/pass sees that range. No saved markers or playhead-range shortcut.
- Video containers are MP4/MKV; VP9 forces MKV, as do included Vorbis, FLAC or PCM audio.
  Advanced video-only omits audio without validating its hidden settings. Simple always
  exports full-project x264/native AAC/MP4, preserving Advanced choices.
- Additional ffmpeg arguments can override output defaults, not app-managed pipeline
  plumbing. With qaac or VP9 two-pass they apply only to the final ffmpeg pass.
- Saved names follow code renames: loading rewrites renamed fields and enum values from one
  table in `ProjectFile`, so new saves carry only current names and old projects still open.
- Autosave lives in app data, not beside projects: one dirty recovery copy per project
  with absolute media paths. Save/discard/clean close deletes it; recovery adopts the
  offered file. View state is excluded; multiple instances share a saved project's copy.
- Packaging uses a per-user Inno Setup installer; register an available `.avsproj`
  handler without forcing the user's Windows default association.
- A second, lite installer (`build-installer-lite.bat`) is framework-dependent and
  bundles no runtime or `installer-extras`. It reuses the full installer's AppId so
  either variant replaces the other in place instead of installing side by side.
- Bundled third-party tools ship flat next to the app, never in a `tools` subfolder:
  ffmpeg loads `avisynth.dll` by bare name, and Windows only searches its own folder,
  system directories and PATH, so a subfolder copy is invisible to export and group
  waveforms unless AviSynth+ is installed system-wide.
- The preview graph is built in 4:4:4 and only the saved/exported script keeps the project
  format: AviSynth fetches frame 0 of every clip it converts (Overlay/Subtitle included) to
  resolve chroma placement, which costs a GOP decode per overlay on long-GOP media. Pixel
  difference is chroma rounding.
- External automation is an opt-in, current-user named-pipe endpoint in App plus a separate
  stdio MCP bridge. The status-bar indicator is binary (`MCP: listening` / `MCP: active`)
  with a 5-second linger after client activity, since per-call connections make client
  counts meaningless. Keeping the app endpoint MCP-agnostic lets tests and future transports
  reuse the same JSON commands; discovery files carry only the current-user session token.
- Automation covers inspection/view control, editing/navigation (`apply_operations`
  including groups, motion keyframes and custom code; history, selection/playhead, group
  open/close, project lifecycle), media management and export. Media import/refresh/relink
  run as cancellable jobs that embed probing/measurement, surface per-item warnings/errors
  rather than dialogs, and report measured frames before placement; remove/audio replacement
  are synchronous undoable edits (remove requires explicit `removeUses`). An app-session
  in-memory job registry retains up to 100 entries (oldest terminal evicted); `get_state`
  lists active jobs only, `job_status` handles wait-for-next-change polling, and `job_cancel`
  is best-effort. `export_start` reuses the visible Export window and existing single-export
  gate, preflights the snapshot script so custom-code load errors are envelope `scriptError`,
  leaves the terminal window open for inspection, auto-closes a prior terminal window on
  the next start, and merges a strict settings patch over clean defaults unless
  `base: "remembered"` is requested; output extension is normalized and existing targets
  need `overwrite: true`. Export jobs run against their snapshot across project replacement;
  model ids are process-monotonic and never recycled (avoids stale agent references).
  State queries, frame capture and
  batch results flush pending regeneration; capture writes PNGs to the session temp folder
  and renders explicit/non-current frames via a separate host so the user's preview is
  undisturbed. Interactive dialogs are reported, never dismissed. Batches execute on a
  cloned project and commit once via `Checkpoint`/`ProjectChanged`, with atomic failures
  leaving history untouched and `dryRun` never committing. Global `ProjectChanged` touches
  project revision; media jobs detect project/item changes mid-run and fail `invalidState`.
- Script problems carry structured `TimelineId`/`ItemId` during generator emission rather
  than reverse-mapping labels/variables in the automation layer; `Group` remains the
  user-facing label for the UI.
