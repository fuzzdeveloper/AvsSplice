# AvsSplice – implementation overview

How the code is put together today. For goals, the agreed design, milestones and
progress, see [`design.md`](design.md). Keep both files current when changing things.

## Build, run, test

- .NET 10 SDK (10.0.404), C# + WPF, Windows x64 only. No Visual Studio; use the CLI:
  - `dotnet build AvsSplice.slnx -nologo -v q` (build the **solution**: building
    `src/AvsSplice.App` alone writes to `bin\Debug` while the app runs from
    `bin\x64\Debug`, leaving a stale DLL).
  - `dotnet test -nologo` (optionally `--filter "FullyQualifiedName~Name"`).
  - Set `DOTNET_CLI_TELEMETRY_OPTOUT=1`.
- Installer: `build-installer.bat <version>` (e.g. `build-installer.bat 0.1`; 1–4
  numeric dotted components). Needs Inno Setup 7 (or 6.5+). It publishes the app
  self-contained x64 Release, overlays any `installer-extras\` content recursively,
  and writes `artifacts\installer\AvsSplice-<version>-setup.exe`. The version also
  sets the app's assembly/file version. `artifacts\` is gitignored; the installer
  output is not code-signed.
- App: `src\AvsSplice.App\bin\x64\Debug\net10.0-windows\AvsSplice.App.exe [file.avsproj | media file]`.
  A project argument opens the project; a media argument (including `.avs`) imports it.
  A running app locks its DLLs (build "errors" MSB3026). Close it first or
  `taskkill //F //IM AvsSplice.App.exe //IM AvsSplice.Host.exe`.
- Optional alternate source plugin: L-SMASH Works 1310 x64, locally built against
  FFmpeg n9.1 shared libraries (`C:\Users\Fuzz\bin\lsmash\x64\LSMASHSource.dll`).
  Keep avcodec-63, avformat-63, avutil-61, swresample-7 and swscale-10 DLLs beside it.
  Advanced project settings chooses FFMS2 or **L-SMASH** directly below Frame rate;
  Simple hides/preserves the value. New-project defaults in both modes use L-SMASH
  if FFMS2 is not found but L-SMASH is; saved choices are not overwritten.
- Runtime dependencies: AviSynth+ 3.7.4 x64 (`C:\Windows\System32\AviSynth.dll`,
  C API interface 11), FFMS2 (`C:\Users\Fuzz\bin\ffms\x64\ffms2.dll`), ffprobe/ffmpeg,
  optional qaac (all in `C:\Users\Fuzz\bin`). Tool paths: File → Options, else app dir, else PATH.
- `StartupRequirements.Check` shows one non-fatal startup warning for unavailable
  AviSynth+ x64, FFmpeg, FFprobe and/or both source plugins. AviSynth is checked with
  `ScriptEnvironment` (same loader/interface as preview, no script evaluation); tools
  and source DLLs use normal discovery, not capability/decode tests. qaac is optional.
  The dialog lists all missing items, points to File → Options, and allows continuing.
- Errors are logged to `%APPDATA%\AvsSplice\error.log`; settings in `%APPDATA%\AvsSplice\settings.json`.
  `AppSettings.Load` only reads `%APPDATA%\AvsSplice\settings.json` (no migration from the
  pre-rename `%APPDATA%\AvsEditor` folder; the app was never released).
- `installer/AvsSplice.iss`: Inno Setup per-user installer. Installs to
  `%LOCALAPPDATA%\Programs\AvsSplice` with `PrivilegesRequired=lowest`, creates
  Start Menu and desktop shortcuts (desktop optional via the normal task checkbox),
  and registers `.avsproj` as an available handler (`OpenWithProgids` plus
  `RegisteredApplications`/`Capabilities`) without forcing the default, because
  Windows 10/11 handles `UserChoice` itself. The app already accepts a project path
  as its first argument. Any files in `installer-extras\` are copied into the
  publish staging folder before compiling the installer, so `tools\ffmpeg\...` and
  nested plugin folders end up beside the exe; missing/empty means no extras.

## Projects

```
AvsSplice.slnx
├─ src/AvsSplice.Avs          P/Invoke wrapper of the AviSynth C API (no UI)
├─ src/AvsSplice.FrameServer  pipe + shared-memory protocol and client
├─ src/AvsSplice.Host         console exe: evaluates scripts out of process
├─ src/AvsSplice.Core         model, JSON file, probing, edits/undo, script generator, export
├─ src/AvsSplice.App          WPF UI (references Core, FrameServer, Host, and Avs for text bounds)
└─ tests/AvsSplice.Tests      xUnit: unit + runtime tests (AviSynth, FFMS2, ffmpeg)
```

### AvsSplice.Avs – AviSynth C API

- `Native/AvsNative.cs`: `LoadLibrary("AviSynth.dll")` + function pointers for the
  C API (`avs_create_script_environment`, `avs_invoke`, `avs_get_frame`, `avs_get_audio`, …).
  C API instead of C++ to avoid ABI issues.
- `ScriptEnvironment`: owns an environment; `Eval(text, workingDir)`, `ImportFile(path)`,
  `Invoke(filter, clip, named args)`. Not thread-safe (one thread per environment).
- `Clip`: `Info` (video/audio format), `CopyFrameBgra(n, dest, stride)` for RGB32
  frames, `GetAudio(start, count, bytes)`.

### AvsSplice.FrameServer + AvsSplice.Host – out-of-process preview

- The app starts `AvsSplice.Host.exe --pipe NAME`; a plugin crash kills only the host.
- `Protocol.cs`: length-prefixed messages over a named pipe; commands `Hello`, `Open`
  (path + preview matrix → `ScriptInfo`), `GetFrame`, `GetAudio`, `Close`, `Shutdown`.
  Frame (BGRA) and audio (float32 interleaved) data travel via a shared-memory section.
- Host `PreviewPipeline`: preview-only conversions (to 8-bit RGB32 with Rec709/601 by
  height, audio to float). The scripts themselves never contain preview conversions.
- `FrameServerClient`: thread-safe, serialised requests; `ScriptErrorException`
  (script error, host OK) vs `HostCrashedException` (restart host). `Abort()` kills a
  host stuck in a long open (e.g. FFMS2 indexing).

### AvsSplice.Core

- `Model/`
  - `Project`: `Version` (=1), `Settings`, `Media[]`, `Timeline`, `Groups[]`,
    `FindMedia`/`FindGroup`, `AllTimelines()` (the project's plus every group's content),
    `NewId(prefix)` (unique across media, all timelines and group ids).
  - `ProjectSettings`: size, `Rational Fps`, `PixelType` (YV12/YV16/YV24/RGB32), audio
    rate/channels, default `FitMode` (Fit/Fill/Stretch), border colour, resizer,
    still-image length, `SourceLoader` (FFMS2 / LSMASHWorks; missing = FFMS2).
  - `MediaItem`: id, path, `Kind` (Video/Audio/Image), `MediaInfo` from ffprobe or the
    AviSynth host, measured `FrameCount`@`FrameCountFps`, `AudioReplacementId`. A video
    item with an `.avs` path is a script source (`IsScript`); no JSON format change.
    `FramesAt(fps)` = measured count if available else estimate.
  - `Timeline`: `Main` segments (`MediaId`, inclusive `In`/`Out` in **project frames of
    the normalized source**, `Fit?`, `TransitionOut` Cut/Dissolve/FadeThroughColor,
    `Label`, `Volume`, `Speed`, `Loops`, `Crop` (`CropRect`, source pixels)), `Texts`, `Audio`,
    `Overlays` (`OverlayItem`), global fade in/out + colour. A segment's nullable
    `EmptyColor` (RGB hex) identifies a generated empty clip; `IsEmpty` is derived.
    It has no media-bin entry, and its In/Out store duration for existing trim/split logic.
    `LayoutMain()` gives segment start frames (dissolves overlap). Segment `SourceLength` =
    Out - In + 1; `Length` = timeline frames = round-half-up(SourceLength / speed) × loops
    (what ChangeFPS produces); `SourceOffsetAt(k)` = floor(k × speed).
  - `Group`: `Id`, `Content: Timeline` (no name — see `Project.GroupLabel`); a group clip is a `Segment` with
    `GroupId != null` (`IsGroup`), no media, and `In`/`Out` acting as an output trim
    window into the content length. Groups are one occurrence each (not reusable assets);
    the project JSON stores their definitions, and they can nest arbitrarily.
    `Project.ClipName(segment)` is the one place a main-track clip becomes a user-facing
    name (label, else file name, else "Empty clip"/"Group"); `Project.GroupLabel(group)` is
    the label of a labelled clip that references the group (else "Group"). Groups carry no
    name of their own: a group clip's `Label` is the name, because copy/paste will duplicate
    a group rather than share it.
  - `OverlayItem` (`Model/Overlay.cs`): `Kind` Media/Box/Blur, `MediaId`, `In`, `Start`,
    `Length`, `Lane` (stacking order, lane 0 first), `X`/`Y`, optional `Width`/`Height`
    stretch, `BoxColor`, `BlurStrength`, `Opacity`, `FadeIn`/`FadeOut`, `Mode` (blend/add/subtract/
    multiply/darken/lighten), `Mask` (None/Alpha/ColorKey/MaskClip), `KeyColor`,
    `KeyTolerance`, `MaskMediaId`, `Label`.
  - `TextItem`: text, `Start`/`Length` (timeline frames), `Lane`, font/size/colour/halo
    (null = none)/bold/italic, numpad `Align`, optional `X`/`Y`, `FadeIn`/`FadeOut`.
  - `AudioClip`: `MediaId`, `Start` (timeline frame), `In`/`Out` (source frames), `Lane`,
    `Volume`, `FadeIn`/`FadeOut`, `MainVolume` (main-track audio level while it plays:
    1 unchanged, 0.2 ducked, 0 replaced, >1 boosted), `Label`.
  - `Rational`: fps as num/den; `default` (0/0) = unknown (images, VFR).
- `ProjectFile`: `.avsproj` = camelCase JSON with string enums, including `groups` with
  each group's nested timeline; media paths stored relative to the project when on the same
  drive (≤ 2 levels up); atomic save (`.tmp` + move); rejects newer `Version`.
  `Deserialize` also migrates older files: a legacy `groups[].name` is copied into the
  `Label` of the clip that references that group when the label is empty, then ignored.
- `Media/MediaProber`: runs `ffprobe -print_format json`; `Parse` (public for tests),
  `GuessKind`; detects VFR, full range (`pc`/`yuvj*`), alpha, bit depth; skips attached pictures.
- `Edits`: model operations used by the UI and tests. Every timeline-targeted helper takes
  an optional `Timeline?` (defaults to the project timeline), so the same code edits group
  content: `HitTest`, `AddSegment`, `AddEmptyClip` (black, default still-image duration;
  insertion index or append), `SetEmptyClipLength` (positive frames, no media bound),
  `CanSplitAt`/`SplitAt` (not looped segments or group clips; sped segments split at the
  shown source frame), `Move`, `AddText`/`AddAudio` (first free lane; audio drops search
  from the dropped lane), `AddOverlay`/`AddBox`/`AddBlur` (first free overlay lane;
  alpha-capable media default to the alpha mask), overlay/audio trim helpers,
  `ApplySettings` (rescales **all** frame values when fps changes; recursive two-pass
  through groups) and `MatchMedia`. Changing `SourceLoader` invalidates ordinary-video frame
  counts, leaving script/image metadata and timeline ranges intact.
  `RemoveMedia` also reaches group content and audio-replacement refs. Groups are **not**
  dropped when their video lane becomes empty: the group clip and its In/Out stay, generation
  reports an error, and the user can open it and add a replacement. `PruneGroups` removes only
  unreachable definitions; `DeleteSegment` removes a clip and prunes (deleting the group clip
  itself removes its definition).
  Group operations: `PlanGroup` validates a contiguous video run, rejects items entirely
  outside it, and returns warnings for head/tail trims; `ApplyGroup` moves the selection into
  a new `Group` (rebases overlays/text/audio, trims tails to the run, moves the last
  transition onto the group clip, output window `In=0`/`Out=length-1`); `GroupContentLength`,
  `CanUngroup`/`Ungroup`.
  `UndoHistory` stores whole-project JSON snapshots, 200 deep, coalescing same-key edits within
  1.5 s. Each entry also records the timeline context (`""` = project, otherwise a group-id
  path) and an `UndoView` (playhead, pixels/frame, scroll); `UndoWithContext`/`RedoWithContext`
  return `UndoStep` so the app switches to where the edit happened. The simple `Undo`/`Redo`
  wrappers remain for tests.
- `Generation/AvsSyntax`: `Quote` (triple quotes if text has `"`), `QuoteAny`
  (`Chr(34)` concatenation, any text), `Color` (`$RRGGBB`), `Float`, `Comment`.
- `Generation/ScriptGenerator`: `Generate(project)` → `GeneratedScript { Text, Errors,
  Warnings, FrameCount }`; `GenerateMediaPreview(project, media, fit)` for the source
  viewer; `GenerateGroup(project, group)` for previewing one group only (its nested groups
  and media, no parent timeline). Errors/warnings are `ScriptProblem { IsError, Kind
  (Video/Overlay/Text/Audio/Project), Group, Variable, Text }` (`ScriptProblem.cs`): `Text`
  is a plain sentence used by the timeline bar, `Group` names the containing group (the app
  shows `In group "X": …`), and `Describe()` prefixes `group "X" ›` and the script variable
  (`"o3: …"`) for the Script tab. Overlay variables are
  `o<position in the overlay list + 1>` (also used for `p`/`m`), audio clips
  `a<position in the emitted list + 1>`, text items `t<…>`, so a message can name the same
  variable the script uses even for an item that isn't drawn.
  For a full project, `CollectGroups` walks groups innermost first; `EmitScript` emits one
  `function groupN(...)` before the top-level body. Functions are named from the group id
  (`g3` → `group3`) and take every media clip used anywhere in their subtree as untyped
  `clip` parameters (top-level AviSynth variables are not visible inside functions, and
  globals would leak into scripts that `Import()` the output). Calls are therefore
  `group3(m4, ov_m1)`; nested groups pass their parent's parameters through. A group clip
  emits `groupN(...).Trim(In, length=…)` followed by the normal speed/loop/volume suffixes.
  Empty/missing groups are errors (no preview); an empty group's clip and In/Out stay
  editable so it can be repaired. Emitted order:
  1. header comment, `LoadPlugin` for the selected file decoder (FFMS2 or L-SMASH);
     `GeneratorOptions.Ffms2Path` / `LsmashPath` come from app tool discovery. One scoped
     `Import(path, utf8=true)` per used `.avs` source. The helper keeps child local
     variables out of the parent scope (functions, globals and plugins are still shared);
     `Import` evaluates relative paths in the child script's directory.
  2. one variable per (media, fit, crop) on the main track (`m1`, `m1_fill`, `m1_crop`): `FFVideoSource(path,
     fpsnum, fpsden)` or `LWLibavVideoSource(path, fpsnum, fpsden)` (converts fps/VFR
     by timestamp) or `ImageSource(..., pixel_type="RGB32")
     .AssumeFPS`, or the imported clip with `ChangeFPS` (also used for script overlays);
     `ConvertBits(8)` for >8-bit; `ColorYUV(levels="PC->TV")` for known full-range files;
     `Crop(l, t, -r, -b)` (rounded to the chroma subsampling);
     fit (AddBorders / resize-with-crop / stretch); `ConvertTo{PixelType}` (Rec709 if
     height ≥ 720 else Rec601 when RGB is involved); audio selected `FFAudioSource` /
     `LWLibavAudioSource` →
     `ConvertAudioToFloat` → `ResampleAudio` → channel fix (`ConvertToMono` /
     `MergeChannels` / stereo downmix / `GetChannel` / silent padding) → `AudioDub`; replacement audio
     replaces the source's audio; silence (`BlankClip`) when there is none;
  3. audio-track media: `mN_a = FFAudioSource(...)` / `LWLibavAudioSource(...)`
     (L-SMASH video audio adds `av_sync=true`) or the imported clip's own audio,
     normalized the same way (also used for main-track script audio and replacements).
     For six channels into stereo, `AvsSpliceDownmix51` checks the decoded speaker
     mask (`0x3F` back or `0x60F` side). The centre and respective surround each
     contribute at −3 dB relative to their front, with fixed headroom and no LFE.
     Unknown/other masks keep the first two channels as before; no speaker order is
     guessed. For `.avs` inputs, query the mask on the original clip (`KillVideo`
     clears it in AviSynth+ 3.7.4);
  4. overlay media (`ov_<id>` pictures, `ovm_<id>` masks): loaded at **native** size in
     their own format (images `ImageSource(pixel_type="RGB32")` / `"Y8"` for masks;
     video selected `FFVideoSource` / `LWLibavVideoSource` + `ConvertToY()` + `ColorYUV(levels="TV->PC")` for masks);
  5. empty segments use `BlankClip` with explicit project size, pixel type, rational
     FPS, silent float audio and `EmptyColor` (no source loading). Regular segments
     use `sN = mX.Trim(in, length=n)` + speed `.AssumeFPS(fps×speed, sync_audio=true)
     .ChangeFPS(fps).ResampleAudio(rate).Trim(0, length=m)` + `.Loop(n)` + `.Amplify(vol)`, joined with `Dissolve`,
     `FadeOut0/FadeIn0(color)` or `++` (empty main track → `BlankClip` base sized to
     text/audio/overlays);
  6. main-audio levels: `d = last` then spliced `d.Trim(..).Amplify(level)` pieces;
  7. audio clips: `AudioDub(BlankClip(last, length=in+n), mN_a).Trim(in, length=n)`,
     Amplify/fades, padded with `BlankClip(last)` to full length, `MixAudio(last, a, 1, 1)`;
  8. overlays, in lane order: `pN` = the picture (trimmed, optionally stretched,
     `Loop`-held when the media runs out), `mN` = the mask (`ShowAlpha`/`ColorKeyMask`/
     mask clip/white `BlankClip`, faded with `FadeIn0`/`FadeOut0`), then
     `oN = Overlay(last.Trim(s, length=n), pN, x=, y=, mask=, opacity=, mode=, use444=true)`
     and `last = last.Trim(0, length=s) ++ oN ++ last.Trim(e+1, …)`; blur boxes use
     `pN = oN.BilinearResize(w×2/strength, …, x, y, w, h).Blur(1.0).BilinearResize(w, h)`;
  9. text: `last.Subtitle(...)`; with fades `Animate(..., "Merge", t, 0.0, t, 1.0)`;
  10. global `FadeIn0`/`FadeOut0`; `return last`.
- `Export/ExportPlan` + `ExportRunner`: the `encode64.bat` pipeline as process steps
  (ffmpeg → float WAV, qaac `-q2 -V<n>`, ffmpeg libx264 preset/tune/CRF + copy AAC,
  `-movflags +faststart`; or single-step native AAC at a fixed bitrate, or
  `libfdk_aac` VBR 1–5). Script input forces `-f avisynth` (newer ffmpeg builds do
  not reliably auto-detect `.avs`). Progress from `-progress pipe:1` (`out_time_us`),
  weighted per step; cancel kills the process tree; failures throw
  `ExportFailedException` with the log tail.
- `Export/FfmpegEncoders`: cached `ffmpeg -encoders` query (per path + file size,
  so an updated ffmpeg.exe is re-checked), so Export can offer FDK only when the
  selected ffmpeg build includes `libfdk_aac`.

### AvsSplice.App (WPF)

- `App.xaml.cs`: error logging, `DispatcherUnhandledException` → message box.
- `Assets/Icons/AvsSplice.ico`: embedded as the executable icon via `ApplicationIcon`
  and as a WPF resource for `MainWindow.Icon`. It includes 16–256 px frames; the 16,
  20 and 24 px frames use `AvsSplice-small.svg`. `AvsSpliceProject.ico` is an optional
  `.avsproj` icon for future packaging/association, not registered by the app.
  To regenerate the checked-in ICOs from their SVGs, install `resvg-py==0.5.0` and
  run `python src/AvsSplice.App/Assets/Icons/build_icons.py`. No Python dependency
  is required to build or run the app.
- `AppSettings` (JSON in %APPDATA%): tool paths, last export settings, last Advanced
  source-loader choice (seeds new projects while its plugin is available), optional
  `bool? SimpleMode` (null/missing triggers the first-run mode choice), misc. `Tools`
  resolves ffprobe/ffmpeg/qaac (setting → app dir → PATH; qaac64/qaac) and file-source plugins, which are
  additionally searched in AviSynth+'s plugin folders, after the app dir but **before** PATH:
  `Tools.PluginSearchDirs` = app dir + `AvsPluginDirs()` (registry `HKLM\SOFTWARE\Avisynth`,
  x64 view: `plugindir2_5` → `plugins64`, `plugindir+` → `plugins64+`, then `<install>\plugins64`,
  `<install>\plugins64+`, then `%ProgramFiles(x86)%\AviSynth+\plugins64(+)` as a fallback) + PATH; each dir
  is probed for `ffms2.dll`, `ffms\x64\ffms2.dll`, `ffms2\x64\ffms2.dll`.
  **Last resort** for both exes and plugins is `<app dir>\tools`, searched recursively
  (`Tools.FindInBundledTools`, match by file name only) for a distribution that bundles
  everything; it is checked after all other candidates. `AviSynth.dll` itself is never looked
  up explicitly (not even in `tools`): it comes from the normal P/Invoke DLL search
  (System32 on a standard install, else app dir/PATH).
  L-SMASH uses the same lookup order with `LSMASHSource.dll` and
  `lsmash\x64\LSMASHSource.dll` candidates, so PATH-DIR\lsmash\x64 is supported.
  `AppSettings.LsmashPath` is the explicit override shown in Options.
  `Tools.DefaultProjectSettings` applies the detected decoder default to startup,
  File → New and failed-open fallback projects; never to saved projects.
  Encoder availability (FDK) is checked per ffmpeg path in `Core.Export.FfmpegEncoders`.
- `Themes/MainWindowDark.xaml`: always-dark palette and control templates, merged
  into **MainWindow.Resources only** (not App.Resources); dialogs/file pickers stay
  unchanged. Covers menus/context menus, inputs, buttons/toggles, tabs, checkboxes,
  lists, group boxes, tooltips, scrollbars and horizontal preview sliders. Templates
  retain WPF control parts/behaviour and provide hover, focus, selection and disabled
  states. All three `GridSplitter`s use `DarkButton` normally and the dedicated
  neutral-grey `DarkSplitterHover` (`#555555`) on hover, not `DarkAccent`.
  The `GroupBox` template recreates the stock group title: the frame starts
  7 px down and the header is a DarkBackground patch over its top line (the patch
  matches the window background; group boxes only appear in the main window). Centre
  tabs have rounded top corners; the active tab overlaps the
  content border by 1 px (TabPanel ZIndex=1) to join the panel. Tab headers have no
  bottom border: inactive tabs use the panel's single top border as their baseline. SemiBold applies only to the header presenter, avoiding font inheritance
  into tab content. Keyed inspector/bar styles inherit the dark implicit styles. Read-only
  inspector values use DarkButton rather than the editable DarkInput background.
  PreviewPanel transport buttons use DynamicResource TransportButton from the window:
  its local StaticResource lookup runs before attachment and would find the light
  framework Button style instead. MainWindow.Project uses DarkError/DarkAccent for
  media-bin status colours; Script tab secondary/warning text uses the shared palette.
  The timeline toolbar shows only the first script problem (`Errors` before `Warnings`) on
  the same centred line as the segment/frame count: one `TextBlock` (`TimelineInfo`) with a
  grey info `Run` and an orange `TimelineWarningRun`, using `Text` only (no variable). It is
  clipped (`ClipToBounds`) rather than ellipsized: WPF draws the trimming ellipsis in the
  TextBlock's own foreground, so it came out grey after orange text (user spotted it). No
  "n more" hint – further problems appear as the first is fixed.
- `MainWindow` is split into partial files:
  - `MainWindow.xaml(.cs)`: layout (menus; media bin left; centre tabs **Preview / Script / Source**;
    inspector right; timeline bottom), timeline regeneration to `%TEMP%\AvsSplice\<pid>\timeline.avs`
    with a 250 ms debounce, keyboard shortcuts. Preview always shows the current timeline
    (the project or the open group); Source appears when an available media file is selected
    in the bin (double-clicking a normal segment selects its media and opens Source for
    in/out editing; a group clip opens the group). The two tabs share one
    `PreviewPanel`/frame server and remember their positions separately. Audio-only Source
    uses a small blank clip timed from the decoded audio sample count, with normal transport
    and no video in/out controls. Script shows generated code. While a group is open, a
    breadcrumb bar (Project ▸ … ▸ current group) and Close-group button appear above the
    timeline, and Preview/Script use the group's content. Keyboard: Ctrl+G / Ctrl+Shift+G
    group/ungroup, Ctrl+J focuses the preview frame box; Escape cancels multi-select, then
    closes an open group (not while a TextBox has focus, the Script tab is active, or a
    preview drag is running). An empty generated timeline shows the first generator error in
    the preview placeholder.
  - `MainWindow.Project.cs`: New/Open/Save (also writes `<name>.avs` next to the
    `.avsproj`), import, media bin (mutable `MediaRow`s with property-change updates;
    rows are only rebuilt when the media ids/order change, so edits no longer destroy the
    item under the mouse), source viewer (in/out marks, add / update segment),
    split/delete, undo/redo. All add/edit/delete paths target `CurrentTimeline` (the project
    timeline or the open group's content); group clips cannot be split and open the group
    instead; deleting a group clip asks first and removes its definition with it.
    Import uses ffprobe for regular media and `MediaMeasurer`
    for exact normalized counts. `.avs` files (drop or Ctrl+I) get their metadata from
    `MediaMeasurer` instead of ffprobe and must return video. When the FPS matches, the
    native count is exact; otherwise the normalized source is measured. Ctrl+O and
    the Recent menu only open projects. Direct self-import and saving generated scripts
    over imported inputs are blocked.
  - `MainWindow.Inspector.cs`: segment, group clip, overlay, text, audio clip, selection
    summary, project fades and media info panels; commits on Enter (Ctrl+Enter for the
    multiline text) / lost focus with
    coalesced undo checkpoints. Empty X/Y/outline boxes mean null. Item panels use paired
    fields directly in one four-column grid per inspector (no nested timing grids), with
    headings/summaries spanning columns: Position in project (Start/Length + common
    `ProjectRange` summary), then Source range (In/Out) for main-track segments, audio
    and video overlays only. A SemiBold Properties heading follows In/Out (or the
    project-range summary for text) and stays visible on static overlays. Main-track Start
    uses `CurrentTimeline.LayoutMain().Starts`; Start/Length are calculated. A group clip uses
    the same panel (`Segment N of M`) with a `GroupBlock` on top: `GroupStats` counts/content
    length plus Open/Ungroup, then the clip fields where `SegLabel` *is* the group's name;
    source/crop/scaling rows are hidden and In/Out are clamped to `GroupContentLength`.
    Picking a timeline item drops the media-bin highlight when the item does not use that
    media (`DropMediaHighlightForTimelinePick`), so Media info describes what is selected;
    `UpdateSourceTab` falls back to `_sourceMedia` so the Source tab never closes for it. While multi-select is active the
    inspector shows a selection summary instead of item panels. The project fades panel is
    retargeted to `CurrentTimeline` and headed `Group "X" (fades)` inside a group.
    Audio/overlay Out is calculated;
    editable audio Length uses `Edits.SetAudioLength` without changing Start/In. Static
    overlay source heading, labels and fields are collapsed individually; Auto rows remove
    their space. Calculated fields are read-only, shaded, skipped by Tab and always
    refreshed by `SetBox`, even when focused. Invalid/unchanged values being left by
    focus loss refresh in place without `Keyboard.ClearFocus`, so the first click into
    the next inspector field is not swallowed; Enter/Escape still force-refresh and
    clear focus. In `MainWindow.xaml`, the shared
    `InspectorLabel` style adds a left margin when `Grid.Column=2`; overlay Opacity
    spans columns 1–3. The overlay-kind description and all item-inspector action buttons
    (Delete / Edit in source viewer) are removed. Project → Settings… is the only remaining
    project-level push button; the Group panel has Open/Ungroup, and text Bold/Italic
    checkboxes remain. Empty main-track clips
    make `SegLength` editable and show `SegEmptyColor`, hiding source range, speed/loop,
    crop/scaling and audio fields in `SegmentFields`. Label and transitions remain.
  - `MainWindow.Project.cs` also has: audio-only import, "Replace audio with" bin
    submenu, `AddEmptyClip` (E; after selected video segment or at end; switches to
    Preview), `AddAudioClip`, `AddOverlay` (+`CentreOverlay`), `AddBox`, `AddBlur`, `AddText`,
    the "Add ▾" timeline-bar menu (`OnAddButtonClick`/`OnAddMenuOpened`),
    delete of any selected timeline item.
  - `MainWindow.Theme.cs`: requests a dark native title bar via DwmSetWindowAttribute
    (DWMWA_USE_IMMERSIVE_DARK_MODE) on source initialization; unsupported Windows
    versions can retain their native caption. Only affects the main window.
  - `MainWindow.Groups.cs`: open-group stack (`GroupLevel` saves the parent playhead, zoom and
    scroll; `_savedViews` caches each timeline's last view), `CurrentTimeline`,
    `OpenGroup`/`CloseGroup`/`CloseToLevel`/`SetGroupPath`, `RebuildBreadcrumb`,
    `SetGroupPath` for rebuilding the open stack after undo/redo, multi-select state
    (`SetMultiSelect`, `GroupCommand`, `GroupSelection`) and `Ungroup`. The Group button is a
    two-step toggle: first press clears
    the selection and enters multi-select, second press groups or cancels; lasso/click/Ctrl+click
    feed it. Grouping plans/checks/warns before applying one undo step.
  - `MainWindow.Export.cs`: builds the timeline's `ExportSource` and shows `ExportDialog`.
  - `MainWindow.SimpleMode.cs`: first-run `ModeChoiceDialog`, persisted View checkbox,
    UI visibility and mode switching. Focus moves to the timeline before units change,
    committing pending edits with the old units. Hides overlay actions/inspector,
    Script/F3 and segment Speed/Loop/Crop; no project mutation. Group button/menu entries and
    group-inspector Open/Ungroup are hidden too; entering Simple mode forces multi-select off,
    and returning to Advanced re-enables the group controls. Timeline's `ShowOverlays`
    removes overlay rows, drawing, hit testing and keyboard selection while retaining
    output/scroll extents from the full model. No special out-of-range overlay handling.
    `MainWindow.xaml.cs` guards hidden shortcuts and provides mode-aware Help (F1).
- `TimingInput`: invariant-culture UI-only seconds/frame formatting/parsing, finite and
  overflow validation, and unchanged-display preservation at high FPS. Inspector
  `SetTimingBox` converts all timing TextBoxes, including calculated/read-only fields;
  `_displayedTiming` retains the
  last displayed frame value so focusing/leaving a rounded field cannot lose frames.
  In/Out/Start/Length, transition length and fades use this path, not pixels or counts.
  Timing tooltips are unit-neutral in both modes. Range summaries and media details are
  untouched. `AssemblyInfo.cs` grants test access to internal app types.
- `Controls/ColorHexBox`: TextBox subclass preserving existing named fields and text
  editing/automation, with `PART_PickerButton` in its template and a read-only swatch
  brush DP updated as hex changes. `MainWindow.Resources.ColorInspectorBox` inherits
  `InspectorBox` and places the 24 px wide, vertically stretched button beside `PART_ContentHost`, within the
  original grid cell. Colour fields have a user-tuned MinWidth of 76 px; the inspector
  defaults to 310 px wide to accommodate them. Overlay mask-source label is Clip;
  Tolerance is unchanged. Applied to all seven hex colour fields, including optional text
  outline. `HookInspector` commits `ColorChosen` immediately; the text-key handler
  ignores events from the nested button so Enter/Space can activate it.
- `Dialogs/NativeColorDialog`: P/Invoke of Windows `ChooseColorW` (expanded, owner-modal),
  pinned 16-entry custom-colour array retained for the app session, RGB↔COLORREF channel
  conversion, and Cancel/error handling. No WinForms/third-party dependency; native
  dialog keeps system styling. Accept writes uppercase six-digit hex; optional outline
  is still disabled by clearing its field manually.
- `Controls/PreviewPanel`: wraps `PreviewEngine` + transport (play, step, frame box,
  scrubber with in/out marks, volume, zoom). Also `Timecode.Format`. The picture has a
  `SelectionCanvas` inside the scroll content: `SetDragTarget(PreviewDragTarget?)` draws
  the selected overlay/text box and handles move drags (Shift axis lock, Escape cancel),
  raising `DragCompleted(x, y)` only on mouse-up. Geometry is in project pixels and is
  transformed through the displayed picture rect, so it follows fit/100% zoom,
  letterboxing and scrolling; items outside the frame/letterbox are clipped.
- `Preview/TextBoundsMeasurer`: evaluates a one-frame `BlankClip(...).Subtitle(...)` in
  the app process to measure the actual text/outline pixels, cached per text/style/position
  (max 64 entries). It also exposes `DefaultAnchor` (left 8 / centre W/2 / right W-8;
  top 0 / middle H/2 / bottom H-2), which reproduces AviSynth's omitted-X/Y positions.
  Any measurement failure falls back to the anchor-only selection. `MainWindow` uses it
  to build `PreviewDragTarget` and applies a single checkpoint on drag completion.
- Audio trimming: `Edits.TrimPinnedIn` is shared by audio and overlay edge drags;
  it always enforces the available source length (no exception for old overlong items).
  `AudioMaxLength` provides the source remaining after `In`; `SetAudioIn` preserves length
  unless the source runs out, clamping to current `Out` like a segment and rejecting
  negatives. FPS rescaling also corrects audio source bounds. Inspector commits force the
  committed field to display its canonical value even when focused. Project settings move
  both logical focus (`FocusManager.SetFocusedElement`) and keyboard focus to the timeline
  before opening the dialog and again before applying new-rate values, allowing all inspector
  fields to refresh. The user verified this version works; whether `Keyboard.ClearFocus`
  alone was sufficient is unconfirmed because the earlier check may have used a stale build.
- Overlay in points: `In` is source frames, only the inspector changes it (timeline drags
  never do); `Edits.OverlayHasSource` / `OverlayMaxLength` / `SetOverlayIn` hold the rules
  (clamp to the last frame, shorten the length only when it would over-run, leave it alone
  when `In` goes down). Drags clamp to `OverlayMaxLength` and keep the current value as a
  floor so an already-too-long item doesn't jump.
- `Controls/TimelineView`: custom-drawn `FrameworkElement`: header gutter, ruler, main
  track (segments, dissolve/fade wedges, global fades; wedges are clipped to the item
  rect, no outline, so no white line spills past a clip edge; the video lane draws in three
  passes – fills, then wedges, then labels, so a fade never covers a segment label),
  overlay lanes, text lanes, audio
  lanes (each group = used lanes, min 1; dragging below the last lane adds one only if the
  item's lane keeps other items; height follows), playhead. Row order top to bottom:
  video, overlays, text, audio. Segment fills come from `SegmentBrush`: a stable colour per
  media id, hue = `id-number × 137.508°` (golden angle) plus hash-derived saturation/value
  (a polynomial hash of `m1`/`m2`/… gave adjacent hues, so all videos looked one blue);
  images are lighter/less saturated, empty colour clips use a neutral grey bar. Group clips
  use `▣ name`, content counts, a content/trim line and the colour of the first real video
  inside them (recursing nested groups; teal fallback when empty). Selection
  `TimelineSel(Kind, Index)`; `HitItem` → item +
  edge. The view edits `Context` (project or an open group's timeline); all layouts, hit
  tests and drags use it, and `PixelsPerFrame` is readable/settable so opening/closing groups
  restores zoom. Multi-select mode (fed by Group) disables trims/moves, draws a lasso,
  toggles one item on click/Ctrl+click, and raises `MultiSelectionChanged`.
  Double-clicking a group clip raises `ItemDoubleClicked` and opens it. Mouse-down
  hit-tests before focusing, so committing a focused inspector edit cannot move the
  timeline under the click; a second click only opens an item when it is
  the one the first click selected (debounced/different-item double-clicks select it
  normally). Drags: scrub, main-track right-edge trim (sped segments: source frames = timeline frames × speed;
  looped segments: right edge changes `Loops` in whole plays; group clips clamp to
  `GroupContentLength - 1`), segment reorder (insert marker; passes `Context` so a reorder
  inside a group never moves a parent item), overlay/text/audio
  move (frame + lane). Drop from media bin (`"AvsSplice.MediaId"`): main track →
  `MediaDropped(id, index)`, overlay lane → `OverlayDropped(id, lane, frame)`, audio lane
  → `AudioDropped(id, lane, frame)`. Ctrl+wheel zoom. No auto-fit mode: `FitAll` runs on
  "Zoom to fit" and project open (deferred via `_fitPending` until the control has a width);
  `Refresh` only zooms out (fits) when the content end grew past the view's right edge
  while the previous end was visible (`_lastContentEnd`). Shrinking never rescales.
  `SelectAdjacentItem(dir)` (Up/Down, from `MainWindow.OnPreviewKeyDown`) steps through all
  items in row order (segments, then overlay/text/audio lanes top-down, by start; starts at
  the segment under the playhead) and scrolls the item into view. Overlay/text/audio moves
  and right-edge trims are clamped to `MaxItemEnd` (the main track's last frame) through
  `Edits.TrimPinnedIn(..., maxEnd)`; an item that is already past the end (inspector edits
  are not clamped) can only be dragged back in, never further out. With no main track there
  is no limit (the items define the length). The video lane is never clamped. Main-track segments
  now only expose right-edge trimming (Out, or loop count for looped segments);
  left-edge trimming is disabled in hit testing and guarded in the trim handler.
  In points remain inspector-editable. Other lane edge controls are unchanged.
- `Preview/PreviewEngine`: open on a background thread (kills a stuck host), scrubbing =
  latest request wins, playback = decode-ahead queue (6 frames) presented against
  the audio clock (`AudioOutput`, WASAPI shared mode via NAudio) or a stopwatch when
  silent. The UI polls `TakeFrameToShow` from `CompositionTarget.Rendering`.
  Clock and audio start only when the first frame of a play is ready (slow far seeks).
  The WASAPI client is created once per audio format, on a background task after an
  open (`AttachAudio` / `StartPrepareAudio`; keyed by `_audioGen`, *not* the frame
  generation, so pressing play during setup doesn't throw it away). Pause keeps the
  device (`AudioOutput.Pause`) and resume just refills the buffer and restarts it
  (`Start`, with a `GetPosition` baseline for the clock) – `WasapiOut.Init` costs
  ~250–350 ms, so re-creating the output per `Play()` made every unpause wait. A
  format-matching device is rebound to the new script on re-open, and a silent script
  keeps it (paused).
  Scrubbing holds no queue: `RequestFrame` sets one latest-wins target and the worker
  has at most one fetch in flight (buffers pooled). The panel hands every shown frame
  back via `Presented`; the engine keeps the newest one in `_shown` (out of the pool)
  so `Play` re-tags it as the first frame instead of decoding it again, and
  `RequestFrame` for the frame already on screen returns without work. `Stop` clears
  the pending scrub target (a pause must not re-serve the last drag position) and the
  play worker skips fetching a frame that is already queued.
  Frames are tagged with a generation; `Play` must set `_playing` *before* bumping it
  (else a scrub frame gets the play generation and blocks the queue).
- `Preview/MediaMeasurer`: separate host used only to open a media-preview script and
  read its exact frame count (and trigger selected-loader indexing at import).
  Loader changes remeasure without clamping existing edit ranges. Reopen/undo/redo
  also remeasure missing counts without range changes. Requests use unique temporary
  scripts and IDs; results must still match media identity, FPS, loader and newest ID.
  Project settings/undo/redo reload the active Source preview as well as the timeline.
- `Dialogs/`: `ProjectSettingsDialog` (size presets, fps, pixel type, audio, Scaling/fit,
  Resizer dropdown, image length, match first clip). While "match first clip" is pending
  (`MainWindow._matchFirstClip`), the add commands are disabled and every `Add*`/
  `AddToTimeline` entry point calls `EnsureFormatDecided` (keyboard and drag-drop paths
  bypass menu enabling); imports stay unrestricted, and accepting Project settings settles
  the format. The resizer uses built-in filter
  names/default parameters, uses BilinearResize as default, and preserves unknown
  names from existing projects as additional selectable entries. Source loader is
  between Frame rate and Colour format, with the display label L-SMASH (JSON enum
  remains LSMASHWorks). The chooser is disabled when only one plugin is found and fixed
  to that plugin (the saved project value changes only when settings are opened and
  accepted); with neither found it stays disabled and keeps the saved value. Accepting
  Advanced New/Project settings also saves that loader as `AppSettings.SourceLoader`;
  `Tools.DefaultProjectSettings` uses it for new projects while its plugin is found,
  falling back to the machine default otherwise. Simple mode hides the row, preserves
  the project value and does not overwrite the app choice. In Simple mode, source
  loader/colour format/audio/Resizer/default content length rows collapse; OK preserves
  hidden settings (and rescales default duration from its original precision when
  FPS changes). `ModeChoiceDialog` explains the modes on first run. `OptionsDialog`
  (tool paths with auto-detected hints), `ExportDialog` (output, CRF slider, separate
  preset/tune rows with selection-dependent grey hints, native AAC / FDK AAC / qaac with
  unavailable choices disabled, progress/ETA, log, Play / Show in folder). Simple mode
  collapses tune/audio rows and uses no tune/native AAC, without probing optional
  encoders or replacing saved Advanced tune/audio preferences.

## Tests (`tests/AvsSplice.Tests`, 254 tests, ~7 s + build)

- `SourceLoaderTests.cs`: 38 model/generator/discovery/STA-dialog and installed
  L-SMASH runtime cases: default/persistence, app-level last-choice fallback,
  measurement invalidation,
  unchanged edits, loader position/label/hidden-value preservation, availability-based
  enable/fix behaviour, machine-dependent new-project defaults, missing-requirements
  messages and installed AviSynth probe,
  all file source roles, random seeks,
  MP4/MKV/WAV/M4A normalization, delayed-audio leading silence and sample equality,
  real host preview and FFmpeg/native-AAC export. Optional FRAPS media is absent here.
  Uses a nonparallel collection while changing global Tools/PATH for discovery.
- `CoreTests.cs`: rationals, JSON round trip (including overlays/groups), prober parsing,
  generator snapshots, `EditsTests` (add/split/move/rescale/lanes/undo, overlay lane
  allocation and frame-rate rescale, `SetOverlayIn` clamping and length fix-ups), and the
  undo context/view round-trip.
- `GroupTests.cs`: 21 plan/apply/ungroup/nesting cases: contiguous video runs, head trims and
  tail cut-offs with warnings, transition transfer, output window, no zero-length items,
  settings rescale, media removal that leaves empty/nested groups openable, JSON round-trip,
  group generator functions/preview, group problems/media parameters (including nested
  pass-through) and tail trimming.
- `ResizerTests.cs`: default resizer, settings application, JSON round-trip and generator
  use for all 11 dropdown choices; installed-runtime checks with RGB32/YV12, default
  filter parameters and named source rectangles (including actual frame requests).
- `AvsRuntimeTests.cs`, `FrameServerTests.cs`: C API wrapper and host protocol with synthetic scripts.
- `ScriptMediaTests.cs`: nested script sources and sample-by-sample checks of 5.1 to
  stereo normalization (back/side layouts and unlabelled fallback).
- `GeneratorRuntimeTests.cs`: evaluates generated scripts with real AviSynth on `vids/`
  media: project format, exact lengths, A/V sync (VFR + delayed audio), audio
  replace/mix by comparing samples, replacement-audio alignment, text fade by pixel diffs,
  overlays (box ranges, alpha and luma masks, fades, lane stacking, text on top,
  odd sizes, length/audio preservation, short-media hold), speed/loop/crop lengths and A/V
  sync, double-speed frame picking, freeze frames, crop, blur region/range/text-on-top.
- `AudioEditingTests.cs`: inspector in-point length preservation/clamping, audio length edits
  (fixed Start/In, source bounds, invalid input, overflow), shared audio/overlay trim
  boundaries including overlong items, FPS rescaling with nonzero in points and the
  saved test-project audio range. Pure model tests, no simulated mouse dragging.
- `M3cTests.cs`: speed length formula (matches ChangeFPS), JSON, split, rescale, generator output.
- `EmptyClipTests.cs`: 12 cases for insertion/defaults, editable length, split/move,
  FPS, JSON/old media defaults, undo, generation/errors; installed-runtime checks for
  all pixel formats, rational FPS, colour/silence, concatenation/dissolve, imported
  video/audio joins and timed text. No external media or FFmpeg dependency.
- `PreviewDragTests.cs`: default text anchors for all nine alignments, explicit X/Y
  fallbacks, real runtime Subtitle bounds, and implicit-vs-explicit default positions.
- `SimpleModeTests.cs`: 29 timing conversion/validation/common-rate round-trip/high-FPS
  preservation and optional app-mode JSON cases, plus STA-WPF property/dialog-OK
  checks for hidden overlay geometry/selection, hidden project-format preservation
  and Simple export visibility/native-AAC choice. Unshown main-window panel checks
  cover consistent read-only/editable timing units and unit-neutral tooltips in both modes.
  Tests reference App and enable
  WPF (`System.IO` explicitly retained as a global using). No mouse/drag simulation.
- `ExportTests.cs`: plan arguments, progress parsing, real
  exports (qaac, native AAC and FDK via `deps/ffmpeg`) verified with ffprobe,
  failing-script error log.
- Runtime tests return early (pass) when media/tools are missing. Never use
  `examples/*.avs` in tests (their media isn't available).
- Test media (gitignored, `vids/`): `essendon-simulated-kiosk.mp4` (1080p 29.94, AAC),
  `noaudio-low-res-clip.mp4` (640x424, no audio), `fraps1440p.avi` (yuvj420p, PCM 192 kHz),
  `noaudio.mkv` (VFR, 49 min), `variableFPS-withAud.mkv` (scrcpy VFR, opus delayed 0.195 s),
  `heart.png`, `heart-transparency.png`, `audio-only.m4a`, `mono.wav` (48 kHz mono).

## Conventions and gotchas

- Frames everywhere (project fps); in/out inclusive; `Trim(in, length=n)` (never
  `Trim(a, b)` with computed b: `Trim(x, 0)`/`length=0` mean "to the end").
- `Overlay` needs even overlay dimensions on 4:2:0/4:2:2 bases (else "planar frame
  wasn't mod2"); pass `use444=true` for odd sizes. `ShowAlpha` needs RGB32/RGB64/
  RGBA/YUVA. `ColorKeyMask` needs `ResetMask()` first. Masks should be full-range
  (Y8 from `ImageSource`, or `ColorYUV(levels="TV->PC")`); `color=` gives TV range.
- `Trim` past the end clamps instead of erroring – hold the last frame with
  `Loop(-1, last, last)` when a source runs out mid-item.
- All user text and paths go through `Quote`/`QuoteAny`; comments through `Comment`.
- Group functions must take every media clip they use as `clip` parameters: AviSynth
  top-level variables are not visible inside functions, and using globals would leak into
  scripts that `Import()` the generated file. Nested groups pass their parent's parameters
  through. Never drop a group just because its content became empty; emit a problem instead.
- XAML: elements inside a `UserControl`'s content can't be named from the host
  window (MC3093), so host-specific bars live outside `PreviewPanel`.
- `TabControl` only realises the selected tab's content (matters for UI automation).
- AvsPmod and VirtualDub2 sources in the repo folder are GPL reference only – never copy code.
- UI automation for manual testing (PowerShell UIA scripts) lived in `/tmp` and is not
  part of the repo; named elements (`x:Name`) exist for it.
