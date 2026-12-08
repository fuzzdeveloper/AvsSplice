// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.App.Controls;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

public partial class MainWindow : IInspectorEditor
{
    private Segment? SelectedSegment =>
        Timeline.SelectedIndex >= 0 && Timeline.SelectedIndex < CurrentTimeline.Main.Count
            ? CurrentTimeline.Main[Timeline.SelectedIndex] : null;

    private OverlayItem? SelectedOverlay =>
        !SimpleMode && Timeline.Selection is { Kind: TimelineItemKind.Overlay, Index: var i } && i < CurrentTimeline.Overlays.Count
            ? CurrentTimeline.Overlays[i] : null;

    private TextItem? SelectedText =>
        Timeline.Selection is { Kind: TimelineItemKind.Text, Index: var i } && i < CurrentTimeline.Texts.Count
            ? CurrentTimeline.Texts[i] : null;

    private AudioClip? SelectedAudio =>
        Timeline.Selection is { Kind: TimelineItemKind.Audio, Index: var i } && i < CurrentTimeline.Audio.Count
            ? CurrentTimeline.Audio[i] : null;

    private void RefreshInspector()
    {
        Inspector.RefreshInspector();
        RefreshPreviewDragTarget();
    }

    private void RefreshMediaInfo() => Inspector.RefreshMediaInfo();

    Project IInspectorEditor.Project => _project;
    Timeline IInspectorEditor.CurrentTimeline => CurrentTimeline;
    Group? IInspectorEditor.CurrentGroup => CurrentGroup;
    bool IInspectorEditor.SimpleMode => SimpleMode;
    Segment? IInspectorEditor.SelectedSegment => SelectedSegment;
    OverlayItem? IInspectorEditor.SelectedOverlay => SelectedOverlay;
    TextItem? IInspectorEditor.SelectedText => SelectedText;
    AudioClip? IInspectorEditor.SelectedAudio => SelectedAudio;
    MediaItem? IInspectorEditor.SelectedMedia => SelectedMedia;
    TimelineSel IInspectorEditor.Selection => Timeline.Selection;
    bool IInspectorEditor.MultiSelectMode => Timeline.MultiSelectMode;
    IReadOnlyCollection<TimelineSel> IInspectorEditor.MultiSelection => Timeline.MultiSelection;
    int IInspectorEditor.Playhead => Timeline.Playhead;
    void IInspectorEditor.Checkpoint(string label, string? key) => Checkpoint(label, key);
    void IInspectorEditor.ProjectChanged() => ProjectChanged();
    void IInspectorEditor.SetStatus(string text) => SetStatus(text);
    void IInspectorEditor.FocusTimeline() => FocusTimeline();
    void IInspectorEditor.GroupSelection() => GroupCommand();
    void IInspectorEditor.OpenGroup() => OnOpenGroup(this, new());
    void IInspectorEditor.Ungroup() => OnUngroup(this, new());
    void IInspectorEditor.ProjectSettings() => OnProjectSettings(this, new());
    void IInspectorEditor.ProjectCustomCode() => OpenProjectCustomCode();
    void IInspectorEditor.ItemCustomCode() => OnEditItemCustomCode(this, new());
    bool IInspectorEditor.MoveMotion(IPositionMotion item, int x, int y, string label) => MoveSelectedMotion(item, x, y, label);
    void IInspectorEditor.ToggleMotion(IPositionMotion item, bool on, Func<bool>? confirm) => ToggleMotion(item, on, confirm);
    void IInspectorEditor.AddKeyframe(IPositionMotion item) => AddMotionKeyframe(item);
    void IInspectorEditor.DeleteKeyframe(IPositionMotion item) => DeleteMotionKeyframe(item);
    void IInspectorEditor.SeekKeyframe(IPositionMotion item, bool next) => SeekMotionKeyframe(item, next);
    void IInspectorEditor.ChangeEasing(IPositionMotion item, KeyframeEasing easing) => ChangeMotionEasing(item, easing);
}
