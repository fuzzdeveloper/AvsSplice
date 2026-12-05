# AvsSplice – implementation overview

How the code is put together. Goals, agreed behaviour, the decisions log and progress live in
[`design.md`](design.md); main-window details (layout, drawing/dragging, preview internals,
theming) in [`app-ui.md`](app-ui.md); manual UI checks in [`ui-testing.md`](ui-testing.md).
Update the relevant file when the structure changes.

**Contents:** [Build/run/test](#build-run-test) · [Layout](#repository-layout) ·
[Avs](#avsspliceavs) · [Preview host](#avsspliceframeserver--avssplicehost) ·
[Core](#avssplicecore) · [App](#avsspliceapp) · [Tests](#tests) · [Gotchas](#conventions-and-gotchas)

## Build, run, test

- .NET 10 SDK (10.0.404), C# + WPF, Windows x64 only, CLI only:
  `dotnet build AvsSplice.slnx -nologo -v q`, `dotnet test -nologo`
  (`--filter "FullyQualifiedName~Name"` to narrow). Set `DOTNET_CLI_TELEMETRY_OPTOUT=1`.
  Build the **solution**: building `src/AvsSplice.App` alone writes to `bin\Debug` while the
  app runs from `bin\x64\Debug`, leaving a stale DLL.
- App: `src\AvsSplice.App\bin\x64\Debug\net10.0-windows\AvsSplice.App.exe [file.avsproj | media file]`
  — a project argument opens it, a media argument (including `.avs`) imports it. A running app
  locks its DLLs (build "errors" MSB3026); close it or
  `taskkill //F //IM AvsSplice.App.exe //IM AvsSplice.Host.exe` (double slashes in git-bash).
- Installer: `build-installer.bat <version>` (1–4 numeric dotted parts; Inno Setup 7 or 6.5+).
  Publishes a self-contained x64 Release, overlays `installer-extras\` recursively and writes
  `artifacts\installer\AvsSplice-<version>-setup.exe`; the version also sets the assembly
  version. `artifacts\` is gitignored and the output is unsigned.
- Runtime dependencies: AviSynth+ 3.7.4 x64 (`C:\Windows\System32\AviSynth.dll`, C API
  interface 11), FFMS2 (`ffms2.dll`), ffprobe/ffmpeg and optional qaac.
  Tool path search order: File → Options, app dir, PATH, tools subdir (under app dir).
- Optional second source plugin: L-SMASH Works 1310 x64 (`LSMASHSource.dll`). Project settings
  offers FFMS2 or **L-SMASH**. Simple hides and preserves the choice. New projects default to L-SMASH only when FFMS2 is missing; saved choices are never overwritten.
- `StartupRequirements.Check` shows one non-fatal warning listing every missing item (AviSynth+,
  FFmpeg, FFprobe, both plugins) and points at File → Options. AviSynth is probed with
  `ScriptEnvironment` (same loader/interface as preview, no evaluation); tools and plugin DLLs
  use normal discovery. qaac is optional.
- Errors → `%APPDATA%\AvsSplice\error.log`, settings → `%APPDATA%\AvsSplice\settings.json`,
  autosaves → `%APPDATA%\AvsSplice\autosave\*.avsautosave` (`AppSettings.DataFolder`;
  `AppSettings.Load` reads only the settings path; no migration from the pre-rename `AvsEditor`).
- `installer/AvsSplice.iss`: per-user install to `%LOCALAPPDATA%\Programs\AvsSplice`
  (`PrivilegesRequired=lowest`), Start Menu + optional desktop shortcut, `.avsproj` registered as
  an *available* handler (`OpenWithProgids`, `RegisteredApplications`/`Capabilities`) without
  forcing the default (Windows owns `UserChoice`).

## Repository layout

```
AvsSplice.slnx
├─ src/AvsSplice.Avs          P/Invoke wrapper of the AviSynth C API (no UI)
├─ src/AvsSplice.FrameServer  pipe + shared-memory protocol and client
├─ src/AvsSplice.Host         console exe: evaluates scripts out of process
├─ src/AvsSplice.Core         model, JSON file, probing, edits/undo, script generator, export
├─ src/AvsSplice.App          WPF UI (references Core, FrameServer, Host, and Avs for text bounds)
└─ tests/AvsSplice.Tests      xUnit: unit + runtime tests (AviSynth, FFMS2, ffmpeg)
```

## AvsSplice.Avs

- `Native/AvsNative.cs`: `LoadLibrary("AviSynth.dll")` + function pointers for the C API
  (`avs_create_script_environment`, `avs_invoke`, `avs_get_frame`, `avs_get_audio`, …). C API
  rather than C++, to avoid ABI issues.
- `ScriptEnvironment`: one environment; `Eval(text, workingDir)`, `ImportFile(path)`,
  `Invoke(filter, clip, named args)`. Not thread-safe (one thread per environment).
- `Clip`: `Info` (video/audio format), `CopyFrameBgra(n, dest, stride)` for RGB32,
  `GetAudio(start, count, bytes)`.

## AvsSplice.FrameServer / AvsSplice.Host

- The app starts `AvsSplice.Host.exe --pipe NAME`, so a plugin crash kills only the host.
- `Protocol.cs`: length-prefixed pipe messages — `Hello`, `Open` (path + working directory +
  preview matrix → `ScriptInfo`), `GetFrame`, `GetAudio`, `Close`, `Shutdown`; frames (BGRA) and
  audio (float32 interleaved) travel through shared memory. The host evaluates the script text
  in the supplied working directory (falling back to importing the file when it is empty), so
  relative paths in project/item code resolve from the project folder rather than the
  generated temp-script folder; nested `Import`s keep their own file context.
- Host `PreviewPipeline`: preview-only conversions (8-bit RGB32 with Rec709/601 by height,
  audio to float). Generated scripts never contain preview conversions.
- `FrameServerClient`: thread-safe, serialised requests; `ScriptErrorException` (script error,
  host alive) vs `HostCrashedException` (restart host). `Abort()` kills a host stuck in a long
  open (e.g. FFMS2 indexing).

## AvsSplice.Core

### Model (`Model/`)

- `Project`: `Version` (=1), `Settings`, `OpeningCode`, `Media[]`, `Timeline`, `Groups[]`, `FindMedia`/
  `FindGroup`, `AllTimelines()` (the project's plus every group's content), `NewId(prefix)`
  (unique across media, all timelines and group ids — scans groups recursively), `ClipName`,
  `GroupLabel`.
- `ProjectSettings`: size, `Rational Fps`, `PixelType` (YV12/YV16/YV24/RGB32), audio
  rate/channels, default `FitMode` (Fit/Fill/Stretch), border colour, resizer, still-image
  length, `SourceLoader` (FFMS2 / LSMASHWorks; missing = FFMS2).
- `MediaItem`: id, path, `Kind` (Video/Audio/Image), `MediaInfo` from ffprobe or the AviSynth
  host, measured `FrameCount`@`FrameCountFps`, `AudioReplacementId`. A video item with an `.avs`
  path is a script source (`IsScript`; no JSON change). `FramesAt(fps)` = measured count if
  known, else estimate. `FileSize`/`FileWriteTimeUtc` remember the file when `Info` was probed;
  `FileStampMatches` drives re-probing after an external replacement (see *Reloading media*).
- `Timeline`: `Main` segments, `Texts`, `Audio`, `Overlays`, global fade in/out with separate
  `FadeInColor`/`FadeOutColor` (both default black). A segment has `MediaId`, inclusive
  `In`/`Out` (project frames of the normalised source), `Fit?`, `TransitionOut`
  (Cut/Dissolve/FadeInFadeOut/FadeOutCut/CutFadeIn), `Label`, `Volume`, `Speed`, `Loops`,
  `Crop` (`CropRect`, source px) and a nullable `EmptyColor` (RGB hex = a generated empty clip
  with no bin entry; its In/Out store duration for the normal trim/split logic, `IsEmpty` is
  derived). `LayoutMain()` gives start frames (dissolves overlap); `SourceLength` = Out−In+1;
  `Length` = round-half-up(SourceLength / speed) × loops (what ChangeFPS produces);
  `SourceOffsetAt(k)` = floor(k × speed).
- `Group`: `Id` + `Content: Timeline`, no name. A group clip is a `Segment` with
  `GroupId != null` (`IsGroup`), no media, whose `In`/`Out` are an **output trim window** into
  the content length. One occurrence each (not a reusable asset); definitions live in the
  project JSON and nest arbitrarily. `Project.ClipName` is the only place a main-track clip
  becomes a user-facing name (label → file name → "Empty clip"/"Group"); `GroupLabel` is the
  label of a labelled clip that references the group (else "Group"), so a group clip's `Label`
  *is* the group's name — copy/paste will duplicate a group, not share it.
- `OverlayItem` (`Model/Overlay.cs`): `Kind` Media/Box/Blur, `MediaId`, `In`, `Start`, `Length`,
  `Lane` (stacking order, lane 0 first), `X`/`Y`, optional `Width`/`Height` stretch,
  `BoxColor`, `BlurStrength`, `Opacity`, `FadeIn`/`FadeOut`, `Mode` (blend/add/subtract/
  multiply/darken/lighten), `Mask` (None/Alpha/ColorKey/MaskClip), `KeyColor`, `KeyTolerance`,
  `MaskMediaId`, `Label`, `Keyframes` (any keyframe = animated, no on/off flag; written to
  JSON only when non-empty via `KeyframesJson`; `Model/OverlayMotion.cs`: frame relative to
  `Start`, X/Y, `KeyframeEasing`; `PositionAt(local)` gives the placement, static X/Y unless
  animated; operations in `Edits.Keyframes.cs`). `Edits.ScaleToFrameSize` (in `Edits.cs`, run by
  `ApplySettings`) scales X by the width ratio and Y/sizes by the height ratio, keeping native
  media size as null until a size change needs an explicit stretch and turning that back into
  null within 5% of the native size.
- `TextItem`: text, `Start`/`Length` (timeline frames), `Lane`, font/size/colour, halo (null =
  none)/bold/italic, numpad `Align`, optional `X`/`Y`, `FadeIn`/`FadeOut`, `Keyframes` (same
  optional JSON and easing as overlays, coordinates are text anchors). Both implement
  `IPositionMotion`; `Edits.Keyframes.cs` accepts that shared contract. `DefaultAnchor` resolves
  alignment defaults when enabling text animation; `AtFrame` supplies a positioned copy to
  preview bounds measurement. Text keyframes rescale with fps and shift on start trims/grouping.
  Animated text uses `avssplice_txt_motion_<n>` helpers before group functions: Subtitle runs
  at the computed anchor; custom-code text/coverage are rendered at a fixed local anchor inside
  the helper, processed/masked and then positioned, preserving the whole item length and fades.
- `AudioClip`: `MediaId`, `Start` (timeline frame), `In`/`Out` (source frames), `Lane`,
  `Volume`, `FadeIn`/`FadeOut`, `MainVolume` (main-track level while it plays: 1 unchanged,
  0.2 ducked, 0 replaced, >1 boosted), `Label`.
- `Rational`: fps as num/den; `default` (0/0) = unknown (images, VFR).
- Every item that can have custom code carries `string CustomCode` (empty = none): `Segment`
  (ordinary, empty and group clips), `OverlayItem` (media/box/blur), `TextItem`, `AudioClip`.
  `Edits.SplitAt` copies it to both halves (each half's local frame numbering restarts at 0).
  The project blocks are `Project.CustomCodeStart` (near the top) and
  `Project.CustomCodeEnd` (right before the final `return last`); both are independent and can
  be non-empty at once. There is no custom-source media kind: that M4 insertion point is not built.

### File and probing

- `ProjectFile`: `.avsproj` = camelCase JSON with string enums, `groups` holding each group's
  nested timeline; media paths relative when on the same drive (≤ 2 levels up); atomic save
  (`.tmp` + move); newer `Version` rejected. Missing
  `customCodeStart`/`customCodeEnd`/`customCode` fields default to empty. `Deserialize` migrates older files (copying a legacy
  `groups[].name` into the referencing clip's `Label` when empty) and calls
  `Edits.EnsureUniqueGroupLabels` so hand-edited duplicate/blank group labels are repaired to
  generated unique names (`Group N`). `ProjectFile.Clone<T>` deep-clones a model object through
  the same JSON options (the item clipboard uses it so copies never follow later edits).
- `Media/MediaProber`: `ffprobe -print_format json`; `Parse` (public for tests), `GuessKind`;
  detects VFR, full range (`pc`/`yuvj*`), alpha, bit depth; skips attached pictures.
- Reloading media (`MainWindow.Project.cs`): files whose size or last-write time differs from
  the saved stamp are probed again after a project opens and when the window regains focus
  (2 s throttle), and on demand from the bin's **Reload media info** (inside **Media file ▸**).
  `CheckMediaFilesAsync` snapshots the rows on the UI thread and runs the `File.Exists`/stamp
  stats in `Task.Run`; verdicts are applied back on the UI thread only after re-checking the
  project identity, row identity and captured path (a relink or project swap wins).
  `Info`/stamp update in place; `FrameCount` is kept when fps and duration are unchanged (a
  resolution-only replacement), otherwise it is cleared and measured again. Ranges past a
  shorter file are clamped like any measurement, `_dirty` is set only when the details changed,
  and the preview is forced to reopen because the generated script text can be identical.
- Relinking (`MainWindow.Relink.cs`, `Edits.RelinkMedia`): every reference is a media id, so a
  locate/replace only swaps `MediaItem.Path` and clears the details of the old file (`Info`, the
  size/write-time stamp, `FrameCount`/`FrameCountFps`). The app probes the chosen file the same
  way an import does (ffprobe for media, `MediaMeasurer` for `.avs`), refuses a different kind
  of media, a path another bin row already uses, `.avsi` libraries and the project's own
  generated script, then stores the new `Info` and lets `MeasureAsync` clamp ranges to the new
  length. One undo step per locate/replace (`Locate media` / `Replace media`).
  `MissingWithFileInFolder` matches still-missing items by exact file name in one folder (no
  recursion, and a name another row already uses is skipped) for the batch **Locate missing
  media** command and for the sibling offer after a manual locate; the batch is one undo step
  (`Locate missing media`) and skips kind mismatches and unreadable files, naming them in the
  summary.
- `Autosave`: crash-recovery files (see the App table). `FileNameFor(projectPath)` =
  `<lower-case sanitized project name>-<8 hex of SHA-256 of the upper-case full path>.avsautosave`
  (`untitled-<pid>.avsautosave` when there is no path yet); `Write`/`WriteJson` serialize the
  project with `ProjectFile.Serialize(project, null)` (**absolute** media paths, unlike a normal
  save), wrap it as `{ autosave: { originalPath, title, savedUtc }, project: { … } }` and write
  atomically (`.tmp` + move, `WriteTo` for one specific file); `Read`/`LoadAll` (newest first, corrupt files skipped) deserialize
  the inner project through `ProjectFile.Deserialize` so migrations apply; `Discard(file)`,
  `DiscardFor(folder, projectPath)`; `Prune(folder, maxAge = 14 days, maxFiles = 10)` drops old
  and excess copies plus stale `.tmp` files. Nothing here touches WPF.
- `Media/Waveform`: `WaveformData` (100 peaks/sec mono s16le downsampled envelope with a mild
  sqrt display curve, `PeakInRange`) and `WaveformExtractor` (streams `ffmpeg -vn -ac 1 -ar 8000
  -f s16le -`, always forcing `-f avisynth` for `.avs` inputs). `App/Preview/WaveformCache`
  prepends `SetWorkingDir` to generated group-extraction scripts, using the main window's
  `ProjectWorkingDirectory` callback before custom project/item code runs. That preamble is
  included in the cache hash so saving to a different project folder invalidates group peaks.

### Edits and undo

- `Edits`: the model operations shared by the UI and tests. Timeline-targeted helpers take an
  optional `Timeline?` (defaults to the project timeline), so the same code edits group content:
  `HitTest`, `AddSegment`, `AddEmptyClip` (black, default still-image duration; insertion index
  or append), `SetEmptyClipLength`, `CanSplitAt`/`SplitAt` (never looped segments or group
  clips; sped segments split at the shown source frame), `Move`, `AddText`/`AddAudio` (first
  free lane; audio drops search from the dropped lane), `AddOverlay`/`AddBox`/`AddBlur` (first
  free overlay lane; alpha-capable media default to the alpha mask), overlay/audio trim helpers,
  `ApplySettings` (rescales **all** frame values on an fps change, recursively in two passes
  through groups; on a frame-size change it rescales overlay/text placement and sizes – see
  `ScaleToFrameSize`), `MatchMedia`. Changing `SourceLoader` invalidates ordinary-video frame counts
  only; script/image metadata and timeline ranges stay.
- `RemoveMedia` reaches group content and audio-replacement refs. Groups are **not** dropped
  when their video lane empties: the clip and its In/Out stay, generation reports an error, and
  the user can open it and add a replacement. `PruneGroups` removes unreachable definitions
  only; `DeleteSegment` removes a clip and prunes (deleting the group clip removes the
  definition).
- `RelinkMedia` points an item at another file and clears what described the old one (`Info`,
  stamp, measured count); `Id` and `Kind` are kept and no timeline data is touched, so clips,
  overlays, masks, audio clips and audio replacements follow automatically. Probing and the
  frame-count measurement are the app's job (see *File and probing*).
- Groups: `PlanGroup` validates a contiguous video run, rejects items wholly outside it and
  returns warnings for head/tail trims; `ApplyGroup` moves the selection into a new `Group`
  (rebases overlays/text/audio, trims tails to the run, moves the last transition onto the group
  clip, output window `In=0`/`Out=length-1`) and seeds `Label = NextGroupLabel(p)` (first free
  `Group N` from 1 whose sanitized function name is unused; a rename frees the number again).
  `ValidateGroupLabel` enforces non-empty, ASCII-identifier-bearing, sanitized-unique group
  labels across all timelines (the inspector reverts and shows an error dialog on violation).
  `EnsureUniqueGroupLabels` repairs duplicate/blank labels on project load. Also
  `GroupContentLength`, `CanUngroup`/`Ungroup`; `CanUngroup` refuses trimmed/sped/looped clips and
  a group clip with custom code (ungrouping would discard the clip's composite code; contents
  keep their own item code in every case).
- `UndoHistory`: whole-project JSON snapshots, 200 deep, coalescing same-key edits within 1.5 s.
  Each entry records the timeline context (`""` = project, else a group-id path), an `UndoView`
  (playhead, pixels/frame, scroll) and a `Label` for the status line;
  `UndoWithContext`/`RedoWithContext` return an `UndoStep` so the app jumps to where the edit
  happened. The simple `Undo`/`Redo` wrappers remain for tests.

### Item clipboard

- `Edits.Clipboard.cs`: in-process copy/paste of a single timeline item. `TimelineClip` holds the
  deep-cloned item lists, the source project's fps, `ClipMediaRef { Id, Path }` entries and the
  group definitions used by copied group clips (nested subtrees included).
- `CopyClip(project, timeline, kind, index)`; `PasteProblem` (the user-facing reason a paste
  cannot run); `Paste(...)` for Ctrl+V and `Duplicate(...)` for Ctrl+D. Paste placement: video and
  group clips go immediately after `HitTest(playhead)` (append past the end or on an empty track);
  overlays/text/audio start at the playhead on the copied lane or the first free one
  (`FreeLane`). Duplicates land immediately after the source item.
- Pasting clones the clipboard again, so the payload is never mutated; media is resolved by id
  when the saved path matches, else by path in the target bin, else the paste is refused with the
  missing file name. Copied group subtrees get new ids (same id allocator rules as the project)
  and unique names `Foo copy`, `Foo copy2`, …; every group clip in the subtree is renamed this
  way. Frame values are rescaled when `SourceFps` differs from the target (a throwaway `Project`
  feeds the payload to `ApplySettings`, keeping group-content/group-window/media rules), then
  ranges are clamped to the target media lengths. The app records one undo checkpoint per
  paste/cut/duplicate; the clipboard itself is kept across New/Open project.

### Script generation

- `Generation/AvsSyntax`: `Prefix` (`avssplice_`), `SanitizeIdentifierPart` (lowercase ASCII
  letters/digits with non-alphanumerics collapsed to single `_`, trimmed), `Quote` (triple quotes
  if the text has `"`), `QuoteAny` (`Chr(34)` concatenation, any text), `Color` (`$RRGGBB`),
  `Float`, `Comment`.
- `Generation/ScriptGenerator`: `Generate(project)` → `GeneratedScript { Text, Errors, Warnings,
  FrameCount }`; `GenerateMediaPreview(project, media, fit)` for the source viewer;
  `GenerateGroup(project, group)` for one group only (its nested groups and media, no parent
  timeline).
- `ScriptProblem { IsError, Kind (Video/Overlay/Text/Audio/Project), Group, Variable, Text }`:
  `Text` is a plain sentence for the timeline bar, `Group` names the containing group (shown as
  `In group "X": …`), `Describe()` prefixes `group "X" ›` and the variable (`"avssplice_ov_3: …"`)
  for the Script tab.
- Variables & functions (all prefixed with `avssplice_` to avoid collisions with custom code):
  - Media stems are derived from the source filename without extension via
    `SanitizeIdentifierPart` (falling back to the media id or `media`), deduplicated in media-bin
    order (`_2`, `_3`, …).
  - Media roles: `avssplice_video_<stem>` (+ `_<fit>` / `_crop` / `_2` per fit/crop),
    `avssplice_audio_<stem>` (shared across main-track `AudioDub`, replacement audio, and
    audio-lane clips), `avssplice_overlay_<stem>`, `avssplice_mask_<stem>`,
    `avssplice_script_<stem>`.
  - Per-item working variables: segments `avssplice_seg_<n>`, overlays `avssplice_ov_<n>` (with
    `avssplice_ov_pic_<n>` and `avssplice_ov_mask_<n>`), audio clips `avssplice_aud_<n>`, text
    `avssplice_txt_<n>`, helpers `avssplice_import_source`
    and `avssplice_downmix51`. AviSynth's implicit `last` stays `last`; the public custom-code
    source API deliberately uses `ProjectVideoSource` / `ProjectAudioSource` instead of the prefix.
  - Custom code wrappers are `avssplice_custom_<n>(clip avssplice_custom_input)` (registered in
    timeline order). They set `last = avssplice_custom_input`, emit the user's lines (indented
    once, with their own indentation kept), then
    `return last`. `Project.OpeningCode` is emitted once after the decoder line and project source
    helpers; per-item wrappers are
    emitted after the media loads and before group functions, so opening helper functions are
    visible inside them (ordinary top-level variables are not, as with any AviSynth function).
- `CollectGroups` walks groups innermost first; `EmitScript` emits one
  `function avssplice_group_<label>(...)` ahead of the top-level body. Functions are named from
  the sanitized group label (`"Group 1"` → `avssplice_group_group_1`) and take every media clip
  used anywhere in their subtree as untyped `clip` parameters — top-level AviSynth variables are
  not visible inside functions, and globals would leak into scripts that `Import()` the output.
  Calls look like `avssplice_group_intro(avssplice_video_clip1, avssplice_overlay_logo)`; nested
  groups pass their parent's parameters through. A group clip emits
  `avssplice_group_<label>(...).Trim(In, length=…)` then the usual speed/loop/volume suffixes.
  Empty/missing groups are errors (no preview) but their clip and In/Out stay editable so the
  group can be repaired.
- Readability rules (the script is meant to be looked at and exported; see the decisions log):
  - One variable is built by one chained line where possible (`ScriptGenerator.Chain`:
    `v = Source(...).ConvertBits(8).Crop(...).Resize(...).ConvertToYV12(...)  # notes; joined`);
    `AudioDub` stays on its own line. Steps that need the variable itself (`IsRGB(v) ? …`,
    `MergeChannels(a, a)`, the 5.1 downmix) end the chain and continue on the next line.
  - Timeline bodies (top level and group functions) never write `last = …`: every statement
    that changes the picture is a bare expression, which sets `last` implicitly, and `last` is
    only written out where it is an argument (`Dissolve(last, …)`, `last.Trim(..) ++ …`). Each
    statement's `last` references still mean the clip before that statement, which is what
    makes one-statement splices (ducking, overlays) correct. Bodies still end with `return last`.
  - A timeline with one valid segment writes it as a bare statement (no `avssplice_seg_1`).
  - `EmitWrapped`/`EmitSplice`: statements with more than 4 pieces wrap at ~100 columns with a
    trailing ` \` continuation, the next line indented 4 and starting with `++` (or the next
    `Dissolve` argument). No comment is ever placed on a continued line.
- Emitted order:
  1. header comment, `LoadPlugin` for the selected decoder (FFMS2 or L-SMASH; paths from app
     tool discovery via `GeneratorOptions`, autoload comment when no path is configured). This is
     unconditional, including image-only/empty/script-only projects, group previews and Source.
     Next come `ProjectVideoSource` / `ProjectAudioSource` (see below), then project start custom code
     (if non-empty), then one scoped `Import(path, utf8=true)` via
     `avssplice_import_source` per
     used `.avs` source (keeps child locals out of the parent scope; functions, globals and plugins
     are shared, and relative paths resolve in the child's directory).
  2. audio media `avssplice_audio_<stem>` (emitted first so main-track video and audio tracks
     share a single decoder) from `ProjectAudioSource` (`av_sync=true` for videos)
     or the imported clip's audio → `ConvertAudioToFloat` → `ResampleAudio` →
     channel fix (`ConvertToMono`/`MergeChannels`/stereo downmix/`GetChannel`/silent padding).
     Six channels into stereo use `avssplice_downmix51`, which checks the decoded speaker mask
     (`0x3F` back, `0x60F` side): centre and respective surround each at −3 dB relative to their
     front, fixed headroom, no LFE; unknown masks keep the first two channels. For `.avs` inputs
     the mask is queried on the original clip (`KillVideo` clears it in AviSynth+ 3.7.4).
  3. video media `avssplice_video_<stem>` — one variable per (media, fit, crop) of the main track:
     `ProjectVideoSource(path, fpsnum, fpsden)` (fps/VFR by timestamp),
     `ImageSource(..., pixel_type="RGB32").AssumeFPS`, or the imported clip with `ChangeFPS`
     (also used for script overlays); `ConvertBits(8)` for >8-bit; `ColorYUV(levels="PC->TV")`
     for known full range; `Crop(l, t, -r, -b)` rounded to the chroma subsampling; the fit
     (AddBorders / resize-with-crop / stretch); `ConvertTo{PixelType}` (Rec709 at height ≥ 720,
     else Rec601, when RGB is involved) — all one chained line; then `AudioDub` with the shared
     `avssplice_audio_<stem>` (or replacement audio, or `BlankClip` silence).
  4. overlay media `avssplice_overlay_<stem>` / masks `avssplice_mask_<stem>` at **native** size
     in their own format (images `ImageSource(pixel_type="RGB32")`, masks `"Y8"`; videos selected
     `ProjectVideoSource` plus `ConvertToY()` and `ColorYUV(levels="TV->PC")` for
     masks).
  5. segments: empty clips are `BlankClip(length=<segment length>)` with explicit size, pixel
     type, rational fps, silent float audio and `EmptyColor` (no source loading, no Trim); regular ones
     `avssplice_seg_N = avssplice_video_X.Trim(in, length=n)` then speed
     `.AssumeFPS(fps×speed, sync_audio=true).ChangeFPS(fps).ResampleAudio(rate).Trim(0, length=m)`,
     `.Loop(n)`, `.Amplify(vol)`, the whole wrapped in the segment's custom function if it has
     code (`avssplice_seg_N = avssplice_custom_K(<expr>)`). Joins are written as few statements
     as possible: cuts chain with `++`; consecutive dissolves of the same length share one
     multi-clip `Dissolve(a, b, c, n)` (AviSynth applies it pairwise left to right, so the output
     is identical); a dissolve or fade after a cut flushes the statement and the next one starts
     from `last` (`Dissolve(last, seg_4, seg_5, 5)`), so nothing nests. Fades are
     `<seg or last>.FadeOut0(n, color) ++ seg.FadeIn0(n, color)` for FadeOut → FadeIn, or only
     one side for FadeOut → Cut / Cut → FadeIn; none of them overlap.
     (empty main track → `BlankClip` base sized to text/audio/overlays). The fade
     `FadeOut0/FadeIn0` is emitted on the clip variable, so a transition on a group clip becomes
     `<avssplice_group_...(...)>.FadeOut0(n, …)` and fades that function's whole output
     (overlays, text and mixed audio included), while a transition between ordinary clips only
     fades the main track — items 7–9 composite on top of it. That is intended; see the decisions
     log in `docs/design.md` (bug 12).
  6. main-audio levels: one statement splicing `last.Trim(..).Amplify(level)` pieces (wrapped
     when long; no helper variable).
  7. audio clips: optional `avssplice_aud_N = AudioDub(...).Trim(in, length=n)` line when it has
     custom code, then one line
     `avssplice_aud_N = BlankClip(last, length=start) ++ <AudioDub(BlankClip(last, length=in+n), avssplice_audio_X).Trim(in, length=n) or custom(avssplice_aud_N)>.Amplify(..).FadeIn0(..).FadeOut0(..) ++ BlankClip(last, length=rest)`
     and a bare `MixAudio(last, avssplice_aud_N, 1.0, 1.0)`.
  8. overlays in lane order: comment, `avssplice_ov_pic_N` = the picture in one line (trimmed,
     `Loop`-held when the media runs out, optionally stretched), `avssplice_ov_mask_N` = the mask
     in one line (`ShowAlpha`/`ColorKeyMask`/mask clip/white `BlankClip`, `.FadeIn0/.FadeOut0`
     chained), then `avssplice_ov_N = Overlay(last.Trim(s, length=n), avssplice_ov_pic_N, x=, y=, mask=, opacity=, mode=, use444=true)`
     and the bare splice `last.Trim(0, length=s) ++ avssplice_ov_N ++ last.Trim(e+1, …)`. Animated overlays
     (≥ 2 keyframes with different positions, ≥ 2 frames) instead call
     `Animate(last.Trim(s, length=n), 0, n-1, "avssplice_ov_motion_M", 0.0, pic[, mask], (n-1).0, pic[, mask])`;
     the helper rounds `t` to the local frame, computes x/y with `avssplice_ease` (mirrors
     `OverlayMotion.Ease` exactly) and calls `Overlay`. Helpers are numbered script-wide and
     inserted after the custom-code wrappers. Animated blur does the clip/even/resize/blur (and
     custom code, fades) inside its helper. Blur boxes use
     `avssplice_ov_pic_N = last.Trim(s, length=n).BilinearResize(w×2/strength, …, x, y, w, h).Blur(1.0).BilinearResize(w, h)`.
     With custom code, the picture is converted to RGB32 inside the wrapper call
     (`pic = avssplice_custom_K(pic.ConvertToRGB32()…)`); Image alpha keeps its existing alpha
     without extracting/repacking it. Other selected input masks are prepared as
     `avssplice_ov_inmask_N` and packed with `AddAlphaPlane` (Mask=None: `ResetMask`), then
     `avssplice_ov_mask_N = <picture>.ShowAlpha(pixel_type="y")` (+ fades) becomes the mask.
     Blur custom code uses opaque input alpha.
  9. text: bare `Subtitle(...)` (implicit `last`); with fades `avssplice_txt_N = last.Subtitle(...)`
     and a bare `Animate(..., "Merge", …)` (a second assigned `Animate` when it fades both ways).
     With custom code the item is isolated instead: `avssplice_txt_mask_N` = a white rendering of
     the text on a black RGB32 canvas of the item length `.ShowRed(...)` (coverage), the picture is
     the real rendering on the same canvas with that coverage in alpha, the wrapper runs, the
     returned alpha is faded and
     the picture is `Overlay`ed back over `last.Trim(s, length=n)` at the screen anchor minus
     the returned canvas centre. `Generation/TextCanvas.cs` measures white Subtitle pixels through
     `AvsSplice.Avs` (Core now references Avs), independently of screen position. It grows a centred
     measurement canvas from 257 to 4097 pixels until coverage clears the edges, then sizes an odd
     square to twice the furthest pixel's radius about the alignment anchor, plus 8 px padding on
     every side. This allows rotations without text clipping. A locked 64-entry style/pixel-phase
     cache avoids remeasurement on position/keyframe/code edits; each miss owns/disposes its native
     environment. Measurement failures become generator errors, not silently clipped fallback text.
     Static fractional anchors keep their pixel phase in Subtitle; Overlay uses integer placement.
     Animated text renders at the fixed local anchor and positions the processed result per frame.
     Dimension-changing code is re-centred by returned width/height; asymmetric crops/translations
     remain the user's responsibility. No-code text keeps its original direct Subtitle path.
  10. global `FadeIn0`/`FadeOut0` (each with its own colour); project end custom code (if
      non-empty), emitted immediately before `return last` (the top-level project timeline only,
      never group functions or group previews); `return last`.

### Portable source functions (also available in custom code)

Every generated script defines these after loading the selected decoder, immediately before
project start custom code (Source previews omit project code but keep the functions; project end custom code
runs later, near the final `return last`):

```avs
function ProjectVideoSource(string source, int "track", bool "cache", string "cachefile", int "fpsnum", int "fpsden", int "threads", string "colorspace")
function ProjectAudioSource(string source, int "track", bool "cache", string "cachefile", float "drc_scale", bool "av_sync", int "fill_gaps")
```

- Video delegates to `FFVideoSource` or `LWLibavVideoSource`; audio to `FFAudioSource` or
  `LWLibavAudioSource`. Only the wrapper bodies call the native decoders. No automatic fit,
  pixel conversion, rate conversion or audio/video combination is done inside the wrappers.
- `track` maps to LWLibav's `stream_index` (zero-based container stream index, not the ordinal
  within video/audio streams). Omitted/`track=-1` automatic selection is plugin-specific: FFMS2
  chooses the first stream, LWLibav prefers the largest video/default audio stream.
- `colorspace` maps to LWLibav's `format`. Use a pixel-format name supported by both installed
  plugins (e.g. `RGB32` or `YUV420P8`). Decoder-specific output-format extensions aren't portable.
- `av_sync=true` maps to LWLibav `av_sync=true` / FFMS2 `adjustdelay=-1` (align to video);
  `false` maps to LWLibav false / FFMS2 `adjustdelay=-3` (no adjustment). Generated audio from
  videos explicitly passes true, retaining the existing alignment policy. Native automatic
  video-track choice can differ for multi-video-stream files.
- `fill_gaps` maps to LWLibav `fill_agaps`; accepts explicit 0 (off) or 1 (on). FFMS2's automatic
  `-1` policy has no LWLibav equivalent and is rejected if explicitly requested.
- All options are optional and forwarded undefined when omitted, preserving the selected
  plugin's defaults (including cache name/extension, DRC and audio sync). In custom code,
  explicitly set options where identical policy is required across decoders. Cache files are
  plugin-specific and must not be shared across loaders.
- Seek mode options aren't exposed: the plugins' integer policies aren't equivalent. Neither
  are plugin-specific resize/timecode/decoder/hardware options. Source signatures were checked
  against upstream `FFMS/ffms2` (`src/avisynth/avisynth.cpp`) and
  `HomeOfAviSynthPlusEvolution/L-SMASH-Works` (`AviSynth/lsmashsource.cpp`, `lwlibav_source.cpp`),
  and the available DLLs' registration strings. Runtime tests use both installed plugins.
- `ProjectSourceTests` creates tiny multi-stream FFV1/PCM media with FFmpeg, exercises defaults
  and every shared option/alias, then evaluates both the whole project and an image-only group
  whose start/item code calls these functions. `TestSourceTools` uses app settings/discovery
  and restores the global settings afterward.

### Export

- `Export/ExportPlan` + `ExportRunner`: selected video encoder → MP4/MKV, with final-pass
  native AAC / FDK AAC / libopus / libvorbis / libmp3lame / FLAC / PCM, or the original qaac pipeline (ffmpeg → float
  WAV, qaac `-q2 -V<n>`, ffmpeg video + copy AAC). `VideoEncoding` maps encoder enum to ffmpeg
  name and encoder-specific CRF/preset/speed options (VP9/AOM use `-b:v 0`; SVT uses yuv420p).
  `ExportSettings` remembers quality/speed separately for each encoder. VP9, Vorbis, FLAC or PCM forces MKV
  by the agreed compatibility policy; otherwise use the chosen container. Explicit output muxer;
  MP4 alone defaults to `-movflags +faststart`. Opus defaults to 48 kHz resampling.
  Script input forces `-f avisynth` (newer ffmpeg builds do not reliably auto-detect `.avs`).
  Progress from `-progress pipe:1` (`out_time_us`), weighted per step (analysis has a lighter
  weight than final encoding); cancellation is checked before each process and kills the
  process tree, waiting up to 5 s for handles to close before cleanup. Failures throw
  `ExportFailedException` with the log tail. The temporary export script
  is written into the project folder (unique hidden name, deleted after the run) so user code's
  relative paths resolve the same way as in preview.
- `Export/ExportRange`: validated inclusive start/end converted to explicit nonempty count;
  invariant integer parsing, overflow/bounds checks, selected duration derived from source
  frame count/duration (preserves rational fps). `Script(sourcePath)` is a pure, UTF-8-safe
  wrapper: Import full composition, assert selected end exists, then `Trim(start, length=count)`.
  ExportDialog writes it beside the generated source script, leaving project-relative imports
  and the source's final `return` untouched. Every Avisynth input in ExportPlan gets the same
  wrapper path: trimmed WAV for qaac, matching video for its final mux, and both VP9 passes.
  qaac M4A is already trimmed and is copied without additional seek/trim options. Audio-only
  also uses this wrapper. Entire export skips it; Simple always skips it.
  `ExportSource` now carries captured final FrameCount as well as duration. Range is dialog-only
  state (no new saved settings); opened/rechecked Entire video populates 0..last, with visible
  disabled fields. Selected duration drives progress/ETA; Details logs bounds/length. Source
  and wrapper are cleaned up on preparation error, success, failure or cancellation; audio/
  statistics cleanup is unchanged. Codec padding may extend container duration; tests verify
  exact decoded video frames and pre-encode/WAV sample counts rather than packet duration alone.
- `Export/AudioEncoding` centralises shared audio encoder names/options and standalone formats:
  AAC/FDK/qaac → M4A (`ipod` muxer), Opus → .opus/Ogg, Vorbis → .ogg, MP3 → .mp3,
  FLAC → .flac, PCM → .wav. `Mp3BitrateKbps` defaults to 192 (standard rates 32–320);
  `WavBits` defaults to 16 (16/24 supported). `AudioEncoder` values are appended, preserving
  old settings' numeric values. `ExportSettings.Type` defaults to Video for old settings.
  `ExportPlan.Extension` chooses video or standalone audio suffix; video container policy
  is ignored for AudioOnly. The dialog shares audio preferences between both types and
  preserves hidden video settings; Simple always forces Video without overwriting Type.
- `ExportPlan.BuildAudioOnly`: feeds the same generated script to ffmpeg with input/output
  `-vn` and strict audio-only mapping (`0:a:0`), so it ignores video frames and requires audio.
  No video encoder/options, two-pass or video muxer. WAV adds `-rf64 auto` for long exports;
  AAC defaults to fast-start M4A. qaac extracts float WAV, then writes final M4A directly when
  no extras exist; otherwise it writes temp M4A and a final ffmpeg audio-copy remux applies
  custom arguments. qaac 2.67's native M4A output and overwrite behaviour were runtime-tested.
  Existing temp cleanup/progress/logging/cancellation are reused; final audio/qaac step has
  the same main weight as final video, rather than treating standalone qaac as a prep step.
- VP9 `ExportSettings.Vp9TwoPass` (default false) adds `-pass 1 -an -f null NUL` before the
  final `-pass 2` encode, keeping CRF/`-b:v 0` constant-quality mode. Pass 1 omits `-cpu-used`
  (libvpx's default avoids the >4 first-pass single-core slowdown) and all custom arguments;
  the selected speed and extra arguments apply only on the final pass. qaac's extraction/
  encoding stay separate and its AAC is muxed on pass 2. Both video passes share a unique
  `-passlogfile` prefix in the export temp dir; `TempFiles(tempDir, steps)` returns the exact
  `<prefix>-0.log` once, alongside WAV/M4A, for cleanup on success/failure/cancellation. Never
  write or glob-delete a default `ffmpeg2pass-0.log` in the project's working directory.
- `Export/FfmpegArguments`: double-quoted Windows-style splitting of additional output options,
  passed via `ProcessStartInfo.ArgumentList`, never a shell. App-managed inputs/outputs,
  encoders, muxer, maps, range/progress and multipass options are refused; options with values
  and standalone `-shortest` / `-bitexact` are accepted. Options follow encoding/muxer defaults
  but precede the final managed muxer/progress/output. qaac extra arguments apply only to the
  final ffmpeg pass. Details logs commands with Windows-safe display quoting.
- `Export/FfmpegEncoders`: one complete `ffmpeg -encoders` query cached per executable path,
  file size and last-write time. All choices share the list; replacing a same-sized build also
  invalidates it. Advanced dialog opening and export validation check the resolved build;
  Simple dialog opening avoids optional encoder queries.

## AvsSplice.App

WPF UI; `App.xaml.cs` logs errors and turns `DispatcherUnhandledException` into a message box.
`TempDirs.cs` owns the `%TEMP%\AvsSplice\<pid>` session folder: the root path, the session
path helper and startup pruning of folders whose process is gone (killed/crashed runs leave
them behind; the window deletes its own on a clean close).
`MainWindow` is split into partial files:

| File | Holds |
| --- | --- |
| `MainWindow.xaml(.cs)` | layout, tabs, timeline regeneration (250 ms debounce to `%TEMP%\AvsSplice\<pid>\timeline.avs`), keyboard shortcuts (Ctrl+C/V/X/D forward to `MainWindow.Clipboard.cs`) |
| `MainWindow.Project.cs` | new/open/save (`<name>.avs` beside the `.avsproj`), import/probing (`ImportMediaCoreAsync` returns the items so Explorer drops can insert them; an item already in the project is reused), media edits, source viewer, add/split/delete, undo/redo |
| `MainWindow.MediaBin.cs` | bin refresh/source-tab coordination and explicit `IMediaBinEditor` adapter |
| `MainWindow.Relink.cs` | Locate/Replace file for one bin item, batch Locate missing media, relink probing/apply |
| `MainWindow.Clipboard.cs` | copy/paste/cut/duplicate of the selected item, Edit-menu enable state; in-process clipboard kept across projects |
| `MainWindow.Inspector.cs` | selected-item accessors, inspector refresh coordination and explicit `IInspectorEditor` adapter |
| `MainWindow.Motion.cs` | shared overlay/text motion edits, keyframe navigation and easing through `IPositionMotion`; no inspector controls |
| `MainWindow.CustomCode.cs` | project start/end custom code and per-item code targets, dialog entry points and Apply/OK/Cancel commits |
| `MainWindow.Groups.cs` | open-group stack and breadcrumb, multi-select, group/ungroup |
| `MainWindow.Export.cs` | `ExportSource` (open-time snapshot) + modeless `ExportDialog`, one at a time (`CanExport` gates the command) |
| `MainWindow.Autosave.cs` | autosave timer/write/delete (`Core/Autosave.cs` files) and the startup recovery prompt |
| `MainWindow.SimpleMode.cs` | mode choice, persisted flag, visibility switching |
| `MainWindow.Theme.cs` | dark native title bar |

- `Controls/InspectorPanel.xaml(.cs)` owns the complete right-hand inspector, its styles,
  field parsing/validation, commit/focus bookkeeping, Simple-mode presentation and media info.
  `InspectorPanel.Motion.cs` owns shared overlay/text motion presentation and event wrappers.
  The internal `IInspectorEditor` boundary supplies live project/timeline/selection/playhead
  context and editor operations (undo checkpoints, change notifications, navigation, dialogs,
  status and motion edits); no child controls or window reference cross it. The window attaches
  itself once, forwards refresh/frame-change notifications, and keeps shared edits, undo,
  regeneration and dialogs. Its `RefreshInspector` wrapper also updates preview drag targets.
  New-text focus goes through `Inspector.FocusTextBody`, not the child TextBox. Fields now have
  the control's XAML namescope: tests find `Inspector` on the window, then find fields on it.
- `Controls/MediaBinPanel.xaml(.cs)` owns the bin's filter row, list/template and the
  equal-width Import/Add button row below it, mutable `MediaRow`s, selection-preserving row
  updates (against the filtered view), context-menu presentation, Simple-mode/format-pending UI
  and drag initiation (the existing `TimelineView.MediaDragFormat` media-id payload). The
  internal `IMediaBinEditor` supplies live context/status/usage queries and editor operations;
  imports, probing, relinking, source loading, project edits and undo stay in the window. The
  shell accesses selected ids and selection/focus methods, never child controls. Row rebuilding
  and deliberate silent clears do not raise selection notifications, avoiding transient Source
  tab changes; `RefreshBin` updates Source once after the rows settle. Tests find `MediaBin` on
  the window, then `MediaList`/menus/buttons in its local XAML namescope.
- `Themes/EditorControls.xaml` merges `MainWindowDark.xaml` and defines the shared `BarButton`
  style. The window, inspector and media bin merge it so local StaticResource/BasedOn references
  resolve during the control's construction, before it joins the window. Inspector-specific
  styles remain local; dialogs keep native styles.
- Every add/edit/delete path targets `CurrentTimeline` (the project timeline or the open
  group's content), and the timeline view + inspector follow the same context — that single
  swap is what makes groups editable rather than a second editor.
- `Controls/TimelineSnap.cs` is the pure snap math behind `TimelineView` drags/drops: nearest
  candidate within a pixel-derived threshold, either edge of a moving span, and candidate
  building from the playhead, frame 0 and all visible item edges (the dragged item's own edges
  are removed so it cannot stick to its start).
- `CurrentGroup`/`GroupLevel` + `_savedViews` keep the parent playhead, zoom and scroll; undo
  entries carry the timeline context (group-id path) so undo returns to where the edit happened,
  dropping levels whose group or clip is gone. `GroupNavigation` maps playheads in both
  directions through clip position/trim/speed/loops; closing (including breadcrumbs) follows
  the current content frame, clamped to the parent clip, rather than restoring the entry frame.
- Preview and Script always describe the current timeline: the project, or the open group via
  `GeneratorOptions`/`GenerateGroup`. Saving regenerates the project script regardless, but only
  shows it when no group is open.
- Autosave (`MainWindow.Autosave.cs`): `InitAutosave` in the constructor starts a
  `DispatcherTimer` at `AppSettings.AutosaveSeconds` (60 by default, `0` = off; File → Options
  re-times it after OK). `AutosaveNow` returns early when `_dirty` is false or the serialized
  project equals `_autosavedJson` while the file still exists, otherwise it writes (failures are
  logged and reported once). `SetProject` discards the outgoing copy, `SaveProject` discards it
  after a successful save, and `OnClosing` discards it when the changes were saved or declined
  but flushes one when the user cancels the prompt. `ContentRendered` (once, then unsubscribed -
  a dialog opened from `Loaded` leaves the unpainted window white behind it) calls `OfferRecovery`: prune,
  load pending copies, `ChooseRecovery` (the open project's own copy, else the newest), Yes →
  `ApplyRecovery` (`SetProject` + `_dirty`, adopt the file via `AdoptAutosave`, `FlagMissingMedia`,
  title/status) and No → delete that file only. Writes always go to the adopted file when there
  is one (an untitled project's name carries a process id, so recomputing it would orphan the
  recovered copy). `_autosaveDir` is a field so tests can redirect
  it. Recovery deliberately restores only the project, not playhead/zoom/open group.
- Suppliers of user-facing names are `Project.ClipName`/`GroupLabel`; the timeline automation
  peers, status lines, dialogs and the inspector all use them.
- Simple mode hides overlay/group UI and Script without mutating the project.

## Tests (`tests/AvsSplice.Tests`, 646 tests)

- `MediaBinPanelTests` (8, STA): standalone resource loading, in-place row/status updates,
  selection preservation and notification suppression, context-menu states for missing files,
  media kinds, Simple mode and undecided format, audio replacement ids/checked states/escaped
  names, button/menu forwarding, and undoable additions to an open group through the real
  editor boundary (including silent highlight clearing for unrelated timeline selections).
  Two tests cover the name filter: hint/✕ presentation, trimming and case-insensitive
  substring matches, in-place row updates while filtered, clear-button/Escape reset, and that
  filtering a selected row out deselects it without notifying the editor (no restore on clear).
  No mouse gestures or startup dialogs. `RelinkAppTests` read rows through the control namescope.

- `InspectorPanelTests` (5, STA): control-local namescope and standalone resource loading
  (including the transition combo order and both fade-colour fields),
  segment/overlay/text/audio lost-focus commits through the editor boundary, invalid-input
  restoration, coalesced undo and dark read-only field styling. Uses an off-screen inspector
  presentation source without showing the main window or simulating mouse input. Existing
  `SimpleModeTests` and `MotionInspectorTests` cover timing units, group/project presentation,
  custom-code visibility and both motion UIs through the extracted control.
- `ClipboardTests` (15): copy/paste/duplicate of every item kind, placement rules, deep group
  copies and `Foo copy`/`Foo copy2` naming, keyframes/custom code/transitions, cross-project
  media resolution and missing-file refusal, fps rescale of ranges/text/keyframes, clipboard
  independence and repeat pastes, one-step undo/redo. `ClipboardAppTests` (3, STA): menu enable
  state, selection/playhead after paste, cut/duplicate undo labels, clipboard across projects,
  overlay paste refused in Simple mode.
- `SourceLoaderTests` (38): loader defaults/persistence/fallback, measurement invalidation,
  unchanged edits, chooser position/label/hidden value, availability enable/fix, new-project
  defaults, missing-requirement messages, all file source roles, seeks, MP4/MKV/WAV/M4A
  normalisation, delayed-audio silence and sample equality, real host preview, FFmpeg/native-AAC
  export. Nonparallel collection while changing global Tools/PATH.
- `CoreTests`: rationals, JSON round trip (overlays/groups), prober parsing, generator
  snapshots, `EditsTests` (add/split/move/rescale/lanes/undo, overlay lane allocation, fps
  rescale, `SetOverlayIn`), undo context/view round-trip.
- `CustomCodeTests` (25): independent project start/end code (including both at once, empty
  timelines and group previews), JSON round-trip, dialog switching/hint visibility, wrapper
  placement for segments/groups/audio, overlay Mask=None vs selected input mask and
  returned-alpha extraction, blur input/output, isolated text generation, split copying; runtime
  checks for start helpers inside group item code and end code changing the result, Mask=None
  returned alpha, and text code not filtering the underlying video. `FrameServerTests` also
  covers `Open(..., workingDir)` resolving a relative `Import` from the project folder.
- `GroupTests` (24): contiguous runs, head trims and tail cut-offs with warnings, transition
  transfer, output window, no zero-length items, settings rescale, media removal leaving empty
  and nested groups openable, JSON round-trip, legacy `name` → `Label` migration, label seeding
  and renaming, generator functions/preview/problems/media parameters (nested pass-through), tail
  trimming, ungroup refusal for trimmed/sped clips, overlay naming.
- `GroupEquivalenceTests`: grouping must not change the output — the same material built flat,
  partially grouped, fully grouped and nested renders byte-identical frames and sample-identical
  audio. Compares decoded buffers (`CopyFrameBgra` + vectorised `SequenceEqual`, `GetAudio`)
  rather than a subtract overlay, and includes a control project that must be reported as
  *different* so the comparison cannot pass vacuously. Fixture cases use the user's
  `vids/testproject-{ungrouped,partialgrouped,grouped,badmatch}` projects and `.mp4` exports and
  skip when absent (all identical, `badmatch` different, as expected). The built-in case builds
  flat/grouped/nested/fully-grouped timelines from the small committed clips in
  `tests/testmedia` (480x270, 423 frames, every frame compared). It deliberately leaves the
  group's out boundary as a hard cut: a transition on a group clip fades the group's *whole
  composite* (text, overlays, audio), which is the feature, not a difference to iron out —
  `TransitionOnAGroupClip_FadesTheGroupsOwnText` and
  `TransitionIntoAGroupClip_FadesTheGroupsOwnText` assert that separately, in both directions:
  the fade lands on the group call rather than inside the function, and the caption's brightness
  drops 255 → 69 (fading out) and 255 → 96 (fading in) inside the fade window.
- `ResizerTests`: default resizer, settings application, JSON round-trip, generator use for all
  11 choices; installed-runtime checks with RGB32/YV12, default parameters and named rectangles.
- `AvsRuntimeTests`, `FrameServerTests`: C API wrapper and host protocol on synthetic scripts.
- `ScriptMediaTests`: nested script sources; sample-by-sample 5.1 → stereo normalisation.
- `GeneratorRuntimeTests`: generated scripts evaluated on `vids/` — format, exact lengths, A/V
  sync (VFR, delayed audio), audio replace/mix by samples, replacement alignment, text fade by
  pixel diff, overlays (ranges, masks, fades, stacking, odd sizes, preservation, short media),
  speed/loop/crop, double-speed frame picking, freeze frames, blur.
- `AudioEditingTests`: in-point preservation/clamping, audio length edits (fixed Start/In,
  bounds, invalid input, overflow), shared trim boundaries, fps rescaling with in points, saved
  test-project audio range. Pure model tests, no simulated dragging.
- `M3cTests`: speed length formula (matches ChangeFPS), JSON, split, rescale, generator output.
- `ScriptLayoutTests` (8): readable-script layout — merged dissolve runs and cut chains (and a
  frame-by-frame runtime comparison against the old pairwise joins), one-sided FadeOut → Cut /
  Cut → FadeIn emission, separate global fade-in/fade-out colours, `\` continuation wrapping
  that still evaluates, lone segment as a bare statement, split empty clip without a Trim, and
  one-statement main-track ducking (runtime peak levels inside/outside the ducked ranges).
- `EmptyClipTests` (12): insertion/defaults, editable length, split/move, fps, JSON/old-media
  defaults, undo, generation/errors; runtime checks for all pixel formats, rational fps,
  colour/silence, concatenation/dissolve, imported video/audio joins and timed text.
- `PreviewDragTests`: default anchors for all nine alignments, explicit X/Y fallbacks, runtime
  Subtitle bounds, implicit-vs-explicit positions.
- `AutosaveTests` (11): project/origin round trip, absolute media paths in the file, atomic
  overwrite with no `.tmp` left, one file per project (case/separator insensitive) and separate
  untitled copies, newest-first loading, corrupt files skipped, missing folder, `Discard` /
  `DiscardFor` scope, prune by age and count, stale temp cleanup. `AutosaveAppTests` (7, STA):
  dirty writes / clean and unchanged skips (file mtime untouched), discarding leaves other
  projects' copies, `ApplyRecovery` restores project+path+dirty+title and rewrites the copy the
  project switch dropped, a recovered untitled project keeps updating the adopted file instead of
  starting a second one, `ChooseRecovery` preference, interval 0/15 s behaviour, 60 s default.
- `TimelineSnapTests` (11): nearest-candidate threshold behaviour, exact matches at sub-frame
  thresholds, span snapping from either edge with start-edge tie-breaking, candidate sorting /
  uniqueness, hidden-overlay filtering and removal of the dragged item's own edges.
- `RelinkTests` (5): path swap, old details cleared (info, stamp, measured count), id/kind kept,
  every id-based reference and audio replacement still resolves, generated script uses the new
  file, misuse throws, new path saved relative to the project. `RelinkAppTests` (3, STA):
  relink updates the bin row and project as one `Locate media` undo step (undo restores the old
  path), kind mismatch and an already-used file are refused without an undo step, and
  `MissingWithFileInFolder` matches only missing rows by exact file name (present rows and a
  name another row already uses are skipped).
- `ProjectScaleTests` (9): overlay and text scaling on a project size change (X/Y by axis,
  font size by height, keyframes, group content, the `-1` centring sentinel, size never 0), a
  scaled project's generated script evaluating, native media overlays becoming an explicit
  stretch and returning to native within 5%, and an fps-only change leaving placement alone.
- `SimpleModeTests` (29): timing conversion/validation/round-trip/high-fps preservation,
  app-mode JSON, STA-WPF dialog-OK checks for hidden overlay geometry/selection, hidden project
  format and Simple export visibility; unshown panels cover consistent units and tooltips.
- `ExportRangeTests`: 51 cases (23 parsing/bounds/count/duration/script checks, 28 runtime cases).
  Tests inclusive first/last one-frame bounds, integer limits/invalid input, default/empty range,
  fractional fps, UTF-8/relative imports; 13 video exports cover all video encoders, qaac and
  VP9 two-pass, exact decoded frame counts and correct first-frame colour. Ten audio exports
  cover every audio choice, direct qaac/remux and one-frame PCM. Full-vs-trimmed audible WAV
  samples match exactly at 30 and 30000/1001 fps, retaining upstream clip volume/fades.
  Runtime range guard and trimmed qaac/two-pass failure/cancellation verify temp cleanup.
  Latest validation: clean build and 134 export-focused tests pass (~9 s); no UI automation
  or full UI regression suite run (user handles UI review).
- `AudioExportTests`: 37 core/real-export cases (no UI automation), covering format/encoder
  mapping, no video options/validation on AudioOnly, direct qaac vs extras-only remux,
  MP3/FLAC/PCM video container policy, supported rates/depth, old/new settings round-trip,
  ten standalone exports checked for no video/audio codec/rate/channels/metadata/PCM depth,
  five video exports with the new audio encoders, audible WAV sample checks for placement,
  clip volume/fades/silence, and qaac failure/cancellation-after-extraction cleanup.
  Audio-only checkpoint: clean build and 83 export-focused tests passed (~5 s). Full suite/UI
  regression tests were not rerun for audio-only; user requested to handle UI review.
- `Vp9TwoPassTests`: 25 cases covering audio-free/null first pass, no custom arguments or
  selected speed on pass 1, shared/unique logs and exact cleanup, all audio pipelines,
  non-VP9/single-pass guards, collapsed checkbox width/state and Simple preference preservation,
  eight real two-pass exports (AAC/FDK/qaac/Opus/Vorbis/MP3/FLAC/PCM) checked for 12 decoded frames/audio/title,
  and real pass-2 failure/cancellation-between-passes with log cleanup. Physical UI left to user.
- `ExportCompletenessTests`: 52 cases covering encoder-specific arguments, container policy,
  quoted/custom options and reserved-option refusals, whole-list cache/same-size replacement
  invalidation, STA dialog switching/unavailable choices/Simple preference preservation,
  encoder-specific hint anchors/boundaries and live slider updates, two-column layout/order,
  selected-audio-only numeric box enabling, and 13 short real exports with the resolved ffmpeg build (five video encoders, MP4/MKV,
  AAC/FDK/Opus/Vorbis, 44.1→48 kHz Opus resampling). ffprobe checks codecs/container, audio
  rate, dimensions, duration and exact decoded video-frame counts. No drags.
- `ExportTests`: plan arguments, progress parsing, real qaac/native-AAC/FDK exports verified with
  ffprobe, failing-script error log.
- `WaveformTests`: PCM peak bucketing and silence detection, `-f avisynth` arg formatting for
  scripts vs ordinary media, audio resolution (has-audio, replacements, recursive group checks),
  and real extraction on media + collapsed group subscripts with bundled ffmpeg.
- Runtime tests return early (pass) when media/tools are missing. Never use `examples/*.avs`
  (their media is unavailable). Test media (gitignored, `vids/`):
  `essendon-simulated-kiosk.mp4` (1080p 29.94, AAC), `noaudio-low-res-clip.mp4` (640x424, no
  audio), `fraps1440p.avi` (yuvj420p, PCM 192 kHz), `noaudio.mkv` (VFR, 49 min),
  `variableFPS-withAud.mkv` (scrcpy VFR, opus delayed 0.195 s), `heart.png`,
  `heart-transparency.png`, `audio-only.m4a`, `mono.wav` (48 kHz mono).

## Conventions and gotchas

- Frames everywhere (project fps); in/out inclusive; `Trim(in, length=n)` — never `Trim(a, b)`
  with a computed b, since `Trim(x, 0)`/`length=0` mean "to the end".
- `Overlay` needs even dimensions on 4:2:0/4:2:2 (else "planar frame wasn't mod2"); pass
  `use444=true` for odd sizes. `ShowAlpha` needs RGB32/RGB64/RGBA/YUVA. `ColorKeyMask` needs
  `ResetMask()` first. Masks should be full-range (Y8 from `ImageSource`, or
  `ColorYUV(levels="TV->PC")`); `color=` gives TV range.
- `Trim` past the end clamps instead of erroring — hold the last frame with `Loop(-1, last,
  last)` when a source runs out mid-item.
- Custom item code is wrapped in a generated function because an AviSynth function's `last`
  starts undefined: the wrapper sets it from the clip parameter. User code is emitted verbatim
  (its `return` stays local); don't try to run it inline at script scope. `AddAlphaPlane(0.5)`
  is a **raw sample value** in AviSynth+ 3.7.4 (use 128 for half opacity on 8-bit), which matters
  when writing examples/tests, not for generated mask packing (`AddAlphaPlane(maskclip)`).
- Text with custom code uses two Subtitle renders (colour picture + white coverage mask) on an
  isolated RGB32 canvas. `Subtitle` preserves alpha in 3.7.4, so the coverage mask must be built
  explicitly; arbitrary filters may still discard/overwrite alpha (user responsibility).
  The canvas is now anchor-centred and rotation-padded, not project-sized: custom code that relied
  on screen coordinates or project dimensions must be adjusted. Large blurs/zooms/translations
  can need extra transparent padding beyond the rotation safety margin.
- All user text and paths go through `Quote`/`QuoteAny`; comments through `Comment`.
- Group functions must take every media clip they use as `clip` parameters (top-level variables
  are invisible inside functions, and globals would leak into scripts that `Import()` the file);
  nested groups pass their parent's parameters through. Never drop a group because its content
  became empty — emit a problem instead.
- Group messages take their names from `Project.ClipName`/`GroupLabel`; never print a group id,
  an overlay's internal id or `group.Name`.
- XAML: elements inside a `UserControl`'s content cannot be named from the host window (MC3093),
  so host-specific bars live outside `PreviewPanel`. `TabControl` only realises the selected
  tab's content (matters for UI automation).
- AvsPmod and VirtualDub2 sources in the repo folder are GPL reference only — never copy code.
- Manual UI automation is driven from outside the repo (`tests/ui/drag.ps1` for drags); named
  elements (`x:Name`) and the timeline automation peers exist for it.
