# AvsSplice design

Stable product and architecture contracts. For code locations and change paths, see
[IMPLEMENTATION.md](IMPLEMENTATION.md); for key choices and rationale, see
[DECISIONS.md](DECISIONS.md).

## Purpose and scope

AvsSplice is a Windows x64 video editor using AviSynth+ as its render engine.
The `.avsproj` JSON file preserves editable structure; generated `.avs` scripts are
readable render output. Preview and export evaluate the same composition, with
preview-only display/audio conversions kept outside the generated script.

Built-in editing covers trims, cuts/fades/dissolves, crop/fit, speed/loops,
overlays (media, colour boxes, blur regions), text, audio mixing and position
animation. Other processing belongs in trusted custom AviSynth code, not a built-in
effect stack. Imported video-returning `.avs` files are external media dependencies,
not editable sub-timelines; scripts and snippets are not sandboxed.

Non-goals: 32-bit or cross-platform support, GPU rendering, multicam, reusable named
text styles, per-item effect stacks, per-media loader/fps overrides, VFR pre-conversion,
SRT/ASS editing, still-frame export, and animation curves beyond linear/eased ramps.

## Architecture

- **App:** C#/.NET 10 WPF shell, editor coordination, preview transport and dialogs.
- **Core:** model, persistence, edits/undo, probing, generation and export planning.
  No WPF; text-canvas measurement uses the native AviSynth wrapper.
- **Avs:** dynamic wrapper for the AviSynth C API (interface 11; target AviSynth+ 3.7.4+).
- **FrameServer / Host:** named-pipe commands and shared-memory frame/audio transfer.
  Preview evaluation runs in a separate process so a plugin crash does not kill the
  editor. Native text measurement is a limited in-process exception.
- **Export:** external ffmpeg processes, with a separate qaac audio pipeline when selected.

The project model is the source of truth. Edits record whole-project snapshots for
undo, then refresh UI and debounce script regeneration. UI controls present/edit
through editor interfaces; the shell owns project context, undo and coordination.

## External automation

- Opt-in per-instance named-pipe endpoint (Options toggle or `--automation`), current-user
  only, with a per-session token handshake and discovery record under app data. The app is
  MCP-agnostic; a separate stdio bridge discovers/selects instances and owns MCP tool
  schemas and image content. A status-bar indicator shows "MCP: listening" or "MCP: active"
  (active lingers 5 seconds after the last client connection/activity); disabling the
  option closes connections.
- Current automation surface covers inspection/presentation (instance list/select,
  `get_state`, `get_project`, `describe_operations`, `validate_script`, `get_script`,
  `capture_frame`, `set_view`), audio analysis (`analyze_beats` for tempo/beats/bars,
  multi-band onsets and energy sections; `get_audio_envelope` for bounded peak/RMS
  buckets and silence intervals, targeting a media item, rendered timeline/group mix or
  isolated timeline clip mapped into project frames), editing/navigation (`apply_operations` over project
  settings, custom code, timeline fades, main-track clips (including `main.split_by_scene`
  ffmpeg scene splitting over a clip's trimmed range) and groups, overlays, text, audio and
  motion keyframes; `undo`/`redo` with optional `ifRevision`; `select_items`;
  `set_playhead`; `open_group`/`close_group`; `project_new`/`project_open`/`project_save`/
  `project_save_as`), media management (`media_import`/`media_refresh`/`media_relink`
  jobs, `media_remove` with explicit use removal, `media_set_audio_replacement`) and
  export (`export_options`, `export_start`, `job_status`/`job_cancel`). Media jobs embed
  probing/measurement and report per-item warnings/errors rather than dialogs; refresh is
  an undoable step that warns about clamped main segments. Async job tools return
  `ok:true` with a job whose `state`/`error` report work failures; envelope errors are
  argument/setup refusals, `job_status(waitSeconds)` waits for the next change (poll until
  terminal), and `job_cancel` is best-effort. `export_start` always exports the root
  timeline, preflights the snapshot script so custom-code compile errors are envelope
  `scriptError`, uses the visible Export window and its single-export gate, starts from
  clean defaults unless `base: "remembered"` is requested, and keeps the terminal window
  open for inspection while auto-closing a previous terminal one on the next start. A
  running export continues against its snapshot across project replacement. Automation never
  uses UI Automation, pixels or dialog automation. Timeline-targeted tools use `timelineId`
  (`root` or group id); `validate_script`/`get_script` default to `root` (not active),
  `capture_frame` defaults to the active timeline. `describe_operations` documents
  effective defaults/aliases/targeting and offers `compact` mode; single-operation queries
  omit the identical shared `common` conventions block unless `includeCommon: true` overrides it.
- State exposes monotonic project/view revisions, project/settings/media/timeline layout,
  selection/playhead/view/undo/problems/active jobs (progress 0..1, opaque step) and any
  modal blocking dialog (`{ kind, title }`). `project.path` is null until the project exists
  as an `.avsproj` on disk; relative media/export paths resolve from that project folder,
  falling back for untitled projects to the first bin media item's folder (else the app
  process current directory). Model ids are process-monotonic and never recycled after
  removal or project replacement. Script problems carry structured `timelineId`/`itemId`
  from generation. Reads flush pending regeneration. Media edits made through jobs remain
  normal undoable project edits where applicable, and job results report measured
  `frameCount`/`frames`/`measured` before clips are placed; `frameCount`/`frames` are
  project-frame lengths of the normalized source at `settings.fps` (not source-native-fps
  counts), with `measured` indicating whether `frames` is exact.
- `capture_frame` returns the presented preview frame when the active timeline is captured
  without an explicit frame; otherwise it renders through a separate host without moving
  the playhead or changing the open preview (omitted frame falls back to the active
  playhead, or frame 0 for a non-active timeline; explicit out-of-range frames fail). It
  writes a PNG into the session temp folder; the MCP bridge adds an `ImageContent` block by
  default (`maxWidth` 1280), and defaults to native width when `includeImage` is false.
- While an interactive modal is open, `set_view` and mutations return `blockedByDialog`
  with dialog kind/title; the user must resolve it. Non-modal export windows do not count
  as blocking.
- `apply_operations` runs as one undo step: batches are validated/executed on a project
  clone, committed once (checkpoint + `ProjectChanged` + regeneration flush), and atomic
  failure leaves the live project/history untouched. Non-atomic partial failures commit
  only completed operations and report `partial: true`; `dryRun` never commits and returns
  predicted ids. `main.split_by_scene` blocks the call until its ffmpeg scan and split
  complete (dry-run scans against the clone), and project changes during an async scan abort
  the batch with `revisionMismatch` without committing. Per-op failures wrap as
  `operationFailed` with details/reason; `project.update_settings`
  and `project.update_custom_code` reject `timelineId`. Group navigation delegates to the
  app's group path/view rules; group creation/ungroup and motion operations use `Edits`
  helpers and report affected ids/structured refusals. Project replacement requires
  `discardUnsaved: true` when dirty; `project_new` exposes the match-first-clip
  pending-format mode via `matchFirstClip`; trim operations require `includeOtherLanes` and report
  affected ids; save-as refuses existing
  targets unless `overwrite: true`, and the imported-source guard applies to `.avs` in both
  saves. `dirty` is conservative after undo/redo.

## Timeline and media semantics

- Time values are frames at rational project fps; source In/Out are inclusive and
  refer to the normalized source shown in Source preview. Pixel geometry stays in pixels.
- One ordered main track determines clip placement; dissolves overlap, fade
  transitions do not. Text/audio/overlays are independently pinned to timeline frames
  and do not ripple when the main track changes, except when explicitly included in a
  playhead trim. Without main video, timed items use
  a generated blank base. Each timeline has its own global fades and colours.
- Main-track sources normalize to project size, fps, 8-bit pixel format and audio
  format; absent audio becomes silence. Defaults: 1920×1080, 30 fps, YV12, 48 kHz stereo,
  Fit scaling, BilinearResize. The default content duration applies to items without
  their own source length (stills, blank clips, text, boxes and blur boxes).
  The project format is what saved and exported scripts use; previews may render in YV24
  instead (project preference, on by default) to avoid a decode per overlay/text position.
  With Match first clip pending, imports remain available but timeline additions wait
  for a video to establish the format or for accepted Project settings. Matching locks
  only size, frame rate and audio settings; processing choices stay editable, and the
  default content duration keeps its seconds when the first video changes project fps.
- Ordinary media uses the project-wide FFMS2 or L-SMASH Works loader. Video is loaded
  at project fps by timestamp (including VFR). Images and imported scripts use their
  own source paths. Audio replacement is per media item, aligned to the source start.
- Composition order: main track → main-audio levels → audio clips → overlays in lane
  order → text in lane order → global fades → project end code. Higher lanes composite
  later; overlays never contribute audio. MainVolume under overlapping audio clips
  uses the lowest requested level; gain values are free nonnegative factors.
- Overlay sources retain native size unless explicitly stretched. Masks are alpha,
  colour key or a separate clip; fades act on the mask. Blur samples the picture
  beneath its lane. Text uses AviSynth Subtitle, with numpad alignment, nullable anchors
  and opacity (0..1) that multiplies with fades and also covers the outline.
- Groups are nested timelines used once as compound main-track clips, not shared assets.
  The referencing clip's label names the group; its In/Out trim the group's output.
  Group-edge transitions affect the whole group composite. Playhead trims inside an open
  group edit only its contents, never the parent's clip window or pinned items.
  Groups without main video remain
  editable and render silent colour bars covering the stored parent trim window, preserving
  placement. They report an error and block export; their timeline edges cannot resize them.
- Position keyframes are relative to an overlay/text item's Start. Start-edge trims
  preserve motion on the timeline, retaining hidden keys; moving an item moves its
  whole animation. Size/style stay whole-item properties.

## UI contracts

- Shell: media bin left, Preview / Script / Source tabs centre, inspector right,
  timeline below. Preview and Source share one transport/engine but remember separate
  frame positions. Source provides normalized in/out editing; audio-only Source plays
  without video trim controls. Double-clicking a group opens its contents. Preview speed
  is adjustable and survives pauses; audio plays only at 1×.
- The same editor handles the project and open groups via CurrentTimeline. Breadcrumbs
  navigate ancestors; playheads map through trim/speed/loops, while zoom/scroll restore.
  Save and export always generate the whole project, even while editing a group.
- Edit → Split by scene is available for one selected ordinary video clip (not a group,
  blank, looped clip or other lane item). A modal dialog sets the ffmpeg scene threshold
  (default 0.30, lower = more sensitive), scans only the clip's trimmed source range,
  shows progress/cancel and closes on success; matching cuts inside the clip are applied
  as one undo step.
- Timeline row order: video, overlays, text, audio. Show used lanes (at least one per
  visible kind). Main-track items reorder and trim from the right only; other kinds
  move between their lanes and trim both ends without changing source In.
- Trim before [Q] and Trim after [W] retain the playhead frame. Before removes earlier
  video and rebases it to zero; after removes later video. Other lanes are opt-in via
  Yes/No/Cancel: before prompts whenever any pinned items exist and rebases all included
  items, after prompts only when pinned items extend past the playhead. Opt-out leaves
  those items completely unchanged; each operation is one undo step.
- Timeline drags snap to item edges, frame zero and playhead; Shift bypasses snapping.
  Overlay/text/audio drags clamp to the main-track end, but inspector edits may overhang
  and warn. Zoom is explicit except when content grows beyond a previously visible end;
  shrinking never auto-fits. Right-edge trims freely follow the pointer across the viewport
  visible at drag start; growth beyond that fixed range is rate-limited to avoid zoom feedback.
- Inspector fields commit on Enter or focus loss (Ctrl+Enter for multiline text),
  validate/revert invalid input and coalesce undo. Main-track Length and source Out
  are both editable: Length adjusts Out while preserving In, speed and loops, snapping
  to the nearest achievable duration within source limits (at least one timeline frame).
  Other calculated fields are read-only.
  Successful Enter keeps focus; Escape/rejected Enter returns focus to the timeline.
  Media info follows the relevant selection without unnecessarily closing Source.
- Preview boxes move overlays/text and resize overlays only. Gestures are visual until
  mouse-up, then one undoable edit; Escape cancels. Ctrl snaps the box to frame
  edges/centre within 4 px, with its start position as a weaker 8 px snap; corner resize
  keeps aspect unless Shift is held. Motion paths/nodes edit position keyframes.
- Simple mode is an app preference, not a different project format. It shows timing in
  seconds and hides overlays, group editing, code/Script, speed/loop/crop and advanced
  settings. Hidden content still renders/saves; switching never resets it. Advanced uses frames.
- The shell and its controls are always dark; dialogs/file pickers remain native/system-styled.
  The timeline shows the first plain-language script problem; Script lists all detailed problems.

## Custom code and export

Project start code follows decoder loading and portable source helpers; project end
code follows the completed composition. Item code runs in isolated functions on the
item's prepared contribution as `last`, not on the parent picture. Overlay/text code
uses RGB32 alpha-in/alpha-out; text is rendered on a local, anchor-centred padded canvas.
User code owns output length/format/fps and alpha preservation. Relative asset paths
resolve from the project folder (first media folder for unsaved projects).

Advanced export supports video+audio or video-only (MP4/MKV), or audio-only. Encoder
dropdowns list only available choices with settings for the selected encoder; video-only
hides and ignores audio settings. It supports optional VP9 two-pass
constant quality, additional output arguments and an inclusive frame range. A range trims
the final composition once, consistently across all passes.
Simple export is full-project x264/native AAC/MP4 and preserves Advanced preferences.
Export is modeless, one window at a time, with an open-time composition snapshot so
editing can continue. Success completes that window; failure/cancellation permits retry.
Closing a running export waits for cancellation and cleanup before releasing it.
