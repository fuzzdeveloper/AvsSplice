# AvsSplice: your first edit in Simple Mode

Trim away unwanted footage, join several videos, and export a finished MP4. This guide assumes **Simple Mode is already enabled**; no scripting or Advanced Mode is needed.

**The workflow:** Import → choose what to keep → assemble the timeline → preview → save → export.

## In this folder

Practice with the three supplied videos: [ClipBright.mp4](videos/ClipBright.mp4), [ClipEditorial.mp4](videos/ClipEditorial.mp4), and [ClipNocturne.mp4](videos/ClipNocturne.mp4). Each is 15 seconds long, at 1920 × 1080 and 30 frames per second (fps). **They have no audio**, so a silent preview or export is normal.

Want to see the result first? To inspect the finished edit, open [First-edit.avsproj](videos/First-edit.avsproj) in AvsSplice. Keep the project beside the three original videos so it can find them.

## 1. Find your way around

![Simple Mode with the finished example; numbered areas are explained below.](images/01-simple-mode.png)

1. **Media bin, left:** the files available to your project. Importing a file does not automatically put it in your movie.
2. **Viewer, centre:** **Preview** plays the assembled movie; **Source** lets you examine an original clip and choose a portion to use. Playback controls sit below the picture.
3. **Inspector, right:** settings for the selected timeline clip, followed by project settings. Click a clip to see its **In**, **Out**, and other properties.
4. **Timeline, bottom:** the movie plays from left to right along the **Video** row. The red line is the **playhead**, showing the current position. Text and Audio rows can be left empty for this guide.
5. **Export video…:** creates a playable video from the timeline.

A **segment** is one use of a video on the timeline. Splitting a segment makes two editable pieces; both still refer to the same original file. These edits do **not** overwrite your source videos.

### Play, pause, and find a moment

- Click **▶** to play; click it again to pause.
- Click the seek bar below the picture to jump, or click the timeline ruler to move the playhead in the assembled movie.
- Use **◀|** and **|▶** to step one frame backward or forward when choosing a precise cut.
- Click **Zoom to fit** above the timeline whenever you want to see the entire edit.

**Seconds versus frames:** Simple Mode's inspector timing fields use seconds. The small number box beside the playback buttons still uses **frame numbers**, starting at zero; the time display alongside it shows elapsed time. To jump precisely, type a frame number in that box and press **Enter**, then wait for the picture to update. At this example's 30 fps, frame `60` is 2 seconds. Source marks and some timeline labels also show frame numbers.

## 2. Import your videos

1. Start with an empty project, or choose **File → New** (`Ctrl+N`). If Project settings opens, use **1920 × 1080** and **30 fps** for these examples, then accept the dialog. Matching the first video also gives the correct format for these files.
2. Click **Import** at the bottom of the media bin, or press `Ctrl+I`.
3. Select the three sample MP4s in this folder and click **Open**. You can select them together using Ctrl-click.
4. Wait for any **Indexing…** messages to finish. First-time opening can take longer than subsequent opens.

You should now see all three filenames in the bin. The timeline is still empty: next you will choose what to add.

## 3. Trim the beginning and end

### Choose a range before adding a clip

1. **Double-click `ClipBright.mp4` in the bin.** It opens in **Source**.
2. Find the first frame you want to keep and click **Set in** below the viewer.
3. Find the last frame you want to keep and click **Set out**.
4. Click **Add to timeline below the Source viewer**. This adds only the marked portion. The similarly named button under the media bin adds the whole file instead.
5. Click **Preview**, or press `F2`, to see the result on the timeline. Click **Zoom to fit**.

**To reproduce the example exactly:** jump to frame `60`, wait for the picture to update, then click **Set in**. Jump to frame `359`, wait again, then click **Set out**. Add this range to the timeline. It keeps exactly 10 seconds, from 2 seconds into the original until just before 12 seconds.

![Source viewer showing ClipBright with In 60, Out 359, and a ten-second range, ready to add.](images/02-source-trim.png)

*Source shows the original clip. Marking a range alone does not change the movie—you must add it, or update an existing segment.*

### Adjust a clip that is already on the timeline

Click the segment in the **Video** row, then use **Source range** in the inspector:

- Increase **In** to remove more from the beginning.
- Decrease **Out** to remove more from the end.
- Press **Enter** after changing a field. **Length** updates automatically; it is calculated for video segments, not a duration field you type into.

![Inspector for the ten-second Bright segment: In 2.00, Out 11.97, Length 10.00.](images/03-inspector-trim.png)

**In and Out refer to the original source**, not the segment's location in your movie. **Start** shows its position in the assembled movie. Out includes the final kept frame, which is why the ten-second example displays `2.00` to `11.97`, rather than `2.00` to `12.00`.

For visual retrimming, right-click the timeline segment and choose **Edit in source viewer**. Set new marks, then click **Update segment**, not Add to timeline; Add creates another segment. Return to Preview with `F2`.

## 4. Cut out a section from the middle

To remove a section, split at both ends and delete the unwanted piece:

1. In **Preview**, position the playhead at the **start** of the unwanted section.
2. Click **Split [Ctrl+K]** above the timeline, or press `Ctrl+K`.
3. Move to the **end** of the unwanted section and split again.
4. Click the middle piece in the **Video** row. The selected piece has a light outline; check its length in the inspector.
5. Click **Delete [Del]** above the timeline. The remaining video closes up automatically—there is no gap to fill.

**Practice on the ten-second Bright segment:** split at timeline frame `120` (4 seconds), then frame `180` (6 seconds). Select and delete the two-second middle piece. You now have **two four-second pieces**, eight seconds in total.

![Timeline after the two splits; the outlined two-second middle piece is selected for deletion.](images/04-remove-middle.png)

The time here is **timeline time**. Since the Bright segment already started two seconds into the source, this removes source seconds 6–8, not source seconds 4–6.

**Made a mistake?** Use **Edit → Undo** (`Ctrl+Z`), or **Edit → Redo** (`Ctrl+Y`). If a text field still has focus, click the timeline first so the shortcut applies to the edit rather than the text.

## 5. Splice several videos together

1. Select the **last Bright piece on the timeline**.
2. Single-click **`ClipEditorial.mp4` in the media bin**, then click the bin's **Add to timeline** button. It is inserted after the selected video segment.
3. With the new Editorial segment selected, set its inspector **Out** to `7.97` and press Enter. Leave **In** at `0.00`. Its length becomes eight seconds.
4. Single-click **`ClipNocturne.mp4` in the bin** and click **Add to timeline**. It follows Editorial.
5. Set Nocturne's **In** to `3.00` and **Out** to `10.97`, pressing Enter after each. It also becomes eight seconds long.
6. Click **Zoom to fit**, return to the beginning, and play the sequence in **Preview**.

**Insertion rule:** new video goes immediately after the selected video segment, or at the end if none is selected. To insert between two clips, select the earlier one first. You can use the same source file more than once.

Your finished timeline should match the overview screenshot:

| Timeline position | Video segment | Length |
| --- | --- | --- |
| 0–4 seconds | First Bright piece | 4 seconds |
| 4–8 seconds | Second Bright piece | 4 seconds |
| 8–16 seconds | Editorial | 8 seconds |
| 16–24 seconds | Nocturne | 8 seconds |

### Change the order

Drag a video segment **by its body**, not its edge, to the desired join on the Video row, then release at the insertion marker. This reorders whole segments; it does not leave empty space. Preview the new joins afterwards, or Undo to restore the previous order.

### Optional finishing touches

The example uses plain **Cut** joins. For a softer join, select the **earlier** segment, then choose **Dissolve (overlap)** under **Transition to next segment** and enter a short duration, such as `0.50` seconds. Dissolves overlap clips, so they shorten the total movie. Leave Type as Cut to keep the example at 24 seconds.

For a gentle beginning or ending, set the Project panel's **Fade in** or **Fade out** to `0.50` seconds; leave the colour black. Zero means no fade.

For your own footage with sound, a segment's inspector **Volume** changes its exported audio: `1` is unchanged, `0.5` is half level, and `0` mutes it. The speaker and volume controls under the viewer affect **preview listening only**.

## 6. Save the editable project

1. Press `Ctrl+S`, or choose **File → Save**.
2. Choose a folder and a project name, such as `My-first-edit.avsproj`.
3. Save again after making further changes. An asterisk (`*`) in the window title indicates unsaved edits.

The **`.avsproj` project** stores your editable decisions, not copies of your videos. Keep the original media available; when moving the project, keep the media with it. Reopen the project using **File → Open** (`Ctrl+O`).

Saving also creates an `.avs` companion file automatically. You do not need to open or edit it for this workflow. **Saving is not exporting:** send someone the exported MP4 to watch, not just the project file.

## 7. Export a finished MP4

1. Check the movie in **Preview**, especially each join and the ending, then save the project.
2. Click **Export video…** above the timeline, or press `Ctrl+E`.
3. In **Save as**, choose an output folder and an `.mp4` filename. Use the **…** button to browse. Choose a new name—do not overwrite an original video.
4. A straightforward starting point is **Quality (CRF): 20** and **x264 preset: medium**, as shown below.
   - **Lower CRF = higher quality and usually a larger file.** Higher CRF makes smaller files with more visible loss.
   - **medium** balances encoding time and compression. A faster preset can finish sooner but usually produces a larger file at a similar quality setting.
5. Click **Export** and wait for **Finished**. Use **Details** if you need to inspect progress messages or an error.

![Simple Mode export settings: CRF 20, medium preset, and an MP4 output filename.](images/05-export.png)

Simple Mode exports the **whole timeline** as MP4 with H.264 video (x264) and AAC audio. Source In/Out marks choose what you add to the movie; they do not restrict export to that range. Output size and frame rate follow the project settings.

![Successful export with a Finished message, Play, and Show in folder buttons.](images/06-export-complete.png)

6. Click **Play** to check the exported file, or **Show in folder** to find it. Check the beginning, each cut, the ending, and sound if your sources have any. The example should run for **24 seconds**.

If you edit while the export window is open, close it and reopen it before exporting the revised version: that window uses the composition as it was when opened. To export again after success, close the completed window and open Export video again.

## Quick reference and common snags

| Task | Action |
| --- | --- |
| Import media | `Ctrl+I` |
| Return to timeline Preview | `F2` |
| Split at the playhead | `Ctrl+K` or Split button |
| Remove a selected piece | Click it on the timeline, then Delete button |
| Undo / redo an edit | `Ctrl+Z` / `Ctrl+Y` with focus outside a text field |
| Save project / open project | `Ctrl+S` / `Ctrl+O` |
| Export movie | `Ctrl+E` |
| See the entire timeline | Zoom to fit |

- **“I imported it, but it isn't in my movie.”** Select it in the bin and add it to the timeline. Import and Add are separate steps.
- **“I trimmed it, but export still shows the old footage.”** If you edited in Source, click Update segment. Merely setting marks does not alter an existing segment.
- **“Split did nothing.”** Make sure you are in Preview, not Source, and the playhead is inside a segment rather than exactly on a join.
- **“Delete wants to remove media and its uses.”** Cancel: you selected a bin item, not just a timeline piece. Click the unwanted piece on the Video row, then use the timeline Delete button.
- **“There is no sound.”** These three samples are silent. With other files, check whether the source has audio, the segment Volume, and the preview mute/volume controls.
- **“My picture has black bars.”** Fit scaling preserves the entire picture. Fill crops to cover the output; Stretch can distort it. Choose in the selected segment's Scaling field.
- **“A source is missing or won't load.”** Keep the original file available. For missing media, double-click its bin entry to locate it. Read the status message for loading errors; export will not repair an unavailable source.
