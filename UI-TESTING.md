# Driving the app from an AI session (UI Automation + shell)

This doc says how an AI session drives the real app on the real desktop, and what UI
Automation can and cannot reach.

## Setup (already done)

`winapp-mcp` ([winapp-mcp](https://www.npmjs.com/package/winapp-mcp)) is registered as the
**only** MCP server, in the global file `~/.pi/agent/mcp.json` (user-level config, nothing
in the repo; `pi mcp remove winapp` is the undo):

```json
"winapp": { "command": "npx", "args": ["-y", "winapp-mcp"] }
```

- 54 tools, reached through `codemode` as `mcp__winapp__*`, so they cost no prompt space.
- They appear when a session **starts**; after editing `mcp.json`, restart pi (or `/mcp`).
- This project is not trusted in pi yet, so `.pi/mcp.json` would be ignored anyway.

`windows-mcp` was dropped (2026-11): it declared 20 tools straight into the prompt, its
coordinate drag was dead (`CONTROL_PREEMPTED` on every input call, even a hover), and
winapp covers reading, clicking, typing and screenshots. The shell covers the rest
(launch, `taskkill`, drags, desktop screenshots).

## Working agreements with the user

- **Ask before taking over the mouse or keyboard.** The user moves this chat window to the
  second screen first so he can watch. Never start a drag (or a run of clicks/keystrokes)
  without a fresh go-ahead.
- Do not batch UI work into a long unattended run; keep each step short enough to see.
- Fine to `taskkill //F //IM AvsSplice.App.exe` (doubled slashes, or git-bash mangles `/F`)
  before a build or test run.

## The loop

1. Close leftovers: `taskkill //F //IM AvsSplice.App.exe`.
2. Build if needed, then **launch from the shell**:

   ```bash
   cd src/AvsSplice.App/bin/x64/Debug/net10.0-windows
   (./AvsSplice.App.exe ../../../../../vids/testproject.avsproj &)
   ```

   `args[1]` opens a `.avsproj` (any other file is imported as media). Launching through
   the MCP server returned a pid but the process died seconds later in testing.
3. `attach_to_pid` (bash `Get-Process` gives the pid) → `get_snapshot` for ids, or
   `take_screenshot` (`outputPath` writes the PNG so it can be read back with the
   image-capable `read`).
4. Act: `click_element` / `set_element_value` / `fill_form` / `press_key_combo` for anything
   named in the tree; `click_at_coordinates` only for the timeline (see below).
5. Read state back with `get_all_values` (e.g. `[Edit] TextStart = "351"`), `read_element`
   (`SegProjectRange` → “Position: 351–472 · Length: 122/4s”), `StatusText`, the Script
   tab, or the `.avsproj` file — not pixels.
6. Note any bugs found.

Notes that cost time if missed:

- The tree is cached — `invalidate_cache` before re-snapshotting or reading values back.
- `press_key_combo` wants full VK names: `["CONTROL","KEY_Z"]`, `["ESCAPE"]`, `["RETURN"]`.
- **Use `invoke_element` for plain buttons.** `click_element` returned “Clicked” twice on
  `UngroupGroupButton` without running the handler; `invoke_element` on the same id did. Reserve
  physical `click_at_coordinates` for toggles, timeline items and giving a TextBox focus.
- **Offscreen elements vanish from the tree.** `get_snapshot`/`element_exists` skip elements
  below the inspector's scroll fold, so a panel that exists can look “missing”. Scroll the
  inspector (wheel over it) before concluding a panel is hidden.
- **The tree lags behind edits.** After an undo, a delete, a media removal or an add, reads can
  still show the previous state; it looks like the action did nothing. Either re-read after a
  screenshot, or make it authoritative: Ctrl+S and read the `.avsproj` JSON (project `timeline`
  and every `groups[].content`). Half of the “nothing happened” scares in the 2026-11 pass were
  this lag.
- **The inspector cannot be scrolled by tool.** Its ScrollViewer has no AutomationId, so
  `scroll_element` hits something else and offscreen panels stay out of the tree (see the
  offscreen note above). Workaround: click any button inside the inspector, then press PageUp —
  the ScrollViewer scrolls and the panel appears. A real fix is an `AutomationId` on it.
- **Menus need a beat.** `invoke_element(AddButton)` then `wait_for_element(AddMenuText)` then
  `click_element(AddMenuText)`; clicking the item straight after the invoke loses the click.
- **Esc is a stack.** It clears the selection first, then turns off multi-select, then closes the
  group. Count the presses instead of assuming one.
- **Refusals are modal.** Non-contiguous group, no-video group, item outside the run, ungroup
  refusal, media delete confirm all open `#32770` boxes; `StatusText` keeps its old text while
  they are up.
- **F2 leaves Source mode**, not Esc. Right-click a timeline item for “Edit in source viewer”.
- **Ctrl+Z only reaches the window when focus is not in a text field.** Check
  `get_focused_element` first; clicking a bin row, an inspector field or the frame box changes
  what Ctrl+Z means.
- **Modal dialogs block everything.** Message boxes are `#32770` windows inside the app tree
  (`name="Delete group"`, `OK` = id `1`, `Cancel` = id `2`). After any destructive or menu
  action, look for `class="#32770"` before reading state — a filtered snapshot hides it and the
  next “results” are just leftovers from before the dialog opened (this cost five tool calls in
  the first pass).
- Typing into inspector boxes is the least reliable path: `type_text`/`press_key_combo` report
  success but characters sometimes land in the control that really holds keyboard focus (e.g.
  the frame box) rather than the one the click selected. Prefer `set_element_value` for values
  and verify with `get_all_values`; use real typing only when the point is to test keyboards.
- `set_element_value` writes the box but does **not** commit it. To change an inspector value:
  click the box by coordinates (that is what gives it focus), `["CONTROL","KEY_A"]`,
  `type_text`, `["RETURN"]`. Enter on a still-focused *button* activates that button instead.
- `restore_window` can report success without raising the window — verify with a screenshot
  (black client area = minimised).
- **Recalibrate geometry after any zoom or lane change.** `Zoom to fit` is deterministic;
  click an empty lane at two x values, read `TimecodeText` after each and solve
  `x = a + pxPerFrame × frame`. Lane rows move when the lane count changes (the timeline is
  bottom-anchored), so re-read the y of each lane from a fresh screenshot too.

## Coordinates

`click_at_coordinates` and the drag helper take **screen** pixels. The screenshot is a
`PrintWindow` of the window rect, 1400×860 for this app at 1080p/150%.

- Image → screen: window origin = `get_element_bounds(TitleBar)` minus 8 px on both axes
  (measured: `X=310, Y=289` → origin `302, 281`). Recomputed per session — the window moves.
- Frame → x on the `Zoom to fit` timeline: `x = 93 + frame × 1.5623`, where 1.5623 =
  (1346 − 93) / 802 px per frame. Recompute from two ruler ticks after any zoom.
- Lane y values come from the screenshot; `TimelineView` draws with `TrackTop = 30`,
  `TrackHeight = 58`, overlay lanes `32+2`, text lanes `24+2`, audio lanes `32+2` below
  the 22 px ruler.

Worked example (verified): text item `t2` ("Suck my balls", frames 351–472) sits at
image x = 93 + 351×1.5623 ≈ 641 → 715 is its middle; body centre ≈ image (715, 755) →
screen (1017, 1036).

## What the tree can see

Measured on the real app (2026-11, `vids/testproject.avsproj`, 132 elements, 39 ids):

- Menu items, `Settings`, Import / Add to timeline, `Add ▾`, `Delete [Del]`, `Split [Ctrl+K]`,
  `Group [Ctrl+G]` (with toggle state), `Zoom to fit`, `Export video…`, transport buttons,
  `Preview`/`Script`/`Source` tabs, `StatusText`, `StatusRight`, `TimelineInfo`,
  `TimecodeText`, `FrameCountText`, `FrameBox`, `ModeBadge`, `MediaList`, `VolumeSlider`,
  `Scrubber`, `PreviewImage`.
- `Timeline` (a real automation peer) whose **Name** is `Timeline: project, 2 segment(s),
  802 frames` (or `Timeline: group "Group 1", 1 segment(s), 652 frames`), plus **one child
  peer per item** — `TimelineItem:Segment:1`, `TimelineItem:Overlay:4`, `TimelineItem:Text:0`…
  each named `segment 1 "Group 1" 150–801 (652) [group, source 0–651]`,
  `text 0 "So lets fighting" lane 0 172–324 (153)`. So `click_element(TimelineItem:Segment:1)`
  selects a clip, `get_element_bounds` gives its screen rectangle, and no pixel maths is needed
  for single-item actions. Each peer also exposes SelectionItem/Invoke. The pane keeps a
  HelpText dump too, but MCP clients cannot read HelpText — use the child peers.
- Media rows now read as their file name (`MediaRow.ToString`), and breadcrumb crumbs carry
  `Crumb0`, `Crumb1`… plus `Breadcrumb: Project`, `Breadcrumb: Group 1`.
- The inspector's `x:Name` controls as AutomationIds: `SegmentGroup`, `SegMedia`,
  `SegStart`, `SegLength`, `SegProjectRange`, `SegIn`, `SegOut`, `SegSpeed`, `SegLoops`,
  `SegFit`, `SegLabel`, `SegVolume`, `TransKind`, `TransFrames`, `OverlayStart`,
  `OverlayLength`, `OverlayProjectRange`, `OverlayOpacity`, `OverlayX/Y/Width/Height`,
  `TextStart`, `TextLength`, `TextProjectRange`, `TextBody`, `TextFont`, `TextSize`,
  `GroupStats`, `OpenGroupButton`, `UngroupGroupButton`, `SegLabel` (a group's name),
  `CloseGroupButton`, `BreadcrumbPanel`.
- Inspector custom-code entry points: `ProjectOpeningCodeButton` (root timeline only; hidden with
  `ProjectSettingsButton` inside a group), plus `SegmentCodeButton`, `OverlayCodeButton`,
  `TextCodeButton`, `AudioCodeButton` at the bottom of each item panel.
  Both dialogs expose `CodeBox`, `HintText`, `ApplyButton`, and by-name `OK`/`Cancel`. The project
  dialog also exposes `PlacementPanel`/`PlacementBox` (AutomationId `PlacementBox`; index 0 =
  Start, 1 = End); the item dialog hides that panel. Changing the selection swaps the `CodeBox`
  draft and updates `HintText`.
  The timeline `⌨`
  code indicator is painted as part of the item label and is not an automation element; use the
  inspector button to open the editor.
- Options exposes `AutosaveSecondsBox` (seconds; `0` = off).
- Dialogs and message boxes as their own window (`AvsSplice Help` → `OK` = id `2`).

## Blind spots

- **The timeline is custom-drawn** (`TimelineView`), so clips, overlays, text and audio are
  *not* in the tree. Only screen coordinates reach them; the inspector is how the result is
  read back.
- Media rows expose only the file name; details are child `Text` elements.
- Breadcrumb crumbs are named `Breadcrumb: <level>` with `Crumb<n>` ids, but nothing says
  which level is *current* (it is the bold last crumb).
- Keyboard input needs a focus owner. Frame-box Enter/Escape and a rejected/invalid inspector
  Enter or Escape hand focus to the timeline (`FocusTimeline`); a successful inspector Enter
  commit keeps the field focused on purpose. There is no `Keyboard.ClearFocus()` path left, but
  while keyboard focus is genuinely null **no** window shortcut fires, so click a media row or a
  clip first if a shortcut seems dead. `Keyboard.FocusedElement` tells you whether a TextBox is
  holding the keys (Ctrl+C/V then edit text instead of the timeline).

## Dragging timeline items

`winapp` cannot: its only drag tool (`drag_element`) drags *element centre → element
centre*, and timeline items are painted, not elements. Use the in-repo helper instead —
`tests/ui/drag.ps1 x1 y1 x2 y2 [steps] [delayMs]` (screen pixels, `-ProcName` if the exe
changes) — which raises the app, then sends `LEFTDOWN`, N intermediate `SetCursorPos` moves
and `LEFTUP`. Run it with
`powershell -NoProfile -ExecutionPolicy Bypass -File tests/ui/drag.ps1 …`.

Learnings baked into the script:

1. It must raise the window first (`ShowWindow` + TOPMOST/NOTOPMOST + `AttachThreadInput`).
   `SetForegroundWindow` is refused for background callers, so without this the drag lands
   in whatever window is in front.
2. Intermediate moves must use `SetCursorPos`; absolute `SendInput MOUSEEVENTF_MOVE` did
   nothing on this multi-monitor layout.
3. ~12 ms per step is enough (25 steps over 60 px worked); grab a body, not an edge
   (the trim zones are 6 px), and verify through the inspector, then `Ctrl+Z`.

Verified 2026-11: text clip dragged 60 px right → `TextStart` `351 → 388`, status
“Moved text”, `Ctrl+Z` back to `351`. Group-clip right edge (grab within 6 px of it): 120 px
left → `SegLength` 652→577, `SegOut` 651→576, total 802→727; 400 px right → clamped back to
652/651; each drag is exactly one Ctrl+Z step.

## Autosave / crash recovery

Manual recipe (needs a real edit and a hard kill, so it is not automated):

1. Launch, open a project, make one edit (any inspector field + Enter is enough).
2. Wait for the interval (60 s by default; set it to 10 s in File → Options first to save time).
3. Check `%APPDATA%\AvsSplice\autosave\` — one `*.avsautosave` for the project, and saving
   (`Ctrl+S`) or a normal close removes it again.
4. With the file present, `taskkill //F //IM AvsSplice.App.exe` and relaunch. A
   "Recover autosaved project" message box offers the copy; **Yes** opens it with a `*` title
   (and `Ctrl+S` replaces the project file), **No** deletes just that copy.
5. Force-killing the app while it is clean (nothing unsaved) leaves no file behind.

The prompt and the Options row are visual checks; the file side is covered by
`AutosaveTests`/`AutosaveAppTests`.

## Known gaps worth fixing for better automation

1. ~~Cheap: timeline/media-row/breadcrumb names~~ — done (`TimelineAutomationPeer` plus the
   Name/HelpText dump, `MediaRow.ToString`, crumb ids).
2. **Next:** extend the `TimelineView` peer to expose one child per
   clip/overlay/text/audio item (name, bounds, selection + invoke). That turns timeline
   checks into label-based clicks and readable assertions, and is a real accessibility win.
3. **Alternative:** a dev-only command pipe (like the existing frame server) for
   deterministic state setup ("select clips 1-2", "trim to 30"), leaving UIA to verify
   visuals, dialogs and keyboard paths.
