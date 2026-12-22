// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using System.Windows;
using AvsSplice.App.Dialogs;
using AvsSplice.App.Controls;
using AvsSplice.Core;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

public partial class MainWindow
{
    /// <summary>The selected main-track clip if it is a split-by-scene candidate.</summary>
    private Segment? SceneSplitTarget
    {
        get
        {
            if (Timeline.MultiSelectMode || Timeline.Selection is not { Kind: TimelineItemKind.Segment, Index: var i })
                return null;
            var tl = CurrentTimeline;
            if (i < 0 || i >= tl.Main.Count) return null;
            var seg = tl.Main[i];
            if (seg.IsGroup || seg.IsBlank || seg.Loops > 1) return null;
            if (_project.FindMedia(seg.MediaId) is not { Kind: MediaKind.Video } media) return null;
            return File.Exists(media.Path) ? seg : null;
        }
    }

    private void UpdateSplitBySceneMenu() =>
        EditSplitByScene.IsEnabled = !_matchFirstClip && SceneSplitTarget != null;

    private void OnSplitByScene(object sender, RoutedEventArgs e)
    {
        if (!EnsureFormatDecided("Split by scene")) return;
        if (SceneSplitTarget is not { } seg)
        {
            SetStatus("Select a video clip on the timeline first (groups, blanks, images and looped clips cannot be scene-split).");
            return;
        }
        if (_project.FindMedia(seg.MediaId) is not { } media) return;
        if (Tools.Ffmpeg is not { } ffmpeg)
        {
            SetStatus("Split by scene needs ffmpeg. Set its path in Options or put ffmpeg.exe beside the app.");
            return;
        }
        var tl = CurrentTimeline;
        int index = tl.Main.IndexOf(seg);
        if (index < 0) return;

        // Scan the clip's trimmed source range (one normalized frame before In so a cut just
        // after In still has its preceding frame, through Out inclusive).
        var fps = _project.Settings.Fps;
        var (scanStart, scanDuration) = SceneDetection.TrimmedScanRange(fps, seg.In, seg.Out);

        Preview.Stop();
        var dlg = new SplitBySceneDialog(ffmpeg, media.Path, media.IsScript, media.FileName, scanStart, scanDuration) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Timestamps is not { } times) return;
        if (tl.Main.Count <= index || !ReferenceEquals(tl.Main[index], seg)) return;

        var sourceFrames = times
            .Select(t => SceneDetection.FrameForTime(t, fps))
            .Where(f => f > seg.In && f <= seg.Out)
            .Distinct()
            .OrderBy(f => f)
            .ToList();
        int maxDisplayed = seg.In + seg.SourceOffsetAt(Math.Max(0, seg.Length - 1));
        if (!sourceFrames.Any(f => f <= maxDisplayed))
        {
            SetStatus("No scene changes found in the selected clip at this sensitivity.");
            return;
        }

        Checkpoint("Split by scene");
        Timeline.ClearMultiSelection();
        int cuts = Edits.SplitSegmentAtSourceFrames(_project, tl, index, sourceFrames);
        if (cuts == 0)
        {
            _history.DiscardLastCheckpoint();
            SetStatus("No scene changes found in the selected clip at this sensitivity.");
            return;
        }
        Timeline.Selection = new TimelineSel(TimelineItemKind.Segment, index);
        ProjectChanged();
        SetStatus($"Split by scene into {cuts + 1} clips ({cuts} cut{(cuts == 1 ? "" : "s")}).");
    }
}
