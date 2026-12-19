// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Windows;
using System.Windows.Controls;
using AvsSplice.App.Controls;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

public partial class MainWindow
{
    /// <summary>One open group, with the parent timeline's view to restore when it closes.</summary>
    private sealed record GroupLevel(string GroupId, int Playhead, double PixelsPerFrame, double Scroll);

    private readonly List<GroupLevel> _levels = [];
    /// <summary>Last view of each timeline ("" = project, else group-id path), so undo can restore it.</summary>
    private readonly Dictionary<string, UndoView> _savedViews = new(StringComparer.Ordinal);

    private Group? CurrentGroup => _levels.Count > 0 ? _project.FindGroup(_levels[^1].GroupId) : null;

    /// <summary>The timeline the editor is working on: the project's, or the open group's contents.</summary>
    private Timeline CurrentTimeline => CurrentGroup?.Content ?? _project.Timeline;

    /// <summary>The open group ids, root-first ("g1/g2"), used by undo/redo to restore the view.</summary>
    private string CurrentGroupPath => string.Join("/", _levels.Select(l => l.GroupId));

    private UndoView CurrentView => new(Timeline.Playhead, Timeline.PixelsPerFrame, Timeline.ScrollFrames);
    private void SaveCurrentView() => _savedViews[CurrentGroupPath] = CurrentView;

    /// <summary>Opens exactly the groups on <paramref name="path"/> that still exist in the project.</summary>
    private void SetGroupPath(string path)
    {
        var old = _levels.ToList();
        _levels.Clear();
        var ids = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var tl = _project.Timeline;
        for (int i = 0; i < ids.Length; i++)
        {
            string id = ids[i];
            var g = _project.FindGroup(id);
            if (g == null || !tl.Main.Any(s => s.GroupId == id)) break;
            string parentPath = string.Join("/", ids.Take(i));
            if (_savedViews.TryGetValue(parentPath, out var view))
                _levels.Add(new GroupLevel(id, view.Playhead, view.PixelsPerFrame, view.Scroll));
            else
                // Reuse the parent view saved when the group was entered; otherwise fit on close.
                _levels.Add(old.FirstOrDefault(l => l.GroupId == id) ?? new GroupLevel(id, 0, 0, 0));
            tl = g.Content;
        }
    }

    // ---- Opening and closing groups ---------------------------------------------------

    private void OpenGroup(Segment clip, int clipIndex)
    {
        if (SimpleMode)
        {
            SetStatus("Switch to Advanced mode to edit groups.");
            return;
        }
        if (_project.FindGroup(clip.GroupId) == null)
        {
            SetStatus("This group's definition is missing.");
            return;
        }
        EnterGroup(clip, clipIndex);
    }

    private void EnterGroup(Segment clip, int clipIndex)
    {
        var g = _project.FindGroup(clip.GroupId)!;
        SaveCurrentView();
        var (starts, _) = CurrentTimeline.LayoutMain();
        int offset = clipIndex >= 0 && clipIndex < starts.Length ? starts[clipIndex] : 0;
        int parentFrame = Timeline.Playhead;
        _levels.Add(new GroupLevel(g.Id, parentFrame, Timeline.PixelsPerFrame, Timeline.ScrollFrames));

        SetMultiSelect(false);
        Timeline.Context = g.Content;
        _waveforms.SyncTimeline(_project, CurrentTimeline);
        int local = GroupNavigation.ToLocal(clip, offset, parentFrame, g.Content.LayoutMain().Length);
        Timeline.Playhead = local;
        Timeline.FitAll();
        _openTimelineScript = null;
        RebuildBreadcrumb();
        ShowTimeline(local);
        string name = _project.GroupLabel(g);
        SetStatus(g.Content.Main.Count == 0
            ? $"Group \"{name}\" has no video clips — add one, or go back and fix the parent."
            : $"Editing group \"{name}\". Escape (or Close group) returns to the parent timeline.");
    }

    private void OnCloseGroup(object sender, RoutedEventArgs e) => CloseGroup();

    private void CloseGroup() => CloseToLevel(Math.Max(0, _levels.Count - 1));

    /// <summary>Closes groups until <paramref name="keep"/> levels remain (0 = the project timeline).</summary>
    private void CloseToLevel(int keep)
    {
        if (keep >= _levels.Count) return;
        while (_levels.Count > keep)
        {
            SaveCurrentView();
            var level = _levels[^1];
            int localFrame = Timeline.Playhead;
            _levels.RemoveAt(_levels.Count - 1);
            var parent = CurrentTimeline;
            int clipIndex = parent.Main.FindIndex(s => s.GroupId == level.GroupId);
            int parentFrame = clipIndex >= 0
                ? GroupNavigation.ToParent(parent.Main[clipIndex], parent.LayoutMain().Starts[clipIndex], localFrame, level.Playhead)
                : level.Playhead;
            Timeline.Context = parent;
            if (level.PixelsPerFrame > 0)
            {
                Timeline.PixelsPerFrame = level.PixelsPerFrame;
                Timeline.ScrollFrames = level.Scroll;
            }
            else Timeline.FitAll(raise: false);
            Timeline.Playhead = Math.Clamp(parentFrame, 0, Math.Max(0, Timeline.Length - 1));
            _modeFrames[PreviewMode.Timeline] = Timeline.Playhead;
        }
        SetMultiSelect(false);
        _openTimelineScript = null;
        _waveforms.SyncTimeline(_project, CurrentTimeline);
        RebuildBreadcrumb();
        ShowTimeline(Math.Clamp(Timeline.Playhead, 0, Math.Max(0, Timeline.Length - 1)));
        SetStatus(CurrentGroup is { } g ? $"Editing group \"{_project.GroupLabel(g)}\". Escape (or Close group) returns to the parent timeline." : "Editing the project timeline.");
    }

    /// <summary>After undo/redo the project may no longer contain the open group (or its parent clip).</summary>
    private void ValidateGroupContext()
    {
        SetGroupPath(CurrentGroupPath);
        Timeline.Context = CurrentTimeline;
        RebuildBreadcrumb();
    }

    private void RebuildBreadcrumb()
    {
        BreadcrumbPanel.Children.Clear();
        BreadcrumbBar.Visibility = _levels.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_levels.Count == 0) return;

        Button Crumb(string text, int keep, bool current)
        {
            var b = new Button
            {
                Content = text.Replace("_", "__"),
                Style = (Style)FindResource("BarButton"),
                Margin = new Thickness(0, 0, 2, 0),
                FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
                ToolTip = current ? null : "Go back to this timeline",
            };
            // Crumbs are built in code, so give automation a stable id and a level-aware name.
            System.Windows.Automation.AutomationProperties.SetAutomationId(b, $"Crumb{keep}");
            System.Windows.Automation.AutomationProperties.SetName(b, $"Breadcrumb: {text}");
            b.Click += (_, _) => CloseToLevel(keep);
            return b;
        }

        BreadcrumbPanel.Children.Add(Crumb("Project", 0, false));
        for (int i = 0; i < _levels.Count; i++)
        {
            string name = _project.GroupLabel(_project.FindGroup(_levels[i].GroupId));
            BreadcrumbPanel.Children.Add(new TextBlock
            {
                Text = "▸", VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 2, 0), Foreground = (System.Windows.Media.Brush)FindResource("DarkMuted"),
            });
            BreadcrumbPanel.Children.Add(Crumb(name, i + 1, i == _levels.Count - 1));
        }
    }

    private void AddEmptyGroup()
    {
        if (SimpleMode) return;
        if (!EnsureFormatDecided("Adding an empty group")) return;
        int index = Timeline.SelectedIndex >= 0 ? Timeline.SelectedIndex + 1 : -1;
        Checkpoint("Add empty group");
        var clip = Edits.AddEmptyGroup(_project, index: index, timeline: CurrentTimeline);
        SetMultiSelect(false);
        Timeline.SelectedIndex = CurrentTimeline.Main.IndexOf(clip);
        _modeFrames[PreviewMode.Timeline] = CurrentTimeline.LayoutMain().Starts[Timeline.SelectedIndex];
        Preview.Stop();
        SetMode(PreviewMode.Timeline);
        ProjectChanged();
        SetStatus($"Added empty group \"{_project.ClipName(clip)}\".");
    }

    private void OnAddEmptyGroup(object sender, RoutedEventArgs e) => AddEmptyGroup();

    // ---- Multi-select and grouping ----------------------------------------------------

    private void SetMultiSelect(bool value)
    {
        GroupButton.IsChecked = value;
        Timeline.MultiSelectMode = value;
        UpdateGroupButtons();
    }

    private void UpdateGroupButtons()
    {
        // Group both starts the selection mode and finishes the group, so it is always usable.
        GroupButton.IsEnabled = !SimpleMode;
        EditGroup.IsEnabled = !SimpleMode;
        EditUngroup.IsEnabled = !SimpleMode && Timeline.Selection is { Kind: TimelineItemKind.Segment, Index: var i }
            && i < CurrentTimeline.Main.Count && CurrentTimeline.Main[i].IsGroup;
    }

    /// <summary>
    /// One button for both steps: first press starts multi-select (clearing anything selected),
    /// second press groups the selection, or just cancels if nothing was selected.
    /// </summary>
    private void OnGroupSelection(object sender, RoutedEventArgs e) => GroupCommand();

    private void GroupCommand()
    {
        if (SimpleMode) return;
        if (!Timeline.MultiSelectMode)
        {
            SetMultiSelect(true);
            Timeline.Selection = TimelineSel.None;
            Timeline.ClearMultiSelection();
            GroupButton.IsChecked = true;
            RefreshInspector();
            SetStatus("Select the video clips (and any overlays/text/audio) to group, then press Group or Ctrl+G again. Dragging draws a lasso; Escape cancels.");
            return;
        }
        if (Timeline.MultiSelection.Count == 0)
        {
            SetMultiSelect(false);
            SetStatus("Group selection cancelled.");
            return;
        }
        GroupSelection();
        // The toggle flipped on click; keep it in sync when grouping was refused/cancelled.
        GroupButton.IsChecked = Timeline.MultiSelectMode;
    }

    /// <summary>Groups the multi-selection (or the single selected item) into one compound clip.</summary>
    private void GroupSelection()
    {
        if (SimpleMode) return;
        var items = new HashSet<TimelineSel>(Timeline.MultiSelection);
        if (items.Count == 0 && Timeline.Selection.Kind != TimelineItemKind.None) items.Add(Timeline.Selection);
        if (items.Count == 0)
        {
            SetStatus("Select the video clips to group first (press Group, then click or drag a lasso).");
            return;
        }

        var tl = CurrentTimeline;
        var plan = Edits.PlanGroup(_project, tl,
            items.Where(s => s.Kind == TimelineItemKind.Segment).Select(s => s.Index),
            items.Where(s => s.Kind == TimelineItemKind.Overlay).Select(s => s.Index),
            items.Where(s => s.Kind == TimelineItemKind.Text).Select(s => s.Index),
            items.Where(s => s.Kind == TimelineItemKind.Audio).Select(s => s.Index));
        if (!plan.Ok)
        {
            MessageBox.Show(this, plan.Error, "Group", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (plan.Warnings.Count > 0)
        {
            string text = "The following items do not line up exactly with the selected video and will be trimmed " +
                          "(no video clip is split):\n\n• " + string.Join("\n• ", plan.Warnings) +
                          "\n\nGroup them?";
            if (MessageBox.Show(this, text, "Group", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;
        }

        Checkpoint("Group selection");
        var clip = Edits.ApplyGroup(_project, tl, plan);
        if (clip == null) return;
        SetMultiSelect(false);
        ProjectChanged();
        Timeline.Selection = new TimelineSel(TimelineItemKind.Segment, tl.Main.IndexOf(clip));
        SetStatus($"Grouped {plan.Segments.Count} video clip(s) into \"{_project.ClipName(clip)}\". Double-click it to edit its contents.");
    }

    private void OnOpenGroup(object sender, RoutedEventArgs e)
    {
        if (SelectedSegment is { IsGroup: true } clip) OpenGroup(clip, Timeline.SelectedIndex);
    }

    private void OnUngroup(object sender, RoutedEventArgs e)
    {
        if (SimpleMode) return;
        if (SelectedSegment is not { IsGroup: true } clip) return;
        if (!Edits.CanUngroup(_project, clip, out var reason))
        {
            SetStatus(reason ?? "This group clip can't be ungrouped.");
            return;
        }
        var g = _project.FindGroup(clip.GroupId);
        if (MessageBox.Show(this,
                $"Replace \"{_project.GroupLabel(g)}\" with its {g?.Content.Main.Count ?? 0} video clip(s) and its overlays/text/audio?",
                "Ungroup", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        int index = Timeline.SelectedIndex;
        Checkpoint("Ungroup");
        if (!Edits.Ungroup(_project, CurrentTimeline, clip)) return;
        SetMultiSelect(false);
        ProjectChanged();
        Timeline.Selection = CurrentTimeline.Main.Count > 0
            ? new TimelineSel(TimelineItemKind.Segment, Math.Clamp(index, 0, CurrentTimeline.Main.Count - 1))
            : TimelineSel.None;
        SetStatus("Ungrouped.");
    }
}
