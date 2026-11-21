# Next steps (picked up later)

Status: M3c (speed, loop, crop, blur box, plus the UI feedback round) is done and tested
by the user (last commit `ae1b24b`). The next milestone is **M4: custom code**, still to be
planned. See `docs/design.md` → *Custom code – four insertion points*, *Milestones* and
*Possible future changes*.

## M4 scope (as agreed so far)

Custom code at the four insertion points:

1. **Global block**: functions, `LoadPlugin` and `Import()`, placed near the top of the script.
2. **Custom source**: any expression that returns a clip (e.g. `wowText()`), usable on a
   track like a media file.
3. **Custom effect**: a snippet applied to a segment/item, with `last` being that clip.
4. **Post-process**: code added just before `return`.

Plus **plugin management**. The code boxes are **plain text** (no highlighting or
autocomplete; those are listed under *Possible future changes*).

Proposed split, as for M3c: **M4a** model + generator + tests, then **M4b** UI.

## Questions for the user (answer before planning M4)

1. **Where does custom code apply?** Should custom effects work only on video segments,
   or also on overlays, text and audio clips? Are time-limited custom effects wanted
   (like the blur box, but with your own code over a frame range on an overlay lane)?
2. **Effect parameters:** should named parameters be editable in the inspector now
   (e.g. `strength=5` shown as a field), or is plain code enough for a first version?
3. **Plugin management:** what does it need to do? Options range from a list of
   `LoadPlugin` paths, to detecting AviSynth's plugin/autoload folders, to checking
   which filters are available (the host can ask AviSynth for its function list).
4. **Errors in custom code:** is showing them on the Script tab and in the status bar
   enough, or should the error also point at the timeline item it came from?
5. **Code box:** a plain `TextBox` (no new dependency) or AvalonEdit (one MIT NuGet
   package: line numbers, proper undo, search, and highlighting later if wanted)?
   Separately: read-only highlighting of the generated Script tab is cheap and
   needs no library. Wanted?

## Known technical point for M4

- Generated helper variable names (`d`, `aN`, `tN`, `sN`, `mN`, `oN`, `pN`…) could
  clash with variables in the user's code. They probably need namespacing, e.g. a
  prefix, or to be documented as reserved.

## Other open items (from `todo-from-user.txt`, only when the user asks)

- Copy/paste on the timeline (e.g. duplicate a text with the same properties).
- Dark theme for the top half of the app.
- UI polish list: inspector and timeline consistency across item kinds, a Source tab
  instead of the Timeline/Source buttons, rethinking "Import…"/"Add to timeline",
  Out vs Length.
- The user's question: why `ConvertAudioToFloat`?
- Found during M3c:
  - Ctrl+Z / Edit→Undo while an inspector text box has focus undoes that box's typing,
    not the last project edit.
  - The segment inspector is one column (the crop boxes are cramped); the other
    inspectors are two columns.
  - The bin's right-click "Add as overlay" / "Add audio only" duplicate items in the
    "Add ▾" menu (may be fine).
  - Test data: `vids/m2b-smoke.avsproj` has a segment going to frame 248, but its clip
    has only 181 frames.
