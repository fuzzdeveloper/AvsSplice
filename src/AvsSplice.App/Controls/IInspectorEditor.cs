// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core.Model;

namespace AvsSplice.App.Controls;

/// <summary>Live editor context and operations used by the inspector. No window or child controls cross this boundary.</summary>
internal interface IInspectorEditor
{
    Project Project { get; }
    Timeline CurrentTimeline { get; }
    Group? CurrentGroup { get; }
    bool SimpleMode { get; }
    Segment? SelectedSegment { get; }
    OverlayItem? SelectedOverlay { get; }
    TextItem? SelectedText { get; }
    AudioClip? SelectedAudio { get; }
    MediaItem? SelectedMedia { get; }
    TimelineSel Selection { get; }
    bool MultiSelectMode { get; }
    IReadOnlyCollection<TimelineSel> MultiSelection { get; }
    int Playhead { get; }
    void Checkpoint(string label, string? key);
    void ProjectChanged();
    void SetStatus(string text);
    void FocusTimeline();
    void GroupSelection();
    void OpenGroup();
    void Ungroup();
    void ProjectSettings();
    void ProjectCustomCode();
    void ItemCustomCode();
    bool MoveMotion(IPositionMotion item, int x, int y, string label);
    void ToggleMotion(IPositionMotion item, bool on, Func<bool>? confirm);
    void AddKeyframe(IPositionMotion item);
    void DeleteKeyframe(IPositionMotion item);
    void SeekKeyframe(IPositionMotion item, bool next);
    void ChangeEasing(IPositionMotion item, KeyframeEasing easing);
}
