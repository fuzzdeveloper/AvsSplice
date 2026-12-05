# AvsSplice.App – UI fine print

The details of the WPF layer that are easiest to break: layout rules, drawing and drag
behaviour, preview internals, theming. Project structure, the model, script generation and
the test layout are in [`IMPLEMENTATION.md`](IMPLEMENTATION.md); goals and decisions in
[`design.md`](design.md).

**Contents:** [Shell and files](#shell-files-and-timeline-bar) · [Copy/paste](#copypaste) ·
[Inspector](#inspector) · [Groups](#groups) · [Timeline view](#timeline-view) · [Preview](#preview) ·
[Trimming rules](#trimming-rules) · [Dialogs, theme, helpers](#dialogs-theme-simple-mode-helpers)

## Shell, files and timeline bar

(`MainWindow.xaml(.cs)`, `MainWindow.Project.cs`)

- Layout: menus, media bin left, centre tabs **Preview / Script / Source**, inspector right,
  timeline bottom. Regeneration writes `%TEMP%\AvsSplice\<pid>\timeline.avs` with a 250 ms
  debounce, but the host evaluates it with the project folder as the working directory, so
  project/item code relative paths do not resolve from the temp folder. Preview always shows the current timeline (project or open group); Source appears
  when an available media file is selected in the bin (double-clicking a normal segment selects
  its media and opens Source for in/out editing; a group clip opens the group instead). The two
  tabs share one `PreviewPanel`/frame server and remember their positions separately. Audio-only
  Source uses a small blank clip timed from the decoded sample count, with normal transport and
  no video in/out controls. While a group is open a breadcrumb bar (Project ▸ … ▸ current group)
  and Close-group button sit above the timeline. Keyboard: Ctrl+C / Ctrl+V / Ctrl+X / Ctrl+D
  copy/paste/cut/duplicate the selected timeline item (see *Copy/paste* below), Ctrl+G /
  Ctrl+Shift+G group/ungroup, Ctrl+J focuses the preview frame box; Escape clears multi-select,
  then leaves the open group (not while a TextBox has focus, on the Script tab, or during a
  preview drag). An empty generated timeline shows the first generator error in the preview
  placeholder.
- Files: New/Open/Save (also writes `<name>.avs` beside the `.avsproj`), import, source viewer
  (in/out marks, add / update segment), split/delete, undo/redo. Autosave (crash recovery) runs
  on its own: while the project is dirty a timer (File → Options, 60 s by default, 0 = off)
  writes `%APPDATA%\AvsSplice\autosave\*.avsautosave`; saving, New/Open and a clean close
  delete that copy, and a start after a crash offers it in a Yes/No message box (see
  `IMPLEMENTATION.md` → `MainWindow.Autosave.cs`). The title bar has no extra indicator — the
  `*` still means "not saved to the `.avsproj`". File → Project settings… and
  File → Project custom code… are the two project-wide dialogs (the root inspector has both
  buttons; inside a group both are hidden). All add/edit/delete paths
  target `CurrentTimeline`; group clips cannot be split and open the group instead; deleting a
  group clip asks first and removes its definition with it. Deletes and splits end with a
  `SetStatus` naming what happened, and undo/redo report the `UndoStep.Label`. `SaveProject`
  regenerates the whole-project script but only pushes it into the label/Script tab when no
  group is open, so saving inside a group does not relabel it.
- Commands: `AddEmptyClip` (E; after the selected video segment or at the end; switches to
  Preview), `AddAudioClip`, `AddOverlay` (+`CentreOverlay`), `AddBox`, `AddBlur`, `AddText`, the
  "Add ▾" bar menu (`OnAddButtonClick`/`OnAddMenuOpened`), delete of any selected item,
  audio-only import, "Replace audio with" bin submenu.
- Media bin: `Controls/MediaBinPanel.xaml(.cs)` owns the complete bin UI, mutable `MediaRow`s,
  selection, context-menu presentation and drag initiation. `IMediaBinEditor` supplies live
  context and editor operations; imports/probing/relinking, source/timeline coordination and
  undo remain in the window (`MainWindow.MediaBin.cs`/`MainWindow.Project.cs`). Fields and menus
  have the control's XAML namescope. Layout: the **Import** and **Add to timeline** buttons sit
  in an equal-width pair *below* the scrolling list; the row above it is a name filter
  (`FilterBox`) with a muted "Filter media…" hint shown while it is empty and a ✕
  (`ClearFilterButton`) inside its right edge while it has text. The filter is a trimming,
  case-insensitive substring match on the file name (not the path) applied to the visible rows;
  it lives in the control only (no undo step, not serialized) and Escape clears it when it has
  text. New/Open clear it with the selection so a stale filter cannot hide a project's media.
  Filtering a selected row out deselects it silently and clearing the filter does not restore
  that selection; a selected row that stays visible keeps its selection. Rebuilding rows and
  clearing an unrelated highlight suppress selection notifications so Source does not switch
  during those operations. Mutable rows have property-change updates, rebuilt only when media ids/order
  change (so edits do not destroy the row under the mouse); with a filter active the comparison
  is against the filtered view. Import uses ffprobe for regular
  media and `MediaMeasurer` for exact normalised counts; `.avs` files (drop or Ctrl+I) take
  metadata from `MediaMeasurer` and must return video. A matching fps makes the native count
  exact, otherwise the normalised source is measured. Ctrl+O and Recent only open projects;
  self-import and saving a generated script over an input are blocked. The bin context menu's
  **Media file ▸** submenu holds **Reload media info** and one relink entry: **Locate file…**
  when the row's file is missing, **Replace file…** when it exists (same dialog, same code).
  Files replaced externally (same path, different size/mtime) are also re-probed after opening a
  project and when the window regains focus (2 s throttle), so the bin row and the inspector's
  media info follow the new file. Those stat calls run on a background thread: a slow or dead
  network path must never freeze the window just because a dialog closed or it was activated. A resolution-only replacement keeps the measured frame count; a
  duration/fps change measures it again.
- Relinking keeps the media row and everything that uses it: clips, overlays, masks, audio clips
  and audio replacements all reference the item by id, so only its path and details change. The
  file dialog opens on the old folder (or the project's) with the old file name filled in and
  uses the import filter. A file of another kind (audio-only for a video row, a still for a video
  row), an `.avsi` library, the project's own generated `.avs`, a path another row already uses,
  and the row's current file are refused with a status line and no undo step; nothing changes
  until a usable file is probed. A successful locate/replace is one undo step and ends with
  `“name” now points at <full path>.`; the exact frame count is measured afterwards and ranges
  past the new end are clamped.
- The same submenu holds the bin's whole-project repair, **Locate all missing media (3)…**.
  It appears only while two or more files are missing: with a single one the row command above
  already does the job, so the menu never offers two versions of it. It asks for one folder,
  matches the still-missing rows by exact file name (no recursion; a name another row already
  uses is skipped) and asks once whether to relink the matches (`Found 2 of 3 missing file(s) in …`).
  The same matcher is offered after a single manual locate when the chosen folder holds other
  missing files (`Also locate 2 other missing files found in …?`). The batch is one undo step
  (`Locate missing media`), measures in the background and names any file it had to skip.
  Double-clicking a bin row whose file is gone opens the same locate dialog instead of the
  source viewer, and the inspector's Media info shows
  `File not found – right-click the bin row → Media file → Locate file…` for such an item.

## Copy/paste

(`MainWindow.Clipboard.cs`, `Core/Edits.Clipboard.cs`)

- The clipboard is in-process (one `TimelineClip`), keeps the copied item's keyframes, custom
  code, transitions and style, and deliberately survives New/Open project so items can be copied
  between projects. It is not the system clipboard (no cross-instance copy). Only the single
  selected item is copied; while the timeline is in group multi-select, Ctrl+C/X/D report that
  and do nothing.
- Paste placement: a segment or group clip goes **immediately after the clip under the playhead**
  (`HitTest` returns the visually top clip during a dissolve), appended when the playhead is past
  the end or the track is empty; overlays/boxes/blurs, text and audio start at the playhead on
  their copied lane, or the first free lane (a new lane if none). Ctrl+D duplicates immediately
  after the source item and does not change the clipboard. The pasted item becomes the selection
  and the playhead moves to its start; the status line names it. Ctrl+X copies and deletes
  (including the group confirmation) as one undo step, labelled `Cut …`.
- A copied group clip is a deep copy: the group definition and its whole nested subtree get new
  ids, and names become `Foo copy`, `Foo copy2`, `Foo copy3`, … (sanitized function-name
  uniqueness is enforced; a nested copied group is renamed the same way).
- Pasting into another project matches each media ref by id+path, else by path in the target
  bin; missing files refuse the paste with the file name (nothing is changed, no undo entry). A
  different project fps rescales all frame values through the normal `ApplySettings` rules. Each
  paste/cut/duplicate is one undo checkpoint and is reported by its `UndoStep.Label`. Overlay
  payloads are refused in Simple mode with a status hint. The Edit menu's Cut/Copy/Paste/
  Duplicate items (and their enabled state) mirror the same rules.

## Inspector

(`Controls/InspectorPanel.xaml(.cs)`, `Controls/InspectorPanel.Motion.cs`;
window integration in `MainWindow.Inspector.cs`)

- The entire right-hand scrollable inspector is one `InspectorPanel` UserControl. The shell
  retains its column/splitter, but not its fields. `IInspectorEditor` supplies live context and
  editor operations; undo, regeneration, group navigation, dialogs and shared preview/inspector
  motion edits remain in `MainWindow`. The control owns field refresh/commits, its Simple-mode
  visibility, and local styles. Tests use `window.FindName("Inspector")`, then the control's
  `FindName` for fields. Layout, field names and UI Automation ids are unchanged.

- Panels: segment (incl. group clips), overlay, text, audio clip, multi-selection summary,
  project fades, media info. Commits on Enter (Ctrl+Enter for multiline text) or lost focus with
  coalesced undo checkpoints; empty X/Y/outline boxes mean null.
- Item panels use paired fields in one four-column grid (no nested timing grids) with
  headings/summaries spanning columns: Position in project (Start/Length + a common
  `ProjectRange` summary), Source range (In/Out) for main-track segments, audio and video
  overlays only, then a SemiBold Properties heading (kept on static overlays). Main-track Start
  comes from `CurrentTimeline.LayoutMain().Starts`; Start/Length are calculated. Multi-select
  replaces the item panels with the summary. **Transition to next segment** lists Cut,
  Cut → FadeIn, FadeOut → Cut, FadeOut → FadeIn, Dissolve (overlap). For the three fade
  kinds Frames is the length of the one or two fades; for Dissolve it is the overlap. The Colour
  field is enabled for the three fade kinds only.
- A group clip uses the same panel (`Segment N of M`) with a `GroupBlock` on top: `GroupStats`
  (counts, content length) + Open/Ungroup, then the clip fields, where `SegLabel` *is* the
  group's name. Source/crop/scaling rows are hidden and In/Out clamp to `GroupContentLength`.
- Picking a timeline item drops the bin highlight when the item does not use that media
  (`DropMediaHighlightForTimelinePick`), so Media info describes the selection; `UpdateSourceTab`
  falls back to `_sourceMedia` so the Source tab never closes for it. The fades panel follows
  `CurrentTimeline` and is headed `Group (label)` inside a group. It uses the same four-column
  rows as the transition fields: **Fade in** [frames] **Colour** [hex+picker], then **Fade out**
  the same way, with independent colours (both default black). Project format information is
  hidden inside groups and shown only on the project timeline.
- Audio/overlay Out is calculated; editable audio Length uses `Edits.SetAudioLength` without
  moving Start/In. Static overlay heading/labels/fields collapse individually; Auto rows remove
  their space. Calculated fields are read-only, shaded, skipped by Tab and always refreshed by
  `SetBox` even when focused. Invalid/unchanged values left by focus loss refresh in place (so
  the first click into the next field is not swallowed); a rejected Enter or Escape
  force-refreshes and hands focus to the timeline (`RefreshInspectorForce` → `FocusTimeline`), so
  window shortcuts — including the clipboard ones — keep working. A successful Enter commit
  leaves the field focused on purpose.
- `InspectorLabel` adds a left margin at `Grid.Column=2`; overlay Opacity spans columns 1–3. The
  overlay-kind description and item action buttons (Delete / Edit in source viewer) are gone;
  Project → Custom AviSynth code and Project → Settings are the project-level push buttons (both hidden
  inside a group, where the fades panel remains). `ProjectWideButtons` sits below the fades
  grid in a wrapping StackPanel, with the same top spacing as item code buttons. The group panel has Open/Ungroup,
  and the text Bold/Italic checkboxes remain. Empty main-track clips make `SegLength` editable
  and show `SegEmptyColor`, hiding source range, speed/loop, crop/scaling and audio fields in
  `SegmentFields`; Label and transitions stay.
- A single selected timeline item shows a **Custom AviSynth code** button at the bottom of its
  normal properties panel, outside the property grid (`SegmentCodeButton`, `OverlayCodeButton`,
  `TextCodeButton`, `AudioCodeButton`). There is no separate code group and no line-count label.
  The button opens the same resizable `CustomCodeDialog` used by the project custom code
  (titled `Custom AviSynth code — Project`, matching the per-item title format). The item dialog
  hides the project-only `Insert at:` combobox; the project dialog shows it at the top to switch
  between the independent Start and End blocks. It is
  available for segments (including group clips), overlays/boxes/blurs, text and audio, and is
  hidden in Simple mode and for multi-selection. Simple mode also hides the project custom-code
  button and File menu item (the project Settings button remains); the project-code entry point
  is guarded too. Existing project/item code is preserved and still runs in preview/export.
  The text-code hint explains its padded square canvas: the alignment anchor is at its centre,
  screen position and fades apply after code, alpha must be preserved, and large effects can
  require more transparent padding. The preview selection box still measures the original text
  (not custom-code output); its drag/anchor semantics are unchanged.
  Every code dialog's hint mentions
  `ProjectVideoSource(path)` / `ProjectAudioSource(path)` for portable decoding with the selected
  loader. These functions are defined before project start custom code and its helpers; project end
  code runs after the timeline and is not emitted in group previews (see
  `IMPLEMENTATION.md` for parameters).
- **Overlay animation** (`Controls/InspectorPanel.Motion.cs`): an `OverlayAnimate` ToggleButton right of
  `OverlayCodeButton`, then `OverlayAnimPanel` below the buttons: info line (keyframe count,
  keyframe/frame at the playhead, or "playhead outside"), ◀ / Add keyframe / Delete keyframe / ▶
  (`OverlayKeyButtons`; ◀/▶ seek via `OnTimelineSeek`), an `OverlayEasingBox` for the move under
  way at the playhead (disabled before the first / after the last keyframe). While animated, OverlayX/Y show `PositionAt(playhead − Start)` (clamped into the
  overlay) and are refreshed on every preview frame change (`OnPreviewFrameChanged` →
  `RefreshOverlayMotion`); committing them, a preview drag or a resize that moves the corner all
  go through `MoveSelectedOverlay` → `Edits.SetOverlayPosition` (checkpoint "Set keyframe"),
  refused with a status message when the playhead is outside the overlay. Width/Height stay one
  size for the whole overlay. Toggling Animate off is Remove animation (user decision, replacing
  the earlier separate button): every keyframe is deleted and the position shown at the playhead
  becomes the fixed X/Y. Removing added/edited keyframes first asks **Remove animation**
  (OK/Cancel, Cancel is the default). Cancel restores the Animate toggle to on without
  changing the project or adding an undo checkpoint. The untouched automatic first keyframe
  alone needs no confirmation; hidden keyframes count too. Toggling it on starts clean from
  the current X/Y. Everything is
  hidden in Simple mode because `SelectedOverlay` is null there.
- **Text animation** (`Controls/InspectorPanel.Motion.cs`): identical controls below the text
  properties (`TextAnimate`, `TextAnimPanel`, keyframe buttons and easing). X/Y represent
  the animated alignment anchor; empty static coordinates are resolved to the alignment
  defaults on enabling. The same removal confirmation applies to text.
  Animated X/Y must be numeric; blank fields do not reset motion.
  Font, size and alignment remain whole-item properties. Preview measures the text at the
  current animated position, draws the path/nodes at the anchor, and supports move/keyframe
  selection/deletion (no resize). Text motion controls/path indicators are hidden in Simple
  mode, but existing motion still renders. Text start-edge trims preserve timeline motion
  just like overlays; moving the item moves the whole animation.
- `Controls/InspectorPanel.Motion.cs` owns shared motion presentation and event wrappers,
  using `IPositionMotion` and a `MotionControls` bundle. `MainWindow.Motion.cs` keeps position
  edits, Animate toggle, keyframe add/delete/navigation and easing commits, shared by the
  inspector and preview gestures; it takes model values rather than UI controls. The control
  forwards edits through `IInspectorEditor`, and the window sends playhead refresh notifications.
  The common logic preserves static text's nullable/fractional X/Y and resolves its default
  anchor when enabling animation; there is no duplicated keyframe UI implementation.

## Groups

(`MainWindow.Groups.cs`)

- Open-group stack: `GroupLevel` saves the parent playhead, zoom and scroll; `_savedViews` caches
  each timeline's last view. `CurrentTimeline`, `OpenGroup`/`CloseGroup`/`CloseToLevel`/
  `SetGroupPath`, `RebuildBreadcrumb`; `SetGroupPath` rebuilds the stack after undo/redo,
  dropping levels whose group or clip is gone. Opening and closing map the playhead through
  the group clip's position, trim and speed (`GroupNavigation`); closing follows the current
  content frame rather than restoring the old parent playhead. Trimmed-out frames clamp to
  the nearest visible frame, loops retain the occurrence active on entry, and breadcrumbs
  map through each ancestor in turn. Parent zoom/scroll are still restored.
- Multi-select (`SetMultiSelect`, `GroupCommand`, `GroupSelection`) and `Ungroup`. The Group
  button is a two-step toggle: the first press clears the selection and enters multi-select, the
  second groups or cancels; lasso/click/Ctrl+click feed it. Grouping plans, warns about
  trims/cuts in a confirmation dialog, applies one undo step, then selects the new group clip
  and reports its name.
- A transition set on a group clip (the `Frames`/`Colour` fields in the group clip's inspector)
  fades the group's **whole content** on playback and export — its overlays, timed text and
  audio as well as the video underneath — because the fade wraps the generated group function's
  output. On an ordinary clip the same transition only fades the main track, because overlays and
  text are composited after it. So "fade the scene and everything in it" is one edit on the group
  clip, which is the main reason groups exist; the flat equivalent needs a matching fade in every
  lane. Animated transitions (`Dissolve`) work the same way in both directions: into a group and
  out of one.
- Simple mode forces multi-select off and hides the group commands and the group panel's
  Open/Ungroup; leaving Simple re-enables them.

## Timeline view

(`Controls/TimelineView.cs`)

Custom-drawn `FrameworkElement`: header gutter, ruler, main track (segments, dissolve/fade
wedges, global fades), overlay/text/audio lanes, playhead. Row order top to bottom: video,
overlays, text, audio. Wedges are clipped to the item rect with no outline (no white line past
a clip edge) and the video lane draws in three passes — fills + audio waveforms, wedges, labels —
so waveforms sit directly on the clip fill and fades, dissolve markers and labels all draw on top.
Audio lane items draw their waveform between the bar fill and their fade wedges / labels too.
Each lane group is the used lanes (min 1); dragging below the last lane adds one only if the
item's lane keeps other items, and the height follows.

- **Audio waveforms** (`Preview/WaveformCache.cs`, `Core/Media/Waveform.cs`): bottom-anchored dark
  silhouette drawn on video-lane segments (ordinary clips and collapsed groups) and audio-lane
  clips whenever audio is present (images, empty clips, silent videos without an audio
  replacement, and silent groups show no waveform). Ordinary media are decoded once in the
  background via `ffmpeg -vn -ac 1 -ar 8000 -f s16le -` (with `-f avisynth` forced for `.avs`
  sources) and cached by path + length + mtime; collapsed group clips extract from their
  `ScriptGenerator.GenerateGroup` subscript (keyed by SHA-256 of the script text, also forced
  with `-f avisynth`). The temporary group script starts with `SetWorkingDir` pointing at the
  same project/unsaved-media folder as preview/export, so relative plugin/media paths in custom
  code work; this base folder is included in the script hash. Internal group volume/fades are reflected while external volume and
  fade settings on the clip itself are ignored. Trims (`In`/`Out`), speed and loops map directly
  into the cached peak array.

- `SegmentBrush`: stable colour per media id, hue = `id-number × 137.508°` (golden angle) plus
  hash-derived saturation/value (a polynomial hash of `m1`/`m2`/… gave adjacent hues, so every
  video looked blue); images lighter/less saturated; empty clips a neutral grey bar. Group clips
  show `▣ name`, content counts and a content/trim line, filled with the colour of the first real
  video inside them (recursing into nested groups; teal fallback when empty). A nested group with
  no real video (e.g. only blank clips) is skipped, so the parent can use the next real clip
  instead of falling back to teal just because its first item is such a group.
- `Selection` is `TimelineSel(Kind, Index)`; `HitItem` → item + edge. The view edits `Context`
  (project or an open group's timeline): layouts, hit tests and drags use it, and
  `PixelsPerFrame` is readable/settable so opening/closing groups restores zoom. Multi-select
  disables trims/moves, draws a lasso, toggles an item on click/Ctrl+click and raises
  `MultiSelectionChanged`. Double-clicking a group clip raises `ItemDoubleClicked`.
- Items with non-empty `CustomCode` show an `ƒ ` prefix before the item name,
  in the same label area as a group clip's `▣ ` prefix (`ShowCustomCodeIndicators`; hidden in
  Simple mode). It is a drawing-only indicator: no hit testing, no event and no cursor change,
  so timeline clicks/drags are unchanged.
- Animated overlays and text (`IsAnimated`) get a `◆ ` right of that prefix (`ƒ ◆ name`), under the
  same flag (no per-keyframe marks on the item: the user rejected them). Also drawing-only. The overlay start-edge trim uses `Edits.TrimOverlayStart` so
  the motion stays put on the timeline.
- Mouse-down hit-tests before focusing, so committing a focused inspector edit cannot move the
  timeline under the click; a second click only opens an item when it is the one the first click
  selected. Drags: scrub; main-track right-edge trim (sped segments: source frames = timeline
  frames × speed; looped segments: the right edge changes `Loops` in whole plays; group clips
  clamp to `GroupContentLength − 1`); segment reorder (insert marker; passes `Context`, so a
  reorder inside a group never moves a parent item); overlay/text/audio move (frame + lane).
  Bin drops (`"AvsSplice.MediaId"`) → `MediaDropped(id, index)` / `OverlayDropped(id, lane,
  frame)` / `AudioDropped(id, lane, frame)`.
  Explorer `FileDrop` on the video track → `FilesDropped(paths, index)`: the window imports them
  (they also land in the bin) and inserts each non-audio item at that index; the drag shows the
  same insertion line as a bin drop, with no length outline. Over the audio/text/overlay lanes, or
  when any path is a `.avsproj`, the event is left unhandled so the window handler imports into the
  bin (or opens the project) as before. Cursor over the video track is Copy only; the marker is
  cleared when the drag leaves the track.
- **Snapping** (`Controls/TimelineSnap.cs`): drags and media drops line up with the playhead,
  frame 0 and both edges of every visible item, within 4 screen px (`Pixels / _ppf` frames, so
  the feel is zoom-independent). The dragged item's own edges are removed from the candidate
  list, so it never sticks to its start (including when the playhead is there); hidden overlays
  are not targets. Trims snap the moving edge, moves snap the nearer edge, and overlay/audio
  drops snap their start. Looped main-track ends are skipped (the right edge changes in whole
  playback steps), and segment reorder / playhead scrubbing do not snap. Shift while dragging
  bypasses snapping. The active target draws as a cyan vertical line (`_snapFrame`).
- Ctrl+wheel zooms. No auto-fit mode: `FitAll` runs on "Zoom to fit" and project open (deferred
  via `_fitPending` until the control has a width) and `Refresh` zooms out only when the content
  end grew past the right edge while the previous end was visible (`_lastContentEnd`); shrinking
  never rescales. That zoom-out can feed back into a right-edge trim's pointer→frame mapping, so
  every right-edge trim is growth-capped from the mouse-down: at most 30 timeline seconds per real
  second (`MaxTrimGrowthSecondsPerSecond`, `TimelineView.MaxTrimGrowthFrames`). The same limit
  applies to media, groups, empty clips, looped clips, overlays, text and audio; shrinking and
  start-edge trims are not capped. `SelectAdjacentItem(dir)` (Up/Down) steps through all items in row order
  (segments, then overlay/text/audio lanes top-down by start, starting at the segment under the
  playhead) and scrolls them into view.
- Overlay/text/audio moves and right-edge trims clamp to `MaxItemEnd` (the main track's last
  frame) via `Edits.TrimPinnedIn(..., maxEnd)`; an item already past the end (inspector edits are
  not clamped) can only be dragged back in, and with no main track there is no limit. The video
  lane is never clamped and main-track segments only trim from the right (Out, or loop count);
  left-edge trimming is disabled in hit testing and guarded in the trim handler, while In stays
  inspector-editable.
- `FocusVisualStyle` is null (no dotted focus rectangle). `TimelineAutomationPeer`/
  `TimelineItemAutomationPeer` expose items to UI automation as
  `AutomationId TimelineItem:{Kind}:{Index}`; item names come from `ClipName`/`GroupLabel`.

## Preview

(`Preview/`, `Controls/PreviewPanel`)

- `PreviewPanel`: wraps `PreviewEngine` + transport (play, step, frame box, scrubber with in/out
  marks, volume, zoom) and `Timecode.Format`. Both sliders are `IsMoveToPointEnabled`, so a
  track click seeks/jumps to that position. The 🔇/🔊 button left of the volume slider is an
  independent mute: it sets the engine volume to 0 without moving the slider (`PreviewPanel.Muted`,
  session-only, not saved in settings), and unmuting re-applies the slider level; moving the
  slider while muted does not unmute. The picture has a `SelectionCanvas` in its scroll
  content: `SetDragTarget(PreviewDragTarget?)` draws the selected overlay/text box and handles
  move drags (Ctrl axis lock, Escape cancel), raising `DragCompleted(x, y)` only on mouse-up.
  A `Resizable` target (overlays only – text size comes from its style) also gets eight 8 px
  grips drawn in screen space; dragging one resizes with the opposite edge/corner fixed (corner
  grips keep the starting aspect ratio unless Shift is held; Escape cancels) and raises
  `ResizeCompleted(x, y, w, h)` on mouse-up only. Sizes are whole project pixels (min 1) and are
  written as explicit `Width`/`Height`, even for a media overlay that was showing its native
  size; resizing back to that size is a no-op. Grip hit tests use a 6 px screen-space slack, so they stay grabbable in
  fit view. The geometry is pure (`Preview/PreviewResize.cs`, unit-tested).
  An animated overlay's target also carries `Path` (box centres per frame, repeats dropped) and
  `Nodes` (visible keyframes as `PreviewKeyframeNode(timelineFrame, centre, Current, CanSeek)`), drawn
  under the box as a dotted polyline over a dark copy plus 10 px diamonds (the one at the
  playhead filled). A left click within 8 screen px of a seekable dot raises
  `KeyframeNodeClicked` instead of starting a drag (grips still win). For both overlays and
  text, nodes whose X/Y exactly match `PositionAt` at the current frame have `CanSeek=false`:
  left-clicks pass through to moving the item, even when the marker belongs to another frame
  (e.g. holding after the last keyframe). All coincident nodes follow this rule; diamonds stay
  visible, right-click deletion stays available, and inspector previous/next still navigate
  to them. The hand cursor only appears over seekable dots. Text uses its anchor, overlays
  their centres; comparison uses model X/Y, not zoom-dependent screen proximity.
  Geometry is in project px transformed through the displayed picture rect, so it follows
  fit/100% zoom, letterboxing and scrolling; items outside the frame are clipped.
- `TextBoundsMeasurer`: evaluates a one-frame `BlankClip(...).Subtitle(...)` in-process to
  measure real text/outline pixels, cached per text/style/position (max 64); exposes
  `DefaultAnchor` (left 8 / centre W/2 / right W−8; top 0 / middle H/2 / bottom H−2), which
  reproduces AviSynth's omitted-X/Y positions. Failure falls back to the anchor-only selection.
- `PreviewEngine`: opens on a background thread (kills a stuck host). Scrubbing is latest-wins —
  `RequestFrame` sets one target, the worker keeps at most one fetch in flight (pooled buffers).
  Playback uses a 6-frame decode-ahead queue presented against the audio clock (`AudioOutput`,
  WASAPI shared mode via NAudio) or a stopwatch when silent; the UI polls `TakeFrameToShow` from
  `CompositionTarget.Rendering`, and clock/audio start only when the first frame is ready.
- The WASAPI client is created once per audio format on a background task after an open
  (`AttachAudio`/`StartPrepareAudio`, keyed by `_audioGen` rather than the frame generation, so
  pressing play during setup does not discard it). Pause keeps the device and resume refills and
  restarts it (`Start` with a `GetPosition` baseline) — `WasapiOut.Init` costs ~250–350 ms. A
  format-matching device is rebound on re-open and a silent script keeps it (paused).
- The panel returns every shown frame via `Presented`; the engine keeps the newest in `_shown`
  (out of the pool) so `Play` re-tags it as the first frame and `RequestFrame` for the frame
  already on screen does no work. `Stop` clears the pending scrub target (a pause must not
  re-serve the last drag position) and the play worker skips an already-queued frame. Frames
  carry a generation; `Play` sets `_playing` *before* bumping it.
- `MediaMeasurer`: separate host used only to open a media-preview script and read its exact
  frame count (and to trigger selected-loader indexing at import). Loader changes remeasure
  without clamping edit ranges; reopen/undo/redo remeasure missing counts without range changes.
  Requests use unique temporary scripts and ids, and results must still match media identity,
  fps, loader and the newest id. Project settings and undo/redo also reload the Source preview.

## Trimming rules

- `Edits.TrimPinnedIn` is shared by audio and overlay edge drags and always enforces the
  available source length (no exception for old overlong items). `AudioMaxLength` gives the
  source left after `In`; `SetAudioIn` preserves length unless the source runs out, clamping to
  the current `Out` like a segment and rejecting negatives. FPS rescaling corrects audio source
  bounds too. Inspector commits force the committed field to display its canonical value even
  when focused; Project settings move logical (`FocusManager.SetFocusedElement`) and keyboard
  focus to the timeline before opening the dialog and before applying new-rate values.
- Overlay `In` is source frames and only the inspector changes it (a drag never does);
  `Edits.OverlayHasSource`/`OverlayMaxLength`/`SetOverlayIn` hold the rules (clamp to the last
  frame, shorten the length only when it would over-run, leave it alone when `In` goes down).
  Drags clamp to `OverlayMaxLength` and keep the current value as a floor.

## Dialogs, theme, simple mode, helpers

- `ProjectSettingsDialog`: size presets, fps, pixel type, audio, Scaling/fit, Resizer, image
  length, match first clip. Changing the size (here or via "match first clip") scales overlay
  and text placement/sizes with the frame (`Edits.ApplySettings`; the status line says so) –
  native-size media overlays get an explicit scaled stretch that returns to native within 5%.
  While "match first clip" is pending (`_matchFirstClip`) add commands
  are disabled and every `Add*`/`AddToTimeline` entry point calls `EnsureFormatDecided` (keyboard
  and drop paths bypass menu enabling); imports stay unrestricted and accepting settings settles
  the format. The resizer uses built-in names/default parameters (BilinearResize by default) and
  keeps unknown names from existing projects as extra entries. Source loader sits between Frame
  rate and Colour format (label L-SMASH, JSON `LSMASHWorks`); the chooser is disabled and fixed
  when only one plugin is found (the saved value changes only when settings are opened and
  accepted) and stays disabled with the saved value when neither is found. Accepting Advanced
  New/Project settings stores the loader as `AppSettings.SourceLoader`, which
  `Tools.DefaultProjectSettings` uses for new projects while its plugin exists. Simple mode hides
  the row, preserves the project value and does not overwrite the app choice; it also collapses
  source loader/colour format/audio/Resizer/default content length rows, and OK preserves hidden
  settings (rescaling default duration from its original precision when fps changes).
  `ModeChoiceDialog` explains the modes on first run. `OptionsDialog`: tool paths with detected
  hints, plus an **Autosave every … seconds** box (whole number 0–3600, `0` = off; accepted with
  OK/Cancel like the paths, and a non-number is refused with a message box). `ExportDialog`:
  One two-column `FormatGrid` aligns all labels/row layouts above Additional arguments:
  export type (Video + audio / Audio only), video encoder
  (libx264 / libx265 / libvpx-vp9 / libsvtav1 / libaom-av1), quality,
  preset/speed, x264 tune, audio, then container, Save as and Range. Column 2 uses per-row child
  layouts; individual controls within those layouts need not align across rows.
  Save as defaults to the project file name, or for an unsaved project to the first real
  video-lane clip's file name with `-exported` (`Project.FirstMedia`, so empty clips and
  groups holding only empty clips are skipped), falling back to `video`.
  The window is modeless (owned, so it stays above the shell) and only one may be open at
  a time: `MainWindow.CanExport` disables the Export command (menu, toolbar button and
  Ctrl+E) until the dialog's `Closed` event. While it encodes the project stays fully
  editable, because opening it snapshots the generated script, frame count and duration
  (`ExportSource`); later edits affect the next dialog only. One export per window: a
  successful run freezes the settings, hides Export (Done actions and Close remain) and
  hints `Close this window to export again.`; a cancelled or failed run keeps the window
  usable for a retry. Closing it during an export asks, then keeps the
  window open (`Cancelling…`, Close no longer asks again) until the runner killed its
  processes and deleted its temp files, so a follow-up export cannot collide with the
  fixed `export-audio.*` names. The shell's close handler closes the dialog first and
  aborts its own close if the export was left running.
  CRF slider (0–51 for x264/x265, 0–63 otherwise) has changing quality hints for every encoder.
  Approximate bucket boundaries (visually lossless / high / good / smaller-file): x264
  18/22/26/30, x265 23/27/31/35, AOM/SVT 21/28/37/47, VP9 23/30/36/42, interpolated from
  the user's x264 19/23/27 comparisons. Non-x264 hint tooltips explain that these are rough
  guides, not measured equivalence; results depend on source and preset. Each encoder remembers
  its own quality/speed; only x264 shows tune. VP9's label is simply `Speed`; AOM still labels
  `Speed (cpu-used)`. VP9 offers a `Two-pass` checkbox beside the encoder dropdown; it is
  fully Collapsed (including margin, so the dropdown takes the whole row) for other encoders
  and Simple mode. Off by default; its draft choice survives encoder switches and is saved on
  export, without Simple exports overwriting it. Both modes use constant quality (`-b:v 0`);
  two-pass adds an audio-free analysis pass to Windows NUL, then the final video/audio encode.
  Pass 1 uses libvpx's default speed and no custom arguments; additional ffmpeg arguments
  apply only on pass 2. Details/progress label both passes, and the unique pass log is cleaned
  up on success/failure/cancellation. Real UI review of the checkbox is left to the user.
  SVT exports as 8-bit 4:2:0. Shared audio rows, in order: native AAC / FDK AAC / qaac /
  libopus / libvorbis / libmp3lame (MP3) / FLAC (lossless) / WAV/PCM (16- or 24-bit).
  MP3 defaults to 192 kbps, accepting standard rates 32–320; FLAC needs no quality control;
  PCM defaults to 16-bit. Unavailable choices are disabled with explanatory tooltips. Only
  the selected available encoder's bitrate/quality/depth control is enabled and validated.
  VP9, Vorbis, FLAC or PCM forces/disables MKV selection for video exports,
  explains why, and changes the output suffix; leaving those encoders restores the user's
  chosen container. Opus is supported in MP4 with the current ffmpeg build. Additional output
  arguments use double quotes, override encoding defaults, and refuse app-managed pipeline
  options; for qaac they affect the final ffmpeg pass, not qaac's separate audio encoding.
  Audio only collapses all video controls (including CRF/preset/tune/two-pass) and the entire
  MP4/MKV row, without overwriting video preferences. Title becomes `Export audio`; Save as
  and its file picker follow the shared audio choice: AAC/FDK/qaac .m4a, Opus .opus (Ogg),
  Vorbis .ogg, MP3 .mp3, FLAC .flac, PCM .wav. All export the final timeline's mixed audio,
  including silence/volume/fades; no video encoder is required. qaac writes final M4A directly
  without custom arguments; with extras it writes temporary M4A then ffmpeg remuxes audio
  only (copy AAC) to apply them. Export type and audio controls are shared preferences, saved
  on export. Advanced shell menu/button say `Export…`, Simple keeps `Export video…`.
  Range is one Advanced-only row below Save as and above Additional arguments: `Entire video`
  checkbox, start/end TextBoxes, frame-count/duration display, all in column 2. The checkbox
  starts checked on every open; fields are populated with 0 and the final composition's last
  frame, remain visible but disabled, and reset to those full bounds when rechecked. Unticking
  enables manual frame entry; no playhead choice/copy buttons or persistent timeline markers.
  End is inclusive, with field tooltips/automation names explaining the bounds. Length updates
  while typing; invalid text/bounds show `Invalid range` with a reason tooltip, and Export
  refuses them. Range is shared by video and audio-only but is not saved in preferences.
  It trims the complete generated composition once in an export-only AviSynth wrapper, so
  qaac extraction and both VP9 passes all see the same range; qaac M4A is never trimmed twice.
  Details records selected bounds/length; progress/ETA uses selected duration. Both source
  and wrapper scripts are deleted after success/failure/cancellation. Codec packet padding
  can slightly extend container-reported duration without adding video frames.
  Preferences are drafts until export; progress/ETA, Details commands/log, Play / Show in
  folder remain. Advanced width 720, capped height with scrolling; Simple keeps width 620,
  its original CRF 14–35/x264 presets, and hides type/encoder/container/tune/audio/range/extra rows.
  Simple exports always use x264/native AAC/MP4, no tune or extra arguments, without querying
  optional encoders on open or replacing Advanced preferences. Real UI checks covered
  switching/forced MKV, x265+Vorbis+quoted metadata, Simple x264/AAC export, and the follow-up
  aligned layout/quality hints/disabled irrelevant audio boxes.
  Audio-only/range UI review is left to the user; no real-app automation was run for these
  changes. Export completeness is implemented; still-frame export is explicitly out of scope. `CustomCodeDialog`
  is the resizable monospaced editor shared by project custom code and every item's code: title
  names the scope, a hint says when the code runs, and Apply/OK/Cancel edit a draft. The project
  dialog's `Insert at:` combobox switches between the independent **Start** and **End** blocks:
  it swaps the editor content, keeps each block's draft, and updates the hint; item dialogs hide
  that row. Within one project the dialog reopens on the section last shown (even after Cancel);
  New/Open resets it to Start. Apply commits one undoable project edit (only when either normalised block changed)
  and regenerates/reloads the preview; OK applies and closes; Cancel drops only unapplied draft
  edits. Typing never evaluates.
- `SimpleMode.cs`: first-run `ModeChoiceDialog`, persisted View checkbox, visibility and mode
  switching. Focus moves to the timeline before units change, committing pending edits with the
  old units. Hides overlay actions/inspector, Script/F3, segment Speed/Loop/Crop, group
  button/menu entries and the group panel's Open/Ungroup. `Timeline.ShowOverlays` removes overlay
  rows, drawing, hit testing and keyboard selection while keeping output/scroll extents from the
  full model. `Timeline.ShowCustomCodeIndicators` and the inspector's per-item code buttons are
  hidden too; code still generates normally. No project mutation; `MainWindow.xaml.cs` guards hidden shortcuts and
  provides mode-aware Help.
- `Theme.cs`: dark native title bar via DwmSetWindowAttribute (DWMWA_USE_IMMERSIVE_DARK_MODE) on
  source initialization; older Windows may keep the native caption. Main window only.
- `Themes/MainWindowDark.xaml`: always-dark palette and templates merged through
  `Themes/EditorControls.xaml` into **MainWindow, InspectorPanel and MediaBinPanel resources only**
  (dialogs/file pickers stay native). `EditorControls.xaml` also owns the shared `BarButton`
  style; the inspector and bin merge it locally so their static style references resolve
  before attachment to the window. Covers menus/context menus,
  inputs, buttons/toggles, tabs, checkboxes, lists, group boxes, tooltips, scrollbars and
  horizontal preview sliders, keeping WPF parts and adding hover/focus/selection/disabled
  states. `GridSplitter`s use `DarkButton` and the neutral-grey `DarkSplitterHover` (`#555555`)
  on hover, not `DarkAccent`. The `GroupBox` template recreates the stock title (frame starts
  7 px down, header is a DarkBackground patch over its top line — group boxes only appear in the
  main window). Centre tabs have rounded top corners and the active tab overlaps the content
  border by 1 px (TabPanel ZIndex=1) to join the panel; tab headers have no bottom border (the
  panel's top border is the baseline) and SemiBold applies only to the header presenter, so it
  does not inherit into content. Keyed inspector/bar styles inherit the implicit styles;
  read-only inspector values use DarkButton, not the editable DarkInput background.
  `PreviewPanel` transport buttons use DynamicResource `TransportButton` from the window (local
  StaticResource lookup runs before attachment and finds the light framework style). The bin
  uses DarkError/DarkAccent for status colours; Script tab secondary/warning text uses the shared
  palette. The timeline bar shows only the first script problem (`Errors` before `Warnings`) on
  the same centred line as the segment/frame count: one `TextBlock` (`TimelineInfo`) with a grey
  `Run` and an orange `TimelineWarningRun`, `Text` only, clipped (`ClipToBounds`) rather than
  ellipsized (WPF draws the trimming ellipsis in the TextBlock's own grey foreground). No
  "n more" hint.
- `Assets/Icons/AvsSplice.ico`: executable icon (`ApplicationIcon`) and a WPF resource for
  `MainWindow.Icon`; 16–256 px frames, the 16/20/24 px ones from `AvsSplice-small.svg`.
  `AvsSpliceProject.ico` is an optional `.avsproj` icon for future packaging, not registered.
  Regenerate with `python src/AvsSplice.App/Assets/Icons/build_icons.py` (needs
  `resvg-py==0.5.0`); building/running the app needs no Python.
- `TimingInput`: invariant-culture UI-only seconds/frame formatting/parsing, finite/overflow
  validation, unchanged-display preservation at high fps. `SetTimingBox` converts all timing
  TextBoxes including calculated/read-only ones; `_displayedTiming` keeps the last displayed
  frame value so focusing/leaving a rounded field cannot lose frames. In/Out/Start/Length,
  transition length and fades use this path, not pixels or counts; tooltips are unit-neutral in
  both modes. `AssemblyInfo.cs` gives tests access to internal app types.
- `Controls/ColorHexBox`: TextBox subclass preserving named fields, editing and automation, with
  `PART_PickerButton` in its template and a read-only swatch brush updated as the hex changes.
  `InspectorPanel.Resources.ColorInspectorBox` inherits `InspectorBox`, placing the 24 px
  vertically-stretched button beside `PART_ContentHost` in the original cell; colour fields have
  a user-tuned MinWidth of 76 px and the inspector defaults to 310 px wide. Used by all seven hex
  fields including the optional text outline; `HookInspector` commits `ColorChosen` immediately
  and the text-key handler ignores the nested button's events so Enter/Space activate it.
- `Dialogs/NativeColorDialog`: P/Invoke `ChooseColorW` (expanded, owner-modal), 16-entry custom
  colours kept for the session, RGB↔COLORREF conversion, Cancel/error handling; no WinForms or
  third-party dependency. Accept writes uppercase six-digit hex; an optional outline is still
  cleared by emptying its field. The luminosity bar is the system dialog's fixed gradient;
  Paint's narrower scrollbar comes from its own MFC colour dialog, not `ChooseColor`.
