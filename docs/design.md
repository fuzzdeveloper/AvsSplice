# AvsSplice – design draft

Status: **agreed draft**. Decisions log at the bottom. How the code is
structured: [`IMPLEMENTATION.md`](IMPLEMENTATION.md); main-window details:
[`app-ui.md`](app-ui.md).

## Progress (keep updated)

Stale temp session folders are pruned at startup (implemented). A killed/crashed run never reaches
`MainWindow.OnClosed`, so `%TEMP%\AvsSplice\<pid>` accumulated (mostly empty folders, sometimes
leftover `export-audio.*`). `TempDirs` (new App file) enumerates the root, and on a background
thread deletes numeric folders whose process is gone (`Process.GetProcessById`, unknown/denied
counts as running so nothing live is touched); its own folder is always kept, non-pid folders are
left alone, and deletion failures are ignored (retried next start). Three tests cover the keep/
delete rules and a missing root. All 644 tests pass.

The export window is modeless (implemented; UI review left to user). `MainWindow.ShowExport` opens
it with `Show()` (still owned, so it floats above the shell) and a `CanExecute` on the Export
command keeps it to one at a time — menu, toolbar button and Ctrl+E are disabled until its
`Closed` event. Opening snapshots the generated script, frame count and duration (as before), so
the project stays editable while it encodes and the running export is unaffected; edits show up
in the next dialog. One export per window: a successful run freezes the settings and hides
Export (Done actions and Close stay; the hint says to close the window to export again),
while a cancelled or failed run leaves it usable for a retry. Closing the main window closes
the dialog first and aborts its own close if
the export was kept running. Closing the dialog during an export asks, then holds the window
(`Cancelling…`) until the runner has killed its processes and deleted its temp files, so the next
export cannot share the fixed `export-audio.*` names. Build clean; all 641 tests pass; no
real-app check of the concurrent edit/encode flow (left for the user).

Cancelling a running export no longer crashes with a null-reference dialog (user report). The
"Cancel the export?" question pumps the dispatcher, so the export could finish and clear/dispose
`_cts` while the MessageBox was up; `ExportDialog.OnClosing` now captures the token source and
re-checks it after the answer instead of calling `Cancel()` on a stale field. Build clean; all
641 tests pass; the close-while-exporting path is a real-app check left for the user.

Unsaved-project export name (implemented). Exporting a project with no file no longer suggests the
plain `video` name: it uses the first real video-lane clip's file name plus `-exported` (e.g.
`clip-exported.mp4`), falling back to `video` when the lane has only empty clips/empty groups.
The lookup is `Project.FirstMedia` in Core – the same recursion the group timeline colour already
needed – so `TimelineView.GroupBrushFor` and the colour tests now use it instead of a private
`GroupMediaBrush`; both behaviours were unchanged, and `FirstMedia` has its own Core tests. All
641 tests pass; the Save-as suggestion itself is a real-app check left for the user.

Explorer files dropped on the timeline's video track (implemented; UI review left to user).
`TimelineView` now accepts a `FileDrop` on the main track and raises `FilesDropped(paths, index)`,
drawing the same insertion line a media-bin drop shows (no length outline); drops on the audio,
text or overlay lanes – or anywhere else in the window – keep the old behaviour of importing into
the media bin only. `ImportMedia` is split into a returning `ImportMediaCoreAsync` (existing media
is returned rather than skipped) so the window can import and then insert each non-audio item at
the drop position, in dropped order; audio-only files stay in the bin with a status note. Works in
Simple mode. A guard keeps the insert out of a different group/timeline if the view changes while
probing (then it is bin-only with a status message). Builds clean; all 639 tests pass; no
real-app drag checks (left for the user).

Transition kinds and separate global fade colours (implemented; UI review left to user).
`Transition to next segment` now lists Cut, Cut → FadeIn, FadeOut → Cut,
FadeOut → FadeIn, Dissolve (overlap) in that order. The two-sided fade is `FadeInFadeOut` (UI
label **FadeOut → FadeIn**); **FadeOutCut** and **CutFadeIn** are new and reuse `Frames` for
the one side they fade (the transition colour applies to that side). Fades
still never overlap, so timeline length is unchanged. Global project/group fades now have
separate fade-in and fade-out colours (`FadeInColor`/`FadeOutColor`, both default black) in a
four-column grid (Fade in [frames] Colour [hex+picker], then Fade out the same way), and the
timeline fade wedges use each colour. Added generation/layout tests plus inspector combo-order
and colour-field checks; all 639 tests pass. No real-app visual checks or mouse gestures;
manual review is left to the user.

Media-bin control extraction (implemented; visual review left to user). The entire bin now
lives in `Controls/MediaBinPanel.xaml(.cs)`, including mutable `MediaRow`s, in-place refresh,
selection preservation, context-menu presentation, mode/format-pending UI and drag initiation.
`IMediaBinEditor` supplies live context and editor operations; imports/probing, relinking,
source/timeline coordination, project edits and undo stay in the window. `MainWindow.MediaBin.cs`
contains the adapter and settled-row/source-tab refresh. The shell uses selected ids and
selection/focus methods rather than child controls; local styles come from `EditorControls.xaml`.
No intended layout or behaviour changes. `MainWindow.xaml` is now 222 lines (down from 272).
Six new STA tests cover rows/selection, menus/requests, resources, open-group additions/undo
and silent bin-highlight clearing; relink tests use the new namescope. Clean build; all 637
tests pass. No real-app visual checks or simulated drags; manual review left to the user.

Inspector control extraction (implemented; visual review left to user). The right-hand
inspector and its local styles now live in `Controls/InspectorPanel.xaml(.cs)`, based on the
former `MainWindow.Inspector.cs` implementation. `InspectorPanel.Motion.cs` owns shared
text/overlay animation presentation; `MainWindow.Motion.cs` retains the model edits shared
with preview gestures. An internal `IInspectorEditor` exposes live editing context and editor
operations without exposing window/child controls. The window keeps undo, regeneration,
navigation and dialogs; inspector fields own their new XAML namescope. Shared shell/inspector
resources load through `Themes/EditorControls.xaml`, keeping native dialogs unchanged.
`MainWindow.xaml` shrank from 681 to 272 lines. No intended layout or behaviour changes.
Five new STA tests cover extraction/resource loading and all four item kinds' lost-focus
commits, invalid-value restoration and coalesced undo; existing mode/group/motion regressions
were updated for the control boundary. Clean build; all 631 tests pass. No real-app manual
UI checks or mouse gestures; visual review remains with the user.

Project custom code at both ends (implemented; UI review left to user). The project-level
Custom AviSynth code dialog edits two independent blocks, selected with an `Insert at:`
combobox (`Start`/`End`; per-item dialogs hide it). **Start** code keeps the existing position
after the decoder `LoadPlugin` and `ProjectVideoSource`/`ProjectAudioSource`, before
media/timeline code. **End** code is emitted after all timeline/fade/overlay code and
immediately before the final `return last`. Switching the combobox swaps the editor between the
two drafts and updates the hint; Apply/OK commits both as one undoable edit. They are stored as
`Project.CustomCodeStart` and `Project.CustomCodeEnd` (`customCodeStart`/`customCodeEnd`), and
both can be populated at once. End code affects full-project preview/export but is not emitted in
group previews (their script returns a group call, not the project timeline). Added generation,
empty-timeline, both-blocks, runtime, JSON and dialog regressions; all 626 tests pass.

Readable generated scripts (implemented; review left to user, request in `avscode.md`). The
output renders exactly as before (bigdemo old vs new: every sampled frame and all audio
identical); only the layout changed. Media loads are one chained line each plus `AudioDub`;
custom-code lines are indented once; timeline bodies set `last` implicitly instead of
`last = …`; a lone segment is a bare statement; joins merge into as few statements as
possible (`Dissolve(seg_1, seg_2, 5) ++ seg_3`, same-length dissolve runs share one call);
ducking, audio clips and overlay splices are one statement each; statements with more than 4
pieces wrap with `\` continuation lines. bigdemo went from 751 to 629 lines. 6 new
`ScriptLayoutTests`; 620 tests pass.

Export ranges (implemented; UI review left to user). Advanced export's last two-column-grid
row, below Save as and above Additional arguments, is `Range [Entire video] [start] [end]
(length)`. Entire video is a checkbox, checked on every open; fields show 0 and the final
composition's last frame and are disabled, never hidden. Unchecking enables manual start/end
only; rechecking resets full bounds. No playhead option/copy buttons or saved range/markers.
End is inclusive; display updates frame count and duration, and invalid/empty/out-of-bounds
ranges are refused. Same row in video/audio-only; Simple hides it and always exports full.
A pure `ExportRange` helper builds an export-only AVS wrapper beside the original generated
script: Import the entire final composition, validate its actual length, then Trim(start,
length=count). This preserves upstream mix/fades/custom code and relative import context.
All ffmpeg Avisynth inputs use that same trimmed wrapper. qaac's WAV is already trimmed,
and the final mux maps trimmed script video plus qaac M4A audio unchanged; VP9 first/second
passes see the same video range. No additional ffmpeg seeks or double audio trimming.
Progress/ETA uses selected duration; Details logs bounds/length. Both generated scripts and
normal audio/statistics temps are cleaned up after success/failure/cancellation. 51 new tests
include inclusive one-frame exports, all encoders/formats/qaac/two-pass, UTF-8/relative imports,
rational fps, exact decoded video counts/first colours, and audible full-vs-trimmed PCM sample
comparison (max error 0 at 30 and 30000/1001 fps). Codec padding can slightly extend reported
container duration without adding video frames. Clean build; 134 export-focused tests pass.
No real-app UI automation/full UI regression run, per user. **Export completeness scope is now
implemented** (still-frame export remains excluded); await the user's UI review.

Audio-only export and shared MP3/FLAC/PCM choices (implemented; UI review left to user).
Advanced export has Video + audio / Audio only as its first two-column-grid row. Both types
share the same audio radio rows, with MP3, FLAC, WAV/PCM appended in that order. MP3 uses
libmp3lame with standard 32–320 kbps rates (default 192); FLAC is lossless without a quality
control; PCM offers 16/24-bit (default 16). FLAC/PCM now force MKV for video, alongside the
existing VP9/Vorbis restriction; MP3 can use MP4 or MKV. Audio only collapses every video
control and the MP4/MKV row, preserves hidden video preferences, and derives output extension
from audio: AAC/FDK/qaac .m4a, Opus .opus in Ogg, Vorbis .ogg, MP3 .mp3, FLAC .flac, PCM .wav.
It exports the same generated final audio mix with video discarded, retaining timing,
volume, fades and silence. qaac already writes M4A: extract WAV then write final M4A directly
when no extras are supplied; remux only if custom ffmpeg arguments need applying. Detection,
progress, logs/cancellation/cleanup are reused. Advanced menu/button now say Export…; Simple
keeps Export video… and always exports video/x264/native AAC/MP4, without optional queries
or overwriting Advanced type/audio preferences. Added 37 core/real-export tests, plus six
MP3/FLAC/PCM VP9 cases; verified qaac direct overwrite, all standalone formats, the new audio
in video/two-pass, and actual WAV samples for placement/volume/fades/silence. Clean build;
83 export-focused tests pass. No real-app UI automation/full UI regression run, per user.
At this checkpoint export ranges remained next; now implemented above. Still-frame export remains out of scope.

VP9 optional two-pass constant quality (implemented; phase-1 follow-up). Advanced export now
shows `Two-pass` beside the encoder dropdown only for libvpx-vp9; Collapsed elsewhere, so it
occupies no width/margin until shown. Default off, remembered on export and across encoder
switches; Simple mode ignores it without overwriting the Advanced choice. Following
`vp9-2-pass.md`, pass 1 analyses the same script without audio (`-pass 1 -f null NUL`), with
CRF/`-b:v 0` and libvpx's default speed (omit selected speed to avoid the >4 single-core
first-pass slowdown). **Custom arguments apply only on pass 2**, per the user's clarification.
Pass 2 encodes at the selected speed and muxes the chosen audio, including the separate qaac
pipeline. Both video passes share a unique statistics prefix in the export temp dir; the exact
log is deleted with WAV/M4A on success/failure/cancellation. Progress names both passes and
weights analysis lighter; cancellation checks before each process and waits for killed-process
handles before cleanup. 19 new `Vp9TwoPassTests`, including five real audio/VP9 exports and
real pass-2 failure/cancellation-between-passes cleanup; clean build, all 520 tests pass.
Checkbox layout is covered by STA tests; real-app UI review left to the user at their request.
Still paused for phase-1 review; range and audio-only export remain next.

Export-dialog phase-1 review changes (implemented). Everything above Additional arguments now
shares one two-column grid: video encoder, quality, preset/speed, tune, audio, container, Save as.
Container and output moved below audio; the second column's controls have their own child layouts.
VP9's speed label drops `(cpu-used)`. Every video encoder now has changing CRF quality hints,
using approximate boundaries interpolated from the user's x264 19/23/27 comparisons (x265
24/28/32, AOM/SVT 23/30/40, VP9 25/32/38); the non-x264 tooltip notes source/preset dependence.
Only the selected available audio encoder's bitrate/quality box is enabled. VP9 remains
single-pass constant-quality (`-crf`, `-b:v 0`), not two-pass. Seven new tests cover hint anchors
and boundaries, shared-grid alignment/order and audio-box enabling; the existing switching test
also checks live slider hints. Clean build; all 501 tests pass. Real UI verified the layout,
VP9/x265 hints and Opus/qaac box switching; pre-test settings restored, no drags. Still paused
for phase-1 review; range and audio-only export remain next.

Export completeness, phase 1 (implemented; paused for review). Advanced export now selects
**encoders**: libx264, libx265, libvpx-vp9, libsvtav1 and libaom-av1 (both AV1 implementations),
plus native AAC / FDK AAC / qaac / libopus / libvorbis. Available choices come from the resolved
ffmpeg build's encoder list, cached once per path/size/write time. Each video encoder remembers
its own CRF and preset/speed; x264 tune remains x264-only. SVT uses 8-bit 4:2:0 output because
its encoder requires 4:2:0. MP4/MKV selection follows the agreed compatibility policy: VP9 or
Vorbis forces MKV, restoring the chosen container when that restriction disappears. Opus in MP4
works with the current build. Additional double-quoted ffmpeg output arguments override generated
encoding defaults, but inputs/outputs, encoder/container selection, range and progress plumbing
stay app-managed. qaac is still a separate audio pass; extra arguments go to the final ffmpeg pass.
Simple mode remains full-timeline x264 / native AAC / MP4 with no tune or extra arguments, does
not query optional encoders on dialog open, and never overwrites Advanced preferences.
New Core `VideoEncoding`/`FfmpegArguments`, expanded `ExportDialog`, 45 new tests (including
13 real exports with the PATH build, exact video-frame counts, encoder-cache invalidation and
STA dialog controls); all 494 tests pass. Real UI checks covered encoder switching, forced MKV,
x265/Vorbis + quoted metadata export, and Simple x264/AAC export with preserved preferences.
Pre-test app settings were restored; no drags. Next phase: export range (full / playhead-to-end /
custom start/end) and audio-only WAV / MP3 / FLAC / AAC (.m4a) / Opus (.opus in Ogg).
**Still-frame export was dropped at the user's request.** Stop here for phase-1 review.

Empty-clip trim runaway fixed (implemented). Dragging the right edge of an item with no
source/end limit (an empty clip, a looped clip, or a still/box/text with no main track) could
run away: `Refresh` auto-zooms out as the content passes the view, the wider view changes the
pointer→frame mapping, and the next mouse event asks for far more frames, so a one-second drag
could make a clip days long. Every right-edge trim (media, groups, empty clips, looped clips,
overlays, text and audio) is now growth-capped from mouse-down at 30 timeline seconds per second
of real dragging (the 30 s/s limit the user suggested). Bounded media therefore behaves the same
as empty clips and can no longer jump to a distant video end in one zoomed-out event; shrinking
and start-edge trims are not capped. `TimelineView.TrimGrowthLimit`/`MaxTrimGrowthFrames`;
3 new `TimelineTrimRateTests`; all 449 tests pass. A fast drag in a very zoomed-out view now lags
the pointer (use Ctrl+wheel for huge edits). The feel was not mouse-tested (no drag automation),
left to the user.

Default content length everywhere (implemented). The **Default content length** value in Project
settings (still stored as seconds in the dialogue, as `DefaultImageFrames` in the project) now also
sets the initial length of text, colour boxes and blur boxes (previously a hard-coded 3 s), and
the overlay-lane drop outline for a still image now spans that length instead of one frame (the
audio-lane outline uses it too, though stills cannot provide audio). Dropped still images already
used it for the real overlay/new-clip length; the preview now matches. `Edits.AddBox`/`AddBlur`
also default to it when no length is passed. 2 new tests (`AddBoxAndBlur_DefaultToTheProjects...`,
`DefaultLengthAppTests`) and all 446 tests pass. The outline and new-item lengths were not
drag-tested (left to the user).

Relink / replace missing media (item 3 of `nle-gaps.md`, implemented). Because everything
references media by id, pointing a bin item at another file changes only that item: clips,
overlays, masks, audio clips and audio replacements follow automatically. The bin's new
**Media file ▸** submenu holds **Reload media info** and one relink entry that renames itself to
**Locate file…** for a row whose file is missing and **Replace file…** for a present one; so a
healthy project's menu has the same seven top-level lines as before. The dialog starts in the
old folder with the old file name filled in and uses the import filter. The chosen file is
probed like an import (ffprobe, or the measurer for `.avs`) and refused without an undo step when
it is a different kind of media (an audio-only file for a video row, a still for a video row),
an `.avsi` library, the project's own generated script, a path another bin row already uses, or
the row's current file; the status line says which. A usable file swaps `Path` and the details
that described the old file (`Info`, size/write-time stamp, measured frame count), then the exact
count is measured again and ranges past the new end are clamped like any measurement. One undo
step per locate or replace (`Locate media` / `Replace media`), and the source viewer reopens when
it was showing that item.
The same submenu holds the bin-wide **Locate all missing media (3)…**, shown only while two or
more files are missing (a single missing file is the row command, so the menu never lists both
for the same job). It asks for the folder that now holds the files, and every still-missing
row with a same-named file there is matched (exact names, no recursion, skipping names another
row already uses), confirmed once with the list of matches, and relinked as one undo step; skipped
files are named in the summary. The same matcher is offered after a single manual locate when the
chosen folder also holds files for other missing rows, and double-clicking a red row opens the
locate dialog instead of the source viewer. The inspector's Media info adds
`File not found – right-click the bin row → Media file → Locate file…` for a missing item, and
the status line after opening such a project points at the fix. New `Core/Edits.RelinkMedia`,
`MainWindow.Relink.cs`, 5 `RelinkTests` and 3 STA `RelinkAppTests`; all 444 tests pass. The
dialogs, the two confirmation prompts and the batch flow were not driven automatically (file
pickers and message boxes): left for the user to review.

Autosave and crash recovery (item 2 of `nle-gaps.md`, implemented). A timer (default 60 s,
`AppSettings.AutosaveSeconds`, `0` = off, set in File → Options) writes the project while it has
unsaved changes to `%APPDATA%\AvsSplice\autosave`: one `*.avsautosave` file per project, named
from the project file name plus a hash of its full path (`untitled-<pid>` for a never-saved
project), holding a small header (original path, title, UTC time) plus the project JSON with
**absolute** media paths, written atomically (temp + move). A tick whose serialized project
matches the last one writes nothing, so idle and playhead-only sessions never touch the disk;
a failed write is logged, reported once in the status line and retried on a later tick. The copy
is deleted when the project is saved (`Ctrl+S`), when New/Open replaces the project (its changes
were saved or explicitly dropped) and when the window closes cleanly; cancelling the save prompt
on close flushes one immediately.

The next start (after a command-line file is opened, and from `ContentRendered` rather than
`Loaded` so the window has painted behind the message box instead of staying blank white) offers
the pending copy for the open project, else the newest: “Recover the unsaved changes to “X” from <time>?” Yes loads it as an
unsaved project with its original path, adopts the file so later edits keep updating it, and
flags missing media like a normal open; No deletes only that file. Copies older than 14 days or
beyond the 10 newest are pruned at startup, together with temp files a crash left behind;
declining one of several leaves the others and says where they are. Playhead, zoom and the open
group are not restored (the project file does not store them). A recovered session keeps writing
the file it adopted, so an untitled project's copy (named after the crashed process) is updated in
place rather than duplicated. New `Core/Autosave.cs` (11 tests) and
`MainWindow.Autosave.cs` (7 STA tests); all 436 tests pass. The real crash recipe (edit →
`taskkill //F` → relaunch) and the prompt's look are left for the user to review.

Timeline snapping (the first item on the release shortlist, implemented). Drags and media drops now
line up with the playhead, frame 0 and both edges of every visible timeline item within 4 screen
pixels at the current zoom. The dragged item's own edges are removed as targets, so it never
sticks to its starting position (even when the playhead is parked there). Trims snap the moving
edge; overlay/text/audio moves snap whichever edge is nearer; audio/overlay drops snap their
start; main-track end trims snap too (looped clips are excluded because their right edge changes
in whole playback steps). Segment reorder and playhead scrubbing stay unsnapped. Shift while
dragging bypasses snapping and a cyan guide line marks the active target. Preview overlay/text
moves use Ctrl for axis lock; Shift disables snapping. Corner overlay resizes keep the aspect
ratio unless Shift is held. The pure
candidate/nearest-edge math lives in `Controls/TimelineSnap.cs`; 11 unit tests cover the
threshold, span edges and candidate filtering, and all 418 tests pass. Visual drag review is
left to the user (no drag automation); Help text documents the Shift bypass.

The Preview (F2) and Source (F4) tab tooltips were removed at the user's request: they only
appeared while hovering the tab you were already on (so they could not help discovery) and,
because WPF places a tab's tooltip below its header, it landed on the timeline breadcrumb bar
looking like one of its buttons. F2/F3/F4 stay discoverable from View menu and Help.

Overlay/text scaling on project-size changes (the last *TBD before release* item, implemented).
`Edits.ApplySettings` now also reacts to a width/height change: overlay X/Y, box/blur sizes and
media stretches scale by the width ratio horizontally and the height ratio vertically, as do
position keyframes; text anchors and keyframes likewise, and the text font size follows the
height (it scales linearly with the vertical resolution). Media overlays that used their native
size get explicit width/height (what they rendered at before the change), so the picture keeps
its share of the frame instead of a fixed pixel size; a scaled size within 5% of the native one
turns native again (null), so scaling down and back up ends exactly as before. Values are
derived from the current ones, so other round trips may drift by a pixel through rounding.
Custom code is not rewritten (the user's job). The project-settings dialog shows a status line
when the size changed. 9 `ProjectScaleTests`; all 407 tests pass. Visual review is left to the
user.

Copy/paste of timeline items (M5 follow-up, implemented). `Core/Edits.Clipboard.cs` copies one
item (segment incl. empty/group clips, overlay/box/blur, text, audio) into an in-process,
serializable `TimelineClip` payload: deep-cloned model JSON via `ProjectFile.Clone`, plus the
media refs (`{id, path}`) and the definitions of any referenced group subtree. Pasting clones the
payload again (the clipboard never changes), resolves each media by id-then-path in the target
project (missing files refuse the paste and name the file), rescales every frame value when the
projects use different fps (a throwaway project reuses `Edits.ApplySettings`, so group content,
clip windows, keyframes and media clamps follow the normal fps rules), and clamps ranges to the
target media. Video/group clips paste immediately after the clip under the playhead (appended
past the end); overlays/text/audio start at the playhead on their copied lane or the first free
one. Copied groups are deep copies with fresh ids and names `Foo copy`, `Foo copy2`, … (nested
groups get their own copy names; sanitized label uniqueness is enforced). One undo checkpoint per
paste/cut/duplicate; the pasted item is selected and the playhead moves to its start. App wiring
is `MainWindow.Clipboard.cs` (Ctrl+C/Ctrl+V/Ctrl+X/Ctrl+D, Edit menu, Help). The clipboard
survives opening another project. 15 Core + 3 STA window tests; all 398 tests pass. Visual review
is left to the user (no drag automation).

Scope decisions recorded (no code change): *Non-goals* now lists what is explicitly not being
done, overlay scaling on project-size changes (later implemented, see above), and *Possible future
changes* is reordered by priority (export options/codecs first).

Custom-code text now renders on a local, rotation-padded RGB32 square with its alignment anchor
at the centre, rather than a project-sized frame at the final position. Core's `TextCanvas`
measures actual Subtitle coverage (including halo/multiline/italic overhang) at a safe local
anchor, with a bounded native measurement canvas and a style/pixel-phase cache. Custom code
runs before screen placement, including for animated anchors; returned dimensions are centred
back on the anchor. Ordinary no-code text is unchanged. Existing code that assumed project-sized
input/screen coordinates changes behaviour intentionally. Alpha preservation is still the
plugin's responsibility; large blur/zoom/translation effects may need extra padding. Preview
boxes still describe unprocessed text. Twelve new runtime tests cover all nine alignments with
90/180-degree turns, off-screen text recovery, fractional positioning and animated rotation;
all 380 tests pass. Visual review with the user's custom Rotate plugin is left to the user.

Overlay animation, phase 1 of 3 (model + generator, no UI yet). `OverlayItem.Keyframes` (any keyframe = animated; no "off" state, a static overlay writes
nothing to the project file; frame relative
to Start, X/Y, easing Linear/EaseIn/EaseOut/Smooth for the move to the next keyframe);
`PositionAt(localFrame)` is the single source of placement. Decisions: a start-edge trim keeps
the motion fixed on the timeline (keyframes shift and may go hidden outside 0..Length-1, kept so
trimming back restores them); X/Y edits on an animated overlay create/update the keyframe at the
playhead (refused outside the overlay); toggling Animate off removes the animation (clears the
keyframes, keeps the shown position; the user replaced the separate Remove button with this); a preview resize keeps one size for the whole
overlay. `Edits.Keyframes.cs` has the operations; fps rescale, grouping and the timeline start-edge
trim update keyframes. Generation: 0/1 keyframe or 1-frame overlays keep the static
script; otherwise a per-overlay `avssplice_ov_motion_<n>` helper (unique across groups, inserted
before group functions) is run by `Animate(ov, 0, n-1, helper, 0.0, clips…, n-1.0, clips…)`, with
the shared `avssplice_ease` doing the same double arithmetic as `OverlayMotion.Ease`. Blur
boxes clip, even-size and sample their region inside the helper, so the blur really moves. 18
`AnimationTests` (rendered box position equals `PositionAt` on every frame in YV12 and RGB32;
animated blur equals a static blur at the same spot); all 355 tests pass. Next: phase 2
(inspector: Animate toggle, Remove animation, easing, add/delete/prev/next keyframe buttons),
phase 3 (preview box at the animated position, motion path + nodes, timeline ◆, Simple mode).
Phases 2 and 3 are implemented (see `app-ui.md` → Inspector "Overlay animation" and Preview);
the timeline shows `ƒ ◆ name` only (per-keyframe marks on the item were rejected). Animation now also applies to text anchors (the user extended the original overlay-only scope).
Text has the same Animate toggle, keyframe navigation/editing/easing, preview path and nodes,
and timeline ◆ indicator. Enabling resolves empty X/Y from Subtitle's alignment defaults;
font/style remain fixed. Generation renders text at the animated anchor per frame, including
fades and isolated custom code. Shared `IPositionMotion` keeps edits/interpolation identical.
Animating opacity is unnecessary (fade in/out already does exactly that); animating size is a
future idea (see *Possible future changes*). Visual drag review is left
to the user; no mouse-drag automation is attempted. UI duplication is removed:
`MainWindow.Motion.cs` owns the common inspector/edits/navigation, with thin wrappers in
`MainWindow.OverlayAnimation.cs` (renamed from `MainWindow.Animation.cs`) and
`MainWindow.TextAnimation.cs`. Build succeeds; all 363 tests pass (six text-animation cases
for edits/JSON, grouping/fps and rendered RGB32/YV12 comparisons with fades/custom code;
two STA inspector cases cover both wrappers' toggling, moves, add/delete and easing).
Turning Animate off now asks for confirmation before deleting added/edited keyframes (text
and overlays, including hidden keyframes). An untouched automatic initial keyframe is exempt.
Cancel leaves the motion/project/undo history unchanged and restores the toggle to on.
The STA inspector regressions cover exempt removal, edited-seed/multiple-keyframe cancellation
and confirmed removal; visual review of the actual dialog is left to the user.
Preview motion nodes at the item's current X/Y no longer intercept left-clicks or show a
hand cursor: clicks there can start a move, even if that node is a different frame. Applies
to overlays/text and all coincident keyframes. Diamonds remain visible; right-click deletion
and inspector navigation remain available. Five non-gesture regressions cover initial/current
keys, holds after the last key, coincident nodes, moving positions and zoom-independent hits.
Build succeeds; all 368 tests pass. Visual drag review remains with the user.

Media info reload: externally replacing a media file (same path, new resolution) now updates the
bin row and the inspector's **Media info** instead of showing the saved probe. `MediaItem`
stores the file size and last-write time next to `Info`; a stamp mismatch re-probes after a
project opens, when the window regains focus (2 s throttle), or via the bin's **Reload media
info**. A resolution-only change keeps the measured frame count; a duration/fps change measures
again and clamps ranges past the new end. The preview is forced to reopen because the generated
script text can be unchanged. Unit tests cover stamp detection, JSON round-trip and
`MediaInfo.SameAs`; all 334 tests pass. Verified in the app by opening a project whose media
was replaced (1280×720 info → 320×240 file) and by replacing the open file with 640×480 and
restoring the window; the bin row followed both times.

Preview overlay resize: a selected overlay now shows eight grips on its preview selection box
(text keeps move-only). Dragging a grip resizes with the opposite edge/corner fixed; corner
grips keep the starting aspect ratio unless Shift is held; Escape cancels, and the model is only
touched on mouse-up (one undo checkpoint, "Resize overlay"). Sizes are whole project pixels,
minimum 1, written as explicit `Width`/`Height` even for a media overlay that was using its
native size (resizing back to it changes nothing). The math lives in `Preview/PreviewResize.cs` and is covered by 8 new unit
cases; all 331 tests pass. Visual review of the grips/drag left to the user (no drag automation).

Custom overlay code + Image alpha: generation now preserves existing alpha directly (with
RGB32 conversion), omitting the redundant input ShowAlpha/AddAlphaPlane round trip. Other
mask types, returned-alpha compositing and output-mask fades are unchanged. Added generation
and runtime regressions for preserved/modified alpha.

Group inspector polish: hide the project format summary while editing a group (it remains
visible on the project timeline); the fades box is now titled `Group (label)`, without quotes
or a `(fades)` suffix. Added a project → group → project inspector regression test.

Group navigation follow-up: closing a group now follows the current content frame back into
its parent instead of restoring the pre-open playhead; breadcrumb jumps do this at every level.
Opening/closing account for output trim, speed and loops, with trimmed-out content clamped to
the nearest visible frame and the original loop occurrence retained. Parent zoom/scroll still
restore. Added 16 mapping regression cases; visual review left to the user (no drag automation).

Waveform fix: collapsed-group extraction now explicitly sets AviSynth's working directory
to the project folder (first media folder for unsaved projects), matching preview/export.
Previously the temporary waveform script folder broke relative plugin/media paths in custom
opening/item code, silently hiding group waveforms. Reproduced on `bigdemo/volcontrol-supported.avsproj`;
all three audible top-level group waveforms extract after the fix. Added a generated-audio
cache regression covering a project folder distinct from both media and temp folders; all
five waveform tests pass with this PC's discovered FFmpeg as well as the bundled runtime test.

Last updated: **project custom code at both ends (implemented)**. A project has independent
start and end AviSynth blocks, and any timeline item (segment, empty clip, group clip,
overlay/box/blur, text, audio) can have its own code block. Start code is emitted after the
decoder `LoadPlugin` and the portable `ProjectVideoSource` / `ProjectAudioSource` functions,
before other helpers/media/timeline code. End code is emitted after all timeline code,
immediately before the final `return last`.
The selected decoder is now always loaded (autoload when no path is configured), including
image-only group previews, so custom code can decode files in every timeline. Generated video,
overlay/mask and audio loads use these functions too. Shared options include aliased `track`
(LWLibav `stream_index`), video `colorspace` (`format`), and audio `fill_gaps` (`fill_agaps`,
explicit 0/1); portable audio `av_sync` maps to FFMS2's `adjustdelay`. Native defaults are kept
for omitted options. Four new tests cover preamble order and real decoding with both installed
plugins, including an image-only group's opening/item code. All 298 tests pass.
Items are wrapped in generated `avssplice_custom_<n>(clip)` functions so `last` is defined and a
user `return` cannot end the generated script; code runs after the item's ordinary trim/conversion
processing and before its parent join/transition. Overlays get their selected input mask packed
into the picture alpha (Mask=None supplies opaque alpha), then the returned alpha becomes the
compositing mask and fades/opacity apply to that output; text is rendered (and coverage-masked)
onto an isolated RGB32 canvas before the code runs, so it never filters the underlying video.
Audio code runs on the trimmed contribution before volume/fades/padding/mixing. Preview and export
resolve relative paths from the project folder (first media folder for an unsaved project),
not the generated temp-script folder. File → Project custom code… and root-inspector
Custom AviSynth code open the same resizable code dialog; the project dialog also chooses which
block (Start/End) is being edited with an `Insert at:` combobox. It reopens on the block last
shown in that project and resets to Start for a newly created or opened project. Each item panel ends with a Custom AviSynth
code button, and the timeline `⌨` item-label indicator uses the same dialog with Apply/OK/Cancel
semantics and undo checkpoints. The project buttons are hidden inside groups; Simple mode hides
all project/item code buttons, the project custom-code menu item and the indicator (the label
drawing only), and guards the project-code dialog entry point, but still generates the code.
A mode-switch regression test verifies the project Settings button stays available, existing code
is preserved, and project/item code still renders in Simple mode. All 299 tests pass.
294 tests pass (CustomCodeTests + a FrameServer working-directory test).
Project-wide inspector buttons now sit below the fades grid in a wrapping StackPanel,
matching the bottom placement and spacing of item Custom AviSynth code buttons.
The waveform runtime test now discovers decoder plugins through the app's `Tools` resolver
and saved app settings instead of a machine-specific FFMS2 path; all 294 tests pass here.

Earlier: **prefixed, readable script variable and group function names** (prep for M4 custom
code): every generated AviSynth variable and helper/group function now uses the `avssplice_`
prefix (`avssplice_video_<stem>`, `avssplice_audio_<stem>`, `avssplice_overlay_<stem>`,
`avssplice_mask_<stem>`, `avssplice_script_<stem>`, `avssplice_group_<label>`,
`avssplice_seg_<n>`, `avssplice_ov_<n>`/`_pic_`/`_mask_`, `avssplice_aud_<n>`,
`avssplice_txt_<n>`, `avssplice_duck`, `avssplice_import_source`, `avssplice_downmix51`). Media
stems come from the source filename (lowercase ASCII, runs of spaces/punctuation collapsed to a
single `_`, trimmed; deduplicated in bin order with `_2`, `_3`, …); audio sources are shared
between main-track `AudioDub`, replacements and audio lanes so a video's audio is decoded once.
Group functions are named from the group's sanitized label (`"Group 1"` →
`avssplice_group_group_1`), group labels must be non-empty and unique by sanitized function name
across all timelines (inspector reverts and shows an error dialog; `ProjectFile.Deserialize`
forcibly renames hand-edited duplicate/blank labels). 277 tests pass.

Earlier: **groups / compound clips implemented** (core model, undo-safe edits,
group generator functions `groupN()`, nested groups, group-only preview, group clips on
the video lane with an output trim, one Group button/Ctrl+G that both starts
multi-select and then groups (Escape cancels), Group/Ungroup, breadcrumb and Escape
navigation, group inspector). Group functions take every media clip they use as
parameters (AviSynth does not expose top-level variables inside functions), and the
generated script for the real `vids/testproject.avsproj` was evaluated in AviSynth+ to
check that a grouped scene has the same frame count as its flat equivalent. Selected
overlays/text/audio are trimmed at both ends of the selected video run when grouping.
Undo/redo records the timeline an edit belongs to (project or group path) and the view
(playhead, zoom, scroll) at the time, then switches back there before applying the
snapshot, so undoing an edit made in another timeline shows it instead of rescaling the
current one. Deleting media (or a video clip inside a group) no longer drops empty
groups: their parent clip and In/Out are kept, the group can still be opened, and the
generator reports it as an error (no preview) until a replacement video is added.
265 tests pass (24 group tests, 8 equivalence tests). Manual UI testing is the next step; the
manual test list marks which cases the automated suite already covers (`✅ auto`,
still-manual remainder filled in after the check box, `◐ partial` for cases only half
covered, plus a short list of automation gaps worth closing). An MCP server
(`winapp-mcp`, global pi config, reached through codemode so it costs no prompt space)
now lets an AI session drive the real app: UIA tree with AutomationIds, reading and
setting inspector values, labelled clicks, keystrokes and `PrintWindow` screenshots; a
small `SendInput` helper in the shell adds timeline drags (asked for per run — the user
moves the chat window to the second screen first). See `docs/ui-testing.md` for the loop,
coordinates, the blind spots (the custom-drawn timeline has no automation elements) and
the follow-ups that would fix them. `Windows-MCP` was trialled and dropped: 20 tools
declared into the prompt, and its coordinate input was blocked by a stuck control lease.
The first manual pass (2026-11) verified 12 of the grouping checks end to end — group
creation with overlays/text (counts, colour, duration, transition kept, nothing lost), the
group inspector fields, Open/Close with breadcrumb and badge, playhead restore, split
refusal, the Ungroup loops refusal and confirm box, delete-asks-first plus undo, and
right-edge drag/inspector Out clamping with one undo step per drag. Real drags are driven
by a small `SendInput` helper because UIA cannot drag painted timeline items. Two bugs
found and logged: window shortcuts (Esc, F1, Ctrl+Z…) stop working
while keyboard focus is null after a frame-box or inspector commit, and the status bar
keeps a stale message after deleting a clip or undoing.

Both focus paths are fixed: frame-box/inspector commits now hand focus to the timeline
(`FocusTimeline`, also used by `Preview.FocusReleaseRequested`) instead of calling
`Keyboard.ClearFocus()`, the window's text-field guard covers editable combo boxes, and the
timeline no longer draws a dotted focus rectangle (`FocusVisualStyle = null`). For
automation the timeline now has a real UI Automation peer whose Name is a one-line summary
and whose HelpText dumps the context, selection, view and every item with its frames
(`TimelineAutomationPeer`); media rows report their file name and breadcrumb crumbs carry
`Crumb<n>` ids and `Breadcrumb: <level>` names. The drag helper lives in `tests/ui/drag.ps1`
(repo, screen pixels) instead of `%TEMP%`. Verified in a second manual pass: the item peers
select clips by name, the lasso selects 9 mixed items, a three-level nest (Project ▸ Group 1 ▸
Group 2 ▸ Group 3) keeps 652 frames and the right content at every level, breadcrumbs close the
whole chain, a playhead parked outside the clip clamps to local 0 and restores exactly, and
File ▸ Save project as… while three levels deep writes the whole project (all groups in the JSON,
`group3` defined first in the `.avs`). A third pass (2026-11, ~20 more cases, all ticked in the
manual test list) exercised the refusal
paths (non-contiguous / no video / item outside the run, all modal), cancelling a trim warning,
single-clip groups with duplicate names, adding text/box/blur/empty inside a group, split/delete
inside a group, the source viewer's “Update segment” editing the group's clip (checked in the
saved JSON), playback/seek/F2 keeping the group context, empty groups and adding a replacement
video, undo steps staying separate across timelines, media deletion removing only its uses, the
key bindings and the F1 help text, per-timeline zoom restore, and the first-error messages. Five
more small bugs were logged (status bar after a successful split, ungroup refusal wording,
overlay ids in messages, media-delete confirm wording, help text about double-clicking a group
clip). The user's own pass covered Ctrl+click selection,
double-click to open, undo/redo of group creation and ungroup, nested undo/redo jumping to the
right timeline, the empty-clip fallback colour, reordering inside a group, Simple mode and an
export of a grouped project; all of that is ticked in the manual test list. Bugs open there: none — 2b was a
tooling blind spot, and the rest were fixed in a fourth pass (2026-11) together with the
design change below. **A group clip's label is now its name**: `Group.Name` is gone, old
files migrate `groups[].name` into the referencing clip's label on load, grouping seeds a free
`Group N`, and the inspector shows one panel (`Segment N of M`, then a group-only block with
the counts, content length and Open/Ungroup, then the clip fields where Label is the name).
That pass also fixed: the stale status after delete/split/undo (each now says what happened),
the timeline-length label taking the whole project's frame count after a save inside a group,
Media info following the media-bin highlight (the highlight is dropped when you pick a
different timeline item; the Source tab keeps its media), and four wording bugs (ungroup
refusal gives the Out frame, messages name overlays by file name, the media-delete confirm
mentions overlays/text, the help says a group clip's double-click opens the group).
257 tests passed at that point (24 group tests). All of that was then checked in the running app: legacy
`name` → label migration on a nested-group project (existing labels kept), the single
`Segment N of M` panel with its group block, split/delete/undo statuses, the ungroup refusal
giving Out 651, Ctrl+S inside a group leaving the label and Script tab on the group, the bin
highlight dropping when another clip is picked, a label rename reaching the item, crumb, badge,
status and fades panel, an emptied group still opening, and the new media-delete wording.
Still unverified in the app: the rewritten F1 help text (bug 11) and the overlay names in
group refusals (bug 9, covered by a unit test).
The user then ran an **equivalence pass**: the same material built ungrouped, partially
grouped, fully grouped, with several groups and with nested groups — including a title-screen
group dissolving into the next video, group content trimmed, and an audio clip with its main
track partially muted (`MainVolume`) inside a group and on the main timeline — saved as separate
projects and compared. Video was compared by loading each pair into one AviSynth script as a
subtraction overlay — a black frame everywhere means identical — in both directions, once with
the projects' generated `.avs` files and again with the exported `.mp4`s; audio by subtracting
the AAC tracks extracted from those exports in an audio editor (silence = identical).
Everything matched in length and content. That is the first real coverage of a grouped
preview/export matching a flat one, of a dissolve into a group, and of `MainVolume` ducking
inside a group (*Equivalence pass*, 4 more cases ticked).
The same comparison is now in the suite: `GroupEquivalenceTests` generates the scripts and
compares decoded frames and audio samples (no overlays, no audio editor), using those saved
projects and `.mp4` exports when present and a built-in flat/grouped/nested build otherwise,
plus a `badmatch` control that must be reported as different, 264 tests in all. The built-in
case keeps the group's out boundary a hard cut on purpose: a transition on a group clip fades the
group's whole composite, which is the feature the user wanted, and the two
`TransitionOnAGroupClip_…` / `TransitionIntoAGroupClip_…` tests assert it (see the decisions
log).
`docs/IMPLEMENTATION.md` documents the implementation (model, generator, UI context, gotchas)
and `docs/app-ui.md` the main-window details; the grouping decisions are in the log below.
Fix any bugs the manual pass finds.
Before that: overlays, text and audio clips can no longer be dragged past the end of the
video (moves and right-edge trims clamp to the main track's last frame; the inspector is
not clamped, and the video lane itself never is, so trimming/deleting video that leaves
items overhanging still just warns). The timeline bar shows the first script problem as a
plain orange sentence on the same row as the segment/frame count (e.g. "Overlay is cut
off at the end of the video (70 frames).", truncated to fit), while the Script tab keeps
the same full messages with their script variable names: problems are now
`ScriptProblem { IsError, Kind, Variable, Text }` instead of strings. Text that runs past
the end is now warned about too (it already was silently cut). 232 tests pass. Before
that: moving between inspector text fields (e.g. Fade in / Fade out / Fade
colour) no longer sometimes needs a second click; an unchanged/invalid field losing
focus was force-refreshing and clearing the focus of the field just clicked. Timeline
clicks now hit-test before committing a focused inspector edit, only open on a
double-click of the already-selected item, and media-bin rows update in place instead of
being rebuilt on every edit. The source loader chosen in Advanced project settings is now
an app setting and seeds new projects (including in Simple mode) while its plugin is
still available. Video-lane bar colours are now actually distinct per media item (user
report). While a new project's "match first clip" format is still undecided, the add
commands (blank clip, text, box/blur, overlays, audio, timeline inserts) are disabled and
guarded; imports (including images/audio into the bin) stay allowed. 224 tests pass.
Per-user Inno Setup installer and `installer-extras` packaging added earlier (213 tests).
M3c (speed, loop, crop, blur box + UI feedback round) done and tested by
the user; preview overlay/text dragging added. The app was renamed
**AvsSplice** (see the decisions log). M4 (custom code) and M5 (polish) followed; see the
current milestone table further down.

| Milestone | State | Commits |
|---|---|---|
| M0 frame server + `.avs` player | ✅ done | `777730a` … `be17390` |
| M1a Core model / probing / generator | ✅ done | `42d35c4`, VFR test `86915b8` |
| M1b Editor UI | ✅ done, manually tested by user | `a3305f6` |
| M1c Export | ✅ done | `93748b9` |
| M2a Text + audio model/generator | ✅ done (no UI yet) | `2a4b037` + MainVolume>1 fix |
| M2b Text/audio UI | ✅ done | |
| M3a Overlay model + generator | ✅ done | `5fe55b7` + fixup `d5dbad0` |
| M3b Overlay UI | ✅ done, tested by user | `cce34ae` + in-point rework |
| M3c-a Speed/loop/crop/blur model + generator | ✅ done, tested by user | `a5bd089` |
| M3c-b Speed/loop/crop/blur UI, "Add ▾" menu | ✅ done, tested by user | `9c5e3fe` … `02e033a` |
| M4 custom code | ✅ project start/end code + per-item code (custom source, plugin management not built) | |
| M5 polish | ✅ waveforms, shortcuts (thumbnails, autosave deferred) | |

166 tests pass, clean build, 0 warnings. Removed `DetectsFdkEncoderSupport`, which
assumed the local deps ffmpeg had FDK support; added 12 empty-clip cases. Export now offers native ffmpeg AAC,
FDK AAC (`libfdk_aac` VBR, only when the selected ffmpeg lists it) and qaac in
that UI order; default preference is qaac → FDK → native. A follow-up fixed missing dialogue in
`vids/pe.mkv`: its English AAC is 5.1, and the previous stereo normalization took
only front left/right, discarding the centre. Recognized 5.1 layouts now fold the
centre into both sides and the surrounds into their respective sides. Verified
against decoded samples from the file in both Source and timeline scripts.

`.avs` files that return video can now
be imported with Ctrl+I or by dropping them on the window, then used from the media
bin like other video sources. The standalone `.avs` player and its auto-reload
option were removed: Ctrl+O opens projects only, and video export uses the timeline.
The centre tabs are now **Preview** (always the timeline), **Script** (generated code),
and **Source** (only when an available media file is selected). Source follows bin selection
while active and returns to Preview if no available media is selected. Audio-only files can
be played in isolation with the usual transport and without video in/out controls. F2/F4 and double-click
still work. Imported scripts remain external dependencies
(not editable sub-timelines); keep
their files and plugins available and import only scripts you trust. If a script
changes its output format or duration, remove and reimport it to refresh metadata.
Runtime tests cover nesting; drag/drop is left for the user's UI check.

Inspector timing/layout consistency follow-up
implemented, awaiting user UI checks. The user verified the focused-inspector FPS fix.
Mouse checks remain for the user. (M3b note:) Checked by the agent (UIA, no mouse):
`vids/m2b-smoke.avsproj` opens and draws lanes/items; "Add text" picks a free
lane, selects it and opens the text panel; multiline text with quotes, size and
empty outline apply and render in the preview. Everything with the mouse
(click-select, drag/trim/drop) is the user's to test – posted mouse messages
don't reach WPF, so the agent can't drive it.

### M2b (built)

1. Audio-only files import (bin shows `~N frames` from ffprobe; no `MediaMeasurer`).
   "Add to timeline" puts them on the first free audio lane at the playhead.
   Double-click/F4 now opens audio-only Source preview.
2. `TimelineView`: header gutter; under the main track, text lanes and audio
   lanes, each group showing only its used lanes (min 1, no empty spare lane – user's
   request). Dragging an item below the last lane creates one new lane, only if the
   item's lane keeps other items (stops runaway lane creation). One selection (`TimelineSel`: segment/text/audio) drives the inspector
   and Delete. Text/audio items move by drag (also across lanes in their group)
   and trim by their edges (audio start-trim changes `Start`/length/`Out`, never `In`; see follow-up below).
   Media dropped on an audio lane → `AudioClip` at that frame, on the first lane from
   there where it doesn't overlap (ghost outline while dragging); main-track drops unchanged; audio-only media can't go on the
   main track, silent media can't go on audio lanes.
3. Inspector: Text panel (multiline – Enter = newline, Ctrl+Enter/leaving applies –
   start/length, font, size, colour, outline (empty = none), bold/italic, align 1–9,
   X/Y (empty = default), fades), Audio clip panel (start, in/out, volume, main
   volume, fades, label), segment "Audio volume". Media info shows the replacement.
4. Media bin context menu "Replace audio with" (✓ current, other audio-capable
   media, or the file's own audio); the bin row shows "audio from X". "Add audio
   only (at playhead)" for videos with audio (first free audio lane).
5. `T` / "Add text [T]" / Edit menu; Delete removes any selected item; all undoable.
6. (Later replaced: no auto-fit mode, see M3c-b.) Inspector edits don't reset the view.
   Preview shows text/audio-only timelines (blank clip) instead of the placeholder.
7. Per-lane master volume: not wanted (user: too many ways to adjust volume).
8. Playback fixes (pre-existing M0 bugs, found with `vids/user.avsproj`):
   - `Play()` bumped the generation before setting `_playing`, so the worker could serve
     the last scrub request (e.g. the pause frame) under the play generation; it sat at
     the head of the play queue and froze video until the clock reached it.
   - At the end of playback the last frame wasn't re-requested, so the idle worker
     re-served an older request (frame 0 – black for clips that fade in).
   - The clock/audio start only once the first frame is ready.

User feedback round 1 (after `892c1ea`) applied: items 2, 4, 8 above.

### M3a (built) – overlays in the model and the generator

An overlay is a picture placed over the main track: a media item (video or still
image) or a solid colour `box` (W×H, colour, opacity). Overlays live in lanes;
lane order is stacking order (lane 0 first, so higher lanes end up on top) and
they are always drawn **beneath the text track**. They never contribute audio.

- Model: `OverlayItem` in `Model/Overlay.cs`, `Timeline.Overlays`;
  `Edits.AddOverlay` / `Edits.AddBox` (first free lane from a given lane).
- Placement: `X`/`Y` in project pixels (negatives allowed), optional
  `Width`/`Height` stretch (one may be omitted → aspect ratio kept).
- Transparency: `None` (opaque), `Alpha` (image/video alpha), `ColorKey`
  (colour + tolerance), `MaskClip` (a second media item, white = opaque).
- Opacity 0..1 and fade in/out in frames. Fades ramp the mask with
  `FadeIn0`/`FadeOut0`, so an overlay without a mask gets a plain white mask
  when it fades.
- Blend modes: AviSynth's own set – blend, add, subtract, multiply, darken,
  lighten.
- Generator: overlay sources are loaded at native size in their own format
  (never fitted to the project); each item splits the track
  (`last.Trim(0, length=s) ++ overlay-frames ++ last.Trim(e+1, …)`), so the
  total length never changes. Runtime tests cover boxes, alpha and luma masks,
  fades, lanes, text-on-top, odd sizes and length/audio preservation.

AviSynth gotchas found while building this (all verified in runtime tests):

- `Overlay` on a 4:2:0/4:2:2 base needs even overlay dimensions in the
  conversionless paths; odd sizes fail with "planar frame wasn't mod2".
  `use444=true` fixes it (and keeps the format and audio).
- `ShowAlpha` needs RGB32/RGB64/RGBA/YUVA – a YUV clip errors, so the mask is
  built from `ConvertToRGB32()` first.
- `ColorKeyMask` needs an opaque starting alpha: `ResetMask()` first.
- `Trim` past the end clamps (it doesn't error), so a short overlay would
  silently shorten the whole video; the generator pads with
  `Loop(-1, last, last)` to hold the last frame.
- `ImageSource(pixel_type="Y8")` gives a full-range mask (255 = opaque);
  `color=`/`ConvertToY()` give TV range (235) which never reaches full opacity.
- `heart.png` is a white heart on black (a natural luma mask);
  `heart-transparency.png` is the inverse – a heart-shaped hole in an opaque
  black plate (alpha 0 where the heart is).

### M3b (built, tested) – overlay UI

1. `TimelineView`: a new `TimelineItemKind.Overlay` and an overlay lane group drawn
   **between the video track and the text lanes** (user's rule: overlays are picture
   content, above the video, always below the text; lane order is stacking order).
   Like the other groups it shows the used lanes but never fewer than one, so there is
   always one lane to drop onto. Items show the label / file name (`box W×H` for boxes)
   plus opacity, mask and blend mode, and their fade wedges. Items move by drag
   (frame + lane within the group, one new lane past the last) and trim by their edges.
   Drags never touch `In` (see "In points" below): the start edge moves the start with
   the end fixed (so the length follows), the end edge changes the length only, and both
   stop at the frames the source has left after `In`.
2. Media dropped on an overlay lane → `Edits.AddOverlay` at that frame and lane, then
   centred in the frame (ghost outline while dragging, like audio). Audio-only media is
   refused there.
3. `O` / "Add overlay [O]" / Edit menu / bin context menu "Add as overlay" place the
   selected media at the playhead; `B` / "Add box [B]" adds a semi-transparent box
   (half the project width, 1/6 the height, at 72% down, opacity 0.7) – a backing plate
   for text or a dimmed region.
4. Inspector overlay panel: kind/media, start, length, in, opacity, X/Y (negatives
   allowed), width/height (empty = native; required for boxes), colour (boxes), label,
   blend mode, mask (none / image alpha / colour key / mask clip), key colour +
   tolerance (enabled for colour keys), mask media (enabled for mask clips, defaults to
   the overlay's own media), fades, delete. All undoable; each box commits only when the
   value actually changed. The lane is drag-only, like the text lane – the inspector has
   no lane field.
5. Delete (`Del`) removes a selected overlay; "Remove media" counts overlays and mask
   clips as uses before warning.
6. The shortcut list (Help) documents `O`, `B` and overlay dragging.

In points (user feedback round 2, after trying M3b):

- `In` is the first source frame the overlay shows. It is **only** changed in the
  inspector – timeline drags never change it. Before this, dragging the start edge
  shifted `In` as well, which made the picture slide and the item's length hard to
  reason about.
- Still images and boxes have no meaningful `In`: they always show the same picture, so
  the field is disabled and the generator ignores it (still 0).
- Setting `In` clamps to the source's last frame (too far reverts to the last frame, like
  a video-lane segment's in point) and rejects negatives. The length is shortened only
  when `In + Length` would run past the end; lowering `In` leaves the length alone.
- The inspector's `Length` is clamped to the frames left from `In`, so a video overlay
  can't silently hold its last frame for longer than intended. The generator's `Loop`
  hold stays as a safety net for older projects and hand-edited values.
- Drags are limited the same way (end edge: `Length ≤ total - In`; start edge: the end
  stays put and the start can only move left while the source has frames left). An
  already-too-long overlay is now clamped immediately when either edge is dragged
  (the earlier exception preserving its excessive length was removed at the user's request).
- `In`, `Start`, `Length` and the fades are in project frames after the fps conversion,
  and `Edits.ApplySettings` rescales them when the frame rate changes (rounding that
  pushes `In` past the rescaled source is fixed up then).

### M3c-a (built, tested) – speed, loops, crop, blur boxes in the model and the generator

Agreed with the user before building:

- **Speed** is a segment property (inspector): `AssumeFPS(fps × speed, sync_audio=true)
  .ChangeFPS(fps)` – frames dropped/repeated, audio pitch-shifted (usually muted anyway with
  volume 0). Then `ResampleAudio(project rate)` (so `++` works) and `Trim(0, length=n)`:
  ChangeFPS leaves the audio slightly longer/shorter than the rounded video, and without the
  Trim the difference built up through `Loop` and at the end of the timeline (found by the
  runtime test, ~1/3 frame per segment).
- **Loops** is a segment property: `Loop(n)` (n = total plays). A freeze frame = split out
  one frame (or a few) and loop it. Looped segments can't be split.
- **No "muted" checkbox**: `KillAudio()` can't be spliced with clips that have audio, so muting
  is volume 0 (`Amplify(0)`), which already exists.
- **Crop** is a segment property in source pixels (`CropRect`, null = none), emitted as
  `Crop(l, t, -r, -b)` in the source variable *before* the fit (so fit letterboxes/fills the
  cropped picture). One source variable per (media, fit, crop) (`m1_crop`, `m1_crop2`, …).
  Subsampled sources round odd values down (4:2:0 → even) with a warning; a crop that
  removes the whole picture is an error and ignored. Per-segment order is
  trim → speed → loop → volume; crop/fit live in the shared source variable. AviSynth is
  lazy (only requested frames are processed), so crop-before-trim costs the same as
  crop-after-trim.
- **Blur box** is a new overlay kind (`OverlayKind.Blur`, in the overlay lanes like boxes):
  X/Y/W/H, `BlurStrength` (default 8 = scale to a quarter, as in the user's BlurBox scripts),
  opacity, fades. It blurs what is beneath it at that lane (main track + lower lanes, never
  text): `o = last.Trim(s, length=n)`, `p = o.BilinearResize(w*2/strength, …, x, y, w, h)
  .Blur(1.0).BilinearResize(w, h)`, `Overlay(o, p, x, y)`. The region is clipped to the frame
  and made even (YV12); Mask and blend mode are ignored for blurs.

Model: `Segment.Speed` (double, kept to 1/1000: `SpeedRatio`), `Loops`, `Crop`;
`Segment.SourceLength` (= Out - In + 1) vs `Segment.Length` (timeline frames =
round-half-up(SourceLength / speed) × loops, exactly what ChangeFPS produces – verified with
AviSynth). `SourceOffsetAt(k)` = floor(k × speed) is the source frame ChangeFPS shows at
timeline offset k (used by `SplitAt`). `Edits.AddBlur`; `ApplySettings` rescales source
frames (speed is fps-independent). 22 new tests (86 total).

Done in M3c-b (UI): see below.

### M3c-b (done, tested) – UI for speed, loops, crop, blur

- Segment inspector: **Speed** (refused with a status message when it would leave no
  frames), **Loop** (number of plays, 1 = once; tooltip explains freeze frames), **Crop** (four boxes
  left/top/right/bottom in source pixels, empty = 0; all 0 = no crop), and the Length line
  shows "N frames on the timeline (…), from M source frames" when they differ. All undoable
  like the other inspector fields.
- Overlay inspector for blur boxes: kind text, media "(blur)", **Strength** (2..100)
  replaces the Colour box; In, Blend, Mask, Key, Tolerance and Mask clip are disabled.
- Timeline: blur items in their own colour, named "blur W×H", info "strength N";
  segments show "2×", "loop ×3" / "freeze ×45" (1 source frame), "crop".
- Trim drags: sped segments move In/Out by timeline frames × speed (the edge follows the
  mouse); **looped segments' edges change the number of plays** in whole steps (source
  range unchanged) – the natural way to lengthen a freeze frame. Not mouse-tested by the
  agent (as agreed); for the user to check.
- "Add ▾" button (timeline bar) replaces Add text / Add overlay / Add box: Text (T),
  Box (B), Blur box (**U**), Overlay from selected media, Audio from selected media
  (the last two disabled with a tooltip when the bin selection can't supply them).
  Edit menu has "Add blur box at playhead" (U); shortcuts dialog updated.
- Split on a looped segment says why it can't split.
- After the user's first test: Add ▾ is the first timeline-bar button (then Delete, Split);
  "Plays" renamed **Loop**; **Up/Down step through all timeline items** – segments, then overlay, text and audio lanes (start at the one under
  the playhead; not when a list/combo/slider/menu has focus) – 1-frame segments are hard to
  click, and Up/Down used to end up in the File menu; the I/O (source in/out) and O
  (overlay from media) shortcuts were removed (buttons/menus remain); Delete tooltip
  mentions overlays; overlay lanes are as tall as audio lanes (32 px) with the same
  name/info text layout.
- From the user's todo: **no hidden auto-fit mode any more**. The timeline is fitted only by
  "Zoom to fit" and when a project is opened/created. The only automatic rescale is zooming
  out when the content grows past the right edge of the view while it used to fit (adding
  media, dragging an edge out); shrinking (e.g. trimming the end) never rescales, and
  window resizes keep the scale.
- Checked by the agent via UIA/keyboard (no mouse): Add ▾ → Blur box adds and selects it
  (strength 8, 160×106 centred); split, then speed 2 → 86 frames, plays 3 → 258, crop top
  41 → rounded to 40 with a warning in the Script tab; speed 500 refused; split of the
  looped segment refused; script shows the expected chain.
### Audio-lane trim / in-point follow-up

- Audio edge drags now share the overlay range-trim logic: `In` stays fixed. The left
  edge changes project start and length (project end stays fixed), and `Out` follows
  the length; the right edge changes length/`Out` only. Both enforce source frames
  remaining after `In`, even for already-overlong clips. Overlays also lost that exception.
- Inspector audio `In` rejects negatives, clamps to current `Out` like a main-track
  segment (also bounded by the source), preserves length where possible and shortens
  only when the source runs out. Lowering `In` keeps length and project placement.
- Audio frame-rate changes rescale start, `In`, length and fades, with source-bound
  correction. Regression tests cover the saved audio values in `vids/testproject.avsproj`:
  481 frames at 30 fps → 240 at 15 fps (normal frame rounding, no duration growth).
- Inspector commits now display the accepted/clamped value even when Enter leaves
  focus in the field. Project settings explicitly move both logical and keyboard focus
  to the timeline before opening the dialog and again before rescaling (all inspector
  types), so refreshed frame values are not skipped. The user verified this version works.
  The earlier report that `Keyboard.ClearFocus()` did not fix the issue may have come
  from running a stale build; its sufficiency was not established. Core rescaling tests
  pass. Edge dragging remains for manual verification.
- 13 new automated cases (99 total); no mouse-drag automation attempted.

### Inspector timing / layout consistency follow-up (implemented)

- All item inspectors use two label/value pairs per row, including main-track video.
  Timing and property fields are direct children of the same four-column grid per
  inspector; headings and summaries span all four columns. The initial nested timing
  grids were removed after the user flagged their misalignment. Static overlays collapse
  the source heading and fields individually, with Auto rows leaving no gaps.
  Each has a **Position in project** section: Start, Length, and a consistent read-only
  `Project frames S–E · N frames · seconds` summary. Timing no longer lives in group titles;
  lane indicators remain there.
- Main-track Start and Length are read-only: preceding clips/transitions determine Start;
  source range, speed and loops determine Length. Source In/Out remain editable, with
  source-frame count available in the Length tooltip. Speed/Loop, Label/Volume and
  transition Frames/Colour are now paired fields.
- Audio now has editable Start/Length/In and calculated read-only Out. Length edits keep
  Start/In fixed and clamp to the source remaining after In. Existing In semantics unchanged.
- Video overlays have the same timing fields as audio. Still images, boxes and blurs hide
  the entire **Source range** section; text has no source section. Text timing precedes
  its content/appearance fields.
- Calculated values are shaded, skipped by Tab and refreshed even when clicked/focused.
  Editable fields retain the existing commit, validation, undo and FPS-focus handling.
- The user approved the flat-grid alignment. Follow-up polish removes the overlay-kind
  description, makes Opacity span the three columns after its label, and adds a shared
  left margin to third-column labels across all inspectors.
- Removed all item-inspector Delete buttons and the segment's Edit in source viewer
  button; existing alternatives remain. Project → Settings is the only remaining
  inspector push button; text's Bold/Italic checkboxes remain. Unused grid rows removed.
- Three new audio-length tests (102 total); clean build, including the polish changes.
  The latest spacing/button changes and editing/undo behaviour await user UI checks.
  No mouse-drag automation.

### Inspector section headings / scaling settings follow-up (implemented)

- Added **Properties** headings after source In/Out in segment, audio and video-overlay
  inspectors, and after the project-range summary in text. Static image/box/blur
  overlays keep Properties visible even when Source range is collapsed.
- Renamed segment **Shape** and project **Clips of a different shape** to **Scaling**;
  the crop tooltip now uses the same terminology.
- Project/new-project settings expose **Resizer** immediately after Scaling:
  PointResize, BilinearResize, BicubicResize, LanczosResize, Lanczos4Resize,
  Spline16Resize, Spline36Resize (the original default), Spline64Resize, BlackmanResize,
  GaussResize and SincResize. Uses each filter's default parameters. Unknown resizer
  names from existing hand-edited/plugin projects are retained as selectable entries.
- 12 new tests cover the default, settings application, JSON round-trip, generator
  use, and all offered filters against installed AviSynth with RGB32/YV12 and source
  rectangles. All 114 tests pass; clean solution build, no warnings. Visual UI checks
  remain for the user; no mouse automation.

### Main-window dark theme (implemented)

- Always-dark styling applies to the **main window only**, matching the existing
  timeline palette. Shared window-scoped resources style the media bin, inspectors,
  Script tab, buttons/toggles, text boxes, combos/popups, checkboxes, tabs, menus,
  tooltips, scrollbars, splitters and preview transport/sliders. Hover, selection,
  keyboard focus, disabled and calculated-field states remain distinct; media-bin
  status/error and script-warning colours are brighter for dark-background contrast.
- Preview/Script headers now use rounded-top, raised tab shapes rather than blue
  button styling. The active tab joins the content panel with no bottom border;
  inactive tabs also omit their own bottom border, using the panel's single top
  border as their baseline. Only the active header becomes SemiBold (not the tab's
  content). Timeline/Source mode
  buttons are unchanged.
- Group boxes keep the stock WPF **group-title** look the user asked to have back
  after the dark theme first reduced the header to plain text above the frame:
  the header sits centred on the frame's top line, which is interrupted by a
  window-background patch behind the text. Applies to every inspector group
  (Segment/Overlay/Text/Audio/Project/Media info).
- All three pane dividers now hover in subdued neutral grey (`#555555`) rather than
  the bright blue accent; their normal colour and resize behaviour are unchanged.
  Visual hover review remains for the user; no drag automation.
- Native main-window title bar requests Windows immersive dark mode. Dialogs,
  message boxes and file pickers remain system/default-styled. No theme toggle or
  Windows-theme-following logic; no changes to editing or script generation.
- Window-scoped transport styling resolves dynamically after PreviewPanel is attached
  (a local StaticResource lookup initially picked up the light framework button style;
  this was caught and fixed during screenshot checks).
- Clean solution build (0 warnings), all 114 tests pass. Agent UIA/keyboard checks:
  startup/title bar, File menu, text inspector, alignment dropdown, Bold toggle,
  Script tab, Add menu including disabled entries, and unchanged light Project settings
  dialog. User to review appearance, hover and mouse interactions; no drag automation.

### Hex colour pickers (implemented)

- All seven hex colour fields (empty clip, transition, overlay box fill/key,
  text fill/outline, project fades) now have a 24 px wide colour-picker button in the
  same grid cell, stretching to match the hex field's height and shortening only
  the editable hex area. The user tuned the colour-field minimum width to 76 px;
  inspector default width is now 310 px (up 20 px) to avoid clipping the picker.
  Overlay mask-source label is shortened to Clip; Tolerance is unchanged.
  The rainbow icon includes
  a small current-colour swatch. Manual hex entry and an empty outline (none) remain.
- WPF has no built-in picker; uses the native Windows `ChooseColorW` dialog, opened
  expanded with the current RGB colour and custom swatches remembered for this process.
  No WinForms or third-party dependency. Dialog stays system/light like other dialogs.
- Accept formats six-digit RGB hex and immediately uses existing inspector validation,
  undo and preview regeneration; Cancel leaves the field unchanged. Disabled fields
  disable their button. Buttons support keyboard activation.
- Clean solution build (0 warnings/errors), all 133 tests pass. Agent UIA/native-control
  checks verified opening, RGB initialization (16/32/48 from `102030`), acceptance,
  generated colour and undo. Screenshot checked small buttons/disabled transition.
  Spectrum picking and visual/keyboard review left to the user; no drag automation.

### Empty clips on the video lane (implemented)

- **Empty clip** is first in the timeline Add menu and above other Add operations
  in Edit; shortcut **E**. It inserts after the selected main-track segment, or at
  the end if none is selected, and selects the new clip in Preview.
- Defaults to black and the project's default content duration (150 frames by default).
  Project settings labels this **Default content length**; the value remains in seconds,
  clarified by tooltips, and applies to still images, empty clips, text, boxes and blur boxes
  (the initial length of every timeline item without its own source length).
  Inspector Length is editable for empty clips, with a hex Colour field and Label;
  source range, speed/loop, crop/scaling and audio controls are hidden. Start remains
  calculated from preceding segments/transitions. Trimming, splitting, reordering,
  transitions, undo/redo, persistence and FPS rescaling use the existing segment path.
- Generated `BlankClip` uses project size, pixel type, rational FPS and silent float
  audio matching the project, with no source-media dependency (the selected decoder plugin is
  now always loaded for custom code). Text and overlays
  remain above it. `Segment.EmptyColor` (null for regular media) distinguishes it;
  empty clips do not create media-bin entries.
- 12 new model/generator/runtime cases cover insertion, length, colour, split/move,
  FPS, JSON/backward defaults, undo, all four pixel formats, rational FPS, silence,
  transitions, joining imported video/audio, and timed text. All 133 tests pass;
  solution build has 0 warnings/errors. User to check appearance and drags.

### Timeline bar alignment (implemented)

- Add/Delete/Split remain on the left; Zoom to fit and Export video remain in that
  order on the right of the same bar. Timeline info is centred in the remaining
  space, with ellipsis when space is tight.
- View menu now lists Timeline (F2), Script (F3), Source (F4); keyboard bindings,
  Source tooltip and shortcut help match.
- Clean solution build (0 warnings/errors); visual review left to the user.

### Windows icons (implemented)

- The app icon echoes the editor UI: a preview triangle above blue timeline clips
  with an amber playhead. Small sizes use a simplified design for the title bar and taskbar.
- A matching folded-page icon is available for `.avsproj` files; the app does not
  register Windows file associations.

### Default resizer follow-up (implemented)

- New projects default to **BilinearResize** for lighter scaling on slower laptops.
  Existing projects retain their saved resizer; projects without a saved resizer
  use the new default. Preview and export still share the project resizer.

### Media-bin VFR label (implemented)

- Variable-rate video shows **VFR** in the usual FPS position, including when its
  nominal frame rate is unknown. Removed the bin's appended "(variable frame rate)".
- Clean solution build (0 warnings/errors); four frame-rate-label regression cases pass.

### Export preset / tune hints (implemented)

- x264 Preset and Tune now have separate rows, each with a short grey tip to the
  right of its dropdown. Tips update with the selected setting and cover every
  offered preset/tune; long tips wrap when space is tight. Preset tips describe
  the speed/file-size trade-off in plain language rather than compression terms.
- Export settings and encoding behaviour are unchanged. Clean solution build
  (0 warnings/errors); visual review left to the user.

### Video-lane left-edge trimming removed (implemented)

- Main-track items no longer offer left-edge trimming: their project start is fixed,
  so changing In by dragging the left edge actually moved the right edge, sometimes
  off-screen. In points remain editable in the inspector. Applies to all main-track
  items, including empty clips and loops; right-edge trim/loop count and reordering
  remain unchanged. Overlay/text/audio edge controls are unchanged.
- Shortcut help and the loop tooltip reflect right-edge-only main-track trimming.
  Mouse checks are left to the user; no drag automation attempted.

### Simple mode (implemented)

- App-wide **View → Simple mode** checkbox, off in Advanced mode, saved alongside
  tool paths rather than in projects. A missing/null setting triggers a first-run
  modal choice explaining Simple/Advanced; Advanced is the default. Projects and
  restarts keep the selected mode. Closing the welcome dialog chooses Advanced.
- Simple mode hides all overlay lanes and their Add/Edit/bin menu entries, overlay
  inspectors and keyboard access, plus the Script tab/F3 and Speed/Loop/Crop fields.
  Hidden content/settings remain in the model, render and save normally. Switching
  modes clears hidden overlay selection and refreshes inspector visibility/units.
  No special handling for overlays beyond the main-track end (user explicitly
  accepts existing behaviour; users are unlikely to switch back once using Advanced).
- All inspector In/Out/Start/Length TextBoxes, including read-only ones, plus
  transition duration and fades display seconds with two decimals. Editable fields
  accept seconds rounded to the nearest project frame. Advanced still uses whole
  frames. Out stays inclusive; conversion is UI-only. Range summaries, bin details
  and Ctrl+G are unchanged. Pending edits commit in
  the old units before switching. Unchanged rounded input preserves exact frames,
  even above 100 fps where two decimals cannot represent every frame separately.
- Timing tooltips are unit-neutral in both modes, including calculated Length/Out;
  In/Out explain trimming. Main-volume tooltip
  says "Original audio level while this clip plays" in both modes.
- Simple export keeps output, quality and x264 preset with hints; tune and all audio
  controls are hidden. Uses no tune/native AAC, retains Advanced tune/encoder
  preferences, and does not probe optional encoders. Simple project settings keep
  frame size/rate and Scaling, hiding colour format, audio, Resizer and default
  content length without resetting hidden values.
- **Help (F1)** replaces Keyboard shortcuts and begins with the current mode and
  timing-unit guidance. Simple help omits hidden-feature shortcuts.
- 29 new timing/settings/STA-WPF cases, including read-only timing/tooltip regressions
  for segment/audio/overlay inspectors in both modes; all 166 tests pass and the solution builds
  with 0 warnings/errors. Dialog OK/property checks only, no mouse/drag simulation.
  First-run choice, visual layout, editing/undo, mode switching and mouse review
  are left to the user.

### Preview selection dragging (implemented)

- Selecting an overlay or text item that is active at the playhead draws a selection box
  over the timeline preview. Overlays use their real displayed size (Width/Height, or the
  media's native probed size; boxes/blur use their fields), clipped to the frame. Text uses
  the actual `Subtitle()` pixels, measured by evaluating one frame of a tiny core-AviSynth
  script (with the outline included) and cached per text/style/position; if measurement is
  unavailable the text anchor is still draggable.
- The box is hidden while the playhead is outside the item's range, and while Source mode
  is showing. Dragging is visual-only: no timeline re-render until mouse-up, then one undo
  checkpoint (`Move overlay` / `Move text`), explicit X/Y (text defaults become explicit),
  inspector/timeline refresh and the normal preview regeneration.
- Text X/Y is the anchor; the drawing includes a visible anchor crosshair. Drag starts only
  inside the box/anchor, Ctrl locks an axis and Escape cancels. Move-only; no resize handles.
- The selection follows fit/100% zoom, letterboxing and scrolling. Text/default anchor
  positions match Subtitle's align rules (left 8 px, right W-8, centre W/2; top 0, middle
  H/2, bottom H-2), verified against the installed runtime.

### Timeline fade-wedge 1 px edges fixed (implemented)

- Fade wedges were filled *and* outlined as a whole triangle. The 1 px outline is centred
  on the geometry, so its vertical edge (the clip start/end) and top edge spilled half a
  pixel outside the clip: fading clips showed a white 1 px line at their start/end and
  looked a pixel bigger than neighbouring clips (user spotted it on the global fades and
  on overlay/box fades). The outline is now gone entirely (user: "just remove the white
  lines altogether") and the wedge is clipped to its item rect; the gradient fill alone
  shows the fade. The video lane draws fills → wedges → labels, so the global fades no
  longer cover the first/last segment's label (user spotted the fade over "Empty clip").

### Source loader selection (implemented)

- New/project settings offer **Source loader: FFMS2 / L-SMASH** directly below
  Frame rate in Advanced mode. Simple mode hides it and preserves its saved value.
  The loader chosen or confirmed in Advanced New/Project settings is also saved as an
  app setting in `%APPDATA%\AvsSplice\settings.json`. New projects (including startup
  and Simple mode) use that last choice while its plugin is still found; otherwise they
  fall back to L-SMASH when FFMS2 cannot be found but L-SMASH can, and FFMS2 otherwise.
  Simple mode never overwrites the saved app choice. Saved per-project loader choices
  remain intact when opening a project, but opening Project settings fixes the choice to
  the one installed plugin (disabled, with a tooltip explaining why). With both plugins
  absent the box stays disabled and keeps the saved choice.
  The choice applies to main video, overlays/masks, original/replacement/track audio
  and Source preview; images and imported `.avs` sources keep their own loading.
- L-SMASH uses `LWLibavVideoSource(fpsnum, fpsden)` for timestamp-based CFR conversion
  and `LWLibavAudioSource(av_sync=true)` for audio from videos (audio-only files keep
  the default). No automatic decoder fallback. Load only the selected plugin.
- File → Options adds `LSMASHSource.dll`. Uses the existing plugin lookup order,
  including `PATH-DIR\lsmash\x64\LSMASHSource.dll`, and bundled tools as last resort.
  Keep this build's five dependent FFmpeg DLLs beside the plugin.
- Switching loaders invalidates ordinary-video measurements and remeasures without
  resetting existing edit ranges; overrun warnings remain available. Undo/redo and
  reopening unmeasured saved projects also preserve ranges. Background measurements
  have unique script paths/request IDs and reject stale FPS/loader/project results.
  Changing settings or restoring undo/redo while Source is open reloads it too.
- 15 regression cases cover persistence/backward defaults, settings/dialogs in both
  modes, discovery, all source roles, real normalized MP4/MKV/WAV/M4A decoding,
  random seeks, delayed-audio silence/sample alignment and preview-host/FFmpeg export.
  The optional FRAPS case returns early because its media is absent. The user verified
  loader switching works. Follow-up adds 12 default/requirements regression cases, 6
  app-level last-choice cases and updates dialog checks for the new row order, label and
  hidden-value preservation. All 224 tests pass; solution build has 0 warnings/errors.
  User to review UI polish; no mouse-drag automation.
- Startup now shows one short, non-fatal **Missing requirements** warning listing
  unavailable AviSynth+ x64, FFmpeg, FFprobe and/or a source plugin (FFMS2 or L-SMASH).
  AviSynth is checked by creating the same interface-11 environment as preview;
  tools/plugins use normal discovery. qaac is optional. The warning points to
  File → Options and allows continued use; it is not a full plugin/encoder capability
  check and does not decode any media.

### Installer / distribution (implemented)

- `build-installer.bat <version>` builds a self-contained x64 Release publish and
  compiles a per-user Inno Setup installer (`artifacts\installer\AvsSplice-<version>-setup.exe`).
  The version argument accepts 1–4 numeric dotted components (e.g. `0.1`) and also
  sets the app's assembly/file version. Inno Setup 7 (or 6.5+) is required; the
  installer itself needs no admin rights.
- Installs to `%LOCALAPPDATA%\Programs\AvsSplice`, creates Start Menu and desktop
  shortcuts (desktop checked by default but user-changeable), and uninstalls cleanly.
  `%APPDATA%\AvsSplice` settings are deliberately left alone.
- `.avsproj` is registered as an available handler (ProgID, `OpenWithProgids` and
  `RegisteredApplications`/`Capabilities`), so it appears in Open With / Default Apps.
  The installer does not try to force the default; Windows 10/11 `UserChoice` makes
  that unreliable and it would override the user's choice. Double-clicking works once
  the user selects AvsSplice; the app already accepts a project path argument.
- `installer-extras\` is a build-time overlay: if it contains anything, the whole tree
  is copied recursively over the publish staging folder before the installer is
  compiled, so bundled `tools` folders (FFmpeg, FFMS2, L-SMASH, qaac) sit beside the
  exe exactly as the app's last-resort lookup expects. Empty/missing extras are fine.
  Extras are baked into the setup EXE; changing them requires rebuilding it.
- Tested a silent per-user install/uninstall: no admin prompt, nested extras copied,
  shortcuts created/removed, HKCU association keys created/removed. The setup EXE is
  currently unsigned, so SmartScreen may warn external users.

### M4 custom code (implemented except custom source)

Project start/end code and per-item code are built (see the progress section); the custom-source
insertion point and plugin management are not. The contract is
recorded in the decisions log: start code after the decoder load, end code before the final
return; item wrappers with `last`;
per-occurrence post-trim/pre-transition processing; overlay alpha-in/alpha-out; isolated text
contribution; audio before positioning/mixing; no custom-output length/format reconciliation;
relative paths from the project folder.

### Known limitations / ideas noted

- The Windows `ChooseColor` colour dialog draws its luminosity bar as a wide gradient on the
  right; Paint's narrower scrollbar comes from its own MFC colour dialog, not `ChooseColor`.
  Matching it would need a custom WPF picker. Confirmed not DPI- or manifest-related (both
  monitors 100%; adding a Common-Controls v6 manifest changed nothing).
- Text and audio clips are pinned to timeline frames; they don't follow main-track edits.
- Audio-only media length is ffprobe's estimate (not measured); audio clip trims clamp to it.
- Overlay/text placement can be changed in the inspector (X/Y/width/height) or by
  dragging the selection box (or its resize grips) in the preview. Both follow a project
  size change (see the decisions log); custom code keeps its coordinates.
- Text and overlay lanes are set only by dragging (not in the inspector) – accepted by
  the user.
- The audio drop ghost shows the lane under the mouse even if the clip ends up on a lower free lane.
- Play/pause latency (fixed): pausing was instant but unpausing took ~½ s because
  `Play()` created a new WASAPI output on the UI thread and `WasapiOut.Init` costs
  ~250–350 ms. The device is now prepared once in the background and kept across
  pauses (and across re-opens with the same audio format), so resume is one frame.
- Scrub latency while paused (measured, not a queue): the engine keeps a single
  "newest request wins" target and only ever has one frame fetch in flight, with
  pooled buffers (~6 KB allocated per seek, no LOH churn), so there is no backlog to
  drain. Request→display is 2–8 ms on their test clip when FFMS2 can walk forward
  from the current position and 40–60 ms when it has to jump back to a keyframe;
  heavy filter chains scale that up (that cost is per-frame script evaluation, not
  queueing). The paused preview now also re-uses the frame that is already on screen
  (`_shown`): pausing, pressing play again and seeking to the same frame no longer
  decode it a second time, and a pause no longer re-serves the last drag target.
- Default ffmpeg resolution picks `ffmpeg.exe` from PATH (now the user's recent build, with
  all offered encoders). Explicit Options paths still take precedence; encoder availability is
  checked against the actually resolved executable, not its name or an assumed version.

### Working agreements with the user

- The app has not been released; backward project-file compatibility is not a major
  concern. Avoid unnecessary migration machinery, while retaining explicit project choices.
- Stop after each phase/milestone for review/compaction.
- Don't scan the drive (`find /`) – ask.
- Don't use `examples/*.avs` in tests (media missing). `examples/volcontrol64fix.avs`
  (the user's most complex script) is slow to start: manual checks only.
- Git identity `fuzzdeveloper` / `fuzzdeveloper`.
- OK to force-close the user's running instance of the app to rebuild.
- Never test mouse drags; the user tests UI that needs them. The user may be using the
  computer while the agent tests via UIA/keys – stop if asked.

AvsPmod and VirtualDub2 (GPLv2) are **reference only** – no code is copied.

## Goals

- Timeline editor that produces clean, readable `.avs` scripts (the script is the
  render format; the project file is the editing format).
- Cover the operations used in `examples/`; anything else via hand-written code.
- Accurate preview via AviSynth+ itself (what you see = what gets encoded).
- Windows x64 only, AviSynth+ 3.7.4+ (C API interface 11), .NET 10 + WPF.

## Non-goals

Explicitly not doing: reusable named text styles (copy/paste of timeline items will give
repeatable styling instead), per-item built-in effect stacks (custom code and animations cover this),
per-media loader/fps overrides (clips of different frame rates can't be combined anyway),
VFR→CFR pre-conversion (loading VFR at the project fps already works), SRT/ASS subtitles
(subtitles ship as separate files), 32-bit/Linux/GPU/multicam, and keyframe curves beyond
linear/eased ramps.

## Solution layout

| Project | Type | Purpose |
|---|---|---|
| `AvsSplice.FrameServer` | class lib | Pipe/shared-memory protocol + client used by the app (and tests). |
| `AvsSplice.Core` | class lib (M1) | Project model, JSON (de)serialization, script generator. No UI, no native code. Unit-tested. |
| `AvsSplice.Avs` | class lib | P/Invoke wrapper over the AviSynth **C API** (dynamic load of `AviSynth.dll`). |
| `AvsSplice.Host` | console exe | Out-of-process frame server: loads a script, serves frames/audio over a named pipe + shared memory. A crashing plugin kills the host, not the editor. |
| `AvsSplice.App` | WPF exe | UI: media bin, timeline, inspector, preview, script view, plain-text code editor, export. |
| `AvsSplice.Tests` | xUnit | Generator snapshot tests (+ optional runtime tests when AviSynth is present). |

## Project model (JSON, `*.avsproj`)

```
Project
  Settings     width, height, fps (rational), pixel type, audio rate/channels,
               source loader (FFMS2 / L-SMASH Works; plugin paths are app options).
               Chosen in a New Project dialog
               (defaults 1920x1080, 30 fps, YV12, 48 kHz stereo) with a
               "match first clip" option; editable later.
  Media[]      id, path, kind (video|audio|image; `.avs` files are video), audio
               replacement from another file.
               Probed on import: has video? has audio? size, fps, length.
               Videos without audio are fine (silence is generated).
  CustomCode   project-wide start block (functions, LoadPlugin, etc.) and end block (post-process)
  Timeline
    MainTrack  ordered Segments: media ref, in/out (source frames), speed, loops,
               crop, transition to next (cut | dissolve N | Cut→FadeIn N |
               FadeOut→Cut N | FadeOut→FadeIn N; fades keep their full length)
    Overlay tracks  items at timeline frames: media/box/blur/colour, x/y, optional
               size, opacity, fade-in/out frames, blend mode
               (blend|add|multiply|…), transparency source (none | image
               alpha | colour key | separate mask clip), keyframes
    Text track items: text and its style fields, start, length, keyframes
    Audio tracks items: media ref, source in/out, timeline start, gain, fade in/out,
               mode (mix with main audio | replace main audio)
    Global     fade in/out, each with its own colour; project start/end code (see
               CustomCode above)
```

Times are stored as **frames at the project fps** (matching how you already
think in scripts); the UI shows frames and timecode.

### Built-in effects

Crop, Resize/fit (letterbox/pad), Blur box (region + frame range + strength),
Freeze frame (loop one frame), Speed, Amplify/gain, Fade in/out, and overlay/text
animation. Anything else is **custom code** (a snippet taking `last`) rather than an
effect stack with inspector parameters. Rotate is deferred (plugin; use custom code).

### Custom code – four insertion points

1. **Project start block** – functions/plugins/setup, emitted after `LoadPlugin`s and the
   portable source wrappers.
2. **Custom source** – any expression returning a clip (e.g. `wowText()`),
   usable on any track like a media file.
3. **Custom effect** – snippet applied to a segment/item, with `last` = the clip.
   Code boxes are plain text: no parameters, highlighting or completion.
4. **Project end block** – post-process code appended immediately before the final
   `return last` (full-project preview/export only; group previews return a group call instead).

## Script generation

- Deterministic, readable output with comments linking back to timeline items
  (`# seg 3: MVI_7811.mp4 [4625..6620]`). Bodies set `last` implicitly (bare statements, no
  `last = …`), each variable is built by one chained line where possible, consecutive
  same-length dissolves share one `Dissolve` call and long statements wrap with `\`
  continuation lines (details in `IMPLEMENTATION.md`, *Script generation*).
- **Transitions are emitted on the clip variable** (`last.FadeOut0(n, …) ++ s2.FadeIn0(n, …)`),
  so a transition on a *group* clip wraps the `groupN(...)` call and fades everything that
  function returns — main track, overlays, timed text and the mixed audio. On an ordinary clip
  the same emission only sees the main track, because overlays/text/audio are composited
  afterwards. That asymmetry is deliberate (see the decisions log).
- **Main-track** sources are normalized to the project format (size, fps,
  pixel type, audio rate/channels; silent audio added if missing) so
  `++`/`Dissolve` are safe.
- **Overlay** sources are *not* scaled to project size in the script: they keep their own
  dimensions (optionally resized by the user or by a project size change, which writes an
  explicit stretch) and only get fps/length/colour handling needed by `Overlay`. Their audio is
  ignored unless explicitly used.
- Masks: alpha is extracted explicitly (`ShowAlpha()` / `ColorKeyMask` →
  `ShowAlpha()`) and passed as `Overlay(mask=…)`; images with alpha are
  loaded with `pixel_type="RGB32"`.
- Timed effects use generated helpers in the style of your own scripts
  (split → apply → rejoin) rather than ad-hoc code per item.
- Strings/paths are always escaped; never raw-concatenated user text.
- Preview variant = same script + `ConvertToRGB32(matrix=…)`; the export script
  doesn't include preview-only conversions.

## Preview

- Host evaluates the script, App requests frame N → BGRA into shared memory →
  `WriteableBitmap`. Small LRU cache, prefetch ahead during playback.
- Audio: host returns float samples; App plays via NAudio (WASAPI), audio clock
  drives video presentation.
- Re-generate + reload script on edit (debounced); keep current frame position.
- Errors from evaluation/`GetFrame` shown inline (AviSynth draws error text in-frame anyway).

## Export

The original `encode64.bat` pipeline remains an option: ffmpeg reads `.avs`, extracts audio →
`qaac -q2 -V63` → video encoding + mux AAC. Other audio encoders run in the video pass.
Advanced mode offers libx264 / libx265 / libvpx-vp9 / libsvtav1 / libaom-av1; native AAC
(bitrate), FDK AAC (`libfdk_aac`, VBR 1–5), qaac (`-V`), libopus (bitrate, resampled to 48 kHz)
and libvorbis (quality -1–10). The app prefers qaac, then FDK, then native when falling back;
explicit available choices are retained. MP4 and MKV, with VP9/Vorbis forced to MKV by policy.
Encoder availability follows the resolved ffmpeg build; tool paths and extra output arguments
are configurable. VP9 optionally uses two-pass constant quality; its analysis pass has no audio,
no custom arguments and default speed, while the final pass applies the chosen speed/custom
arguments/audio. Progress is parsed from ffmpeg output. Simple mode stays x264/native AAC/MP4.
Range and audio-only export are the next agreed phase; still-frame export is out of scope.

## Milestones

| # | Deliverable |
|---|---|
| M0 ✅ | Solution skeleton, C API wrapper, host process, **open any `.avs` and scrub/play it** (replaces MPC-HC preview immediately). |
| M1 ✅ | Project model + generator, main track (sources, trims, dissolve/fade), script view, export. Split: **M1a ✅** Core model/generator/probing + tests; **M1b ✅** UI (media bin, source viewer, timeline, inspector, script view, undo); **M1c ✅** export (ffmpeg → qaac → x264, as encode64.bat; direct export of standalone `.avs` was later replaced by import-to-timeline). |
| M2 ✅ | Split: **M2a ✅** model + generator + runtime tests; **M2b** UI (text/audio lanes, inspectors, media audio replacement). Text track using core `Subtitle()` only (font/size/colour/position/fade). Audio tracks: place/trim clips (e.g. narration), per-clip gain + fades, mixer ratios between tracks and the main-track audio, and **replace audio** of a main-track segment with an external file of the same length (`AudioDub`, for pre-processed audio). Borrow features from `examples/volcontrol64fix.avs` (user's most complex script). Test media: `vids/mono.wav` (48 kHz mono s16, 29.9 s), `vids/audio-only.m4a`. |
| M3 ✅ | Split: **M3a ✅** overlay model + generator + runtime tests; **M3b** overlay UI (lanes, drag, media-bin drop, inspector); **M3c** remaining effects: speed + loop (freeze = split + loop) segment properties, crop (resize = the existing fit modes), blur box as an overlay kind; split into **M3c-a ✅** model/generator and **M3c-b** UI. Overlay tracks: media/box items, x/y, optional size, opacity, fades, blend modes (blend/add/subtract/multiply/darken/lighten), transparency (none/alpha/colour key/mask clip). |
| M4 ✅ | Custom code. ✅ Project start/end code and per-item code; custom source and plugin management not built. Effect parameters are not planned; code boxes are plain text. |
| M5 ✅ | Polish: ✅ waveforms, shortcuts. Thumbnails moved to *Possible future changes*; autosave added later (see Progress). |

## Possible future changes

Ideas that are not scheduled in any milestone, highest priority first.

1. **Export range and audio-only export.** Next phase of export completeness (see Progress).
   Encoder/container selection and configurable ffmpeg output arguments are now implemented;
   still-frame export was explicitly dropped.
2. **Animating size.** Opacity is already covered exactly by fade in/out; size
   (width/height over time) is the part that isn't.
3. **Thumbnails** (media bin and/or timeline).
4. **Parsing arbitrary `.avs` into a timeline** (`.avs` → `.avsproj`). This was done once
   by hand with an AI assistant and the AviSynth docs; a purely code-driven equivalent would
   need real AviSynth parsing/semantics, so it may not be worth it.
5. **Speed mode** (`AssumeFPS` / `ChangeFPS` / `ConvertFPS` instead of the current speed
   scalar).
6. **Ramping main-volume changes** under audio clips (levels step abruptly today, as in the
   user's own scripts).

### AVS syntax highlighting / autocomplete in the code boxes

(moved out of M4 by the user: too much complexity for short snippets). Effort levels:

- read-only highlighting of the generated Script tab: easy, no library needed;
- highlighting in editable boxes: small with AvalonEdit (one MIT NuGet package that
  also brings line numbers, undo, search); clunky without a library (`RichTextBox`);
- filter-name completion: moderate (1–2 days) – the host can list the functions
  AviSynth knows, incl. plugins and the user's own functions;
- parameter hints / variables in scope / live error squiggles: large (needs a real
  AviSynth parser and filter signatures).

Long code can meanwhile be written in an external editor and `Import()`ed in the
global block.

## Decisions log

- **The transition combo offers three fade shapes, and global fades have two colours.**
  Cut and Dissolve are unchanged. The two-sided fade is `FadeInFadeOut` (UI label
  `FadeOut → FadeIn`); because the app is unreleased its old `FadeThroughColor` model/JSON name
  was renamed rather than kept for compatibility. The one-sided `FadeOutCut` and `CutFadeIn` are
  new kinds rather than flags on the existing one. Their `Frames` value is the length of the
  one fade they contain, and the colour applies to it. None of the fade kinds
  overlap, so `LayoutMain()` and the total length stay the same as a cut. Global fades store
  `FadeInColor`/`FadeOutColor` instead of one `FadeColor`; the single colour is not migrated
  (backward compatibility is not a concern before release, and both default to black).
  **Implemented 2026-12.**
- **Autosave is one file per project in `%APPDATA%\AvsSplice\autosave`, deleted as soon as the
  project is safe.** Writing next to the project (`<project>.autosave`) was rejected: it leaves
  stray files in the user's folders, fails in read-only/network folders, and has nowhere to go
  for a never-saved project. The file carries the original path, title and write time plus the
  project JSON with absolute media paths, so it reads back no matter where the .avsproj lives
  (normal saves relativize paths; the recovery copy must not). The name is derived from the path
  (never-saved projects: the process id), so repeated crashes on one project overwrite one file.
  The interval is 60 s and dirty-only — a change is skipped when the serialized project equals
  the last written one. Saving, replacing the project (New/Open, where the changes were saved or
  explicitly discarded) and a clean close all delete the copy; cancelling the close prompt
  flushes one. On startup the copy for the project that is open wins over a newer unrelated one;
  **No** deletes only the offered file (the others are pruned after 14 days or beyond the 10
  newest), and a recovery keeps writing over the file it recovered until the project is saved.
  View state (playhead, zoom, open group) is not part of recovery. Additional limit: a second
  instance editing the same saved project shares its recovery file (last writer wins), like
  `settings.json`. **Implemented 2026-02.**
- **Copy/paste is an in-process clipboard with path-resolved media, not the Windows clipboard.**
  Ctrl+C/Ctrl+V copy and paste the single selected timeline item; Ctrl+X cuts it (copy + the
  existing delete path, including the group confirmation) and Ctrl+D duplicates it immediately
  after itself without touching the clipboard. Video and group clips paste immediately after the
  clip under the playhead (append when the playhead is past the end or the track is empty), so a
  paste never splits the main track; overlays/text/audio start at the playhead and keep their
  copied lane when it is free. The payload stores each media's id and path: within a project the
  id wins, across projects the path is matched (missing files refuse the paste and name the file
  instead of silently dropping items), and different project frame rates rescale all frame values
  through the existing `ApplySettings` rules. A group clip carries a deep copy of its whole group
  subtree with new ids; its name becomes `Foo copy`, then `Foo copy2`, `Foo copy3`, … (a nested
  copied group gets the same treatment). The clipboard deliberately survives New/Open project so
  items can be copied between projects; it is not the system clipboard, so cross-app-instance
  copy is not supported. **Implemented 2026-11.**
- **Overlays resize from the preview, text does not.** A selected overlay's preview box gets
  eight grips; the opposite edge/corner stays fixed, corner grips keep the starting aspect ratio
  unless Shift is held, and Escape cancels; the model changes only on mouse-up (one undo step).
  Text is not resizable there because its size comes from the style (font size), which the
  inspector already owns.
  Resizing writes explicit whole-pixel `Width`/`Height` (min 1) – including for a media overlay
  that was using its native size – because that is exactly what the generator emits; the grips
  are drawn at 8 px and hit-tested with screen-space slack so fit view stays usable.
  **Implemented 2026-11.**
- **Custom code has two scopes: two project-wide blocks (start/end) and per-item code.** Start
  code is emitted after the decoder `LoadPlugin` and `ProjectVideoSource` / `ProjectAudioSource`
  definitions, before other generated helpers, media loads, imports and timeline code. End code
  is emitted after all timeline code, immediately before the final `return last`; group previews
  omit it because they return a group call instead. The selected decoder is always loaded (or
  autoloaded when no path is configured),
  even for image-only groups, so start/item code can use these portable source wrappers. Item blocks exist on every segment/empty clip/group clip, overlay/box/blur, text and audio
  item; they receive the item's prepared contribution as `last` (frame 0 = first frame of the
  trimmed contribution) and leave a clip as the result. Each block is wrapped in a generated
  `avssplice_custom_<n>` function so locals are isolated and a user `return` only leaves that
  wrapper. Project-helper functions from start code are visible inside item wrappers and group
  functions; top-level variables are not (ordinary AviSynth function scope). Empty custom-code
  blocks emit no per-item wrappers; the source wrappers are always present. **Implemented 2026-11.**
- **Item code runs on the item contribution, never silently on the parent.** Segments run after
  trim/speed/loops/volume and before the parent join/transition; group clips run after the group
  function's output trim and before the parent transition; audio runs after the source trim and
  before volume/fades/padding/mixing. Overlays run after trim/resize and after the selected
  inspector mask is packed into the picture alpha (Mask=None supplies opaque alpha); the returned
  picture's alpha is extracted as the final mask, fades/opacity apply to that output, the
  inspector mask is not reapplied, and nothing is resized or duration-corrected afterwards.
  Boxes/blur boxes process their prepared picture the same way (blur keeps its region-from-below
  source). Text with code is rendered onto an isolated RGB32 canvas (a second white rendering
  supplies coverage alpha), processed, then composited; no-code text keeps the direct
  `Subtitle(last, …)` path. Custom output format/fps/length changes are the user's responsibility:
  normal AviSynth errors surface and layout stays on the model's expected length. Splitting a
  segment copies its code to both pieces (local numbering restarts in each); grouping moves item
  code into the group content; `CanUngroup` refuses a group clip whose own code would otherwise be
  discarded. **Implemented 2026-11.**
- **Preview and export resolve user-code relative paths from the project folder.** The generated
  preview script still lives in `%TEMP%`, but the host's `Open` message now carries a working
  directory and evaluates the script text with it (nested `Import`s still use their own file's
  context). An unsaved project falls back to the first media item's folder, then the app's current
  directory. Export writes its temporary generated script into the project folder (unique hidden
  name, deleted after the run) because ffmpeg/AviSynth cannot be given a working directory. This
  keeps `LoadPlugin`, `ImageSource` and helper asset loads behaving the same in preview and
  export. **Implemented 2026-11.**

- **Readable, `avssplice_`-prefixed script identifiers and unique group labels.** In preparation
  for M4 custom code, every generated variable and function uses the `avssplice_` prefix to avoid
  collisions with AviSynth built-ins and user code (only AviSynth's implicit `last` stays `last`).
  Media variables keep role prefixes (`video_`, `audio_`, `overlay_`, `mask_`, `script_`) followed
  by a sanitized lowercase ASCII file stem (runs of spaces/punctuation collapsed to a single `_`,
  trimmed; bin-order `_2`/`_3` suffix on collision), and `avssplice_audio_<stem>` is shared
  between main-track `AudioDub`, audio replacements and audio-lane clips. Group functions use the
  sanitized group label (`avssplice_group_<label>`), so group labels must be non-empty and have a
  unique sanitized identifier across all timelines: the inspector rejects/reverts invalid or
  conflicting edits with an error dialog, and `ProjectFile.Deserialize` forcibly renames
  duplicate/blank labels in hand-edited files to generated `Group N` names.

- **A transition on a group clip fades the group's whole composite.** Because transitions are
  emitted on the clip variable, a transition on a group clip wraps `groupN(...)` and fades the
  group's video, overlays, timed text *and* mixed audio together, while a transition between
  ordinary clips only ever fades the main track (overlays/text/audio are composited after the
  main-track joins). This is the main reason the user wanted groups: a title screen and its
  caption fade out in one step instead of needing a hand-matched fade in every lane. The
  consequence for testing is that a flat build is only expected to be identical when no
  transition sits on a group edge (or the flat build replicates the composite fade by hand), so
  the equivalence tests keep group edges as hard cuts and assert this behaviour on its own.
  **Implemented 2026-11**, asserted in both directions by
  `GroupEquivalenceTests.TransitionOnAGroupClip_…` (caption brightness 255 → 69 inside the fade
  window) and `…TransitionIntoAGroupClip_…` (255 → 96 on the fade-in side); bug 12.

- **A group clip's label is the group's name.** There is no separate definition name: a group
  is never shared (copy/paste will duplicate it), so `Group.Name` is redundant next to the
  clip's `Label`. Dropping it merges the two inspector panels a group clip used to show and
  gives it the same `Segment N of M` title as every other video-lane item. Script generation is
  unaffected (`.avs` group functions are named from the group id). **Implemented 2026-11**:
  `Group` is `{ Id, Content }`, `Project.GroupLabel`/`ClipName` hold the naming rules,
  `ProjectFile` migrates a legacy `groups[].name` into the clip label on load, and
  `Edits.NextGroupLabel` seeds a free `Group N` when grouping.
- Licence: own code; AvsPmod/VirtualDub2 reference only.
- Units: frames at project fps, UI also shows timecode. Mixed-fps sources are
  converted to project fps.
- New-project dialog asks for format; defaults 30 fps, YV12, 48 kHz stereo.
- Loader: project-wide FFMS2 (backward/default) or L-SMASH Works. The last
  Advanced-settings loader choice is an app setting and seeds new
  projects while its plugin is available; Simple mode preserves it. Sources may lack
  audio. L-SMASH uses the LWLibav source pair for general
  container support; video audio uses `av_sync=true`. Plugin paths are app options.
  `ffms2.dll` / `LSMASHSource.dll` are looked for in the setting, then the app dir, then AviSynth+'s autoload folders (from the
  `HKLM\SOFTWARE\Avisynth` registry values `plugindir2_5`/`plugindir+` and the install-dir
  default, i.e. `plugins64` then `plugins64+`, plus the conventional
  `%ProgramFiles(x86)%\AviSynth+` paths if the key is missing), then `PATH`.
  Plugin folders are searched after the app dir but before `PATH`, because that is where people
  install plugins; the plain exe tools (ffprobe/ffmpeg/qaac) do not look there.
- Last-resort lookup for a bundled distribution (ffmpeg, ffprobe, qaac and plugin DLLs, so
  L-SMASH gets it for free): a `tools` folder next to the exe, `AppContext.BaseDirectory\tools`,
  searched **recursively** so things can sit in subfolders (e.g. `tools\ffmpeg\bin`). It is the
  final step, after every other candidate, so a user-installed copy always wins. `AviSynth.dll`
  is deliberately *not* searched there: it only ever comes from the normal P/Invoke DLL search.
- Packaging: Inno Setup per-user installer instead of MSI; no admin, install under
  `%LOCALAPPDATA%\Programs\AvsSplice`. `installer-extras\` is a build-time recursive
  overlay (bundled tools/plugins), and `.avsproj` is registered as an available
  handler without forcing Windows' per-user default choice.
- Rotate: out of scope for now. Masked video overlays: in scope.
- **A project size change rescales the layout, not the sources.** `Edits.ApplySettings`
  scales overlay X/Y, box/blur sizes and media stretches by the width/height ratios, position
  keyframes, and text anchors/keyframes; the text font size follows the height (linear in the
  vertical resolution). Media overlays keep native size until a size change forces a scaled
  explicit width/height; within 5% of the native size they turn native again (null), so a
  downscale/upscale round trip is exact. Values are re-derived each time, so other round trips
  can drift by a pixel through rounding. Custom code is not rewritten. Overlay sources are
  still never rescaled to the project in the script – the model states the stretch explicitly.
- Runtime: AviSynth+ 3.7.4 x64 (interface 11), .NET 10 SDK 10.0.404.
- Probing uses `ffprobe` JSON (size, fps/VFR, pixel format, bit depth, colour range,
  alpha, audio rate/channels, duration). Tool path is configurable.
- Fps conversion: `FFVideoSource(fpsnum, fpsden)` or
  `LWLibavVideoSource(fpsnum, fpsden)` at the project rate for every ordinary
  video (timestamp-based dup/drop; also handles VFR screen recordings).
- Segment in/out are in project frames of the *normalized* source (what the
  source viewer shows), inclusive; emitted as `Trim(in, length=n)`.
- Full-range sources (yuvj/FRAPS) get `ColorYUV(levels="PC->TV")`; >8-bit gets
  `ConvertBits(8)`; RGB→YUV uses Rec709 for HD projects, Rec601 for SD.
- Main-track audio is float, resampled/channel-mapped to the project format.
- Transitions/global fades use `FadeIn0`/`FadeOut0` (no extra frames) and
  `Dissolve` (overlaps); timeline length is predictable from the model.
- Exact media length is measured by opening the normalized source in a separate
  host (also triggers selected-loader indexing at import); ffprobe durations are
  estimates. Changing loaders invalidates ordinary-video counts and remeasures.
- Undo/redo = whole-project JSON snapshots (projects are small).
- Export = encode64.bat pipeline: ffmpeg (avs → float WAV) → qaac -q2 -V63 →
  ffmpeg libx264 (preset/tune/CRF) + copy AAC, -movflags +faststart. Native
  ffmpeg AAC (fixed kbps) and libfdk_aac (VBR 1–5) encode in the single ffmpeg
  pass. Progress from ffmpeg `-progress pipe:1`.
- Low-res preview is not needed as a feature: temporarily lowering the project
  size in Project settings is good enough (user, M1 review).
- Audio choices are shown native → FDK → qaac. Selection keeps an explicit saved
  choice; otherwise it prefers qaac, then FDK, then native. qaac is disabled with
  a hint when not found, and FDK when the selected ffmpeg does not list
  `libfdk_aac` (`ffmpeg -encoders`).
- ffmpeg input uses an explicit `-f avisynth`: recent builds (e.g. deps/ffmpeg)
  do not reliably auto-detect `.avs`. qaac is optional.
- Text = core `Subtitle()`; fades blend clip-without/with-text via
  `Animate(..., "Merge", t, 0.0, t, 1.0)` (alpha-byte animation of `$AARRGGBB`
  is unsafe: FF alpha makes the int negative). `"` in text via `Chr(34)`,
  newlines as a literal backslash-n + `lsp=0`, `utf8=true` for non-ASCII.
- Mix ratios are free numbers (not presets): clip `Volume` (≥ 0), clip
  `MainVolume` (any ≥ 0, >1 boosts), segment `Volume`. Applied with `Amplify`
  before `MixAudio(..., 1.0, 1.0)` (equivalent to MixAudio factors; float audio).
- Audio clips: `AudioDub(BlankClip(last, length=in+n), src).Trim(in, length=n)`,
  padded with `BlankClip(last)` to full length, then `MixAudio(last, a, 1, 1)`.
  Main-track audio under a clip is scaled by the clip's `MainVolume` (0 = replace,
  like the user's `audiodubTime`; 0.2 like `mixaudioTime`) by splicing Amplify'd
  pieces; overlapping clips use the lowest level. Level changes are abrupt (as in
  the user's scripts); short ramps could be added later.
- Replacement audio is per media item (`AudioReplacementId`), aligned to the
  source start, so every segment of that recording uses the pre-processed audio.
- Order: main track → audio levels → audio clips → overlays → text → global
  fades (fades apply to everything). Text/audio don't move when main-track
  segments change.
- Overlays are video content: they sit just under the main video lane in the
  lane model (drawn above the main picture, always beneath subtitles), and
  lane order is stacking order. Sources keep their native size (no auto-fit).
- Overlay fades ramp the mask (`FadeIn0`/`FadeOut0`) rather than using
  `Animate`, so they compose with alpha/colour-key/mask-clip transparency.
- A mask clip is trimmed from the same source frame as the overlay's `In`
  (so a mask video runs in sync with the overlay video), and is resized to the
  overlay's size when the sizes differ (with a warning).
- An overlay's in point is edited only in the inspector; timeline drags never change
  it (the start edge moves the start with the end fixed, the end edge changes the
  length). Lengths are capped at the frames the source has left after the in point,
  so an overlay can't hold its last frame longer than intended.
- Preview selection dragging uses project-pixel boxes transformed through the displayed
  picture rect (fit/zoom/letterbox/scroll). Text bounds come from a one-frame AviSynth
  `Subtitle()` measurement, because WPF/GDI approximations do not match its font metrics;
  the anchor remains usable if measurement fails. The model changes once on mouse-up.
- Timeline fade wedges build their `LinearGradientBrush` from explicit
  `StartPoint`/`EndPoint`, not the `(colour, colour, angle)` constructor: WPF anchors
  the angle form at the bounding box origin, so angle 180 puts the gradient axis
  outside the geometry and the fade-out rendered as a flat opaque fill (user spotted
  it: fade-outs looked more opaque than fade-ins). The wedge is clipped to the item rect
  with no outline at all, so nothing paints a white line along the clip's start/end
  (user spotted fading clips looking a pixel wider, then the slope line too).
- Main-track labels are drawn in a third pass after the transition/global-fade wedges;
  drawing them with the fills put the translucent fades on top of the label text.
- Video-lane bars are coloured per media item, but the old hue came from a polynomial hash
  of sequential ids (`m1`, `m2`, …): m1/m2 landed one hue step apart and every video looked
  like the same blue (user report). The numeric id suffix is now stepped by the golden angle
  (`id × 137.508°`) for well-separated hues, with hash-derived saturation/value jitter so
  items that share a hue still differ. Images stay recognisable by being lighter and less
  saturated than videos (hue identity is unchanged), and empty colour clips are drawn in a
  neutral grey with their `#RRGGBB` in the label instead of the accent colour.
- A new project created with "Match the first video clip added" has no format until that
  clip arrives, so timeline edits are refused in the meantime: Add ▾ is disabled, the
  Edit-menu add items and media-bin "add" commands are disabled, and the private
  `Add*`/`AddToTimeline` methods guard with `EnsureFormatDecided` (keyboard shortcuts and
  drag-drop bypass menu enabling). Only importing media is allowed; an image or audio file
  can sit in the bin but cannot be placed until a video has set the format. Opening
  Project settings and pressing OK also settles the format. This also fixes a preview crash
  (user report): the old format was still on screen while the new, smaller script's frame
  arrived, and `PreviewPanel.Present` read past the buffer; it now skips frames whose size
  does not match the open script.
- The app is called **AvsSplice** (was AvsEditor), renamed to avoid confusion with
  legacy AVS Video Editor (AVS4YOU). Everything was renamed in one pass:
  projects/namespaces (`AvsSplice.*`), solution, exe/host names, window/dialog titles,
  icon files (`AvsSplice.ico`, `AvsSpliceProject.*`), temp/pipe names, drag format,
  docs. The repo folder stays `avisynth-editor`. Generated scripts
  now name their helpers `AvsSpliceImportSource`/`AvsSpliceDownmix51` (scripts are
  regenerated on save, so no compatibility concern). The `.avsproj` project extension is
  unchanged. There is no migration of old `%APPDATA%\AvsEditor` settings (the app has
  not been released, so no need).
- Group bar colours resolve the first real video recursively, and a nested group that itself
  has no real video (only blank clips) is skipped rather than ending the search. Previously a
  parent group whose first item was a group containing only a blank clip fell back to the teal
  default even when later items had video (user report). The resolver returns "no colour" for
  such a group, which is the same signal as the default-colour fallback; nothing is stored in
  the project because the colour is derived from the media. **Implemented 2026-11.**
- Dragging an overlay, text item or audio clip is clamped to the end of the video (moves
  and right-edge trims): the timeline stops at the end instead of letting the user push
  an item into a state that only warns, which was confusing ("small warning, details in
  another tab"). Only drags are clamped. Inspector edits, dropping new media and the video
  lane itself are not: the user may still shorten or delete video that leaves items
  overhanging, and that simply warns. An item that is already past the end (inspector,
  old project) can be dragged back in but not further out, so nothing jumps unexpectedly.
- Script problems are structured (`ScriptProblem`: kind + script variable + plain text)
  instead of pre-formatted strings, so the timeline bar can say "Overlay is cut off at the
  end of the video (70 frames)." without the script variable name (`o3` means nothing to
  the user, and Simple mode has no Script tab), while the Script tab keeps showing
  "o3: …" and the same full messages. Only the first problem is shown by the timeline (errors
  before warnings), on the same row and truncated to fit; there is no "n more" hint, because
  the next one simply appears once the first is fixed. Errors that break the script still show the
  red preview box, which is what the generator's `Errors` do to the script; this change
  only adds the orange text, it doesn't replace that.
- Generated scripts are written to be read (user request, `avscode.md`): timeline bodies use
  AviSynth's implicit `last` (bare statements) instead of `last = …` on every line — the user
  preferred that over a named accumulator variable — and keep `return last`. Joins merge into
  one statement per run (cuts chain with `++`, same-length dissolve runs use one multi-clip
  `Dissolve`), flushing to a new `Dissolve(last, …)` statement after a cut rather than nesting
  calls. A lone segment is written without a variable. Statements with more than 4 pieces wrap
  with `\` continuation lines (user choice). Media loads collapse into one chained line, but
  `AudioDub` keeps its own line. Not done: dropping `.Trim(0, length=N)` from full-length
  group calls (kept as a safety net in case custom code returns extra audio) and shortening
  group parameter lists (they replace globals on purpose). Custom-code wrappers keep
  `last = avssplice_custom_input` / `return last` because user code may rely on either.
  **Implemented 2026-12.**
- The externally-changed-media stat pass runs off the UI thread. The check runs on every
  window activation (i.e. right after every file dialog and alt-tab) with a 2 s throttle, and
  it used to do `File.Exists` + a `FileInfo` stat per media row on the UI thread before the
  first `await`. Locally that is microseconds, but any slow, dead or network path could freeze
  the whole window for seconds at exactly the moment a dialog closed. `CheckMediaFilesAsync`
  now snapshots `(item, path)` pairs on the UI thread, stats them in `Task.Run`, and applies
  the verdicts back on the UI thread after re-checking the project identity, row identity and
  captured path, so a relink or project swap during the pass wins; missing/changed statuses
  and re-probing are unchanged. **Implemented 2026-12.**
