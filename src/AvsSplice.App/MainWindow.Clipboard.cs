// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Windows;
using AvsSplice.App.Controls;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>
/// Copy/paste/duplicate of timeline items. The clipboard is in-process (one <see cref="TimelineClip"/>)
/// and survives opening another project, so items can be copied between projects; Core resolves
/// the media by path and rescales frames when the projects use different frame rates.
/// </summary>
public partial class MainWindow
{
    private TimelineClip? _clipboard;

    private void UpdateClipboardMenu()
    {
        var (kind, _) = Timeline.Selection;
        bool hasItem = kind != TimelineItemKind.None && !Timeline.MultiSelectMode;
        bool overlayRefused = _clipboard?.Kind == TimelineClipKind.Overlay && SimpleMode;
        EditCopy.IsEnabled = EditCut.IsEnabled = EditDuplicate.IsEnabled = hasItem;
        EditPaste.IsEnabled = _clipboard != null && !_matchFirstClip && !overlayRefused;
        UpdateSplitBySceneMenu();
    }

    private static TimelineClipKind ClipboardKind(TimelineItemKind kind) => kind switch
    {
        TimelineItemKind.Segment => TimelineClipKind.Segment,
        TimelineItemKind.Overlay => TimelineClipKind.Overlay,
        TimelineItemKind.Text => TimelineClipKind.Text,
        TimelineItemKind.Audio => TimelineClipKind.Audio,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static TimelineItemKind TimelineKind(TimelineClipKind kind) => kind switch
    {
        TimelineClipKind.Segment => TimelineItemKind.Segment,
        TimelineClipKind.Overlay => TimelineItemKind.Overlay,
        TimelineClipKind.Text => TimelineItemKind.Text,
        _ => TimelineItemKind.Audio,
    };

    /// <summary>Copies the selected item (Ctrl+C). Returns false when there is nothing to copy.</summary>
    private bool CopySelection(bool quiet = false)
    {
        var (kind, index) = Timeline.Selection;
        if (kind == TimelineItemKind.None)
        {
            if (!quiet) SetStatus("Select a timeline item first.");
            return false;
        }
        if (Timeline.MultiSelectMode)
        {
            if (!quiet) SetStatus("Copying a group selection is not supported: select one item and copy that.");
            return false;
        }
        if (kind == TimelineItemKind.Overlay && SimpleMode)
        {
            if (!quiet) SetStatus("Overlays are hidden in Simple mode.");
            return false;
        }
        try
        {
            _clipboard = Edits.CopyClip(_project, CurrentTimeline, ClipboardKind(kind), index);
        }
        catch (ArgumentOutOfRangeException)
        {
            if (!quiet) SetStatus("Nothing to copy at that position.");
            return false;
        }
        UpdateClipboardMenu();
        if (!quiet) SetStatus($"Copied {DescribeItem(kind, index)}. Ctrl+V pastes it.");
        return true;
    }

    private void PasteClipboard()
    {
        if (_clipboard is not { } clip)
        {
            SetStatus("Nothing to paste: copy a timeline item first (Ctrl+C).");
            return;
        }
        if (!EnsureFormatDecided("Pasting a copied item")) return;
        if (clip.Kind == TimelineClipKind.Overlay && SimpleMode)
        {
            SetStatus("Overlays are hidden in Simple mode. Switch to Advanced mode to paste it.");
            return;
        }
        if (Edits.PasteProblem(_project, clip) is { } problem)
        {
            SetStatus(problem);
            return;
        }
        Checkpoint(PasteLabel(clip));
        var pasted = Edits.Paste(_project, CurrentTimeline, clip, Timeline.Playhead);
        AfterPasted(pasted, "Pasted");
    }

    /// <summary>Copies and removes the selected item as one undo step (Ctrl+X).</summary>
    private void CutSelection()
    {
        if (!CopySelection(quiet: true))
        {
            SetStatus("Select a timeline item to cut.");
            return;
        }
        DeleteSelectedSegment(cut: true);
    }

    /// <summary>Copies the selected item immediately after itself without touching the clipboard (Ctrl+D).</summary>
    private void DuplicateSelection()
    {
        var (kind, index) = Timeline.Selection;
        if (kind == TimelineItemKind.None)
        {
            SetStatus("Select a timeline item to duplicate.");
            return;
        }
        if (Timeline.MultiSelectMode)
        {
            SetStatus("Duplicating a group selection is not supported: select one item and duplicate that.");
            return;
        }
        if (!EnsureFormatDecided("Duplicating a timeline item")) return;
        if (kind == TimelineItemKind.Overlay && SimpleMode)
        {
            SetStatus("Overlays are hidden in Simple mode.");
            return;
        }

        TimelineClip clip;
        try
        {
            clip = Edits.CopyClip(_project, CurrentTimeline, ClipboardKind(kind), index);
        }
        catch (ArgumentOutOfRangeException)
        {
            SetStatus("Nothing to duplicate at that position.");
            return;
        }
        if (Edits.PasteProblem(_project, clip) is { } problem)
        {
            SetStatus(problem);
            return;
        }
        Checkpoint(DuplicateLabel(clip));
        var pasted = Edits.Duplicate(_project, CurrentTimeline, clip,
            kind == TimelineItemKind.Segment ? index : 0);
        AfterPasted(pasted, "Duplicated");
    }

    private void AfterPasted(PastedItem pasted, string verb)
    {
        Timeline.Selection = new TimelineSel(TimelineKind(pasted.Kind), pasted.Index);
        Timeline.Playhead = pasted.Start;
        _modeFrames[PreviewMode.Timeline] = pasted.Start;
        ProjectChanged();
        SetStatus($"{verb} {DescribePasted(pasted)} at " +
                  $"{Timecode.Format(_project.Settings.Fps.SecondsFor(pasted.Start))}.");
        UpdateClipboardMenu();
    }

    private string DescribeItem(TimelineItemKind kind, int index) => kind switch
    {
        TimelineItemKind.Segment when index >= 0 && index < CurrentTimeline.Main.Count => DescribeClip(index),
        TimelineItemKind.Overlay => "the overlay",
        TimelineItemKind.Text => "the text",
        TimelineItemKind.Audio => "the audio clip",
        _ => "the item",
    };

    private string DescribePasted(PastedItem pasted) => pasted.Kind switch
    {
        TimelineClipKind.Segment when pasted.Index >= 0 && pasted.Index < CurrentTimeline.Main.Count =>
            DescribeClip(pasted.Index),
        TimelineClipKind.Overlay => "the overlay",
        TimelineClipKind.Text => "the text",
        _ => "the audio clip",
    };

    private string DescribeClip(int index)
    {
        var seg = CurrentTimeline.Main[index];
        return seg.IsGroup
            ? $"the group clip \"{_project.ClipName(seg)}\""
            : $"the clip \"{_project.ClipName(seg)}\"";
    }

    private static string PasteLabel(TimelineClip clip) =>
        clip.Kind == TimelineClipKind.Segment && clip.Segments[0].IsGroup ? "Paste group"
        : clip.Kind switch
        {
            TimelineClipKind.Segment => "Paste segment",
            TimelineClipKind.Overlay => "Paste overlay",
            TimelineClipKind.Text => "Paste text",
            _ => "Paste audio clip",
        };

    private static string DuplicateLabel(TimelineClip clip) =>
        clip.Kind == TimelineClipKind.Segment && clip.Segments[0].IsGroup ? "Duplicate group"
        : clip.Kind switch
        {
            TimelineClipKind.Segment => "Duplicate segment",
            TimelineClipKind.Overlay => "Duplicate overlay",
            TimelineClipKind.Text => "Duplicate text",
            _ => "Duplicate audio clip",
        };

    private void OnCopyTimelineItem(object sender, RoutedEventArgs e) => CopySelection();
    private void OnPasteTimelineItem(object sender, RoutedEventArgs e) => PasteClipboard();
    private void OnCutTimelineItem(object sender, RoutedEventArgs e) => CutSelection();
    private void OnDuplicateTimelineItem(object sender, RoutedEventArgs e) => DuplicateSelection();
}
