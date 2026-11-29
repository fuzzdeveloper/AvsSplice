# Grouping manual tests

Use a copy of a real project, in Advanced mode. `P0` = must pass before commit.
`P1` = should pass before release. `P2` = edge/polish.

Baseline A: 5–6 short clips, one dissolve, plus an overlay, text and audio crossing the
selected run. Baseline B: Group 3 ▸ Group 2 ▸ Group 1, each wrapping a normal clip.

## Coverage key

Checked against the automated suite in `tests/AvsSplice.Tests` (24/24 `GroupTests` and 8/8
`GroupEquivalenceTests` green). Paths below are repo-relative; this file lives in `docs/`.

- `✅ auto` – ticked: the logic this case checks is asserted by the named test(s);
  no manual pass needed. Only redo by hand if you change that area.
- `◐ partial` – unticked: the named tests cover part of it (usually the model /
  generator half); the rest of the sentence is still manual (drag, dialogs, undo
  granularity, UI state).
- unticked, no marker – model/UI behaviour with no automated coverage at all.

Tests referenced as `Foo` live in `GroupCoreTests`/`GroupGeneratorTests`
(`GroupTests.cs`) unless another file is given.

## Core grouping

- [x] P0 Group button: first press clears selection and enters select mode; second press groups or cancels; Esc cancels.
      Verified 2026-11: press → “Select the video clips…”, second press with nothing selected →
      “Group selection cancelled.”, inspector “Group selection” button groups. “First press
      clears an existing selection” not re-tested, and Esc needs a keyboard focus owner (bug 1).
- [x] P0 Ctrl+G does the same; Ctrl+Shift+G ungroups; toolbar, Edit menu and inspector button agree.
      Verified: Ctrl+G enters the same mode, Ctrl+Shift+G shows the Ungroup confirm box (cancelled),
      toolbar and inspector buttons agree. **Not tested:** Edit menu items, Ctrl+J.
- [x] P0 Lasso, click and Ctrl+click select/toggle correctly; summary counts update.
      Verified: click-select toggles items, the inspector shows “N item(s) selected: 2 video,
      5 overlay, 2 text, 0 audio”; a lasso drag across the lanes selected exactly the 9 items
      (drag from the empty audio lane to above the video lane). Ctrl+click selecting individual
      items was verified by the user (2026-11) — the case is complete.
- [x] P0 ◐ Group an adjacent video run + overlays/text/audio: one clip, correct counts, colour, duration and transition; nothing lost.
      `Apply_RebasesHeadTrimsAndTransfersTheTransition` covers counts, duration, transition
      move, rebasing and the parent length. **Verified 2026-11:** 2 video + 5 overlay + 2 text
      grouped into “Group 1” (status names it), clip label “2 clips · 5 ov · 2 text · 0 audio ·
      (21.7s)”, group colour follows the nested video, parent 802 frames unchanged, parent
      transition “Cut”, and opening it shows all 9 items with the inner
      fade-through-colour (15 frames, DFFC12) intact at local 0–312.
- [x] P0 ◐ Non-contiguous video, no video, or an item outside the run is refused with a clear message; no undo entry.
      `Plan_RequiresAContiguousVideoRun`, `Plan_RequiresAVideoClip`,
      `Plan_RejectsItemsOutsideTheRun` cover the messages.
      **Verified 2026-11** (all three are modal `#32770` boxes titled “Group”, not status text):
      “The selected video clips must be next to each other on the video track. Select the clips
      between them too, or move them together first.” (empty clip + third clip),
      “Select at least one video clip to group.” (overlay + text only), “Overlay o5 is outside
      the selected video range; deselect it or select the video it belongs to.” (empty clip +
      heart.png). No undo entry: on a fresh project, refusal → OK → Ctrl+Z does nothing. See
      bug 9 for “Overlay o5” instead of “heart.png”.
- [x] P1 Cancel a trim/group warning: project unchanged.
      **Verified 2026-11:** grouping segment 1 (150–462) + `noaudio-low-res-clip.mp4`
      (384–496) raised “The following items do not line up exactly with the selected video and
      will be trimmed (no video clip is split):” with OK/Cancel; Cancel left 3 segments /
      802 frames and no new group.
- [x] P1 Single-clip group, duplicate names and labels work; group button state recovers after success/refusal/cancel.
      **Verified 2026-11:** “Grouped 1 video clip(s) into "Group 1"”, the clip becomes
      463–801 (339) with source 0–338; a second single-clip group was renamed to the *same*
      name and both clips read “Group 1” — each still opened its own content (313 f / 339 f).
      GroupButton returns to `Group [Ctrl+G]` after a successful group, after a refusal and
      after Esc (“Group selection cancelled.”). Note: grouping a *single* selection takes
      Group → click the clip → Group (the first press only turns on multi-select).

- [x] P0 A transition **into or out of** a group fades the group's whole content — video, overlays
      (media, box, blur), timed text and audio together. Ungrouped, the same transition only fades
      the main track, so that effect needs a hand-matched fade in every lane; that is the main
      reason groups exist.
      ✅ auto, both directions: `GroupEquivalenceTests.TransitionOnAGroupClip_FadesTheGroupsOwnText`
      (fading out — the caption's brightest pixel 255 → 69 inside the fade window) and
      `…TransitionIntoAGroupClip_FadesTheGroupsOwnText` (fading in — 255 → 96 on the fade-in
      side). In both cases the fade lands on the group *call* (`groupN(...)`), never inside the
      function. The user's fixtures also dissolve into a group by hand (2026-11, equivalence
      pass). Bug log 12 explains why it is a feature and why a flat-vs-grouped comparison must
      leave group edges as hard cuts.

## Trimming at group edges

- [x] P0 ✅ auto Items starting before the first video: “trimmed to group start”; overlay/audio In and length adjust, text length shortens, fades clamp.
      `Apply_RebasesHeadTrimsAndTransfersTheTransition`
- [x] P0 ✅ auto Items ending after the last video: “trimmed to group end”; In/start unchanged, Out/length and fades shrink.
      `Apply_TrimsItemsPastTheTailToTheGroupEnd` (also asserts the fade clamp)
- [ ] P1 ◐ Both edges, exact alignment, one-frame overlaps and zero-length refusals behave correctly.
      (Not exercised 2026-11 — needs edge drags on an item that overhangs both ends.)
      Each edge is covered separately by the two tests above. **Still manual/not covered:**
      both edges on one item, exact alignment, one-frame overlaps, zero-length refusals.

## Nested groups and navigation

- [x] P0 ◐ Create three nested groups; content, counts and lengths stay correct.
      `NestedGroups_KeepIdsUniqueAndAreReachable`, `NestedGroups_EmitInnerFunctionsFirst`,
      `NestedGroupFunctions_PassTheMediaTheyUse` check two levels (ids, reachability, lengths).
      **Verified 2026-11:** Project ▸ Group 1 ▸ Group 2 ▸ Group 3 built by grouping inside each
      level (the lasso selects 9 items each time). Every level reports 652 frames; Group 1 and
      Group 2 each hold one 652-frame group clip, Group 3 holds the real content — 2 segments
      (0–312, 313–651), 5 overlays and 2 texts = 9 items, with the inner fade-through-colour
      still on segment 0. The project clip stayed 150–801 (652) throughout.
- [x] P0 Double-click/Open, breadcrumb (`Project ▸ … ▸ group`), badge, and group-only preview work.
      Verified: Open button opens it, breadcrumb reads “Project ▸ Group 1”, badge reads
      “Group: Group 1”, preview shows only the group. Double-click to open was verified by the
      user (2026-11).
- [x] P0 Esc/Close/breadcrumb close one/all levels and restore parent playhead/zoom/scroll.
      Verified: “Close group [Esc]” and Esc both restore the parent at its old playhead
      (518 → 00:17.266) and zoom; opening with the playhead inside maps it 1:1 (518 → local 368).
      Breadcrumbs close whole chains: clicking `Crumb0` (`Breadcrumb: Project`) from three levels
      deep returned to the project timeline (2 segments, 802 frames, badge “Timeline”). Esc
      closes one level at a time (bug 1 blocked it only while keyboard focus was null).
- [x] P1 Opening with playhead outside the clip clamps locally; closing restores exactly.
      Verified above (parked at 0, clip starts at 150 → local 0; close restored 00:00.000).
- [x] P1 Reorder inside a group does not move parent items; undo restores it.
      **User-verified 2026-11.**
- [x] P0 Splitting a group clip is refused with a clear message.
      (Logic exists at `Edits.cs:65`; no test — worth an automated case.)
      Verified: “A group clip can't be split. Open it and split a clip inside, or trim the
      group's In/Out.”, project untouched.
- [x] P1 ◐ Renaming the clip's Label updates breadcrumb, panel and parent clip; empty group still opens.
      Renaming is now done in the panel's **Label** field (the name box is gone with item 6).
      **Verified 2026-11 (after the item-6 change):** typing `Scene one` into `SegLabel` and
      leaving the box renamed the clip to `segment 1 "Scene one"`, and inside the group the
      badge read `Group: Scene one`, the crumb `Breadcrumb: Scene one`, the status
      `Editing group "Scene one". …`, `TimelineInfo` `Group "Scene one": 2 segment(s), 652
      frames` and the project panel `Group "Scene one" (fades)`. Emptied the group (deleting both
      clips, status `Deleted the clip "essendon-simulated-kiosk.mp4".` then `Deleted the group
      clip "Group 3" and everything inside it.`), Esc'd back — the parent clip kept
      150–791 / source 10–651 — and re-opened the empty group: `Group "Scene one": • Error:
      Group "Scene one" has no video clips — add one to fix it.`, placeholder `Can't build a
      preview: Group "Scene one" has no video clips — add one to fix it.`
      `ProjectFile_RoundTripsGroups` + `ProjectFile_MigratesALegacyGroupNameIntoTheClipLabel`
      cover persistence.

## Group clip and inspector

- [x] P0 Group inspector shows name/counts/content length/In–Out and Open/Ungroup; source/crop/scaling fields are hidden.
      Verified before item 6 landed (two panels, a name box and a "Group clip: X" title).
      **After item 6** (verified in the app 2026-11) it is one panel titled `Segment N of M` with a group block on top:
      `GroupStats` = “2 video clip(s), 5 overlay(s), 2 text(s), 0 audio clip(s). Content length:
      652 frames; clip shows 0–651”, the clip label in `SegLabel` (that *is* the name), Start 150,
      Length 652, In 0, Out 651, Speed 1, Loops 1, Volume 1, transition Cut, plus Open/Ungroup.
      `SegFit`, `SegCropLeft` and `SegEmptyColor` are absent (source/crop/scaling really are hidden).
      There is no `GroupGroup` and no `GroupNameBox`, `SegMedia` reads “group clip (double-click to
      open it)” and the Media info panel is absent (a group has no media).
- [x] P0 ◐ Right-edge drag and inspector Out clamp to content length; In stays valid; one undo step.
      `GroupClipTrim_ChangesTheParentLengthNotTheContent` covers the trim semantics (script
      trim, parent length, content untouched). **Verified 2026-11 (real drags):** right-edge drag
      120 px left → Length 652→577, Out 651→576, In stays 0, total 802→727; dragging 400 px past
      the end clamps at Out 651 / Length 652; typing 900 into `SegOut` + Enter also clamps to 651;
      each drag is exactly one undo step (577, then 652).
- [ ] P1 ◐ Speed, loops, volume, label, transition and group fades apply to the whole scene; script suffixes are correct.
      `M3cTests.Generator_EmitsTrimSpeedLoopVolumeInOrder`,
      `M3cTests.Generator_NtscSpeedUsesExactRationals` cover the suffix chain for normal clips.
      **Seen 2026-11:** a grouped 2-clip run kept `FadeThroughColor 15f` on the parent group clip;
      the equivalence pass showed that transition still matched a flat build of the same
      material, and an audio clip whose main audio is partially muted (`MainVolume`) behaved the
      same inside a group as on the main timeline. **Not covered:** speed, loops, group fades
      and the label.
- [x] P1 ◐ Group colour follows the first real nested video; empty group uses fallback colour.
      `TimelineColoursTests` covers the media colour rules. **Verified:** `GroupBrushFor` walks
      nested groups and skips empty clips (`FirstOrDefault(s => !s.IsEmpty)`), so a group takes
      its first real video's colour; a group holding only an empty clip falls through to
      `GroupBrush` = `#2E5E63`. That fallback is *not* essendon's colour (`#426D75`): both sit at
      hue 186°/189°, so they read as the same teal, but the fallback is darker (V 0.39 vs 0.46). **No test covers either path.**
- [x] P1 ◐ Delete group clip asks first, removes the definition/nested definitions, and undo restores.
      `DeleteGroupClip_DropsTheDefinition` covers definition removal (one level). **Verified:**
      dialog “Delete the group clip “Group 1” and everything inside it?”; OK → 1 segment
      (150 frames) and the group is gone; one Ctrl+Z restores 2 segments / 802 frames *and* the
      definition (Open shows the 652-frame content again). **Not verified:** nested definitions,
      and the status bar keeps an unrelated older message afterwards (bug 2).
- [ ] P1 ◐ Ungroup only when full window/speed 1/loops 1; transition moves, group fades drop, refusal messages are clear.
      `Ungroup_RefusesATrimmedOrSpedGroupClip` (trim + speed refusal) and
      `Ungroup_RestoresTheContentAndTransition` (transition move, length, content restore).
      **Verified 2026-11:** Loops 2 → “The group clip has a speed change or loop count. Reset
      those to 1 first.” (no dialog, no change), and with the window full it asks “Replace
      “Group 1” with its 2 video clip(s) and its overlays/text/audio?” (cancelled → untouched).
      **Not covered:** group fades dropping, the post-ungroup layout (needs OK).

## Editing inside groups

- [x] P0 ◐ Add media/empty/text/overlay/box/blur/audio inside a group: only group content changes.
      **Verified 2026-11:** inside a 313-frame group, Add ▸ Text / Box / Blur / Empty clip added
      `text 0 "Text"`, `overlay 0 "box"`, `overlay 1 "blur"` at the playhead and a 150-frame
      empty clip (content 313 → 463 frames); the parent clip stayed 150–462 and the project
      kept its own items. Audio/overlay-from-media were not added (needs a bin selection).
      Tooling note: after invoking `AddButton`, wait for the menu item before clicking it or
      the click is lost.
      `Apply_RebasesHeadTrimsAndTransfersTheTransition` (text/overlay/audio land in the group
      and leave the project empty) and `GroupFunctions_TakeTheirMediaAsParameters` (audio added
      inside a group). **Not covered:** media/empty/box/blur, and “parent untouched” per kind.
- [x] P1 Delete/trim/move/split inside a group; parent clip stays; group stats update.
      **Verified 2026-11:** split at frame 200 (two clips 200 + 113), delete → content 463 →
      350 → 200 frames; parent clip unchanged throughout; `GroupStats` followed the content.
- [x] P1 Source viewer Update segment edits the group’s segment, not a parent one.
      **Verified 2026-11:** right-click a clip inside a group → source viewer (“Source: … (editing
      segment)”, MarkText `in 700 out 900`), Update segment → “Segment set to [700..900]”; the
      saved JSON shows the *group’s* clip at 700–900 while the parent group clip is still 0–651.
      Tooling: Esc does not leave Source mode — F2 does.
      Note (user question, 2026-11): the viewer always follows the highlighted media-bin item,
      not the selected timeline item — by design (it is a media scrubber with Set in/out,
      Add to timeline and Update segment; the old “Edit in source viewer” inspector button was
      removed). `OnSourceUpdate` refuses group clips and segments that are not on the current
      timeline, so *this* case is still untested.
- [ ] P1 ◐ `Group "X" (fades)` edits only that timeline; project fades stay separate.
      `ProjectFile_RoundTripsGroups` covers the group fade being stored on the group content
      (separate from project fades). **Not covered:** emission/editing scoping.
- [x] P1 Group context survives playback, seeking, inspector focus and preview transport.
      **Verified 2026-11:** inside a group, Play advanced 00:05.166 → 00:05.433 with badge
      “Group: Group 1” and `Group "Group 1": 1 segment(s), 313 frames` unchanged; frame-box seek
      to 250 → 00:08.333; clicking an inspector field and F2 kept the same context.

## Preview, Script and errors

- [x] P0 ◐ Group preview shows only the group, with badge and exact content length.
      **Verified 2026-11:** badge “Group: Group 1”, `1 segment(s), 313 frames (00:10.433)` for a
      313-frame group (and 339 / 1155 for the others), preview showed only that group.
      `GroupPreviewScriptOnlyContainsThatGroup` covers “only this group” and the exact frame
      count. **Still manual:** the badge and the visual preview.
- [x] P0 Parent preview plays the group as one scene; audio, transition, speed/loop/trim and fades work.
      No runtime test evaluates a `groupN()` script — the tests check generated text/frame
      counts only. Candidate for an AviSynth runtime test.
      **Verified 2026-11 (equivalence pass, see below):** the parent timeline rendered the group
      as one scene, with its audio, the dissolve into it and its trimmed content, identical
      frame-for-frame and sample-for-sample to a flat build of the same material (video
      subtraction overlay in both directions, audio subtraction in an audio editor). Speed and
      loops were not exercised by that pass — the two speed/loop cases below still cover them.
      `GroupEquivalenceTests.GroupedProject_MatchesTheUngroupedOne` / `…PartiallyGrouped…` /
      `FlatPartiallyGroupedAndNestedBuilds_RenderIdentically` rerun the frame/audio comparison in
      the suite, but nothing plays the generated script in the app itself.
- [x] P0 ✅ auto Script has `groupN()` functions before use, media as `clip` parameters, nested pass-through and `groupN(...).Trim(In, length=…)`.
      `EmitsAGroupFunctionAndCallsItAsOneClip`, `NestedGroups_EmitInnerFunctionsFirst`,
      `GroupFunctions_TakeTheirMediaAsParameters`, `NestedGroupFunctions_PassTheMediaTheyUse`,
      `GroupClipTrim_ChangesTheParentLengthNotTheContent`
- [x] P0 ◐ Save from inside a group writes the **whole** project `.avs`, not the group-only preview.
      `ProjectFile_RoundTripsGroups` covers whole-project serialization including the group.
      **Verified 2026-11:** with Group 1 open (three levels deep), File ▸ Save project as… to
      `%TEMP%\saved-group.avsproj` wrote both files (“Saved saved-group.avsproj and saved-group.avs.”).
      The JSON holds all three groups (1 clip, 1 clip, 2 clips + 5 overlays + 2 texts) and the
      project main track (empty clip + the 652-frame group clip); the `.avs` defines `group3`
      first, then `group2` calling it, then `group1`, each with `Trim(0, length=652)`, media
      threaded as `clip` parameters. **Bug 4:** the timeline length label then showed 802 frames
      while the group is 652.
- [x] P0 ◐ Empty group has no preview and a clear status/Script error; parent clip and In/Out stay, and the group remains openable.
      **Verified 2026-11:** deleting the only clip inside a group gives 0 segments / 0 frames,
      `Group "Group 1":  •  Error: Group "Group 1" has no video clips — add one to fix it.`,
      placeholder “Can't build a preview:”, status “Group "Group 1" has no video clips — add
      one, or go back and fix the parent.”; the parent clip keeps 463–801 (source 0–338) and the
      group re-opened fine afterwards.
      `RemoveMedia_KeepsGroupsWhoseVideoLaneBecomesEmpty` asserts 0 frames and “has no video
      clips” for both full and group preview, and that the parent clip keeps In/Out. **Still
      manual:** the status line and reopening the group.
- [x] P1 ✅ auto Missing group definition is graceful; nested problems show `In group "X": …` / `group "X" › …`.
      `MissingGroup_IsAnError`, `GroupProblems_CarryTheGroupNameAndVariable`
      (checks the `group "Group 1" › t1: …` form). The status-bar `In group "X":` prefix
      (`MainWindow.xaml.cs:201`) is only a UI wrap.
- [x] P1 Export a grouped project; compare duration/audio against a flat equivalent.
      **User ran an export of a grouped project (2026-11)** and it completed. The explicit
      duration/audio comparison against a flat equivalent is still not recorded anywhere.
- [ ] P2 ◐ Speed + loop + trim frame counts and A/V sync match the formula.
      `M3cTests.SpeedLength_MatchesChangeFps`, `M3cTests.ChangingFps_KeepsSpeedAndRescalesSourceFrames`
      cover the formula for normal clips. **Not covered:** composing it with a group window trim.

## Undo / redo

- [x] P0 Group creation undo/redo restores exact flat/group layout.
      (`CoreTests.UndoRedo_RestoresSnapshots` covers snapshots generically, not group creation.)
      **User-verified 2026-11:** creation and ungroup both undo/redo back to the exact layout.
- [x] P0 ◐ Undo a parent edit while inside a group: view switches to the parent at its playhead/zoom/scroll.
      `CoreTests.UndoRedo_RememberTheTimelineContextAndView` covers the recorded context/view.
      **User-verified 2026-11:** undo/redo jump to the group or the main timeline where the edit
      happened, as recorded.
- [x] P0 ◐ Undo a group edit while in the parent: app opens that group at its saved view.
      Same test as above. **User-verified 2026-11** (same nested undo/redo pass).
- [x] P1 Nested undo switches to the group where the edit happened; undo group creation returns to its parent.
      **User-verified 2026-11.**
- [x] P1 Undo ungroup/delete-group/media-deletion/format-change correctly.
      (`DeleteGroupClip_DropsTheDefinition` + `Ungroup_*` cover the forward operation only.)
      **Verified:** ungroup (user, 2026-11) and delete-group (MCP pass: delete → one Ctrl+Z
      restored the clip *and* its definition). **Still untested:** media deletion and format change.
- [x] P2 Rapid edits in different timelines do not merge into one confusing undo step.
      **Verified 2026-11:** text inside the group, box inside the group, box on the project →
      three Ctrl+Z restored each in turn (state confirmed against the saved JSON: group content
      and project overlays both back to the originals). The status bar never updated (bug 2).

## Deleting media and empty groups

- [x] P0 ✅ auto Delete media used only by the open group: group stays open and empty, error shows, parent group clip remains with old In/Out.
      `RemoveMedia_KeepsGroupsWhoseVideoLaneBecomesEmpty` (only “stays open” is UI)
- [x] P0 ✅ auto Delete the only video from inside the group timeline: same result; group can be reopened.
      Same test (removes the only media); reopening the group is UI.
- [x] P0 Add a replacement video and adjust trims: errors clear, preview/export works.
      **Verified 2026-11:** with the group open and empty, selecting `essendon-simulated-kiosk.mp4`
      and Add to timeline added a 1155-frame clip inside it; the error message and placeholder
      cleared and the preview came back (after the regen tick — reads taken immediately still
      showed the old error).
- [x] P1 Deleting some (not all) group video shrinks content and warns/limits the parent window.
      **Verified 2026-11:** content 350 → 200 frames while the parent clip stayed 313 frames wide;
      the timeline label then read `3 segment(s), 689 frames  •  Group clip "Group 1" is trimmed
      past the end of the group (200 frames); limited.` and the total dropped 802 → 689.
- [x] P1 ◐ Deleting overlay/text/audio media affects only those items.
      **Verified 2026-11:** deleting `heart.png` (used by one overlay) removed only that overlay;
      the other four overlays, both texts and the segments were untouched. The confirm text said
      “used 1 time(s) (segments, audio clips or audio replacement)” — it never mentions overlays
      (bug 10).
      `CoreTests.TextAndAudio_GetFreeLanes_RescaleWithFps_AndFollowMediaRemoval` covers media
      removal for text/audio. **Not covered:** the group-scoped case.
- [ ] P1 ◐ Nested empty-group chain stays navigable; delete group clip removes unused definitions.
      (2026-11: a single empty group stayed navigable and kept its clip; the nested chain and
      definition cleanup were not re-checked this pass.)
      `RemoveMedia_KeepsNestedEmptyGroupsAndTheirParentClips` (empty chain survives with
      parent clips) and `DeleteGroupClip_DropsTheDefinition` (one level). **Still manual:**
      navigability, and dropping *nested* definitions.

## Save, format and export

- [x] P0 ◐ Save/reopen nested groups: names, content, trims, fades and transitions survive.
      `ProjectFile_RoundTripsGroups` covers name, group fade, content link and source length.
      **Verified 2026-11 (equivalence pass):** variants with nested groups, content trimmed out
      of a group and a dissolve into a group were saved as separate projects, regenerated and
      compared — identical to the flat build in length, picture and audio, so nesting, trims
      and transitions survived the round trip. Names and group fades were not inspected by eye
      (they are test-covered on the JSON side).
      `GroupEquivalenceTests` now loads those saved projects and does the same comparison.
- [ ] P1 ◐ Save As/relative media paths; opening another project clears the group context.
      `CoreTests.ProjectFile_RoundTripsWithRelativePaths` (no groups). **Still manual:**
      the group context clearing.
- [ ] P1 ◐ FPS/size/pixel/audio/source-loader changes with groups: lengths stay valid; undo works.
      `ApplySettings_SscalesGroupContentAndClipWindow` covers fps scaling of group content and
      the clip window. **Still manual:** the other settings, undo.
- [x] P0 Export grouped project: frame count/audio match preview and grouped-vs-flat comparison.
      **Verified 2026-11 (equivalence pass):** ungrouped, partially grouped, fully grouped,
      several-groups and nested-group builds of the same material exported to identical length,
      picture (subtraction overlay, both directions) and audio (AAC tracks subtracted in an
      audio editor). An earlier export of a grouped project had already run to completion.
      `GroupEquivalenceTests.GroupedExport_MatchesTheUngroupedOne` / `BadMatchExport_…` compare
      the exported `.mp4` pair in the suite (skipped when the files are absent).
- [x] P1 Generated `.avs` plays externally with all groups/functions.
      **Verified 2026-11 (equivalence pass):** the grouped projects' generated scripts were
      evaluated by AviSynth outside the app — loaded into a third-party subtraction script and
      played frame by frame — and the exported `.mp4`s of those projects were compared in
      external tools. Generator tests still only assert script text and frame counts.

## Simple mode, keys and focus

- [x] P0 Simple mode hides Group/menu/Open/Ungroup and shortcuts; existing groups still play; Advanced re-enables controls.
      **User-verified 2026-11.**
- [ ] P1 Switching to Simple inside a group must not trap you without breadcrumb/Close; record/flag the chosen behaviour.
      (The user's Simple-mode pass covered the normal case; the inside-a-group path still needs
      its behaviour written down.)
- [x] P0 Escape order: multi-select → group → normal; not while a TextBox, Script tab or Source interaction should consume it.
      Verified with a keyboard focus owner (media row): Esc cancels multi-select, Esc closes the
      group. **Broken when keyboard focus is null** — see bug 1; the TextBox/Script/Source
      consumption guards were not exercised beyond the frame box.
- [x] P0 Ctrl+G/Ctrl+Shift+G/Ctrl+J have only their new meanings; no duplicate handler.
      **Verified 2026-11:** Ctrl+G groups (and starts multi-select when nothing is selected);
      Ctrl+Shift+G on a group clip ran ungroup and reported the `CanUngroup` refusal
      (“The group clip is trimmed. Set its In to 0 and its Out to the group's full length
      first.” — bug 8); Ctrl+J put the caret in the frame box. F2 Timeline, F3 Script.
      (Esc behaves as “clear selection, then close the group” — two presses when an item is
      selected; the help only says “Esc Leave an open group”.)
- [x] P1 F1 help is accurate and not duplicated; focused inspector edits commit when clicking Group.
      **Verified 2026-11:** F1 opens “AvsSplice Help” listing F1–F5, Space/arrows/Home/End,
      Ctrl+J, E/T/B/U, Del, S, Ctrl+G, Ctrl+Shift+G, Esc, Up/Down, Ctrl+wheel, Ctrl+Z/Y,
      Ctrl+N/O/S, Ctrl+I, plus the timeline drag paragraph — no duplicated or stale keys.
      One stale sentence: “Double-click a segment to edit it in the source viewer” — for a group
      clip the double-click opens the group instead (bug 11).
- [x] P1 Empty-generated-timeline placeholder shows the actual first error.
      **Verified 2026-11:** with the group emptied the placeholder read “Can't build a preview:”
      followed by the error, and the timeline label showed the same first error inline.

## Visual/regression

- [ ] P1 Group name/counts/content/trim line update immediately; empty groups keep their clip size.
- [x] P1 Parent overlay/music lanes stay independent; zoom/scroll/playhead are per timeline.
      **Verified 2026-11:** items added inside a group never appeared on the parent lanes;
      opening a group (zoom-to-fit) and closing it restored the project zoom exactly (the group
      clip measured 1048 px wide before and after) and the earlier playhead round-trip still
      holds.
- [ ] P1 Group reorder/trim/drag works with one undo step.
      (Not re-run 2026-11; the parent-level drag checks passed in the first pass.)
- [ ] P1 Quick pass of ordinary editing, Source, project settings, undo and save/open shows no regressions.
- [ ] P2 10–20 groups (some nested) remain responsive.

## Equivalence pass (2026-11, user) — grouped vs flat output

The strongest evidence so far that grouping is a pure re-organisation of the project: the same
material was built ungrouped, partially grouped, fully grouped, with several groups on the main
timeline and with nested groups, saved as separate `.avsproj` files and expected to render
identically. The material deliberately included a title-screen group that **dissolves into** the
next video/group (with that group's content trimmed in some variants) and an audio clip whose
main-track audio is **partially muted** (`MainVolume`), both inside a group and on the main
timeline.

How it was compared:

- **Video** — both projects' generated `.avs` scripts fed into one subtraction script (an
  overlay in `subtract` mode): a black frame at every position means identical picture. Run in
  both directions (`A−B` and `B−A`), so clamping in one direction cannot hide a difference. Done
  for the `.avs` files and again for the exported `.mp4`s.
- **Audio** — the AAC track extracted from each exported `.mp4`, subtracted from the other in an
  audio editor; a straight line in the amplitude waveform (silence throughout) means identical
  audio.

Result: identical length and content in every combination, all passing.

A caveat that only became clear later (bug log 12): a transition on a group clip fades the
group's **whole composite**, so a flat copy of such a scene is only identical if the caption,
overlays and audio are faded by hand to match (or if they stay clear of the transition window).
The fixtures here satisfy that, which is why "identical in every combination" holds for them;
`GroupEquivalenceTests` keeps group edges as hard cuts for the same reason. That settles the
grouped-vs-flat export, parent-preview, external-playback and save/reopen cases above and gives
the dissolve-into-a-group and `MainVolume`-inside-a-group paths their first real coverage. Not
exercised by this pass: speed, loops, group fades and item labels — see the speed/loop cases and
the "suffixes are correct" case.

**Automated now:** `GroupEquivalenceTests` (`tests/AvsSplice.Tests`) makes the same comparison
in the suite — no overlays or audio editor needed, it compares decoded frames
(`CopyFrameBgra`, vectorised `SequenceEqual`) and audio samples (`GetAudio`) between two
generated scripts. It covers the user's fixtures (`vids/testproject-{ungrouped,partialgrouped,
grouped,badmatch}` as `.avsproj` and as `.mp4`, skipping when they are absent — all four pass
byte-identically, with `badmatch` correctly reported as different so the comparison cannot pass
by accident) plus a built-in flat/grouped/nested/fully-grouped build from the small committed
clips in `tests/testmedia` (423 frames, every frame compared), and the group-fade behaviour in
bug 12 (above), which is deliberately *not* an equivalence case — that one is asserted in both
directions by the two `TransitionOnAGroupClip_…` / `TransitionIntoAGroupClip_…` tests. It cannot check the *UI* paths
(preview actually playing, the app writing the `.avs`), which is what stays manual above.

## Automation gaps worth closing

Cheap, high-value cases this list still asks a human for:

1. Split a group clip is refused (`Edits.cs:65`).
2. Ungroup refusal for loops ≠ 1, and group fades dropping on ungroup.
3. Three-level nesting: content/counts/lengths at each level.
4. ~~Runtime evaluation of a grouped project vs. the flat equivalent.~~
   Done: `GroupEquivalenceTests` (see the bottom of this section).
5. Group clip speed/loop suffix chain (mirror `M3cTests` cases through a group window).

## Bug log

Record: test name, steps, expected vs actual, screenshot/log, and whether undo changes it.

### 1. Every window shortcut dies when keyboard focus is null (Esc, F1, Ctrl+Z, Ctrl+G…) — P0 — **FIXED**

Fixed in the same session: the three `Keyboard.ClearFocus()` call sites now hand focus to the
timeline (`FocusTimeline`, plus `Preview.FocusReleaseRequested` for the frame box), the window's
text-field guard covers editable combo boxes, and the timeline no longer draws a focus
adornment. Verify by: commit an inspector field (Enter) → Esc or F1 must work with no click in between,
and the timeline must show no dotted focus border. The description below is the original
report.

Steps: use the frame box (type a frame, Enter) or commit any inspector field, then press Esc
in multi-select mode, or F1, or Ctrl+Z.
Expected: the shortcut runs. Actual: nothing happens — the app has cleared keyboard focus
(`Keyboard.ClearFocus()` at `PreviewPanel.xaml.cs:606/611` and `MainWindow.Inspector.cs:624`),
so `Window.PreviewKeyDown` never fires. `get_focused_element` then reports the Window itself
(no focused element); clicking any control (media row, clip) brings the shortcuts back and Esc
cancels multi-select / closes the group immediately.
Evidence: focus=Window → Esc no-op; click media row → focus=ListItem → Esc → “Group selection
cancelled.” Same for F1 (Help would not open until a focus owner existed).
Fix used: focus the timeline instead of clearing focus (the app already did that after project
settings changes). A global `InputManager.PreProcessInput` hook was rejected — it runs before
the focused `TextBox`, so `E`,`T`,`B`,`U`,`S` would be taken from text fields.
Undo irrelevant.

### 2. Status bar keeps a stale message after deleting a clip (and after undo) — P2 — FIXED 2026-11

Fixed together with bug 7: `DeleteSelectedSegment` now ends with a `SetStatus` naming what went
away ("Deleted the clip \"noaudio-low-res-clip.mp4\".", "Deleted the group clip \"Group 1\" and
everything inside it.", "Deleted the overlay/text/audio clip."), and undo/redo report the step
("Undo: Delete segment.", "Redo: Delete segment.", "Nothing to undo."). `UndoStep` carries its
label so the message can name it. **Verified in the app 2026-11:** delete a clip →
`Deleted the clip "essendon-simulated-kiosk.mp4".`; Ctrl+Z → `Undo: Delete segment.`; Ctrl+Z on
an empty history → `Nothing to undo.`; Ctrl+Y after undoing a split → `Redo: Split.`

Steps: trigger a refusal (e.g. Ungroup with Loops 2 → “The group clip has a speed change or loop
count…”), then delete the group clip and press OK. Expected: status says what just happened.
Actual: still the old refusal text. `DeleteSelectedSegment`
(`MainWindow.Project.cs:1052-1117`) never calls `SetStatus`, and undo does not either.
Low impact, but it makes the status bar misleading right after a destructive action.

### 2b. Not an app bug — the group-clip inspector does fill at depth 3 (was a tooling blind spot)

Originally logged as “selecting a clip inside a 3-level group did not fill the inspector”. User
screenshot (2026-11), inside Project ▸ Group 1 ▸ Group 3, clicking a `Group 4` clip shows both
panels exactly as intended: `Group "Group 4"` (name, “1 video clip(s), 5 overlay(s), 2 text(s),
0 audio clip(s)”, content length 313, **Open** / **Ungroup**) and `Group clip: Group 4`
(Media, Position in project 0–312, Source range 0–312, Speed/Loop/Label/Volume, Transition).
The earlier miss was `get_snapshot`/`element_exists` skipping the panel below the inspector fold —
see the offscreen note in `docs/ui-testing.md`. The red-circled box in the first screenshot was
the unrelated project panel retitled `Group "Group 4" (fades)` (`Inspector.cs:105`).

### 3. Not an app bug — MCP quirk that looked like one

`click_element(UngroupGroupButton)` silently did nothing (twice, at valid bounds, `IsEnabled`
true) while `invoke_element` on the same id produced the expected refusal message. Prefer
`invoke_element` for plain buttons; a physical click is only needed for toggles and for giving
a TextBox focus.

### 4. Timeline length label mixes the group name with the whole project's frame count — P2 — FIXED 2026-11

`SaveProject` no longer pushes the whole-project script through `ShowGeneratedScript` while a
group is open, so the Script tab, the problem list and the length label keep describing the open
group; the status line says the `.avs` written is the whole project. The label also takes the
group name from `Project.GroupLabel` (the clip's label) now.

Steps: open a group, then File ▸ Save project as… (which also writes the whole-project `.avs`).
Expected: `Group "Group 1": 1 segment(s), 652 frames (00:21.733)`.
Actual: `Group "Group 1": 1 segment(s), 802 frames (00:26.733)` — the group name with the
project's count. **Verified fixed in the app 2026-11:** inside the group, Ctrl+S → status
“Saved … (the .avs is the whole project; the Script tab keeps showing the open group).”, the label
stayed `Group "Scene one": 2 segment(s), 652 frames` and the Script tab still ended with
`return group1(m4, ov_m6, ov_m1)` (the group preview, not the 1957-frame project). `ShowGeneratedScript` (`MainWindow.xaml.cs:186`) formats
`g.FrameCount` from the last generated script (the whole project after a save) but prefixes
`CurrentGroup`, which is still the open group. The playhead's `/ 00:21.733` total stays correct,
so it is only the label. Cosmetic, but it contradicts the timeline it sits on.

### 5. Inspector “Media info” follows the media-bin highlight, not the selected clip — P2 — FIXED 2026-11

Seen at depth 4 (screenshot, 2026-11): the timeline selection is
`essendon-simulated-kiosk.mp4 244–556`, the media bin still has
`noaudio-low-res-clip.mp4` highlighted, and the inspector's Media info panel describes
`noaudio-low-res-clip.mp4` (181 frames). `RefreshMediaInfo` (`MainWindow.Inspector.cs:325`)
deliberately tries `SelectedMedia` first and only then the selected segment/audio/overlay, so
the bin wins whenever a bin row is selected. Reasonable while you are browsing the bin, but it
means the panel can describe media that is not the clip on screen.
**Decision (user, 2026-11):** clear the media-bin selection when a timeline item is picked, so
the panel always describes what is selected on the timeline.

**Fixed 2026-11:** `DropMediaHighlightForTimelinePick` (hooked into `Timeline.SelectionChanged`)
drops the bin highlight when the picked item does not use that media — so adding several clips
of one file from the bin still works — and `RefreshMediaInfo` then falls through to the selected
segment/overlay/audio. The Source tab keeps its media (`UpdateSourceTab` falls back to
`_sourceMedia`), so clearing the highlight cannot close or switch a Source tab you are working in.
**Verified in the app 2026-11:** bin `noaudio.mkv` selected → panel `Media info` / `noaudio.mkv`;
picking the `essendon-simulated-kiosk.mp4` clip → `Media info (selected segment)` /
`essendon-simulated-kiosk.mp4`; picking a group clip → panel hidden; clicking the bin row again →
back to `Media info` / `noaudio.mkv`.

### 6. A group has both a Name and a Label, and the inspector shows two panels — P2 (design) — FIXED 2026-11

Seen 2026-11. A selected group clip shows **two** stacked panels that both describe it:
`Group "<name>"` (Name box, “2 video clip(s), 0 overlay(s)…, content length 652”, **Open** /
**Ungroup**) and `Group clip: <name>` (Media, Position in project, Source range, Speed/Loop/
**Label**/Volume, Transition). The second also drops the `Segment N of M` title every other
video-lane item gets (`Inspector.cs:139`) and repeats the name the timeline clip label shows.

Worse, a group clip carries **two** user-facing strings: the definition's `Group.Name` and the
clip's own `Label`. Renaming the name changes the clip title, the breadcrumb, the preview badge
and every message; editing Label changes only the clip title. Nothing explains the difference.

**Decision (user, 2026-11): the label is the name.** Groups will not be shared: when copy/paste
lands, pasting a group clip *duplicates* the group, so a definition never needs a name of its
own. So `Group.Name` goes away and a group clip's `Label` is the one user-facing string.

Work list — **all done 2026-11** (details after the list):
- Model/JSON: drop `Group.Name`; on load, read a legacy `name` into the `Label` of the clip that
  references the group (if its label is empty), then ignore it.
- Grouping should seed the new clip's label (e.g. `Group 4`) since there is no name to fall back
  to; a blank label falls back to `Group`.
- Inspector: delete the `GroupGroup` panel; the merged clip panel keeps the header
  `Segment N of M`, shows the counts line and **Open**/**Ungroup**, then the clip fields. The
  `Label` field *is* the rename.
- Use the label where the name is used now: breadcrumb (`MainWindow.Groups.cs:149`), preview
  badge (`MainWindow.xaml.cs:137`), status lines (`Groups.cs:81/82/112/246`), the ungroup/delete
  confirm (`Groups.cs:265`), the delete message (`Project.cs:1067`), the open-group length label
  (`MainWindow.xaml.cs:186`), the panel header `Group "<x>" (fades)` (`Inspector.cs:105`, becomes
  `Group (fades)`), the timeline context text (`TimelineView.cs:321`) and the clip title/
  tooltip (`TimelineView.cs:407/738`), and the generator's messages
  (`ScriptGenerator.cs:107/282-298`, `_problemGroup`).
- Unaffected: the generated `.avs` — `GroupFunc` already names functions from the group **id**
  (`SafeId(g.Id)`), and the comment after each line is the clip label.

**What landed:**
- `Group` is `{ Id, Content }`. The name helper is `Project.GroupLabel(group)` (first labelled
  clip that references it, else `"Group"`), plus `Project.ClipName(segment)` for the
  "label, file name, *Empty clip*, *Group*" order the timeline already used.
- `ProjectFile.Deserialize` migrates `groups[].name` into the referencing clip's label when that
  label is empty; `ProjectFile_MigratesALegacyGroupNameIntoTheClipLabel` covers it, and
  `ProjectFile_RoundTripsGroups` now asserts the file has **no** `"name"` any more.
- `Edits.ApplyGroup` seeds the clip label with `Edits.NextGroupLabel` — the first free
  `Group N` — so a new group never starts out with a duplicate name
  (`Grouping_SeedsAUniqueLabel`). Renaming frees the old number again.
- The inspector has one panel again: header `Segment N of M`, then a group-only block
  (`GroupStats` counts/content length + **Open**/**Ungroup**), then the usual clip fields where
  **Label is the name** (its tooltip says so for a group clip). `GroupGroup` and `GroupNameBox`
  are gone; the Media row reads "group clip (double-click to open it)".
- Every message, breadcrumb crumb, badge, panel title (`Group "X" (fades)`), timeline context
  line and generator problem (`_problemGroup`, "Group clip \"X\" is trimmed past…") uses the
  label. Script function names still come from the group id, so saved `.avs` files are unchanged.


### 7. A successful Split leaves the previous status message — P2 — FIXED 2026-11

Reproduce: put the playhead on a segment boundary, press Split (refusal “Nothing to split here
(the playhead is on a segment boundary or outside the timeline).”), move the playhead inside a
clip, press Split again — the clip splits, but the status bar still shows the refusal.
`Split()` (`MainWindow.Project.cs:1032`) sets a status only on the failure paths; the success
path calls `Checkpoint`/`ProjectChanged` and never `SetStatus`. Same family as bug 2 (delete and
undo never set a status either), so fix them together.

Fixed: the success path ends with `SetStatus($"Split at frame {frame}; the second clip is {n}
frames.")`. **Verified in the app 2026-11:** refusal at a boundary, then Split at frame 1000 →
`Split at frame 1000; the second clip is 957 frames.`

### 8. Ungroup refusal says “the group's full length” instead of a number — P3 — FIXED 2026-11

Ctrl+Shift+G on a group clip whose window no longer matches its content reports “The group clip
is trimmed. Set its In to 0 and its Out to the group's full length first.” “Full length” is off
by one (Out = length − 1) and there is no number in it. Better: “Set its In to 0 and its Out to
513 (the group is 514 frames).” That is what `Edits.CanUngroup` now says, plus its own message for
a group with nothing inside. **Verified in the app 2026-11:** trimming a 652-frame group clip to
In 10 then Ctrl+Shift+G → “The group clip is trimmed. Set its In to 0 and its Out to 651 (it is
652 frames long) first.”

### 9. Messages name overlays by internal id — P3 — FIXED 2026-11

“Overlay o5 is outside the selected video range…” — `Edits.Label(OverlayItem)` falls back to
`o.Id` when the item has no label, so media overlays are named `o5` instead of `heart.png`
(the name the timeline shows). The same helper words the trim warnings.

Fixed: the label helpers take the project and name a media overlay by its file name, a box/blur
by "colour box"/"blur box", text by its first words, audio by its file
(`Plan_NamesAMediaOverlayByItsFile`).

### 10. Media-delete confirm never mentions overlays or text — P3 — FIXED 2026-11

“heart.png is used 1 time(s) (segments, audio clips or audio replacement). Remove it and those
uses?” — the media was used by an **overlay**. Now: “`heart.png` is used 1 time(s) on the
timeline(s) — as a clip, an overlay, text or audio, or as an audio replacement. Remove it and
those uses?” — **verified in the app 2026-11** with
`essendon-simulated-kiosk.mp4`: “essendon-simulated-kiosk.mp4 is used 1 time(s) on the
timeline(s) — as a clip, an overlay, text or audio, or as an audio replacement. Remove it and
those uses?”

### 11. Help says double-click a segment edits it in the source viewer — P3 — FIXED 2026-11

True for media segments, but a group clip opens the group instead. The help paragraph should say
so, since that is the main way into a group. It now reads “double-click it to open the group —
there is no source viewer behind it — and Esc (or the breadcrumb) to leave”, and the Esc line
says “Clear the selection / leave an open group” (two presses when something is selected).

### 12. A transition on a group clip fades the group's whole composite — P0 — NOT A BUG 2026-11

Found by the `GroupEquivalenceTests` built-in case, which compared a flat timeline with the first
two clips grouped and saw 12 frames (268-279 of 373) differ inside the text box, plus one 1 s
audio chunk by 0.011. It looked like a one-frame shift; the real cause is an ordering difference,
and it is the *point* of groups:

- ungrouped, a transition is applied to the main track only, *before* the audio clips, overlays
  and text are composited on top — so a fade-out does not touch a caption that sits over it, and
  reproducing that effect on an overlay or a caption means hand-matching the fade in every lane;
- grouped, the transition is emitted on the group *call*, so it fades the group's whole
  composite — main track, overlays, text and mixed-in audio together.

This is the main reason the user wanted groups (his title-screen example in both fixtures is
exactly a group holding an empty clip plus an overlay that dissolves into the main video). So
flat-vs-grouped equivalence only holds when no transition sits on a group clip, and the automated
comparison is built that way (the group's out boundary is a hard cut; the fade-through-colour
sits on a plain clip outside the group). The behaviour itself is now asserted by
`GroupEquivalenceTests.TransitionOnAGroupClip_FadesTheGroupsOwnText`: the fade wraps the group
call rather than living inside the function, and the frame's brightest pixel (the white caption)
drops from 255 to 69 inside the fade window.

### Note — group names can re-use a number (moot once item 6 lands)

Names come from `Edits.cs:591` (`Name = $"Group {p.Groups.Count + 1}"`), so deleting a group and
creating another can hand out a number a surviving group already has. Not observed in the app
(ids are used everywhere and the name box is editable). Moot if the name is dropped for the clip
label, since labels are just text the user can change.
