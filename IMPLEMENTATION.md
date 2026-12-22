# Implementation map

Use this to locate code, then read the relevant source and tests. Stable behaviour is
in [DESIGN.md](DESIGN.md), rationale in [DECISIONS.md](DECISIONS.md), and real-app checks
in [UI-TESTING.md](UI-TESTING.md). Paths below are relative to the repository root;
abbreviated App/Core paths refer to `src/AvsSplice.App` / `src/AvsSplice.Core`.

## Build, run and dependencies

- Windows x64, .NET 10 SDK. `make.bat` or `dotnet build AvsSplice.slnx -nologo -v q`;
  `test.bat` or `dotnet test -nologo`. Narrow tests with
  `--filter "FullyQualifiedName~Name"`. Build the solution, not App alone: platform
  output paths can differ and leave the runnable x64 output stale.
- Run `src/AvsSplice.App/bin/x64/Debug/net10.0-windows/AvsSplice.App.exe`
  with an optional project/media argument. Close App/Host before rebuilding locked DLLs;
  in Git Bash: `taskkill //F //IM AvsSplice.App.exe //IM AvsSplice.Host.exe`.
- Live automation: launch App with `--automation` (or enable the endpoint in Options) and
  run `src/AvsSplice.Mcp/bin/Debug/net10.0/AvsSplice.Mcp.exe` as a stdio MCP server.
  Discovery records live under `%APPDATA%/AvsSplice/automation/instances`; tests can
  override the folder with `AVSSPLICE_AUTOMATION_INSTANCES` or a constructor argument.
- Runtime: AviSynth+ x64, a source plugin (`ffms2.dll` or `LSMASHSource.dll`), ffmpeg and
  ffprobe; qaac is optional. `ImageSeq.dll` provides `ImageSource` for still images; it is
  always loaded so custom code can use it even without image media.
  `App/StartupRequirements.cs` produces a nonfatal startup warning.
- `App/Tools.cs`: explicit options → app directory → PATH. There is no `tools` subfolder
  lookup: bundled tools ship beside the executables (see packaging below). Plugin lookup
  (`ffms2.dll`, `LSMASHSource.dll`, `ImageSeq.dll`) also searches AviSynth autoload
  directories before PATH, so a bundled plugin next to `AviSynth.dll` wins over a system
  install and keeps the versions matched. AviSynth.dll itself uses normal native DLL
  loading, so it must sit beside `AvsSplice.App.exe`/`AvsSplice.Host.exe`. Results are
  memoized per configured path (`Tools.Refresh()` on settings changes) because generation
  reads them on every edit.
- `App/AppSettings.cs`: settings/error log/recovery files under `%APPDATA%/AvsSplice`.
  `App/TempDirs.cs`: per-process `%TEMP%/AvsSplice` sessions and stale-session pruning.
- Profiling the preview pipeline: set `AVSSPLICE_PROFILE=1` before starting the app; the host
  inherits it. `FrameServer/Profile.cs` then appends phase timings (ms) to
  `%APPDATA%/AvsSplice/profile.log` (app: script generate/write, host open, first frame on
  screen) and `profile-host.log` (host: env teardown, `env+autoload`, per-plugin loads,
  script body, `build`, mmf). Profiling also evaluates the body section by section (blank
  lines outside function bodies) and logs the slowest sections, which tells a media open
  (LSMASH/ffms2 index and file probe) apart from the filter graph; it falls back to one
  Eval if a section fails. Off by default, so the calls are no-ops; the app truncates its
  log per run, the host appends.
- `build-installer-full.bat <version>` publishes self-contained x64 Release to
  `artifacts/publish` and compiles `installer/AvsSplice.iss` with Inno Setup 7 or 6.5+,
  producing `AvsSplice-full-<version>-setup.exe`. It supports a recursive publish overlay;
  read the batch file for packaging inputs. Both installers publish `AvsSplice.App`, whose
  project references copy `AvsSplice.Host.exe` and `AvsSplice.Mcp.exe` (with the MCP
  bridge's SDK dependencies) into the publish directory. Installer is per-user and registers `.avsproj`
  as an available handler without forcing the Windows default. `installer-extras` is
  overlaid flat into `{app}`: ffmpeg resolves `avisynth.dll` through the loader's
  exe-directory rule, so a `tools` subfolder would silently break export and group
  waveforms wherever AviSynth+ is not installed system-wide. `[InstallDelete]` removes a
  stale `{app}\tools` left by older full builds.
- `build-installer-lite.bat <version>` builds the framework-dependent lite installer
  (`AvsSplice-lite-<version>-setup.exe`): no bundled .NET runtime and no
  `installer-extras` (FFmpeg, LSMASH, AviSynth+, VC++ runtimes), published to
  `artifacts/publish-lite`. It compiles the same `.iss` with `/DMyAppLite`, which selects
  the lite publish directory and output name. The target PC needs the .NET 10 Desktop
  Runtime and a system AviSynth+.

## Projects and native boundary

| Directory under `src/` | Responsibility / entry points |
| --- | --- |
| `AvsSplice.Core` | Model, edits/undo, JSON, probing, generation, export; no WPF. References Avs for text-canvas measurement. |
| `AvsSplice.App` | WPF editor, controls/dialogs, preview/audio coordination. |
| `AvsSplice.Avs` | `Native/AvsNative.cs` dynamically binds the C API; `ScriptEnvironment.cs` evaluates/invokes; `Clip.cs` copies BGRA frames/audio. One thread per environment. |
| `AvsSplice.FrameServer` | `Protocol.cs` pipe/shared-memory messages; `FrameServerClient.cs` serialized requests, abort/restart and script-error vs host-crash exceptions. |
| `AvsSplice.Host` | `Program.cs` serves Open/GetFrame/GetAudio etc.; `PreviewPipeline` does preview-only RGB32/float-audio conversion. |
| `AvsSplice.Automation.Contracts` | Automation protocol v1 framing/messages, discovery/pipe client, state/media/export/job/result DTOs and `describe_operations` catalog; no WPF dependency. |
| `AvsSplice.Mcp` | Stdio MCP bridge executable: discovery validation, sticky/per-call instance selection, tool schemas, forwarding and PNG `ImageContent`. |

Host Open carries a working directory and preview matrix. Evaluation uses that
folder; nested Imports retain their own file context. Frames/audio use shared memory,
not pipe payloads. Native text bounds/canvas measurement is in-process, outside this host.

## Core model, files and edits

| File under Core | Read/change for |
| --- | --- |
| `Model/Project.cs` | `Project`, settings/enums, `CustomCodeStart`/`CustomCodeEnd`, media/group lookup, ids, `ClipName`/`GroupLabel`, recursive `FirstMedia`. |
| `Model/Timeline.cs` | `Timeline.LayoutMain`, Segment/Group/TextItem/AudioClip, transitions, crop, speed length/source-offset maths. |
| `Model/Media.cs` | Media kinds/info, measured frame counts, file stamps, script-source detection and audio replacement. |
| `Model/Overlay.cs` | Media/box/blur overlays, masks/blend/geometry, timing and keyframes. |
| `Model/IPositionMotion.cs`, `Model/OverlayMotion.cs` | Shared text/overlay position contract and eased interpolation. |
| `Model/Rational.cs` | Exact fps arithmetic. |
| `ProjectFile.cs` | CamelCase JSON/string enums, saved-name renames (`RenamedJson`), version checks, atomic save, relative media paths, load normalization and deep Clone. |
| `Edits.cs` | Shared model operations, trim/source limits, settings rescaling, grouping/ungrouping, relink, media removal; also `UndoHistory`, `UndoStep`, `UndoView`. |
| `Edits.PlayheadTrim.cs` | Before/after playhead range edits, other-lane prompt detection, source/loop slicing and dissolve overlap preservation. |
| `Edits.Keyframes.cs` | Position edits, enable/remove motion, keyframe navigation/easing and trim-time shifts. |
| `Edits.Clipboard.cs` | `TimelineClip`, single-item copy/paste/duplicate, media resolution, fresh group ids/labels and cross-fps rescaling. |
| `Media/MediaProber.cs` | ffprobe JSON parsing, kind/VFR/range/alpha/audio metadata. |
| `Media/Waveform.cs` | Peak envelope and ffmpeg extraction. |
| `Media/SceneDetection.cs` | ffmpeg scene-change scan (`select` scene score + metadata timestamps) over an optional seek/duration trimmed range, progress over a pass-through output, timestamp-to-project-frame mapping. |
| `Media/AudioAnalysis.cs` | Streaming STFT spectral-flux feature extraction (`ffmpeg` PCM), Ellis DP beat/bar/onset/section analyzer, bounded peak/RMS/silence envelope and timeline clip-mapping helpers. |
| `Import/AvsImporter.cs` | Symbolic AviSynth+ importer (`AvsLexer`/`AvsParser`/`AvsInterpreter`/`AvsNormalizer`/`AvsProjectBuilder`) turning `.avs` scripts into native editable `Project`s with diagnostics. |
| `Autosave.cs` | Recovery serialization with absolute media paths, atomic writes, read/discard/prune. |

Cross-cutting rules:
- Timeline operations take an optional Timeline; App must pass CurrentTimeline for group edits.
- Checkpoint **before** mutation. Undo is whole-project JSON (200 entries), with coalescing
  and group-path/playhead/zoom/scroll context. Restoring a snapshot replaces object identities.
- `ApplySettings` rescales all frame values across all timelines when fps changes, including
  group output windows. Frame-size changes scale overlay/text geometry and text size;
  loader changes invalidate ordinary-video measurements without resetting edit ranges.
- `PlanGroup` validates/warns; `ApplyGroup` rebases selected contributions and transfers the
  last transition to the group clip. `CanUngroup` refuses trimmed/sped/looped group clips
  or clip-level code that would be lost. Remove unreachable definitions, not empty contents.
- Clipboard media resolves by matching id+path, then target-bin path; unresolved media
  refuses the paste. Group subtrees are deep copies; clipboard survives New/Open.

## Script generation

`Core/Generation/ScriptGenerator.cs` is the main generator. Entry points:
`Generate` (project), `GenerateGroup` (group-only), `GenerateMediaPreview` (Source).
`GeneratorOptions` supplies discovered decoder paths/project path; `GeneratedScript`
returns text, expected frame count and structured problems. `ScriptProblem.cs` separates
plain timeline messages from detailed Script descriptions.

Navigation within ScriptGenerator:
- `BuildTimeline`, `CollectGroups`, `EmitScript`, `EmitGroupFunction`, `ComputeGroupArgs`:
  validation, dependency collection and nested group functions (innermost first).
- `EmitSourcePreamble`, `EmitProjectSourceFunctions`, `EmitMediaLoads`, `EmitMedia`,
  `EmitCrop`/`EmitFit`/`EmitPixelType`, `EmitAudio`/`EmitChannelFix`: loading/normalization.
- `EmitTimelineBody`/`EmitTimelineEnd`: segments, joins and final fades/end code.
- `EmitMainAudioLevels`, `EmitAudioClips`: ducking/replacement levels and padded mix contributions.
- `EmitOverlayItems`, `EmitOverlayPicture`/`EmitOverlayMask`, `EmitBlur`:
  picture/mask composition; `EmitMotionFunction`/`EmitAnimatedBlur` for moving regions.
- `EmitTexts`, `EmitCustomText`, `EmitAnimatedText`, `SubtitleCall`: text paths.
- `NeedCustomFunction`/`EmitCustomFunctions`: isolated item-code wrappers.
- `Chain`, `EmitWrapped`, `EmitSplice`: readable chained statements/joins/continuations.

Emission order: decoder + portable source functions → project start code → scoped script
imports/media loads → custom/motion helpers → group functions → main-track joins →
main-audio levels → audio mix → overlays → text → global fades → project end code → return.
Source previews omit project code; group previews include start code but omit project end code.
Group functions take all media dependencies as clip parameters; top-level variables are
not visible inside AviSynth functions and globals would leak into imported output.

Preview scripts are generated twice when the project's "Preview in YV24" preference is on
(the default, and the only case where it matters — YV12/YV16): `RegenerateTimeline` keeps a
project-format script for the Script tab and save/export, and writes a
`GeneratorOptions.Render444` copy to `timeline.avs`. AviSynth resolves chroma placement (and
the matrix for RGB/YUV conversions) by fetching frame 0 of every clip passed to a conversion,
and `Overlay`/`Subtitle` do the same, so a project-format graph decodes one frame per
overlay/text position while it is merely evaluated; on long-GOP sources that is a whole-GOP
decode each and dominates preview open time. In 4:4:4 nothing needs resolving, and the host
converts to RGB32 with an explicit matrix, so the result differs by chroma rounding only.
Turning the preference off makes both generated scripts identical. `ProjectSettingsDialog`
keeps the row visible but read-only for YV24/RGB32 projects and hides it in simple mode.

`ProjectVideoSource` / `ProjectAudioSource` abstract FFMS2 and LWLibav decoding, exposing
portable shared options without normalization. Read `EmitProjectSourceFunctions` and
`ProjectSourceTests` before changing aliases/defaults; omitted arguments retain plugin defaults.

`Generation/AvsSyntax.cs` owns escaped strings/paths/comments, colours, invariant numbers
and `avssplice_` identifiers. `Generation/TextCanvas.cs` measures Subtitle coverage through
Avs and caches local, rotation-padded canvases for custom-code text. Ordinary text uses
direct Subtitle; code text supplies coverage alpha and composites the returned picture.
Direct text opacity rides Subtitle's colour transparency byte; the code canvas stays opaque
and passes opacity to its `Overlay`, so canvased colours are not blended with the blank.

Important runtime traps (keep regression coverage):
- Inclusive bounds become `Trim(in, length=count)` with nonzero count; zero has special
  AviSynth meaning. Trim past source end clamps rather than failing.
- Odd overlay dimensions on subsampled bases need `use444=true`; masks must be full range.
  ShowAlpha needs an alpha-capable format; ColorKeyMask needs opaque initial alpha.
- Speed changes pitch; resample and explicit duration trim keep looped A/V lengths aligned.
  Recognized 5.1 layouts downmix centre/surrounds rather than simply taking two channels.
- Item wrappers initialize `last` from the argument and keep user returns local. Overlay
  input masks become alpha, returned alpha becomes the output mask; text code must not
  filter the parent. No automatic custom-output duration/format repair.

## WPF shell and editing coordination

All files in this table are under App. MainWindow partials own coordination, not the
extracted inspector/bin controls.

| File | Responsibility |
| --- | --- |
| `MainWindow.xaml(.cs)` | Shell/tabs, command/keyboard wiring, 250 ms regeneration debounce, `GeneratorOptions`, `ProjectWorkingDirectory`, preview load identity and script/problem display. |
| `MainWindow.Project.cs` | SetProject/new/open/save, import/probe/measure, source editing, add/split/delete/playhead trims and their lane opt-in prompt, Checkpoint/ProjectChanged/undo, format-pending guards, external-media checks and shutdown. |
| `MainWindow.Groups.cs`, `GroupNavigation.cs` | CurrentTimeline/group stack, grouping selection, breadcrumbs, saved views and bidirectional trim/speed/loop playhead mapping. |
| `MainWindow.Inspector.cs`, `MainWindow.MediaBin.cs` | Selection/refresh coordination and explicit `IInspectorEditor` / `IMediaBinEditor` adapters. |
| `MainWindow.Motion.cs`, `MainWindow.PreviewDrag.cs` | Shared motion edits/navigation; preview boxes/paths/nodes and move/resize commits. |
| `MainWindow.Clipboard.cs` | Clipboard commands, selection/placement and menu state. |
| `MainWindow.Relink.cs` | Locate/replace, kind/path validation, batch missing-file matching and remeasurement. |
| `MainWindow.CustomCode.cs` | Project/item code targets and undoable Apply/OK commits. |
| `MainWindow.Export.cs` | Whole-project ExportSource snapshot, modeless dialog and single-window command gate. |
| `MainWindow.SplitByScene.cs` | Edit-menu scene split for the selected ordinary video clip: modal scan dialog, source-frame mapping and one undo step. |
| `Automation/AutomationServer.cs`, `Automation/AutomationService.cs`, `Automation/AutomationOperationExecutor.cs`, `Automation/AutomationJson.cs`, `MainWindow.Automation.cs`, `MainWindow.AutomationEditor.cs` | Named-pipe listener/discovery/status, UI-thread command adapter, state/capture/view and modal-dialog detection; `apply_operations` catalog validation/execution, atomic/dry-run batch commit, undo/redo, selection/playhead and project lifecycle/save paths. |
| `Automation/AutomationJobRegistry.cs`, `Automation/AutomationExport.cs`, `MainWindow.AutomationJobs.cs`, `MainWindow.AutomationMedia.cs`, `MainWindow.AutomationExport.cs`, `MainWindow.AutomationAudio.cs` | In-memory job registry/polling/cancel; media import/refresh/relink jobs using shared `MeasureItemAsync`; remove/audio replacement; export settings validation/merge and `export_start` orchestration through the single Export window; audio beat/onset/section and envelope analysis (`analyze_beats`, `get_audio_envelope`). `Dialogs/ExportDialog.xaml.cs` exposes `PrepareAutomationExport`/`StartPreparedAutomationExport` callbacks and cancel so automation reuses the visible UI path. |
| `MainWindow.Autosave.cs` | Dirty-only timer, unchanged-write suppression, startup recovery/adoption and discard lifecycle. |
| `MainWindow.SimpleMode.cs`, `TimingInput.cs` | Mode visibility/guards, UI-only seconds/frame parsing, exact-frame preservation for unchanged rounded displays. |
| `MainWindow.Theme.cs`, `Themes/EditorControls.xaml`, `Themes/MainWindowDark.xaml` | Dark caption and shared shell/control styles; not application-wide dialog styling. |
| `App.xaml.cs`, `AppSettings.cs`, `Tools.cs`, `StartupRequirements.cs`, `TempDirs.cs` | Startup/error handling, preferences, dependency discovery and session cleanup. |

Typical edit path: validate → Checkpoint → mutate via Edits → ProjectChanged → control
refresh + scheduled regeneration. Timeline gestures use EditStarting/Edited/EditCompleted;
preview gestures commit on completion. Save generates the root project script beside the
project file without replacing the open group's Script display.

Import/measurement and external-file checks are asynchronous. Results must still match
project, media identity/path, fps/loader and latest request. File stat checks run off the
UI thread. Relink keeps ids and clears old metadata/counts, so every reference follows it.
Loader changes and undo/reopen remeasure with ranges preserved; changed media can clamp ranges.

Autosave is project data only (not view state). Default 60 s, 0 disables; save, project
replacement and clean close discard it. Recovery prefers the opened project's copy, else
the newest, and adopts that file for subsequent writes. Core owns file format/pruning;
App owns timer, dirty state and prompts.

Automation commands are serialized onto the WPF UI thread by `AutomationService`.
`AutomationServer` only handles pipe framing/handshake/discovery and status; project access
stays in `MainWindow.Automation.cs`, `MainWindow.AutomationEditor.cs`,
`MainWindow.AutomationMedia.cs`, `MainWindow.AutomationJobs.cs`,
`MainWindow.AutomationExport.cs` and `MainWindow.AutomationAudio.cs`. `get_state`,
capture, batch commits and undo/redo flush the 250 ms regeneration timer; project/view
revisions increment from project replacement, `ProjectChanged`, undo and view interaction
events. `get_state` converts stored item-local keyframe frames to timeline frames (the
same base as `motion.*` and item Start/End), while `get_project` returns the raw model.
Capture returns a PNG in the session temp folder and renders other timelines or
explicit frames through a separate host so the open preview/playhead are untouched. Modal
dialogs are detected and reported as `blockedByDialog`, never answered.

`apply_operations` executes on a cloned `Project` using `AutomationOperationExecutor`
(strict per-operation field validation, aliases scoped to the batch, `Edits`-backed
mutations including groups, motion keyframes and custom code on project and all item
kinds). `main.split_by_scene` awaits `SceneDetection.DetectAsync` over the clip's trimmed
range, so the command blocks until the scan and split complete; the commit rejects a
project revision change that happened while awaiting. Batches then commit once on
success: checkpoint, swap project/view context, restore selection and playhead, run
`ProjectChanged` and regenerate problems. Atomic failure leaves the live project/history
unchanged; non-atomic partial failure commits completed operations; dry runs never commit.
Per-operation failures always include a `reason` (`invalidParams` for validation/reference
errors, `invalidState` for unmet preconditions); `describe_operations(compact: true)` omits
`common`/`fields`/`notes` JSON properties. Full single-operation queries also omit `common`
by default (it is identical every time); `includeCommon` explicitly overrides that for
single-operation or category/all queries. `undo`/`redo` use the normal history and view
context (including group path); `select_items`/`set_playhead` update the active timeline
view (no-op view calls keep view revision); `undo`/`redo` accept optional `ifRevision`;
trim/group/ungroup operations report affected ids. Group navigation
(`open_group`/`close_group`) reuses `EnterGroup`/`CloseToLevel` and `GroupNavigation`
playhead mapping, resolving `groupId` paths uniquely and preserving `viewRevision` for
no-ops. Project new/open/save/save-as enforce dirty/existing/imported-script guards and
write the sibling `.avs` like normal Save; `project_new` exposes the UI's match-first-clip
pending-format mode via `matchFirstClip`.

Media jobs run on the UI dispatcher with a `CancellationTokenSource` and the shared
`MeasureItemAsync` path (also used by UI import/relink/refresh), so probing/measurement,
status, range clamping and undo/checkpoint behavior match the app; per-item failures become
job warnings/item errors, and project/media item changes mid-run fail `invalidState`.
Refresh snapshots main-segment ranges before mutating, records one `Refresh media`
checkpoint only when metadata/ranges change (discarded when unchanged), and emits clamp
warnings for changed main segments. `export_start` validates/merges settings (strict patch
over clean defaults or explicit remembered), checks tools/encoders/plan/range/script
problems, compiles/loads the snapshot script through `_measurer` before replacing prior
windows so custom-code load errors return envelope `scriptError`, enforces the existing
`_exportDialog` single-export gate, then creates/shows a real `ExportDialog` with an
open-time `ExportSource` snapshot and callbacks that map progress/completion/failure/cancel
into `AutomationJobRegistry` states (failed jobs set `progress=1`/`step="Failed"`). Job
results/progress are polled via `job_status`; `get_state.jobs[]` is active-only and
`job_cancel` uses the same cancellation cleanup. Model ids come from process-wide monotonic
counters in `Project` (`ReserveExistingIds` seeds from loaded/manual projects in
`ProjectFile`), so removed ids are never recycled across edits or `project_new`.

## Controls, preview and dialogs

| App location | Responsibility |
| --- | --- |
| `Controls/InspectorPanel.xaml(.cs)`, `InspectorPanel.Motion.cs`, `IInspectorEditor.cs` | Entire inspector, parsing/validation, commits/focus, mode visibility and shared motion presentation. |
| `Controls/MediaBinPanel.xaml(.cs)`, `MediaRow.cs`, `IMediaBinEditor.cs` | Filtered mutable rows, selection-preserving refresh, menus/buttons and drag initiation. Import/relink/undo stay in shell. |
| `Controls/TimelineView.cs` | Custom drawing/layout/hit testing, selection, lanes, zoom/scroll, trims/moves, bin/Explorer drops and waveform providers. |
| `Controls/TimelineSnap.cs`, `TimelineAutomationPeer.cs` | Pure snap maths; UIA item names/bounds/selection/invoke. |
| `Controls/PreviewPanel.xaml(.cs)` | Shared picture/transport, mute, frame box/marks/zoom, selection gesture drawing and screen↔project geometry. |
| `Preview/PreviewEngine.cs`, `Preview/AudioOutput.cs` | Background host open/fetch, latest-wins scrub, decode-ahead playback, pooled frames and WASAPI audio clock. |
| `Preview/MediaMeasurer.cs` | Separate host for exact normalized frame counts/indexing. |
| `Preview/TextBoundsMeasurer.cs`, `Preview/PreviewResize.cs`, `Preview/PreviewSnap.cs` | Actual Subtitle selection bounds/default anchors; pure resize and frame-edge/centre snap geometry. |
| `Preview/WaveformCache.cs`, `Preview/AudioAnalysisCache.cs` | Async media/group peak cache and bounded audio-feature cache for beat/envelope analysis; script hashes include project working directory. |
| `Dialogs/ProjectSettingsDialog.xaml(.cs)`, `OptionsDialog.xaml(.cs)`, `ModeChoiceDialog.xaml(.cs)` | Format/loader/default duration, tool paths/autosave and initial mode. |
| `Dialogs/CustomCodeDialog.xaml(.cs)` | Plain-text drafts, project Start/End switching, Apply/OK/Cancel. |
| `Dialogs/AvsImportReportDialog.xaml(.cs)` | Summary and warning report shown after `File → Import .avs as project…`. |
| `Dialogs/ExportDialog.xaml(.cs)` | Export drafts/availability/range validation, run/progress/details and cancellation lifecycle. |
| `Dialogs/SplitBySceneDialog.xaml(.cs)` | Modal scene-sensitivity slider, ffmpeg progress/cancel and success-only auto-close. |
| `Controls/ColorHexBox.cs`, `Dialogs/NativeColorDialog.cs` | Hex field + swatch/button, native ChooseColor dialog. |
| `Assets/Icons/` | App/project icons and regeneration script. |

Inspector/bin have their own XAML namescopes: find the control on the window, then fields
on the control. Their editor interfaces expose context/operations, not child controls.
They merge EditorControls locally so StaticResource references work before attachment.
TabControl realizes selected content only; shortcut handling must respect text/editable-combo
focus and hand focus to Timeline rather than clearing keyboard focus.

PreviewEngine allows one scrub fetch in flight and presents playback from a bounded
decode-ahead queue against audio (stopwatch if silent). `PlaybackRate` multiplies the
presentation clock while audio plays only at 1× (no tempo shifting; silent otherwise), and
changing the rate mid-play restarts playback at the frame on screen. Generations reject stale work;
shown frames are retained/reused. WASAPI is prepared in the background and reused across
pause/reopen with matching format. PreviewPanel must reject mismatched frame dimensions.
While playing, PreviewPanel keeps an invisible 1 px animation running; this forces WPF to
composite every vsync. Without it `CompositionTarget.Rendering` runs only when something is
dirty (~30–45 Hz between 24 fps bitmap updates), holding/dropping frames despite ample decode
headroom. Keep the animation tied to playback so idle previews stay on-demand.

## Export implementation

Under `Core/Export/`:
- `ExportPlan.cs`: ExportSettings/steps, encoder/container/range input planning,
  video+audio/video-only/audio-only/qaac pipelines, unique VP9 pass logs and temp-file list.
- `VideoEncoding.cs` / `AudioEncoding.cs`: ffmpeg names, encoder-specific options and
  standalone audio extensions. Video: x264/x265/VP9/SVT-AV1/AOM-AV1; audio: native AAC,
  FDK AAC, qaac, Opus, Vorbis, MP3, FLAC, PCM. VP9 forces MKV; Vorbis/FLAC/PCM also
  forces MKV when audio is included.
- `ExportRange.cs`: inclusive bounds validation/count/duration and Import+Trim wrapper
  around the final generated composition. All Avisynth inputs use the same wrapper;
  qaac audio is not trimmed again. Simple always exports the whole composition.
- `FfmpegArguments.cs`: Windows-style quoted output options via ArgumentList, no shell;
  refuses app-managed inputs/outputs/encoders/maps/muxer/range/progress/multipass options.
- `FfmpegEncoders.cs`: encoder list cached by resolved executable path/size/write time.
- `ExportRunner.cs`: process execution, progress/ETA/logs, cancellation tree kill and cleanup.

ffmpeg always receives `-f avisynth`. qaac extracts float WAV, encodes M4A, then muxes
video or remuxes audio only if extras require it. VP9 pass 1 is audio-free, default speed,
no custom arguments; pass 2 uses selected settings/audio/extras. Temporary source/range
scripts live beside the project/media to preserve relative imports and are deleted after
the run. Closing the dialog waits for runner cleanup before another export can begin.

## Tests

`tests/AvsSplice.Tests` contains xUnit model, generated-script, runtime and STA-WPF tests.
Use the feature-named files rather than a global test inventory:
- Model/editing: CoreTests, AudioEditingTests, BlankClipTests, M3cTests, GroupTests,
  ClipboardTests, ProjectScaleTests, AnimationTests and TextAnimationTests.
- Generation/native: ScriptLayoutTests, ProjectSourceTests, ScriptMediaTests,
  CustomCodeTests, TextCanvasTests, GeneratorRuntimeTests, GroupEquivalenceTests,
  AvsRuntimeTests and FrameServerTests.
- UI: InspectorPanelTests, MediaBinPanelTests, MotionInspectorTests, SimpleModeTests,
  FormatPendingTests, PreviewDragTests, GroupNavigationTests and feature-specific AppTests.
- Export: ExportTests, ExportCompletenessTests, AudioExportTests, ExportRangeTests,
  Vp9TwoPassTests, VideoOnlyExportTests. Recovery/media/timeline helpers have corresponding named tests.
- Automation: AutomationTests (framing/discovery/catalog/problem ids/bridge discovery) and
  AutomationAppTests (STA named-pipe, MCP forwarding/image content, state, validate_script/script,
  capture/view control, apply operations, undo/redo/ifRevision, select_items/playhead, groups/
  group navigation, motion keyframes, custom code and project lifecycle, media
  import/refresh/relink/remove/audio-replacement and export options/start/job polling).

Use `tests/testmedia` or synthetic fixtures. Some runtime cases return early when tools
or optional fixtures are unavailable, so a passing suite does not prove those paths ran.
Verify decoded frames/audio samples for timing/composition changes, not just script text
or container duration (codec padding can extend the latter). Group equivalence excludes
composite fades on group boundaries unless the flat build deliberately reproduces them.
STA/control tests cover edits without mouse gestures; leave drag/visual review to the user.
